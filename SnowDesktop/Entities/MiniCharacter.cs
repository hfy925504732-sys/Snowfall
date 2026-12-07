using SkiaSharp;
using SnowDesktop.Core;

namespace SnowDesktop.Entities;

/// <summary>
/// 萌系冬日角色阵容（参考 SnowTale）：
/// 1. 圆滚滚小企鹅（摇摆步态 + 橘色扁嘴 + 红围巾）
/// 2. 圣诞小白熊（奶白圆耳 + 红白圣诞尖帽 + 小黑鼻）
/// 3. 暖棕小驯鹿（精致鹿角 + 红鼻子 + 金铃铛）
/// 4. 圣诞小精灵（绿红冬装 + 尖顶精灵帽）
/// 支持：沿迷你木梯子爬上 Dock 栏、推滚大雪球并现场叠出雪人、跨平台抛物线跳跃、
/// 互扔雪球打雪仗、鼠标注视/挥手/惊跳互动；全程固定数组零 GC 分配。
/// </summary>
internal sealed class MiniCharacterManager : IDisposable
{
    private const int CharacterCount = 4;
    private const int MaxSnowballs = 16;
    private const float Gravity = 820f;
    private const float WalkSpeed = 36f;
    private const float RunSpeed = 68f;

    private enum Species : byte
    {
        Penguin = 0,
        PolarBear = 1,
        Reindeer = 2,
        Elf = 3
    }

    private enum CharacterState : byte
    {
        Idle,
        Walk,
        Run,
        Wave,
        SkiSlide,     // 脚踩滑雪板 + 手持滑雪杖飞驰滑行
        SledRide,     // 坐上红色木质小雪橇俯冲滑行
        SipCocoa,     // 双手捧冒热气的热可可取暖
        CatchFlake,   // 仰头张开双臂接雪花
        BalloonFloat, // 抓着彩色气球缓缓飘升到更高的窗口平台
        Dragged,      // 被鼠标拎起拖动中（空中晃动扑腾）
        Jump,
        ClimbLadder,
        RollSnowball,
        MakeSnowball,
        ThrowSnowball
    }

    private enum EmoteType : byte
    {
        None = 0,
        Exclaim = 1,
        Music = 2,
        Heart = 3
    }

    private struct CharacterData
    {
        public bool Active;
        public Species Kind;
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public int Facing;
        public float FacingScale; // 平滑 3D 水平转身因子 (-1..+1)，彻底告别生硬镜像硬切
        public float MoveSpeedCurrent; // 平滑加减速当前水平速度
        public float PetTimer;    // 鼠标停在头顶“摸头杀”累计计时
        public float GreetCooldown; // 伙伴相遇打招呼冷却
        public CharacterState State;
        public float StateTimer;
        public float StateDuration;
        public float AnimTime;
        public float WalkCycle;
        public float LeanAngle;
        public float HeadTilt;
        public float LookOffsetX;
        public float LookOffsetY;
        public float Squash;
        public float SquashVel;
        public float BlinkTimer;
        public float BlinkProgress;
        public float ShakeTimer;
        public float SnowballGrow;
        public float FootstepSnowTimer;
        public float MouseReactCooldown;
        public EmoteType Emote;
        public float EmoteTimer;
        public bool HasSnowball;
        public IntPtr PlatformHwnd;
        // 爬梯子上 Dock 栏参数
        public IntPtr ClimbTargetHwnd;
        public float LadderBottomY;
        public float LadderTopY;
        // 降落伞与乘气球飞往高处窗口参数
        public bool HasParachute;
        public float ParachuteOpen; // 0..1 伞面展开弹性进度
        public IntPtr BalloonTargetHwnd;
        public float BalloonTargetX;
        public float BalloonTargetY;
        public byte BalloonColorIdx;
        public int TargetIndex;
    }

    private struct ThrownSnowball
    {
        public bool Active;
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public int OwnerIndex;
    }

    private readonly CharacterData[] _chars = new CharacterData[CharacterCount];
    private readonly ThrownSnowball[] _snowballs = new ThrownSnowball[MaxSnowballs];
    private bool _initialized;
    private bool _distributedToPlatforms;
    private int _draggedIndex = -1;
    private float _dragSwingAngle;
    private float _dragSwingVel;

    // 复用全部绘制画笔与路径，渲染帧严格零 GC
    private readonly SKPaint _shadowPaint;
    private readonly SKPaint _outlinePaint;
    private readonly SKPaint _whitePaint;
    private readonly SKPaint _penguinDarkPaint;
    private readonly SKPaint _orangePaint;
    private readonly SKPaint _redPaint;
    private readonly SKPaint _greenPaint;
    private readonly SKPaint _goldPaint;
    private readonly SKPaint _deerBrownPaint;
    private readonly SKPaint _deerLightPaint;
    private readonly SKPaint _antlerPaint;
    private readonly SKPaint _skinPaint;
    private readonly SKPaint _blushPaint;
    private readonly SKPaint _eyePaint;
    private readonly SKPaint _snowballPaint;
    private readonly SKPaint _snowballOutlinePaint;
    private readonly SKPaint _ladderWoodPaint;
    private readonly SKPaint _ladderRungPaint;
    private readonly SKPaint _skiPaint;
    private readonly SKPaint _steamPaint;
    private readonly SKPaint _earInnerPaint;
    private readonly SKPaint _hairPaint;
    private readonly SKPaint _parachuteCordPaint;
    private readonly SKPaint _balloonPaint;
    private readonly SKPaint _emoteBubblePaint;
    private readonly SKPaint _emoteAccentPaint;
    private readonly SKPath _workPath = new();

