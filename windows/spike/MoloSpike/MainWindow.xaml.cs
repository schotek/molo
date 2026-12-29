using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Renci.SshNet;
using SshProbe;
using Windows.Storage;

namespace MoloSpike;

public sealed partial class MainWindow : Window {
    // Written by "molo-spike config"; only for this spike.
    record Config(string Host, int Port, string User, string Key);
    public record State(bool Visible, bool Connected, uint TunnelPort, long Down, long Up, string? Error);

    Relay? relay;
    SshClient? client;
    ShellStream? shell;
    ForwardedPortLocal? tunnel;
    string? error;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    long lastDown, lastUp;

    public MainWindow() {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Header);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 700));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "molo.ico"));
        // Closing the window leaves the tunnels up, in the notification area.
        AppWindow.Closing += (_, e) => {
            if (App.Current?.Quitting == true) return;
            e.Cancel = true;
            AppWindow.Hide();
        };
        timer.Tick += (_, _) => ShowTraffic();
        timer.Start();
        _ = StartTerminal();
    }

    public State Snapshot() => new(AppWindow.IsVisible, client?.IsConnected == true, tunnel?.BoundPort ?? 0, relay?.Down ?? 0, relay?.Up ?? 0, error);

    public async Task<string> Screen() =>
        JsonSerializer.Deserialize<string>(await Terminal.CoreWebView2.ExecuteScriptAsync("screenText()")) ?? "";

    public async Task<string> Eval(string script) => await Terminal.CoreWebView2.ExecuteScriptAsync(script);

    public async Task Type(string text) =>
        await Terminal.CoreWebView2.ExecuteScriptAsync("typeText(" + JsonSerializer.Serialize(text) + ")");

    public void Shutdown() {
        tunnel?.Stop();
        client?.Dispose();
        relay?.Dispose();
    }

    async Task StartTerminal() {
        // Windows 11's thin scroll bars that show up on hover, instead of Chromium's.
        var options = new CoreWebView2EnvironmentOptions { ScrollBarStyle = CoreWebView2ScrollbarStyle.FluentOverlay };
        await Terminal.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateWithOptionsAsync(null, null, options));
        var web = Terminal.CoreWebView2;
        web.Settings.AreDevToolsEnabled = false;
        web.Settings.AreDefaultContextMenusEnabled = false;
        web.Settings.IsStatusBarEnabled = false;
        // The page and xterm.js come from the package, never from the network.
        web.SetVirtualHostNameToFolderMapping("terminal.molo", Path.Combine(AppContext.BaseDirectory, "Terminal"), CoreWebView2HostResourceAccessKind.DenyCors);
        web.WebMessageReceived += OnMessage;
        web.Navigate("https://terminal.molo/index.html");
    }

    void Post(object message) => Terminal.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message));

    async void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args) {
        using var doc = JsonDocument.Parse(args.WebMessageAsJson);
        var m = doc.RootElement;
        switch (m.GetProperty("type").GetString()) {
        case "ready":
            Post(new { type = "theme", dark = Content is FrameworkElement f && f.ActualTheme == ElementTheme.Dark });
            await Connect((uint)m.GetProperty("cols").GetInt32(), (uint)m.GetProperty("rows").GetInt32());
            break;
        case "input":
            shell?.Write(Encoding.UTF8.GetBytes(m.GetProperty("data").GetString()!));
            shell?.Flush();
            break;
        case "resize":
            shell?.ChangeWindowSize((uint)m.GetProperty("cols").GetInt32(), (uint)m.GetProperty("rows").GetInt32(), 0, 0);
            break;
        }
    }

    async Task Connect(uint cols, uint rows) {
        try {
            var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "spike.json");
            if (!File.Exists(path)) throw new Exception("No host yet: run molo-spike config <host> <port> <user> <key file>");
            var c = JsonSerializer.Deserialize<Config>(await File.ReadAllTextAsync(path))!;
            HeaderText.Text = $"Molo · {c.User}@{c.Host}:{c.Port}";
            await Task.Run(() => {
                relay = Relay.Direct(c.Host, c.Port);
                var info = new ConnectionInfo("127.0.0.1", relay.Port, c.User, new PrivateKeyAuthenticationMethod(c.User, new PrivateKeyFile(c.Key)));
                client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
                client.HostKeyReceived += (_, e) => e.CanTrust = true; // the spike trusts any key; Molo checks known_hosts
                client.Connect();
                shell = client.CreateShellStream("xterm-256color", cols, rows, 0, 0, 64 * 1024);
                // A tunnel on the same login, to show that it stays up with the window closed.
                tunnel = new ForwardedPortLocal("127.0.0.1", 0, "127.0.0.1", (uint)c.Port);
                client.AddForwardedPort(tunnel);
                tunnel.Start();
            });
            shell!.DataReceived += (_, e) => {
                var data = Convert.ToBase64String(e.Data);
                DispatcherQueue.TryEnqueue(() => Post(new { type = "output", data }));
            };
            shell.Closed += (_, _) => DispatcherQueue.TryEnqueue(() => Status.Text = "The shell has ended");
        } catch (Exception e) {
            error = e.Message;
            Status.Text = e.Message;
            App.Log("connect: " + e);
        }
    }

    void ShowTraffic() {
        if (relay == null || client == null || error != null) return;
        long down = relay.Down, up = relay.Up;
        Status.Text = $"{(client.IsConnected ? "Connected" : "Disconnected")} · {client.ConnectionInfo.CurrentKeyExchangeAlgorithm} · tunnel 127.0.0.1:{tunnel?.BoundPort} · ↓ {Rate(down - lastDown)} ↑ {Rate(up - lastUp)}";
        lastDown = down;
        lastUp = up;
    }

    static string Rate(long b) => b < 1024 ? $"{b} B/s" : b < 1 << 20 ? $"{b / 1024.0:0.0} kB/s" : $"{b / 1048576.0:0.0} MB/s";
}
