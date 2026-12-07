using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SnowDesktop.Core;
using SnowDesktop.Native;

namespace SnowDesktop;

/// <summary>
/// 极简毛玻璃控制面板窗口：彻底解决第三方 Dock (如澄台) 拦截托盘右键菜单的问题。
/// 可通过托盘点击或全局快捷键 Ctrl+Alt+S 随时呼出/隐藏。
/// </summary>
public partial class ControlPanelWindow : Window
{
    private readonly NativeOverlayWindow _overlay;
    private readonly Action _onExitRequested;
    private bool _isLoaded;
    private IntPtr _bigIconHandle;
    private IntPtr _smallIconHandle;

    internal ControlPanelWindow(NativeOverlayWindow overlay, Action onExitRequested)
    {
        InitializeComponent();
        _overlay = overlay;
        _onExitRequested = onExitRequested;
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // 直接通过 Win32 WM_SETICON 注入高清大/小 HICON，确保澄台 ClearDock 立刻显示高清雪花图标而非系统缓存占位图
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        _bigIconHandle = CreateSnowflakeHIcon(128);
        _smallIconHandle = CreateSnowflakeHIcon(32);
        Win32Interop.SendMessage(hwnd, Win32Interop.WM_SETICON, Win32Interop.ICON_BIG, _bigIconHandle);
        Win32Interop.SendMessage(hwnd, Win32Interop.WM_SETICON, Win32Interop.ICON_SMALL, _smallIconHandle);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_bigIconHandle != IntPtr.Zero)
        {
            Win32Interop.DestroyIcon(_bigIconHandle);
            _bigIconHandle = IntPtr.Zero;
        }
        if (_smallIconHandle != IntPtr.Zero)
        {
            Win32Interop.DestroyIcon(_smallIconHandle);
            _smallIconHandle = IntPtr.Zero;
        }
    }

    private static IntPtr CreateSnowflakeHIcon(int sz)
    {
        using var bmp = new Bitmap(sz, sz);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            float pad = sz * 0.05f;
            float w = sz - pad * 2f;
            float r = sz * 0.22f;
            using var path = new GraphicsPath();
            path.AddArc(pad, pad, r * 2, r * 2, 180, 90);
            path.AddArc(pad + w - r * 2, pad, r * 2, r * 2, 270, 90);
            path.AddArc(pad + w - r * 2, pad + w - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(pad, pad + w - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();

            using var bgBrush = new LinearGradientBrush(
                new PointF(0, 0),
                new PointF(0, sz),
                Color.FromArgb(255, 16, 36, 68),
                Color.FromArgb(255, 36, 82, 142));
            g.FillPath(bgBrush, path);

            g.SetClip(path);
            using var snowBrush = new SolidBrush(Color.FromArgb(238, 240, 248, 255));
            g.FillEllipse(snowBrush, -sz * 0.15f, sz * 0.74f, sz * 1.3f, sz * 0.45f);
            g.ResetClip();

            float cx = sz * 0.5f;
            float cy = sz * 0.46f;
            float glowR = sz * 0.30f;
            using var glowBrush = new SolidBrush(Color.FromArgb(68, 130, 210, 255));
            g.FillEllipse(glowBrush, cx - glowR, cy - glowR, glowR * 2, glowR * 2);

            float armLen = sz * 0.28f;
            float penW = MathF.Max(1.4f, sz * 0.052f);
            using var pen = new Pen(Color.FromArgb(252, 248, 253, 255), penW) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var subPen = new Pen(Color.FromArgb(238, 224, 244, 255), MathF.Max(1.0f, penW * 0.72f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };

            for (int i = 0; i < 6; i++)
            {
                double rad = i * Math.PI / 3.0;
                float ex = cx + (float)(Math.Cos(rad) * armLen);
                float ey = cy + (float)(Math.Sin(rad) * armLen);
                g.DrawLine(pen, cx, cy, ex, ey);

                if (sz >= 32)
                {
                    float bx = cx + (float)(Math.Cos(rad) * armLen * 0.58);
                    float by = cy + (float)(Math.Sin(rad) * armLen * 0.58);
                    float bLen = armLen * 0.34f;
                    g.DrawLine(subPen, bx, by, bx + (float)(Math.Cos(rad - 0.78) * bLen), by + (float)(Math.Sin(rad - 0.78) * bLen));
                    g.DrawLine(subPen, bx, by, bx + (float)(Math.Cos(rad + 0.78) * bLen), by + (float)(Math.Sin(rad + 0.78) * bLen));
                }
            }

            using var borderPen = new Pen(Color.FromArgb(125, 150, 210, 255), MathF.Max(1.0f, sz * 0.025f));
            g.DrawPath(borderPen, path);
        }

        return bmp.GetHicon();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        PositionNearBottomRight();
    }

    public void TogglePanelVisibility()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            WindowState = WindowState.Minimized;
        }
        else
        {
            Show();
            WindowState = WindowState.Normal;
            PositionNearBottomRight();
            Activate();
        }
    }

    private void PositionNearBottomRight()
    {
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left + 16, work.Right - ActualWidth - 24);
        Top = Math.Max(work.Top + 16, work.Bottom - ActualHeight - 108);
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnIntensityChecked(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded) return;

        if (LightRadio.IsChecked == true) _overlay.SetIntensity(SnowIntensity.Light);
        else if (MediumRadio.IsChecked == true) _overlay.SetIntensity(SnowIntensity.Medium);
        else if (BlizzardRadio.IsChecked == true) _overlay.SetIntensity(SnowIntensity.Blizzard);
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded) return;

        _overlay.SetWindowSnowEnabled(WindowSnowToggle.IsChecked == true);
        _overlay.SetWindowLightsEnabled(WindowLightsToggle.IsChecked == true);
        _overlay.SetSnowplowEnabled(SnowplowToggle.IsChecked == true);
        _overlay.SetMiniCharactersEnabled(MiniCharToggle.IsChecked == true);
        _overlay.SetSantaSleighEnabled(SantaSleighToggle.IsChecked == true);
        _overlay.SetChristmasTreeEnabled(ChristmasTreeToggle.IsChecked == true);
        _overlay.SetHideOnMaximized(HideOnMaxToggle.IsChecked == true);
    }

    private void OnDispatchSnowplowClick(object sender, RoutedEventArgs e)
    {
        _overlay.DispatchSnowplowNow();
    }

    private void OnTriggerSleighClick(object sender, RoutedEventArgs e)
    {
        _overlay.TriggerSantaSleighNow();
    }

    private void OnClearSnowClick(object sender, RoutedEventArgs e)
    {
        _overlay.ClearAllSnow();
    }

    private void OnPauseClick(object sender, RoutedEventArgs e)
    {
        bool nextPaused = !_overlay.IsUserPaused;
        _overlay.SetPaused(nextPaused);
        PauseButton.Content = nextPaused ? "继续下雪" : "暂停下雪";
    }

    private void OnHideClick(object sender, RoutedEventArgs e)
    {
        // 最小化到 Dock 栏/任务栏，点击 Dock 图标或按 Ctrl+Alt+S 随时恢复
        WindowState = WindowState.Minimized;
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        _onExitRequested();
    }
}
