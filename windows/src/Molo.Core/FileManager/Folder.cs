using static Molo.Text.Tr;

namespace Molo.FileManager;

// Somewhere with files: a server, or this computer. Each call may take a while,
// and none runs at the same time as another on the same side.
public interface IFileSide {
    // Whether two names that differ only in case are the same file.
    bool IgnoreCase { get; }
    // The folder to start in.
    Task<string> StartAsync(CancellationToken cancel);
    Task<List<FileEntry>> ListAsync(string path);
    // A path as typed: absolute, or from the open folder; ~ is home.
    Task<string> ResolveAsync(string folder, string typed);
    bool CanGoUp(string path);
    string Parent(string path);
    string Join(string folder, string name);
    Task MakeFolderAsync(string path);
    Task RenameAsync(string from, string to);
    Task RemoveAsync(string folder, IReadOnlyList<FileEntry> entries);
}

// One panel of the file manager: the folder that is open, and what can be done
// in it. Its calls come from one thread, and its events go out on it.
public sealed class Folder(IFileSide side) {
    int busy;
    // Something arrived in this folder while it was busy.
    bool stale;

    public IFileSide Side { get; } = side;
    // Empty until the first folder is read.
    public string Path { get; private set; } = "";
    public IReadOnlyList<FileEntry> Entries { get; private set; } = [];
    public string Error { get; private set; } = "";
    public bool Busy => busy > 0;
    // A folder was read: until then, there is nothing to work in.
    public bool Started { get; private set; }
    public bool Ready => !Busy && Started;

    public event Action? Changed;
    // A folder was read; the name is what to stand on, if anything.
    public event Action<string>? Opened;

    public Task StartAsync(CancellationToken cancel = default) => Read(async () => await Side.StartAsync(cancel), "");

    public Task OpenAsync(string typed) => Read(() => Side.ResolveAsync(Path, typed), "");

    public Task EnterAsync(string name) => Read(() => Task.FromResult(Side.Join(Path, name)), "");

    public Task UpAsync() {
        if (!Side.CanGoUp(Path))
            return Task.CompletedTask;
        var from = Path;
        var name = System.IO.Path.GetFileName(from.TrimEnd('/', '\\'));
        if (name.Length == 0)
            name = from;
        return Read(() => Task.FromResult(Side.Parent(from)), name);
    }

    public Task RefreshAsync(string select = "") => Read(() => Task.FromResult(Path), select);

    // Something arrived in a folder: reads it again if it is the open one.
    public Task TouchedAsync(string path) {
        if (!Same(path, Path))
            return Task.CompletedTask;
        if (Busy) {
            stale = true;
            return Task.CompletedTask;
        }
        return RefreshAsync();
    }

    public Task MakeFolderAsync(string name) => Change(() => Side.MakeFolderAsync(Side.Join(Path, Check(name))), name);

    public Task RenameAsync(string from, string to) => Change(() => Side.RenameAsync(Side.Join(Path, from), Side.Join(Path, Check(to))), to);

    public Task RemoveAsync(IReadOnlyList<string> names) {
        var entries = Entries.Where(e => e.Usable && names.Contains(e.Name)).ToList();
        return entries.Count == 0 ? Task.CompletedTask : Change(() => Side.RemoveAsync(Path, entries), "");
    }

    // Those of the names that are taken here.
    public IReadOnlyList<string> Taken(IEnumerable<string> names) => Names.Taken(names, Entries, Side.IgnoreCase);

    public FileEntry? Find(string name) => Entries.FirstOrDefault(e => !e.Up && e.Name == name);

    bool Same(string a, string b) => string.Equals(a.TrimEnd('/', '\\'), b.TrimEnd('/', '\\'), Side.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    static string Check(string name) {
        name = name.Trim();
        if (!Names.IsPlain(name))
            throw new IOException(T("Type a name without slashes"));
        return name;
    }

    async Task Read(Func<Task<string>> where, string select) {
        SetBusy(1);
        try {
            var path = await where();
            var entries = await Side.ListAsync(path);
            Path = path;
            Started = true;
            Entries = Names.Arrange(entries, Side.CanGoUp(path));
            Error = "";
        } catch (Exception e) when (e is not OperationCanceledException) {
            Error = e.Message;
        } finally {
            SetBusy(-1);
        }
        Opened?.Invoke(select);
        await Again();
    }

    async Task Change(Func<Task> work, string select) {
        SetBusy(1);
        string? failed = null;
        try {
            await work();
        } catch (Exception e) when (e is not OperationCanceledException) {
            failed = e.Message;
        } finally {
            SetBusy(-1);
        }
        await Read(() => Task.FromResult(Path), select);
        // Reading the folder again mustn't hide why it didn't go.
        if (failed != null) {
            Error = failed;
            Changed?.Invoke();
        }
    }

    async Task Again() {
        if (stale && !Busy) {
            stale = false;
            await RefreshAsync();
        }
    }

    void SetBusy(int by) {
        busy += by;
        Changed?.Invoke();
    }
}
