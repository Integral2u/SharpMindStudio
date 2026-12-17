using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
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

    private const string AppModeScript = """
        (function () {
          var css = [
            ".topbar,.hero,.how,.footer{display:none!important}",
            "body{background:#08080b!important}",
            ".games{padding-top:1.2rem!important}",
            "#arcade-app-banner{margin:0 0 .8rem;padding:.35rem .65rem;border:1px solid #2a2f3d;border-bottom-color:#ffb020;background:#0b0c11;color:#ffb020;font-size:.62rem;font-weight:700;letter-spacing:.24em;line-height:1.25;text-transform:uppercase;text-align:center;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}",
            "#arcade-app-hint{margin:0 0 1rem;padding:.45rem .65rem;border:1px dashed #2a2f3d;background:#0f1118;color:#8a8194;font-size:.62rem;letter-spacing:.14em;text-transform:uppercase;text-align:center}",
            ".cabinet.is-selected{outline:2px solid #86e63c;outline-offset:2px;transform:translateY(-4px)}",
            ".cabinet.is-selected .btn.play{box-shadow:0 0 0 2px #86e63c,0 0 28px rgba(134,230,60,.4)}"
          ].join("");
          var style = document.getElementById("sm-arcade-app");
          if (!style) {
            style = document.createElement("style");
            style.id = "sm-arcade-app";
            document.head.appendChild(style);
          }
          style.textContent = css;

          var games = document.getElementById("games");
          if (games) {
            var banner = document.getElementById("arcade-app-banner");
            if (!banner) {
              banner = document.createElement("div");
              banner.id = "arcade-app-banner";
            }
            if (games.firstChild !== banner) games.insertBefore(banner, games.firstChild);
            banner.textContent = "THE ARCADE THAT BUILDS ITSELF.";

            var hint = document.getElementById("arcade-app-hint");
            if (!hint) {
              hint = document.createElement("div");
              hint.id = "arcade-app-hint";
              var head = games.querySelector(".section-head");
              if (head && head.nextSibling) games.insertBefore(hint, head.nextSibling);
              else if (head) games.appendChild(hint);
              else games.insertBefore(hint, banner.nextSibling);
            }
            hint.textContent = "D-PAD / STICK: CHOOSE  \u00b7  A: PLAY  \u00b7  VIEW: BACK  \u00b7  ARROWS + ENTER TOO";
          }

          var cards = Array.prototype.slice.call(document.querySelectorAll(".cabinet"));
          var index = 0;

          function select(i) {
            if (!cards.length) return;
            index = ((i % cards.length) + cards.length) % cards.length;
            cards.forEach(function (card, j) {
              card.classList.toggle("is-selected", j === index);
            });
            var link = cards[index].querySelector("a.play");
            if (link && link.focus) {
              try { link.focus({ preventScroll: true }); }
              catch (e) { try { link.focus(); } catch (e2) {} }
            }
            var rect = cards[index].getBoundingClientRect();
            if (rect.top < 54 || rect.bottom > window.innerHeight - 16) {
              cards[index].scrollIntoView({ block: "center", behavior: "smooth" });
            }
          }

          function move(dir) {
            if (!cards.length) return;
            if (dir === "left") { select(index - 1); return; }
            if (dir === "right") { select(index + 1); return; }
            var current = cards[index];
            var origin = current.getBoundingClientRect();
            var cx = origin.left + origin.width / 2;
            var cy = origin.top + origin.height / 2;
            var best = -1;
            var bestScore = 1e9;
            cards.forEach(function (card, j) {
              if (card === current) return;
              var box = card.getBoundingClientRect();
              var bx = box.left + box.width / 2;
              var by = box.top + box.height / 2;
              var dy = by - cy;
              if (dir === "up" && dy >= -10) return;
              if (dir === "down" && dy <= 10) return;
              var score = Math.abs(dy) + Math.abs(bx - cx) * 2;
              if (score < bestScore) { bestScore = score; best = j; }
            });
            if (best >= 0) select(best);
          }

          function play() {
            if (!cards.length) return;
            var link = cards[index].querySelector("a.play");
            if (link) link.click();
          }

          window.__arcadeMenu = { move: move, play: play, select: select, count: cards.length };

          if (!window.__arcadeMenuKeys) {
            window.__arcadeMenuKeys = true;
            document.addEventListener("keydown", function (e) {
              if (e.defaultPrevented || e.altKey || e.ctrlKey || e.metaKey) return;
              var key = e.key;
              if (key === "ArrowLeft") { e.preventDefault(); move("left"); }
              else if (key === "ArrowRight") { e.preventDefault(); move("right"); }
              else if (key === "ArrowUp") { e.preventDefault(); move("up"); }
              else if (key === "ArrowDown") { e.preventDefault(); move("down"); }
              else if (key === "Enter" || key === " ") {
                if (e.target && e.target.closest && e.target.closest("a.play")) return;
                e.preventDefault();
                play();
              }
            }, true);
          }

          select(0);
          window.scrollTo(0, 0);
        })();
        """;

    private const string AppModePreloadCss =
        ".topbar,.hero,.how,.footer{display:none!important}" +
        "body{background:#08080b!important}" +
        ".games{padding-top:1.2rem!important}" +
        "#arcade-app-banner{margin:0 0 .8rem;padding:.35rem .65rem;border:1px solid #2a2f3d;border-bottom-color:#ffb020;background:#0b0c11;color:#ffb020;font-size:.62rem;font-weight:700;letter-spacing:.24em;line-height:1.25;text-transform:uppercase;text-align:center;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}" +
        "#arcade-app-hint{margin:0 0 1rem;padding:.45rem .65rem;border:1px dashed #2a2f3d;background:#0f1118;color:#8a8194;font-size:.62rem;letter-spacing:.14em;text-transform:uppercase;text-align:center}" +
        ".cabinet.is-selected{outline:2px solid #86e63c;outline-offset:2px;transform:translateY(-4px)}" +
        ".cabinet.is-selected .btn.play{box-shadow:0 0 0 2px #86e63c,0 0 28px rgba(134,230,60,.4)}";

    private readonly string _homeUrl;
    private readonly Uri _homeUri;
    private readonly string _bindingsPath;
    private readonly string _webUserDataFolder;
    private ControlBindings _bindings;
    private string _currentUrl = "";
    private ulong _navigationId;
    private bool _isHome = true;
    private bool _webReady;
    private DispatcherTimer? _padTimer;
    private ControllerState _previousPad = ControllerState.Empty;
    private bool _padWasConnected;
    private bool _controlsOpen;
    private readonly Dictionary<GamepadAction, KeyOption> _held = new();

    public MainWindow(string[]? args = null)
    {
        InitializeComponent();
        try
        {
            Icon = new BitmapImage(
                new Uri(Path.Combine(AppContext.BaseDirectory, "SharpMind.Arcade.ico")));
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
        Activated += OnWindowActivated;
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

    private string BuildAppModePreloadScript()
    {
        string home = _homeUri.GetLeftPart(UriPartial.Path).TrimEnd('/').ToLowerInvariant();
        string css = JsonSerializer.Serialize(AppModePreloadCss);
        string homeJson = JsonSerializer.Serialize(home);
        return $$"""
            (function () {
              var here = location.href.split("#")[0].split("?")[0].replace(/\/+$/, "").toLowerCase();
              if (here !== {{homeJson}}) return;
              var css = {{css}};
              var apply = function () {
                var style = document.getElementById("sm-arcade-app");
                if (!style) {
                  var root = document.head || document.documentElement;
                  if (!root) return;
                  style = document.createElement("style");
                  style.id = "sm-arcade-app";
                  root.appendChild(style);
                }
                style.textContent = css;
              };
              apply();
              if (!document.getElementById("sm-arcade-app")) {
                document.addEventListener("readystatechange", apply, { once: true });
              }
            })();
            """;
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
            try
            {
                // Apply the app-mode CSS before the first paint of the home page.
                await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildAppModePreloadScript());
            }
            catch
            {
                // The overlay plus AppModeScript still hide the site chrome after load.
            }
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
        _navigationId = e.NavigationId;
        ReleaseAllKeys();
        ShowOverlay("Loading...", showRetry: false);
    }

    private async void OnNavigationCompleted(
        object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.NavigationId != _navigationId) return;
        if (!e.IsSuccess)
        {
            _currentUrl = Browser.Source?.ToString() ?? _currentUrl;
            ShowOverlay("Can't reach the arcade.\nCheck your connection and try again.",
                showRetry: true);
            return;
        }

        _currentUrl = Browser.Source?.ToString() ?? _homeUrl;
        _isHome = IsHome(_currentUrl);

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
            if (e.NavigationId != _navigationId) return;
        }

        // Keep the opaque overlay up until the cabinet-only view is ready.
        HideOverlay();
        FocusBrowser();
        _ = Dispatcher.InvokeAsync(FocusBrowser, DispatcherPriority.Input);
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

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (!_controlsOpen) FocusBrowser();
    }

    /// <summary>
    /// Keep keyboard input pointed at the WebView so the keyboard and the pad
    /// work together. Clicking the header or closing the mapping dialog must
    /// never leave keyboard focus on a WPF button.
    /// </summary>
    private void FocusBrowser()
    {
        if (!_webReady || _controlsOpen) return;
        try
        {
            Browser.Focus();
            Keyboard.Focus(Browser);
        }
        catch
        {
            // Focus can race a navigation; the next completed load retries.
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        GoHome();
        FocusBrowser();
    }

    private void OnOpenWebClick(object sender, RoutedEventArgs e)
    {
        OpenExternal(string.IsNullOrWhiteSpace(_currentUrl) ? _homeUrl : _currentUrl);
        FocusBrowser();
    }

    private void OnSupportClick(object sender, RoutedEventArgs e)
    {
        OpenExternal(SponsorUrl);
        FocusBrowser();
    }

    private void OnPadClick(object sender, RoutedEventArgs e) => OpenPadDialog();

    private void OnControlsClick(object sender, RoutedEventArgs e) => OpenControlsDialog();

    private void OpenControlsDialog()
    {
        ReleaseAllKeys();
        var dialog = new ControlsWindow(_bindings.Keys) { Owner = this };
        _controlsOpen = true;
        try
        {
            if (dialog.ShowDialog() == true)
            {
                _bindings.Keys = dialog.Bindings;
                SaveBindings();
            }
        }
        finally
        {
            _controlsOpen = false;
            SyncPreviousPad();
            FocusBrowser();
            _ = Dispatcher.InvokeAsync(FocusBrowser, DispatcherPriority.Input);
        }
    }

    private void OpenPadDialog()
    {
        ReleaseAllKeys();
        var dialog = new PadWindow(_bindings.Pad, _padWasConnected) { Owner = this };
        _controlsOpen = true;
        try
        {
            if (dialog.ShowDialog() == true)
            {
                _bindings.Pad = dialog.Bindings;
                SaveBindings();
            }
        }
        finally
        {
            _controlsOpen = false;
            SyncPreviousPad();
            FocusBrowser();
            _ = Dispatcher.InvokeAsync(FocusBrowser, DispatcherPriority.Input);
        }
    }

    private void SaveBindings()
    {
        try
        {
            _bindings.Save(_bindingsPath);
        }
        catch
        {
            // Mapping still applies for this session if the settings file is locked.
        }
    }

    private void SyncPreviousPad()
    {
        if (XInput.TryGetState(out XInput.XInputState state))
        {
            _previousPad = _bindings.Map(ToRawControllerState(state.Gamepad));
        }
        else
        {
            _previousPad = ControllerState.Empty;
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

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        ToggleMaximize();
        FocusBrowser();
    }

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
        if (_controlsOpen) return;
        if (!XInput.TryGetState(out XInput.XInputState state))
        {
            if (_padWasConnected)
            {
                ReleaseAllKeys();
                _previousPad = ControllerState.Empty;
                _padWasConnected = false;
            }
            SetPadStatus(false);
            return;
        }

        if (!_padWasConnected) _padWasConnected = true;
        SetPadStatus(true);

        ControllerState current = _bindings.Map(ToRawControllerState(state.Gamepad));
        if (_isHome)
        {
            ReleaseAllKeys();
            foreach (GamepadAction action in new[]
                     {
                         GamepadAction.Up, GamepadAction.Down, GamepadAction.Left,
                         GamepadAction.Right, GamepadAction.A, GamepadAction.Start,
                     })
            {
                bool down = current.IsPressed(action);
                bool was = _previousPad.IsPressed(action);
                if (down && !was) SendMenuAction(action);
            }
        }
        else if (current.Back && !_previousPad.Back)
        {
            GoHome();
        }
        else
        {
            foreach (GamepadAction action in Enum.GetValues<GamepadAction>())
            {
                if (action == GamepadAction.Back) continue;
                bool down = current.IsPressed(action);
                bool was = _previousPad.IsPressed(action);
                if (down == was) continue;
                if (down) PressAction(action);
                else ReleaseAction(action);
            }
        }

        _previousPad = current;
    }

    private async void SendMenuAction(GamepadAction action)
    {
        if (!_isHome || !_webReady || Browser.CoreWebView2 is not { } core) return;
        FocusBrowser();
        string script = action switch
        {
            GamepadAction.Up => "window.__arcadeMenu&&window.__arcadeMenu.move('up')",
            GamepadAction.Down => "window.__arcadeMenu&&window.__arcadeMenu.move('down')",
            GamepadAction.Left => "window.__arcadeMenu&&window.__arcadeMenu.move('left')",
            GamepadAction.Right => "window.__arcadeMenu&&window.__arcadeMenu.move('right')",
            GamepadAction.A or GamepadAction.Start =>
                "window.__arcadeMenu&&window.__arcadeMenu.play()",
            _ => "",
        };
        if (script.Length == 0) return;
        try
        {
            await core.ExecuteScriptAsync(script);
        }
        catch
        {
            // The menu script is re-injected after navigation.
        }
    }

    private void GoHome()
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

    private void SetPadStatus(bool connected)
    {
        if (PadStatus is null) return;
        PadStatus.Text = connected ? "PAD" : "NO PAD";
        PadStatus.Foreground = (Brush)FindResource(connected ? "LimeBrush" : "AshBrush");
    }

    private static RawControllerState ToRawControllerState(XInput.XInputGamepad pad)
    {
        const float deadzone = 0.45f;
        ushort buttons = pad.Buttons;
        int threshold = (int)(short.MaxValue * deadzone);

        bool up = (buttons & XInput.DPadUp) != 0 || pad.ThumbLY > threshold;
        bool down = (buttons & XInput.DPadDown) != 0 || pad.ThumbLY < -threshold;
        bool left = (buttons & XInput.DPadLeft) != 0 || pad.ThumbLX < -threshold;
        bool right = (buttons & XInput.DPadRight) != 0 || pad.ThumbLX > threshold;

        return new RawControllerState(
            Up: up,
            Down: down,
            Left: left,
            Right: right,
            A: (buttons & XInput.A) != 0,
            B: (buttons & XInput.B) != 0,
            X: (buttons & XInput.X) != 0,
            Y: (buttons & XInput.Y) != 0,
            Start: (buttons & XInput.Start) != 0,
            Back: (buttons & XInput.Back) != 0,
            LeftShoulder: (buttons & XInput.LeftShoulder) != 0,
            RightShoulder: (buttons & XInput.RightShoulder) != 0);
    }

    private void PressAction(GamepadAction action)
    {
        FocusBrowser();
        KeyOption option = action is GamepadAction.Up or GamepadAction.Down
            or GamepadAction.Left or GamepadAction.Right
            ? KeyScript.Arrow(action)
            : KeyOptions.Resolve(_bindings.Keys.GetCode(action));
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
