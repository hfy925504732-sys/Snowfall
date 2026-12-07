using System.Runtime.InteropServices;
using System.Text;

namespace SnowDesktop.Native;

/// <summary>
/// 原生 Win32 API P/Invoke 封装（DWM、窗口枚举、鼠标状态、全屏休眠检测、显示器物理坐标）。
/// </summary>
internal static class Win32Interop
{
    public const int GWL_EXSTYLE = -20;
    public const int GWL_STYLE = -16;

    public const uint WM_SETICON = 0x0080;
    public static readonly IntPtr ICON_SMALL = IntPtr.Zero;
    public static readonly IntPtr ICON_BIG = new(1);

    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_LAYERED = 0x00080000;

    public const uint WS_CHILD = 0x40000000;
    public const uint WS_DISABLED = 0x08000000;

    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const int DWMWA_CLOAKED = 14;
    public const int COMPLEXREGION = 3;

    public const int VK_LBUTTON = 0x01;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12; // Alt
    public const int VK_S = 0x53;    // 'S'

    public const uint MONITOR_DEFAULTTOPRIMARY = 0x00000001;

    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    public enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    public static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    public static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern int GetWindowRgnBox(IntPtr hWnd, out RECT lprc);

    [DllImport("user32.dll")]
    public static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(
        IntPtr hwnd,
        int dwAttribute,
        out RECT pvAttribute,
        int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(
        IntPtr hwnd,
        int dwAttribute,
        out int pvAttribute,
        int cbAttribute);

    [DllImport("shell32.dll")]
    public static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);

