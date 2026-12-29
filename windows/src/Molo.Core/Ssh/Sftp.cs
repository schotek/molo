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
