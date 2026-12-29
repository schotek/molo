using Molo.Ssh;
using static Molo.Text.Tr;

namespace Molo.FileManager;

public enum TransferState { Waiting, Running, Done, Failed, Stopped }

// One copy between this computer and a host, a file or a folder.
public sealed class Transfer {
    internal readonly CancellationTokenSource Cancel = new();
    internal Action<Sftp, Action<Tally>>? Work;
    internal Action? After;
    internal readonly List<(long At, long Done)> Samples = [];
    internal System.Diagnostics.Stopwatch Clock = new();

    public int Id { get; internal set; }
    public string Name { get; init; } = "";
    public bool Up { get; init; }
    // The folder it goes to.
    public string Where { get; init; } = "";
    public TransferState State { get; internal set; }
    public Tally Tally { get; internal set; } = new(0, 0, 0, 0);
    // Bytes a second: lately while it runs, on average once it is over.
    public double Speed { get; internal set; }
    public TimeSpan Elapsed { get; internal set; }
    // Seconds; -1 when that can't be told.
    public double Left { get; internal set; } = -1;
    public string Error { get; internal set; } = "";
    // Where a copy to look at goes; null for the others.
    internal string? ViewFolder;
    public bool Over => State is TransferState.Done or TransferState.Failed or TransferState.Stopped;
}

// The files of one host, and the transfers there and back. Browsing and
// transfers each have their own SFTP session, so one never waits for the other;
// both go over the connection the host's terminals share.
public sealed class HostFiles : IFileSide, IDisposable {
    readonly SessionPool pool;
    readonly string key;
    readonly ConnectRequest request;
    readonly SemaphoreSlim browsing = new(1, 1);
    readonly CancellationTokenSource closing = new();
    readonly object gate = new();
    readonly List<Transfer> transfers = [];
    readonly Timer ticks;
    Lease? lease;
    Sftp? browse;
    Sftp? moving;
    Task? runner;
    int nextId = 1;
    string home = "/";
    string? viewed;

    // How long one that went well is still shown.
    public static TimeSpan DoneStays { get; set; } = TimeSpan.FromSeconds(10);

    public HostFiles(SessionPool pool, string key, ConnectRequest request) {
        this.pool = pool;
        this.key = key;
        this.request = request;
        ticks = new Timer(_ => Measure(), null, Timeout.Infinite, Timeout.Infinite);
    }

    // How far the connection is, off the UI thread.
    public event Action<ConnectPhase>? Phase;
    // The transfers changed, off the UI thread.
    public event Action? TransfersChanged;
    // A download into this folder is over, one way or another.
    public event Action<string>? Downloaded;
    // An upload into this folder is over.
    public event Action<string>? Uploaded;
    // A copy to look at is ready, at this path on this computer.
    public event Action<string>? ReadyToView;

    public bool IgnoreCase => false;
    public Connection? Connection => lease?.Connection;

    public IReadOnlyList<Transfer> Transfers {
        get { lock (gate) return [.. transfers.Where(t => t.ViewFolder == null || t.Elapsed > TimeSpan.FromSeconds(1) || t.State == TransferState.Failed)]; }
    }

    public bool Transferring {
        get { lock (gate) return transfers.Any(t => !t.Over && t.ViewFolder == null); }
    }

