using System.Text;
using Renci.SshNet.Sftp;
using static Molo.Text.Tr;

namespace Molo.Ssh;

public sealed record RemoteEntry(string Name, string Path, long Size, DateTime Modified, bool IsDirectory, bool IsLink, bool LinkToDirectory, uint Permissions) {
    public bool IsFile => !IsDirectory && !IsLink;
}

public sealed class SftpException(string message, Exception? inner = null) : Exception(message, inner);

// SFTP over a host's shared connection: no login of its own. Every call blocks,
// so it belongs on a thread of its own, as on Linux. Paths are strings in
// UTF-8: SSH.NET has no other kind, so a name that isn't UTF-8 can't be named.
public sealed class Sftp : IDisposable {
    const int Chunk = 32 * 1024, Window = 32;
    readonly ISftpSession session;

    Sftp(ISftpSession session) => this.session = session;

    public static Sftp Open(Connection connection) {
        var client = connection.Client;
        var session = client.ServiceFactory.CreateSftpSession(client.Session, 30_000, Encoding.UTF8, new SftpResponseFactory());
        try {
            session.Connect();
        } catch (Exception e) {
            session.Dispose();
            throw new SftpException(T("The server doesn't speak SFTP") + ": " + e.Message, e);
        }
        return new Sftp(session);
    }

    public string Home => Call(() => session.GetCanonicalPath("."));

    public string Canonical(string path) => Call(() => session.GetCanonicalPath(path));

    public static string Join(string folder, string name) => folder.EndsWith('/') ? folder + name : folder + "/" + name;

    public static string Parent(string path) {
        var trimmed = path.TrimEnd('/');
        var at = trimmed.LastIndexOf('/');
        return at <= 0 ? "/" : trimmed[..at];
    }

    public IReadOnlyList<RemoteEntry> List(string folder) => Call(() => {
        var handle = session.RequestOpenDir(folder);
        var found = new List<RemoteEntry>();
        try {
            for (var batch = session.RequestReadDir(handle); batch != null; batch = session.RequestReadDir(handle))
                foreach (var (name, attributes) in batch) {
                    if (name is "." or "..")
                        continue;
                    found.Add(Entry(name, Join(folder, name), attributes));
                }
        } finally {
            session.RequestClose(handle);
        }
        return (IReadOnlyList<RemoteEntry>)found;
    });

    // Without following a link; null when there is nothing there.
    public RemoteEntry? Stat(string path) {
        try {
            return Entry(path[(path.TrimEnd('/').LastIndexOf('/') + 1)..], path, session.RequestLStat(path));
        } catch (Renci.SshNet.Common.SftpPathNotFoundException) {
            return null;
        } catch (Exception e) when (e is Renci.SshNet.Common.SshException) {
            throw new SftpException(e.Message, e);
        }
    }

    RemoteEntry Entry(string name, string path, SftpFileAttributes a) {
        var toDirectory = false;
        if (a.IsSymbolicLink)
            try { toDirectory = session.RequestStat(path).IsDirectory; } catch (Renci.SshNet.Common.SshException) { }
        return new RemoteEntry(name, path, a.Size, a.LastWriteTimeUtc, a.IsDirectory, a.IsSymbolicLink, toDirectory, a.Permissions);
    }

    public void MakeFolder(string path) => Call(() => session.RequestMkDir(path));

    // Fails when the new name is taken, as SFTP's own rename does.
    public void Rename(string from, string to) => Call(() => {
        if (Stat(to) != null)
            throw new SftpException(T("The name is taken"));
        session.RequestRename(from, to);
    });

    public void Delete(string path) => Call(() => session.RequestRemove(path));
    public void DeleteFolder(string path) => Call(() => session.RequestRmDir(path));

    // Following a link, to what it leads to; null when there is nothing there.
    public SftpFileAttributes? Follow(string path) {
        try {
            return session.RequestStat(path);
        } catch (Renci.SshNet.Common.SftpPathNotFoundException) {
            return null;
        } catch (Exception e) when (e is Renci.SshNet.Common.SshException) {
            throw new SftpException(e.Message, e);
        }
    }

