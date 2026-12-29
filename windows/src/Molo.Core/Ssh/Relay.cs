using System.Net;
using System.Net.Sockets;

namespace Molo.Ssh;

// SSH.NET connects to this loopback port; the relay carries the bytes on to the
// server, or to a port forwarded through a jump host, and counts them. That gives
// the traffic of a connection without admin rights, and ProxyJump on top of the
// public API.
//
// The port takes one connection and then closes. Another local process could
// be quicker and take it: it would get a plain TCP connection to the server,
// nothing more, and the host key check stays where it is, so Molo would then
// fail to connect rather than talk to anybody else.
public sealed class Relay : IDisposable {
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    long down, up;
    public int Port { get; }
    public long Down => Interlocked.Read(ref down);
    public long Up => Interlocked.Read(ref up);
    // Why the server couldn't be reached, when it couldn't.
    public Exception? Failure { get; private set; }

    public Relay(Func<Task<Stream>> target) {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Run(target);
    }

    public static Relay Direct(string host, int port) => new(async () => {
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(host, port);
        return tcp.GetStream();
    });

    async Task Run(Func<Task<Stream>> target) {
        TcpClient client;
        try {
            client = await listener.AcceptTcpClientAsync();
        } catch (Exception e) when (e is SocketException or ObjectDisposedException) {
            return;
        }
        using var _client = client;
        listener.Stop();
        client.NoDelay = true;
        await using var near = client.GetStream();
        Stream far;
        try {
            far = await target();
        } catch (Exception e) when (e is SocketException or IOException) {
            Failure = e;
            return;
        }
        await using var _ = far;
        await Task.WhenAny(Pump(near, far, n => Interlocked.Add(ref up, n)), Pump(far, near, n => Interlocked.Add(ref down, n)));
    }

    static async Task Pump(Stream from, Stream to, Action<long> count) {
        var buffer = new byte[64 * 1024];
        try {
            int n;
            while ((n = await from.ReadAsync(buffer)) > 0) {
                await to.WriteAsync(buffer.AsMemory(0, n));
                count(n);
            }
        } catch (IOException) { } catch (ObjectDisposedException) { }
    }

    public void Dispose() => listener.Stop();
}
