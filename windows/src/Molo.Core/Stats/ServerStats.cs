using Molo.Ssh;

namespace Molo.Stats;

// How busy one server is, every second: the script runs there over the
// connection its terminals or files have open, and never logs in by itself.
public sealed class ServerStats : IDisposable {
    readonly SessionPool pool;
    readonly HashSet<string> unsupported = [];
    readonly object gate = new();
    CancellationTokenSource? running;
    string host = "";
    ServerValues? values;
    bool stale;
    DateTime last;

    public ServerStats(SessionPool pool) => this.pool = pool;

    // From the thread pool.
    public event Action? Changed;

    // Whose, by id; empty for nobody's.
    public string Host {
        get { lock (gate) return host; }
        set {
            lock (gate) {
                if (value == host)
                    return;
                running?.Cancel();
                running = null;
                host = value;
                values = null;
                stale = false;
                if (host.Length > 0 && !unsupported.Contains(host)) {
                    running = new CancellationTokenSource();
                    _ = Run(host, running.Token);
                }
            }
            Changed?.Invoke();
        }
    }

    // Null until the first ones come.
    public ServerValues? Values { get { lock (gate) return values; } }
    // Nothing has come for a while, so the values are old.
    public bool Stale { get { lock (gate) return stale; } }
    // The server can't tell: it isn't Linux, or runs no commands.
    public bool Unsupported { get { lock (gate) return unsupported.Contains(host); } }

    async Task Run(string key, CancellationToken cancel) {
        while (!cancel.IsCancellationRequested) {
            // The connection may not be there yet, or be gone.
            var lease = pool.TryLease(key);
            if (lease == null) {
                try { await Task.Delay(500, cancel).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                continue;
            }
            using (lease) {
                if (await Watch(key, lease.Connection, cancel).ConfigureAwait(false))
                    return;
            }
            try { await Task.Delay(500, cancel).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }

    // True when there is no point in trying again.
    async Task<bool> Watch(string key, Connection connection, CancellationToken cancel) {
        var reader = new StatsReader();
        reader.Round += v => {
            lock (gate) {
                if (host != key || cancel.IsCancellationRequested)
                    return;
                values = v;
                stale = false;
                last = DateTime.UtcNow;
            }
            Changed?.Invoke();
        };
        Renci.SshNet.SshCommand command;
        try {
            command = connection.Client.CreateCommand(StatsReader.Script);
        } catch (Exception) {
            return false;
        }
        using (command) {
            using var silence = new Timer(_ => {
                bool now;
                lock (gate) {
                    now = host == key && values != null && !stale && DateTime.UtcNow - last > TimeSpan.FromSeconds(5);
                    if (now)
                        stale = true;
                }
                if (now)
                    Changed?.Invoke();
            }, null, 1000, 1000);
            Task execution;
            try {
                execution = command.ExecuteAsync(CancellationToken.None);
            } catch (Exception) {
                return false;
            }
            using var stop = cancel.Register(() => { try { command.CancelAsync(true, 0); } catch (Exception) { } });
            var buffer = new byte[8192];
            try {
                int n;
                while ((n = await command.OutputStream.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
                    reader.Take(buffer.AsSpan(0, n));
                await execution.ConfigureAwait(false);
            } catch (Exception) {
                // Lost with the connection, or stopped.
            }
            if (cancel.IsCancellationRequested)
                return true;
            lock (gate) {
                if (values != null)
                    stale = true;
                // The server answered, but not with the numbers.
                if (!reader.Started && command.ExitStatus is not null && connection.IsConnected)
                    unsupported.Add(key);
            }
            Changed?.Invoke();
            return Unsupported;
        }
    }

    public void Dispose() => Host = "";
}
