using SkiaSharp;

namespace SnowDesktop.Entities;

/// <summary>
/// 高精细度左下角互动圣诞树（5 层波浪松枝 + 3D 螺旋金色灯带 + 24 颗发光彩球/灯泡 +
/// 拐杖糖挂饰 + 璀璨双层光晕树顶星 + 精美礼盒堆）。
/// 支持平滑 3D 自转，点击后 Q 弹蹦跳、加速旋转、自下而上触发流光波纹、抖落雪花并切换灯效主题。
/// 全程复用画笔与路径，渲染帧严格零 GC 分配。
/// </summary>
internal sealed class ChristmasTree : IDisposable
{
    private const int OrnamentCount = 24;
    private const int RibbonSamples = 42;
    private const float BaseSpinSpeed = 0.62f;

    private struct Ornament
    {
        public float LayerY;
        public float RadiusX;
        public float BaseAngle;
        public byte ColorIdx;
        public byte Kind; // 0=发光灯泡, 1=高光彩球, 2=拐杖糖/蝴蝶结装饰
    }

    private static readonly SKColor[][] LightThemes =
    {
        // 经典圣诞缤纷
        new SKColor[]
        {
            new(255, 82, 92, 255),
            new(255, 214, 72, 255),
            new(78, 212, 255, 255),
            new(255, 134, 206, 255)
        },
        // 暖金香槟烛光
        new SKColor[]
        {
            new(255, 230, 128, 255),
            new(255, 178, 68, 255),
            new(255, 248, 210, 255),
            new(244, 124, 76, 255)
        },
        // 冰雪极光蓝紫
        new SKColor[]
        {
            new(124, 224, 255, 255),
            new(228, 248, 255, 255),
            new(146, 152, 255, 255),
            new(112, 244, 212, 255)
        }
    };

    private readonly Ornament[] _ornaments = new Ornament[OrnamentCount];

    private float _x = 92f;
    private float _baseY = 1040f;
    private float _spinAngle;
    private float _spinBoost;
    private float _wavePulse = -1f; // 点击后自下而上的流光波纹 0..1
    private float _animTime;
    private float _squash;
    private float _squashVel;
    private float _giftHopY;
    private float _giftHopVy;
    private int _themeIndex;

    // 复用画笔与路径，渲染帧零 GC
    private readonly SKPaint _shadowPaint;
    private readonly SKPaint _potPaint;
    private readonly SKPaint _potRimPaint;
    private readonly SKPaint _trunkPaint;
    private readonly SKPaint _foliageShadowPaint;
    private readonly SKPaint _foliageMidPaint;
    private readonly SKPaint _foliageBrightPaint;
    private readonly SKPaint _snowCapPaint;
    private readonly SKPaint _snowShadowPaint;
    private readonly SKPaint _outlinePaint;
    private readonly SKPaint _ribbonGlowPaint;
    private readonly SKPaint _ribbonLinePaint;
    private readonly SKPaint _starOuterGlowPaint;
    private readonly SKPaint _starInnerGlowPaint;
    private readonly SKPaint _starPaint;
    private readonly SKPaint _ornamentGlowPaint;
    private readonly SKPaint _ornamentPaint;
    private readonly SKPaint _candyRedPaint;
    private readonly SKPaint _candyWhitePaint;
    private readonly SKPaint _giftRedPaint;
    private readonly SKPaint _giftBluePaint;
    private readonly SKPaint _giftGreenPaint;
    private readonly SKPaint _goldRibbonPaint;
    private readonly SKPath _tierPath = new();
    private readonly SKPath _snowPath = new();
    private readonly SKPath _garlandPath = new();
    private readonly SKPath _starPath = new();

