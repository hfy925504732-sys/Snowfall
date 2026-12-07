using System.Text;
using SnowDesktop.Native;

namespace SnowDesktop.Core;

/// <summary>
/// 被追踪的可见窗口状态，包含真实无阴影边框、未被遮挡的顶边线段以及专属 1D 积雪高度图。
/// </summary>
internal sealed class TrackedWindow
{
    public IntPtr Hwnd;
    public Win32Interop.RECT Bounds;
    public float CanvasLeft;
    public float CanvasTop;
    public float CanvasRight;
    public float CanvasBottom;
    public bool CanAccumulateSnow;
    public int LastSeenFrame;

    /// <summary>
    /// 当前帧中未被上层窗口遮挡的顶部有效线段（画布坐标系）。
    /// </summary>
    public readonly List<VisibleSegment> VisibleTopSegments = new(4);

    /// <summary>
    /// 本窗口顶部专属的 1D 积雪高度图。
    /// </summary>
    public readonly SnowHeightmap Heightmap = new(256);
}

/// <summary>
/// 窗口追踪器：每 100ms 抓取主显示器上的所有可见顶层窗口，
/// 计算 Z-Order 遮挡裁剪，并在窗口移动超过 5px 或关闭时触发雪崩事件。
/// </summary>
internal sealed class WindowTracker
{
    private const int AvalancheMoveThresholdPx = 5;
    private const int MinWindowWidthPx = 64;
    private const int MinWindowHeightPx = 22;

