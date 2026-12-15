using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SharpMind.Arcade.Core;

namespace SharpMind.Arcade;

public partial class MainWindow : Window
{
    public const string DefaultHomeUrl = "https://integral2u.github.io/SharpMindEntertainment/";
    public const string SponsorUrl = "https://github.com/sponsors/Integral2u";

    private const string AppCss =
        ".topbar,.hero,.how,.footer{display:none!important}"
        + "body{background:#08080b!important}"
        + ".games{padding-top:1.2rem!important}";

    private static readonly string AppModeScript =
        "(function(){var s=document.getElementById('sm-arcade-app');"
        + "if(!s){s=document.createElement('style');s.id='sm-arcade-app';"
        + "document.head.appendChild(s);}"
        + "s.textContent=" + JsonSerializer.Serialize(AppCss) + ";"
        + "window.scrollTo(0,0);})();";

    private readonly string _homeUrl;
    private readonly Uri _homeUri;
    private readonly string _bindingsPath;
    private readonly string _webUserDataFolder;
    private ControlBindings _bindings;
    private string _currentUrl = "";
    private bool _isHome = true;
    private bool _webReady;
    private DispatcherTimer? _padTimer;
    private ControllerState _previousPad = ControllerState.Empty;
    private bool _padWasConnected;
    private readonly Dictionary<GamepadAction, KeyOption> _held = new();

    public MainWindow(string[]? args = null)
    {
        InitializeComponent();
        try
        {
            Icon = new BitmapImage(
                new Uri(Path.Combine(AppContext.BaseDirectory, "SharpMind.ico")));
        }
        catch
        {
            // The executable icon is still used if the file is missing.
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _bindingsPath = Path.Combine(local, "SharpMind", "Arcade", "controls.json");
        _webUserDataFolder = Path.Combine(local, "SharpMind", "Arcade", "WebView2");
        _bindings = ControlBindings.Load(_bindingsPath);
        (_homeUrl, _homeUri) = ResolveHome(args);
        _currentUrl = _homeUrl;
        _isHome = true;

        Browser.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = _webUserDataFolder,
        };
        Browser.NavigationStarting += OnNavigationStarting;
        Browser.NavigationCompleted += OnNavigationCompleted;
        Loaded += OnLoaded;
    }

    private static (string Url, Uri Uri) ResolveHome(string[]? args)
    {
        string? arg = args?.FirstOrDefault(value =>
            value.StartsWith("--url=", StringComparison.OrdinalIgnoreCase));
        if (arg is not null) arg = arg[6..];

        string candidate = (arg
            ?? Environment.GetEnvironmentVariable("SHARPMIND_ARCADE_URL")
            ?? DefaultHomeUrl).Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            candidate = DefaultHomeUrl;
            uri = new Uri(candidate);
        }

        if (!candidate.EndsWith('/'))
        {
            candidate += "/";
            uri = new Uri(candidate);
        }