    public ChristmasTree()
    {
        _shadowPaint = new SKPaint { Color = new SKColor(18, 36, 62, 74), IsAntialias = true, Style = SKPaintStyle.Fill };
        _potPaint = new SKPaint { Color = new SKColor(148, 62, 54, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _potRimPaint = new SKPaint { Color = new SKColor(238, 194, 86, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _trunkPaint = new SKPaint { Color = new SKColor(112, 70, 40, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _foliageShadowPaint = new SKPaint { Color = new SKColor(20, 86, 56, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _foliageMidPaint = new SKPaint { Color = new SKColor(34, 126, 78, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _foliageBrightPaint = new SKPaint { Color = new SKColor(58, 162, 102, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _snowCapPaint = new SKPaint { Color = new SKColor(248, 252, 255, 248), IsAntialias = true, Style = SKPaintStyle.Fill };
        _snowShadowPaint = new SKPaint { Color = new SKColor(182, 214, 244, 145), IsAntialias = true, Style = SKPaintStyle.Fill };
        _outlinePaint = new SKPaint { Color = new SKColor(16, 54, 38, 138), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.25f, StrokeJoin = SKStrokeJoin.Round };

        _ribbonGlowPaint = new SKPaint
        {
            Color = new SKColor(255, 224, 120, 95),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 4.2f,
            StrokeCap = SKStrokeCap.Round,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3.0f)
        };
        _ribbonLinePaint = new SKPaint
        {
            Color = new SKColor(255, 232, 146, 225),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.6f,
            StrokeCap = SKStrokeCap.Round
        };

        _starOuterGlowPaint = new SKPaint
        {
            Color = new SKColor(255, 222, 92, 115),
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 9.5f)
        };
        _starInnerGlowPaint = new SKPaint
        {
            Color = new SKColor(255, 248, 198, 220),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };
        _starPaint = new SKPaint { Color = new SKColor(255, 222, 74, 255), IsAntialias = true, Style = SKPaintStyle.Fill };

        _ornamentGlowPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4.8f)
        };
        _ornamentPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        _candyRedPaint = new SKPaint { Color = new SKColor(236, 62, 72, 254), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.4f, StrokeCap = SKStrokeCap.Round };
        _candyWhitePaint = new SKPaint { Color = new SKColor(252, 254, 255, 254), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, StrokeCap = SKStrokeCap.Round };

        _giftRedPaint = new SKPaint { Color = new SKColor(220, 62, 74, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _giftBluePaint = new SKPaint { Color = new SKColor(66, 144, 220, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _giftGreenPaint = new SKPaint { Color = new SKColor(58, 168, 112, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _goldRibbonPaint = new SKPaint { Color = new SKColor(250, 218, 96, 254), IsAntialias = true, Style = SKPaintStyle.Fill };

        InitOrnaments();
    }

    private void InitOrnaments()
    {
        for (int i = 0; i < OrnamentCount; i++)
        {
            float t = i / (float)(OrnamentCount - 1);
            float layerY = 26f + t * 94f;
            float radiusX = 42f * (1f - t * 0.80f);
            byte kind = (i % 6 == 4) ? (byte)2 : (byte)(i % 2);
            _ornaments[i] = new Ornament
            {
                LayerY = layerY,
                RadiusX = radiusX,
                BaseAngle = i * 1.18f,
                ColorIdx = (byte)(i % 4),
                Kind = kind
            };
        }
    }

    public void UpdatePosition(float canvasWidth, float groundSurfaceY)
    {
        _x = Math.Clamp(canvasWidth * 0.052f, 76f, 126f);
        _baseY = groundSurfaceY;
    }

    public bool TryInteractAt(
        float mouseX,
        float mouseY,
        Random rng,
        Action<float, float, float, float, float> spawnBurstParticle)
    {
        if (mouseX < _x - 56f || mouseX > _x + 56f || mouseY < _baseY - 146f || mouseY > _baseY + 10f)
        {
            return false;
        }

        _spinBoost = 8.4f;
        _wavePulse = 0f;
        _squash = 0.22f;
        _squashVel = -1.6f;
        _giftHopVy = -225f;
        _themeIndex = (_themeIndex + 1) % LightThemes.Length;

        for (int i = 0; i < 24; i++)
        {
            float h = 24f + (float)rng.NextDouble() * 112f;
            float spread = (1f - h / 145f) * 44f + 8f;
            float px = _x + ((float)rng.NextDouble() - 0.5f) * spread * 2f;
            float py = _baseY - h;
            float vx = (px - _x) * 2.8f + ((float)rng.NextDouble() - 0.5f) * 70f;
            float vy = -(70f + (float)rng.NextDouble() * 130f);
            spawnBurstParticle(px, py, vx, vy, 1.8f + (float)rng.NextDouble() * 2.3f);
        }

        return true;
    }

    public void Update(float dt, bool enabled)
    {
        if (!enabled) return;

        _animTime += dt;
        _spinAngle += (BaseSpinSpeed + _spinBoost) * dt;
        if (_spinAngle > MathF.PI * 200f) _spinAngle -= MathF.PI * 200f;

        if (_spinBoost > 0f)
        {
            _spinBoost = MathF.Max(0f, _spinBoost - dt * 2.7f);
        }

        if (_wavePulse >= 0f)
        {
            _wavePulse += dt * 1.45f;
            if (_wavePulse > 1.25f) _wavePulse = -1f;
        }

        float spring = -125f * _squash - 12f * _squashVel;
        _squashVel += spring * dt;
        _squash += _squashVel * dt;
        if (MathF.Abs(_squash) < 0.001f && MathF.Abs(_squashVel) < 0.005f)
        {
            _squash = 0f;
            _squashVel = 0f;
        }

        if (_giftHopY < 0f || _giftHopVy < 0f)
        {
            _giftHopVy += 780f * dt;
            _giftHopY += _giftHopVy * dt;
            if (_giftHopY > 0f)
            {
                _giftHopY = 0f;
                _giftHopVy = 0f;
            }
        }
    }

    public void Draw(SKCanvas canvas, bool enabled)
    {
        if (!enabled) return;

        float scaleX = 1f + _squash * 0.48f;
        float scaleY = 1f - _squash * 0.56f;
        float sway = MathF.Sin(_animTime * 1.8f) * 1.4f + (_spinBoost > 0.2f ? MathF.Sin(_animTime * 15f) * 2.6f : 0f);

        // 1. 树底柔和椭圆阴影
        canvas.DrawOval(_x, _baseY + 1.5f, 48f * scaleX, 7.5f, _shadowPaint);

        canvas.Save();
        canvas.Translate(_x, _baseY);
        canvas.Scale(scaleX, scaleY);
        canvas.RotateDegrees(sway);

        // 2. 圣诞树花盆底座与木质树干
        canvas.DrawRoundRect(new SKRect(-13f, -15f, 13f, 0f), 3.5f, 3.5f, _potPaint);
        canvas.DrawRoundRect(new SKRect(-15f, -17f, 15f, -12.5f), 2.2f, 2.2f, _potRimPaint);
        canvas.DrawRoundRect(new SKRect(-6.5f, -26f, 6.5f, -14f), 2f, 2f, _trunkPaint);

        // 3. 背面螺旋灯带与彩球
        DrawOrnamentsLayer(canvas, frontPass: false);

        // 4. 5 层细腻波浪松针树冠（从底到顶由深翠绿过渡至清亮松绿）
        DrawDetailedTier(canvas, baseY: -22f, topY: -56f, halfW: 48f, scallops: 5, _foliageShadowPaint);
        DrawDetailedTier(canvas, baseY: -44f, topY: -76f, halfW: 41f, scallops: 5, _foliageMidPaint);
        DrawDetailedTier(canvas, baseY: -65f, topY: -96f, halfW: 33f, scallops: 4, _foliageMidPaint);
        DrawDetailedTier(canvas, baseY: -84f, topY: -113f, halfW: 25f, scallops: 4, _foliageBrightPaint);
        DrawDetailedTier(canvas, baseY: -102f, topY: -130f, halfW: 16f, scallops: 3, _foliageBrightPaint);

        // 5. 正面 3D 螺旋金色流光灯丝
        DrawSpiralGarland(canvas);

        // 6. 正面 3D 环绕发光彩球、灯泡与拐杖糖
        DrawOrnamentsLayer(canvas, frontPass: true);

        // 7. 璀璨双层光晕树顶五角星
        float starScale = 1f + MathF.Sin(_animTime * 4.2f) * 0.08f + MathF.Min(0.35f, _spinBoost * 0.045f);
        float starRot = MathF.Sin(_spinAngle * 2f) * (_spinBoost > 0.3f ? 36f : 7f);
        canvas.Save();
        canvas.Translate(0f, -135f);
        canvas.RotateDegrees(starRot);
        canvas.Scale(starScale, starScale);
        canvas.DrawCircle(0f, 0f, 14f, _starOuterGlowPaint);
        DrawFivePointStar(canvas, 0f, 0f, 11.2f, 4.8f);
        canvas.DrawCircle(0f, 0f, 3.2f, _starInnerGlowPaint);
        canvas.Restore();

        canvas.Restore();

        // 8. 树脚 3 个错落有致的节日礼盒
        DrawGiftBox(canvas, _x - 31f, _baseY + _giftHopY, 20f, 17f, _giftRedPaint);
        DrawGiftBox(canvas, _x + 28f, _baseY + _giftHopY * 0.85f, 18f, 15f, _giftBluePaint);
        DrawGiftBox(canvas, _x + 12f, _baseY + _giftHopY * 0.65f, 13f, 12f, _giftGreenPaint);
    }

    private void DrawDetailedTier(SKCanvas canvas, float baseY, float topY, float halfW, int scallops, SKPaint paint)
    {
        _tierPath.Reset();
        _tierPath.MoveTo(0f, topY);
        _tierPath.QuadTo(halfW * 0.56f, (topY + baseY) * 0.54f, halfW, baseY);

        // 底部波浪状松针枝梢
        float segW = (halfW * 2f) / scallops;
        for (int i = 0; i < scallops; i++)
        {
            float sx = halfW - i * segW;
            float ex = sx - segW;
            float mx = (sx + ex) * 0.5f;
            _tierPath.QuadTo(mx, baseY + 6.5f, ex, baseY + 0.5f);
        }

        _tierPath.QuadTo(-halfW * 0.56f, (topY + baseY) * 0.54f, 0f, topY);
        _tierPath.Close();

        canvas.DrawPath(_tierPath, paint);
        canvas.DrawPath(_tierPath, _outlinePaint);

        // 每层松枝边缘的奶油积雪花边
        _snowPath.Reset();
        _snowPath.MoveTo(-halfW + 1.5f, baseY - 1.5f);
        for (int i = 0; i < scallops; i++)
        {
            float sx = -halfW + 1.5f + i * ((halfW * 2f - 3f) / scallops);
            float ex = -halfW + 1.5f + (i + 1) * ((halfW * 2f - 3f) / scallops);
            float mx = (sx + ex) * 0.5f;
            _snowPath.QuadTo(mx, baseY + 5.8f, ex, baseY + 0.2f);
        }
        _snowPath.QuadTo(halfW * 0.45f, baseY - 4.8f, 0f, baseY - 3.2f);
        _snowPath.QuadTo(-halfW * 0.45f, baseY - 4.8f, -halfW + 1.5f, baseY - 1.5f);
        _snowPath.Close();

        canvas.DrawPath(_snowPath, _snowShadowPaint);
        canvas.DrawPath(_snowPath, _snowCapPaint);
    }

    private void DrawSpiralGarland(SKCanvas canvas)
    {
        // 绘制 3D 环绕正面可见段的金色丝带灯串
        bool drawing = false;
        _garlandPath.Reset();

        for (int i = 0; i <= RibbonSamples; i++)
        {
            float t = i / (float)RibbonSamples;
            float angle = t * MathF.PI * 5.2f + _spinAngle;
            float depthSin = MathF.Sin(angle);

            if (depthSin >= -0.05f)
            {
                float r = 45f * (1f - t * 0.80f);
                float gx = MathF.Cos(angle) * r;
                float gy = -(26f + t * 98f) + depthSin * 4.5f;

                if (!drawing)
                {
                    _garlandPath.MoveTo(gx, gy);
                    drawing = true;
                }
                else
                {
                    _garlandPath.LineTo(gx, gy);
                }
            }
            else
            {
                drawing = false;
            }
        }

        if (!_garlandPath.IsEmpty)
        {
            canvas.DrawPath(_garlandPath, _ribbonGlowPaint);
            canvas.DrawPath(_garlandPath, _ribbonLinePaint);
        }
    }

    private void DrawOrnamentsLayer(SKCanvas canvas, bool frontPass)
    {
        var palette = LightThemes[_themeIndex];
        for (int i = 0; i < OrnamentCount; i++)
        {
            ref readonly var o = ref _ornaments[i];
            float angle = o.BaseAngle + _spinAngle;
            float depthSin = MathF.Sin(angle);
            bool isFront = depthSin >= 0f;
            if (isFront != frontPass) continue;

            float ox = MathF.Cos(angle) * o.RadiusX;
            float oy = -o.LayerY + depthSin * 3.8f;
            float depthScale = 0.76f + 0.28f * ((depthSin + 1f) * 0.5f);
            var col = palette[o.ColorIdx];

            // 点击后的流光波纹增强
            float normY = (o.LayerY - 26f) / 94f;
            float waveBoost = _wavePulse >= 0f ? MathF.Max(0f, 1f - MathF.Abs(normY - _wavePulse) * 4.5f) : 0f;

            if (o.Kind == 0)
            {
                float twinkle = 0.55f + 0.45f * MathF.Sin(_animTime * (4.4f + _spinBoost * 0.7f) + i * 1.25f);
                twinkle = MathF.Min(1f, twinkle + waveBoost * 0.5f);
                _ornamentGlowPaint.Color = new SKColor(col.Red, col.Green, col.Blue, (byte)(twinkle * 155f));
                canvas.DrawCircle(ox, oy, (5.8f + waveBoost * 3.2f) * depthScale, _ornamentGlowPaint);

                _ornamentPaint.Color = new SKColor(col.Red, col.Green, col.Blue, (byte)(190 + twinkle * 65f));
                canvas.DrawCircle(ox, oy, 2.7f * depthScale, _ornamentPaint);
                canvas.DrawCircle(ox, oy, 1.1f * depthScale, _snowCapPaint);
            }
            else if (o.Kind == 1)
            {
                _ornamentPaint.Color = col;
                float r = (4.2f + waveBoost * 1.2f) * depthScale;
                canvas.DrawCircle(ox, oy, r, _ornamentPaint);
                canvas.DrawCircle(ox - r * 0.34f, oy - r * 0.34f, r * 0.30f, _snowCapPaint);
                canvas.DrawCircle(ox, oy, r, _outlinePaint);
            }
            else
            {
                // 迷你拐杖糖挂饰
                canvas.Save();
                canvas.Translate(ox, oy);
                canvas.Scale(depthScale, depthScale);
                canvas.RotateDegrees(-18f);
                canvas.DrawLine(0f, -3f, 0f, 5.5f, _candyRedPaint);
                canvas.DrawArc(new SKRect(-4f, -6.5f, 0f, -2.5f), 0f, -180f, false, _candyRedPaint);
                canvas.DrawLine(0f, -1f, 0f, 3.5f, _candyWhitePaint);
                canvas.Restore();
            }
        }
    }

    private void DrawFivePointStar(SKCanvas canvas, float cx, float cy, float outerR, float innerR)
    {
        _starPath.Reset();
        for (int i = 0; i < 10; i++)
        {
            float r = (i % 2 == 0) ? outerR : innerR;
            float rad = -MathF.PI * 0.5f + i * (MathF.PI / 5f);
            float px = cx + MathF.Cos(rad) * r;
            float py = cy + MathF.Sin(rad) * r;
            if (i == 0) _starPath.MoveTo(px, py);
            else _starPath.LineTo(px, py);
        }
        _starPath.Close();
        canvas.DrawPath(_starPath, _starPaint);
    }

    private void DrawGiftBox(SKCanvas canvas, float cx, float bottomY, float w, float h, SKPaint boxPaint)
    {
        var rect = new SKRect(cx - w * 0.5f, bottomY - h, cx + w * 0.5f, bottomY);
        canvas.DrawRoundRect(rect, 2.8f, 2.8f, boxPaint);
        // 顶部立体盖子
        var lid = new SKRect(cx - w * 0.55f, bottomY - h - 2.2f, cx + w * 0.55f, bottomY - h + 3.2f);
        canvas.DrawRoundRect(lid, 2.0f, 2.0f, boxPaint);
        canvas.DrawRect(new SKRect(cx - 1.8f, bottomY - h - 2.2f, cx + 1.8f, bottomY), _goldRibbonPaint);
        canvas.DrawRect(new SKRect(cx - w * 0.5f, bottomY - h * 0.52f, cx + w * 0.5f, bottomY - h * 0.52f + 2.8f), _goldRibbonPaint);
        canvas.DrawRoundRect(rect, 2.8f, 2.8f, _outlinePaint);
        // 蝴蝶结
        canvas.DrawCircle(cx - 3.0f, bottomY - h - 3.6f, 2.5f, _goldRibbonPaint);
        canvas.DrawCircle(cx + 3.0f, bottomY - h - 3.6f, 2.5f, _goldRibbonPaint);
    }

    public void Dispose()
    {
        _shadowPaint.Dispose();
        _potPaint.Dispose();
        _potRimPaint.Dispose();
        _trunkPaint.Dispose();
        _foliageShadowPaint.Dispose();
        _foliageMidPaint.Dispose();
        _foliageBrightPaint.Dispose();
        _snowCapPaint.Dispose();
        _snowShadowPaint.Dispose();
        _outlinePaint.Dispose();
        _ribbonGlowPaint.Dispose();
        _ribbonLinePaint.Dispose();
        _starOuterGlowPaint.Dispose();
        _starInnerGlowPaint.Dispose();
        _starPaint.Dispose();
        _ornamentGlowPaint.Dispose();
        _ornamentPaint.Dispose();
        _candyRedPaint.Dispose();
        _candyWhitePaint.Dispose();
        _giftRedPaint.Dispose();
        _giftBluePaint.Dispose();
        _giftGreenPaint.Dispose();
        _goldRibbonPaint.Dispose();
        _tierPath.Dispose();
        _snowPath.Dispose();
        _garlandPath.Dispose();
        _starPath.Dispose();
    }
}
