using System.Net;
using System.Net.Sockets;
using Molo.Ssh;
using Molo.Store;
using Renci.SshNet;
using static Molo.Text.Tr;

namespace Molo.Tunnels;

public enum TunnelState { Stopped, Starting, Running, Retrying, Failed }

// A tunnel as the list shows it.
public sealed record TunnelRow(string Id, string Name, string Host, string From, string To, string Via, string Folder, bool Remote, bool Unverified,
    TunnelState State, string Error, long Received, long Sent) {
    // Any but stopped and failed: it listens, or is about to.
    public bool On => State is TunnelState.Starting or TunnelState.Running or TunnelState.Retrying;
    public bool IsFolder { get; init; }
    public bool Closed { get; init; }
    public bool Trouble { get; init; }
    public IReadOnlyList<string> Tunnels { get; init; } = [];
    public static TunnelRow ForFolder(string name, bool closed, IReadOnlyList<TunnelRow> inside) =>
        new("", name, "", "", "", "", name, false, false, inside.Any(t => t.On) ? TunnelState.Running : TunnelState.Stopped, "", 0, 0) {
            IsFolder = true, Closed = closed, Tunnels = [.. inside.Select(t => t.Id)],
            Trouble = inside.Any(t => t.State is TunnelState.Failed or TunnelState.Retrying),
        };
}

// Runs the tunnels inside Molo, each on a connection of its own, so it neither
// ends with a terminal's nor keeps one open, as on Linux. One that was up and
// lost its connection connects again, more slowly each time, as systemd
// restarts it there; one that never came up says why and stays off.
public sealed class TunnelRunner : IDisposable {
    sealed class Run {
        public required Tunnel Tunnel;
        public readonly CancellationTokenSource Cancel = new();
        public TunnelState State = TunnelState.Starting;
        public string Error = "";
        public bool WasUp;
        public Connection? Connection;
        // What went wrong with a connection through it, while it is up.
        public string Trouble = "";
    }

    readonly Func<HostStore> store;
    readonly Func<ConnectRequest, CancellationToken, Task<Connection>> connect;
    readonly object gate = new();
    readonly Dictionary<string, Run> runs = [];
    // Why one that is off failed.
    readonly Dictionary<string, string> errors = [];

    // From 3 seconds to a minute, as RestartSec=3, RestartMaxDelaySec=60 there.
    public static IReadOnlyList<TimeSpan> Delays { get; set; } = [.. new[] { 3, 6, 12, 24, 48, 60 }.Select(s => TimeSpan.FromSeconds(s))];

    public TunnelRunner(Func<HostStore> store, Func<ConnectRequest, CancellationToken, Task<Connection>> connect) {
        this.store = store;
        this.connect = connect;
    }

    // Off the UI thread, all of them.
    public event Action? Changed;
    // Why one couldn't start, or stopped for good.
    public event Action<string, string>? Failed;
    // Up for the first time since it was started.
    public event Action<Tunnel>? Opened;

    static string Endpoint(string address, int port) => (address is "127.0.0.1" or "::1" ? "localhost" : address) + ":" + port;

    public TunnelRow Describe(Tunnel tunnel) {
        var s = store();
        var host = s.Host(tunnel.Host);
        var via = host?.Name ?? "";
        var here = Endpoint(tunnel.BindAddress, tunnel.BindPort);
        TunnelState state;
        string error;
        long received = 0, sent = 0;
        lock (gate) {
            if (runs.TryGetValue(tunnel.Id, out var run)) {
                state = run.State;
                error = state == TunnelState.Running ? run.Trouble : run.Error;
                if (run.Connection is { } c) {
                    received = c.Received;
                    sent = c.Sent;
                }
            } else if (errors.TryGetValue(tunnel.Id, out var why)) {
                state = TunnelState.Failed;
                error = why;
            } else {
                state = TunnelState.Stopped;
                error = "";
            }
        }
        // A remote one opens its port on the server, and leads back here.
        return new TunnelRow(tunnel.Id, tunnel.Label.Length == 0 ? here : tunnel.Label, tunnel.Host,
            tunnel.Remote ? via + ":" + tunnel.BindPort : here, Endpoint(tunnel.TargetAddress, tunnel.TargetPort), via, host?.Folder ?? "",
            tunnel.Remote, tunnel.Unverified, state, state is TunnelState.Failed or TunnelState.Retrying or TunnelState.Running ? error : "", received, sent);
    }

