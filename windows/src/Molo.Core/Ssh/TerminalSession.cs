using Renci.SshNet;
using Renci.SshNet.Common;

namespace Molo.Ssh;

// One shell in one terminal, on the host's shared connection. It starts once
// and ends once; connecting again is a new one, as a new pane is on Linux.
public sealed class TerminalSession : IDisposable {
    readonly SessionPool pool;
    readonly string key;
    readonly ConnectRequest request;
    readonly CancellationTokenSource cancel = new();
    Lease? lease;
    ShellStream? shell;
    int ended;

    public TerminalSession(SessionPool pool, string key, ConnectRequest request) {
        this.pool = pool;
        this.key = key;
        this.request = request;
    }

    // All of them arrive off the UI thread.
    public event Action<ConnectPhase>? Phase;
    public event Action<byte[]>? Output;
    // Says why, when it didn't end the usual way; it says so in the terminal too.
    public event Action<string?>? Ended;

    public bool Running => Volatile.Read(ref ended) == 0;
    // It ended because the server shows another key than before.
    public HostKeyChangedException? KeyChanged { get; private set; }
    public Connection? Connection => lease?.Connection;

    public async Task StartAsync(int columns, int rows) {
        try {
            lease = await pool.AcquireAsync(key, request, new Inline<ConnectPhase>(p => Phase?.Invoke(p)), cancel.Token).ConfigureAwait(false);
            var connection = lease.Connection;
            shell = connection.Client.CreateShellStream("xterm-256color", (uint)Math.Max(1, columns), (uint)Math.Max(1, rows), 0, 0, 64 * 1024);
            shell.DataReceived += (_, e) => Output?.Invoke(e.Data);
            shell.Closed += (_, _) => End(null);
            shell.ErrorOccurred += (_, e) => End(e.Exception.Message);
            connection.Lost += (_, _) => End(Text.Tr.T("The connection ended"));
            if (!Running)
                return;
            Phase?.Invoke(ConnectPhase.Ready);
        } catch (HostKeyChangedException e) {
            KeyChanged = e;
            End(e.Message);
        } catch (OperationCanceledException) {
            End(null);
        } catch (Exception e) when (e is ConnectException or SshException or IOException or System.Net.Sockets.SocketException) {
            End(e.Message);
        }
    }

    public void Write(byte[] data) {
        try {
            if (shell is { } s && Running) {
                s.Write(data, 0, data.Length);
                s.Flush();
            }
        } catch (Exception e) when (e is ObjectDisposedException or SshException or IOException) {
            End(e.Message);
        }
    }

    public void Resize(int columns, int rows) {
        try {
            if (Running)
                shell?.ChangeWindowSize((uint)Math.Max(1, columns), (uint)Math.Max(1, rows), 0, 0);
        } catch (Exception e) when (e is ObjectDisposedException or SshException or InvalidOperationException) { }
    }

    void End(string? why) {
        if (Interlocked.Exchange(ref ended, 1) != 0)
            return;
        if (why != null)
            Output?.Invoke(System.Text.Encoding.UTF8.GetBytes("\r\n\x1b[31m" + why.Replace("\n", "\r\n") + "\x1b[0m\r\n"));
        try { shell?.Dispose(); } catch (Exception) { }
        lease?.Dispose();
        Ended?.Invoke(why);
    }

    public void Dispose() {
        cancel.Cancel();
        if (Interlocked.Exchange(ref ended, 1) != 0)
            return;
        try { shell?.Dispose(); } catch (Exception) { }
        lease?.Dispose();
    }

    // Progress<T> posts to whatever context made it; this one just calls.
    sealed class Inline<T>(Action<T> report) : IProgress<T> {
        public void Report(T value) => report(value);
    }
}
