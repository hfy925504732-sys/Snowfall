using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using SnowDesktop.Native;
using Forms = System.Windows.Forms;

namespace SnowDesktop;

/// <summary>
/// 应用入口：负责单实例互斥锁、悬浮窗与极简控制面板窗口生命周期、以及托盘图标快捷呼出。
/// </summary>
public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = "Global\\Snowfall_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private NativeOverlayWindow? _overlayWindow;
    private ControlPanelWindow? _controlPanel;
    private Forms.NotifyIcon? _trayIcon;
    private Icon? _generatedIcon;

    static App()
    {
        Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            Shutdown();
            return;
        }

        _overlayWindow = new NativeOverlayWindow(Dispatcher);
        _overlayWindow.Start();

        _controlPanel = new ControlPanelWindow(_overlayWindow, ExitApplication);
        _overlayWindow.ToggleControlPanelRequested += () => _controlPanel?.TogglePanelVisibility();

        InitializeTrayIcon();

        // 启动时自动展示一次极简控制面板，用户可随时点“隐藏面板”或按 Ctrl+Alt+S 呼出
        _controlPanel.Show();
    }

    private void InitializeTrayIcon()
    {
        _generatedIcon = LoadAppIcon();

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _generatedIcon,
            Text = "Snowfall - 点击打开控制面板 (Ctrl+Alt+S)",
            Visible = true
        };

        // 无论左键还是右键点击托盘图标，均直接切换控制面板窗口显示
        _trayIcon.MouseUp += (_, _) => Dispatcher.BeginInvoke(() => _controlPanel?.TogglePanelVisibility());
    }

    private static Icon LoadAppIcon()
    {
        // 直接从当前可执行文件提取嵌入的 ApplicationIcon，确保托盘与 exe 图标完全一致且支持单文件发布
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath))
        {
            var extracted = Icon.ExtractAssociatedIcon(exePath);
            if (extracted != null)
            {
                return extracted;
            }
        }

        return CreateSnowflakeTrayIcon();
    }

    private void ExitApplication()
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _controlPanel?.Close();
        _controlPanel = null;

        _overlayWindow?.Dispose();
        _overlayWindow = null;

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _generatedIcon?.Dispose();
        _generatedIcon = null;

        if (_ownsMutex)
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;

        base.OnExit(e);
    }

    /// <summary>
    /// 程序化绘制极简雪花托盘图标，无需额外外部 .ico 资源文件。
    /// </summary>
    private static Icon CreateSnowflakeTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var glowBrush = new SolidBrush(Color.FromArgb(90, 150, 210, 255));
            g.FillEllipse(glowBrush, 3, 3, 26, 26);

            using var pen = new Pen(Color.FromArgb(245, 240, 250, 255), 2.4f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };

            const float cx = 16f;
            const float cy = 16f;
            const float r = 10.5f;

            for (int i = 0; i < 6; i++)
            {
                double rad = i * Math.PI / 3.0;
                float ex = cx + (float)(Math.Cos(rad) * r);
                float ey = cy + (float)(Math.Sin(rad) * r);
                g.DrawLine(pen, cx, cy, ex, ey);
            }

            using var coreBrush = new SolidBrush(Color.White);
            g.FillEllipse(coreBrush, 13, 13, 6, 6);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            Native.Win32Interop.DestroyIcon(hIcon);
        }
    }
}