    // All of them, by name.
    public IReadOnlyList<TunnelRow> All() {
        var tunnels = store().Tunnels.ToList();
        tunnels.Sort((a, b) => HostBook.Compare(a.Label, b.Label));
        return [.. tunnels.Select(Describe)];
    }

    public TunnelRow? Row(string id) => store().Tunnels.FirstOrDefault(t => t.Id == id) is { } t ? Describe(t) : null;

    // Those outside folders, then each folder of hosts with its own.
    public IReadOnlyList<TunnelRow> Rows(string filter, IReadOnlyList<string> folders, ICollection<string> closedFolders) {
        var shown = All().Where(t => HostBook.Matches(t.Name + " " + t.From + " " + t.To + " " + t.Via + " " + t.Folder, filter)).ToList();
        var rows = shown.Where(t => t.Folder.Length == 0).ToList();
        foreach (var folder in folders) {
            var inside = shown.Where(t => t.Folder == folder).ToList();
            if (inside.Count == 0)
                continue;
            var closed = filter.Length == 0 && closedFolders.Contains(folder);
            rows.Add(TunnelRow.ForFolder(folder, closed, inside));
            if (!closed)
                rows.AddRange(inside);
        }
        return rows;
    }

    public int RunningCount {
        get { lock (gate) return runs.Values.Count(r => r.State == TunnelState.Running); }
    }

    public int OnCount {
        get { lock (gate) return runs.Count; }
    }

    // Whether some program has the port already.
    static bool Taken(string address, int port) {
        try {
            var listener = new TcpListener(Local(address), port);
            listener.Start();
            listener.Stop();
            return false;
        } catch (SocketException e) {
            return e.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied;
        }
    }

    // Where to listen on this computer; a name is looked up the IPv4 way first.
    static IPAddress Local(string address) {
        if (address is "" or "*")
            return IPAddress.Any;
        if (address == "localhost")
            return IPAddress.Loopback;
        if (IPAddress.TryParse(address, out var ip))
            return ip;
        var all = Dns.GetHostAddresses(address);
        return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all[0];
    }

    // An unverified one starts only when confirmed: it may well open a port on
    // the wrong side. False, with Failed told, when it can't start.
    public bool Start(string id, bool confirmed) {
        var s = store();
        var tunnel = s.Tunnels.FirstOrDefault(t => t.Id == id);
        if (tunnel == null) {
            Failed?.Invoke(id, T("The tunnel no longer exists"));
            return false;
        }
        Run run;
        lock (gate) {
            if (runs.ContainsKey(id))
                return true;
        }
        if (tunnel.Unverified && !confirmed) {
            Failed?.Invoke(id, T("Nobody has confirmed which way this tunnel goes. Start it from Molo's window."));
            return false;
        }
        if (!tunnel.Remote) {
            Run? other;
            lock (gate)
                other = runs.Values.FirstOrDefault(r => !r.Tunnel.Remote && r.Tunnel.BindPort == tunnel.BindPort);
            if (other != null)
                return Fail(id, T("Port %1 is used by the tunnel %2", tunnel.BindPort.ToString(), Describe(other.Tunnel).Name));
            if (Taken(tunnel.BindAddress, tunnel.BindPort))
                return Fail(id, T("Port %1 is used by another program", tunnel.BindPort.ToString()));
        }
        var host = s.Host(tunnel.Host);
        if (host == null)
            return Fail(id, T("Pick the host the tunnel goes through"));
        lock (gate) {
            errors.Remove(id);
            runs[id] = run = new Run { Tunnel = tunnel.Clone() };
        }
        Changed?.Invoke();
        _ = Task.Run(() => Loop(run, new ConnectRequest(host.Address, host.Port, host.Username, host.Identity)));
        return true;
    }

    bool Fail(string id, string message) {
        lock (gate)
            errors[id] = message;
        Changed?.Invoke();
        Failed?.Invoke(id, message);
        return false;
    }