    // Everything under a folder, a folder before what is in it, by its path
    // inside the folder. Links are listed, not followed.
    public List<(string Path, RemoteEntry Entry)> Walk(string top, CancellationToken cancel = default) {
        var found = new List<(string, RemoteEntry)>();
        void Into(string below, int depth) {
            cancel.ThrowIfCancellationRequested();
            if (depth > 100)
                throw new SftpException(T("The folders go too deep"));
            foreach (var entry in List(below.Length == 0 ? top : Join(top, below))) {
                var path = below.Length == 0 ? entry.Name : below + "/" + entry.Name;
                found.Add((path, entry));
                if (entry.IsDirectory)
                    Into(path, depth + 1);
            }
        }
        Into("", 0);
        return found;
    }

    // A folder goes with all that is in it; a link goes alone.
    public void Remove(string path, bool folder, CancellationToken cancel = default) {
        if (path.TrimEnd('/').Length == 0)
            throw new SftpException(T("The server doesn't allow it"));
        if (!folder) {
            Delete(path);
            return;
        }
        var found = Walk(path, cancel);
        // Backwards, so a folder is empty by the time it is its turn.
        for (var i = found.Count - 1; i >= 0; i--) {
            cancel.ThrowIfCancellationRequested();
            var target = Join(path, found[i].Path);
            if (found[i].Entry.IsDirectory)
                DeleteFolder(target);
            else
                Delete(target);
        }
        DeleteFolder(path);
    }

    // A file or a folder with all that is in it, into a path on this computer.
    // Without replace, a target that exists is an error; with it, files are
    // written over and folders merged. Links inside a folder, and names this
    // computer can't have, are left out and counted in skipped.
    public void DownloadTree(string remote, bool folder, string local, bool replace, ref int skipped, Action<FileManager.Tally> progress, CancellationToken cancel = default) {
        long done = 0, total = 0;
        int files = 0, filesTotal = 0;
        var current = "";
        void Tell() => progress(new FileManager.Tally(done, total, files, filesTotal, current));
        if (!folder) {
            var a = Follow(remote);
            // Reading a pipe or a device might never end.
            if (a != null && !a.IsRegularFile)
                throw new SftpException(T("It isn't a file"));
            total = a?.Size ?? 0;
            filesTotal = 1;
            Tell();
            DownloadFile(remote, local, replace, n => { done += n; Tell(); }, cancel);
            files = 1;
            Tell();
            return;
        }
        var found = Walk(remote, cancel);
        bool Fits(string path) => path.Split('/').All(FileManager.Names.FitsWindows);
        foreach (var (path, entry) in found)
            if (entry.IsFile && Fits(path)) {
                total += entry.Size;
                filesTotal++;
            }
        Tell();
        if (!replace && FileManager.LocalFiles.Exists(local))
            throw new SftpException(T("%1 exists already", System.IO.Path.GetFileName(local)));
        Directory.CreateDirectory(local);
        foreach (var (path, entry) in found) {
            cancel.ThrowIfCancellationRequested();
            if (!Fits(path) || entry.IsLink || !(entry.IsDirectory || entry.IsFile) || entry.Permissions != 0 && !IsRegularOrFolder(entry.Permissions)) {
                skipped++;
                continue;
            }
            var target = System.IO.Path.Combine(local, path.Replace('/', '\\'));
            if (entry.IsDirectory) {
                Directory.CreateDirectory(target);
                continue;
            }
            current = path;
            Tell();
            DownloadFile(Join(remote, path), target, replace, n => { done += n; Tell(); }, cancel);
            files++;
            Tell();
        }
    }

    static bool IsRegularOrFolder(uint mode) => (mode & 0xF000) is 0 or 0x8000 or 0x4000;

    // Appears under its name only once it is whole.
    public void DownloadFile(string remote, string local, bool replace, Action<long> added, CancellationToken cancel = default) {
        if (!replace && FileManager.LocalFiles.Exists(local))
            throw new SftpException(T("%1 exists already", System.IO.Path.GetFileName(local)));
        var part = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(local)!, "." + System.IO.Path.GetFileName(local) + "." + Guid.NewGuid().ToString("N")[..8] + ".part");
        try {
            using (var target = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                Download(remote, target, added, cancel);
            File.Move(part, local, replace);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new SftpException(e.Message, e);
        } finally {
            try { File.Delete(part); } catch (Exception) { }
        }
    }

