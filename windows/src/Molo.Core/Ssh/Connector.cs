using System.Net.Sockets;
using Molo.Secrets;
using Renci.SshNet;
using Renci.SshNet.Common;
using static Molo.Text.Tr;

namespace Molo.Ssh;

// Where a connection should go, as a Molo host has it: the address is looked
// up in ~/.ssh/config, the port and user win over it, as -p and -l do on Linux.
public sealed record ConnectRequest(string Address, int Port, string User, string Identity = "");

public enum ConnectPhase { Connecting, Verifying, LoggingIn, Ready }

public class ConnectException(string message, Exception? inner = null) : Exception(message, inner);

// The server shows another key than the one it is known by (or a revoked one).
// Molo refuses, as ssh does; "Check the key" is where the user can take it on.
public sealed class HostKeyChangedException(string host, int port, string keyType, byte[] key, IReadOnlyList<KnownKey> known, bool revoked)
    : ConnectException(revoked ? T("The key of %1 is revoked", host) : T("%1 shows another key than the one it is known by", host)) {
    public string Host { get; } = host;
    public int Port { get; } = port;
    public string KeyType { get; } = keyType;
    public byte[] Key { get; } = key;
    public string Fingerprint => KnownHosts.Fingerprint(Key);
    public IReadOnlyList<KnownKey> Known { get; } = known;
    public bool Revoked { get; } = revoked;
}

// One SSH session and what it took to get there: the relay that counts its
// traffic, and the sessions of jump hosts it goes through.
public sealed class Connection : IDisposable {
    readonly List<IDisposable> chain;
    public SshClient Client { get; }
    public ResolvedHost Host { get; }
    public Relay Relay { get; }
    public event EventHandler? Lost;
    int lost;

    internal Connection(SshClient client, ResolvedHost host, Relay relay, List<IDisposable> chain) {
        Client = client;
        Host = host;
        Relay = relay;
        this.chain = chain;
        client.ErrorOccurred += (_, _) => Lose();
    }

    public bool IsConnected => Volatile.Read(ref lost) == 0 && Client.IsConnected;

    // Bytes on the wire to and from the server, SSH's own included.
    public long Received => Relay.Down;
    public long Sent => Relay.Up;

    void Lose() {
        if (Interlocked.Exchange(ref lost, 1) == 0)
            Lost?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() {
        Interlocked.Exchange(ref lost, 1);
        try { Client.Dispose(); } catch (Exception) { }
        Relay.Dispose();
        for (var i = chain.Count - 1; i >= 0; i--)
            try { chain[i].Dispose(); } catch (Exception) { }
    }
}

public sealed class Connector(SshConfig config, Func<KnownHosts> knownHosts, IKeyring keyring, ILoginPrompts prompts) {
    // As Linux has it: ServerAliveInterval=15 unless the config says otherwise.
    public static readonly TimeSpan DefaultKeepAlive = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    // Molo's hosts by address, so a jump host that is one of them logs in with its password.
    public Func<string, int, string, string>? IdentityOf { get; init; }

    public Task<Connection> ConnectAsync(ConnectRequest request, IProgress<ConnectPhase>? progress = null, CancellationToken cancel = default) =>
        Task.Run(() => Connect(request, progress, cancel), cancel);

    Connection Connect(ConnectRequest request, IProgress<ConnectPhase>? progress, CancellationToken cancel) {
        var host = config.Resolve(request.Address, request.Port, request.User);
        if (host.ProxyCommand.Length > 0)
            throw new ConnectException(T("ProxyCommand isn't supported on Windows yet; ProxyJump is"));
        var chain = new List<IDisposable>();
        try {
            // Through each jump host in turn, each reached through the one before.
            SshClient? previous = null;
            foreach (var jump in host.ProxyJump) {
                var jumpHost = config.Resolve(jump.Host, jump.Port ?? 22, jump.User ?? "");
                if (jump.Port is null)
                    jumpHost.Port = config.Resolve(jump.Host).Port;
                var identity = IdentityOf?.Invoke(jumpHost.HostName, jumpHost.Port, jumpHost.User) ?? "";
                var (client, relay) = Open(jumpHost, identity, previous, chain, null, cancel);
                chain.Add(client);
                chain.Add(relay);
                previous = client;
            }
            var (target, targetRelay) = Open(host, request.Identity, previous, chain, progress, cancel);
            progress?.Report(ConnectPhase.Ready);
            return new Connection(target, host, targetRelay, chain);
        } catch {
            for (var i = chain.Count - 1; i >= 0; i--)
                try { chain[i].Dispose(); } catch (Exception) { }
            throw;
        }
    }

