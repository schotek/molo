using System.Text;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Web.WebView2.Core;
using Molo.Ssh;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using static Molo.Text.Tr;

namespace Molo.App;

// One shell in one terminal. A new connection is a new session in the same
// pane, with a clean screen, as a new pane is on Linux.
public sealed class TerminalPane : Grid {
    static Task<CoreWebView2Environment>? environment;
    // Windows 11's thin scroll bars that show up on hover, instead of Chromium's.
    static Task<CoreWebView2Environment> Environment => environment ??= CoreWebView2Environment.CreateWithOptionsAsync(null, null,
        new CoreWebView2EnvironmentOptions { ScrollBarStyle = CoreWebView2ScrollbarStyle.FluentOverlay }).AsTask();

    readonly DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();
    readonly WebView2 web = new() { DefaultBackgroundColor = Colors.Transparent };
    readonly Border focusLine = new() { Height = 2 };
    readonly Grid connecting = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock connectingName = new() { FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock phaseText = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    readonly Rectangle[] pieces = new Rectangle[4];
    readonly Storyboard pulse = new() { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
    readonly Grid endedBar = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(16, 10, 12, 10), ColumnSpacing = 8 };
    readonly TextBlock endedText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button keyButton = new(), againButton = new(), closeButton = new();
    readonly DispatcherTimer patience = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly List<byte[]> pending = [];
    bool scheduled, ready, waiting, disposed;
    int columns = 80, rows = 24, step = -1;
    TerminalSession? session;

    public int PaneId { get; }
    public string HostId { get; }
    public string HostName { get; set; }

    // Connecting counts as live: hanging up then cuts something too.
    public bool Live => session?.Running == true;
    public HostKeyChangedException? KeyChanged => Live ? null : session?.KeyChanged;
    public bool HasKeyboard { get; private set; }

    public event Action<TerminalPane>? Entered, LiveChanged, CloseRequested, CheckKeyRequested;
    public event Action<TerminalPane, string>? ShortcutPressed;
    public event Action<TerminalPane, Point, bool>? MenuRequested;

    public TerminalPane(int paneId, string hostId, string hostName) {
        PaneId = paneId;
        HostId = hostId;
        HostName = hostName;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(focusLine);
        SetRow(web, 1);
        Children.Add(web);
        BuildConnecting();
        BuildEnded();
        patience.Tick += (_, _) => {
            patience.Stop();
            if (waiting)
                connecting.Visibility = Visibility.Visible;
        };
        ActualThemeChanged += (_, _) => Post(new { type = "theme", dark = ActualTheme == ElementTheme.Dark });
        web.GotFocus += (_, _) => HasKeyboard = true;
        web.LostFocus += (_, _) => HasKeyboard = false;
        _ = Init();
    }

    void BuildConnecting() {
        SetRow(connecting, 1);
        var column = new StackPanel { Spacing = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 360 };
        column.Children.Add(new ProgressRing { IsActive = true, Width = 48, Height = 48 });
        column.Children.Add(connectingName);
        phaseText.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        column.Children.Add(phaseText);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        for (var i = 0; i < pieces.Length; i++)
            row.Children.Add(pieces[i] = new Rectangle { Width = 44, Height = 4, RadiusX = 2, RadiusY = 2 });
        column.Children.Add(row);
        connecting.Children.Add(column);
        Children.Add(connecting);
    }

    void BuildEnded() {
        SetRow(endedBar, 2);
        var accent = (Windows.UI.Color)Application.Current.Resources["SystemAccentColor"];
        endedBar.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(32, accent.R, accent.G, accent.B));
        endedBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 3; i++)
            endedBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        endedBar.Children.Add(endedText);
        closeButton.Content = T("Close");
        closeButton.Click += (_, _) => CloseRequested?.Invoke(this);
        keyButton.Content = T("Check the key…");
        keyButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        keyButton.Click += (_, _) => CheckKeyRequested?.Invoke(this);
        againButton.Content = T("Connect again");
        againButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        againButton.Click += (_, _) => Reconnect();
        SetColumn(closeButton, 1);
        SetColumn(keyButton, 2);
        SetColumn(againButton, 3);
        endedBar.Children.Add(closeButton);
        endedBar.Children.Add(keyButton);
        endedBar.Children.Add(againButton);
        Children.Add(endedBar);
    }

    async Task Init() {
        try {
            await web.EnsureCoreWebView2Async(await Environment);
        } catch (Exception e) {
            App.Log("webview: " + e);
            endedText.Text = e.Message;
            endedBar.Visibility = Visibility.Visible;
            return;
        }
        if (disposed)
            return;
        var core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        // The page and xterm.js come from the package, never from the network.
        core.SetVirtualHostNameToFolderMapping("terminal.molo", System.IO.Path.Combine(AppContext.BaseDirectory, "Terminal"), CoreWebView2HostResourceAccessKind.DenyCors);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnMessage;
        core.Navigate("https://terminal.molo/index.html");
    }

    void Post(object message) {
        if (!disposed && ready)
            web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args) {
        using var document = JsonDocument.Parse(args.WebMessageAsJson);
        var m = document.RootElement;
        switch (m.GetProperty("type").GetString()) {
        case "ready":
            ready = true;
            columns = m.GetProperty("cols").GetInt32();
            rows = m.GetProperty("rows").GetInt32();
            Post(new { type = "theme", dark = ActualTheme == ElementTheme.Dark });
            Post(new { type = "font", size = App.Current!.Preferences.FontSize });
            if (HasKeyboard || wantsFocus)
                Post(new { type = "focus" });
            Connect();
            break;
        case "input":
            session?.Write(Encoding.UTF8.GetBytes(m.GetProperty("data").GetString()!));
            break;
        case "binary":
            session?.Write(Encoding.Latin1.GetBytes(m.GetProperty("data").GetString()!));
            break;
        case "resize":
            columns = m.GetProperty("cols").GetInt32();
            rows = m.GetProperty("rows").GetInt32();
            session?.Resize(columns, rows);
            break;
        case "key":
            ShortcutPressed?.Invoke(this, m.GetProperty("key").GetString()!);
            break;
        case "menu":
            MenuRequested?.Invoke(this, new Point(m.GetProperty("x").GetDouble(), m.GetProperty("y").GetDouble()), m.GetProperty("selection").GetBoolean());
            break;
        case "focused":
            HasKeyboard = true;
            Entered?.Invoke(this);
            break;
        }
    }

    void Connect() {
        var host = App.Current!.Hosts.Store.Host(HostId);
        endedBar.Visibility = Visibility.Collapsed;
        if (host == null) {
            Ended(T("The host no longer exists"));
            return;
        }
        HostName = host.Name;
        connectingName.Text = HostName;
        Phase(null);
        waiting = true;
        patience.Start();
        var started = new TerminalSession(App.Current.Sessions, HostId, new ConnectRequest(host.Address, host.Port, host.Username, host.Identity));
        session = started;
        started.Phase += p => ui.TryEnqueue(() => { if (session == started) Phase(p); });
        started.Output += Output;
        started.Ended += why => ui.TryEnqueue(() => { if (session == started) Ended(why); });
        LiveChanged?.Invoke(this);
        _ = started.StartAsync(columns, rows);
    }

    void Output(byte[] data) {
        lock (pending) {
            pending.Add(data);
            if (scheduled)
                return;
            scheduled = true;
        }
        ui.TryEnqueue(() => {
            byte[] all;
            lock (pending) {
                all = pending.Count == 1 ? pending[0] : pending.SelectMany(b => b).ToArray();
                pending.Clear();
                scheduled = false;
            }
            Post(new { type = "output", data = Convert.ToBase64String(all) });
        });
    }

    void Phase(ConnectPhase? phase) {
        step = phase switch { null => 0, ConnectPhase.Connecting => 1, ConnectPhase.Verifying => 2, ConnectPhase.LoggingIn => 3, _ => 4 };
        phaseText.Text = step switch {
            0 => T("Looking the server up…"),
            1 => T("Reaching the server…"),
            2 => T("Checking that it is the right server…"),
            3 => T("Logging in…"),
            _ => T("Opening…"),
        };
        var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var rest = (Brush)Application.Current.Resources["ControlStrongFillColorDisabledBrush"];
        pulse.Stop();
        pulse.Children.Clear();
        for (var i = 0; i < pieces.Length; i++) {
            pieces[i].Fill = i <= step ? accent : rest;
            pieces[i].Opacity = 1;
        }
        if (step < pieces.Length) {
            var animation = new DoubleAnimation { To = 0.35, Duration = TimeSpan.FromMilliseconds(600), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Storyboard.SetTarget(animation, pieces[step]);
            Storyboard.SetTargetProperty(animation, "Opacity");
            pulse.Children.Add(animation);
            pulse.Begin();
        }
        if (phase == ConnectPhase.Ready) {
            waiting = false;
            pulse.Stop();
            connecting.Visibility = Visibility.Collapsed;
        }
    }

    void Ended(string? why) {
        waiting = false;
        patience.Stop();
        pulse.Stop();
        connecting.Visibility = Visibility.Collapsed;
        var keyChanged = KeyChanged != null;
        endedText.Text = keyChanged ? T("The server's key has changed") : T("Disconnected");
        ToolTipService.SetToolTip(endedText, why);
        keyButton.Visibility = keyChanged ? Visibility.Visible : Visibility.Collapsed;
        // It would only end the same way.
        againButton.Visibility = keyChanged ? Visibility.Collapsed : Visibility.Visible;
        endedBar.Visibility = Visibility.Visible;
        LiveChanged?.Invoke(this);
        if (HasKeyboard || wantsFocus)
            FocusButton();
    }

    void FocusButton() => (KeyChanged != null ? keyButton : againButton).Focus(FocusState.Programmatic);

    bool wantsFocus;

    public void SetFocused(bool focused, bool showLine) {
        focusLine.Background = focused && showLine ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : null;
        wantsFocus = focused;
        if (!focused && HasKeyboard)
            Post(new { type = "blur" });
    }

    public void TakeFocus() {
        wantsFocus = true;
        if (endedBar.Visibility == Visibility.Visible) {
            FocusButton();
            return;
        }
        web.Focus(FocusState.Programmatic);
        Post(new { type = "focus" });
    }

    public void Reconnect() {
        if (Live)
            return;
        session?.Dispose();
        session = null;
        Post(new { type = "reset" });
        Connect();
        TakeFocus();
    }

    public async Task Copy() {
        if (web.CoreWebView2 == null)
            return;
        var text = JsonSerializer.Deserialize<string>(await web.CoreWebView2.ExecuteScriptAsync("selectionText()")) ?? "";
        if (text.Length == 0)
            return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    public async Task Paste() {
        var content = Clipboard.GetContent();
        if (!content.Contains(StandardDataFormats.Text) || !Live)
            return;
        Post(new { type = "paste", text = await content.GetTextAsync() });
    }

    // Straight to the server, never through the page.
    public void Type(string text) => session?.Write(Encoding.UTF8.GetBytes(text));

    public void SetFontSize(double size) => Post(new { type = "font", size });

    public async Task<string> Screen() =>
        web.CoreWebView2 == null ? "" : JsonSerializer.Deserialize<string>(await web.CoreWebView2.ExecuteScriptAsync("screenText()")) ?? "";

    public async Task<string> Eval(string script) => web.CoreWebView2 == null ? "" : await web.CoreWebView2.ExecuteScriptAsync(script);

    public void Close() {
        disposed = true;
        patience.Stop();
        pulse.Stop();
        session?.Dispose();
        session = null;
        try { web.Close(); } catch (Exception) { }
    }
}
