using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using H.NotifyIcon;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel;
using Windows.Storage;

namespace MoloSpike;

public partial class App : Application {
    public static new App? Current { get; private set; }
    public const string PipeName = "molo-spike";
    MainWindow? window;
    TaskbarIcon? tray;
    public bool Quitting { get; private set; }

    public App() {
        Current = this;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args) {
        window = new MainWindow();
        window.Activate();
        CreateTray();
        _ = Task.Run(async () => {
            try { await ServePipe(); } catch (Exception e) { Log("pipe: " + e); }
        });
    }

    public static void Log(string text) =>
        File.AppendAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "spike.log"), $"{DateTime.Now:HH:mm:ss} {text}\n");

    public void ShowWindow() => window?.DispatcherQueue.TryEnqueue(() => {
        window.AppWindow.Show();
        window.Activate();
    });

    public void Quit() {
        Quitting = true;
        tray?.Dispose();
        window?.Shutdown();
        Exit();
    }

    // In place of the bar widget: the window can close while tunnels stay up.
    void CreateTray() {
        var show = new XamlUICommand { Label = "Show Molo" };
        show.ExecuteRequested += (_, _) => ShowWindow();
        var quit = new XamlUICommand { Label = "Quit" };
        quit.ExecuteRequested += (_, _) => Quit();
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem { Command = show });
        menu.Items.Add(new MenuFlyoutItem { Command = quit });
        tray = new TaskbarIcon {
            ToolTipText = "Molo",
            IconSource = new GeneratedIconSource { Text = "M", Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0, 120, 212)) },
            LeftClickCommand = show,
            NoLeftClickDelay = true,
            ContextFlyout = menu,
            ContextMenuMode = ContextMenuMode.SecondWindow,
        };
        tray.ForceCreate();
    }

    // What molo-spike.exe asks the running app. Only this user may connect.
    async Task ServePipe() {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        while (!Quitting) {
            using var pipe = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
            await pipe.WaitForConnectionAsync();
            try {
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
                var command = await reader.ReadLineAsync();
                object answer = command switch {
                    "show" => Do(ShowWindow),
                    "hide" => Do(() => window!.DispatcherQueue.TryEnqueue(() => window.AppWindow.Hide())),
                    "screen" => new { screen = await OnUi(() => window!.Screen()) },
                    { } c when c.StartsWith("type ") => new { ok = await OnUi(async () => { await window!.Type(c[5..].Replace("\\r", "\r")); return "typed"; }) },
                    "quit" => Do(() => window!.DispatcherQueue.TryEnqueue(Quit)),
                    _ => await Status(),
                };
                await writer.WriteLineAsync(JsonSerializer.Serialize(answer));
            } catch (IOException) { }
        }
    }

    Task<T> OnUi<T>(Func<Task<T>> work) {
        var done = new TaskCompletionSource<T>();
        window!.DispatcherQueue.TryEnqueue(async () => {
            try { done.SetResult(await work()); } catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    static object Do(Action action) {
        action();
        return new { ok = true };
    }

    async Task<object> Status() {
        var startup = await StartupTask.GetAsync("MoloStartup");
        var done = new TaskCompletionSource<MainWindow.State>();
        window!.DispatcherQueue.TryEnqueue(() => done.SetResult(window.Snapshot()));
        var s = await done.Task;
        return new {
            package = Package.Current.Id.FamilyName,
            localState = ApplicationData.Current.LocalFolder.Path,
            startupTask = startup.State.ToString(),
            windowVisible = s.Visible,
            connected = s.Connected,
            tunnelPort = s.TunnelPort,
            down = s.Down,
            up = s.Up,
            error = s.Error,
        };
    }
}
