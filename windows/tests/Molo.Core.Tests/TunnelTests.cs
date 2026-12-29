using System.Net;
using System.Net.Sockets;
using Molo.Secrets;
using Molo.Ssh;
using Molo.Store;
using Molo.Tunnels;

namespace Molo.Tests;

public class TunnelBookTests : IDisposable {
    readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    [Fact]
    public void SavingChecksAndSettlesTheDirection() {
        var book = new HostBook(dir.Path, new MemoryKeyring());
        var host = book.SaveHost(new HostFields("", "NAS", "nas", "22", "me", null, null), "", false);
        TunnelFields Fields(string bind, string port) => new("", "Web", host, false, bind, port, "localhost", "80", true);
        Assert.Throws<StoreException>(() => book.SaveTunnel(Fields("127.0.0.1", "0")));
        Assert.Throws<StoreException>(() => book.SaveTunnel(Fields("a b", "8080")));
        Assert.Throws<StoreException>(() => book.SaveTunnel(Fields("127.0.0.1", "70000")));
        Assert.Throws<StoreException>(() => book.SaveTunnel(Fields("127.0.0.1", "80") with { Host = "nobody" }));
        var id = book.SaveTunnel(Fields("127.0.0.1", " 8080 "));
        var saved = Assert.Single(book.Store.Tunnels);
        Assert.Equal((id, 8080, false), (saved.Id, saved.BindPort, saved.Unverified));
        Assert.Equal("127.0.0.1", book.TunnelOrNew("").BindAddress);
        book.RemoveHost(host);
        Assert.Empty(book.Store.Tunnels);
    }
}

// Through the local test sshd: forwards are no console's, so it opens no windows.
public class TunnelTests : IDisposable {
    readonly TempDir dir = new();
    readonly List<IDisposable> owned = [];
    public void Dispose() {
        foreach (var o in Enumerable.Reverse(owned))
            o.Dispose();
        dir.Dispose();
    }

