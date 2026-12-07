using SkiaSharp;
using SnowDesktop.Core;

namespace SnowDesktop.Entities;

/// <summary>
/// 节日彩蛋：天空飞过的圣诞老人雪橇与奔跑驯鹿队，沿途向下撒五颜六色的小礼物盒（可落地弹跳、可左键拆开爆雪花）。
/// 全程固定数组对象池与复用画笔，渲染帧严格零 GC 分配。
/// </summary>
internal sealed class SantaSleigh : IDisposable
{
    private const float SpeedPxPerSec = 175f;
    private const float TotalLength = 210f;
    private const int MaxGifts = 24;
    private const int MaxSurprises = 72;
    private const float GiftGravity = 340f;

    private enum SurpriseKind : byte
    {
        Confetti = 0, // 五彩旋转彩纸烟花
        Star = 1,     // 飘浮发光暖金小星星
        Heart = 2     // 飘浮上升粉红小爱心
    }

    private struct SurpriseParticle
    {
        public bool Active;
        public SurpriseKind Kind;
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float Angle;
        public float AngularVel;
        public float Size;
        public float Life;
        public float MaxLife;
        public byte ColorIdx;
    }

    private static readonly SKColor[] SurprisePalette =
    {
        new(255, 86, 102, 252),  // 莓果红
        new(255, 214, 72, 252),  // 暖金黄
        new(78, 224, 152, 252),  // 薄荷绿
        new(96, 194, 255, 252),  // 天空蓝
        new(255, 134, 198, 252)  // 樱花粉
    };

    private struct DroppedGift
    {
        public bool Active;
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float Size;
        public float Angle;
        public float AngularVel;
        public float Life;
        public byte ColorIndex;
        public bool Grounded;
    }

    private static readonly SKColor[] GiftPalette =
    {
        new(226, 66, 78, 252),   // 圣诞红
        new(68, 148, 226, 252),  // 冰雪蓝
        new(66, 174, 118, 252),  // 松树绿
        new(166, 98, 218, 252)   // 糖果紫
    };

    private readonly DroppedGift[] _gifts = new DroppedGift[MaxGifts];
    private readonly SurpriseParticle[] _surprises = new SurpriseParticle[MaxSurprises];
    private int _giftCursor;
    private int _surpriseCursor;

    private bool _active;
    private float _x;
    private float _baseY;
    private float _phase;
    private int _direction = 1;
    private float _nextSpawnTimer = 18f;
    private float _giftDropTimer;

    private readonly SKPaint _sleighRedPaint;
    private readonly SKPaint _goldPaint;
    private readonly SKPaint _runnerPaint;
    private readonly SKPaint _sackPaint;
    private readonly SKPaint _santaSuitPaint;
    private readonly SKPaint _whiteFurPaint;
    private readonly SKPaint _skinPaint;
    private readonly SKPaint _deerBrownPaint;
    private readonly SKPaint _deerAntlerPaint;
    private readonly SKPaint _rudolphNosePaint;
    private readonly SKPaint _noseGlowPaint;
    private readonly SKPaint _reinPaint;
    private readonly SKPaint _giftBoxPaint;
    private readonly SKPaint _giftRibbonPaint;
    private readonly SKPaint _giftOutlinePaint;
    private readonly SKPaint _surprisePaint;
    private readonly SKPath _sleighBodyPath = new();
    private readonly SKPath _runnerPath = new();
    private readonly SKPath _surprisePath = new();

    public bool IsActive => _active;

