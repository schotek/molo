using System.Globalization;
using Microsoft.UI.Xaml;
using Molo.Secrets;
using Molo.Ssh;
using Molo.Store;
using Molo.Text;
using Molo.Tunnels;
using Molo.Stats;

namespace Molo.App;

public partial class App : Application {
    public static new App? Current { get; private set; }

    public string DataDirectory { get; } = Paths.DataDirectory();
    public HostBook Hosts { get; }
    public Preferences Preferences { get; } = new();
    public SessionPool Sessions { get; private set; } = null!;
    public IKeyring Keyring { get; } = new CredentialKeyring();
    public TunnelRunner Tunnels { get; private set; } = null!;
    public ServerStats Stats { get; private set; } = null!;
    MainWindow? window;

    public App() {
        Current = this;
        InitializeComponent();
        var catalogs = Path.Combine(AppContext.BaseDirectory, "i18n");
        Translator.Current = new Translator(Translator.LanguageOf(CultureInfo.CurrentUICulture), [Path.Combine(catalogs, "linux"), catalogs]);
        Directory.CreateDirectory(DataDirectory);
        Hosts = new HostBook(DataDirectory, Keyring);
        Hosts.Reload();
        UnhandledException += (_, e) => Log("unhandled: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("unhandled, ending: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => Log("unobserved: " + e.Exception);
    }

    public string KnownHostsFile => Path.Combine(DataDirectory, "known_hosts");

    public KnownHosts KnownHosts() => Ssh.KnownHosts.Load(KnownHostsFile, Path.Combine(Paths.UserSshDirectory(), "known_hosts"));

    protected override void OnLaunched(LaunchActivatedEventArgs args) {
        window = new MainWindow();
        var connector = new Connector(SshConfig.Load(), KnownHosts, Keyring, new WindowPrompts(window)) {
            // A jump host that is one of Molo's logs in with its password.
            IdentityOf = (address, port, user) => Hosts.Store.Hosts.FirstOrDefault(h =>
                string.Equals(h.Address, address, StringComparison.OrdinalIgnoreCase) && h.Port == port && (user.Length == 0 || h.Username == user))?.Identity ?? "",
        };
        Sessions = new SessionPool(connector);
        Stats = new ServerStats(Sessions);
        Tunnels = new TunnelRunner(() => Hosts.Store, (request, cancel) => connector.ConnectAsync(request, null, cancel));
        Tunnels.Opened += tunnel => {
            if (!tunnel.Remote && tunnel.Browser)
                window.DispatcherQueue.TryEnqueue(() => _ = OpenInBrowser(tunnel));
        };
        window.Start();
        window.Activate();
#if DEBUG
        DevPipe.Start(window);
#endif
    }

    public static void Log(string text) {
        try {
            File.AppendAllText(Path.Combine(Paths.DataDirectory(), "molo.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\n");
        } catch (IOException) { }
    }

    static async Task OpenInBrowser(Store.Tunnel tunnel) {
        var secure = await Browse.IsSecureAsync(tunnel);
        try {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(Browse.Url(tunnel, secure)));
        } catch (Exception e) {
            Log("browser: " + e.Message);
        }
    }

    public void ShowWindow() => window?.DispatcherQueue.TryEnqueue(() => window.Reveal());
}