    static int FreePort() {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    // Answers each line with itself in capitals.
    int Echo() {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        owned.Add(new Stopper(listener.Stop));
        _ = Task.Run(async () => {
            while (true) {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                _ = Task.Run(async () => {
                    using var c = client;
                    using var reader = new StreamReader(c.GetStream());
                    using var writer = new StreamWriter(c.GetStream()) { AutoFlush = true };
                    while (await reader.ReadLineAsync() is { } line)
                        await writer.WriteLineAsync(line.ToUpperInvariant());
                });
            }
        });
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    static async Task<string?> Ask(int port, string line) {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var reader = new StreamReader(client.GetStream());
        using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true };
        await writer.WriteLineAsync(line);
        return await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    (TunnelRunner, HostStore) Make(Servers.Local s) {
        var store = new HostStore();
        store.Hosts.Add(new Host { Id = "h", Label = "Test", Address = s.Host, Port = s.Port, Username = s.User });
        var connector = new Connector(SshConfig.Parse($"Host *\n  IdentityFile {s.Key("client_ed25519")}\n  IdentityAgent none\n  StrictHostKeyChecking accept-new\n", dir.Path),
            () => KnownHosts.Load(dir.File("known_hosts")), new MemoryKeyring(), new Answers());
        var runner = new TunnelRunner(() => store, (r, ct) => connector.ConnectAsync(r, null, ct));
        owned.Add(runner);
        return (runner, store);
    }

    static async Task<TunnelRow> Until(TunnelRunner runner, string id, Func<TunnelRow, bool> done) {
        for (var i = 0; i < 200; i++) {
            var row = runner.Row(id)!;
            if (done(row))
                return row;
            await Task.Delay(50);
        }
        return runner.Row(id)!;
    }

    [SkippableFact]
    public async Task BothWaysAndOff() {
        var s = Servers.LocalSsh();
        var (runner, store) = Make(s);
        var echo = Echo();
        int here = FreePort(), there = FreePort();
        store.Tunnels.Add(new Tunnel { Id = "l", Host = "h", BindAddress = "127.0.0.1", BindPort = here, TargetAddress = "127.0.0.1", TargetPort = echo });
        // The server is this computer, so its port is reached here too.
        store.Tunnels.Add(new Tunnel { Id = "r", Host = "h", Remote = true, BindAddress = "127.0.0.1", BindPort = there, TargetAddress = "127.0.0.1", TargetPort = echo });
        var opened = new List<string>();
        runner.Opened += t => { lock (opened) opened.Add(t.Id); };

        Assert.True(runner.Start("l", false));
        Assert.True(runner.Start("r", false));
        var local = await Until(runner, "l", r => r.State != TunnelState.Starting);
        Assert.True(local.State == TunnelState.Running, local.Error);
        var remote = await Until(runner, "r", r => r.State != TunnelState.Starting);
        Assert.True(remote.State == TunnelState.Running, remote.Error);
        Assert.Equal("AHOJ", await Ask(here, "ahoj"));
        Assert.Equal("ŽLUŤ", await Ask(there, "žluť"));
        Assert.Equal(["l", "r"], opened.Order());
        Assert.Equal(2, runner.RunningCount);
        var row = runner.Row("l")!;
        Assert.Equal($"localhost:{here}", row.From);
        Assert.Equal($"Test:{there}", runner.Row("r")!.From);
        Assert.True(row.Received > 0 && row.Sent > 0);

        // A second one on the same port isn't even tried.
        store.Tunnels.Add(new Tunnel { Id = "l2", Host = "h", BindAddress = "127.0.0.1", BindPort = here, TargetAddress = "127.0.0.1", TargetPort = echo, Label = "Again" });
        string? why = null;
        runner.Failed += (_, m) => why = m;
        Assert.False(runner.Start("l2", false));
        Assert.Contains(here.ToString(), why);
        Assert.Equal(TunnelState.Failed, runner.Row("l2")!.State);

        runner.Stop("l");
        runner.Stop("r");
        Assert.Equal(TunnelState.Stopped, runner.Row("l")!.State);
        await Task.Delay(300);
        await Assert.ThrowsAnyAsync<SocketException>(() => Ask(here, "x"));
        await Assert.ThrowsAnyAsync<Exception>(() => Ask(there, "x"));
    }

    [SkippableFact]
    public async Task OneThatCantOpenSaysWhyAndStaysOff() {
        var s = Servers.LocalSsh();
        var (runner, store) = Make(s);
        using var busy = new TcpListener(IPAddress.Loopback, 0);
        busy.Start();
        var port = ((IPEndPoint)busy.LocalEndpoint).Port;
        store.Tunnels.Add(new Tunnel { Id = "t", Host = "h", BindAddress = "127.0.0.1", BindPort = port, TargetAddress = "localhost", TargetPort = 80 });
        Assert.False(runner.Start("t", false));
        Assert.Equal(TunnelState.Failed, runner.Row("t")!.State);

        store.Tunnels.Add(new Tunnel { Id = "u", Host = "h", Unverified = true, BindAddress = "127.0.0.1", BindPort = FreePort(), TargetAddress = "localhost", TargetPort = 80 });
        Assert.False(runner.Start("u", false));
        Assert.Equal(TunnelState.Stopped, runner.Row("u")!.State);

        store.Hosts.Add(new Host { Id = "gone", Address = "127.0.0.1", Port = FreePort(), Username = "x" });
        store.Tunnels.Add(new Tunnel { Id = "g", Host = "gone", BindAddress = "127.0.0.1", BindPort = FreePort(), TargetAddress = "localhost", TargetPort = 80 });
        Assert.True(runner.Start("g", false));
        var row = await Until(runner, "g", r => r.State == TunnelState.Failed);
        Assert.Equal(TunnelState.Failed, row.State);
        Assert.NotEqual("", row.Error);
    }

    [Fact]
    public void BrowserAddresses() {
        Assert.Equal("http://localhost:8080", Browse.Url(new Tunnel { BindAddress = "*", BindPort = 8080 }, false));
        Assert.Equal("https://[fe80::1]:443", Browse.Url(new Tunnel { BindAddress = "fe80::1", BindPort = 443 }, true));
    }

    sealed class Stopper(Action stop) : IDisposable {
        public void Dispose() => stop();
    }
}
