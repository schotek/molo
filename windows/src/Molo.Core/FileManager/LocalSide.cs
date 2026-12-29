namespace Molo.FileManager;

// This computer, for a panel; the work goes to the thread pool.
public sealed class LocalSide : IFileSide {
    public bool IgnoreCase => true;
    public Task<string> StartAsync(CancellationToken cancel) => Task.FromResult(LocalFiles.Home);
    public Task<List<FileEntry>> ListAsync(string path) => Task.Run(() => LocalFiles.List(path));
    public Task<string> ResolveAsync(string folder, string typed) => Task.FromResult(LocalFiles.Resolve(folder, typed));
    public bool CanGoUp(string path) => !LocalFiles.IsTop(path);
    public string Parent(string path) => LocalFiles.Parent(path);
    public string Join(string folder, string name) => LocalFiles.IsTop(folder) ? name : LocalFiles.Join(folder, name);
    public Task MakeFolderAsync(string path) => Task.Run(() => LocalFiles.MakeFolder(path));
    public Task RenameAsync(string from, string to) => Task.Run(() => LocalFiles.Rename(from, to));
    public Task RemoveAsync(string folder, IReadOnlyList<FileEntry> entries) => Task.Run(() => {
        foreach (var e in entries)
            LocalFiles.Trash(Join(folder, e.Name));
    });
}
