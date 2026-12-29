using System.Globalization;
using System.Text.RegularExpressions;
using static Molo.Text.Tr;

namespace Molo.Store;

public sealed record TunnelFields(string Id, string Label, string Host, bool Remote, string BindAddress, string BindPort, string TargetAddress, string TargetPort, bool Browser);

public sealed partial class HostBook {
    // One to fill in: a new one opens on this computer and leads to the server itself.
    public Tunnel TunnelOrNew(string id) =>
        Store.Tunnels.FirstOrDefault(t => t.Id == id)?.Clone() ?? new Tunnel { BindAddress = "127.0.0.1", TargetAddress = "localhost" };

    // ssh took a tunnel apart at the colons, so only an address may have them.
    [GeneratedRegex("^[A-Za-z0-9._:*-]+$")]
    private static partial Regex TunnelAddress();

    static int Port(string text) => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : 0;

    public string? TunnelProblem(TunnelFields fields) {
        if (Store.Host(fields.Host) == null)
            return T("Pick the host the tunnel goes through");
        if (!TunnelAddress().IsMatch(fields.BindAddress.Trim()) || !TunnelAddress().IsMatch(fields.TargetAddress.Trim()))
            return T("Enter an address without spaces");
        if (Port(fields.BindPort) is < 1 or > 65535 || Port(fields.TargetPort) is < 1 or > 65535)
            return T("The port is a number from 1 to 65535");
        return null;
    }

    // Saving one settles which way it goes.
    public string SaveTunnel(TunnelFields fields) {
        if (TunnelProblem(fields) is { } problem)
            throw new StoreException(problem);
        var id = fields.Id.Length == 0 ? Guid.NewGuid().ToString() : fields.Id;
        var store = Fresh();
        var tunnel = store.Tunnels.FirstOrDefault(t => t.Id == id);
        if (tunnel == null) {
            if (fields.Id.Length > 0)
                throw new StoreException(T("The tunnel no longer exists"));
            store.Tunnels.Add(tunnel = new Tunnel { Id = id });
        }
        tunnel.Label = fields.Label.Trim();
        tunnel.Host = fields.Host;
        tunnel.Remote = fields.Remote;
        tunnel.Browser = fields.Browser;
        tunnel.BindAddress = fields.BindAddress.Trim();
        tunnel.BindPort = Port(fields.BindPort);
        tunnel.TargetAddress = fields.TargetAddress.Trim();
        tunnel.TargetPort = Port(fields.TargetPort);
        tunnel.Unverified = false;
        Save(store, "The tunnel can't be saved: %1");
        return id;
    }

    public void RemoveTunnel(string id) {
        var store = Fresh();
        if (store.Tunnels.RemoveAll(t => t.Id == id) > 0)
            Save(store, "The tunnel can't be saved: %1");
    }
}
