using System.Net.Security;
using System.Net.Sockets;
using Molo.Store;

namespace Molo.Tunnels;

// What a tunnel leads to, opened in the browser once it is on.
public static class Browse {
    // Where to reach the port from here; a wildcard isn't an address to go to.
    static string Reach(string address) =>
        address is "" or "*" or "0.0.0.0" or "::" or "127.0.0.1" or "::1" or "localhost" ? "localhost" : address;

    public static string Url(Tunnel tunnel, bool secure) {
        var host = Reach(tunnel.BindAddress);
        if (host.Contains(':'))
            host = "[" + host + "]";
        return (secure ? "https://" : "http://") + host + ":" + tunnel.BindPort;
    }

    // Only whether it speaks TLS matters; the browser judges the certificate.
    public static async Task<bool> IsSecureAsync(Tunnel tunnel) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            using var client = new TcpClient();
            await client.ConnectAsync(Reach(tunnel.BindAddress), tunnel.BindPort, timeout.Token);
            using var tls = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = Reach(tunnel.BindAddress) }, timeout.Token);
            return true;
        } catch (OperationCanceledException) {
            return tunnel.TargetPort % 1000 == 443;
        } catch (Exception) {
            return false;
        }
    }
}