    (SshClient, Relay) Open(ResolvedHost host, string identity, SshClient? through, List<IDisposable> chain, IProgress<ConnectPhase>? progress, CancellationToken cancel) {
        progress?.Report(ConnectPhase.Connecting);
        Relay relay;
        if (through == null) {
            relay = Relay.Direct(host.HostName, host.Port);
        } else {
            var forward = new ForwardedPortLocal("127.0.0.1", 0, host.HostName, (uint)host.Port);
            through.AddForwardedPort(forward);
            forward.Start();
            chain.Add(forward);
            relay = Relay.Direct("127.0.0.1", (int)forward.BoundPort);
        }

        var problems = new List<string>();
        var stored = new StoredPassword(identity.Length > 0 ? keyring.Lookup(identity) : null);
        var methods = new List<AuthenticationMethod>();
        if (host.PubkeyAuthentication) {
            var sources = new List<IPrivateKeySource>();
            var agent = AgentClient.For(host);
            if (agent != null)
                sources.AddRange(agent.Identities().Select(agent.KeySource));
            sources.AddRange(KeyFiles.Sources(host.IdentityFiles, prompts.Passphrase, problems));
            if (sources.Count > 0)
                methods.Add(new PrivateKeyAuthenticationMethod(host.User, [.. sources]));
        }
        if (host.KbdInteractiveAuthentication)
            methods.Add(KeyboardLogin.Create(host.User, stored, prompts));
        if (host.PasswordAuthentication)
            methods.Add(new PasswordLogin(host.User, host.HostName, stored, prompts));
        if (host.PreferredAuthentications.Count > 0)
            methods = [.. methods.Where(m => host.PreferredAuthentications.Contains(m.Name)).OrderBy(m => host.PreferredAuthentications.IndexOf(m.Name))];
        if (methods.Count == 0)
            methods.Add(new NoneAuthenticationMethod(host.User));

        var info = new ConnectionInfo("127.0.0.1", relay.Port, host.User, [.. methods]) {
            Timeout = host.ConnectTimeout is { } seconds && seconds > 0 ? TimeSpan.FromSeconds(seconds) : DefaultTimeout,
        };
        PreferAead(info);
        var client = new SshClient(info) {
            KeepAliveInterval = host.ServerAliveInterval is { } alive ? (alive > 0 ? TimeSpan.FromSeconds(alive) : Timeout.InfiniteTimeSpan) : DefaultKeepAlive,
        };
        HostKeyChangedException? refused = null;
        client.HostKeyReceived += (_, e) => {
            progress?.Report(ConnectPhase.Verifying);
            refused = Verify(host, e);
            e.CanTrust = refused == null && e.CanTrust;
            if (e.CanTrust)
                progress?.Report(ConnectPhase.LoggingIn);
        };
        try {
            using var registration = cancel.Register(() => { try { client.Dispose(); } catch (Exception) { } });
            client.Connect();
            return (client, relay);
        } catch (Exception e) {
            client.Dispose();
            relay.Dispose();
            if (refused != null)
                throw refused;
            if (cancel.IsCancellationRequested)
                throw new OperationCanceledException(cancel);
            if (relay.Failure is SocketException unreachable)
                throw new ConnectException(unreachable.SocketErrorCode switch {
                    SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => T("%1 can't be found", host.HostName),
                    SocketError.ConnectionRefused => T("%1 doesn't take SSH connections on port %2", host.HostName, host.Port),
                    SocketError.TimedOut => T("The server doesn't answer") + ": " + host.HostName,
                    _ => host.HostName + ": " + unreachable.Message,
                }, unreachable);
            throw e switch {
                SshAuthenticationException => new ConnectException(
                    T("%1 didn't let Molo in", host.User + "@" + host.HostName) + (problems.Count > 0 ? ": " + string.Join("; ", problems) : ""), e),
                SshConnectionException when e.Message.Contains("Key exchange negotiation failed") => new ConnectException($"{host.HostName}: {e.Message}", e),
                // The jump host took the forward and closed it: it doesn't forward, or can't reach the host.
                SshConnectionException when through != null && e.Message.Contains("identification string") =>
                    new ConnectException(T("The jump host didn't open the way to %1. Does it allow TCP forwarding, and can it reach the host?", host.HostName), e),
                SshOperationTimeoutException => new ConnectException(T("The server doesn't answer") + ": " + host.HostName, e),
                System.Net.Sockets.SocketException s => new ConnectException(host.HostName + ": " + s.Message, e),
                _ => new ConnectException($"{host.HostName}: {e.Message}", e),
            };
        }
    }

    HostKeyChangedException? Verify(ResolvedHost host, HostKeyEventArgs e) {
        var known = knownHosts();
        var name = host.KeyName;
        var verdict = known.Check(name, host.Port, e.HostKeyName, e.HostKey, out var others);
        switch (verdict) {
        case HostKeyVerdict.Known:
            return null;
        case HostKeyVerdict.Changed:
            return new HostKeyChangedException(name, host.Port, e.HostKeyName, e.HostKey, others, revoked: false);
        case HostKeyVerdict.Revoked:
            return new HostKeyChangedException(name, host.Port, e.HostKeyName, e.HostKey, [], revoked: true);
        }
        var policy = host.StrictHostKeyChecking;
        var take = policy switch {
            "yes" => false,
            "no" or "off" or "accept-new" => true,
            _ => prompts.NewHostKey(name, host.Port, e.HostKeyName, KnownHosts.Fingerprint(e.HostKey)),
        };
        if (!take) {
            e.CanTrust = false;
            return null;
        }
        known.Trust(name, host.Port, e.HostKeyName, e.HostKey);
        return null;
    }

    // SSH.NET offers aes-ctr first; OpenSSH prefers the AEAD ciphers, and so does Molo.
    static void PreferAead(ConnectionInfo info) {
        foreach (var name in new[] { "aes128-ctr", "aes192-ctr", "aes256-ctr", "aes128-cbc", "aes192-cbc", "aes256-cbc", "3des-cbc" })
            if (info.Encryptions.TryGetValue(name, out var cipher)) {
                info.Encryptions.Remove(name);
                info.Encryptions.Add(name, cipher);
            }
    }
}
