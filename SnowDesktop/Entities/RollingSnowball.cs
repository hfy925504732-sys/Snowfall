using SkiaSharp;
using SnowDesktop.Core;

namespace SnowDesktop.Entities;

/// <summary>
/// 可滚动大雪球物理系统：支持鼠标推动、雪人爆裂散落、顺着窗口/Dock 边缘滚落到下方平台。
/// 固定容量结构体对象池，渲染帧严格零 GC 分配。
/// </summary>
internal sealed class RollingSnowballManager : IDisposable
{
    private const int MaxBalls = 24;
    private const float Gravity = 780f;

    private struct Snowball
    {
        public bool Active;
        public float X;
        public float Y;       // 球心 Y 坐标
        public float Vx;
        public float Vy;
        public float Radius;
        public float Rotation;
        public float Life;
        public bool Grounded;
    }

    private readonly Snowball[] _balls = new Snowball[MaxBalls];
    private int _cursor;

    private readonly SKPaint _bodyPaint;
    private readonly SKPaint _shadePaint;
    private readonly SKPaint _highlightPaint;
    private readonly SKPaint _outlinePaint;

    public RollingSnowballManager()
    {
        _bodyPaint = new SKPaint { Color = new SKColor(246, 250, 255, 250), IsAntialias = true, Style = SKPaintStyle.Fill };
        _shadePaint = new SKPaint { Color = new SKColor(196, 220, 244, 125), IsAntialias = true, Style = SKPaintStyle.Fill };
        _highlightPaint = new SKPaint { Color = new SKColor(255, 255, 255, 235), IsAntialias = true, Style = SKPaintStyle.Fill };
        _outlinePaint = new SKPaint
        {
            Color = new SKColor(168, 206, 240, 195),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.4f
        };
    }

    public void Clear()
    {
        Array.Clear(_balls, 0, _balls.Length);
        _cursor = 0;
    }

    public void Spawn(float x, float y, float vx, float vy, float radius)
    {
        ref var b = ref _balls[_cursor];
        _cursor = (_cursor + 1) % MaxBalls;

        b.Active = true;
        b.X = x;
        b.Y = y;
        b.Vx = vx;
        b.Vy = vy;
        b.Radius = Math.Clamp(radius, 7f, 18f);
        b.Rotation = 0f;
        b.Life = 28f;
        b.Grounded = false;
    }

    public void Update(
        float dt,
        float canvasWidth,
        SnowHeightmap groundSnow,
        IReadOnlyList<TrackedWindow> activeWindows,
        bool windowSnowEnabled,
        float mouseX,
        float mouseY,
        float mouseVx,
        float mouseVy)
    {
        for (int i = 0; i < MaxBalls; i++)
        {
            if (!_balls[i].Active) continue;

            ref var b = ref _balls[i];
            b.Life -= dt;
            if (b.Life <= 0f)
            {
                b.Active = false;
                continue;
            }

            // 鼠标推动大雪球互动
            float dx = b.X - mouseX;
            float dy = b.Y - mouseY;
            float hitR = b.Radius + 16f;
            if (dx * dx + dy * dy < hitR * hitR)
            {
                float speedSq = mouseVx * mouseVx + mouseVy * mouseVy;
                if (speedSq > 90f * 90f)
                {
                    b.Vx += Math.Clamp(mouseVx * 0.45f, -260f, 260f) * dt * 8f;
                    b.Vy = MathF.Min(b.Vy, -95f);
                    b.Grounded = false;
                }
            }

            float prevBottom = b.Y + b.Radius;
            b.Vy += Gravity * dt;
            b.X += b.Vx * dt;
            b.Y += b.Vy * dt;
            b.Rotation += (b.Vx * dt / MathF.Max(6f, b.Radius)) * (180f / MathF.PI);

            if (b.Grounded)
            {
                b.Vx *= MathF.Pow(0.65f, dt); // 滚动阻尼
                // 在雪地上滚得越久，雪球微微变大
                if (MathF.Abs(b.Vx) > 25f && b.Radius < 17.5f)
                {
                    b.Radius += dt * 0.65f;
                }
            }

            // 屏幕左右边界轻弹
            if (b.X < b.Radius)
            {
                b.X = b.Radius;
                b.Vx = MathF.Abs(b.Vx) * 0.55f;
            }
            else if (b.X > canvasWidth - b.Radius)
            {
                b.X = canvasWidth - b.Radius;
                b.Vx = -MathF.Abs(b.Vx) * 0.55f;
            }

            b.Grounded = false;
            float curBottom = b.Y + b.Radius;

            // 1. 检测是否落在窗口 / Dock / 灵动胶囊顶边
            if (windowSnowEnabled && b.Vy >= 0f)
            {
                for (int w = 0; w < activeWindows.Count; w++)
                {
                    var win = activeWindows[w];
                    if (prevBottom <= win.CanvasTop + 8f && curBottom >= win.CanvasTop)
                    {
                        bool onSeg = false;
                        for (int s = 0; s < win.VisibleTopSegments.Count; s++)
                        {
                            var seg = win.VisibleTopSegments[s];
                            if (b.X >= seg.StartX && b.X <= seg.EndX)
                            {
                                onSeg = true;
                                break;
                            }
                        }

                        if (onSeg)
                        {
                            b.Y = win.CanvasTop - b.Radius;
                            if (b.Vy > 135f)
                            {
                                b.Vy = -b.Vy * 0.34f;
                            }
                            else
                            {
                                b.Vy = 0f;
                                b.Grounded = true;
                            }
                            break;
                        }
                    }
                }
            }

            // 2. 检测屏幕底部（任务栏上方）
            if (!b.Grounded && b.Y + b.Radius >= groundSnow.SurfaceY)
            {
                b.Y = groundSnow.SurfaceY - b.Radius;
                if (b.Vy > 135f)
                {
                    b.Vy = -b.Vy * 0.32f;
                }
                else
                {
                    b.Vy = 0f;
                    b.Grounded = true;
                }
            }
        }
    }

    public void Draw(SKCanvas canvas)
    {
        for (int i = 0; i < MaxBalls; i++)
        {
            if (!_balls[i].Active) continue;
            ref readonly var b = ref _balls[i];

            canvas.Save();
            canvas.Translate(b.X, b.Y);
            canvas.RotateDegrees(b.Rotation);

            canvas.DrawCircle(0f, 0f, b.Radius, _bodyPaint);
            // 柔和下半阴影弧与旋转高光点，让滚动感一目了然
            canvas.DrawOval(0f, b.Radius * 0.38f, b.Radius * 0.72f, b.Radius * 0.36f, _shadePaint);
            canvas.DrawCircle(-b.Radius * 0.32f, -b.Radius * 0.32f, b.Radius * 0.24f, _highlightPaint);
            canvas.DrawCircle(0f, 0f, b.Radius, _outlinePaint);

            canvas.Restore();
        }
    }

    public void Dispose()
    {
        _bodyPaint.Dispose();
        _shadePaint.Dispose();
        _highlightPaint.Dispose();
        _outlinePaint.Dispose();
    }
}