    public SantaSleigh()
    {
        _sleighRedPaint = new SKPaint { Color = new SKColor(206, 44, 54, 250), IsAntialias = true, Style = SKPaintStyle.Fill };
        _goldPaint = new SKPaint { Color = new SKColor(246, 198, 78, 250), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.0f, StrokeCap = SKStrokeCap.Round };
        _runnerPaint = new SKPaint { Color = new SKColor(242, 202, 92, 248), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.6f, StrokeCap = SKStrokeCap.Round };
        _sackPaint = new SKPaint { Color = new SKColor(172, 118, 66, 250), IsAntialias = true, Style = SKPaintStyle.Fill };
        _santaSuitPaint = new SKPaint { Color = new SKColor(220, 46, 56, 252), IsAntialias = true, Style = SKPaintStyle.Fill };
        _whiteFurPaint = new SKPaint { Color = new SKColor(250, 252, 255, 252), IsAntialias = true, Style = SKPaintStyle.Fill };
        _skinPaint = new SKPaint { Color = new SKColor(255, 224, 198, 252), IsAntialias = true, Style = SKPaintStyle.Fill };
        _deerBrownPaint = new SKPaint { Color = new SKColor(168, 114, 68, 250), IsAntialias = true, Style = SKPaintStyle.Fill };
        _deerAntlerPaint = new SKPaint { Color = new SKColor(102, 68, 42, 245), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, StrokeCap = SKStrokeCap.Round };
        _rudolphNosePaint = new SKPaint { Color = new SKColor(255, 62, 68, 255), IsAntialias = true, Style = SKPaintStyle.Fill };
        _noseGlowPaint = new SKPaint
        {
            Color = new SKColor(255, 96, 86, 120),
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5f)
        };
        _reinPaint = new SKPaint { Color = new SKColor(246, 212, 118, 200), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f };
        _giftBoxPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        _giftRibbonPaint = new SKPaint { Color = new SKColor(250, 216, 92, 252), IsAntialias = true, Style = SKPaintStyle.Fill };
        _giftOutlinePaint = new SKPaint { Color = new SKColor(42, 48, 62, 140), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f };
        _surprisePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
    }

    public void ClearGifts()
    {
        Array.Clear(_gifts, 0, _gifts.Length);
        Array.Clear(_surprises, 0, _surprises.Length);
        _giftCursor = 0;
        _surpriseCursor = 0;
    }

    public bool TryOpenGiftAt(
        float mouseX,
        float mouseY,
        Random rng,
        RollingSnowballManager rollingBalls,
        Action<float, float, float, float, float> spawnBurst)
    {
        for (int i = 0; i < MaxGifts; i++)
        {
            if (!_gifts[i].Active) continue;
            ref var g = ref _gifts[i];
            float dx = mouseX - g.X;
            float dy = mouseY - g.Y;
            // 放宽命中半径，无论空中飘落还是落地都能轻松点爆
            float hitR = g.Size * 0.85f + 20f;
            if (dx * dx + dy * dy <= hitR * hitR)
            {
                ExplodeGift(ref g, rng, rollingBalls, spawnBurst);
                return true;
            }
        }
        return false;
    }

    private void ExplodeGift(
        ref DroppedGift g,
        Random rng,
        RollingSnowballManager rollingBalls,
        Action<float, float, float, float, float> spawnBurst)
    {
        for (int p = 0; p < 12; p++)
        {
            float a = (float)(rng.NextDouble() * Math.PI * 2);
            float spd = 55f + (float)rng.NextDouble() * 125f;
            spawnBurst(g.X, g.Y, MathF.Cos(a) * spd, MathF.Sin(a) * spd - 65f, 1.8f + (float)rng.NextDouble() * 2.2f);
        }

        // 多重随机小惊喜池：
        // 10% 概率变出滚动大雪球；35% 五彩彩纸烟花；30% 升空暖金小星星；25% 飘浮粉红小爱心
        double roll = rng.NextDouble();
        if (roll < 0.10)
        {
            rollingBalls.Spawn(g.X, g.Y - 4f, ((float)rng.NextDouble() - 0.5f) * 165f, -195f, 11.5f);
        }
        else if (roll < 0.45)
        {
            // 五彩节日彩纸烟花
            for (int i = 0; i < 16; i++)
            {
                float a = (float)(rng.NextDouble() * Math.PI * 2);
                float spd = 70f + (float)rng.NextDouble() * 150f;
                SpawnSurprise(SurpriseKind.Confetti, g.X, g.Y, MathF.Cos(a) * spd, MathF.Sin(a) * spd - 110f, 4.5f + (float)rng.NextDouble() * 3.0f, 1.8f, (byte)rng.Next(SurprisePalette.Length), rng);
            }
        }
        else if (roll < 0.75)
        {
            // 升空闪烁暖金小星星
            for (int i = 0; i < 7; i++)
            {
                float vx = ((float)rng.NextDouble() - 0.5f) * 85f;
                float vy = -(55f + (float)rng.NextDouble() * 65f);
                SpawnSurprise(SurpriseKind.Star, g.X + ((float)rng.NextDouble() - 0.5f) * 14f, g.Y - 4f, vx, vy, 6.2f + (float)rng.NextDouble() * 3.5f, 2.2f, 1, rng);
            }
        }
        else
        {
            // 飘浮粉红小爱心气泡
            for (int i = 0; i < 6; i++)
            {
                float vx = ((float)rng.NextDouble() - 0.5f) * 70f;
                float vy = -(48f + (float)rng.NextDouble() * 58f);
                SpawnSurprise(SurpriseKind.Heart, g.X + ((float)rng.NextDouble() - 0.5f) * 14f, g.Y - 4f, vx, vy, 5.8f + (float)rng.NextDouble() * 2.8f, 2.4f, 4, rng);
            }
        }

        g.Active = false;
    }

    private void SpawnSurprise(
        SurpriseKind kind,
        float x,
        float y,
        float vx,
        float vy,
        float size,
        float life,
        byte colorIdx,
        Random rng)
    {
        ref var s = ref _surprises[_surpriseCursor];
        _surpriseCursor = (_surpriseCursor + 1) % MaxSurprises;

        s.Active = true;
        s.Kind = kind;
        s.X = x;
        s.Y = y;
        s.Vx = vx;
        s.Vy = vy;
        s.Angle = (float)(rng.NextDouble() * 360.0);
        s.AngularVel = ((float)rng.NextDouble() - 0.5f) * 260f;
        s.Size = size;
        s.Life = life;
        s.MaxLife = life;
        s.ColorIdx = colorIdx;
    }

    public void TriggerNow(float canvasWidth, float canvasHeight, Random rng)
    {
        if (_active) return;
        Launch(canvasWidth, canvasHeight, rng);
    }

    public void Update(
        float dt,
        bool enabled,
        float canvasWidth,
        float canvasHeight,
        SnowHeightmap groundSnow,
        IReadOnlyList<TrackedWindow> activeWindows,
        bool windowSnowEnabled,
        RollingSnowballManager rollingBalls,
        Random rng,
        Action<float, float, float, float, float> spawnBurst)
    {
        UpdateDroppedGifts(dt, canvasWidth, groundSnow, activeWindows, windowSnowEnabled, rollingBalls, rng, spawnBurst);
        UpdateSurprises(dt);

        if (!enabled)
        {
            _active = false;
            return;
        }

        if (!_active)
        {
            _nextSpawnTimer -= dt;
            if (_nextSpawnTimer <= 0f)
            {
                Launch(canvasWidth, canvasHeight, rng);
            }
            return;
        }

        _x += _direction * SpeedPxPerSec * dt;
        _phase += dt * 4.2f;

        // 沿途从雪橇礼袋往下撒五颜六色的小礼物盒
        _giftDropTimer -= dt;
        if (_giftDropTimer <= 0f && _x > 40f && _x < canvasWidth - 40f)
        {
            _giftDropTimer = 0.42f + (float)rng.NextDouble() * 0.36f;
            float curY = _baseY + MathF.Sin(_phase * 0.55f) * 26f;
            DropGift(_x - _direction * 22f, curY - 4f, rng);
        }

        if ((_direction == 1 && _x > canvasWidth + TotalLength) ||
            (_direction == -1 && _x < -TotalLength))
        {
            _active = false;
            _nextSpawnTimer = 42f + (float)rng.NextDouble() * 28f;
        }
    }

    private void DropGift(float x, float y, Random rng)
    {
        ref var g = ref _gifts[_giftCursor];
        _giftCursor = (_giftCursor + 1) % MaxGifts;

        g.Active = true;
        g.X = x;
        g.Y = y;
        g.Vx = -_direction * (15f + (float)rng.NextDouble() * 45f) + ((float)rng.NextDouble() - 0.5f) * 40f;
        g.Vy = -(25f + (float)rng.NextDouble() * 45f);
        g.Size = 20f + (float)rng.NextDouble() * 6f;
        g.Angle = ((float)rng.NextDouble() - 0.5f) * 30f;
        g.AngularVel = ((float)rng.NextDouble() - 0.5f) * 140f;
        g.Life = 8.5f + (float)rng.NextDouble() * 3.5f; // 落地停留约 8~12 秒后晃动自动炸开
        g.ColorIndex = (byte)rng.Next(GiftPalette.Length);
        g.Grounded = false;
    }

    private void UpdateDroppedGifts(
        float dt,
        float canvasWidth,
        SnowHeightmap groundSnow,
        IReadOnlyList<TrackedWindow> activeWindows,
        bool windowSnowEnabled,
        RollingSnowballManager rollingBalls,
        Random rng,
        Action<float, float, float, float, float> spawnBurst)
    {
        for (int i = 0; i < MaxGifts; i++)
        {
            if (!_gifts[i].Active) continue;

            ref var g = ref _gifts[i];
            g.Life -= dt;
            if (g.Life <= 0f)
            {
                // 超时自动惊喜炸开！
                ExplodeGift(ref g, rng, rollingBalls, spawnBurst);
                continue;
            }

            float half = g.Size * 0.5f;
            float prevBottom = g.Y + half;

            if (!g.Grounded)
            {
                g.Vy += GiftGravity * dt;
                g.Vx *= MathF.Pow(0.75f, dt);
                g.X += g.Vx * dt;
                g.Y += g.Vy * dt;
                g.Angle += g.AngularVel * dt;
            }
            // 落地后保持落地瞬间的随机自然倾角，不再强行旋转回正

            if (g.X < half || g.X > canvasWidth - half)
            {
                g.Vx = -g.Vx * 0.5f;
                g.X = Math.Clamp(g.X, half, canvasWidth - half);
            }

            float curBottom = g.Y + half;
            bool landed = false;

            // 检测落到可见窗口 / Dock / 灵动胶囊顶边
            if (windowSnowEnabled && g.Vy >= 0f)
            {
                for (int w = 0; w < activeWindows.Count; w++)
                {
                    var win = activeWindows[w];
                    if (prevBottom <= win.CanvasTop + 8f && curBottom >= win.CanvasTop &&
                        g.X >= win.CanvasLeft + 4f && g.X <= win.CanvasRight - 4f)
                    {
                        g.Y = win.CanvasTop - half;
                        if (g.Vy > 95f)
                        {
                            g.Vy = -g.Vy * 0.32f;
                            g.Vx *= 0.6f;
                        }
                        else
                        {
                            g.Vy = 0f;
                            g.Vx = 0f;
                            g.Grounded = true;
                        }
                        landed = true;
                        break;
                    }
                }
            }

            if (!landed && curBottom >= groundSnow.SurfaceY)
            {
                g.Y = groundSnow.SurfaceY - half;
                if (g.Vy > 95f)
                {
                    g.Vy = -g.Vy * 0.30f;
                    g.Vx *= 0.6f;
                }
                else
                {
                    g.Vy = 0f;
                    g.Vx = 0f;
                    g.Grounded = true;
                }
            }
        }
    }

    public void DrawGifts(SKCanvas canvas)
    {
        for (int i = 0; i < MaxGifts; i++)
        {
            if (!_gifts[i].Active) continue;
            ref readonly var g = ref _gifts[i];
            var baseCol = GiftPalette[g.ColorIndex];
            _giftBoxPaint.Color = new SKColor(baseCol.Red, baseCol.Green, baseCol.Blue, 252);
            _giftRibbonPaint.Color = new SKColor(250, 218, 92, 252);

            // 最后 1.6 秒即将自动炸开时：蓄力晃动 + 微微膨胀脉冲提示！
            float pulseScale = 1f;
            float preExplodeShake = 0f;
            if (g.Life < 1.6f)
            {
                float ratio = 1f - g.Life / 1.6f;
                pulseScale = 1f + ratio * 0.22f + MathF.Sin(g.Life * 32f) * 0.06f;
                preExplodeShake = MathF.Sin(g.Life * 48f) * 10f * ratio;
            }

            float half = g.Size * 0.5f;
            canvas.Save();
            canvas.Translate(g.X, g.Y);
            canvas.RotateDegrees(g.Angle + preExplodeShake);
            canvas.Scale(pulseScale, pulseScale);

            var rect = new SKRect(-half, -half + 1.5f, half, half);
            canvas.DrawRoundRect(rect, 3.0f, 3.0f, _giftBoxPaint);
            // 立体突出盒盖
            var lid = new SKRect(-half - 1.5f, -half - 1.2f, half + 1.5f, -half + 4.2f);
            canvas.DrawRoundRect(lid, 2.2f, 2.2f, _giftBoxPaint);
            canvas.DrawRect(new SKRect(-2.2f, -half - 1.2f, 2.2f, half), _giftRibbonPaint);
            canvas.DrawRect(new SKRect(-half, -1.8f, half, 2.0f), _giftRibbonPaint);
            canvas.DrawRoundRect(rect, 3.0f, 3.0f, _giftOutlinePaint);
            canvas.DrawRoundRect(lid, 2.2f, 2.2f, _giftOutlinePaint);
            // 精致双瓣蝴蝶结
            canvas.DrawOval(-3.4f, -half - 2.6f, 3.4f, 2.2f, _giftRibbonPaint);
            canvas.DrawOval(3.4f, -half - 2.6f, 3.4f, 2.2f, _giftRibbonPaint);

            canvas.Restore();
        }

        DrawSurprises(canvas);
    }

    private void UpdateSurprises(float dt)
    {
        for (int i = 0; i < MaxSurprises; i++)
        {
            if (!_surprises[i].Active) continue;
            ref var s = ref _surprises[i];
            s.Life -= dt;
            if (s.Life <= 0f)
            {
                s.Active = false;
                continue;
            }

            if (s.Kind == SurpriseKind.Confetti)
            {
                s.Vy += 260f * dt;
                s.Vx *= MathF.Pow(0.45f, dt);
            }
            else
            {
                // 星星与爱心轻盈上浮并伴随微风左右摆动
                s.Vx += MathF.Sin(s.Life * 6f + i) * 18f * dt;
                s.Vx *= MathF.Pow(0.65f, dt);
                s.Vy *= MathF.Pow(0.88f, dt);
            }

            s.X += s.Vx * dt;
            s.Y += s.Vy * dt;
            s.Angle += s.AngularVel * dt;
        }
    }

    private void DrawSurprises(SKCanvas canvas)
    {
        for (int i = 0; i < MaxSurprises; i++)
        {
            if (!_surprises[i].Active) continue;
            ref readonly var s = ref _surprises[i];
            float ratio = Math.Clamp(s.Life / s.MaxLife, 0f, 1f);
            byte alpha = (byte)(MathF.Min(1f, ratio * 1.4f) * 250f);
            var col = SurprisePalette[s.ColorIdx];
            _surprisePaint.Color = new SKColor(col.Red, col.Green, col.Blue, alpha);

            canvas.Save();
            canvas.Translate(s.X, s.Y);
            canvas.RotateDegrees(s.Angle);

            if (s.Kind == SurpriseKind.Confetti)
            {
                float w = s.Size;
                float h = s.Size * 0.55f;
                canvas.DrawRoundRect(new SKRect(-w * 0.5f, -h * 0.5f, w * 0.5f, h * 0.5f), 1.2f, 1.2f, _surprisePaint);
            }
            else if (s.Kind == SurpriseKind.Star)
            {
                _surprisePath.Reset();
                for (int k = 0; k < 10; k++)
                {
                    float r = (k % 2 == 0) ? s.Size : s.Size * 0.44f;
                    float rad = -MathF.PI * 0.5f + k * (MathF.PI / 5f);
                    float px = MathF.Cos(rad) * r;
                    float py = MathF.Sin(rad) * r;
                    if (k == 0) _surprisePath.MoveTo(px, py);
                    else _surprisePath.LineTo(px, py);
                }
                _surprisePath.Close();
                canvas.DrawPath(_surprisePath, _surprisePaint);
            }
            else
            {
                float r = s.Size * 0.45f;
                canvas.DrawCircle(-r * 0.7f, -r * 0.3f, r, _surprisePaint);
                canvas.DrawCircle(r * 0.7f, -r * 0.3f, r, _surprisePaint);
                _surprisePath.Reset();
                _surprisePath.MoveTo(-r * 1.65f, 0f);
                _surprisePath.LineTo(0f, r * 1.9f);
                _surprisePath.LineTo(r * 1.65f, 0f);
                _surprisePath.Close();
                canvas.DrawPath(_surprisePath, _surprisePaint);
            }

            canvas.Restore();
        }
    }

    public void Draw(SKCanvas canvas)
    {
        if (!_active) return;

        float curY = _baseY + MathF.Sin(_phase * 0.55f) * 26f;
        float pitch = MathF.Cos(_phase * 0.55f) * 5.5f;

        canvas.Save();
        canvas.Translate(_x, curY);
        if (_direction < 0)
        {
            canvas.Scale(-1f, 1f);
        }
        canvas.RotateDegrees(pitch);

        // 1. 驯鹿缰绳（连接雪橇前端与两只驯鹿）
        float deer1Bob = MathF.Sin(_phase * 2.1f) * 4.5f;
        float deer2Bob = MathF.Sin(_phase * 2.1f + 1.1f) * 4.5f;
        canvas.DrawLine(12f, -12f, 68f, -12f + deer1Bob, _reinPaint);
        canvas.DrawLine(68f, -12f + deer1Bob, 118f, -14f + deer2Bob, _reinPaint);

        // 2. 雪橇底座金色滑撬
        _runnerPath.Reset();
        _runnerPath.MoveTo(-44f, 6f);
        _runnerPath.LineTo(20f, 6f);
        _runnerPath.QuadTo(32f, 6f, 34f, -4f);
        canvas.DrawPath(_runnerPath, _runnerPaint);
        canvas.DrawLine(-32f, 6f, -32f, -2f, _goldPaint);
        canvas.DrawLine(6f, 6f, 6f, -2f, _goldPaint);

        // 3. 礼物大麻袋
        canvas.DrawOval(-26f, -13f, 13f, 11f, _sackPaint);

        // 4. 圣诞老人（红袍、白胡子、圣诞帽）
        canvas.DrawRoundRect(new SKRect(-14f, -22f, 2f, -6f), 6f, 6f, _santaSuitPaint);
        canvas.DrawCircle(-6f, -26f, 6.2f, _skinPaint);
        canvas.DrawOval(-3f, -22.5f, 5.4f, 4.2f, _whiteFurPaint); // 蓬松白胡子
        // 圣诞帽
        canvas.DrawRoundRect(new SKRect(-13f, -34f, 0f, -28f), 4f, 4f, _santaSuitPaint);
        canvas.DrawRoundRect(new SKRect(-12.5f, -30f, 0.5f, -27.2f), 1.5f, 1.5f, _whiteFurPaint);
        canvas.DrawCircle(-13.5f, -31.5f, 2.5f, _whiteFurPaint);

        // 5. 红色弧形雪橇车身与金边
        _sleighBodyPath.Reset();
        _sleighBodyPath.MoveTo(-42f, -14f);
        _sleighBodyPath.QuadTo(-40f, 0f, -26f, 0f);
        _sleighBodyPath.LineTo(12f, 0f);
        _sleighBodyPath.QuadTo(24f, 0f, 24f, -15f);
        _sleighBodyPath.QuadTo(16f, -10f, 6f, -10f);
        _sleighBodyPath.LineTo(-30f, -10f);
        _sleighBodyPath.Close();
        canvas.DrawPath(_sleighBodyPath, _sleighRedPaint);
        canvas.DrawPath(_sleighBodyPath, _goldPaint);

        // 6. 两只跃动奔跑的驯鹿（前一只带发光红鼻子鲁道夫）
        DrawReindeer(canvas, 68f, -6f + deer1Bob, _phase * 2.1f, isRudolph: false);
        DrawReindeer(canvas, 118f, -8f + deer2Bob, _phase * 2.1f + 1.1f, isRudolph: true);

        canvas.Restore();
    }

    private void DrawReindeer(SKCanvas canvas, float cx, float cy, float gallopPhase, bool isRudolph)
    {
        float legSwing = MathF.Sin(gallopPhase) * 7f;
        canvas.Save();
        canvas.Translate(cx, cy);

        // 四条奔跑小腿
        canvas.DrawLine(-8f, 2f, -12f - legSwing, 12f, _deerAntlerPaint);
        canvas.DrawLine(-4f, 2f, -6f + legSwing * 0.6f, 12f, _deerAntlerPaint);
        canvas.DrawLine(6f, 2f, 10f + legSwing, 11f, _deerAntlerPaint);
        canvas.DrawLine(9f, 2f, 14f - legSwing * 0.5f, 11f, _deerAntlerPaint);

        // 圆润身体 + 翘起的小尾巴
        canvas.DrawOval(0f, 0f, 12.5f, 6.2f, _deerBrownPaint);
        canvas.DrawCircle(-12.5f, -3.2f, 2.2f, _whiteFurPaint);

        // 脖颈与头部
        canvas.DrawRoundRect(new SKRect(7f, -11f, 13f, 0f), 3f, 3f, _deerBrownPaint);
        canvas.DrawOval(13f, -12f, 6.2f, 4.4f, _deerBrownPaint);

        // 小鹿角
        canvas.DrawLine(11f, -16f, 8f, -23f, _deerAntlerPaint);
        canvas.DrawLine(9.5f, -19.5f, 13f, -21.5f, _deerAntlerPaint);
        canvas.DrawLine(13f, -16f, 15f, -22.5f, _deerAntlerPaint);

        // 鲁道夫发光红鼻子
        if (isRudolph)
        {
            canvas.DrawCircle(19.5f, -12f, 5.0f, _noseGlowPaint);
            canvas.DrawCircle(19.2f, -12f, 2.2f, _rudolphNosePaint);
        }

        canvas.Restore();
    }

    private void Launch(float canvasWidth, float canvasHeight, Random rng)
    {
        _active = true;
        _direction = rng.Next(2) == 0 ? 1 : -1;
        _x = _direction == 1 ? -TotalLength : canvasWidth + TotalLength;
        _baseY = Math.Clamp(canvasHeight * (0.14f + (float)rng.NextDouble() * 0.18f), 90f, canvasHeight * 0.38f);
        _phase = 0f;
    }

    public void Dispose()
    {
        _sleighRedPaint.Dispose();
        _goldPaint.Dispose();
        _runnerPaint.Dispose();
        _sackPaint.Dispose();
        _santaSuitPaint.Dispose();
        _whiteFurPaint.Dispose();
        _skinPaint.Dispose();
        _deerBrownPaint.Dispose();
        _deerAntlerPaint.Dispose();
        _rudolphNosePaint.Dispose();
        _noseGlowPaint.Dispose();
        _reinPaint.Dispose();
        _giftBoxPaint.Dispose();
        _giftRibbonPaint.Dispose();
        _giftOutlinePaint.Dispose();
        _surprisePaint.Dispose();
        _sleighBodyPath.Dispose();
        _runnerPath.Dispose();
        _surprisePath.Dispose();
    }
}
