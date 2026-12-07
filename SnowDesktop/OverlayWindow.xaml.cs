using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SkiaSharp.Views.Desktop;
using SnowDesktop.Core;
using SnowDesktop.Native;

namespace SnowDesktop;

/// <summary>
/// 全屏置顶透明穿透悬浮窗：承载 SkiaSharp SKElement、60fps 主循环、
/// 100ms 窗口追踪轮询、鼠标状态轮询及全屏游戏/视频自动休眠。
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly WindowTracker _windowTracker = new();
    private readonly SnowEngine _engine;

    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _windowPollTimer;
    private readonly DispatcherTimer _fullscreenCheckTimer;
    private readonly Stopwatch _frameWatch = new();

    private const int WM_NCHITTEST = 0x0084;
    private static readonly IntPtr HTTRANSPARENT = new(-1);

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private Win32Interop.RECT _monitorRect;
    private Win32Interop.RECT _workRect;

    private bool _hasMouseSample;
    private float _lastMouseX;
    private float _lastMouseY;
    private bool _wasLeftButtonDown;
    private bool _wasToggleHotkeyDown;

    private bool _userPaused;
    private bool _fullscreenSleeping;
    private bool _hideOnMaximized = true;
    private bool _disposed;

    public bool IsUserPaused => _userPaused;
    public event Action? ToggleControlPanelRequested;

    public OverlayWindow()
    {
        InitializeComponent();

        _engine = new SnowEngine(_windowTracker);

        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _renderTimer.Tick += OnRenderTick;

        _windowPollTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _windowPollTimer.Tick += OnWindowPollTick;

        _fullscreenCheckTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _fullscreenCheckTimer.Tick += OnFullscreenCheckTick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnClosed;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    internal void SetIntensity(SnowIntensity intensity) => _engine.SetIntensity(intensity);

    internal void SetWindowSnowEnabled(bool enabled)
    {
        _engine.WindowSnowEnabled = enabled;
        if (!enabled)
        {
            _windowTracker.ClearAllSnow();
        }
    }

    internal void SetSnowplowEnabled(bool enabled) => _engine.SnowplowEnabled = enabled;

    internal void SetMiniCharactersEnabled(bool enabled) => _engine.MiniCharactersEnabled = enabled;

    internal void SetWindowLightsEnabled(bool enabled) => _engine.WindowLightsEnabled = enabled;

    internal void SetSantaSleighEnabled(bool enabled) => _engine.SantaSleighEnabled = enabled;

    internal void SetChristmasTreeEnabled(bool enabled) => _engine.ChristmasTreeEnabled = enabled;

    internal void SetHideOnMaximized(bool enabled)
    {
        _hideOnMaximized = enabled;
        OnFullscreenCheckTick(null, EventArgs.Empty);
    }

    internal void DispatchSnowplowNow() => _engine.DispatchSnowplowNow();

    internal void TriggerSantaSleighNow() => _engine.TriggerSantaSleighNow();

    internal void ClearAllSnow()
    {
        _engine.ClearAllSnow();
        SnowCanvas.InvalidateVisual();
    }

    internal void SetPaused(bool paused)
    {
        _userPaused = paused;
        UpdateLoopRunState();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;

        // 启用鼠标完全穿透、不出现在任务栏与 Alt+Tab、永不抢夺焦点
        long exStyle = Win32Interop.GetWindowLongPtr(_hwnd, Win32Interop.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32Interop.WS_EX_TRANSPARENT
                 | Win32Interop.WS_EX_TOOLWINDOW
                 | Win32Interop.WS_EX_NOACTIVATE;
        Win32Interop.SetWindowLongPtr(_hwnd, Win32Interop.GWL_EXSTYLE, new IntPtr(exStyle));

        // 挂钩 WndProc 拦截 WM_NCHITTEST 返回 HTTRANSPARENT (-1)，
        // 让微信/QQ/Snipaste/Windows 截图工具的窗口探测 100% 穿透至底层应用窗口
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        AlignToPrimaryMonitor();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_NCHITTEST)
        {
            handled = true;
            return HTTRANSPARENT;
        }
        return IntPtr.Zero;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _windowTracker.Poll();
        _fullscreenCheckTimer.Start();
        UpdateLoopRunState();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(AlignToPrimaryMonitor);
    }

    /// <summary>
    /// 按主显示器真实物理像素对齐悬浮窗与渲染坐标系，确保高 DPI 下窗口积雪严丝合缝。
    /// </summary>
    private void AlignToPrimaryMonitor()
    {
        if (_hwnd == IntPtr.Zero) return;

        if (!Win32Interop.TryGetPrimaryMonitorInfo(_hwnd, out _monitorRect, out _workRect))
        {
            return;
        }

        // 同步设置 WPF 逻辑尺寸（DIP），确保 SKElement 布局引擎真正撑满主屏幕
        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        Left = _monitorRect.Left / scaleX;
        Top = _monitorRect.Top / scaleY;
        Width = _monitorRect.Width / scaleX;
        Height = _monitorRect.Height / scaleY;

        // 用原生 SetWindowPos 按物理像素精准对齐，避免 DIP 舍入导致的 1~2px 偏差
        Win32Interop.SetWindowPos(
            _hwnd,
            Win32Interop.HWND_TOPMOST,
            _monitorRect.Left,
            _monitorRect.Top,
            _monitorRect.Width,
            _monitorRect.Height,
            Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);

        float groundSurfaceY = _workRect.Bottom - _monitorRect.Top;
        _windowTracker.Configure(_hwnd, _monitorRect, _workRect, 26f);
        _engine.Resize(_monitorRect.Width, _monitorRect.Height, groundSurfaceY);
    }

    private void OnRenderTick(object? sender, EventArgs e)
    {
        float dt = (float)_frameWatch.Elapsed.TotalSeconds;
        _frameWatch.Restart();
        if (dt <= 0f || dt > 0.1f)
        {
            dt = 0.016f;
        }

        // 轮询鼠标物理坐标与速度（无全局鼠标钩子，零卡顿、防杀软误报）
        float mouseX = -9999f;
        float mouseY = -9999f;
        float mouseVx = 0f;
        float mouseVy = 0f;

        if (Win32Interop.GetCursorPos(out var pt))
        {
            mouseX = pt.X - _monitorRect.Left;
            mouseY = pt.Y - _monitorRect.Top;

            if (_hasMouseSample)
            {
                mouseVx = (mouseX - _lastMouseX) / dt;
                mouseVy = (mouseY - _lastMouseY) / dt;
            }

            _lastMouseX = mouseX;
            _lastMouseY = mouseY;
            _hasMouseSample = true;
        }

        // 检测 Ctrl + 鼠标左键上升沿（用于互动堆雪人）
        bool leftDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LBUTTON) & 0x8000) != 0;
        bool ctrlDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_CONTROL) & 0x8000) != 0;
        bool altDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_MENU) & 0x8000) != 0;
        bool sDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_S) & 0x8000) != 0;
        bool leftClickTriggered = leftDown && !_wasLeftButtonDown;
        bool ctrlLeftClickTriggered = leftClickTriggered && ctrlDown && !altDown;
        bool altLeftClickTriggered = leftClickTriggered && altDown && !ctrlDown;
        _wasLeftButtonDown = leftDown;

        // 全局零钩子快捷键：Ctrl + Alt + S 随时呼出/隐藏控制面板
        bool toggleHotkeyDown = ctrlDown && altDown && sDown;
        if (toggleHotkeyDown && !_wasToggleHotkeyDown)
        {
            ToggleControlPanelRequested?.Invoke();
        }
        _wasToggleHotkeyDown = toggleHotkeyDown;

        _engine.Update(dt, mouseX, mouseY, mouseVx, mouseVy, leftDown, leftClickTriggered, ctrlLeftClickTriggered, altLeftClickTriggered);
        SnowCanvas.InvalidateVisual();
    }

    private void OnWindowPollTick(object? sender, EventArgs e)
    {
        if (_engine.WindowSnowEnabled || _engine.MiniCharactersEnabled)
        {
            _windowTracker.Poll();
        }
    }

    private void OnFullscreenCheckTick(object? sender, EventArgs e)
    {
        bool shouldSleep = Win32Interop.ShouldAutoSleep(_monitorRect, _workRect, _hwnd, _hideOnMaximized);
        if (shouldSleep != _fullscreenSleeping)
        {
            _fullscreenSleeping = shouldSleep;
            UpdateLoopRunState();
        }

        // 仅在未休眠且前台为澄台 ClearDock 时温和恢复置顶，避免频繁强抢顶层干扰截图工具捕捉窗口
        if (!_fullscreenSleeping && !_userPaused && _hwnd != IntPtr.Zero)
        {
            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                Win32Interop.GetWindowThreadProcessId(fg, out uint pid);
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    if (p.ProcessName.Contains("ClearDock", StringComparison.OrdinalIgnoreCase))
                    {
                        Win32Interop.SetWindowPos(
                            _hwnd,
                            Win32Interop.HWND_TOPMOST,
                            0,
                            0,
                            0,
                            0,
                            Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
                    }
                }
                catch { }
            }
        }
    }

    private void UpdateLoopRunState()
    {
        bool shouldRun = !_userPaused && !_fullscreenSleeping;

        if (shouldRun)
        {
            if (Visibility != Visibility.Visible)
            {
                Visibility = Visibility.Visible;
            }
            _hasMouseSample = false;
            _frameWatch.Restart();
            if (!_renderTimer.IsEnabled) _renderTimer.Start();
            if (!_windowPollTimer.IsEnabled) _windowPollTimer.Start();
        }
        else
        {
            if (_renderTimer.IsEnabled) _renderTimer.Stop();
            if (_windowPollTimer.IsEnabled) _windowPollTimer.Stop();
            _frameWatch.Reset();

            if (_fullscreenSleeping && Visibility != Visibility.Hidden)
            {
                Visibility = Visibility.Hidden;
            }
        }
    }

    private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        if (_disposed || _fullscreenSleeping)
        {
            return;
        }

        _engine.Render(e.Surface.Canvas);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _disposed = true;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _renderTimer.Stop();
        _windowPollTimer.Stop();
        _fullscreenCheckTimer.Stop();
        _engine.Dispose();
    }
}