    async Task Loop(Run run, ConnectRequest request) {
        var token = run.Cancel.Token;
        var attempt = 0;
        while (!token.IsCancellationRequested) {
            Connection? connection = null;
            ForwardedPort? port = null;
            try {
                connection = await connect(request, token).ConfigureAwait(false);
                var t = run.Tunnel;
                port = t.Remote
                    ? new ForwardedPortRemote(Local(t.BindAddress), (uint)t.BindPort, Local(t.TargetAddress), (uint)t.TargetPort)
                    : new ForwardedPortLocal(Local(t.BindAddress).ToString(), (uint)t.BindPort, t.TargetAddress, (uint)t.TargetPort);
                var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.Lost += (_, _) => lost.TrySetResult();
                connection.Client.AddForwardedPort(port);
                // The server may refuse each connection through it, as one that forwards nothing does.
                port.Exception += (_, e) => {
                    lock (gate)
                        run.Trouble = Refused(e.Exception);
                    Changed?.Invoke();
                };
                port.RequestReceived += (_, _) => {
                    lock (gate)
                        run.Trouble = "";
                };
                try {
                    port.Start();
                } catch (Exception e) when (e is Renci.SshNet.Common.SshException or SocketException) {
                    // As ExitOnForwardFailure: a tunnel that can't open its port isn't one.
                    throw new GiveUp(t.Remote ? T("The server didn't open port %1", t.BindPort.ToString()) : e.Message, e);
                }
                var first = !run.WasUp;
                lock (gate) {
                    run.Connection = connection;
                    run.State = TunnelState.Running;
                    run.Error = "";
                    run.WasUp = true;
                }
                attempt = 0;
                Changed?.Invoke();
                if (first)
                    Opened?.Invoke(t);
                await lost.Task.WaitAsync(token).ConfigureAwait(false);
                lock (gate) {
                    run.State = TunnelState.Retrying;
                    run.Error = T("The connection ended");
                    run.Connection = null;
                }
                Changed?.Invoke();
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                break;
            } catch (Exception e) {
                // One that never came up, or can't log in, tries no more.
                var giveUp = !run.WasUp || e is GiveUp or HostKeyChangedException;
                lock (gate) {
                    run.Connection = null;
                    run.Error = e.Message;
                    run.State = giveUp ? TunnelState.Failed : TunnelState.Retrying;
                }
                if (giveUp) {
                    End(run, e.Message);
                    Close(port, connection);
                    return;
                }
                Changed?.Invoke();
            } finally {
                if (token.IsCancellationRequested || run.State != TunnelState.Running)
                    Close(port, connection);
            }
            try {
                await Task.Delay(Delays[Math.Min(attempt++, Delays.Count - 1)], token).ConfigureAwait(false);
            } catch (OperationCanceledException) {
                break;
            }
        }
    }

    static string Refused(Exception e) => e is Renci.SshNet.Common.SshException && e.Message.Contains("prohibited", StringComparison.OrdinalIgnoreCase)
        ? T("The server doesn't let connections through")
        : e.Message;

    static void Close(ForwardedPort? port, Connection? connection) {
        try { port?.Stop(); } catch (Exception) { }
        try { port?.Dispose(); } catch (Exception) { }
        connection?.Dispose();
    }

    void End(Run run, string error) {
        lock (gate) {
            if (!runs.TryGetValue(run.Tunnel.Id, out var now) || now != run)
                return;
            runs.Remove(run.Tunnel.Id);
            errors[run.Tunnel.Id] = error;
        }
        Changed?.Invoke();
        Failed?.Invoke(run.Tunnel.Id, error);
    }

    public void Stop(string id) {
        Run? run;
        lock (gate) {
            errors.Remove(id);
            runs.Remove(id, out run);
        }
        if (run != null) {
            run.Cancel.Cancel();
            Connection? c;
            lock (gate)
                c = run.Connection;
            // The loop closes it too; this is for one waiting on the connection.
            c?.Dispose();
        }
        Changed?.Invoke();
    }

    // After a change, so a running one takes it on.
    public void Restart(string id) {
        bool on;
        lock (gate)
            on = runs.ContainsKey(id);
        if (!on)
            return;
        Stop(id);
        Start(id, true);
    }

    // Before a host is deleted, whose tunnels would otherwise run on unseen.
    public void StopHost(string host) {
        List<string> ids;
        lock (gate)
            ids = [.. runs.Values.Where(r => r.Tunnel.Host == host).Select(r => r.Tunnel.Id)];
        foreach (var id in ids)
            Stop(id);
    }

    public void Dispose() {
        List<string> ids;
        lock (gate)
            ids = [.. runs.Keys];
        foreach (var id in ids)
            Stop(id);
    }

    sealed class GiveUp(string message, Exception inner) : Exception(message, inner);
}
