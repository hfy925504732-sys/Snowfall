using SkiaSharp;
using SnowDesktop.Entities;

namespace SnowDesktop.Core;

/// <summary>
/// 雪量档位。
/// </summary>
internal enum SnowIntensity
{
    Light = 0,
    Medium = 1,
    Blizzard = 2
}

/// <summary>
/// 核心雪景引擎：固定容量结构体对象池管理飘雪与雪崩/飞溅粒子，
/// 统一调度底部积雪、窗口积雪、鼠标扫雪、推雪车、雪人与桌面小人；
/// Render 帧内严格保持零 GC 分配。
/// </summary>
internal sealed class SnowEngine : IDisposable
{
    private const int MaxFlakes = 640;
    private const int MaxDebris = 1200;
    private const float DebrisGravity = 460f;
    private const float GroundMaxSnowHeight = 72f;
    private const float WindowMaxSnowHeight = 26f;

    private struct Snowflake
    {
        public float X;
        public float Y;
        public float Radius;
        public float FallSpeed;
        public float SwayPhase;
        public float SwayFreq;
        public float SwayAmp;
        public float Depth;         // 0.35 ~ 1.0，决定景深大小、透明度与速度
        public float Rotation;      // 当前旋转角度（度）
        public float RotationSpeed; // 每秒自转角度
        public byte SpriteIndex;    // 0..3 对应不同晶型的预渲染六瓣雪花
        public byte Alpha;
    }

    private struct DebrisParticle
    {
        public bool Active;
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float Radius;
        public float Life;
        public float MaxLife;
        public bool CanDepositOnGround;
    }

    private readonly Snowflake[] _flakes = new Snowflake[MaxFlakes];
    private readonly DebrisParticle[] _debris = new DebrisParticle[MaxDebris];
    private int _debrisCursor;

    private readonly SnowHeightmap _groundSnow = new(1024);
    private readonly WindowTracker _windowTracker;
    private readonly Snowplow _snowplow = new();
    private readonly SnowmanManager _snowmen = new();
    private readonly RollingSnowballManager _rollingBalls = new();
    private readonly SantaSleigh _santaSleigh = new();
    private readonly ChristmasTree _christmasTree = new();
    private readonly MiniCharacterManager _characters = new();
    private readonly Random _rng = new();

    private static readonly SKColor[] FairyLightPalette =
    {
        new(255, 92, 92, 245),   // 暖红
        new(255, 214, 78, 245),  // 暖金
        new(84, 224, 142, 245),  // 翠绿
        new(96, 186, 255, 245)   // 冰蓝
    };

    // 缓存委托实例，避免在 Update 循环内重复分配
    private readonly Action<float, float, float, float, float> _spawnDebrisCallback;

    // 复用的 SkiaSharp 画笔、路径与程序化预渲染雪花结晶（Render 帧零 GC）
    private readonly SKImage[] _crystalSprites;
    private readonly SKPaint _spritePaint;
    private readonly SKPaint _flakeGlowPaint;
    private readonly SKPaint _flakeCorePaint;
    private readonly SKPaint _debrisPaint;
    private readonly SKPaint _snowShadowPaint;
    private readonly SKPaint _snowFillPaint;
    private readonly SKPaint _snowHighlightPaint;
    private readonly SKPaint _lightWirePaint;
    private readonly SKPaint _lightGlowPaint;
    private readonly SKPaint _lightBulbPaint;
    private readonly SKPath _snowFillPath = new();
    private readonly SKPath _snowHighlightPath = new();

    private float _canvasWidth = 1920f;
    private float _canvasHeight = 1080f;
    private float _groundSurfaceY = 1040f;
    private float _windTime;
    private int _activeFlakeCount = 320;

    public SnowIntensity Intensity { get; private set; } = SnowIntensity.Medium;
    public bool WindowSnowEnabled { get; set; } = true;
    public bool WindowLightsEnabled { get; set; } = true;
    public bool SnowplowEnabled { get; set; } = true;
    public bool MiniCharactersEnabled { get; set; } = true;
    public bool SantaSleighEnabled { get; set; } = true;
    public bool ChristmasTreeEnabled { get; set; } = true;

