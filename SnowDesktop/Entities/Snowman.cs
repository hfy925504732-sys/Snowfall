using SkiaSharp;
using SnowDesktop.Core;

namespace SnowDesktop.Entities;

/// <summary>
/// 阶段二：互动堆雪人系统。
/// 在底部积雪上按下 Ctrl + 鼠标左键时消耗局部积雪平滑生长出极简可爱雪人；
/// 支持随机配饰（围巾、礼帽、胡萝卜鼻子），推雪车靠近时会轻轻跳起躲避。
/// 使用固定容量结构体数组，全程零 GC 分配。
/// </summary>
internal sealed class SnowmanManager : IDisposable
{
    private const int MaxSnowmen = 5;
    private const float MinSnowThicknessToBuild = 6f;
    private const float MinSpacingPx = 68f;
    private const float Gravity = 780f;

    [Flags]
    private enum AccessoryFlags : byte
    {
        None = 0,
        Scarf = 1,
        TopHat = 2,
        CarrotNose = 4
    }

    private struct SnowmanData
    {
        public bool Active;
        public float X;
        public float BaseY;
        public IntPtr PlatformHwnd; // IntPtr.Zero 表示在屏幕底部，否则站在对应窗口 / Dock 上
        public float Growth;        // 0 -> 1 平滑生长动画
        public float Scale;         // 体型微调 0.88 ~ 1.15
        public float JumpOffsetY;   // <= 0 表示跃起高度
        public float JumpVy;
        public float WobblePhase;
        public AccessoryFlags Accessories;
        public byte ScarfColorIndex;
    }

    private static readonly SKColor[] ScarfPalette =
    {
        new(218, 78, 86, 245),   // 暖红
        new(78, 158, 214, 245),  // 冰蓝
        new(86, 174, 128, 245),  // 松绿
        new(228, 168, 72, 245)   // 姜黄
    };

    private readonly SnowmanData[] _snowmen = new SnowmanData[MaxSnowmen];
    private int _nextReplaceSlot;

    // 复用绘制资源，渲染帧零 GC
    private readonly SKPaint _snowBodyPaint;
    private readonly SKPaint _snowEdgePaint;
    private readonly SKPaint _coalPaint;
    private readonly SKPaint _carrotPaint;
    private readonly SKPaint _scarfPaint;
    private readonly SKPaint _hatPaint;
    private readonly SKPaint _hatBandPaint;
    private readonly SKPath _carrotPath = new();

