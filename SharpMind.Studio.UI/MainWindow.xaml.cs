using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using Media = System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SharpMind.Studio.Core.Storage;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace SharpMind.Studio.UI;

public partial class MainWindow : Window
{
    private readonly StudioProcess _studio = new();
    private WinForms.NotifyIcon? _tray;
    private bool _exiting;
    private bool _checkingExit;
    private bool _balloonShown;

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            Icon = new System.Windows.Media.Imaging.BitmapImage(
                new Uri(Path.Combine(AppContext.BaseDirectory, "SharpMind.ico")));
        }
        catch
        {
            // The executable icon is still used if the file is missing.
        }
        FitToWorkArea();
        StudioPaths.EnsureCreated();
        Browser.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(StudioPaths.Projects, "WebView2"),
        };
        Browser.NavigationCompleted += OnNavigationCompleted;
        SetupTray();
        Loaded += OnLoaded;
        Activated += (_, _) => ApplyTheme();
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        bool light = false;
        string theme = "green";
        string custom = "#5EEAD4";

        try
        {
            if (File.Exists(StudioPaths.SettingsFile))
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(StudioPaths.SettingsFile));
                JsonElement root = document.RootElement;
                theme = root.TryGetProperty("theme", out JsonElement themeElement)
                    ? themeElement.GetString() ?? "green"
                    : "green";
                custom = root.TryGetProperty("customColor", out JsonElement colorElement)
                    ? colorElement.GetString() ?? "#5EEAD4"
                    : "#5EEAD4";
                light = root.TryGetProperty("appearance", out JsonElement appearanceElement)
                    && string.Equals(appearanceElement.GetString(), "light", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
        }

        // The splash is a WPF window, so it has to read the appearance itself;
        // otherwise a light user sees a dark window until the web view paints.
        SetBrush("ChromeBg", light ? "#EDF0F4" : "#0B1016");
        SetBrush("ChromeLine", light ? "#D2D9E3" : "#1F2A38");
        SetBrush("ChromeText", light ? "#4C5B6D" : "#8FA3B8");
        SetBrush("ChromeHoverBg", light ? "#E8ECF2" : "#18222D");
        SetBrush("ChromeHoverText", light ? "#16202B" : "#E6EDF3");
        SetBrush("BrandText", light ? "#16202B" : "#E6EDF3");

        string color = theme.ToLowerInvariant() switch
        {
            "blue" => light ? "#2563EB" : "#60A5FA",
            "purple" => light ? "#7C3AED" : "#C084FC",
            "red" => light ? "#E11D48" : "#FB7185",
            "custom" => custom,
            _ => light ? "#0D9488" : "#5EEAD4",
        };

        try
        {
            StudioText.Foreground = new Media.SolidColorBrush((Media.Color)Media.ColorConverter.ConvertFromString(color));
        }
        catch
        {
            StudioText.Foreground = new Media.SolidColorBrush(Media.Color.FromRgb(0x5E, 0xEA, 0xD4));
        }
    }

    private void SetBrush(string key, string hex)
    {
        try
        {
            Resources[key] = new Media.SolidColorBrush(
                (Media.Color)Media.ColorConverter.ConvertFromString(hex));
        }
        catch
        {
        }
    }
    private async void OnLoaded(object sender, RoutedEventArgs e) =>
        await StartStudioAsync();

    private async Task StartStudioAsync()
    {
        while (true)
        {
            try
            {
                StatusText.Text = _studio.IsRemote
                    ? $"Connecting to Studio at {_studio.BaseUri.Host}:{_studio.BaseUri.Port}."
                    : "Starting the local engine.";
                await _studio.StartAsync();

                StatusText.Text = "Opening the SharpMind Studio panel.";
                await Browser.EnsureCoreWebView2Async();
                if (Browser.CoreWebView2 is not null)
                    Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
                Browser.Source = _studio.BaseUri;
                return;
            }
            catch (Exception ex)
            {
                StatusText.Text = ex.Message;
                var dialog = new StartupFailureWindow(ex.Message, StudioText.Foreground);
                dialog.ShowDialog();

                if (dialog.Choice == StartupFailureChoice.Exit)
                {
                    BeginExit();
                    return;
                }

                if (dialog.Choice == StartupFailureChoice.Restart)
                    await _studio.StopLocalServerAsync();

                if (dialog.Choice == StartupFailureChoice.ResetLocal)
                {
                    _studio.UseLocalDefaults();
                    await _studio.StopLocalServerAsync();
                }
            }
        }
    }
    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess)
        {
            StartupOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        StatusText.Text = $"The Studio UI did not load (HTTP {e.HttpStatusCode}).";
    }


    private void SetupTray()
    {
        _tray = new WinForms.NotifyIcon
        {
            Text = "SharpMind Studio",
            Icon = LoadTrayIcon(),
            Visible = true,
        };

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open Studio", null, (_, _) => ShowFromTray());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => BeginExit());
        _tray.ContextMenuStrip = menu;

        // Left-click opens the window. Right-click stays with the context menu.
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) ShowFromTray();
        };
    }

    private static Drawing.Icon LoadTrayIcon()
    {
        string? executable = Environment.ProcessPath;
        if (executable is not null)
        {
            Drawing.Icon? icon = Drawing.Icon.ExtractAssociatedIcon(executable);
            if (icon is not null) return icon;
        }
        return Drawing.SystemIcons.Application;
    }

    public void ShowFromTray()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(ShowFromTray);
            return;
        }

        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Browser.InvalidateVisual();
        Browser.UpdateLayout();
        Browser.Focus();
        Browser.CoreWebView2?.ExecuteScriptAsync("window.dispatchEvent(new Event('resize'))");
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
    }

    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 2;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
            source.AddHook(WindowProc);
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmGetMinMaxInfo)
            return IntPtr.Zero;

        ClampMaximizedBounds(hwnd, lParam);
        handled = true;
        return IntPtr.Zero;
    }

    /// <summary>
    /// WindowChrome maximized windows inherit the invisible resize frame and extend past the
    /// work area, which clips the bottom of the WebView. Pin maximize to the monitor work area.
    /// </summary>
    private static void ClampMaximizedBounds(IntPtr hwnd, IntPtr lParam)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
            return;

        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return;

        MinMaxInfo info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        int left = monitorInfo.Work.Left - monitorInfo.Monitor.Left;
        int top = monitorInfo.Work.Top - monitorInfo.Monitor.Top;
        int width = monitorInfo.Work.Right - monitorInfo.Work.Left;
        int height = monitorInfo.Work.Bottom - monitorInfo.Work.Top;

        info.MaxPosition.X = left;
        info.MaxPosition.Y = top;
        info.MaxSize.X = width;
        info.MaxSize.Y = height;
        info.MaxTrackSize.X = monitorInfo.Monitor.Right - monitorInfo.Monitor.Left;
        info.MaxTrackSize.Y = monitorInfo.Monitor.Bottom - monitorInfo.Monitor.Top;
        Marshal.StructureToPtr(info, lParam, false);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        if (!ReadCloseToTray())
        {
            e.Cancel = true;
            BeginExit();
            return;
        }

        e.Cancel = true;
        Hide();
        ShowTrayHint();
    }

    private static bool ReadCloseToTray()
    {
        try
        {
            if (!File.Exists(StudioPaths.SettingsFile)) return true;
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(StudioPaths.SettingsFile));
            if (document.RootElement.TryGetProperty("closeToTray", out JsonElement value))
                return value.ValueKind != JsonValueKind.False;
        }
        catch
        {
        }
        return true;
    }

    private void ShowTrayHint()
    {
        if (_balloonShown || _tray is null) return;
        _balloonShown = true;

        string ignoreFile = Path.Combine(StudioPaths.Projects, "tray-hint-ignored");
        if (File.Exists(ignoreFile)) return;

        var hint = new TrayHintWindow();
        hint.Closed += (_, _) =>
        {
            if (!hint.IgnoreRequested) return;
            try
            {
                Directory.CreateDirectory(StudioPaths.Projects);
                File.WriteAllText(ignoreFile, DateTimeOffset.UtcNow.ToString("O"));
            }
            catch
            {
            }
        };
        hint.Show();
    }

    private void BeginExit()
    {
        if (_exiting || _checkingExit) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(BeginExit));
            return;
        }

        _checkingExit = true;
        _ = ConfirmAndExitAsync();
    }

    /// <summary>
    /// Warns about Vultr instances that are still billing before shutting down.
    /// Keep running is the default; destroying requires an explicit click.
    /// </summary>
    private async Task ConfirmAndExitAsync()
    {
        try
        {
            StatusText.Text = "Checking for running compute...";
            RunningComputeSummary? summary = await _studio.GetRunningComputeAsync()
                .ConfigureAwait(true);

            if (summary is not null)
            {
                ShowFromTray();
                var dialog = new RunningComputeWindow(summary) { Owner = this };
                dialog.ShowDialog();
                if (dialog.Choice == ExitComputeChoice.Cancel)
                {
                    StatusText.Text = "Exit cancelled; compute is unchanged.";
                    _checkingExit = false;
                    return;
                }

                if (dialog.Choice == ExitComputeChoice.Destroy)
                {
                    StatusText.Text = "Destroying compute instances...";
                    (bool ok, string message) = await _studio.DestroyRunningComputeAsync()
                        .ConfigureAwait(true);
                    StatusText.Text = message;
                    if (!ok)
                    {
                        System.Windows.MessageBox.Show(
                            this,
                            message,
                            "Compute teardown",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
            }
        }
        catch
        {
            // Never block shutdown because the check itself failed.
        }

        _checkingExit = false;
        FinishExit();
    }

    private void FinishExit()
    {
        if (_exiting) return;

        _exiting = true;
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }

        try
        {
            Close();
        }
        catch
        {
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _studio.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
            }
            finally
            {
                try
                {
                    _ = Dispatcher.BeginInvoke(new Action(ShutdownNow));
                }
                catch
                {
                    Environment.Exit(0);
                }
            }
        });

        _ = Task.Delay(TimeSpan.FromSeconds(6)).ContinueWith(_ => Environment.Exit(0));
    }

    private void ShutdownNow()
    {
        try
        {
            Close();
        }
        catch
        {
        }

        System.Windows.Application.Current.Shutdown();
    }

    private void OnTitleBarMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
            DragMove();
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnTitleBarClose(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    protected override void OnClosed(EventArgs e)
    {
        _tray?.Dispose();
        _tray = null;
        base.OnClosed(e);
    }

    private void FitToWorkArea()
    {
        Rect work = SystemParameters.WorkArea;
        Width = Math.Min(1320, work.Width * 0.92);
        Height = Math.Min(860, work.Height * 0.86);
        Left = work.Left + (work.Width - Width) / 2;
        Top = work.Top + (work.Height - Height) / 2;
    }
}















