    public SnowEngine(WindowTracker windowTracker)
    {
        _windowTracker = windowTracker;
        _windowTracker.OnAvalanche = HandleWindowAvalanche;
        _spawnDebrisCallback = SpawnSprayDebris;

        _crystalSprites = BuildProceduralSnowflakeSprites();
        _spritePaint = new SKPaint
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.Medium
        };

        _flakeGlowPaint = new SKPaint
        {
            Color = new SKColor(216, 236, 255, 72),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _flakeCorePaint = new SKPaint
        {
            Color = new SKColor(250, 253, 255, 225),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _debrisPaint = new SKPaint
        {
            Color = new SKColor(244, 250, 255, 220),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _snowShadowPaint = new SKPaint
        {
            Color = new SKColor(142, 184, 224, 96),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _snowFillPaint = new SKPaint
        {
            Color = new SKColor(246, 250, 255, 245),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        // 顶部柔和冷色调微光高光边缘
        _snowHighlightPaint = new SKPaint
        {
            Color = new SKColor(202, 232, 255, 210),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.9f,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };

        _lightWirePaint = new SKPaint
        {
            Color = new SKColor(38, 52, 68, 175),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.2f
        };

        _lightGlowPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4.5f)
        };

        _lightBulbPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        SetIntensity(SnowIntensity.Medium);
    }

    /// <summary>
    /// 配置物理画布尺寸与任务栏上方地面基准线。
    /// </summary>
    public void Resize(float canvasWidth, float canvasHeight, float groundSurfaceY)
    {
        _canvasWidth = MathF.Max(100f, canvasWidth);
        _canvasHeight = MathF.Max(100f, canvasHeight);
        _groundSurfaceY = Math.Clamp(groundSurfaceY, 80f, _canvasHeight);

        _groundSnow.Reset(0f, _groundSurfaceY, (int)MathF.Ceiling(_canvasWidth), GroundMaxSnowHeight);
        _christmasTree.UpdatePosition(_canvasWidth, _groundSurfaceY);
        _windowTracker.UpdateMaxSnowHeight(WindowMaxSnowHeight);

        for (int i = 0; i < MaxFlakes; i++)
        {
            RespawnFlake(ref _flakes[i], randomY: true);
        }

        _characters.Reset();
    }

    public void SetIntensity(SnowIntensity intensity)
    {
        Intensity = intensity;
        _activeFlakeCount = intensity switch
        {
            SnowIntensity.Light => 140,
            SnowIntensity.Medium => 320,
            SnowIntensity.Blizzard => 600,
            _ => 320
        };
    }

    /// <summary>
    /// 一键清空屏幕底部、所有窗口积雪、雪人、滚动雪球与飞溅粒子。
    /// </summary>
    public void ClearAllSnow()
    {
        _groundSnow.Clear();
        _windowTracker.ClearAllSnow();
        _snowmen.Clear();
        _rollingBalls.Clear();
        _santaSleigh.ClearGifts();
        _snowplow.Reset();
        Array.Clear(_debris, 0, _debris.Length);
    }

    public void DispatchSnowplowNow()
    {
        _snowplow.DispatchNow(_canvasWidth, _groundSnow, _windowTracker.ActiveWindows, _rng);
    }

    public void TriggerSantaSleighNow()
    {
        _santaSleigh.TriggerNow(_canvasWidth, _canvasHeight, _rng);
    }

    /// <summary>
    /// 60fps 物理更新主入口。
    /// </summary>
    public void Update(
        float dt,
        float mouseX,
        float mouseY,
        float mouseVx,
        float mouseVy,
        bool leftDown,
        bool leftClickTriggered,
        bool ctrlLeftClickTriggered,
        bool altLeftClickTriggered)
    {
        dt = Math.Clamp(dt, 0.001f, 0.05f);
        _windTime += dt;

        // 轻微周期性自然微风
        float windMultiplier = Intensity == SnowIntensity.Blizzard ? 2.4f : (Intensity == SnowIntensity.Medium ? 1.1f : 0.65f);
        float globalWindX = (MathF.Sin(_windTime * 0.42f) * 24f + MathF.Sin(_windTime * 1.15f) * 10f) * windMultiplier;

        var activeWindows = _windowTracker.ActiveWindows;

        // 1. 更新飘雪粒子与碰撞积雪
        UpdateFlakes(dt, globalWindX, activeWindows);

        // 2. 更新雪崩/扫雪/喷雪飞溅粒子
        UpdateDebris(dt, globalWindX);

        // 3. 鼠标快速划过扫雪交互
        float mouseSpeedSq = mouseVx * mouseVx + mouseVy * mouseVy;
        if (mouseSpeedSq > 160f * 160f)
        {
            ApplyMouseSweep(mouseX, mouseY, mouseVx, mouseVy, activeWindows);
        }

        // 4. 鼠标交互：
        //    - Ctrl+左键：在任意积雪平台堆雪人
        //    - Alt+左键：在鼠标处亲手揉出一个大雪球并顺着鼠标方向推出去滚
        //    - 普通左键：点击雪人爆雪球 / 点击礼物盒拆礼物 / 点击左下角圣诞树加速转圈
        if (ctrlLeftClickTriggered)
        {
            _snowmen.TrySpawn(mouseX, mouseY, _groundSnow, activeWindows, WindowSnowEnabled, _rng, _spawnDebrisCallback);
        }
        else if (altLeftClickTriggered)
        {
            float launchVx = MathF.Abs(mouseVx) > 40f
                ? Math.Clamp(mouseVx * 0.45f, -260f, 260f)
                : ((float)_rng.NextDouble() - 0.5f) * 180f;
            _rollingBalls.Spawn(mouseX, mouseY, launchVx, -120f, 12.5f);
        }
        else if (leftClickTriggered)
        {
            bool handled = _santaSleigh.TryOpenGiftAt(mouseX, mouseY, _rng, _rollingBalls, _spawnDebrisCallback);
            if (!handled)
            {
                handled = _snowmen.TryPopAt(mouseX, mouseY, _rng, _rollingBalls, _spawnDebrisCallback);
            }
            if (!handled && ChristmasTreeEnabled)
            {
                _christmasTree.TryInteractAt(mouseX, mouseY, _rng, _spawnDebrisCallback);
            }
        }

        // 5. 自动推雪车更新（支持直接开上 Dock 栏铲雪并沿边缘滑落）
        _snowplow.Update(dt, SnowplowEnabled, _canvasWidth, _groundSnow, activeWindows, WindowSnowEnabled, _rng, _spawnDebrisCallback);

        // 6. 互动雪人更新（含推雪车靠近跳跃躲避 & 所在窗口关闭爆裂）
        _snowmen.Update(dt, _groundSnow, activeWindows, _snowplow, _rng, _rollingBalls, _spawnDebrisCallback);

        // 7. 可滚动大雪球物理更新（支持鼠标推动与滚落窗口边缘）
        _rollingBalls.Update(dt, _canvasWidth, _groundSnow, activeWindows, WindowSnowEnabled, mouseX, mouseY, mouseVx, mouseVy);

        // 8. 节日彩蛋：天空圣诞雪橇（沿途撒随机角度落地礼物盒，超时晃动自动炸开）& 左下角 5 层精细圣诞树
        _santaSleigh.Update(dt, SantaSleighEnabled, _canvasWidth, _canvasHeight, _groundSnow, activeWindows, WindowSnowEnabled, _rollingBalls, _rng, _spawnDebrisCallback);
        _christmasTree.Update(dt, ChristmasTreeEnabled);

        // 9. 萌系角色阵容（企鹅/白熊/驯鹿/精灵）AI、鼠标拎起拖动、爬梯子、滚雪球与打雪仗
        _characters.Update(
            dt,
            MiniCharactersEnabled,
            _canvasWidth,
            _groundSnow,
            activeWindows,
            WindowSnowEnabled,
            _snowmen,
            _rollingBalls,
            mouseX,
            mouseY,
            mouseVx,
            mouseVy,
            leftDown,
            leftClickTriggered && !ctrlLeftClickTriggered && !altLeftClickTriggered,
            _rng,
            _spawnDebrisCallback);

        // 10. 高度图平滑塌落（Cellular Automata 松弛）
        _groundSnow.Relax(taperEdges: false);
        if (WindowSnowEnabled)
        {
            for (int i = 0; i < activeWindows.Count; i++)
            {
                activeWindows[i].Heightmap.Relax(taperEdges: true);
            }
        }
    }

    /// <summary>
    /// SkiaSharp 渲染入口（严格零 GC 分配）。
    /// </summary>
    public void Render(SKCanvas canvas)
    {
        canvas.Clear(SKColors.Transparent);

        // 1. 远景飘雪
        DrawFlakesLayer(canvas, foreground: false);

        // 2. 天空圣诞雪橇彩蛋
        if (SantaSleighEnabled)
        {
            _santaSleigh.Draw(canvas);
        }

        // 3. 窗口/Dock 顶部彩灯串 + 奶油厚雪
        if (WindowSnowEnabled)
        {
            var activeWindows = _windowTracker.ActiveWindows;

            if (WindowLightsEnabled)
            {
                DrawWindowFairyLights(canvas, activeWindows);
            }

            _snowFillPath.Reset();
            _snowHighlightPath.Reset();

            for (int i = 0; i < activeWindows.Count; i++)
            {
                var win = activeWindows[i];
                if (win.Heightmap.HasSnow && win.VisibleTopSegments.Count > 0)
                {
                    win.Heightmap.AppendVisibleSegmentsToPaths(_snowFillPath, _snowHighlightPath, win.VisibleTopSegments);
                }
            }

            if (!_snowFillPath.IsEmpty)
            {
                DrawCreamySnowPaths(canvas);
            }
        }

        // 4. 屏幕底部（任务栏上方）奶油厚雪
        if (_groundSnow.HasSnow)
        {
            _snowFillPath.Reset();
            _snowHighlightPath.Reset();
            _groundSnow.AppendToPaths(_snowFillPath, _snowHighlightPath);

            if (!_snowFillPath.IsEmpty)
            {
                DrawCreamySnowPaths(canvas);
            }
        }

        // 5. 角落互动小圣诞树、雪人、雪橇撒落的礼物盒 & 可滚动大雪球
        _christmasTree.Draw(canvas, ChristmasTreeEnabled);
        _snowmen.Draw(canvas);
        _santaSleigh.DrawGifts(canvas);
        _rollingBalls.Draw(canvas);

        // 6. 萌系角色阵容 & 飞行雪球
        if (MiniCharactersEnabled)
        {
            _characters.Draw(canvas);
        }

        // 7. 自动推雪车
        if (SnowplowEnabled)
        {
            _snowplow.Draw(canvas);
        }

        // 8. 雪崩/扬雪/爆裂粒子
        DrawDebris(canvas);

        // 9. 近景六瓣冰晶飘雪
        DrawFlakesLayer(canvas, foreground: true);
    }

    private void DrawCreamySnowPaths(SKCanvas canvas)
    {
        // 底部柔和冷蓝投影层，增强奶油厚雪的立体蓬松感
        canvas.Save();
        canvas.Translate(0f, 2.2f);
        canvas.DrawPath(_snowFillPath, _snowShadowPaint);
        canvas.Restore();

        canvas.DrawPath(_snowFillPath, _snowFillPaint);
        canvas.DrawPath(_snowHighlightPath, _snowHighlightPaint);
    }

    private void DrawWindowFairyLights(SKCanvas canvas, IReadOnlyList<TrackedWindow> activeWindows)
    {
        const float bulbSpacing = 28f;
        for (int w = 0; w < activeWindows.Count; w++)
        {
            var win = activeWindows[w];
            float y = win.CanvasTop + 2f;
            var segs = win.VisibleTopSegments;

            for (int s = 0; s < segs.Count; s++)
            {
                var seg = segs[s];
                if (seg.Length < 40f) continue;

                canvas.DrawLine(seg.StartX + 4f, y, seg.EndX - 4f, y, _lightWirePaint);

                int idx = 0;
                for (float x = seg.StartX + 14f; x <= seg.EndX - 14f; x += bulbSpacing, idx++)
                {
                    var baseCol = FairyLightPalette[(idx + w) % FairyLightPalette.Length];
                    float twinkle = 0.62f + 0.38f * MathF.Sin(_windTime * 3.4f + idx * 1.15f + w);
                    byte glowAlpha = (byte)(twinkle * 115f);
                    byte coreAlpha = (byte)(180 + twinkle * 75f);

                    _lightGlowPaint.Color = new SKColor(baseCol.Red, baseCol.Green, baseCol.Blue, glowAlpha);
                    canvas.DrawCircle(x, y + 3.2f, 5.5f, _lightGlowPaint);

                    _lightBulbPaint.Color = new SKColor(baseCol.Red, baseCol.Green, baseCol.Blue, coreAlpha);
                    canvas.DrawCircle(x, y + 3.2f, 2.5f, _lightBulbPaint);
                }
            }
        }
    }

    private void UpdateFlakes(float dt, float globalWindX, IReadOnlyList<TrackedWindow> activeWindows)
    {
        float speedFactor = Intensity == SnowIntensity.Blizzard ? 1.55f : (Intensity == SnowIntensity.Light ? 0.85f : 1.0f);
        float depositScale = Intensity == SnowIntensity.Blizzard ? 1.35f : 1.0f;

        for (int i = 0; i < _activeFlakeCount; i++)
        {
            ref var f = ref _flakes[i];
            float prevY = f.Y;

            f.SwayPhase += f.SwayFreq * dt;
            f.Rotation += f.RotationSpeed * dt;
            if (f.Rotation >= 360f) f.Rotation -= 360f;
            else if (f.Rotation < 0f) f.Rotation += 360f;

            float swayVx = MathF.Sin(f.SwayPhase) * f.SwayAmp;

            f.X += (globalWindX * f.Depth + swayVx) * dt;
            f.Y += f.FallSpeed * speedFactor * dt;

            // 水平环绕
            if (f.X < -10f) f.X += _canvasWidth + 20f;
            else if (f.X > _canvasWidth + 10f) f.X -= _canvasWidth + 20f;

            // 窗口顶部碰撞检测（仅中近景雪花落在窗口上，避免视觉杂乱）
            bool landed = false;
            if (WindowSnowEnabled && f.Depth >= 0.48f)
            {
                for (int w = 0; w < activeWindows.Count; w++)
                {
                    var win = activeWindows[w];
                    float topY = win.CanvasTop;
                    if (prevY > topY + 2f || f.Y < topY - 14f)
                    {
                        continue;
                    }

                    // 检查是否处于该窗口未被遮挡的顶边线段内
                    var segs = win.VisibleTopSegments;
                    for (int s = 0; s < segs.Count; s++)
                    {
                        var seg = segs[s];
                        if (f.X < seg.StartX || f.X > seg.EndX) continue;

                        float snowSurfaceY = win.Heightmap.GetSnowTopY(f.X);
                        if (f.Y >= snowSurfaceY)
                        {
                            win.Heightmap.Deposit(f.X, (0.45f + f.Radius * 0.22f) * depositScale);
                            RespawnFlake(ref f, randomY: false);
                            landed = true;
                            break;
                        }
                    }

                    if (landed) break;
                }
            }

            if (landed) continue;

            // 屏幕底部（任务栏上方）碰撞积雪
            float groundTopY = _groundSnow.GetSnowTopY(f.X);
            if (f.Y >= groundTopY)
            {
                _groundSnow.Deposit(f.X, (0.55f + f.Radius * 0.26f) * depositScale);
                RespawnFlake(ref f, randomY: false);
            }
        }
    }

    private void UpdateDebris(float dt, float globalWindX)
    {
        for (int i = 0; i < MaxDebris; i++)
        {
            if (!_debris[i].Active) continue;

            ref var d = ref _debris[i];
            d.Life -= dt;
            if (d.Life <= 0f)
            {
                d.Active = false;
                continue;
            }

            d.Vx += (globalWindX * 0.35f - d.Vx * 1.15f) * dt;
            d.Vy += DebrisGravity * dt;
            d.X += d.Vx * dt;
            d.Y += d.Vy * dt;

            if (d.X < -20f || d.X > _canvasWidth + 20f)
            {
                d.Active = false;
                continue;
            }

            // 落回地面并重新堆回底部积雪
            if (d.Y >= _groundSnow.GetSnowTopY(d.X))
            {
                if (d.CanDepositOnGround)
                {
                    _groundSnow.Deposit(d.X, d.Radius * 0.32f);
                }
                d.Active = false;
            }
        }
    }

    private void ApplyMouseSweep(
        float mouseX,
        float mouseY,
        float mouseVx,
        float mouseVy,
        IReadOnlyList<TrackedWindow> activeWindows)
    {
        const float sweepRadius = 32f;
        float speed = MathF.Sqrt(mouseVx * mouseVx + mouseVy * mouseVy);
        float strength = Math.Clamp(speed / 550f, 0.4f, 2.2f);

        // 1. 扫屏幕底部雪堆
        if (mouseY >= _groundSurfaceY - GroundMaxSnowHeight - 24f && mouseY <= _groundSurfaceY + 18f)
        {
            SweepHeightmap(_groundSnow, mouseX, mouseY, sweepRadius, mouseVx, mouseVy, strength);
        }

        // 2. 扫可见窗口顶部积雪
        if (WindowSnowEnabled)
        {
            for (int i = 0; i < activeWindows.Count; i++)
            {
                var win = activeWindows[i];
                if (!win.Heightmap.HasSnow) continue;

                if (mouseY >= win.CanvasTop - WindowMaxSnowHeight - 20f && mouseY <= win.CanvasTop + 16f &&
                    mouseX >= win.CanvasLeft - sweepRadius && mouseX <= win.CanvasRight + sweepRadius)
                {
                    SweepHeightmap(win.Heightmap, mouseX, mouseY, sweepRadius * 0.85f, mouseVx, mouseVy, strength);
                }
            }
        }
    }

    private void SweepHeightmap(
        SnowHeightmap map,
        float mouseX,
        float mouseY,
        float radius,
        float mouseVx,
        float mouseVy,
        float strength)
    {
        int startCell = Math.Clamp(map.WorldXToCell(mouseX - radius), 0, Math.Max(0, map.CellCount - 1));
        int endCell = Math.Clamp(map.WorldXToCell(mouseX + radius), 0, Math.Max(0, map.CellCount - 1));

        for (int c = startCell; c <= endCell; c++)
        {
            float cellH = map.GetCellHeight(c);
            if (cellH <= 0.4f) continue;

            float cx = map.GetCellWorldX(c);
            float distX = MathF.Abs(cx - mouseX);
            if (distX > radius) continue;

            float snowTopY = map.SurfaceY - cellH;
            if (mouseY < snowTopY - 10f || mouseY > map.SurfaceY + 4f) continue;

            float falloff = 1f - distX / radius;
            float removed = map.RemoveAtCell(c, 3.2f * strength * falloff);
            if (removed > 0.35f && _rng.NextDouble() < 0.55)
            {
                float vx = Math.Clamp(mouseVx * 0.32f, -260f, 260f) + ((float)_rng.NextDouble() - 0.5f) * 70f;
                float vy = Math.Clamp(mouseVy * 0.18f, -180f, 40f) - (65f + (float)_rng.NextDouble() * 95f);
                SpawnDebrisInternal(cx, snowTopY, vx, vy, 1.6f + (float)_rng.NextDouble() * 2.0f, 1.3f, canDeposit: false);
            }
        }
    }

    /// <summary>
    /// 窗口移动超过 5px 或关闭时触发的雪崩事件：将旧窗口顶部的积雪转化为散落雪粒。
    /// </summary>
    private void HandleWindowAvalanche(SnowHeightmap oldMap, float windowDx, float windowDy)
    {
        int count = oldMap.CellCount;
        // 步进采样，保证高密度积雪也能流畅控制粒子数
        int step = count > 240 ? 2 : 1;
        for (int i = 0; i < count; i += step)
        {
            float h = oldMap.GetCellHeight(i);
            if (h < 0.8f) continue;

            float cx = oldMap.GetCellWorldX(i);
            int particlesHere = Math.Clamp((int)(h * 0.25f) + 1, 1, 3);
            for (int p = 0; p < particlesHere; p++)
            {
                float py = oldMap.SurfaceY - (float)_rng.NextDouble() * h;
                float vx = Math.Clamp(windowDx * 2.2f, -140f, 140f) + ((float)_rng.NextDouble() - 0.5f) * 90f;
                float vy = Math.Clamp(windowDy * 1.4f, -80f, 80f) - (15f + (float)_rng.NextDouble() * 55f);
                float radius = 1.6f + (float)_rng.NextDouble() * 2.2f;
                SpawnDebrisInternal(cx, py, vx, vy, radius, 2.6f, canDeposit: true);
            }
        }
    }

    private void SpawnSprayDebris(float x, float y, float vx, float vy, float radius)
    {
        SpawnDebrisInternal(x, y, vx, vy, radius, 1.45f, canDeposit: false);
    }

    private void SpawnDebrisInternal(
        float x,
        float y,
        float vx,
        float vy,
        float radius,
        float maxLife,
        bool canDeposit)
    {
        // 环形游标 O(1) 复用对象池槽位
        ref var d = ref _debris[_debrisCursor];
        _debrisCursor = (_debrisCursor + 1) % MaxDebris;

        d.Active = true;
        d.X = x;
        d.Y = y;
        d.Vx = vx;
        d.Vy = vy;
        d.Radius = radius;
        d.Life = maxLife;
        d.MaxLife = maxLife;
        d.CanDepositOnGround = canDeposit;
    }

    private void RespawnFlake(ref Snowflake f, bool randomY)
    {
        float depth = 0.32f + (float)_rng.NextDouble() * 0.68f;
        f.Depth = depth;
        f.X = (float)_rng.NextDouble() * _canvasWidth;
        f.Y = randomY ? (float)_rng.NextDouble() * _groundSurfaceY : -(12f + (float)_rng.NextDouble() * 44f);
        // 远景为柔和微粒，中近景为精致六瓣雪花（直径约 6~18px）
        f.Radius = depth < 0.50f
            ? 1.5f + depth * 2.4f
            : 3.4f + (depth - 0.50f) * 11.2f;
        f.FallSpeed = 28f + depth * 58f + (float)_rng.NextDouble() * 14f;
        f.SwayPhase = (float)(_rng.NextDouble() * Math.PI * 2);
        f.SwayFreq = 0.85f + (float)_rng.NextDouble() * 1.25f;
        f.SwayAmp = 12f + depth * 24f;
        f.Rotation = (float)(_rng.NextDouble() * 360.0);
        f.RotationSpeed = ((float)_rng.NextDouble() - 0.5f) * (28f + depth * 44f);
        f.SpriteIndex = (byte)_rng.Next(_crystalSprites.Length);
        f.Alpha = (byte)(125 + depth * 125f);
    }

    private void DrawFlakesLayer(SKCanvas canvas, bool foreground)
    {
        for (int i = 0; i < _activeFlakeCount; i++)
        {
            ref readonly var f = ref _flakes[i];
            bool isFg = f.Depth >= 0.65f;
            if (isFg != foreground) continue;

            if (f.Depth < 0.50f)
            {
                // 远景：极简柔光微粒，营造空气景深
                _flakeGlowPaint.Color = new SKColor(210, 236, 255, (byte)(f.Alpha * 0.30f));
                canvas.DrawCircle(f.X, f.Y, f.Radius * 1.9f, _flakeGlowPaint);

                _flakeCorePaint.Color = new SKColor(248, 253, 255, f.Alpha);
                canvas.DrawCircle(f.X, f.Y, f.Radius, _flakeCorePaint);
            }
            else
            {
                // 中近景：程序化六瓣冰晶雪花 + 缓慢自转
                var sprite = _crystalSprites[f.SpriteIndex];
                float half = f.Radius;
                _spritePaint.Color = new SKColor(255, 255, 255, f.Alpha);

                canvas.Save();
                canvas.Translate(f.X, f.Y);
                canvas.RotateDegrees(f.Rotation);
                canvas.DrawImage(sprite, new SKRect(-half, -half, half, half), _spritePaint);
                canvas.Restore();
            }
        }
    }

    /// <summary>
    /// 启动时一次性用 SkiaSharp 程序化预渲染 4 种精致六瓣冰晶雪花，
    /// 兼顾真实结晶美感与渲染帧零 GC、低 CPU 占用。
    /// </summary>
    private static SKImage[] BuildProceduralSnowflakeSprites()
    {
        const int size = 64;
        const float c = size * 0.5f;
        var sprites = new SKImage[4];

        using var glowPaint = new SKPaint
        {
            Color = new SKColor(186, 224, 255, 88),
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6f)
        };

        using var armPaint = new SKPaint
        {
            Color = new SKColor(250, 253, 255, 245),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };

        using var edgePaint = new SKPaint
        {
            Color = new SKColor(196, 228, 255, 200),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round
        };

        using var centerPaint = new SKPaint
        {
            Color = new SKColor(255, 255, 255, 240),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        for (int variant = 0; variant < sprites.Length; variant++)
        {
            var info = new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            // 中心冷色柔光底晕
            canvas.DrawCircle(c, c, 15f, glowPaint);

            for (int k = 0; k < 6; k++)
            {
                canvas.Save();
                canvas.Translate(c, c);
                canvas.RotateDegrees(k * 60f);

                float mainLen = variant switch
                {
                    0 => 24f,
                    1 => 23f,
                    2 => 22f,
                    _ => 21f
                };

                // 冷色外缘微光
                edgePaint.StrokeWidth = variant == 2 ? 3.2f : 2.6f;
                canvas.DrawLine(0f, 0f, 0f, -mainLen, edgePaint);

                // 主冰晶轴
                armPaint.StrokeWidth = variant == 2 ? 2.1f : 1.8f;
                canvas.DrawLine(0f, 0f, 0f, -mainLen, armPaint);

                if (variant == 0)
                {
                    // 经典树枝六瓣结晶（双层对称分叉）
                    armPaint.StrokeWidth = 1.45f;
                    DrawSymmetricBranch(canvas, -9.5f, 6.2f, 52f, armPaint);
                    DrawSymmetricBranch(canvas, -16.5f, 5.4f, 48f, armPaint);
                    canvas.DrawCircle(0f, -mainLen, 1.4f, centerPaint);
                }
                else if (variant == 1)
                {
                    // 星芒棱晶型（三层细密结晶分叉）
                    armPaint.StrokeWidth = 1.35f;
                    DrawSymmetricBranch(canvas, -7.5f, 4.8f, 56f, armPaint);
                    DrawSymmetricBranch(canvas, -13.5f, 6.4f, 46f, armPaint);
                    DrawSymmetricBranch(canvas, -19.0f, 3.6f, 44f, armPaint);
                }
                else if (variant == 2)
                {
                    // 优雅冰花型（六角冰环 + 羽状末端）
                    armPaint.StrokeWidth = 1.55f;
                    canvas.DrawLine(-4.2f, -7.2f, 4.2f, -7.2f, armPaint);
                    DrawSymmetricBranch(canvas, -14.0f, 6.2f, 50f, armPaint);
                    canvas.DrawCircle(0f, -mainLen + 1.0f, 1.9f, centerPaint);
                }
                else
                {
                    // 极简星晶型（轻盈小雪花）
                    armPaint.StrokeWidth = 1.5f;
                    DrawSymmetricBranch(canvas, -11.5f, 5.8f, 50f, armPaint);
                    DrawSymmetricBranch(canvas, -16.8f, 3.4f, 45f, armPaint);
                }

                canvas.Restore();
            }

            // 晶核高光点
            canvas.DrawCircle(c, c, 2.4f, centerPaint);
            sprites[variant] = surface.Snapshot();
        }

        return sprites;
    }

    private static void DrawSymmetricBranch(SKCanvas canvas, float yPos, float len, float angleDeg, SKPaint paint)
    {
        float rad = angleDeg * (MathF.PI / 180f);
        float dx = MathF.Sin(rad) * len;
        float dy = -MathF.Cos(rad) * len;
        canvas.DrawLine(0f, yPos, dx, yPos + dy, paint);
        canvas.DrawLine(0f, yPos, -dx, yPos + dy, paint);
    }

    private void DrawDebris(SKCanvas canvas)
    {
        for (int i = 0; i < MaxDebris; i++)
        {
            ref readonly var d = ref _debris[i];
            if (!d.Active) continue;

            float lifeRatio = Math.Clamp(d.Life / d.MaxLife, 0f, 1f);
            byte alpha = (byte)(lifeRatio * 235f);
            _debrisPaint.Color = new SKColor(244, 250, 255, alpha);
            canvas.DrawCircle(d.X, d.Y, d.Radius, _debrisPaint);
        }
    }

    public void Dispose()
    {
        for (int i = 0; i < _crystalSprites.Length; i++)
        {
            _crystalSprites[i].Dispose();
        }
        _spritePaint.Dispose();
        _snowplow.Dispose();
        _snowmen.Dispose();
        _rollingBalls.Dispose();
        _santaSleigh.Dispose();
        _christmasTree.Dispose();
        _characters.Dispose();
        _flakeGlowPaint.Dispose();
        _flakeCorePaint.Dispose();
        _debrisPaint.Dispose();
        _snowShadowPaint.Dispose();
        _snowFillPaint.Dispose();
        _snowHighlightPaint.Dispose();
        _lightWirePaint.Dispose();
        _lightGlowPaint.Dispose();
        _lightBulbPaint.Dispose();
        _snowFillPath.Dispose();
        _snowHighlightPath.Dispose();
    }
}
