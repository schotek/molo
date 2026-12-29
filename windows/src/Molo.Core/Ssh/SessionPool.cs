namespace Molo.Ssh;

// One connection per host, shared by its terminals, files, statistics and
// tunnels, so only the first one logs in. It stays a minute after the last one
// lets go, as ControlPersist=60 has it on Linux.
public sealed class SessionPool : IDisposable {
    sealed class Entry {
        public Task<Connection>? Connecting;
        public Connection? Connection;
        public int Leases;
        public Timer? Linger;
    }

    readonly Func<ConnectRequest, IProgress<ConnectPhase>?, CancellationToken, Task<Connection>> connect;
    readonly Dictionary<string, Entry> entries = [];
    readonly object gate = new();
    public TimeSpan Linger { get; init; } = TimeSpan.FromSeconds(60);

    public SessionPool(Func<ConnectRequest, IProgress<ConnectPhase>?, CancellationToken, Task<Connection>> connect) => this.connect = connect;

    public SessionPool(Connector connector) : this(connector.ConnectAsync) { }

    // Says when a host's connection is gone, so whatever used it can say so too.
    public event Action<string>? Lost;

    public bool IsOpen(string key) {
        lock (gate)
            return entries.TryGetValue(key, out var e) && e.Connection?.IsConnected == true;
    }

    // A host's connection only while it is open: for what never logs in by itself.
    public Lease? TryLease(string key) {
        lock (gate) {
            if (!entries.TryGetValue(key, out var entry) || entry.Connection is not { IsConnected: true } open)
                return null;
            entry.Linger?.Dispose();
            entry.Linger = null;
            entry.Leases++;
            return new Lease(this, key, open);
        }
    }

    // What has gone over a host's connection, or null while there is none.
    public (long Received, long Sent)? Traffic(string key) {
        lock (gate)
            return entries.TryGetValue(key, out var e) && e.Connection is { IsConnected: true } c ? (c.Received, c.Sent) : null;
    }

    public async Task<Lease> AcquireAsync(string key, ConnectRequest request, IProgress<ConnectPhase>? progress = null, CancellationToken cancel = default) {
        Task<Connection> pending;
        lock (gate) {
            if (!entries.TryGetValue(key, out var entry))
                entries[key] = entry = new Entry();
            entry.Linger?.Dispose();
            entry.Linger = null;
            entry.Leases++;
            if (entry.Connection is { IsConnected: true } open) {
                progress?.Report(ConnectPhase.Ready);
                return new Lease(this, key, open);
            }
            // A second terminal that opens while the first logs in waits for that login.
            pending = entry.Connecting ??= Start(key, entry, request, progress);
        }
        try {
            var connection = await pending.WaitAsync(cancel).ConfigureAwait(false);
            progress?.Report(ConnectPhase.Ready);
            return new Lease(this, key, connection);
        } catch {
            Release(key, null);
            throw;
        }
    }

    Task<Connection> Start(string key, Entry entry, ConnectRequest request, IProgress<ConnectPhase>? progress) {
        var task = connect(request, progress, CancellationToken.None);
        task.ContinueWith(t => {
            lock (gate) {
                entry.Connecting = null;
                if (t.IsCompletedSuccessfully) {
                    entry.Connection = t.Result;
                    t.Result.Lost += (_, _) => Drop(key, t.Result);
                }
            }
        }, TaskScheduler.Default);
        return task;
    }

    void Drop(string key, Connection connection) {
        lock (gate) {
            if (!entries.TryGetValue(key, out var entry) || entry.Connection != connection)
                return;
            entry.Connection = null;
        }
        connection.Dispose();
        Lost?.Invoke(key);
    }

    internal void Release(string key, Connection? connection) {
        lock (gate) {
            if (!entries.TryGetValue(key, out var entry))
                return;
            if (--entry.Leases > 0)
                return;
            if (entry.Connection == null && entry.Connecting == null) {
                entries.Remove(key);
                return;
            }
            entry.Linger = new Timer(_ => Close(key, entry), null, Linger, Timeout.InfiniteTimeSpan);
        }
    }

    void Close(string key, Entry entry) {
        Connection? closing;
        lock (gate) {
            if (entry.Leases > 0 || !entries.TryGetValue(key, out var current) || current != entry)
                return;
            entries.Remove(key);
            closing = entry.Connection;
            entry.Linger?.Dispose();
        }
        closing?.Dispose();
    }

    public void Dispose() {
        List<Entry> all;
        lock (gate) {
            all = [.. entries.Values];
            entries.Clear();
        }
        foreach (var e in all) {
            e.Linger?.Dispose();
            e.Connection?.Dispose();
        }
    }
}

// One user of a host's connection. Disposing it lets go; the last one to let
// go starts the minute after which the connection closes.
public sealed class Lease : IDisposable {
    readonly SessionPool pool;
    readonly string key;
    int released;
    public Connection Connection { get; }

    internal Lease(SessionPool pool, string key, Connection connection) {
        this.pool = pool;
        this.key = key;
        Connection = connection;
    }

    public void Dispose() {
        if (Interlocked.Exchange(ref released, 1) == 0)
            pool.Release(key, Connection);
    }
}
