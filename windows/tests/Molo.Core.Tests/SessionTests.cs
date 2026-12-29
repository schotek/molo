using System.Security.Cryptography;
using Molo.Secrets;
using Molo.Ssh;

namespace Molo.Tests;

sealed class Answers : ILoginPrompts {
    public int NewKeys, Passphrases, Passwords;
    public bool TakeNewKey = true;
    public string? PasswordAnswer;
    public string? Password(string user, string host) { Passwords++; return PasswordAnswer; }
    public string? Passphrase(string keyFile) { Passphrases++; return "molo pass"; }
    public string[]? Questions(string name, string instruction, IReadOnlyList<Prompt> prompts) => null;
    public bool NewHostKey(string host, int port, string keyType, string fingerprint) { NewKeys++; return TakeNewKey; }
}

// Against a real sshd: see Servers for which.
public class SessionTests : IDisposable {
    readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    Connector Make(Servers.Local s, string config, Answers answers, IKeyring? keyring = null) =>
        new(SshConfig.Parse(config, dir.Path), () => KnownHosts.Load(dir.File("known_hosts")), keyring ?? new MemoryKeyring(), answers);

    // Channels go to the Linux server: Windows' sshd run as a user opens a
    // console window for every one but the shell's pty.
    Connector Linux(Servers.Linux s, Answers answers) =>
        new(SshConfig.Parse("Host *\n  IdentityFile " + dir.File("none") + "\n  IdentityAgent none\n  StrictHostKeyChecking accept-new\n", dir.Path),
            () => KnownHosts.Load(dir.File("known_hosts")), new CredentialKeyring("Molo-test/"), answers) { IdentityOf = (_, _, _) => "linux" };

    static ConnectRequest To(Servers.Linux s) => new(s.Host, s.Port, s.User, "linux");

    static string KeyConfig(Servers.Local s, string key) => $"Host *\n  IdentityFile {s.Key(key)}\n  IdentityAgent none\n";

    [SkippableFact]
    public async Task NewServerIsAskedAboutOnceAndRemembered() {
        var s = Servers.LocalSsh();
        var answers = new Answers();
        var connector = Make(s, KeyConfig(s, "client_ed25519"), answers);
        var phases = new List<ConnectPhase>();
        using (var c = await connector.ConnectAsync(new ConnectRequest(s.Host, s.Port, s.User), new Progress<ConnectPhase>(phases.Add)))
            Assert.True(c.IsConnected);
        Assert.Equal(1, answers.NewKeys);
        Assert.Contains($"[{s.Host}]:{s.Port} ssh-ed25519 ", File.ReadAllText(dir.File("known_hosts")));
        using (await connector.ConnectAsync(new ConnectRequest(s.Host, s.Port, s.User))) { }
        Assert.Equal(1, answers.NewKeys);
    }

    [Fact]
    public async Task UnreachableServersSayWhy() {
        var connector = new Connector(SshConfig.Parse("", dir.Path), () => KnownHosts.Load(dir.File("known_hosts")), new MemoryKeyring(), new Answers());
        // Nobody listens on a port just freed.
        var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        free.Start();
        var port = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        var refused = await Assert.ThrowsAsync<ConnectException>(() => connector.ConnectAsync(new ConnectRequest("127.0.0.1", port, "nobody")));
        Assert.Contains(port.ToString(), refused.Message);
        var unknown = await Assert.ThrowsAsync<ConnectException>(() => connector.ConnectAsync(new ConnectRequest("no-such-host.invalid", 22, "nobody")));
        Assert.Contains("no-such-host.invalid", unknown.Message);
        Assert.DoesNotContain("identification", unknown.Message);
    }

    [SkippableFact]
    public async Task RefusedNewKeyAndChangedKeyDontConnect() {
        var s = Servers.LocalSsh();
        var answers = new Answers { TakeNewKey = false };
        await Assert.ThrowsAnyAsync<ConnectException>(() => Make(s, KeyConfig(s, "client_ed25519"), answers).ConnectAsync(new ConnectRequest(s.Host, s.Port, s.User)));
        Assert.False(File.Exists(dir.File("known_hosts")));

        File.WriteAllText(dir.File("known_hosts"), $"[{s.Host}]:{s.Port} ssh-ed25519 {Convert.ToBase64String(RandomNumberGenerator.GetBytes(51))}\n");
        var changed = await Assert.ThrowsAsync<HostKeyChangedException>(() =>
            Make(s, KeyConfig(s, "client_ed25519"), new Answers()).ConnectAsync(new ConnectRequest(s.Host, s.Port, s.User)));
        Assert.StartsWith("SHA256:", changed.Fingerprint);
        Assert.Single(changed.Known);
    }

