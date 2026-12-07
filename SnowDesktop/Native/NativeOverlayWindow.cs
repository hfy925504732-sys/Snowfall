using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using SkiaSharp;
using SnowDesktop.Core;

namespace SnowDesktop.Native;

/// <summary>
/// 纯原生 Win32 分层穿透覆盖窗（方案 B 极致瘦身架构）：
/// 彻底绕过 WPF AllowsTransparency + SKElement 多重全屏位图拷贝，
/// 直接分配唯一一份 32-bit BGRA DIBSection 绑定 SkiaSharp SKSurface，
/// 每帧零拷贝渲染后通过 UpdateLayeredWindow 一次提交至 DWM。
/// </summary>
internal sealed class NativeOverlayWindow : IDisposable
{
    private const string WindowClassName = "SnowfallNativeLayeredOverlay";
    private const uint WM_NCHITTEST = 0x0084;
    private static readonly IntPtr HTTRANSPARENT = new(-1);

    private readonly Dispatcher _dispatcher;
    private readonly WindowTracker _windowTracker = new();
    private readonly SnowEngine _engine;
    private readonly Win32Interop.WndProcDelegate _wndProcDelegate;

    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _windowPollTimer;
    private readonly DispatcherTimer _fullscreenCheckTimer;
    private readonly Stopwatch _frameWatch = new();

    private IntPtr _hwnd;
    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private SKSurface? _surface;
    private int _surfaceWidth;
    private int _surfaceHeight;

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
    private bool _visible;
    private bool _disposed;

    public bool IsUserPaused => _userPaused;
    public event Action? ToggleControlPanelRequested;

    public NativeOverlayWindow(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _engine = new SnowEngine(_windowTracker);
        _wndProcDelegate = WndProc;

        // 50fps（20ms 间隔）：在保持丝滑动画的前提下，相比 60fps 再降低约 17% CPU 与显存带宽
        _renderTimer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(20)
        };
        _renderTimer.Tick += OnRenderTick;

        _windowPollTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _windowPollTimer.Tick += OnWindowPollTick;

        _fullscreenCheckTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _fullscreenCheckTimer.Tick += OnFullscreenCheckTick;

        CreateNativeWindow();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public void Start()
    {
        AlignToPrimaryMonitor();
        _windowTracker.Poll();
        _fullscreenCheckTimer.Start();
        UpdateLoopRunState();
        Win32Interop.TrimWorkingSet();
    }

    public void SetIntensity(SnowIntensity intensity) => _engine.SetIntensity(intensity);

    public void SetWindowSnowEnabled(bool enabled)
    {
        _engine.WindowSnowEnabled = enabled;
        if (!enabled)
        {
            _windowTracker.ClearAllSnow();
        }
    }

    public void SetSnowplowEnabled(bool enabled) => _engine.SnowplowEnabled = enabled;
    public void SetMiniCharactersEnabled(bool enabled) => _engine.MiniCharactersEnabled = enabled;
    public void SetWindowLightsEnabled(bool enabled) => _engine.WindowLightsEnabled = enabled;
    public void SetSantaSleighEnabled(bool enabled) => _engine.SantaSleighEnabled = enabled;
    public void SetChristmasTreeEnabled(bool enabled) => _engine.ChristmasTreeEnabled = enabled;
    public void DispatchSnowplowNow() => _engine.DispatchSnowplowNow();
    public void TriggerSantaSleighNow() => _engine.TriggerSantaSleighNow();

    public void SetHideOnMaximized(bool enabled)
    {
        _hideOnMaximized = enabled;
        OnFullscreenCheckTick(null, EventArgs.Empty);
    }

    public void ClearAllSnow()
    {
        _engine.ClearAllSnow();
        RenderAndPresentFrame();
    }

    public void SetPaused(bool paused)
    {
        _userPaused = paused;
        UpdateLoopRunState();
    }

    private void CreateNativeWindow()
    {
        IntPtr hInstance = Win32Interop.GetModuleHandle(null);
        var wc = new Win32Interop.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEX>(),
            lpfnWndProc = _wndProcDelegate,
            hInstance = hInstance,
            lpszClassName = WindowClassName
        };

        Win32Interop.RegisterClassEx(ref wc);

        uint exStyle = Win32Interop.WS_EX_LAYERED
                     | Win32Interop.WS_EX_TRANSPARENT
                     | Win32Interop.WS_EX_TOOLWINDOW
                     | Win32Interop.WS_EX_NOACTIVATE
                     | Win32Interop.WS_EX_TOPMOST;