    /// <summary>
    /// 获取主显示器的物理像素区域与工作区（任务栏上方区域）。
    /// </summary>
    public static bool TryGetPrimaryMonitorInfo(IntPtr hwnd, out RECT monitorRect, out RECT workRect)
    {
        var hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, ref info) && info.rcMonitor.Width > 0)
        {
            monitorRect = info.rcMonitor;
            workRect = info.rcWork;
            return true;
        }

        // 兜底使用 System.Windows.Forms.Screen.PrimaryScreen（在 PerMonitorV2 下返回物理像素）
        var primary = System.Windows.Forms.Screen.PrimaryScreen;
        if (primary != null && primary.Bounds.Width > 0)
        {
            monitorRect = new RECT
            {
                Left = primary.Bounds.Left,
                Top = primary.Bounds.Top,
                Right = primary.Bounds.Right,
                Bottom = primary.Bounds.Bottom
            };
            workRect = new RECT
            {
                Left = primary.WorkingArea.Left,
                Top = primary.WorkingArea.Top,
                Right = primary.WorkingArea.Right,
                Bottom = primary.WorkingArea.Bottom
            };
            return true;
        }

        monitorRect = default;
        workRect = default;
        return false;
    }

    /// <summary>
    /// 检测当前是否应自动休眠：
    /// 1. 独占全屏游戏 / 演示模式 / 无边框全屏视频（覆盖整块主屏，不局限于 QUNS 状态）；
    /// 2. 开启 hideOnMaximized 时，任意普通前台应用处于最大化状态（覆盖整个工作区）也自动隐藏休眠。
    /// 自动排除桌面壳层、澄台 ClearDock、壁纸引擎及本软件自身。
    /// </summary>
    public static bool ShouldAutoSleep(RECT primaryMonitorRect, RECT primaryWorkRect, IntPtr selfHwnd, bool hideOnMaximized)
    {
        if (SHQueryUserNotificationState(out var state) == 0)
        {
            if (state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                || state == QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
            {
                return true;
            }
        }

        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == selfHwnd || fg == GetShellWindow() || fg == GetDesktopWindow())
        {
            return false;
        }

        if (!IsWindowVisible(fg) || IsIconic(fg))
        {
            return false;
        }

        // 排除本软件自身窗口（如控制面板）及澄台 / 壁纸引擎进程；检测到截图工具时立刻休眠让出窗口捕捉
        GetWindowThreadProcessId(fg, out uint fgPid);
        if (fgPid == (uint)Environment.ProcessId)
        {
            return false;
        }

        string fgProcName = "";
        if (fgPid != 0)
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById((int)fgPid);
                fgProcName = proc.ProcessName;
            }
            catch { }
        }

        // 常见截图工具处于前台时立即隐藏雪景层，确保截图工具可 100% 自动捕捉底层应用窗口
        if (fgProcName.Contains("SnippingTool", StringComparison.OrdinalIgnoreCase)
            || fgProcName.Contains("ScreenClippingHost", StringComparison.OrdinalIgnoreCase)
            || fgProcName.Contains("Snipaste", StringComparison.OrdinalIgnoreCase)
            || fgProcName.Contains("PixPin", StringComparison.OrdinalIgnoreCase)
            || fgProcName.Contains("ShareX", StringComparison.OrdinalIgnoreCase)
            || fgProcName.Contains("FastStone", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var cls = new StringBuilder(64);
        int len = GetClassName(fg, cls, cls.Capacity);
        string clsName = len > 0 ? cls.ToString() : "";

        // 微信 / QQ 截图全屏遮罩类名检测 -> 立刻隐藏雪景层让出自动窗口识别
        if (clsName.Contains("ScreenShot", StringComparison.OrdinalIgnoreCase)
            || clsName.Contains("Snapshot", StringComparison.OrdinalIgnoreCase)
            || clsName.Contains("WeChatCapture", StringComparison.OrdinalIgnoreCase)
            || clsName.Contains("Capture", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 透明分层窗口（如 ClearDock 全屏透明层、桌面小组件等）不触发休眠
        long fgExStyle = GetWindowLongPtr(fg, GWL_EXSTYLE).ToInt64();
        if ((fgExStyle & WS_EX_TRANSPARENT) != 0 || (fgExStyle & WS_EX_LAYERED) != 0)
        {
            return false;
        }

        if (fgProcName.Contains("ClearDock", StringComparison.OrdinalIgnoreCase)
            || fgProcName.Contains("wallpaper", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (clsName == "Progman" || clsName == "WorkerW" || clsName == "Shell_TrayWnd" || clsName == "Shell_SecondaryTrayWnd")
        {
            return false;
        }

        if (!TryGetExtendedFrameBounds(fg, out var fgRect))
        {
            return false;
        }

        // 1. 真正的全屏窗口（覆盖整块主屏，含 F11 浏览器全屏、全屏视频、无边框全屏游戏）
        bool isFullscreen = fgRect.Left <= primaryMonitorRect.Left + 4
            && fgRect.Top <= primaryMonitorRect.Top + 4
            && fgRect.Right >= primaryMonitorRect.Right - 4
            && fgRect.Bottom >= primaryMonitorRect.Bottom - 4;
        if (isFullscreen)
        {
            return true;
        }

        // 2. 最大化窗口（覆盖工作区或 IsZoomed 为真）
        if (hideOnMaximized)
        {
            bool coversWorkArea = fgRect.Width >= primaryWorkRect.Width - 16
                && fgRect.Height >= primaryWorkRect.Height - 16
                && fgRect.Left <= primaryWorkRect.Left + 16
                && fgRect.Top <= primaryWorkRect.Top + 16;

            if (IsZoomed(fg) && fgRect.Width >= primaryWorkRect.Width - 60)
            {
                return true;
            }

            if (coversWorkArea)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 获取窗口去除透明阴影后的真实物理像素边框。
    /// </summary>
    public static bool TryGetExtendedFrameBounds(IntPtr hWnd, out RECT rect)
    {
        int hr = DwmGetWindowAttribute(
            hWnd,
            DWMWA_EXTENDED_FRAME_BOUNDS,
            out rect,
            Marshal.SizeOf<RECT>());

        if (hr == 0)
        {
            return true;
        }

        return GetWindowRect(hWnd, out rect);
    }

    /// <summary>
    /// 检查 UWP / 虚拟桌面窗口是否被挂起或隐藏（Cloaked）。
    /// </summary>
    public static bool IsWindowCloaked(IntPtr hWnd)
    {
        int hr = DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int));
        return hr == 0 && cloaked != 0;
    }
}