    public async Task<string> StartAsync(CancellationToken cancel) {
        if (browse == null) {
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel, closing.Token);
            lease ??= await pool.AcquireAsync(key, request, new Inline<ConnectPhase>(p => Phase?.Invoke(p)), both.Token);
            browse = await Task.Run(() => Sftp.Open(lease.Connection), both.Token);
            home = await Task.Run(() => browse.Home);
        }
        return home;
    }

    Task<T> Browse<T>(Func<Sftp, T> work) => Task.Run(async () => {
        await browsing.WaitAsync(closing.Token);
        try {
            if (browse == null || lease?.Connection.IsConnected != true)
                throw new SftpException(Text.Tr.T("The connection ended"));
            return work(browse);
        } finally {
            browsing.Release();
        }
    });

    Task Browse(Action<Sftp> work) => Browse(s => { work(s); return 0; });

    public Task<List<FileEntry>> ListAsync(string path) => Browse(s =>
        s.List(path).Select(e => new FileEntry(e.Name, e.Size, e.Modified, e.IsDirectory, e.IsLink, e.LinkToDirectory, !e.Name.Contains('\xFFFD'))).ToList());

    public Task<string> ResolveAsync(string folder, string typed) {
        typed = typed.Trim();
        if (typed.Length == 0)
            return Task.FromResult(folder);
        if (typed == "~")
            return Task.FromResult(home);
        if (typed.StartsWith("~/"))
            typed = Sftp.Join(home, typed[2..]);
        var path = typed.StartsWith('/') ? typed : Sftp.Join(folder.Length == 0 ? home : folder, typed);
        return Browse(s => s.Canonical(path));
    }

    public bool CanGoUp(string path) => path.Length > 0 && path != "/";
    public string Parent(string path) => Sftp.Parent(path);
    public string Join(string folder, string name) => Sftp.Join(folder, name);
    public Task MakeFolderAsync(string path) => Browse(s => {
        if (s.Stat(path) != null)
            throw new SftpException(T("%1 exists already", path[(path.LastIndexOf('/') + 1)..]));
        s.MakeFolder(path);
    });
    public Task RenameAsync(string from, string to) => Browse(s => s.Rename(from, to));
    public Task RemoveAsync(string folder, IReadOnlyList<FileEntry> entries) => Browse(s => {
        foreach (var e in entries)
            s.Remove(Join(folder, e.Name), e.IsDirectory && !e.IsLink, closing.Token);
    });

    // Into the folder; names are of files and folders on this computer.
    public void Upload(IEnumerable<string> paths, string folder, bool replace) {
        foreach (var path in paths) {
            var local = Path.TrimEndingDirectorySeparator(path);
            var name = Path.GetFileName(local);
            var target = Join(folder, name);
            Add(new Transfer { Name = name, Up = true, Where = folder }, (s, tell) => {
                var skipped = 0;
                s.UploadTree(local, target, replace, ref skipped, tell);
                return skipped;
            }, () => Uploaded?.Invoke(folder));
        }
    }

    public void Download(IEnumerable<FileEntry> entries, string from, string folder, bool replace) {
        foreach (var entry in entries) {
            var remote = Join(from, entry.Name);
            var target = Path.Combine(folder, entry.Name);
            var isFolder = entry.IsDirectory && !entry.IsLink;
            Add(new Transfer { Name = entry.Name, Where = folder }, (s, tell) => {
                if (!Names.FitsWindows(entry.Name))
                    throw new SftpException(T("Windows doesn't allow the name %1", entry.Name));
                var skipped = 0;
                s.DownloadTree(remote, isFolder, target, replace, ref skipped, tell);
                return skipped;
            }, () => Downloaded?.Invoke(folder));
        }
    }

    // Fetches a copy first, which lasts until the next one or until the files
    // are closed. It goes before the others, and only shows when it takes a while.
    public void View(FileEntry entry, string from) {
        var folder = Path.Combine(Path.GetTempPath(), "Molo", Guid.NewGuid().ToString("N")[..12]);
        var remote = Join(from, entry.Name);
        var name = Names.FitsWindows(entry.Name) ? entry.Name : "file";
        var local = Path.Combine(folder, name);
        var transfer = new Transfer { Name = entry.Name, Where = folder, ViewFolder = folder };
        Add(transfer, (s, tell) => {
            Directory.CreateDirectory(folder);
            var skipped = 0;
            s.DownloadTree(remote, false, local, true, ref skipped, tell);
            return skipped;
        }, () => {
            if (transfer.State != TransferState.Done)
                return;
            var old = Interlocked.Exchange(ref viewed, folder);
            Forget(old);
            ReadyToView?.Invoke(local);
        }, first: true);
    }

    // Stops one that waits or runs, and puts away one that is over.
    public void Dismiss(int id) {
        lock (gate) {
            var t = transfers.FirstOrDefault(t => t.Id == id);
            if (t == null)
                return;
            if (t.Over)
                transfers.Remove(t);
            else if (t.State == TransferState.Waiting) {
                t.State = TransferState.Stopped;
                t.Error = T("Stopped");
            } else
                t.Cancel.Cancel();
        }
        TransfersChanged?.Invoke();
    }

    void Add(Transfer transfer, Func<Sftp, Action<Tally>, int> work, Action after, bool first = false) {
        var t = transfer;
        lock (gate) {
            t.Id = nextId++;
            t.Work = (s, tell) => {
                var skipped = work(s, tell);
                if (skipped > 0)
                    t.Error = T("Left out: %1 links, special files or names Windows doesn't allow", skipped.ToString());
            };
            t.After = after;
            if (first) {
                var at = transfers.FindIndex(x => x.State == TransferState.Waiting);
                transfers.Insert(at < 0 ? transfers.Count : at, t);
            } else
                transfers.Add(t);
            runner ??= Task.Run(Run);
        }
        TransfersChanged?.Invoke();
    }

    async Task Run() {
        while (true) {
            Transfer? t;
            lock (gate) {
                t = transfers.FirstOrDefault(x => x.State == TransferState.Waiting);
                if (t == null) {
                    runner = null;
                    return;
                }
                t.State = TransferState.Running;
                t.Clock.Start();
            }
            ticks.Change(500, 500);
            TransfersChanged?.Invoke();
            try {
                if (moving == null) {
                    await StartAsync(closing.Token);
                    moving = Sftp.Open(lease!.Connection);
                }
                using var both = CancellationTokenSource.CreateLinkedTokenSource(t.Cancel.Token, closing.Token);
                var last = 0L;
                t.Work!(moving, tally => {
                    t.Tally = tally;
                    // Not more often than the eye can follow.
                    var now = t.Clock.ElapsedMilliseconds;
                    if (now - last >= 100) {
                        last = now;
                        TransfersChanged?.Invoke();
                    }
                    both.Token.ThrowIfCancellationRequested();
                });
                t.State = TransferState.Done;
            } catch (OperationCanceledException) {
                t.State = TransferState.Stopped;
                t.Error = T("Stopped");
            } catch (Exception e) {
                t.State = TransferState.Failed;
                t.Error = e.Message;
                // A connection that went away takes the session with it.
                if (lease?.Connection.IsConnected != true || e is Renci.SshNet.Common.SshConnectionException) {
                    try { moving?.Dispose(); } catch (Exception) { }
                    moving = null;
                }
            }
            t.Clock.Stop();
            ticks.Change(Timeout.Infinite, Timeout.Infinite);
            t.Elapsed = t.Clock.Elapsed;
            t.Speed = t.Elapsed.TotalSeconds > 0 ? t.Tally.Done / t.Elapsed.TotalSeconds : 0;
            t.Left = -1;
            try { t.After?.Invoke(); } catch (Exception) { }
            if (t.State == TransferState.Done && (t.Error.Length == 0 || t.ViewFolder != null))
                _ = Task.Delay(t.ViewFolder != null ? TimeSpan.Zero : DoneStays).ContinueWith(_ => {
                    lock (gate)
                        transfers.Remove(t);
                    TransfersChanged?.Invoke();
                }, TaskScheduler.Default);
            TransfersChanged?.Invoke();
        }
    }

    // Works out how fast the running one goes, over the last few seconds.
    void Measure() {
        Transfer? t;
        lock (gate)
            t = transfers.FirstOrDefault(x => x.State == TransferState.Running);
        if (t == null)
            return;
        var now = t.Clock.ElapsedMilliseconds;
        t.Elapsed = t.Clock.Elapsed;
        t.Samples.Add((now, t.Tally.Done));
        t.Samples.RemoveAll(s => now - s.At > 5000);
        var (at, done) = t.Samples[0];
        t.Speed = now > at ? (t.Tally.Done - done) * 1000.0 / (now - at) : 0;
        t.Left = t.Speed > 0 && t.Tally.Total >= t.Tally.Done && now >= 2000 ? (t.Tally.Total - t.Tally.Done) / t.Speed : -1;
        TransfersChanged?.Invoke();
    }

    static void Forget(string? folder) {
        if (folder == null)
            return;
        try { Directory.Delete(folder, true); } catch (Exception) { }
    }

    public void Dispose() {
        closing.Cancel();
        ticks.Dispose();
        lock (gate)
            foreach (var t in transfers)
                t.Cancel.Cancel();
        // A transfer in the middle of a call ends with the session.
        try { browse?.Dispose(); } catch (Exception) { }
        try { moving?.Dispose(); } catch (Exception) { }
        lease?.Dispose();
        Forget(viewed);
    }

    sealed class Inline<T>(Action<T> report) : IProgress<T> {
        public void Report(T value) => report(value);
    }
}