    public MiniCharacterManager()
    {
        _shadowPaint = new SKPaint { Color = new SKColor(28, 48, 76, 60), IsAntialias = true, Style = SKPaintStyle.Fill };
        _outlinePaint = new SKPaint { Color = new SKColor(58, 46, 54, 138), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.25f, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        _whitePaint = new SKPaint { Color = new SKColor(250, 252, 255, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _penguinDarkPaint = new SKPaint { Color = new SKColor(46, 56, 74, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _orangePaint = new SKPaint { Color = new SKColor(246, 152, 54, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _redPaint = new SKPaint { Color = new SKColor(222, 62, 72, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _greenPaint = new SKPaint { Color = new SKColor(62, 168, 108, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _goldPaint = new SKPaint { Color = new SKColor(246, 202, 78, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _deerBrownPaint = new SKPaint { Color = new SKColor(178, 120, 74, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _deerLightPaint = new SKPaint { Color = new SKColor(236, 208, 174, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _antlerPaint = new SKPaint { Color = new SKColor(108, 70, 42, 250), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.0f, StrokeCap = SKStrokeCap.Round };
        _skinPaint = new SKPaint { Color = new SKColor(255, 228, 206, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _blushPaint = new SKPaint { Color = new SKColor(250, 138, 150, 128), IsAntialias = true, Style = SKPaintStyle.Fill };
        _eyePaint = new SKPaint { Color = new SKColor(34, 40, 52, 254), IsAntialias = true, Style = SKPaintStyle.Fill };
        _snowballPaint = new SKPaint { Color = new SKColor(246, 251, 255, 252), IsAntialias = true, Style = SKPaintStyle.Fill };
        _snowballOutlinePaint = new SKPaint { Color = new SKColor(168, 208, 242, 215), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.35f };
        _ladderWoodPaint = new SKPaint { Color = new SKColor(168, 112, 62, 250), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3.0f, StrokeCap = SKStrokeCap.Round };
        _ladderRungPaint = new SKPaint { Color = new SKColor(208, 152, 92, 250), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.2f, StrokeCap = SKStrokeCap.Round };
        _skiPaint = new SKPaint { Color = new SKColor(58, 158, 232, 252), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3.2f, StrokeCap = SKStrokeCap.Round };
        _steamPaint = new SKPaint { Color = new SKColor(255, 255, 255, 165), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f, StrokeCap = SKStrokeCap.Round };
        _earInnerPaint = new SKPaint { Color = new SKColor(246, 186, 196, 210), IsAntialias = true, Style = SKPaintStyle.Fill };
        _hairPaint = new SKPaint { Color = new SKColor(126, 78, 44, 252), IsAntialias = true, Style = SKPaintStyle.Fill };
        _parachuteCordPaint = new SKPaint { Color = new SKColor(228, 236, 246, 215), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.15f };
        _balloonPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        _emoteBubblePaint = new SKPaint { Color = new SKColor(255, 255, 255, 236), IsAntialias = true, Style = SKPaintStyle.Fill };
        _emoteAccentPaint = new SKPaint { Color = new SKColor(240, 102, 124, 248), IsAntialias = true, Style = SKPaintStyle.Fill };
    }

    public void Reset()
    {
        _initialized = false;
        _distributedToPlatforms = false;
        _draggedIndex = -1;
        Array.Clear(_chars, 0, _chars.Length);
        Array.Clear(_snowballs, 0, _snowballs.Length);
    }

    public void Update(
        float dt,
        bool enabled,
        float canvasWidth,
        SnowHeightmap groundSnow,
        IReadOnlyList<TrackedWindow> activeWindows,
        bool windowSnowEnabled,
        SnowmanManager snowmen,
        RollingSnowballManager rollingBalls,
        float mouseX,
        float mouseY,
        float mouseVx,
        float mouseVy,
        bool leftDown,
        bool leftClickTriggered,
        Random rng,
        Action<float, float, float, float, float> spawnHitBurst)
    {
        if (!enabled) return;

        if (!_initialized)
        {
            InitializeCharacters(canvasWidth, groundSnow.SurfaceY, rng);
            _initialized = true;
        }

        if (!_distributedToPlatforms && windowSnowEnabled && activeWindows.Count > 0)
        {
            DistributeCharactersToPlatforms(activeWindows, rng);
            _distributedToPlatforms = true;
        }

        // 检测鼠标左键按下拎起小人
        if (leftClickTriggered && _draggedIndex < 0)
        {
            for (int i = CharacterCount - 1; i >= 0; i--)
            {
                if (!_chars[i].Active) continue;
                float dx = mouseX - _chars[i].X;
                float dy = mouseY - (_chars[i].Y - 28f);
                if (dx * dx + dy * dy <= 34f * 34f)
                {
                    _draggedIndex = i;
                    _dragSwingAngle = 0f;
                    _dragSwingVel = 0f;
                    ref var dc = ref _chars[i];
                    dc.State = CharacterState.Dragged;
                    dc.PlatformHwnd = IntPtr.Zero;
                    dc.HasParachute = false;
                    dc.ParachuteOpen = 0f;
                    dc.Vx = 0f;
                    dc.Vy = 0f;
                    dc.Squash = -0.18f; // 被拎起时微微拉长
                    dc.Emote = EmoteType.Exclaim;
                    dc.EmoteTimer = 0.9f;
                    break;
                }
            }
        }

        // 若正在拖动小人但左键已松开 -> 继承鼠标速度抛落
        if (_draggedIndex >= 0 && !leftDown)
        {
            ref var dc = ref _chars[_draggedIndex];
            dc.State = CharacterState.Jump;
            dc.PlatformHwnd = IntPtr.Zero;
            dc.Vx = Math.Clamp(mouseVx * 0.48f, -420f, 420f);
            dc.Vy = Math.Clamp(mouseVy * 0.48f, -420f, 180f);
            if (MathF.Abs(dc.Vx) > 20f) dc.Facing = dc.Vx >= 0 ? 1 : -1;
            dc.Squash = -0.14f;
            _draggedIndex = -1;
        }

        for (int i = 0; i < CharacterCount; i++)
        {
            ref var c = ref _chars[i];
            if (!c.Active) continue;

            c.AnimTime += dt;
            if (c.ShakeTimer > 0f) c.ShakeTimer = MathF.Max(0f, c.ShakeTimer - dt);
            if (c.EmoteTimer > 0f)
            {
                c.EmoteTimer = MathF.Max(0f, c.EmoteTimer - dt);
                if (c.EmoteTimer <= 0f) c.Emote = EmoteType.None;
            }
            if (c.MouseReactCooldown > 0f) c.MouseReactCooldown = MathF.Max(0f, c.MouseReactCooldown - dt);
            if (c.GreetCooldown > 0f) c.GreetCooldown = MathF.Max(0f, c.GreetCooldown - dt);

            // 平滑 3D 水平转身插值（CatchFlake 时优雅原地缓慢转圈！）
            float targetFacingScale = c.State == CharacterState.CatchFlake
                ? MathF.Cos(c.AnimTime * 3.0f)
                : c.Facing;
            if (MathF.Abs(targetFacingScale) < 0.14f) targetFacingScale = targetFacingScale >= 0f ? 0.14f : -0.14f;
            c.FacingScale += (targetFacingScale - c.FacingScale) * MathF.Min(1f, dt * 10f);

            // 弹簧阻尼恢复 Q 弹形变
            float springForce = -110f * c.Squash - 14f * c.SquashVel;
            c.SquashVel += springForce * dt;
            c.Squash += c.SquashVel * dt;
            if (MathF.Abs(c.Squash) < 0.001f && MathF.Abs(c.SquashVel) < 0.005f)
            {
                c.Squash = 0f;
                c.SquashVel = 0f;
            }

            // 自然眨眼
            c.BlinkTimer -= dt;
            if (c.BlinkTimer <= 0f)
            {
                c.BlinkProgress += dt * 9.5f;
                if (c.BlinkProgress >= 1f)
                {
                    c.BlinkProgress = 0f;
                    c.BlinkTimer = 2.0f + (float)rng.NextDouble() * 3.6f;
                }
            }

            // 鼠标注视与惊讶/挥手互动
            float mDx = mouseX - c.X;
            float mDy = mouseY - (c.Y - 30f);
            float mDistSq = mDx * mDx + mDy * mDy;
            float targetLookX = 0.6f;
            float targetLookY = 0f;
            float targetHeadTilt = 0f;

            if (mDistSq < 185f * 185f)
            {
                float invDist = 1f / MathF.Max(12f, MathF.Sqrt(mDistSq));
                targetLookX = Math.Clamp(mDx * invDist * 1.8f * c.Facing, -1.5f, 2.0f);
                targetLookY = Math.Clamp(mDy * invDist * 1.4f, -1.4f, 1.2f);
                targetHeadTilt = Math.Clamp(mDy * invDist * 8f, -7f, 7f);

                float mouseSpeedSq = mouseVx * mouseVx + mouseVy * mouseVy;

                // 鼠标停在小人头顶慢速轻轻“摸头杀” -> 享受地眯眼缩脖子并冒出粉红小爱心！
                float headDx = mouseX - c.X;
                float headDy = mouseY - (c.Y - 46f);
                if (headDx * headDx + headDy * headDy < 28f * 28f && mouseSpeedSq < 180f * 180f &&
                    c.State != CharacterState.Jump && c.State != CharacterState.ClimbLadder)
                {
                    c.PetTimer += dt;
                    c.Squash = MathF.Min(0.16f, c.Squash + dt * 0.9f);
                    if (c.PetTimer >= 0.28f && c.MouseReactCooldown <= 0f)
                    {
                        c.PetTimer = 0f;
                        c.MouseReactCooldown = 2.4f;
                        c.State = CharacterState.Wave;
                        c.StateDuration = 1.6f;
                        c.StateTimer = 1.6f;
                        c.Emote = EmoteType.Heart;
                        c.EmoteTimer = 1.6f;
                        c.Squash = 0.20f;
                    }
                }
                else
                {
                    c.PetTimer = MathF.Max(0f, c.PetTimer - dt * 2f);
                }

                if (mDistSq < 46f * 46f && mouseSpeedSq > 260f * 260f && c.MouseReactCooldown <= 0f &&
                    c.State != CharacterState.Jump && c.State != CharacterState.ClimbLadder)
                {
                    c.MouseReactCooldown = 1.6f;
                    c.ShakeTimer = 0.35f;
                    c.Emote = EmoteType.Exclaim;
                    c.EmoteTimer = 1.1f;
                    c.Facing = mDx >= 0 ? -1 : 1;
                    c.State = CharacterState.Run;
                    c.StateDuration = 1.1f;
                    c.StateTimer = 1.1f;
                    c.Squash = -0.22f;
                }
                else if (mDistSq < 95f * 95f && c.State == CharacterState.Idle && c.MouseReactCooldown <= 0f)
                {
                    c.Facing = mDx >= 0 ? 1 : -1;
                    c.MouseReactCooldown = 3.2f;
                    c.State = CharacterState.Wave;
                    c.StateDuration = 1.35f;
                    c.StateTimer = 1.35f;
                    c.Emote = EmoteType.Heart;
                    c.EmoteTimer = 1.35f;
                    c.Squash = -0.14f;
                }
            }
            else if (c.State == CharacterState.Idle)
            {
                targetLookX = MathF.Sin(c.AnimTime * 1.6f) * 1.3f;
                targetHeadTilt = MathF.Sin(c.AnimTime * 1.4f) * 5.5f;
            }

            c.LookOffsetX += (targetLookX - c.LookOffsetX) * MathF.Min(1f, dt * 10f);
            c.LookOffsetY += (targetLookY - c.LookOffsetY) * MathF.Min(1f, dt * 10f);
            c.HeadTilt += (targetHeadTilt - c.HeadTilt) * MathF.Min(1f, dt * 9f);

            bool onValidPlatform = TryGetPlatformBounds(
                c.PlatformHwnd,
                c.X,
                canvasWidth,
                groundSnow,
                windowSnowEnabled ? activeWindows : null,
                out float platLeft,
                out float platRight,
                out float platY,
                out SnowHeightmap? platSnow);

            if (c.State != CharacterState.Jump && c.State != CharacterState.ClimbLadder && c.State != CharacterState.Dragged && c.State != CharacterState.BalloonFloat)
            {
                if (!onValidPlatform || MathF.Abs(platY - c.Y) > 10f || c.X < platLeft - 6f || c.X > platRight + 6f)
                {
                    c.State = CharacterState.Jump;
                    c.PlatformHwnd = IntPtr.Zero;
                    c.Vy = 0f;
                    c.Vx *= 0.4f;
                    c.Squash = -0.10f;
                }
                else
                {
                    c.Y = platY;
                }
            }

            float targetLean = 0f;

            switch (c.State)
            {
                case CharacterState.Dragged:
                    // 被鼠标拎着帽子/衣领：随鼠标移动产生真实钟摆摇晃 + 空中慌张扑腾小短腿
                    c.X = Math.Clamp(mouseX, 20f, canvasWidth - 20f);
                    c.Y = Math.Clamp(mouseY + 46f, 52f, groundSnow.SurfaceY);
                    c.WalkCycle += dt * 19f; // 空中快速扑腾双脚
                    c.ShakeTimer = 0.1f;     // 保持可爱的惊讶小圆嘴

                    float targetSwing = Math.Clamp(-mouseVx * 0.055f, -34f, 34f);
                    float swingForce = (targetSwing - _dragSwingAngle) * 48f - _dragSwingVel * 7.5f;
                    _dragSwingVel += swingForce * dt;
                    _dragSwingAngle += _dragSwingVel * dt;
                    targetLean = _dragSwingAngle;
                    if (MathF.Abs(mouseVx) > 85f) c.Facing = mouseVx > 0 ? 1 : -1;
                    break;

                case CharacterState.Idle:
                    c.StateTimer -= dt;
                    c.WalkCycle = MathF.Max(0f, c.WalkCycle - dt * 10f);
                    if (c.StateTimer <= 0f)
                    {
                        ChooseNextGroundedState(i, ref c, platSnow, windowSnowEnabled ? activeWindows : null, groundSnow.SurfaceY, rng);
                    }
                    break;

                case CharacterState.Wave:
                    c.StateTimer -= dt;
                    c.WalkCycle = MathF.Max(0f, c.WalkCycle - dt * 10f);
                    targetLean = MathF.Sin(c.AnimTime * 8f) * 4.5f;
                    if (c.StateTimer <= 0f)
                    {
                        ChooseNextGroundedState(i, ref c, platSnow, windowSnowEnabled ? activeWindows : null, groundSnow.SurfaceY, rng);
                    }
                    break;

                case CharacterState.SipCocoa:
                    // 双手捧起冒热气的热可可取暖，微微陶醉轻晃
                    c.StateTimer -= dt;
                    c.WalkCycle = MathF.Max(0f, c.WalkCycle - dt * 10f);
                    targetLean = MathF.Sin(c.AnimTime * 2.4f) * 2.5f;
                    if (c.StateTimer <= 0f)
                    {
                        ChooseNextGroundedState(i, ref c, platSnow, windowSnowEnabled ? activeWindows : null, groundSnow.SurfaceY, rng);
                    }
                    break;

                case CharacterState.CatchFlake:
                    // 仰头张开双臂欢快接雪花
                    c.StateTimer -= dt;
                    c.WalkCycle = MathF.Max(0f, c.WalkCycle - dt * 10f);
                    targetLean = -6f + MathF.Sin(c.AnimTime * 5.2f) * 5f;
                    if (c.StateTimer <= 0f)
                    {
                        ChooseNextGroundedState(i, ref c, platSnow, windowSnowEnabled ? activeWindows : null, groundSnow.SurfaceY, rng);
                    }
                    break;

                case CharacterState.SkiSlide:
                case CharacterState.SledRide:
                    // 滑雪板 / 木质小雪橇高速滑行，板尾持续扬起雪雾！
                    bool isSled = c.State == CharacterState.SledRide;
                    float glideSpeed = isSled ? 102f : 90f;
                    c.MoveSpeedCurrent += (glideSpeed - c.MoveSpeedCurrent) * MathF.Min(1f, dt * 5f);
                    c.X += c.Facing * c.MoveSpeedCurrent * dt;
                    c.WalkCycle += dt * 5.8f;
                    c.StateTimer -= dt;
                    targetLean = isSled ? -8f : 13f;

                    c.FootstepSnowTimer -= dt;
                    if (c.FootstepSnowTimer <= 0f)
                    {
                        c.FootstepSnowTimer = 0.075f;
                        spawnHitBurst(
                            c.X - c.Facing * 14f,
                            c.Y - 3f,
                            -c.Facing * (45f + (float)rng.NextDouble() * 55f),
                            -(45f + (float)rng.NextDouble() * 65f),
                            1.8f + (float)rng.NextDouble() * 1.4f);
                    }

                    if (c.X <= platLeft + 16f || c.X >= platRight - 16f)
                    {
                        if (c.PlatformHwnd != IntPtr.Zero)
                        {
                            // 滑到窗口/Dock 边缘 -> 连人带道具腾空飞跃跳下！
                            c.State = CharacterState.Jump;
                            c.PlatformHwnd = IntPtr.Zero;
                            c.Vx = c.Facing * (glideSpeed * 0.92f);
                            c.Vy = -205f;
                            c.Squash = -0.22f;
                        }
                        else
                        {
                            c.X = Math.Clamp(c.X, platLeft + 16f, platRight - 16f);
                            c.Facing = -c.Facing;
                            c.State = CharacterState.Idle;
                            c.StateDuration = 0.9f;
                            c.StateTimer = 0.9f;
                        }
                    }
                    else if (c.StateTimer <= 0f)
                    {
                        ChooseNextGroundedState(i, ref c, platSnow, windowSnowEnabled ? activeWindows : null, groundSnow.SurfaceY, rng);
                    }
                    break;

                case CharacterState.ClimbLadder:
                    // 沿着迷你木梯子手脚并用往上爬上 Dock 栏！
                    c.WalkCycle += dt * 10f;
                    c.Y -= 58f * dt;
                    if (c.Y <= c.LadderTopY)
                    {
                        c.Y = c.LadderTopY;
                        c.PlatformHwnd = c.ClimbTargetHwnd;
                        c.X += c.Facing * 18f;
                        c.Squash = 0.16f;
                        c.State = CharacterState.Wave;
                        c.StateDuration = 0.9f;
                        c.StateTimer = 0.9f;
                        c.Emote = EmoteType.Music;
                        c.EmoteTimer = 1.0f;
                    }
                    break;

                case CharacterState.RollSnowball:
                    // 推着大雪球一边走一边越滚越大，滚满后原地叠出一个雪人！
                    c.X += c.Facing * (WalkSpeed * 0.72f) * dt;
                    c.WalkCycle += dt * 8.2f;
                    c.StateTimer -= dt;
                    c.SnowballGrow = Math.Clamp(1f - c.StateTimer / MathF.Max(0.1f, c.StateDuration), 0f, 1f);
                    targetLean = 12f;

                    platSnow?.ConsumeArea(c.X + c.Facing * 16f, 10f, 0.9f * dt * 10f);

                    if (c.X <= platLeft + 24f || c.X >= platRight - 24f)
                    {
                        // 推到平台边缘 -> 直接把大雪球推下边缘滚落！
                        rollingBalls.Spawn(c.X + c.Facing * 16f, c.Y - 12f, c.Facing * 115f, -95f, 11f + c.SnowballGrow * 4f);
                        c.SnowballGrow = 0f;
                        c.Facing = -c.Facing;
                        c.State = CharacterState.Idle;
                        c.StateDuration = 0.9f;
                        c.StateTimer = 0.9f;
                    }
                    else if (c.StateTimer <= 0f)
                    {
                        // 仅当场上雪人数量少于 3 个时才现场叠成雪人，否则把大雪球推出去滚着玩
                        float smX = c.X + c.Facing * 20f;
                        bool built = snowmen.ActiveCount < 3 &&
                            snowmen.SpawnOnPlatform(smX, c.Y, c.PlatformHwnd, platSnow, rng, spawnHitBurst);
                        if (!built)
                        {
                            rollingBalls.Spawn(smX, c.Y - 13f, c.Facing * 115f, -80f, 13.5f);
                        }
                        c.SnowballGrow = 0f;
                        c.State = CharacterState.Wave;
                        c.StateDuration = 1.1f;
                        c.StateTimer = 1.1f;
                        c.Emote = EmoteType.Heart;
                        c.EmoteTimer = 1.2f;
                        c.Squash = -0.15f;
                    }
                    break;

                case CharacterState.Walk:
                case CharacterState.Run:
                    bool isRunning = c.State == CharacterState.Run;
                    float targetSpd = isRunning ? RunSpeed : WalkSpeed;
                    c.MoveSpeedCurrent += (targetSpd - c.MoveSpeedCurrent) * MathF.Min(1f, dt * 6f);
                    c.X += c.Facing * c.MoveSpeedCurrent * dt;
                    c.WalkCycle += dt * (isRunning ? 9.8f : 6.4f);
                    c.StateTimer -= dt;
                    targetLean = isRunning ? 8.5f : 4.2f;

                    // 两个小角色在同一平台走近相遇时：停下来面对面蹦跳打招呼 + 互冒爱心！
                    if (c.GreetCooldown <= 0f)
                    {
                        for (int other = 0; other < CharacterCount; other++)
                        {
                            if (other == i || !_chars[other].Active || _chars[other].GreetCooldown > 0f) continue;
                            if (MathF.Abs(_chars[other].Y - c.Y) < 16f && MathF.Abs(_chars[other].X - c.X) < 62f &&
                                (_chars[other].State == CharacterState.Walk || _chars[other].State == CharacterState.Idle))
                            {
                                c.Facing = _chars[other].X >= c.X ? 1 : -1;
                                _chars[other].Facing = -c.Facing;
                                c.State = CharacterState.Wave;
                                c.StateDuration = 1.6f;
                                c.StateTimer = 1.6f;
                                c.Emote = EmoteType.Heart;
                                c.EmoteTimer = 1.6f;
                                c.GreetCooldown = 14f;
                                c.Squash = -0.16f;

                                _chars[other].State = CharacterState.Wave;
                                _chars[other].StateDuration = 1.6f;
                                _chars[other].StateTimer = 1.6f;
                                _chars[other].Emote = EmoteType.Heart;
                                _chars[other].EmoteTimer = 1.6f;
                                _chars[other].GreetCooldown = 14f;
                                _chars[other].Squash = -0.16f;
                                break;
                            }
                        }
                    }

                    // 踩雪扬起细微雪粉
                    c.FootstepSnowTimer -= dt;
                    if (c.FootstepSnowTimer <= 0f && platSnow != null && platSnow.GetLocalAverageHeight(c.X, 10f) > 1.5f)
                    {
                        c.FootstepSnowTimer = isRunning ? 0.14f : 0.34f;
                        spawnHitBurst(
                            c.X - c.Facing * 5f,
                            c.Y - 2f,
                            -c.Facing * (22f + (float)rng.NextDouble() * 35f),
                            -(35f + (float)rng.NextDouble() * 45f),
                            1.5f + (float)rng.NextDouble() * 1.1f);
                    }

                    // 站在底部走到 Dock 栏边缘附近时，有概率架起小木梯爬上 Dock 栏！
                    if (c.PlatformHwnd == IntPtr.Zero && windowSnowEnabled &&
                        TryStartClimbDockLadder(ref c, activeWindows, groundSnow.SurfaceY, rng))
                    {
                        break;
                    }

                    if (c.X <= platLeft + 14f || c.X >= platRight - 14f)
                    {
                        if (windowSnowEnabled && activeWindows.Count > 0 && TryJumpToNearbyPlatform(ref c, activeWindows, rng))
                        {
                            // 成功向邻近平台起跳
                        }
                        else if (c.PlatformHwnd != IntPtr.Zero && rng.NextDouble() < 0.45)
                        {
                            c.State = CharacterState.Jump;
                            c.PlatformHwnd = IntPtr.Zero;
                            c.Vx = c.Facing * (c.MoveSpeedCurrent * 1.05f);
                            c.Vy = -180f;
                            c.Squash = -0.18f;
                        }
                        else
                        {
                            c.X = Math.Clamp(c.X, platLeft + 14f, platRight - 14f);
                            c.Facing = -c.Facing;
                            c.State = CharacterState.Idle;
                            c.StateDuration = 0.8f + (float)rng.NextDouble() * 1.4f;
                            c.StateTimer = c.StateDuration;
                        }
                    }
                    else if (c.StateTimer <= 0f)
                    {
                        ChooseNextGroundedState(i, ref c, platSnow, windowSnowEnabled ? activeWindows : null, groundSnow.SurfaceY, rng);
                    }
                    break;

                case CharacterState.MakeSnowball:
                    c.StateTimer -= dt;
                    c.SnowballGrow = Math.Clamp(1f - c.StateTimer / MathF.Max(0.1f, c.StateDuration), 0f, 1f);
                    targetLean = 14f;
                    if (c.StateTimer <= 0f)
                    {
                        c.HasSnowball = true;
                        c.SnowballGrow = 1f;
                        platSnow?.ConsumeArea(c.X, 16f, 2.8f);

                        int target = FindNearbyTarget(i, 760f);
                        if (target >= 0)
                        {
                            c.TargetIndex = target;
                            c.Facing = _chars[target].X >= c.X ? 1 : -1;
                            c.State = CharacterState.ThrowSnowball;
                            c.StateDuration = 0.44f;
                            c.StateTimer = c.StateDuration;
                        }
                        else
                        {
                            c.State = CharacterState.Walk;
                            c.StateDuration = 2.0f + (float)rng.NextDouble() * 2.4f;
                            c.StateTimer = c.StateDuration;
                        }
                    }
                    break;

                case CharacterState.ThrowSnowball:
                    c.StateTimer -= dt;
                    float progress = 1f - c.StateTimer / MathF.Max(0.1f, c.StateDuration);
                    targetLean = progress < 0.45f ? -11f : 12f;

                    if (c.HasSnowball && progress >= 0.48f)
                    {
                        c.HasSnowball = false;
                        c.SnowballGrow = 0f;
                        c.Squash = -0.10f;
                        LaunchSnowball(i, c.TargetIndex);
                    }
                    if (c.StateTimer <= 0f)
                    {
                        c.State = CharacterState.Idle;
                        c.StateDuration = 1.0f + (float)rng.NextDouble() * 1.5f;
                        c.StateTimer = c.StateDuration;
                    }
                    break;

                case CharacterState.BalloonFloat:
                    // 抓着彩色气球悠闲向上飘升，飞往更高处的窗口平台！
                    float dxToTarget = c.BalloonTargetX - c.X;
                    float dyToTarget = (c.BalloonTargetY - 18f) - c.Y;
                    float floatVx = Math.Clamp(dxToTarget * 1.4f, -85f, 85f) + MathF.Sin(c.AnimTime * 2.8f) * 16f;
                    float floatVy = Math.Clamp(dyToTarget * 1.3f, -105f, -48f);

                    c.X = Math.Clamp(c.X + floatVx * dt, 26f, canvasWidth - 26f);
                    c.Y += floatVy * dt;
                    c.WalkCycle += dt * 4.5f;
                    if (MathF.Abs(dxToTarget) > 16f) c.Facing = dxToTarget >= 0 ? 1 : -1;
                    targetLean = Math.Clamp(floatVx * 0.14f, -12f, 12f);

                    // 抵达目标高处窗口顶边上方 -> 松开气球，轻盈落下着陆！
                    if (c.Y <= c.BalloonTargetY - 14f && MathF.Abs(dxToTarget) < 38f)
                    {
                        c.State = CharacterState.Jump;
                        c.PlatformHwnd = IntPtr.Zero;
                        c.HasParachute = false;
                        c.ParachuteOpen = 0f;
                        c.Vx = dxToTarget * 0.6f;
                        c.Vy = 20f;
                    }
                    else if (c.Y < 40f)
                    {
                        c.State = CharacterState.Jump;
                        c.Vx = 0f;
                        c.Vy = 40f;
                    }
                    break;

                case CharacterState.Jump:
                    float prevY = c.Y;
                    // 高空下落时自动“啪”地撑开降落伞，优雅慢速飘落！
                    if (!c.HasParachute && c.Vy > 135f && (groundSnow.SurfaceY - c.Y) > 78f)
                    {
                        c.HasParachute = true;
                        c.ParachuteOpen = 0.08f;
                        c.Squash = -0.14f;
                    }

                    if (c.HasParachute)
                    {
                        c.ParachuteOpen = MathF.Min(1f, c.ParachuteOpen + dt * 5.5f);
                        // 降落伞柔和减速至 88 px/s，并随微风优雅左右摇摆飘荡
                        c.Vy += (88f - c.Vy) * MathF.Min(1f, dt * 6.5f);
                        c.Vx *= MathF.Pow(0.28f, dt);
                        float swayDrift = MathF.Sin(c.AnimTime * 3.1f + i) * 34f;
                        c.X += (c.Vx + swayDrift) * dt;
                        c.Y += c.Vy * dt;
                        targetLean = MathF.Sin(c.AnimTime * 3.1f + i) * 12f;
                    }
                    else
                    {
                        c.Vy += Gravity * dt;
                        c.X += c.Vx * dt;
                        c.Y += c.Vy * dt;
                        targetLean = Math.Clamp(c.Vy * 0.025f, -10f, 10f);
                    }

                    if (c.X < 26f) { c.X = 26f; c.Vx = MathF.Abs(c.Vx); c.Facing = 1; }
                    else if (c.X > canvasWidth - 26f) { c.X = canvasWidth - 26f; c.Vx = -MathF.Abs(c.Vx); c.Facing = -1; }

                    if (c.Vy > 0f)
                    {
                        if (TryFindLandingPlatform(
                            c.X,
                            prevY,
                            c.Y,
                            groundSnow.SurfaceY,
                            windowSnowEnabled ? activeWindows : null,
                            out IntPtr landedHwnd,
                            out float landedY))
                        {
                            c.Y = landedY;
                            c.Vy = 0f;
                            c.Vx = 0f;
                            c.HasParachute = false;
                            c.ParachuteOpen = 0f;
                            c.PlatformHwnd = landedHwnd;
                            c.Squash = 0.20f;
                            c.State = CharacterState.Idle;
                            c.StateDuration = 1.4f + (float)rng.NextDouble() * 1.8f;
                            c.StateTimer = c.StateDuration;
                        }
                    }
                    break;
            }

            c.LeanAngle += (targetLean - c.LeanAngle) * MathF.Min(1f, dt * 11f);
        }

        // 更新空中飞行雪球与命中判定
        for (int s = 0; s < MaxSnowballs; s++)
        {
            if (!_snowballs[s].Active) continue;

            ref var ball = ref _snowballs[s];
            ball.Vy += Gravity * 0.72f * dt;
            ball.X += ball.Vx * dt;
            ball.Y += ball.Vy * dt;

            if (ball.X < -24f || ball.X > canvasWidth + 24f || ball.Y > groundSnow.SurfaceY + 8f)
            {
                if (ball.Y >= groundSnow.SurfaceY - 4f)
                {
                    SpawnSnowballSplash(ball.X, groundSnow.SurfaceY - 4f, rng, spawnHitBurst);
                }
                ball.Active = false;
                continue;
            }

            for (int i = 0; i < CharacterCount; i++)
            {
                if (i == ball.OwnerIndex || !_chars[i].Active) continue;

                float dx = ball.X - _chars[i].X;
                float dy = ball.Y - (_chars[i].Y - 28f);
                if (dx * dx + dy * dy <= 22f * 22f)
                {
                    _chars[i].ShakeTimer = 0.55f;
                    _chars[i].Squash = 0.16f;
                    _chars[i].Emote = EmoteType.Exclaim;
                    _chars[i].EmoteTimer = 1.0f;
                    SpawnSnowballSplash(ball.X, ball.Y, rng, spawnHitBurst);
                    ball.Active = false;
                    break;
                }
            }
        }
    }

    public void Draw(SKCanvas canvas)
    {
        // 先绘制正在使用的迷你木梯子
        for (int i = 0; i < CharacterCount; i++)
        {
            ref readonly var c = ref _chars[i];
            if (c.Active && c.State == CharacterState.ClimbLadder)
            {
                DrawLadder(canvas, c.X, c.LadderBottomY, c.LadderTopY);
            }
        }

        // 绘制 4 个各具特色的萌系角色
        for (int i = 0; i < CharacterCount; i++)
        {
            ref readonly var c = ref _chars[i];
            if (!c.Active) continue;
            DrawCharacter(canvas, in c);
        }

        // 绘制空中飞行的雪球
        for (int s = 0; s < MaxSnowballs; s++)
        {
            if (!_snowballs[s].Active) continue;
            ref readonly var ball = ref _snowballs[s];
            canvas.DrawCircle(ball.X, ball.Y, 5.2f, _snowballPaint);
            canvas.DrawCircle(ball.X, ball.Y, 5.2f, _snowballOutlinePaint);
        }
    }

    private void DrawLadder(SKCanvas canvas, float cx, float bottomY, float topY)
    {
        float leftX = cx - 8f;
        float rightX = cx + 8f;
        canvas.DrawLine(leftX, bottomY, leftX, topY - 4f, _ladderWoodPaint);
        canvas.DrawLine(rightX, bottomY, rightX, topY - 4f, _ladderWoodPaint);

        for (float y = bottomY - 10f; y >= topY + 2f; y -= 12f)
        {
            canvas.DrawLine(leftX, y, rightX, y, _ladderRungPaint);
        }
    }

    private void DrawCharacter(SKCanvas canvas, in CharacterData c)
    {
        bool isMoving = c.State == CharacterState.Walk || c.State == CharacterState.Run || c.State == CharacterState.RollSnowball;
        bool isRunning = c.State == CharacterState.Run;
        bool isWaving = c.State == CharacterState.Wave || c.State == CharacterState.CatchFlake;
        bool isSipping = c.State == CharacterState.SipCocoa;
        bool isSkiing = c.State == CharacterState.SkiSlide;
        bool isSledding = c.State == CharacterState.SledRide;
        bool isCrouching = c.State == CharacterState.MakeSnowball;
        bool isRolling = c.State == CharacterState.RollSnowball;
        bool isClimbing = c.State == CharacterState.ClimbLadder;
        bool isDragged = c.State == CharacterState.Dragged;
        bool isBallooning = c.State == CharacterState.BalloonFloat;

        float stepSin = isMoving || isClimbing || isDragged ? MathF.Sin(c.WalkCycle) : 0f;
        float walkBob = isMoving
            ? MathF.Abs(MathF.Sin(c.WalkCycle)) * (isRunning ? 6.0f : 3.8f)
            : (isWaving ? MathF.Abs(MathF.Sin(c.AnimTime * 8.5f)) * 4.0f : (isSkiing || isSledding ? MathF.Sin(c.AnimTime * 18f) * 1.1f : 0f));
        float breathe = MathF.Sin(c.AnimTime * 2.8f) * 0.8f;
        float crouchY = isCrouching ? 5.5f : (isSledding ? -5.0f : 0f);
        float shakeX = (!isDragged && c.ShakeTimer > 0f) ? MathF.Sin(c.ShakeTimer * 56f) * 3.6f : 0f;

        float scaleX = 1f + c.Squash * 0.65f;
        float scaleY = 1f - c.Squash * 0.75f;

        // 脚底投影（爬梯、拎起、撑伞或乘气球在空中时不画地面投影）
        if (!isClimbing && !isDragged && !isBallooning && !c.HasParachute)
        {
            float shadowScale = c.State == CharacterState.Jump ? 0.65f : 1f - walkBob * 0.025f;
            canvas.DrawOval(c.X + shakeX, c.Y + 0.5f, 13.5f * shadowScale, 3.2f * shadowScale, _shadowPaint);
        }

        // 若正在推滚大雪球，先在前方画出越来越大的滚动雪球
        if (isRolling)
        {
            float ballR = 6.5f + c.SnowballGrow * 8.5f;
            float ballX = c.X + c.Facing * (15f + ballR * 0.75f);
            float ballY = c.Y - ballR;
            canvas.DrawCircle(ballX, ballY, ballR, _snowballPaint);
            canvas.DrawCircle(ballX, ballY, ballR, _snowballOutlinePaint);
        }

        canvas.Save();
        canvas.Translate(c.X + shakeX, c.Y - walkBob + crouchY);
        float flipScale = MathF.Abs(c.FacingScale) < 0.14f ? (c.Facing >= 0 ? 0.14f : -0.14f) : c.FacingScale;
        canvas.Scale(flipScale * scaleX, scaleY);

        // 小企鹅走路自带萌系左右摇摆！
        float wobble = c.Kind == Species.Penguin && isMoving ? stepSin * 7.5f : 0f;
        canvas.RotateDegrees(c.LeanAngle + wobble);

        // 头顶空中道具层：精致红白降落伞 / 彩色飞升气球
        if (c.HasParachute && c.ParachuteOpen > 0.05f)
        {
            DrawParachute(canvas, c.ParachuteOpen);
        }
        else if (isBallooning)
        {
            DrawBalloon(canvas, c.BalloonColorIdx, c.AnimTime);
        }

        // 脚下道具层：滑雪板或复古红色木质小雪橇
        if (isSkiing)
        {
            DrawSkiEquipment(canvas, c.AnimTime);
        }
        else if (isSledding)
        {
            DrawMiniSled(canvas);
        }

        switch (c.Kind)
        {
            case Species.Penguin:
                DrawPenguin(canvas, in c, stepSin, breathe, isWaving || isSipping || isDragged, isMoving || isDragged);
                break;
            case Species.PolarBear:
                DrawPolarBear(canvas, in c, stepSin, breathe, isWaving || isSipping || isDragged, isMoving || isDragged);
                break;
            case Species.Reindeer:
                DrawReindeerChar(canvas, in c, stepSin, breathe, isWaving || isSipping || isDragged, isMoving || isDragged);
                break;
            default:
                DrawElf(canvas, in c, stepSin, breathe, isWaving || isSipping || isDragged, isMoving || isDragged);
                break;
        }

        // 手持道具层：冒热气的暖暖热可可杯 / 滑雪杖
        if (isSipping)
        {
            DrawHotCocoaMug(canvas, 11.5f, -21.5f, c.AnimTime);
        }
        else if (isSkiing)
        {
            DrawSkiPoles(canvas, c.AnimTime);
        }

        // 手里正在团的小雪球
        if (c.HasSnowball || isCrouching)
        {
            float ballRadius = isCrouching ? 1.8f + c.SnowballGrow * 3.4f : 5.0f;
            float ballX = c.State == CharacterState.ThrowSnowball ? 14.5f : 12.2f;
            float ballY = c.State == CharacterState.ThrowSnowball ? -27.5f : -16.5f;
            canvas.DrawCircle(ballX, ballY, ballRadius, _snowballPaint);
            canvas.DrawCircle(ballX, ballY, ballRadius, _snowballOutlinePaint);
        }

        canvas.Restore();

        // 头顶小情绪气泡
        if (c.Emote != EmoteType.None && c.EmoteTimer > 0f)
        {
            DrawEmote(canvas, c.X + shakeX, c.Y - walkBob - 66f, c.Emote, c.EmoteTimer);
        }
    }

    private void DrawPenguin(SKCanvas canvas, in CharacterData c, float stepSin, float breathe, bool isWaving, bool isMoving)
    {
        // 橘色小脚丫
        canvas.DrawOval(-5.5f + stepSin * 4.5f, -2.5f - MathF.Max(0f, stepSin) * 2.5f, 5.2f, 2.8f, _orangePaint);
        canvas.DrawOval(5.5f - stepSin * 4.5f, -2.5f - MathF.Max(0f, -stepSin) * 2.5f, 5.2f, 2.8f, _orangePaint);

        // 圆滚滚企鹅身体（总高约 52px）
        canvas.DrawOval(0f, -25f - breathe * 0.4f, 15.5f, 21.5f, _penguinDarkPaint);
        canvas.DrawOval(0f, -25f - breathe * 0.4f, 15.5f, 21.5f, _outlinePaint);
        // 奶白肚皮
        canvas.DrawOval(2.2f, -21.5f, 10.6f, 15.5f, _whitePaint);

        // 红色暖暖围巾
        canvas.DrawRoundRect(new SKRect(-12.5f, -33f, 12.5f, -27.5f), 3f, 3f, _redPaint);
        canvas.DrawRoundRect(new SKRect(-12.5f, -33f, 12.5f, -27.5f), 3f, 3f, _outlinePaint);
        canvas.DrawRoundRect(new SKRect(-14f, -28f, -9f, -18f), 2.5f, 2.5f, _redPaint);

        // 翅膀拍动
        float wingAngle = isWaving ? -120f + MathF.Sin(c.AnimTime * 18f) * 22f : (isMoving ? stepSin * 26f : 12f);
        canvas.Save();
        canvas.Translate(8.5f, -25f);
        canvas.RotateDegrees(wingAngle);
        canvas.DrawOval(0f, 7f, 4.2f, 9.5f, _penguinDarkPaint);
        canvas.Restore();

        // 眼睛、腮红与橘色小扁嘴
        DrawCuteFace(canvas, in c, 2.5f, -38.5f, isWaving, drawMouth: false);
        _workPath.Reset();
        _workPath.MoveTo(9.5f, -38.5f);
        _workPath.LineTo(16.8f, -36.5f);
        _workPath.LineTo(9.5f, -34.2f);
        _workPath.Close();
        canvas.DrawPath(_workPath, _orangePaint);
        canvas.DrawPath(_workPath, _outlinePaint);

        // 迷你红圣诞帽
        DrawSantaHat(canvas, -1f, -45.5f, stepSin);
    }

    private void DrawPolarBear(SKCanvas canvas, in CharacterData c, float stepSin, float breathe, bool isWaving, bool isMoving)
    {
        // 圆润小短腿
        canvas.DrawCircle(-5.5f + stepSin * 5.2f, -4f - MathF.Max(0f, stepSin) * 3f, 4.4f, _whitePaint);
        canvas.DrawCircle(-5.5f + stepSin * 5.2f, -4f - MathF.Max(0f, stepSin) * 3f, 4.4f, _outlinePaint);
        canvas.DrawCircle(5.5f - stepSin * 5.2f, -4f - MathF.Max(0f, -stepSin) * 3f, 4.4f, _whitePaint);
        canvas.DrawCircle(5.5f - stepSin * 5.2f, -4f - MathF.Max(0f, -stepSin) * 3f, 4.4f, _outlinePaint);

        // 奶白圆润小熊身 + 绿色节日围巾
        canvas.DrawRoundRect(new SKRect(-13.5f, -30f - breathe * 0.4f, 13.5f, -6.5f), 11f, 11f, _whitePaint);
        canvas.DrawRoundRect(new SKRect(-13.5f, -30f - breathe * 0.4f, 13.5f, -6.5f), 11f, 11f, _outlinePaint);

        canvas.DrawRoundRect(new SKRect(-11.5f, -31.5f, 11.5f, -26.2f), 3f, 3f, _redPaint);
        canvas.DrawRoundRect(new SKRect(-11.5f, -31.5f, 11.5f, -26.2f), 3f, 3f, _outlinePaint);

        // 头部（带独立俏皮歪头）+ 圆圆熊耳朵
        canvas.Save();
        canvas.Translate(0f, -34f);
        canvas.RotateDegrees(c.HeadTilt);
        canvas.Translate(0f, 34f);

        canvas.DrawCircle(-9.5f, -48.5f, 4.8f, _whitePaint);
        canvas.DrawCircle(-9.5f, -48.5f, 4.8f, _outlinePaint);
        canvas.DrawCircle(-9.5f, -48.5f, 2.3f, _earInnerPaint);
        canvas.DrawCircle(9.5f, -48.5f, 4.8f, _whitePaint);
        canvas.DrawCircle(9.5f, -48.5f, 4.8f, _outlinePaint);
        canvas.DrawCircle(9.5f, -48.5f, 2.3f, _earInnerPaint);

        canvas.DrawCircle(0f, -40.5f, 12.6f, _whitePaint);
        canvas.DrawCircle(0f, -40.5f, 12.6f, _outlinePaint);

        DrawCuteFace(canvas, in c, 1.5f, -40.5f, isWaving, drawMouth: true);
        // 小黑熊鼻
        canvas.DrawOval(5.2f + c.LookOffsetX * 0.6f, -38.0f, 2.5f, 1.7f, _eyePaint);
        DrawSantaHat(canvas, -1f, -50.5f, stepSin);
        canvas.Restore();

        // 小熊前爪
        float armAngle = isWaving ? -135f + MathF.Sin(c.AnimTime * 18f) * 24f : (isMoving ? stepSin * 30f : 8f);
        canvas.Save();
        canvas.Translate(7.5f, -23f);
        canvas.RotateDegrees(armAngle);
        canvas.DrawRoundRect(new SKRect(-3.6f, -1f, 3.6f, 10.5f), 3.6f, 3.6f, _whitePaint);
        canvas.DrawRoundRect(new SKRect(-3.6f, -1f, 3.6f, 10.5f), 3.6f, 3.6f, _outlinePaint);
        canvas.Restore();
    }

    private void DrawReindeerChar(SKCanvas canvas, in CharacterData c, float stepSin, float breathe, bool isWaving, bool isMoving)
    {
        // 小蹄子
        canvas.DrawCircle(-5.0f + stepSin * 5.8f, -3.5f - MathF.Max(0f, stepSin) * 3.2f, 3.8f, _penguinDarkPaint);
        canvas.DrawCircle(5.0f - stepSin * 5.8f, -3.5f - MathF.Max(0f, -stepSin) * 3.2f, 3.8f, _penguinDarkPaint);

        // 暖棕小鹿身 + 浅奶色肚皮 + 金铃铛红项圈
        canvas.DrawRoundRect(new SKRect(-12f, -29.5f - breathe * 0.4f, 12f, -6.2f), 10f, 10f, _deerBrownPaint);
        canvas.DrawRoundRect(new SKRect(-12f, -29.5f - breathe * 0.4f, 12f, -6.2f), 10f, 10f, _outlinePaint);
        canvas.DrawOval(2f, -17.5f, 6.8f, 8.5f, _deerLightPaint);

        canvas.DrawRoundRect(new SKRect(-10.5f, -30.5f, 10.5f, -26.2f), 2.2f, 2.2f, _redPaint);
        canvas.DrawCircle(4.5f, -26.2f, 3.0f, _goldPaint);
        canvas.DrawCircle(4.5f, -26.2f, 3.0f, _outlinePaint);

        // 头部 + 精致双鹿角 + 鲁道夫小红鼻
        canvas.Save();
        canvas.Translate(0f, -33f);
        canvas.RotateDegrees(c.HeadTilt);
        canvas.Translate(0f, 33f);

        // 鹿角
        canvas.DrawLine(-5f, -49f, -10f, -59f, _antlerPaint);
        canvas.DrawLine(-7.5f, -54f, -3.5f, -56.5f, _antlerPaint);
        canvas.DrawLine(5f, -49f, 10f, -59f, _antlerPaint);
        canvas.DrawLine(7.5f, -54f, 3.5f, -56.5f, _antlerPaint);

        canvas.DrawCircle(0f, -40f, 11.8f, _deerBrownPaint);
        canvas.DrawCircle(0f, -40f, 11.8f, _outlinePaint);
        canvas.DrawOval(4.5f, -36.5f, 6.5f, 4.8f, _deerLightPaint);

        DrawCuteFace(canvas, in c, 1.2f, -41f, isWaving, drawMouth: true);
        canvas.DrawCircle(7.5f + c.LookOffsetX * 0.5f, -37.5f, 3.0f, _redPaint);
        canvas.Restore();

        // 小鹿前肢
        float armAngle = isWaving ? -130f + MathF.Sin(c.AnimTime * 18f) * 24f : (isMoving ? stepSin * 32f : 6f);
        canvas.Save();
        canvas.Translate(6.5f, -23f);
        canvas.RotateDegrees(armAngle);
        canvas.DrawRoundRect(new SKRect(-3.2f, -1f, 3.2f, 10f), 3.2f, 3.2f, _deerBrownPaint);
        canvas.DrawRoundRect(new SKRect(-3.2f, -1f, 3.2f, 10f), 3.2f, 3.2f, _outlinePaint);
        canvas.Restore();
    }

    private void DrawElf(SKCanvas canvas, in CharacterData c, float stepSin, float breathe, bool isWaving, bool isMoving)
    {
        // 红靴子
        canvas.DrawOval(-4.8f + stepSin * 5.8f, -3.5f - MathF.Max(0f, stepSin) * 3.4f, 4.8f, 3.2f, _redPaint);
        canvas.DrawOval(4.8f - stepSin * 5.8f, -3.5f - MathF.Max(0f, -stepSin) * 3.4f, 4.8f, 3.2f, _redPaint);

        // 绿色精灵小礼服 + 金扣腰带 + 白色毛领
        canvas.DrawRoundRect(new SKRect(-11.8f, -29.5f - breathe * 0.4f, 11.8f, -6.5f), 9.5f, 9.5f, _greenPaint);
        canvas.DrawRoundRect(new SKRect(-11.8f, -29.5f - breathe * 0.4f, 11.8f, -6.5f), 9.5f, 9.5f, _outlinePaint);
        canvas.DrawRect(new SKRect(-11.4f, -18f, 11.4f, -14.2f), _penguinDarkPaint);
        canvas.DrawRoundRect(new SKRect(-2.5f, -18.5f, 5.5f, -13.6f), 1.5f, 1.5f, _goldPaint);
        canvas.DrawRoundRect(new SKRect(-10.5f, -31.5f, 10.5f, -26.5f), 3f, 3f, _whitePaint);

        // 头部 + 尖尖精灵帽
        canvas.Save();
        canvas.Translate(0f, -33f);
        canvas.RotateDegrees(c.HeadTilt);
        canvas.Translate(0f, 33f);

        canvas.DrawCircle(0f, -40f, 11.4f, _skinPaint);
        canvas.DrawCircle(0f, -40f, 11.4f, _outlinePaint);
        // 精致柔顺微卷刘海
        canvas.DrawOval(-5.5f, -46.5f, 5.5f, 3.2f, _hairPaint);
        canvas.DrawOval(2.5f, -46.8f, 5.8f, 3.0f, _hairPaint);
        DrawCuteFace(canvas, in c, 1.0f, -40f, isWaving, drawMouth: true);

        // 绿色尖顶精灵帽 + 红翻边 + 金色小铃铛
        _workPath.Reset();
        _workPath.MoveTo(-11.5f, -46f);
        _workPath.QuadTo(-2f, -62f, -13f - stepSin * 2.5f, -58f);
        _workPath.QuadTo(6f, -57f, 11.5f, -46f);
        _workPath.Close();
        canvas.DrawPath(_workPath, _greenPaint);
        canvas.DrawPath(_workPath, _outlinePaint);
        canvas.DrawRoundRect(new SKRect(-12.2f, -48.5f, 12.2f, -43.5f), 2.5f, 2.5f, _redPaint);
        canvas.DrawCircle(-13.5f - stepSin * 2.5f, -58f, 3.0f, _goldPaint);
        canvas.Restore();

        // 精灵小手臂
        float armAngle = isWaving ? -135f + MathF.Sin(c.AnimTime * 18f) * 24f : (isMoving ? stepSin * 30f : 6f);
        canvas.Save();
        canvas.Translate(6.5f, -23.5f);
        canvas.RotateDegrees(armAngle);
        canvas.DrawRoundRect(new SKRect(-3.2f, -1f, 3.2f, 9.8f), 3.2f, 3.2f, _greenPaint);
        canvas.DrawCircle(0f, 10.8f, 3.3f, _redPaint);
        canvas.Restore();
    }

    private void DrawSantaHat(SKCanvas canvas, float cx, float baseY, float stepSin)
    {
        _workPath.Reset();
        _workPath.MoveTo(cx - 11f, baseY);
        _workPath.QuadTo(cx, baseY - 16f, cx - 12f - stepSin * 2.5f, baseY - 10f);
        _workPath.QuadTo(cx + 6f, baseY - 12f, cx + 11f, baseY);
        _workPath.Close();
        canvas.DrawPath(_workPath, _redPaint);
        canvas.DrawPath(_workPath, _outlinePaint);

        canvas.DrawRoundRect(new SKRect(cx - 11.8f, baseY - 2.6f, cx + 11.8f, baseY + 2.4f), 2.5f, 2.5f, _whitePaint);
        canvas.DrawRoundRect(new SKRect(cx - 11.8f, baseY - 2.6f, cx + 11.8f, baseY + 2.4f), 2.5f, 2.5f, _outlinePaint);
        canvas.DrawCircle(cx - 12.8f - stepSin * 2.5f, baseY - 9.5f, 3.4f, _whitePaint);
    }

    private void DrawCuteFace(SKCanvas canvas, in CharacterData c, float baseX, float eyeYBase, bool isWaving, bool drawMouth)
    {
        float lookX = c.LookOffsetX;
        float eyeY = eyeYBase + c.LookOffsetY;
        bool isBlinking = c.BlinkProgress > 0.15f && c.BlinkProgress < 0.85f;

        // 软萌腮红
        canvas.DrawOval(baseX - 3.2f, eyeYBase + 3.6f, 2.6f, 1.4f, _blushPaint);
        canvas.DrawOval(baseX + 7.2f, eyeYBase + 3.6f, 2.5f, 1.4f, _blushPaint);

        if (isBlinking)
        {
            canvas.DrawLine(baseX - 1.2f + lookX, eyeY, baseX + 1.8f + lookX, eyeY, _outlinePaint);
            canvas.DrawLine(baseX + 4.8f + lookX, eyeY, baseX + 7.8f + lookX, eyeY, _outlinePaint);
        }
        else if (isWaving)
        {
            _workPath.Reset();
            _workPath.MoveTo(baseX - 1.2f + lookX, eyeY + 0.8f);
            _workPath.QuadTo(baseX + 0.3f + lookX, eyeY - 2.2f, baseX + 1.8f + lookX, eyeY + 0.8f);
            _workPath.MoveTo(baseX + 4.8f + lookX, eyeY + 0.8f);
            _workPath.QuadTo(baseX + 6.3f + lookX, eyeY - 2.2f, baseX + 7.8f + lookX, eyeY + 0.8f);
            canvas.DrawPath(_workPath, _outlinePaint);
        }
        else
        {
            canvas.DrawOval(baseX + 0.3f + lookX, eyeY, 2.0f, 2.3f, _eyePaint);
            canvas.DrawCircle(baseX + 0.9f + lookX, eyeY - 0.8f, 0.78f, _whitePaint);
            canvas.DrawCircle(baseX - 0.2f + lookX, eyeY + 0.8f, 0.42f, _whitePaint);

            canvas.DrawOval(baseX + 6.3f + lookX, eyeY, 2.0f, 2.3f, _eyePaint);
            canvas.DrawCircle(baseX + 6.9f + lookX, eyeY - 0.8f, 0.78f, _whitePaint);
            canvas.DrawCircle(baseX + 5.8f + lookX, eyeY + 0.8f, 0.42f, _whitePaint);
        }

        if (drawMouth)
        {
            if (c.ShakeTimer > 0f)
            {
                canvas.DrawCircle(baseX + 3.4f + lookX * 0.5f, eyeYBase + 4.8f, 1.7f, _outlinePaint);
            }
            else
            {
                _workPath.Reset();
                _workPath.MoveTo(baseX + 1.6f + lookX * 0.5f, eyeYBase + 4.5f);
                _workPath.QuadTo(baseX + 3.4f + lookX * 0.5f, eyeYBase + 6.4f, baseX + 5.2f + lookX * 0.5f, eyeYBase + 4.5f);
                canvas.DrawPath(_workPath, _outlinePaint);
            }
        }
    }

    private void DrawParachute(SKCanvas canvas, float openProgress)
    {
        // Ease-out 伞面弹开缩放
        float inv = 1f - openProgress;
        float ease = 1f - inv * inv * inv;
        float canopyY = -88f;
        float rx = 28f * ease;
        float ry = 20f * ease;

        // 4 根细伞绳连到小家伙双手附近
        canvas.DrawLine(-rx * 0.88f, canopyY, -6f, -34f, _parachuteCordPaint);
        canvas.DrawLine(-rx * 0.30f, canopyY - 2f, -3f, -34f, _parachuteCordPaint);
        canvas.DrawLine(rx * 0.30f, canopyY - 2f, 3f, -34f, _parachuteCordPaint);
        canvas.DrawLine(rx * 0.88f, canopyY, 6f, -34f, _parachuteCordPaint);

        // 红白相间精致半圆伞面
        var canopyRect = new SKRect(-rx, canopyY - ry, rx, canopyY + ry);
        canvas.DrawArc(canopyRect, 180f, 180f, true, _redPaint);
        // 中间奶白拼片
        var midRect = new SKRect(-rx * 0.42f, canopyY - ry, rx * 0.42f, canopyY + ry);
        canvas.DrawArc(midRect, 180f, 180f, true, _whitePaint);
        canvas.DrawArc(canopyRect, 180f, 180f, true, _outlinePaint);
        canvas.DrawCircle(0f, canopyY - ry - 1.5f, 2.2f, _goldPaint);
    }

    private void DrawBalloon(SKCanvas canvas, byte colorIdx, float animTime)
    {
        float bob = MathF.Sin(animTime * 4.5f) * 2.5f;
        float bx = 7f;
        float by = -84f + bob;

        // 弯曲气球细绳连到小家伙手上
        _workPath.Reset();
        _workPath.MoveTo(6f, -28f);
        _workPath.QuadTo(10f, -52f, bx, by + 13f);
        canvas.DrawPath(_workPath, _parachuteCordPaint);

        _balloonPaint.Color = colorIdx switch
        {
            0 => new SKColor(242, 86, 102, 245),  // 莓果红
            1 => new SKColor(82, 178, 246, 245),  // 天空蓝
            2 => new SKColor(250, 198, 72, 245),  // 暖金黄
            _ => new SKColor(244, 134, 196, 245)  // 樱花粉
        };

        canvas.DrawOval(bx, by, 12.5f, 15.0f, _balloonPaint);
        canvas.DrawOval(bx, by, 12.5f, 15.0f, _outlinePaint);
        // 气球高光斑点与底部气嘴
        canvas.DrawOval(bx - 4.2f, by - 5.2f, 2.6f, 4.4f, _whitePaint);
        canvas.DrawCircle(bx, by + 15.2f, 2.0f, _balloonPaint);
    }

    private void DrawSkiEquipment(SKCanvas canvas, float animTime)
    {
        // 圆头微翘双滑雪板
        _workPath.Reset();
        _workPath.MoveTo(-18f, -1.2f);
        _workPath.LineTo(15f, -1.2f);
        _workPath.QuadTo(22f, -1.5f, 24f, -6.5f);
        canvas.DrawPath(_workPath, _skiPaint);
    }

    private void DrawSkiPoles(SKCanvas canvas, float animTime)
    {
        float swing = MathF.Sin(animTime * 9f) * 4f;
        canvas.DrawLine(9f, -20f, -10f + swing, -2f, _outlinePaint);
        canvas.DrawCircle(-9f + swing, -3.5f, 2.2f, _redPaint);
    }

    private void DrawMiniSled(SKCanvas canvas)
    {
        // 金色弯头雪橇滑撬 + 复古红色木质雪橇座板
        _workPath.Reset();
        _workPath.MoveTo(-20f, 4.5f);
        _workPath.LineTo(16f, 4.5f);
        _workPath.QuadTo(24f, 4.5f, 25f, -3.5f);
        canvas.DrawPath(_workPath, _ladderRungPaint);

        canvas.DrawRoundRect(new SKRect(-18f, -3.5f, 17f, 1.5f), 2.5f, 2.5f, _redPaint);
        canvas.DrawRoundRect(new SKRect(-18f, -3.5f, 17f, 1.5f), 2.5f, 2.5f, _outlinePaint);
    }

    private void DrawHotCocoaMug(SKCanvas canvas, float cx, float cy, float animTime)
    {
        // 红白节日马克杯 + 手柄
        canvas.DrawCircle(cx + 4.8f, cy, 2.6f, _outlinePaint);
        canvas.DrawRoundRect(new SKRect(cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.8f), 2.0f, 2.0f, _redPaint);
        canvas.DrawRect(new SKRect(cx - 4.5f, cy - 1.2f, cx + 4.5f, cy + 1.4f), _whitePaint);
        canvas.DrawRoundRect(new SKRect(cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.8f), 2.0f, 2.0f, _outlinePaint);

        // 缓缓上升的暖暖热气波浪线
        float w1 = MathF.Sin(animTime * 4.5f) * 2.2f;
        float w2 = MathF.Cos(animTime * 4.2f + 1f) * 2.2f;
        _workPath.Reset();
        _workPath.MoveTo(cx - 1.8f, cy - 6.5f);
        _workPath.QuadTo(cx - 1.8f + w1, cy - 11.5f, cx - 1.8f - w1 * 0.5f, cy - 16.5f);
        _workPath.MoveTo(cx + 2.0f, cy - 6.5f);
        _workPath.QuadTo(cx + 2.0f + w2, cy - 12.0f, cx + 2.0f - w2 * 0.5f, cy - 17.5f);
        canvas.DrawPath(_workPath, _steamPaint);
    }

    private void DrawEmote(SKCanvas canvas, float cx, float cy, EmoteType emote, float timer)
    {
        float floatY = cy - MathF.Sin(timer * 6f) * 2.2f;
        canvas.DrawCircle(cx, floatY, 7.5f, _emoteBubblePaint);
        canvas.DrawCircle(cx, floatY, 7.5f, _outlinePaint);

        if (emote == EmoteType.Exclaim)
        {
            _emoteAccentPaint.Color = new SKColor(238, 92, 92, 250);
            canvas.DrawRoundRect(new SKRect(cx - 1.3f, floatY - 4.4f, cx + 1.3f, floatY + 1.0f), 1f, 1f, _emoteAccentPaint);
            canvas.DrawCircle(cx, floatY + 3.4f, 1.35f, _emoteAccentPaint);
        }
        else if (emote == EmoteType.Heart)
        {
            _emoteAccentPaint.Color = new SKColor(242, 102, 134, 248);
            canvas.DrawCircle(cx - 2.0f, floatY - 1.0f, 2.2f, _emoteAccentPaint);
            canvas.DrawCircle(cx + 2.0f, floatY - 1.0f, 2.2f, _emoteAccentPaint);
            _workPath.Reset();
            _workPath.MoveTo(cx - 4.0f, floatY - 0.2f);
            _workPath.LineTo(cx, floatY + 4.2f);
            _workPath.LineTo(cx + 4.0f, floatY - 0.2f);
            _workPath.Close();
            canvas.DrawPath(_workPath, _emoteAccentPaint);
        }
        else
        {
            _emoteAccentPaint.Color = new SKColor(78, 156, 236, 248);
            canvas.DrawCircle(cx - 1.4f, floatY + 2.2f, 2.0f, _emoteAccentPaint);
            canvas.DrawRoundRect(new SKRect(cx + 0.1f, floatY - 4.0f, cx + 1.6f, floatY + 2.4f), 0.7f, 0.7f, _emoteAccentPaint);
            canvas.DrawRoundRect(new SKRect(cx + 0.1f, floatY - 4.0f, cx + 4.2f, floatY - 2.4f), 0.7f, 0.7f, _emoteAccentPaint);
        }
    }

    private void InitializeCharacters(float canvasWidth, float groundY, Random rng)
    {
        for (int i = 0; i < CharacterCount; i++)
        {
            float startX = canvasWidth * (0.16f + i * 0.22f) + ((float)rng.NextDouble() - 0.5f) * 60f;
            float dur = 1.8f + (float)rng.NextDouble() * 2.5f;
            _chars[i] = new CharacterData
            {
                Active = true,
                Kind = (Species)(i % 4),
                X = Math.Clamp(startX, 50f, Math.Max(100f, canvasWidth - 50f)),
                Y = groundY,
                Facing = rng.Next(2) == 0 ? 1 : -1,
                FacingScale = 1f,
                State = CharacterState.Walk,
                StateDuration = dur,
                StateTimer = dur,
                AnimTime = (float)(rng.NextDouble() * 5.0),
                BlinkTimer = 1.5f + (float)rng.NextDouble() * 3.0f,
                PlatformHwnd = IntPtr.Zero,
                TargetIndex = -1
            };
        }
    }

    private void DistributeCharactersToPlatforms(IReadOnlyList<TrackedWindow> windows, Random rng)
    {
        int winIdx = 0;
        for (int i = 0; i < CharacterCount - 1 && winIdx < windows.Count; i++)
        {
            while (winIdx < windows.Count)
            {
                var w = windows[winIdx++];
                if (w.VisibleTopSegments.Count == 0) continue;
                var seg = w.VisibleTopSegments[0];
                if (seg.Length < 60f) continue;

                _chars[i].PlatformHwnd = w.Hwnd;
                _chars[i].X = seg.StartX + seg.Length * (0.25f + (float)rng.NextDouble() * 0.5f);
                _chars[i].Y = w.CanvasTop;
                _chars[i].State = CharacterState.Walk;
                break;
            }
        }
    }

    private static bool TryStartClimbDockLadder(
        ref CharacterData c,
        IReadOnlyList<TrackedWindow> windows,
        float groundY,
        Random rng)
    {
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            float dy = groundY - w.CanvasTop;
            if (dy < 35f || dy > 150f || w.CanvasRight - w.CanvasLeft < 300f) continue;

            bool nearLeft = MathF.Abs(c.X - (w.CanvasLeft - 8f)) < 16f && c.Facing == 1;
            bool nearRight = MathF.Abs(c.X - (w.CanvasRight + 8f)) < 16f && c.Facing == -1;
            if ((nearLeft || nearRight) && rng.NextDouble() < 0.65)
            {
                c.State = CharacterState.ClimbLadder;
                c.ClimbTargetHwnd = w.Hwnd;
                c.LadderBottomY = groundY;
                c.LadderTopY = w.CanvasTop;
                c.X = nearLeft ? w.CanvasLeft - 6f : w.CanvasRight + 6f;
                return true;
            }
        }
        return false;
    }

    private bool TryJumpToNearbyPlatform(ref CharacterData c, IReadOnlyList<TrackedWindow> windows, Random rng)
    {
        int bestIdx = -1;
        float bestTargetX = 0f;
        float bestTargetY = 0f;
        float bestScore = float.MaxValue;

        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (w.Hwnd == c.PlatformHwnd || w.VisibleTopSegments.Count == 0) continue;

            float dy = w.CanvasTop - c.Y;
            if (dy < -260f || dy > 420f) continue;

            for (int s = 0; s < w.VisibleTopSegments.Count; s++)
            {
                var seg = w.VisibleTopSegments[s];
                if (seg.Length < 55f) continue;

                float clampedX = Math.Clamp(c.X, seg.StartX + 24f, seg.EndX - 24f);
                float dx = MathF.Abs(clampedX - c.X);
                if (dx > 340f) continue;

                float score = dx + MathF.Abs(dy) * 0.6f + (float)rng.NextDouble() * 60f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                    bestTargetX = clampedX;
                    bestTargetY = w.CanvasTop;
                }
            }
        }

        if (bestIdx < 0) return false;

        float peakY = MathF.Min(c.Y, bestTargetY) - 65f;
        float riseH = MathF.Max(30f, c.Y - peakY);
        float fallH = MathF.Max(30f, bestTargetY - peakY);

        float vy = -MathF.Sqrt(2f * Gravity * riseH);
        float tUp = MathF.Abs(vy) / Gravity;
        float tDown = MathF.Sqrt(2f * fallH / Gravity);
        float totalTime = MathF.Max(0.28f, tUp + tDown);
        float vx = (bestTargetX - c.X) / totalTime;

        c.State = CharacterState.Jump;
        c.PlatformHwnd = IntPtr.Zero;
        c.Vx = vx;
        c.Vy = vy;
        c.Facing = vx >= 0 ? 1 : -1;
        c.Squash = -0.20f;
        return true;
    }

    private bool TryFloatBalloonToHigherPlatform(ref CharacterData c, IReadOnlyList<TrackedWindow> windows, Random rng)
    {
        // 寻找比当前位置更高的任意可见窗口平台（高度差 > 90px，无论多高都能乘气球飘上去！）
        int chosenIdx = -1;
        float chosenX = 0f;
        float chosenY = 0f;
        int matchCount = 0;

        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (w.Hwnd == c.PlatformHwnd || w.VisibleTopSegments.Count == 0) continue;
            if (c.Y - w.CanvasTop < 90f) continue; // 只找更高的平台

            for (int s = 0; s < w.VisibleTopSegments.Count; s++)
            {
                var seg = w.VisibleTopSegments[s];
                if (seg.Length < 70f) continue;

                matchCount++;
                if (rng.Next(matchCount) == 0)
                {
                    chosenIdx = i;
                    chosenX = seg.StartX + seg.Length * (0.25f + (float)rng.NextDouble() * 0.5f);
                    chosenY = w.CanvasTop;
                }
            }
        }

        if (chosenIdx < 0) return false;

        c.State = CharacterState.BalloonFloat;
        c.PlatformHwnd = IntPtr.Zero;
        c.BalloonTargetHwnd = windows[chosenIdx].Hwnd;
        c.BalloonTargetX = chosenX;
        c.BalloonTargetY = chosenY;
        c.BalloonColorIdx = (byte)rng.Next(4);
        c.HasParachute = false;
        c.ParachuteOpen = 0f;
        c.Emote = EmoteType.Music;
        c.EmoteTimer = 1.4f;
        return true;
    }

    private void ChooseNextGroundedState(
        int selfIndex,
        ref CharacterData c,
        SnowHeightmap? platSnow,
        IReadOnlyList<TrackedWindow>? windows,
        float groundY,
        Random rng)
    {
        double roll = rng.NextDouble();

        // 1. 12% 概率切换平台：优先乘彩色气球飘向更高处的窗口，否则抛物线跳向邻近平台
        if (windows != null && windows.Count > 0 && roll < 0.12)
        {
            if (rng.NextDouble() < 0.65 && TryFloatBalloonToHigherPlatform(ref c, windows, rng)) return;
            if (TryJumpToNearbyPlatform(ref c, windows, rng)) return;
        }

        bool hasSnowUnderfoot = platSnow != null && platSnow.GetLocalAverageHeight(c.X, 18f) >= 2.2f;

        // 2. 有足够积雪时，小概率（6%）滚大雪球玩或叠雪人，避免场上雪人过多
        if (hasSnowUnderfoot && roll < 0.16)
        {
            c.State = CharacterState.RollSnowball;
            c.StateDuration = 2.6f + (float)rng.NextDouble() * 1.4f;
            c.StateTimer = c.StateDuration;
            c.SnowballGrow = 0f;
            return;
        }

        // 3. 团雪球打雪仗
        if (hasSnowUnderfoot && FindNearbyTarget(selfIndex, 760f) >= 0 && roll < 0.28)
        {
            c.State = CharacterState.MakeSnowball;
            c.StateDuration = 1.15f + (float)rng.NextDouble() * 0.45f;
            c.StateTimer = c.StateDuration;
            c.SnowballGrow = 0f;
            return;
        }

        // 4. 悠闲冬日生活与道具玩耍：捧热可可、接雪花、滑雪板、小雪橇、悠闲散步与小憩
        if (roll < 0.46)
        {
            // 悠闲发呆 / 呼吸张望（时间拉长，不焦躁）
            c.State = CharacterState.Idle;
            c.MoveSpeedCurrent = 0f;
            c.StateDuration = 2.8f + (float)rng.NextDouble() * 2.8f;
            c.StateTimer = c.StateDuration;
        }
        else if (roll < 0.60)
        {
            // 捧着冒热气的热可可慢慢取暖
            c.State = CharacterState.SipCocoa;
            c.MoveSpeedCurrent = 0f;
            c.StateDuration = 3.8f + (float)rng.NextDouble() * 2.4f;
            c.StateTimer = c.StateDuration;
            c.Emote = EmoteType.Heart;
            c.EmoteTimer = 1.6f;
        }
        else if (roll < 0.70)
        {
            // 仰头优雅转圈接雪花
            c.State = CharacterState.CatchFlake;
            c.MoveSpeedCurrent = 0f;
            c.StateDuration = 2.8f + (float)rng.NextDouble() * 1.6f;
            c.StateTimer = c.StateDuration;
            c.Emote = EmoteType.Music;
            c.EmoteTimer = 1.5f;
        }
        else if (roll < 0.78)
        {
            c.State = CharacterState.SkiSlide;
            if (rng.NextDouble() < 0.4) c.Facing = -c.Facing;
            c.StateDuration = 2.2f + (float)rng.NextDouble() * 1.8f;
            c.StateTimer = c.StateDuration;
            c.Emote = EmoteType.Music;
            c.EmoteTimer = 1.2f;
        }
        else if (roll < 0.84)
        {
            c.State = CharacterState.SledRide;
            if (rng.NextDouble() < 0.4) c.Facing = -c.Facing;
            c.StateDuration = 2.0f + (float)rng.NextDouble() * 1.6f;
            c.StateTimer = c.StateDuration;
            c.Emote = EmoteType.Music;
            c.EmoteTimer = 1.2f;
        }
        else
        {
            c.State = CharacterState.Walk;
            if (rng.NextDouble() < 0.35) c.Facing = -c.Facing;
            c.StateDuration = 2.8f + (float)rng.NextDouble() * 2.6f;
            c.StateTimer = c.StateDuration;
        }
    }

    private int FindNearbyTarget(int selfIndex, float maxDist)
    {
        int best = -1;
        float bestDistSq = maxDist * maxDist;
        float sx = _chars[selfIndex].X;
        float sy = _chars[selfIndex].Y;

        for (int i = 0; i < CharacterCount; i++)
        {
            if (i == selfIndex || !_chars[i].Active) continue;
            float dx = _chars[i].X - sx;
            float dy = _chars[i].Y - sy;
            float dSq = dx * dx + dy * dy;
            if (dSq > 54f * 54f && dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = i;
            }
        }
        return best;
    }

    private void LaunchSnowball(int ownerIndex, int targetIndex)
    {
        int slot = -1;
        for (int i = 0; i < MaxSnowballs; i++)
        {
            if (!_snowballs[i].Active) { slot = i; break; }
        }
        if (slot < 0) return;

        ref readonly var owner = ref _chars[ownerIndex];
        float startX = owner.X + owner.Facing * 14f;
        float startY = owner.Y - 28f;
        float vx = owner.Facing * 240f;
        float vy = -190f;

        if (targetIndex >= 0 && targetIndex < CharacterCount && _chars[targetIndex].Active)
        {
            ref readonly var target = ref _chars[targetIndex];
            float dx = target.X - startX;
            float dy = (target.Y - 28f) - startY;
            float flightTime = Math.Clamp(MathF.Abs(dx) / 290f, 0.35f, 1.15f);
            float g = Gravity * 0.72f;
            vx = dx / flightTime;
            vy = (dy - 0.5f * g * flightTime * flightTime) / flightTime;
        }

        _snowballs[slot] = new ThrownSnowball
        {
            Active = true,
            X = startX,
            Y = startY,
            Vx = vx,
            Vy = vy,
            OwnerIndex = ownerIndex
        };
    }

    private static void SpawnSnowballSplash(
        float x,
        float y,
        Random rng,
        Action<float, float, float, float, float> spawnBurst)
    {
        for (int i = 0; i < 12; i++)
        {
            float angle = (float)(rng.NextDouble() * Math.PI * 2);
            float speed = 42f + (float)rng.NextDouble() * 98f;
            spawnBurst(x, y, MathF.Cos(angle) * speed, MathF.Sin(angle) * speed - 40f, 2.0f + (float)rng.NextDouble() * 2.0f);
        }
    }

    private static bool TryGetPlatformBounds(
        IntPtr hwnd,
        float x,
        float canvasWidth,
        SnowHeightmap groundSnow,
        IReadOnlyList<TrackedWindow>? windows,
        out float left,
        out float right,
        out float y,
        out SnowHeightmap? snow)
    {
        if (hwnd == IntPtr.Zero)
        {
            left = 14f;
            right = canvasWidth - 14f;
            y = groundSnow.SurfaceY;
            snow = groundSnow;
            return true;
        }

        if (windows != null)
        {
            for (int i = 0; i < windows.Count; i++)
            {
                var w = windows[i];
                if (w.Hwnd != hwnd) continue;

                for (int s = 0; s < w.VisibleTopSegments.Count; s++)
                {
                    var seg = w.VisibleTopSegments[s];
                    if (x >= seg.StartX - 8f && x <= seg.EndX + 8f)
                    {
                        left = seg.StartX;
                        right = seg.EndX;
                        y = w.CanvasTop;
                        snow = w.Heightmap;
                        return true;
                    }
                }
            }
        }

        left = 0f;
        right = 0f;
        y = groundSnow.SurfaceY;
        snow = null;
        return false;
    }

    private static bool TryFindLandingPlatform(
        float x,
        float prevY,
        float currY,
        float groundY,
        IReadOnlyList<TrackedWindow>? windows,
        out IntPtr landedHwnd,
        out float landedY)
    {
        if (windows != null)
        {
            for (int i = 0; i < windows.Count; i++)
            {
                var w = windows[i];
                if (prevY <= w.CanvasTop + 6f && currY >= w.CanvasTop)
                {
                    for (int s = 0; s < w.VisibleTopSegments.Count; s++)
                    {
                        var seg = w.VisibleTopSegments[s];
                        if (x >= seg.StartX + 6f && x <= seg.EndX - 6f)
                        {
                            landedHwnd = w.Hwnd;
                            landedY = w.CanvasTop;
                            return true;
                        }
                    }
                }
            }
        }

        if (currY >= groundY)
        {
            landedHwnd = IntPtr.Zero;
            landedY = groundY;
            return true;
        }

        landedHwnd = IntPtr.Zero;
        landedY = groundY;
        return false;
    }

    public void Dispose()
    {
        _shadowPaint.Dispose();
        _outlinePaint.Dispose();
        _whitePaint.Dispose();
        _penguinDarkPaint.Dispose();
        _orangePaint.Dispose();
        _redPaint.Dispose();
        _greenPaint.Dispose();
        _goldPaint.Dispose();
        _deerBrownPaint.Dispose();
        _deerLightPaint.Dispose();
        _antlerPaint.Dispose();
        _skinPaint.Dispose();
        _blushPaint.Dispose();
        _eyePaint.Dispose();
        _snowballPaint.Dispose();
        _snowballOutlinePaint.Dispose();
        _ladderWoodPaint.Dispose();
        _ladderRungPaint.Dispose();
        _skiPaint.Dispose();
        _steamPaint.Dispose();
        _earInnerPaint.Dispose();
        _hairPaint.Dispose();
        _parachuteCordPaint.Dispose();
        _balloonPaint.Dispose();
        _emoteBubblePaint.Dispose();
        _emoteAccentPaint.Dispose();
        _workPath.Dispose();
    }
}