        return (candidate, uri);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await Browser.EnsureCoreWebView2Async();
            _webReady = true;
            CoreWebView2 core = Browser.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.NewWindowRequested += OnNewWindowRequested;
            core.Navigate(_homeUrl);
            StartPadTimer();
        }
        catch (Exception ex)
        {
            ShowOverlay("WebView2 could not start.\n" + ex.Message, showRetry: true);
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        ReleaseAllKeys();
        ShowOverlay("Loading...", showRetry: false);
    }

    private async void OnNavigationCompleted(
        object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            _currentUrl = Browser.Source?.ToString() ?? _currentUrl;
            ShowOverlay("Can't reach the arcade.\nCheck your connection and try again.",
                showRetry: true);
            return;
        }

        _currentUrl = Browser.Source?.ToString() ?? _homeUrl;
        _isHome = IsHome(_currentUrl);
        HideOverlay();

        if (_isHome && _webReady && Browser.CoreWebView2 is { } core)
        {
            try
            {
                await core.ExecuteScriptAsync(AppModeScript);
            }
            catch
            {
                // The page is still usable if the app-mode style cannot be added.
            }
        }
    }

    private bool IsHome(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        string left = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        string home = _homeUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return string.Equals(left, home, StringComparison.OrdinalIgnoreCase);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        OpenExternal(e.Uri);
    }

    private static void OpenExternal(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // An unavailable browser should not crash the arcade.
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        ReleaseAllKeys();
        if (!_webReady || Browser.CoreWebView2 is not { } core) return;
        if (_isHome)
        {
            try
            {
                _ = core.ExecuteScriptAsync("window.scrollTo(0,0)");
            }
            catch
            {
                // Already at the top of the cabinet selection.
            }
            return;
        }

        core.Navigate(_homeUrl);
    }

    private void OnOpenWebClick(object sender, RoutedEventArgs e) =>
        OpenExternal(string.IsNullOrWhiteSpace(_currentUrl) ? _homeUrl : _currentUrl);

    private void OnSupportClick(object sender, RoutedEventArgs e) => OpenExternal(SponsorUrl);

    private void OnControlsClick(object sender, RoutedEventArgs e)
    {
        ReleaseAllKeys();
        var dialog = new ControlsWindow(_bindings) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            _bindings = dialog.Bindings;
            try
            {
                _bindings.Save(_bindingsPath);
            }
            catch
            {
                // Mapping still applies for this session if the settings file is locked.
            }
        }
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        ShowOverlay("Loading...", showRetry: false);
        if (_webReady && Browser.CoreWebView2 is { } core)
        {
            core.Navigate(string.IsNullOrWhiteSpace(_currentUrl) ? _homeUrl : _currentUrl);
        }
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ChangedButton == MouseButton.Left && WindowState == WindowState.Normal)
            DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void OnStateChanged(object sender, EventArgs e)
    {
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _padTimer?.Stop();
        ReleaseAllKeys();
    }

    private void ShowOverlay(string message, bool showRetry)
    {
        OverlayText.Text = message;
        RetryButton.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        Overlay.Visibility = Visibility.Visible;
    }

    private void HideOverlay() => Overlay.Visibility = Visibility.Collapsed;

    private void StartPadTimer()
    {
        _padTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _padTimer.Tick += (_, _) => PollGamepad();
        _padTimer.Start();
    }

    private void PollGamepad()
    {
        if (!_webReady) return;
        if (!XInput.TryGetState(out XInput.XInputState state))
        {
            if (_padWasConnected)
            {
                ReleaseAllKeys();
                _previousPad = ControllerState.Empty;
                _padWasConnected = false;
                if (PadStatus is not null) PadStatus.Text = "";
            }
            return;
        }

        if (!_padWasConnected)
        {
            _padWasConnected = true;
            if (PadStatus is not null) PadStatus.Text = "PAD";
        }

        ControllerState current = ToControllerState(state.Gamepad);
        if (_isHome)
        {
            ReleaseAllKeys();
        }
        else
        {
            foreach (GamepadAction action in Enum.GetValues<GamepadAction>())
            {
                bool down = current.IsPressed(action);
                bool was = _previousPad.IsPressed(action);
                if (down == was) continue;
                if (down) PressAction(action);
                else ReleaseAction(action);
            }
        }

        _previousPad = current;
    }

    private static ControllerState ToControllerState(XInput.XInputGamepad pad)
    {
        const float deadzone = 0.45f;
        ushort buttons = pad.Buttons;
        int threshold = (int)(short.MaxValue * deadzone);

        bool up = (buttons & XInput.DPadUp) != 0 || pad.ThumbLY > threshold;
        bool down = (buttons & XInput.DPadDown) != 0 || pad.ThumbLY < -threshold;
        bool left = (buttons & XInput.DPadLeft) != 0 || pad.ThumbLX < -threshold;
        bool right = (buttons & XInput.DPadRight) != 0 || pad.ThumbLX > threshold;

        return new ControllerState(
            Up: up,
            Down: down,
            Left: left,
            Right: right,
            A: (buttons & XInput.A) != 0,
            B: (buttons & XInput.B) != 0,
            X: (buttons & XInput.X) != 0,
            Y: (buttons & XInput.Y) != 0,
            Start: (buttons & XInput.Start) != 0,
            Back: (buttons & XInput.Back) != 0);
    }

    private void PressAction(GamepadAction action)
    {
        KeyOption option = action is GamepadAction.Up or GamepadAction.Down
            or GamepadAction.Left or GamepadAction.Right
            ? KeyScript.Arrow(action)
            : KeyOptions.Resolve(_bindings.GetCode(action));
        if (string.IsNullOrEmpty(option.Code)) return;
        _held[action] = option;
        SendKey(option, down: true);
    }

    private void ReleaseAction(GamepadAction action)
    {
        if (!_held.Remove(action, out KeyOption? option)) return;
        SendKey(option, down: false);
    }

    private void ReleaseAllKeys()
    {
        foreach (KeyOption option in _held.Values) SendKey(option, down: false);
        _held.Clear();
    }

    private async void SendKey(KeyOption option, bool down)
    {
        string script = KeyScript.For(option, down);
        if (script.Length == 0 || !_webReady || Browser.CoreWebView2 is not { } core) return;
        try
        {
            await core.ExecuteScriptAsync(script);
        }
        catch
        {
            // Navigation can dispose the script context between frames.
        }
    }
}