    [SkippableFact]
    public async Task StrictHostKeyCheckingYesRefusesUnknown() {
        var s = Servers.LocalSsh();
        var answers = new Answers();
        await Assert.ThrowsAnyAsync<ConnectException>(() =>
            Make(s, KeyConfig(s, "client_ed25519") + "  StrictHostKeyChecking yes\n", answers).ConnectAsync(new ConnectRequest(s.Host, s.Port, s.User)));
        Assert.Equal(0, answers.NewKeys);
    }

    [SkippableFact]
    public async Task AgentSigns() {
        var s = Servers.LocalSsh();
        using var agent = new FakeAgent(s.Key("client_ed25519"));
        var connector = Make(s, $"Host *\n  IdentityFile {dir.File("none")}\n  IdentityAgent {agent.Pipe}\n  StrictHostKeyChecking accept-new\n", new Answers());
        using var c = await connector.ConnectAsync(new ConnectRequest(s.Host, s.Port, s.User));
        Assert.True(c.IsConnected);
        Assert.Equal(1, agent.Signed);
    }

    [SkippableFact]
    public async Task EncryptedKeyAsksForItsPassphraseOnce() {
        var s = Servers.LocalSsh();
        var answers = new Answers();
        using var c = await Make(s, KeyConfig(s, "client_enc") + "  StrictHostKeyChecking accept-new\n", answers).ConnectAsync(new ConnectRequest(s.Host, s.Port, s.User));
        Assert.True(c.IsConnected);
        Assert.Equal(1, answers.Passphrases);
    }

    [SkippableFact]
    public async Task OneConnectionPerHostThatLingers() {
        var s = Servers.LinuxSsh();
        var connects = 0;
        var connector = Linux(s, new Answers());
        using var pool = new SessionPool((r, p, c) => { Interlocked.Increment(ref connects); return connector.ConnectAsync(r, p, c); }) { Linger = TimeSpan.FromMilliseconds(500) };
        var request = To(s);
        var both = await Task.WhenAll(pool.AcquireAsync("h", request), pool.AcquireAsync("h", request));
        Assert.Same(both[0].Connection, both[1].Connection);
        Assert.Equal(1, connects);

        // A terminal with a pty and SFTP at once, on that one login.
        using (var shell = both[0].Connection.Client.CreateShellStream("xterm-256color", 80, 24, 0, 0, 4096))
        using (var sftp = Sftp.Open(both[1].Connection))
            Assert.NotEmpty(sftp.Home);

        both[0].Dispose();
        both[1].Dispose();
        using (var again = await pool.AcquireAsync("h", request))
            Assert.Same(both[0].Connection, again.Connection);
        Assert.Equal(1, connects);
        await Task.Delay(1500);
        Assert.False(pool.IsOpen("h"));
        Assert.False(both[0].Connection.IsConnected);
        using (await pool.AcquireAsync("h", request)) { }
        Assert.Equal(2, connects);
    }

