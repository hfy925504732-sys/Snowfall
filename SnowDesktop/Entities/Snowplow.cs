using SkiaSharp;
using SnowDesktop.Core;

namespace SnowDesktop.Entities;

/// <summary>
/// 阶段二：自动推雪车实体。
/// 当底部积雪过厚（平均 > 35px 或最高 > 55px）时自动从屏幕一侧驶出，
/// 将积雪平滑削减至 ~10px，并在铲斗前方持续喷溅扬雪粒子；全程零 GC 分配。
/// </summary>
internal sealed class Snowplow : IDisposable
{
    private const float TriggerAvgHeight = 35f;
    private const float TriggerMaxHeight = 55f;
    private const float DockTriggerAvgHeight = 9.5f;
    private const float DockTriggerMaxHeight = 16.5f;
    private const float TargetTrimHeight = 10f;
    private const float DockTargetTrimHeight = 4f;
    private const float CooldownSeconds = 12f;
    private const float Gravity = 780f;

    private const float BodyWidth = 56f;
    private const float BodyHeight = 26f;
    private const float BladeWidth = 18f;
    private const float SpeedPxPerSec = 135f;

    private bool _active;
    private float _x;
    private float _y;
    private float _vy;
    private float _tiltAngle;
    private int _direction = 1; // 1: 左 -> 右, -1: 右 -> 左
    private IntPtr _platformHwnd; // IntPtr.Zero 表示在底部地面，否则在 Dock/窗口顶边铲雪
    private bool _fallingOffEdge;
    private float _wheelAngle;
    private float _cooldownTimer;
    private float _bobPhase;

    // 复用绘制资源，渲染帧零 GC
    private readonly SKPaint _bodyPaint;
    private readonly SKPaint _cabPaint;
    private readonly SKPaint _windowPaint;
    private readonly SKPaint _bladePaint;
    private readonly SKPaint _wheelPaint;
    private readonly SKPaint _hubPaint;
    private readonly SKPaint _headlightGlowPaint;
    private readonly SKPaint _headlightCorePaint;
    private readonly SKPaint _beaconPaint;
    private readonly SKPath _bladePath = new();
    private readonly SKPath _beamPath = new();

    public bool IsActive => _active;
    public float X => _x;
    public float Y => _y;
    public int Direction => _direction;
    public float CollisionHalfWidth => BodyWidth * 0.5f + BladeWidth;