    public SnowmanManager()
    {
        _snowBodyPaint = new SKPaint
        {
            Color = new SKColor(246, 250, 255, 250),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _snowEdgePaint = new SKPaint
        {
            Color = new SKColor(186, 216, 242, 185),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.4f
        };

        _coalPaint = new SKPaint
        {
            Color = new SKColor(44, 52, 64, 245),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _carrotPaint = new SKPaint
        {
            Color = new SKColor(238, 126, 48, 250),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _scarfPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _hatPaint = new SKPaint
        {
            Color = new SKColor(52, 58, 70, 248),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _hatBandPaint = new SKPaint
        {
            Color = new SKColor(214, 78, 86, 245),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };
    }

    public int ActiveCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < MaxSnowmen; i++)
            {
                if (_snowmen[i].Active) count++;
            }
            return count;
        }
    }

    public void Clear()
    {
        Array.Clear(_snowmen, 0, _snowmen.Length);
        _nextReplaceSlot = 0;
    }

    /// <summary>
    /// 尝试在任意有积雪的平台（底部、Dock 栏、灵动胶囊、窗口顶边）堆雪人（Ctrl + 鼠标左键触发）。
    /// </summary>
    public bool TrySpawn(
        float x,
        float y,
        SnowHeightmap groundSnow,
        IReadOnlyList<TrackedWindow> activeWindows,
        bool windowSnowEnabled,
        Random rng,
        Action<float, float, float, float, float> spawnBurstParticle)
    {
        // 1. 先检查是否点击在某个可见窗口 / Dock / 胶囊顶边附近
        if (windowSnowEnabled)
        {
            for (int w = 0; w < activeWindows.Count; w++)
            {
                var win = activeWindows[w];
                if (x < win.CanvasLeft || x > win.CanvasRight) continue;
                float topY = win.Heightmap.GetSnowTopY(x);
                if (y >= topY - 40f && y <= win.CanvasTop + 14f &&
                    win.Heightmap.GetLocalAverageHeight(x, 24f) >= 4.0f)
                {
                    return SpawnOnPlatform(x, win.CanvasTop, win.Hwnd, win.Heightmap, rng, spawnBurstParticle);
                }
            }
        }

        // 2. 再检查屏幕底部积雪
        float snowTopY = groundSnow.GetSnowTopY(x);
        if (y < snowTopY - 40f || y > groundSnow.SurfaceY + 12f)
        {
            return false;
        }

        if (groundSnow.GetLocalAverageHeight(x, 26f) < MinSnowThicknessToBuild)
        {
            return false;
        }

        return SpawnOnPlatform(x, groundSnow.SurfaceY, IntPtr.Zero, groundSnow, rng, spawnBurstParticle);
    }

    /// <summary>
    /// 直接在指定平台生成雪人（供 Ctrl+点击 或 萌系小角色滚雪球现场堆雪人调用）。
    /// </summary>
    public bool SpawnOnPlatform(
        float x,
        float surfaceY,
        IntPtr platformHwnd,
        SnowHeightmap? snowMap,
        Random rng,
        Action<float, float, float, float, float> spawnBurstParticle)
    {
        // 避免与同一平台上现有雪人重叠过近
        for (int i = 0; i < MaxSnowmen; i++)
        {
            if (_snowmen[i].Active &&
                MathF.Abs(_snowmen[i].BaseY - surfaceY) < 25f &&
                MathF.Abs(_snowmen[i].X - x) < MinSpacingPx)
            {
                return false;
            }
        }

        snowMap?.ConsumeArea(x, 28f, 8.5f);

        int slot = -1;
        for (int i = 0; i < MaxSnowmen; i++)
        {
            if (!_snowmen[i].Active)
            {
                slot = i;
                break;
            }
        }
        if (slot < 0)
        {
            slot = _nextReplaceSlot;
            _nextReplaceSlot = (_nextReplaceSlot + 1) % MaxSnowmen;
        }

        int roll = rng.Next(1, 8);
        var accessories = (AccessoryFlags)roll;
        if (accessories == AccessoryFlags.None)
        {
            accessories = AccessoryFlags.CarrotNose | AccessoryFlags.Scarf;
        }

        _snowmen[slot] = new SnowmanData
        {
            Active = true,
            X = x,
            BaseY = surfaceY,
            PlatformHwnd = platformHwnd,
            Growth = 0.05f,
            Scale = 0.90f + (float)rng.NextDouble() * 0.24f,
            JumpOffsetY = 0f,
            JumpVy = 0f,
            WobblePhase = (float)(rng.NextDouble() * Math.PI * 2),
            Accessories = accessories,
            ScarfColorIndex = (byte)rng.Next(ScarfPalette.Length)
        };

        for (int i = 0; i < 12; i++)
        {
            float angle = -MathF.PI * (0.15f + 0.7f * (float)rng.NextDouble());
            float speed = 45f + (float)rng.NextDouble() * 75f;
            spawnBurstParticle(
                x + ((float)rng.NextDouble() - 0.5f) * 20f,
                surfaceY - 8f,
                MathF.Cos(angle) * speed,
                MathF.Sin(angle) * speed,
                2.0f + (float)rng.NextDouble() * 1.8f);
        }

        return true;
    }

    /// <summary>
    /// 鼠标左键直接点击已有雪人时，雪人“嘭”地爆开散落成 3 颗滚动大雪球和雪花！
    /// </summary>
    public bool TryPopAt(
        float x,
        float y,
        Random rng,
        RollingSnowballManager rollingBalls,
        Action<float, float, float, float, float> spawnBurstParticle)
    {
        for (int i = 0; i < MaxSnowmen; i++)
        {
            if (!_snowmen[i].Active) continue;

            ref var s = ref _snowmen[i];
            float centerY = s.BaseY - 22f * s.Scale + s.JumpOffsetY;
            float dx = x - s.X;
            float dy = y - centerY;
            if (dx * dx + dy * dy <= 28f * 28f)
            {
                PopSnowman(ref s, rng, rollingBalls, spawnBurstParticle);
                return true;
            }
        }

        return false;
    }

    private static void PopSnowman(
        ref SnowmanData s,
        Random rng,
        RollingSnowballManager rollingBalls,
        Action<float, float, float, float, float> spawnBurstParticle)
    {
        float cx = s.X;
        float cy = s.BaseY - 18f * s.Scale + s.JumpOffsetY;

        // 爆出 3 颗可滚动弹跳的大雪球（头+身+大雪团）
        rollingBalls.Spawn(cx - 6f, cy - 10f, -95f - (float)rng.NextDouble() * 70f, -210f, 10.5f * s.Scale);
        rollingBalls.Spawn(cx + 6f, cy - 6f, 95f + (float)rng.NextDouble() * 70f, -230f, 13.0f * s.Scale);
        rollingBalls.Spawn(cx, cy - 18f, ((float)rng.NextDouble() - 0.5f) * 120f, -270f, 9.0f * s.Scale);

        for (int p = 0; p < 18; p++)
        {
            float angle = (float)(rng.NextDouble() * Math.PI * 2);
            float spd = 55f + (float)rng.NextDouble() * 140f;
            spawnBurstParticle(cx, cy, MathF.Cos(angle) * spd, MathF.Sin(angle) * spd - 65f, 2.0f + (float)rng.NextDouble() * 2.4f);
        }

        s.Active = false;
    }

    public void Update(
        float dt,
        SnowHeightmap groundSnow,
        IReadOnlyList<TrackedWindow> activeWindows,
        Snowplow snowplow,
        Random rng,
        RollingSnowballManager rollingBalls,
        Action<float, float, float, float, float> spawnBurstParticle)
    {
        for (int i = 0; i < MaxSnowmen; i++)
        {
            if (!_snowmen[i].Active)
            {
                continue;
            }

            ref var s = ref _snowmen[i];
            if (s.PlatformHwnd == IntPtr.Zero)
            {
                s.BaseY = groundSnow.SurfaceY;
            }
            else
            {
                bool found = false;
                for (int w = 0; w < activeWindows.Count; w++)
                {
                    var win = activeWindows[w];
                    if (win.Hwnd == s.PlatformHwnd && s.X >= win.CanvasLeft && s.X <= win.CanvasRight)
                    {
                        s.BaseY = win.CanvasTop;
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    // 所在窗口被关闭或移走 -> 爆成雪球滚落
                    PopSnowman(ref s, rng, rollingBalls, spawnBurstParticle);
                    continue;
                }
            }

            // 平滑生长弹性动画
            if (s.Growth < 1f)
            {
                s.Growth = MathF.Min(1f, s.Growth + dt * 2.6f);
            }

            s.WobblePhase += dt * 2.2f;

            // 推雪车靠近同一高度平面时，雪人轻轻跳起躲避！
            if (snowplow.IsActive &&
                MathF.Abs(snowplow.Y - s.BaseY) < 24f &&
                s.JumpOffsetY >= -0.5f && s.JumpVy >= 0f)
            {
                float dist = MathF.Abs(snowplow.X - s.X);
                if (dist < snowplow.CollisionHalfWidth + 28f)
                {
                    s.JumpVy = -290f;
                }
            }

            // 跳跃抛物线物理
            if (s.JumpOffsetY < 0f || s.JumpVy < 0f)
            {
                s.JumpVy += Gravity * dt;
                s.JumpOffsetY += s.JumpVy * dt;
                if (s.JumpOffsetY > 0f)
                {
                    s.JumpOffsetY = 0f;
                    s.JumpVy = 0f;
                }
            }
        }
    }

    public void Draw(SKCanvas canvas)
    {
        for (int i = 0; i < MaxSnowmen; i++)
        {
            if (!_snowmen[i].Active)
            {
                continue;
            }

            ref readonly var s = ref _snowmen[i];
            // Ease-out back 弹性缩放曲线
            float t = s.Growth;
            float inv = 1f - t;
            float ease = 1f - inv * inv * inv;
            float scale = s.Scale * ease;
            if (scale < 0.05f) continue;

            float bottomR = 14.5f * scale;
            float headR = 10.2f * scale;
            float sway = MathF.Sin(s.WobblePhase) * 1.4f * scale;

            float cx = s.X;
            float cyBottom = s.BaseY - bottomR * 0.78f + s.JumpOffsetY;
            float cyHead = cyBottom - bottomR * 0.85f - headR * 0.68f;

            canvas.Save();
            canvas.Translate(cx, s.BaseY + s.JumpOffsetY);
            canvas.RotateDegrees(sway);
            canvas.Translate(-cx, -(s.BaseY + s.JumpOffsetY));

            // 1. 雪人下身与头部
            canvas.DrawCircle(cx, cyBottom, bottomR, _snowBodyPaint);
            canvas.DrawCircle(cx, cyBottom, bottomR, _snowEdgePaint);

            canvas.DrawCircle(cx, cyHead, headR, _snowBodyPaint);
            canvas.DrawCircle(cx, cyHead, headR, _snowEdgePaint);

            // 2. 胸前两颗煤球纽扣
            canvas.DrawCircle(cx, cyBottom - bottomR * 0.25f, 1.8f * scale, _coalPaint);
            canvas.DrawCircle(cx, cyBottom + bottomR * 0.22f, 1.8f * scale, _coalPaint);

            // 3. 眼睛
            float eyeY = cyHead - headR * 0.18f;
            canvas.DrawCircle(cx - headR * 0.34f, eyeY, 1.5f * scale, _coalPaint);
            canvas.DrawCircle(cx + headR * 0.34f, eyeY, 1.5f * scale, _coalPaint);

            // 4. 配饰：围巾
            if ((s.Accessories & AccessoryFlags.Scarf) != 0)
            {
                _scarfPaint.Color = ScarfPalette[s.ScarfColorIndex];
                float neckY = cyHead + headR * 0.72f;
                var scarfRect = new SKRect(cx - headR * 0.92f, neckY - 2.6f * scale, cx + headR * 0.92f, neckY + 2.8f * scale);
                canvas.DrawRoundRect(scarfRect, 2.5f * scale, 2.5f * scale, _scarfPaint);

                var tailRect = new SKRect(cx + headR * 0.25f, neckY + 1.5f * scale, cx + headR * 0.72f, neckY + 11.5f * scale);
                canvas.DrawRoundRect(tailRect, 2.2f * scale, 2.2f * scale, _scarfPaint);
            }

            // 5. 配饰：胡萝卜鼻子
            if ((s.Accessories & AccessoryFlags.CarrotNose) != 0)
            {
                float noseY = cyHead + headR * 0.08f;
                _carrotPath.Reset();
                _carrotPath.MoveTo(cx, noseY - 1.8f * scale);
                _carrotPath.LineTo(cx + 8.5f * scale, noseY + 0.6f * scale);
                _carrotPath.LineTo(cx, noseY + 2.0f * scale);
                _carrotPath.Close();
                canvas.DrawPath(_carrotPath, _carrotPaint);
            }

            // 6. 配饰：极简小礼帽
            if ((s.Accessories & AccessoryFlags.TopHat) != 0)
            {
                float brimY = cyHead - headR * 0.88f;
                var brim = new SKRect(cx - headR * 0.95f, brimY - 2.4f * scale, cx + headR * 0.95f, brimY + 1.4f * scale);
                canvas.DrawRoundRect(brim, 1.5f * scale, 1.5f * scale, _hatPaint);

                var crown = new SKRect(cx - headR * 0.62f, brimY - 12.5f * scale, cx + headR * 0.62f, brimY - 1.6f * scale);
                canvas.DrawRoundRect(crown, 2.0f * scale, 2.0f * scale, _hatPaint);

                var band = new SKRect(cx - headR * 0.62f, brimY - 4.8f * scale, cx + headR * 0.62f, brimY - 2.0f * scale);
                canvas.DrawRect(band, _hatBandPaint);
            }

            canvas.Restore();
        }
    }

    public void Dispose()
    {
        _snowBodyPaint.Dispose();
        _snowEdgePaint.Dispose();
        _coalPaint.Dispose();
        _carrotPaint.Dispose();
        _scarfPaint.Dispose();
        _hatPaint.Dispose();
        _hatBandPaint.Dispose();
        _carrotPath.Dispose();
    }
}