    [SkippableFact]
    public async Task SftpOverTheSharedConnection() {
        var s = Servers.LinuxSsh();
        using var c = await Linux(s, new Answers()).ConnectAsync(To(s));
        using var sftp = Sftp.Open(c);
        // Where this user may write: a NAS shows its shares at the top, the home among them.
        var name = "molo-test-" + Guid.NewGuid().ToString("N")[..6];
        string? folder = null;
        foreach (var under in new[] { sftp.Home, Sftp.Join(sftp.Home, "home"), "/tmp" }) {
            try {
                sftp.MakeFolder(Sftp.Join(under, name));
                folder = Sftp.Join(under, name);
                break;
            } catch (SftpException) { }
        }
        Assert.NotNull(folder);
        try {
            var data = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 123);
            var file = Sftp.Join(folder, "dáta ěščř.bin");
            long up = 0, down = 0;
            sftp.Upload(new MemoryStream(data), file, replace: false, n => up += n);
            Assert.Equal(data.Length, up);
            Assert.ThrowsAny<SftpException>(() => sftp.Upload(new MemoryStream([1]), file, replace: false));
            var listed = sftp.List(folder);
            Assert.Equal("dáta ěščř.bin", Assert.Single(listed).Name);
            Assert.Equal(data.Length, listed[0].Size);

            sftp.Upload(new MemoryStream([1, 2, 3]), Sftp.Join(folder, "other"), replace: false);
            Assert.Throws<SftpException>(() => sftp.Rename(Sftp.Join(folder, "other"), file));
            sftp.Rename(Sftp.Join(folder, "other"), Sftp.Join(folder, "renamed"));
            sftp.Upload(new MemoryStream([9]), Sftp.Join(folder, "renamed"), replace: true);
            Assert.Equal(1, sftp.Stat(Sftp.Join(folder, "renamed"))!.Size);

            var back = new MemoryStream();
            sftp.Download(file, back, n => down += n);
            Assert.True(back.ToArray().AsSpan().SequenceEqual(data));
            Assert.Equal(data.Length, down);
            Assert.True(c.Sent > data.Length && c.Received > data.Length);

            sftp.Delete(file);
            sftp.Delete(Sftp.Join(folder, "renamed"));
            Assert.Null(sftp.Stat(file));
        } finally {
            // Best effort, so a failure above is the one reported.
            foreach (var e in sftp.List(folder))
                try { sftp.Delete(e.Path); } catch (SftpException) { }
            try { sftp.DeleteFolder(folder); } catch (SftpException) { }
        }
    }

    // Only a forward on the jump host, which starts nothing there.
    [SkippableFact]
    public async Task ProxyJumpThroughTheLocalServerToItself() {
        var s = Servers.LocalSsh();
        var config = $"Host inner\n  HostName {s.Host}\n  ProxyJump {s.User}@{s.Host}:{s.Port}\n" + KeyConfig(s, "client_ed25519") + "  StrictHostKeyChecking accept-new\n";
        using var c = await Make(s, config, new Answers()).ConnectAsync(new ConnectRequest("inner", s.Port, s.User));
        Assert.True(c.IsConnected);
        Assert.True(c.Host.Behind);
    }

    [SkippableFact]
    public async Task ProxyJumpThroughTheServerToItself() {
        var s = Servers.LinuxSsh();
        var config = $"Host inner\n  HostName {s.Host}\n  ProxyJump {s.User}@{s.Host}:{s.Port}\nHost *\n  IdentityFile {dir.File("none")}\n  IdentityAgent none\n  StrictHostKeyChecking accept-new\n";
        var connector = new Connector(SshConfig.Parse(config, dir.Path), () => KnownHosts.Load(dir.File("known_hosts")), new CredentialKeyring("Molo-test/"), new Answers()) { IdentityOf = (_, _, _) => "linux" };
        Connection c;
        try {
            c = await connector.ConnectAsync(new ConnectRequest("inner", s.Port, s.User, "linux"));
        } catch (ConnectException e) when (e.Message.Contains("TCP forwarding")) {
            Skip.If(true, "The server doesn't forward: " + e.Message);
            throw;
        }
        using var _ = c;
        Assert.True(c.IsConnected);
        Assert.True(c.Host.Behind);
        using var sftp = Sftp.Open(c);
        Assert.NotEmpty(sftp.Home);
    }

    static async Task<string> Until(TerminalSession t, Func<string> seen, string wanted) {
        for (var i = 0; i < 100 && !seen().Contains(wanted); i++)
            await Task.Delay(100);
        return seen();
    }

    [SkippableFact]
    public async Task TerminalOnTheSharedConnection() {
        var s = Servers.LinuxSsh();
        using var pool = new SessionPool(Linux(s, new Answers()));
        var output = new System.Text.StringBuilder();
        var phases = new List<ConnectPhase>();
        using var terminal = new TerminalSession(pool, "h", To(s));
        terminal.Output += b => { lock (output) output.Append(System.Text.Encoding.UTF8.GetString(b)); };
        terminal.Phase += p => { lock (phases) phases.Add(p); };
        await terminal.StartAsync(100, 30);
        Assert.True(terminal.Running);
        Assert.Contains(ConnectPhase.Ready, phases);
        terminal.Resize(120, 40);
        terminal.Write("echo molo-ok\r"u8.ToArray());
        Assert.Contains("molo-ok", await Until(terminal, () => { lock (output) return output.ToString(); }, "molo-ok"));
        Assert.True(pool.IsOpen("h"));
    }

    [SkippableFact]
    public async Task TerminalTellsOfAChangedKey() {
        var s = Servers.LocalSsh();
        File.WriteAllText(dir.File("known_hosts"), $"[{s.Host}]:{s.Port} ssh-ed25519 {Convert.ToBase64String(RandomNumberGenerator.GetBytes(51))}\n");
        using var pool = new SessionPool(Make(s, KeyConfig(s, "client_ed25519"), new Answers()));
        string? why = "not yet";
        using var terminal = new TerminalSession(pool, "h", new ConnectRequest(s.Host, s.Port, s.User));
        terminal.Ended += w => why = w;
        await terminal.StartAsync(80, 24);
        Assert.False(terminal.Running);
        Assert.NotNull(terminal.KeyChanged);
        Assert.Equal(terminal.KeyChanged!.Message, why);
    }

    // Password logins, commands and the statistics script need a Linux server.
    [SkippableFact]
    public async Task LinuxTerminalRunsAndEndsWithTheShell() {
        var s = Servers.LinuxSsh();
        var local = new Servers.Local(s.Host, s.Port, s.User, dir.Path);
        var config = $"Host *\n  IdentityFile {dir.File("none")}\n  IdentityAgent none\n  StrictHostKeyChecking accept-new\n";
        using var pool = new SessionPool(Make(local, config, new Answers(), new CredentialKeyring("Molo-test/")));
        var output = new System.Text.StringBuilder();
        var ended = new TaskCompletionSource<string?>();
        using var terminal = new TerminalSession(pool, "linux", new ConnectRequest(s.Host, s.Port, s.User, "linux"));
        terminal.Output += b => { lock (output) output.Append(System.Text.Encoding.UTF8.GetString(b)); };
        terminal.Ended += w => ended.TrySetResult(w);
        await terminal.StartAsync(100, 30);
        terminal.Write("echo molo-$((40+2)) $COLUMNS; stty size\r"u8.ToArray());
        var seen = await Until(terminal, () => { lock (output) return output.ToString(); }, "molo-42");
        Assert.Contains("30 100", await Until(terminal, () => { lock (output) return output.ToString(); }, "30 100"));
        terminal.Resize(132, 43);
        terminal.Write("stty size\r"u8.ToArray());
        Assert.Contains("43 132", await Until(terminal, () => { lock (output) return output.ToString(); }, "43 132"));
        terminal.Write("exit\r"u8.ToArray());
        Assert.Null(await ended.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(terminal.Running);
    }

    [SkippableFact]
    public async Task LinuxPasswordFromTheKeyringAndThenAsked() {
        var s = Servers.LinuxSsh();
        var keyring = new CredentialKeyring("Molo-test/");
        var answers = new Answers();
        var local = new Servers.Local(s.Host, s.Port, s.User, dir.Path);
        var config = $"Host *\n  IdentityFile {dir.File("none")}\n  IdentityAgent none\n  StrictHostKeyChecking accept-new\n";
        using (var c = await Make(local, config, answers, keyring).ConnectAsync(new ConnectRequest(s.Host, s.Port, s.User, "linux"))) {
            using var cmd = c.Client.CreateCommand("echo molo-$((40+2))");
            await cmd.ExecuteAsync();
            Assert.Equal("molo-42", cmd.Result.Trim());
        }
        Assert.Equal(0, answers.Passwords);

        // A wrong one stored: refused once, then the user is asked.
        var wrong = new MemoryKeyring();
        wrong.Store("linux", "", "not the password");
        answers.PasswordAnswer = keyring.Lookup("linux");
        using (var c = await Make(local, config, answers, wrong).ConnectAsync(new ConnectRequest(s.Host, s.Port, s.User, "linux")))
            Assert.True(c.IsConnected);
        Assert.Equal(1, answers.Passwords);
    }
}