    private static readonly HashSet<string> IgnoredClassNames = new(StringComparer.Ordinal)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "DV2ControlHost",
        "MsgrIMEWindowClass",
        "SysShadow",
        "Button",
        "EdgeUiInputTopWndClass",
        "EdgeUiInputWndClass",
        "ForegroundStaging",
        "MultitaskingViewFrame",
        "TaskListThumbnailWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "Windows.UI.Core.CoreWindow"
    };

    private readonly Dictionary<IntPtr, TrackedWindow> _windowMap = new(64);
    private readonly List<TrackedWindow> _activeWindows = new(64);
    private readonly Stack<TrackedWindow> _pool = new(32);

    // 复用缓冲区，避免每 100ms 轮询产生 GC 垃圾
    private readonly List<Win32Interop.RECT> _occluders = new(64);
    private readonly List<VisibleSegment> _tempSegmentsA = new(8);
    private readonly List<VisibleSegment> _tempSegmentsB = new(8);
    private readonly List<IntPtr> _staleHandles = new(16);
    private readonly Dictionary<uint, byte> _procTypeCache = new(32); // 0=普通, 1=cleardock-helper, 2=ClearDock主进程
    private readonly StringBuilder _classNameBuffer = new(128);
    private readonly Win32Interop.EnumWindowsProc _enumCallback;

    private IntPtr _selfHwnd;
    private uint _selfPid;
    private IntPtr _shellHwnd;
    private IntPtr _desktopHwnd;
    private Win32Interop.RECT _monitorRect;
    private Win32Interop.RECT _workRect;
    private float _windowMaxSnowHeight = 26f;
    private int _frameCounter;

    /// <summary>
    /// 窗口移动超过阈值或关闭时触发：参数为 (旧高度图, 水平位移dx, 垂直位移dy)。
    /// </summary>
    public Action<SnowHeightmap, float, float>? OnAvalanche;

    public IReadOnlyList<TrackedWindow> ActiveWindows => _activeWindows;

    public WindowTracker()
    {
        _enumCallback = EnumWindowCallback;
    }

    public void Configure(
        IntPtr selfHwnd,
        Win32Interop.RECT monitorRect,
        Win32Interop.RECT workRect,
        float windowMaxSnowHeight)
    {
        _selfHwnd = selfHwnd;
        _selfPid = (uint)Environment.ProcessId;
        _monitorRect = monitorRect;
        _workRect = workRect;
        _windowMaxSnowHeight = windowMaxSnowHeight;
        _shellHwnd = Win32Interop.GetShellWindow();
        _desktopHwnd = Win32Interop.GetDesktopWindow();
    }

    public void UpdateMaxSnowHeight(float maxHeight)
    {
        _windowMaxSnowHeight = maxHeight;
        foreach (var win in _windowMap.Values)
        {
            win.Heightmap.UpdateMaxHeight(maxHeight);
        }
    }

    public void ClearAllSnow()
    {
        foreach (var win in _windowMap.Values)
        {
            win.Heightmap.Clear();
        }
    }

    /// <summary>
    /// 执行一次完整的窗口扫描、遮挡裁剪与移动/关闭雪崩检测。
    /// </summary>
    public void Poll()
    {
        _frameCounter++;
        _activeWindows.Clear();
        _occluders.Clear();

        Win32Interop.EnumWindows(_enumCallback, IntPtr.Zero);

        // 找出已关闭、最小化或变为不可见的窗口，触发雪崩并回收对象
        _staleHandles.Clear();
        foreach (var kv in _windowMap)
        {
            if (kv.Value.LastSeenFrame != _frameCounter)
            {
                _staleHandles.Add(kv.Key);
            }
        }

        for (int i = 0; i < _staleHandles.Count; i++)
        {
            IntPtr hwnd = _staleHandles[i];
            if (_windowMap.TryGetValue(hwnd, out var staleWin))
            {
                if (staleWin.Heightmap.HasSnow)
                {
                    OnAvalanche?.Invoke(staleWin.Heightmap, 0f, 0f);
                }

                staleWin.Heightmap.Clear();
                staleWin.VisibleTopSegments.Clear();
                _windowMap.Remove(hwnd);
                _pool.Push(staleWin);
            }
        }
    }

    private bool EnumWindowCallback(IntPtr hWnd, IntPtr lParam)
    {
        if (hWnd == _selfHwnd || hWnd == _shellHwnd || hWnd == _desktopHwnd)
        {
            return true;
        }

        // 过滤掉本软件自身的所有窗口（含悬浮窗与控制面板窗口）
        Win32Interop.GetWindowThreadProcessId(hWnd, out uint winPid);
        if (winPid == _selfPid)
        {
            return true;
        }

        if (!Win32Interop.IsWindowVisible(hWnd) || Win32Interop.IsIconic(hWnd))
        {
            return true;
        }

        if (Win32Interop.IsWindowCloaked(hWnd))
        {
            return true;
        }

        long exStyle = Win32Interop.GetWindowLongPtr(hWnd, Win32Interop.GWL_EXSTYLE).ToInt64();
        bool isTransparent = (exStyle & Win32Interop.WS_EX_TRANSPARENT) != 0;
        bool isLayered = (exStyle & Win32Interop.WS_EX_LAYERED) != 0;
        byte procType = GetProcessType(hWnd);
        bool isClearDockHelper = procType == 1;

        // 排除 ClearDock 全屏透明渲染主壳，防止点击 Dock 时它变成遮挡体吞掉所有装饰
        if (procType == 2)
        {
            return true;
        }

        // 跳过所有第三方透明穿透窗、自绘抠图分层窗（WS_EX_LAYERED），仅明确保留澄台 (cleardock-helper) 白名单
        if (!isClearDockHelper && (isTransparent || isLayered))
        {
            return true;
        }

        // 跳过使用 SetWindowRgn 裁剪出的不规则异形窗口（COMPLEXREGION），杜绝积雪落在透明抠图区
        if (!isClearDockHelper && Win32Interop.GetWindowRgnBox(hWnd, out _) == Win32Interop.COMPLEXREGION)
        {
            return true;
        }

        _classNameBuffer.Clear();
        int len = Win32Interop.GetClassName(hWnd, _classNameBuffer, _classNameBuffer.Capacity);
        if (len > 0 && IgnoredClassNames.Contains(_classNameBuffer.ToString()))
        {
            return true;
        }

        if (!Win32Interop.TryGetExtendedFrameBounds(hWnd, out var rect))
        {
            return true;
        }

        // 澄台 (cleardock-helper) 的毛玻璃窗口四周自带透明外阴影与圆角，
        // 向内收缩至真实可见顶边与平直段，确保积雪与小角色严丝合缝贴合
        if (isClearDockHelper)
        {
            const int verticalShadowInset = 14;
            const int horizontalRoundInset = 24;
            rect.Top += verticalShadowInset;
            rect.Bottom -= verticalShadowInset;
            rect.Left += horizontalRoundInset;
            rect.Right -= horizontalRoundInset;
        }

        if (rect.Width < MinWindowWidthPx || rect.Height < MinWindowHeightPx)
        {
            return true;
        }

        // 与主显示器完全不相交则忽略（使用 _monitorRect 而非 _workRect，以覆盖底部 Dock 栏与顶部灵动胶囊）
        if (rect.Right <= _monitorRect.Left || rect.Left >= _monitorRect.Right ||
            rect.Bottom <= _monitorRect.Top || rect.Top >= _monitorRect.Bottom)
        {
            return true;
        }

        // 转换为主显示器物理像素画布坐标
        float canvasLeft = rect.Left - _monitorRect.Left;
        float canvasTop = rect.Top - _monitorRect.Top;
        float canvasRight = rect.Right - _monitorRect.Left;
        float canvasBottom = rect.Bottom - _monitorRect.Top;

        // 限制在主显示器水平可见范围内
        float clippedLeft = MathF.Max(canvasLeft, 0f);
        float clippedRight = MathF.Min(canvasRight, _monitorRect.Width);

        // 仅当窗口几乎占满整个屏幕宽度且贴紧顶端时，才视为最大化/全屏窗口（不积雪但计入遮挡）
        // 顶部窄条窗口（如灵动胶囊）与底部 Dock 栏均可正常积雪
        bool isFullScreenOverlay = rect.Width >= _monitorRect.Width - 20 && rect.Height >= _monitorRect.Height - 20;
        if (isFullScreenOverlay && isTransparent)
        {
            return true;
        }

        bool isMaximizedOrFullWidthTop = rect.Width >= _workRect.Width - 20 && rect.Top <= _monitorRect.Top + 6;
        bool topInSnowZone = !isMaximizedOrFullWidthTop
            && rect.Top >= _monitorRect.Top + 2
            && rect.Top <= _monitorRect.Bottom - 18
            && clippedRight - clippedLeft >= 30f;

        if (!_windowMap.TryGetValue(hWnd, out var tracked))
        {
            tracked = _pool.Count > 0 ? _pool.Pop() : new TrackedWindow();
            tracked.Hwnd = hWnd;
            tracked.Bounds = rect;
            tracked.CanvasLeft = canvasLeft;
            tracked.CanvasTop = canvasTop;
            tracked.CanvasRight = canvasRight;
            tracked.CanvasBottom = canvasBottom;
            tracked.Heightmap.Reset(canvasLeft, canvasTop, rect.Width, _windowMaxSnowHeight);
            _windowMap[hWnd] = tracked;
        }
        else
        {
            int dx = rect.Left - tracked.Bounds.Left;
            int dy = rect.Top - tracked.Bounds.Top;
            int dRight = rect.Right - tracked.Bounds.Right;
            int dBottom = rect.Bottom - tracked.Bounds.Bottom;

            bool movedOrResized = Math.Abs(dx) > AvalancheMoveThresholdPx
                || Math.Abs(dy) > AvalancheMoveThresholdPx
                || Math.Abs(dRight) > AvalancheMoveThresholdPx
                || Math.Abs(dBottom) > AvalancheMoveThresholdPx;

            if (movedOrResized)
            {
                // 澄台 Dock 栏在鼠标悬停放大图标时会发生水平伸缩及顶部微微上浮，平滑保留原有积雪绝不误清雪
                if (isClearDockHelper && Math.Abs(dy) <= 60)
                {
                    tracked.Bounds = rect;
                    tracked.CanvasLeft = canvasLeft;
                    tracked.CanvasTop = canvasTop;
                    tracked.CanvasRight = canvasRight;
                    tracked.CanvasBottom = canvasBottom;
                    tracked.Heightmap.ResizePreservingSnow(canvasLeft, canvasTop, rect.Width, _windowMaxSnowHeight);
                }
                else
                {
                    if (tracked.Heightmap.HasSnow)
                    {
                        OnAvalanche?.Invoke(tracked.Heightmap, dx, dy);
                    }

                    tracked.Bounds = rect;
                    tracked.CanvasLeft = canvasLeft;
                    tracked.CanvasTop = canvasTop;
                    tracked.CanvasRight = canvasRight;
                    tracked.CanvasBottom = canvasBottom;
                    tracked.Heightmap.Reset(canvasLeft, canvasTop, rect.Width, _windowMaxSnowHeight);
                }
            }
        }

        tracked.LastSeenFrame = _frameCounter;
        tracked.VisibleTopSegments.Clear();

        if (topInSnowZone)
        {
            ComputeVisibleTopSegments(clippedLeft, clippedRight, rect.Top, tracked.VisibleTopSegments);
            tracked.CanAccumulateSnow = tracked.VisibleTopSegments.Count > 0;
        }
        else
        {
            tracked.CanAccumulateSnow = false;
        }

        if (tracked.CanAccumulateSnow)
        {
            _activeWindows.Add(tracked);
        }

        // 将非透明普通窗口加入遮挡体列表，防止透明壳层误遮挡下方正常窗口
        if (!isTransparent)
        {
            _occluders.Add(rect);
        }

        return true;
    }

    private byte GetProcessType(IntPtr hWnd)
    {
        Win32Interop.GetWindowThreadProcessId(hWnd, out uint pid);
        if (pid == 0) return 0;

        if (_procTypeCache.TryGetValue(pid, out byte cached))
        {
            return cached;
        }

        byte kind = 0;
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            string name = proc.ProcessName;
            if (name.Contains("cleardock-helper", StringComparison.OrdinalIgnoreCase))
            {
                kind = 1;
            }
            else if (name.Contains("ClearDock", StringComparison.OrdinalIgnoreCase))
            {
                kind = 2;
            }
        }
        catch
        {
            kind = 0;
        }

        if (_procTypeCache.Count > 128)
        {
            _procTypeCache.Clear();
        }
        _procTypeCache[pid] = kind;
        return kind;
    }

    /// <summary>
    /// 用所有上层窗口矩形对当前窗口顶边 [startX, endX] 做水平差集裁剪。
    /// </summary>
    private void ComputeVisibleTopSegments(
        float startX,
        float endX,
        int windowTopPhysicalY,
        List<VisibleSegment> result)
    {
        _tempSegmentsA.Clear();
        _tempSegmentsA.Add(new VisibleSegment(startX, endX));

        for (int i = 0; i < _occluders.Count; i++)
        {
            var occ = _occluders[i];
            // 仅当上层窗口在垂直方向覆盖当前窗口顶边（含上方雪堆余量 16px）时才发生遮挡
            if (occ.Top > windowTopPhysicalY + 2 || occ.Bottom < windowTopPhysicalY - 2)
            {
                continue;
            }

            float occLeft = occ.Left - _monitorRect.Left;
            float occRight = occ.Right - _monitorRect.Left;

            _tempSegmentsB.Clear();
            for (int s = 0; s < _tempSegmentsA.Count; s++)
            {
                var seg = _tempSegmentsA[s];
                // 无重叠
                if (occRight <= seg.StartX || occLeft >= seg.EndX)
                {
                    _tempSegmentsB.Add(seg);
                    continue;
                }

                // 左侧剩余
                if (occLeft > seg.StartX + 4f)
                {
                    _tempSegmentsB.Add(new VisibleSegment(seg.StartX, occLeft));
                }

                // 右侧剩余
                if (occRight < seg.EndX - 4f)
                {
                    _tempSegmentsB.Add(new VisibleSegment(occRight, seg.EndX));
                }
            }

            // 交换缓冲列表内容
            _tempSegmentsA.Clear();
            for (int b = 0; b < _tempSegmentsB.Count; b++)
            {
                _tempSegmentsA.Add(_tempSegmentsB[b]);
            }

            if (_tempSegmentsA.Count == 0)
            {
                break;
            }
        }

        for (int i = 0; i < _tempSegmentsA.Count; i++)
        {
            result.Add(_tempSegmentsA[i]);
        }
    }
}