    // A file or a folder from this computer, to a path on the server.
    public void UploadTree(string local, string remote, bool replace, ref int skipped, Action<FileManager.Tally> progress, CancellationToken cancel = default) {
        long done = 0, total = 0;
        int files = 0, filesTotal = 0;
        var current = "";
        void Tell() => progress(new FileManager.Tally(done, total, files, filesTotal, current));
        if (!Directory.Exists(local)) {
            total = new FileInfo(local).Length;
            filesTotal = 1;
            Tell();
            UploadFile(local, remote, replace, n => { done += n; Tell(); }, cancel);
            files = 1;
            Tell();
            return;
        }
        var found = new List<(string Path, bool Folder)>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var info in new DirectoryInfo(local).EnumerateFileSystemInfos("*", options)) {
            if (info.LinkTarget != null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) {
                skipped++;
                continue;
            }
            var path = System.IO.Path.GetRelativePath(local, info.FullName).Replace('\\', '/');
            var isFolder = info is DirectoryInfo;
            found.Add((path, isFolder));
            if (info is FileInfo f) {
                total += f.Length;
                filesTotal++;
            }
        }
        // By path a folder comes before what is in it.
        found.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        Tell();
        void Folder(string path, bool mayExist) {
            var there = Stat(path);
            if (there != null && mayExist && there.IsDirectory)
                return;
            if (there != null)
                throw new SftpException(T("%1 exists already", path));
            MakeFolder(path);
        }
        Folder(remote, replace);
        foreach (var (path, isFolder) in found) {
            cancel.ThrowIfCancellationRequested();
            var target = Join(remote, path);
            if (isFolder) {
                Folder(target, replace);
                continue;
            }
            current = path;
            Tell();
            UploadFile(System.IO.Path.Combine(local, path), target, replace, n => { done += n; Tell(); }, cancel);
            files++;
            Tell();
        }
    }

    // One that is there is written in place, which keeps its owner and rights;
    // a new one that fails halfway is taken away again.
    public void UploadFile(string local, string remote, bool replace, Action<long> added, CancellationToken cancel = default) {
        FileStream source;
        try {
            source = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new SftpException(e.Message, e);
        }
        using (source) {
            var there = Stat(remote) != null;
            if (there && !replace)
                throw new SftpException(T("%1 exists already", System.IO.Path.GetFileName(local)));
            try {
                Upload(source, remote, there, added, cancel);
            } catch when (!there) {
                try { session.RequestRemove(remote); } catch (Exception) { }
                throw;
            }
        }
    }

    // Into an existing file it writes in place, which keeps its owner and rights;
    // a new one is created, never written over unasked.
    public void Upload(Stream source, string path, bool replace, Action<long>? progress = null, CancellationToken cancel = default) => Call(() => {
        var flags = Flags.Write | (replace ? Flags.CreateNewOrOpen | Flags.Truncate : Flags.CreateNew);
        var handle = session.RequestOpen(path, flags);
        try {
            // Many writes in flight, as ssh's sftp keeps them, or every one would
            // wait a round trip. Progress is told here, as each one is confirmed.
            var pending = new Queue<(Task Write, int Size)>();
            void Confirm() {
                var (write, size) = pending.Dequeue();
                write.GetAwaiter().GetResult();
                progress?.Invoke(size);
            }
            ulong offset = 0;
            var buffer = new byte[Chunk];
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0) {
                cancel.ThrowIfCancellationRequested();
                var data = buffer.AsSpan(0, read).ToArray();
                pending.Enqueue((session.RequestWriteAsync(handle, offset, data, 0, data.Length, cancel), data.Length));
                offset += (ulong)read;
                while (pending.Count >= Window)
                    Confirm();
            }
            while (pending.Count > 0)
                Confirm();
        } finally {
            session.RequestClose(handle);
        }
    });

    // With SSH.NET's read-ahead, which keeps many reads in flight.
    public void Download(string path, Stream target, Action<long>? progress = null, CancellationToken cancel = default) => Call(() => {
        using var stream = SftpFileStream.OpenAsync(session, path, FileMode.Open, FileAccess.Read, Chunk * 8, cancel, isDownloadFile: true).GetAwaiter().GetResult();
        var buffer = new byte[Chunk * 8];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) {
            cancel.ThrowIfCancellationRequested();
            target.Write(buffer, 0, read);
            progress?.Invoke(read);
        }
    });

    T Call<T>(Func<T> work) {
        try {
            return work();
        } catch (Renci.SshNet.Common.SshException e) {
            throw new SftpException(e.Message, e);
        }
    }

    void Call(Action work) => Call(() => { work(); return 0; });

    public void Dispose() {
        try { session.Disconnect(); } catch (Exception) { }
        session.Dispose();
    }
}