    public Snowplow()
    {
        _bodyPaint = new SKPaint
        {
            Color = new SKColor(235, 165, 58, 245), // 温暖复古工程黄
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _cabPaint = new SKPaint
        {
            Color = new SKColor(220, 146, 44, 245),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _windowPaint = new SKPaint
        {
            Color = new SKColor(198, 232, 250, 230),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _bladePaint = new SKPaint
        {
            Color = new SKColor(208, 222, 236, 250),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _wheelPaint = new SKPaint
        {
            Color = new SKColor(42, 48, 56, 250),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _hubPaint = new SKPaint
        {
            Color = new SKColor(176, 190, 204, 240),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.6f
        };

        _headlightGlowPaint = new SKPaint
        {
            Color = new SKColor(255, 244, 196, 56),
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6f)
        };

        _headlightCorePaint = new SKPaint
        {
            Color = new SKColor(255, 248, 214, 240),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _beaconPaint = new SKPaint
        {
            Color = new SKColor(255, 140, 56, 220),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };
    }

    public void Reset()
    {
        _active = false;
        _fallingOffEdge = false;
        _platformHwnd = IntPtr.Zero;
        _vy = 0f;
        _tiltAngle = 0f;
        _cooldownTimer = 0f;
    }

    /// <summary>
    /// 控制面板手动一键派出推雪车（优先上 Dock 栏铲雪，无 Dock 则从底部驶出）。
    /// </summary>
    public void DispatchNow(
        float canvasWidth,
        SnowHeightmap groundSnow,
        IReadOnlyList<TrackedWindow> activeWindows,
        Random rng)
    {
        if (_active) return;

        var dock = FindDockWindow(activeWindows, groundSnow.SurfaceY);
        if (dock != null)
        {
            LaunchOnDock(dock, rng);
        }
        else
        {
            LaunchOnGround(canvasWidth, groundSnow.SurfaceY, rng);
        }
    }

    /// <summary>
    /// 每帧更新：监控底部与 Dock 栏积雪触发条件、推进车辆移动、铲雪喷溅，开出 Dock 边缘时自然滑落落地。
    /// </summary>
    public void Update(
        float dt,
        bool enabled,
        float canvasWidth,
        SnowHeightmap groundSnow,
        IReadOnlyList<TrackedWindow> activeWindows,
        bool windowSnowEnabled,
        Random rng,
        Action<float, float, float, float, float> spawnSprayParticle)
    {
        if (!enabled)
        {
            _active = false;
            return;
        }

        if (_cooldownTimer > 0f)
        {
            _cooldownTimer -= dt;
        }

        if (!_active)
        {
            if (_cooldownTimer > 0f) return;

            // 1. 优先检查 Dock 栏顶部积雪是否够厚 -> 直接开上 Dock 栏铲雪！
            if (windowSnowEnabled)
            {
                var dock = FindDockWindow(activeWindows, groundSnow.SurfaceY);
                if (dock != null && dock.Heightmap.HasSnow)
                {
                    dock.Heightmap.GetStats(out float dAvg, out float dMax);
                    if (dAvg >= DockTriggerAvgHeight || dMax >= DockTriggerMaxHeight)
                    {
                        LaunchOnDock(dock, rng);
                        return;
                    }
                }
            }

            // 2. 检查屏幕底部积雪
            if (groundSnow.HasSnow)
            {
                groundSnow.GetStats(out float avgH, out float maxH);
                if (avgH >= TriggerAvgHeight || maxH >= TriggerMaxHeight)
                {
                    LaunchOnGround(canvasWidth, groundSnow.SurfaceY, rng);
                }
            }
            return;
        }

        float step = SpeedPxPerSec * dt;
        _x += _direction * step;
        _wheelAngle += _direction * step * 0.14f;
        _bobPhase += dt * 16f;

        SnowHeightmap? activeSnow = groundSnow;
        float trimTarget = TargetTrimHeight;

        if (_platformHwnd != IntPtr.Zero)
        {
            // 查找当前所在 Dock 窗口
            TrackedWindow? dockWin = null;
            for (int i = 0; i < activeWindows.Count; i++)
            {
                if (activeWindows[i].Hwnd == _platformHwnd)
                {
                    dockWin = activeWindows[i];
                    break;
                }
            }

            if (dockWin == null || _x < dockWin.CanvasLeft - 6f || _x > dockWin.CanvasRight + 6f)
            {
                // 驶出 Dock 边缘 -> 车头微倾顺着边缘滑落到底部！
                _platformHwnd = IntPtr.Zero;
                _fallingOffEdge = true;
                _vy = 0f;
            }
            else
            {
                _y = dockWin.CanvasTop;
                _tiltAngle += (0f - _tiltAngle) * MathF.Min(1f, dt * 10f);
                activeSnow = dockWin.Heightmap;
                trimTarget = DockTargetTrimHeight;
            }
        }

        if (_fallingOffEdge)
        {
            _vy += Gravity * dt;
            _y += _vy * dt;
            _tiltAngle = Math.Clamp(_direction * 24f, -24f, 24f);
            activeSnow = null;

            if (_y >= groundSnow.SurfaceY)
            {
                _y = groundSnow.SurfaceY;
                _vy = 0f;
                _fallingOffEdge = false;
            }
        }
        else if (_platformHwnd == IntPtr.Zero)
        {
            _y = groundSnow.SurfaceY;
            _tiltAngle += (0f - _tiltAngle) * MathF.Min(1f, dt * 12f);
        }

        // 铲雪并喷溅扬雪粒子
        if (activeSnow != null && activeSnow.HasSnow)
        {
            float bladeTipX = _x + _direction * (BodyWidth * 0.5f + BladeWidth * 0.85f);
            float bladeBackX = _x + _direction * (BodyWidth * 0.35f);
            float minX = MathF.Min(bladeTipX, bladeBackX);
            float maxX = MathF.Max(bladeTipX, bladeBackX);

            int startCell = Math.Clamp(activeSnow.WorldXToCell(minX), 0, Math.Max(0, activeSnow.CellCount - 1));
            int endCell = Math.Clamp(activeSnow.WorldXToCell(maxX), 0, Math.Max(0, activeSnow.CellCount - 1));

            float removedTotal = 0f;
            for (int c = startCell; c <= endCell; c++)
            {
                removedTotal += activeSnow.TrimCellTo(c, trimTarget);
            }

            if (removedTotal > 0.22f)
            {
                int burstCount = Math.Clamp((int)(removedTotal * 0.40f) + 1, 1, 6);
                float sprayOriginY = activeSnow.SurfaceY - trimTarget - 4f;
                for (int i = 0; i < burstCount; i++)
                {
                    float vx = _direction * (72f + (float)rng.NextDouble() * 118f);
                    float vy = -(95f + (float)rng.NextDouble() * 145f);
                    float size = 1.8f + (float)rng.NextDouble() * 2.4f;
                    spawnSprayParticle(bladeTipX, sprayOriginY - (float)rng.NextDouble() * 10f, vx, vy, size);
                }
            }
        }

        // 驶出屏幕另一侧后休眠
        if ((_direction == 1 && _x > canvasWidth + BodyWidth + BladeWidth + 20f) ||
            (_direction == -1 && _x < -(BodyWidth + BladeWidth + 20f)))
        {
            _active = false;
            _fallingOffEdge = false;
            _cooldownTimer = CooldownSeconds;
        }
    }

    private static TrackedWindow? FindDockWindow(IReadOnlyList<TrackedWindow> activeWindows, float groundY)
    {
        TrackedWindow? best = null;
        float bestWidth = 0f;
        for (int i = 0; i < activeWindows.Count; i++)
        {
            var w = activeWindows[i];
            float width = w.CanvasRight - w.CanvasLeft;
            // 位于屏幕下方 220px 内的宽条窗口即为 Dock 栏
            if (w.CanvasTop >= groundY - 220f && width >= 400f && width > bestWidth)
            {
                best = w;
                bestWidth = width;
            }
        }
        return best;
    }

    private void LaunchOnDock(TrackedWindow dock, Random rng)
    {
        _active = true;
        _fallingOffEdge = false;
        _platformHwnd = dock.Hwnd;
        _direction = rng.Next(2) == 0 ? 1 : -1;
        _x = _direction == 1 ? dock.CanvasLeft + 18f : dock.CanvasRight - 18f;
        _y = dock.CanvasTop;
        _vy = 0f;
        _tiltAngle = 0f;
        _wheelAngle = 0f;
        _bobPhase = 0f;
    }

    private void LaunchOnGround(float canvasWidth, float groundY, Random rng)
    {
        _active = true;
        _fallingOffEdge = false;
        _platformHwnd = IntPtr.Zero;
        _direction = rng.Next(2) == 0 ? 1 : -1;
        _x = _direction == 1 ? -(BodyWidth + BladeWidth) : canvasWidth + (BodyWidth + BladeWidth);
        _y = groundY;
        _vy = 0f;
        _tiltAngle = 0f;
        _wheelAngle = 0f;
        _bobPhase = 0f;
    }

    /// <summary>
    /// 纯 SkiaSharp 矢量绘制迷你推雪车（含车灯柔和光束、铲斗、滚动车轮与边缘滑落倾角）。
    /// </summary>
    public void Draw(SKCanvas canvas)
    {
        if (!_active)
        {
            return;
        }

        float bob = _fallingOffEdge ? 0f : MathF.Sin(_bobPhase) * 0.7f;
        float baseY = _y - 6f + bob;

        canvas.Save();
        canvas.Translate(_x, baseY);
        canvas.RotateDegrees(_tiltAngle);
        if (_direction < 0)
        {
            canvas.Scale(-1f, 1f);
        }

        // 1. 柔和前车灯光束
        _beamPath.Reset();
        _beamPath.MoveTo(BodyWidth * 0.45f, -BodyHeight * 0.45f);
        _beamPath.LineTo(BodyWidth * 0.45f + 78f, -BodyHeight * 0.95f);
        _beamPath.LineTo(BodyWidth * 0.45f + 78f, 4f);
        _beamPath.LineTo(BodyWidth * 0.45f, -BodyHeight * 0.22f);
        _beamPath.Close();
        canvas.DrawPath(_beamPath, _headlightGlowPaint);

        // 2. 车体底盘（圆角矩形）
        var chassisRect = new SKRect(-BodyWidth * 0.5f, -BodyHeight * 0.65f, BodyWidth * 0.48f, -4f);
        canvas.DrawRoundRect(chassisRect, 5f, 5f, _bodyPaint);

        // 3. 驾驶室与玻璃窗
        var cabRect = new SKRect(-BodyWidth * 0.34f, -BodyHeight * 1.18f, BodyWidth * 0.18f, -BodyHeight * 0.55f);
        canvas.DrawRoundRect(cabRect, 5f, 5f, _cabPaint);

        var glassRect = new SKRect(-BodyWidth * 0.24f, -BodyHeight * 1.06f, BodyWidth * 0.12f, -BodyHeight * 0.64f);
        canvas.DrawRoundRect(glassRect, 3f, 3f, _windowPaint);

        // 4. 车顶柔和警示灯（呼吸闪烁）
        byte beaconAlpha = (byte)(160 + 90 * MathF.Sin(_bobPhase * 0.65f));
        _beaconPaint.Color = new SKColor(255, 148, 56, beaconAlpha);
        canvas.DrawCircle(-BodyWidth * 0.08f, -BodyHeight * 1.24f, 3.2f, _beaconPaint);

        // 5. 前车灯核心
        canvas.DrawCircle(BodyWidth * 0.46f, -BodyHeight * 0.36f, 2.6f, _headlightCorePaint);

        // 6. 弧形推雪铲斗
        _bladePath.Reset();
        _bladePath.MoveTo(BodyWidth * 0.46f, -10f);
        _bladePath.LineTo(BodyWidth * 0.5f + 5f, -10f);
        _bladePath.QuadTo(BodyWidth * 0.5f + BladeWidth, -18f, BodyWidth * 0.5f + BladeWidth - 2f, -26f);
        _bladePath.LineTo(BodyWidth * 0.5f + BladeWidth + 2f, -24f);
        _bladePath.QuadTo(BodyWidth * 0.5f + BladeWidth + 3f, -6f, BodyWidth * 0.5f + BladeWidth - 1f, 3f);
        _bladePath.LineTo(BodyWidth * 0.46f, 1f);
        _bladePath.Close();
        canvas.DrawPath(_bladePath, _bladePaint);

        // 7. 两个滚动车轮
        DrawWheel(canvas, -BodyWidth * 0.27f, -2f, 7.5f);
        DrawWheel(canvas, BodyWidth * 0.24f, -2f, 7.5f);

        canvas.Restore();
    }

    private void DrawWheel(SKCanvas canvas, float cx, float cy, float r)
    {
        canvas.DrawCircle(cx, cy, r, _wheelPaint);
        float cos = MathF.Cos(_wheelAngle) * (r * 0.58f);
        float sin = MathF.Sin(_wheelAngle) * (r * 0.58f);
        canvas.DrawLine(cx - cos, cy - sin, cx + cos, cy + sin, _hubPaint);
        canvas.DrawLine(cx + sin, cy - cos, cx - sin, cy + cos, _hubPaint);
        canvas.DrawCircle(cx, cy, r * 0.26f, _hubPaint);
    }

    public void Dispose()
    {
        _bodyPaint.Dispose();
        _cabPaint.Dispose();
        _windowPaint.Dispose();
        _bladePaint.Dispose();
        _wheelPaint.Dispose();
        _hubPaint.Dispose();
        _headlightGlowPaint.Dispose();
        _headlightCorePaint.Dispose();
        _beaconPaint.Dispose();
        _bladePath.Dispose();
        _beamPath.Dispose();
    }
}