        _hwnd = Win32Interop.CreateWindowEx(
            exStyle,
            WindowClassName,
            string.Empty,
            Win32Interop.WS_POPUP,
            0,
            0,
            100,
            100,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_NCHITTEST)
        {
            return HTTRANSPARENT;
        }
        return Win32Interop.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _dispatcher.BeginInvoke(AlignToPrimaryMonitor);
    }

    private void AlignToPrimaryMonitor()
    {
        if (_hwnd == IntPtr.Zero || _disposed) return;

        if (!Win32Interop.TryGetPrimaryMonitorInfo(_hwnd, out _monitorRect, out _workRect))
        {
            return;
        }

        int width = Math.Max(100, _monitorRect.Width);
        int height = Math.Max(100, _monitorRect.Height);

        RecreateBackBuffer(width, height);

        Win32Interop.SetWindowPos(
            _hwnd,
            Win32Interop.HWND_TOPMOST,
            _monitorRect.Left,
            _monitorRect.Top,
            width,
            height,
            Win32Interop.SWP_NOACTIVATE);

        float groundSurfaceY = _workRect.Bottom - _monitorRect.Top;
        _windowTracker.Configure(_hwnd, _monitorRect, _workRect, 26f);
        _engine.Resize(width, height, groundSurfaceY);
    }

    /// <summary>
    /// 分配唯一一份 32-bit BGRA DIBSection，并直接绑定到 SkiaSharp SKSurface（零副本、零 GC）。
    /// </summary>
    private void RecreateBackBuffer(int width, int height)
    {
        if (_surface != null && _surfaceWidth == width && _surfaceHeight == height)
        {
            return;
        }

        ReleaseBackBuffer();

        IntPtr screenDc = Win32Interop.GetDC(IntPtr.Zero);
        try
        {
            _memDc = Win32Interop.CreateCompatibleDC(screenDc);
            var bmi = new Win32Interop.BITMAPINFO
            {
                bmiHeader = new Win32Interop.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // 负值表示自顶向下（Top-Down），与 SkiaSharp 坐标系 1:1 匹配
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = Win32Interop.BI_RGB
                }
            };

            _dibBitmap = Win32Interop.CreateDIBSection(_memDc, ref bmi, Win32Interop.DIB_RGB_COLORS, out _dibBits, IntPtr.Zero, 0);
            _oldBitmap = Win32Interop.SelectObject(_memDc, _dibBitmap);

            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            _surface = SKSurface.Create(info, _dibBits, width * 4);
            _surfaceWidth = width;
            _surfaceHeight = height;
        }
        finally
        {
            Win32Interop.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseBackBuffer()
    {
        _surface?.Dispose();
        _surface = null;

        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero)
            {
                Win32Interop.SelectObject(_memDc, _oldBitmap);
                _oldBitmap = IntPtr.Zero;
            }
            if (_dibBitmap != IntPtr.Zero)
            {
                Win32Interop.DeleteObject(_dibBitmap);
                _dibBitmap = IntPtr.Zero;
            }
            Win32Interop.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
    }

    private void OnRenderTick(object? sender, EventArgs e)
    {
        if (_disposed || _fullscreenSleeping) return;

        float dt = (float)_frameWatch.Elapsed.TotalSeconds;
        _frameWatch.Restart();
        if (dt <= 0f || dt > 0.1f)
        {
            dt = 0.02f;
        }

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

        bool leftDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LBUTTON) & 0x8000) != 0;
        bool ctrlDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_CONTROL) & 0x8000) != 0;
        bool altDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_MENU) & 0x8000) != 0;
        bool sDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_S) & 0x8000) != 0;

        bool leftClickTriggered = leftDown && !_wasLeftButtonDown;
        bool ctrlLeftClickTriggered = leftClickTriggered && ctrlDown && !altDown;
        bool altLeftClickTriggered = leftClickTriggered && altDown && !ctrlDown;
        _wasLeftButtonDown = leftDown;

        bool toggleHotkeyDown = ctrlDown && altDown && sDown;
        if (toggleHotkeyDown && !_wasToggleHotkeyDown)
        {
            ToggleControlPanelRequested?.Invoke();
        }
        _wasToggleHotkeyDown = toggleHotkeyDown;

        _engine.Update(dt, mouseX, mouseY, mouseVx, mouseVy, leftDown, leftClickTriggered, ctrlLeftClickTriggered, altLeftClickTriggered);
        RenderAndPresentFrame();
    }

    private void RenderAndPresentFrame()
    {
        if (_surface == null || _hwnd == IntPtr.Zero || _memDc == IntPtr.Zero) return;

        _engine.Render(_surface.Canvas);
        _surface.Flush();

        IntPtr screenDc = Win32Interop.GetDC(IntPtr.Zero);
        try
        {
            var ptDst = new Win32Interop.POINT { X = _monitorRect.Left, Y = _monitorRect.Top };
            var size = new Win32Interop.SIZE { cx = _surfaceWidth, cy = _surfaceHeight };
            var ptSrc = new Win32Interop.POINT { X = 0, Y = 0 };
            var blend = new Win32Interop.BLENDFUNCTION
            {
                BlendOp = Win32Interop.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = Win32Interop.AC_SRC_ALPHA
            };

            Win32Interop.UpdateLayeredWindow(
                _hwnd,
                screenDc,
                ref ptDst,
                ref size,
                _memDc,
                ref ptSrc,
                0,
                ref blend,
                Win32Interop.ULW_ALPHA);
        }
        finally
        {
            Win32Interop.ReleaseDC(IntPtr.Zero, screenDc);
        }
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

        // 仅当前台为澄台 ClearDock 时温和保持置顶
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
            if (!_visible && _hwnd != IntPtr.Zero)
            {
                Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_SHOWNOACTIVATE);
                _visible = true;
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

            if (_fullscreenSleeping && _visible && _hwnd != IntPtr.Zero)
            {
                Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_HIDE);
                _visible = false;
                // 休眠时主动向系统归还闲置物理内存页
                Win32Interop.TrimWorkingSet();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _renderTimer.Stop();
        _windowPollTimer.Stop();
        _fullscreenCheckTimer.Stop();

        ReleaseBackBuffer();

        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        _engine.Dispose();
    }
}
