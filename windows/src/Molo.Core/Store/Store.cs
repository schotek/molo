using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Molo.Store;

public sealed class Host {
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "";
    // Names the password in the keyring; several hosts may share one.
    public string Identity { get; set; } = "";
    // Whether AI may use it, through "molo mcp".
    public bool Ai { get; set; }
    // The folder it is sorted into; empty for none. A folder is there as long as a host is in it.
    public string Folder { get; set; } = "";

    // Termius lets a host go without a name.
    public string Name => Label.Length == 0 ? Address : Label;

    public Host Clone() => (Host)MemberwiseClone();
}

public sealed class Tunnel {
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Host { get; set; } = "";
    public bool Remote { get; set; }
    public string BindAddress { get; set; } = "";
    public int BindPort { get; set; }
    public string TargetAddress { get; set; } = "";
    public int TargetPort { get; set; }
    // The direction was guessed from an export and nobody has confirmed it.
    public bool Unverified { get; set; }
    // Whether what it leads to opens in the browser once it is on.
    public bool Browser { get; set; } = true;

    public Tunnel Clone() => (Tunnel)MemberwiseClone();
}

// Everything Molo knows apart from passwords, which live in the keyring. The
// file is hosts.json, the same as on Linux and the Mac.
public sealed class HostStore {
    public List<Host> Hosts { get; set; } = [];
    public List<Tunnel> Tunnels { get; set; } = [];

    public Host? Host(string id) => Hosts.Find(h => h.Id == id);

    public static string FileIn(string directory) => Path.Combine(directory, "hosts.json");

    // A missing file is an empty store; a damaged one is an error, so it is
    // never mistaken for "no hosts" and written over.
    public static HostStore Load(string directory) {
        var path = FileIn(directory);
        if (!File.Exists(path))
            return new HostStore();
        JsonNode? root;
        try {
            root = JsonNode.Parse(File.ReadAllBytes(path));
        } catch (JsonException e) {
            throw new StoreException($"{path}: {e.Message}", e);
        }
        if (root is not JsonObject json)
            throw new StoreException($"{path}: not a JSON object");
        return FromJson(json);
    }

    public void Save(string directory) {
        Directory.CreateDirectory(directory);
        Files.WriteAtomically(FileIn(directory), Encoding.UTF8.GetBytes(ToJson().ToJsonString(Json.Indented)));
    }

    // A folder's name on one line, without what can't be seen.
    public static string FolderName(string typed) {
        var simple = string.Join(' ', typed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var visible = new StringBuilder(simple.Length);
        foreach (var c in simple) {
            var category = char.GetUnicodeCategory(c);
            if (category != UnicodeCategory.Control && category != UnicodeCategory.Format)
                visible.Append(c);
        }
        var name = visible.ToString();
        return (name.Length > 100 ? name[..100] : name).Trim();
    }

    public static HostStore FromJson(JsonObject json) {
        var store = new HostStore();
        foreach (var o in Json.Objects(json["hosts"]))
            store.Hosts.Add(new Host {
                Id = Json.Text(o["id"]), Label = Json.Text(o["label"]), Address = Json.Text(o["address"]),
                Port = Json.Int(o["port"], 22), Username = Json.Text(o["username"]), Identity = Json.Text(o["identity"]),
                Ai = Json.Bool(o["ai"]), Folder = FolderName(Json.Text(o["folder"])),
            });
        foreach (var o in Json.Objects(json["tunnels"]))
            store.Tunnels.Add(new Tunnel {
                Id = Json.Text(o["id"]), Label = Json.Text(o["label"]), Host = Json.Text(o["host"]), Remote = Json.Bool(o["remote"]),
                BindAddress = Json.Text(o["bindAddress"]), BindPort = Json.Int(o["bindPort"]),
                TargetAddress = Json.Text(o["targetAddress"]), TargetPort = Json.Int(o["targetPort"]),
                Unverified = Json.Bool(o["unverified"]), Browser = Json.Bool(o["browser"], true),
            });
        return store;
    }

    public JsonObject ToJson() {
        var hosts = new JsonArray();
        foreach (var h in Hosts)
            hosts.Add(new JsonObject {
                ["id"] = h.Id, ["label"] = h.Label, ["address"] = h.Address, ["port"] = h.Port,
                ["username"] = h.Username, ["identity"] = h.Identity, ["ai"] = h.Ai, ["folder"] = h.Folder,
            });
        var tunnels = new JsonArray();
        foreach (var t in Tunnels)
            tunnels.Add(new JsonObject {
                ["id"] = t.Id, ["label"] = t.Label, ["host"] = t.Host, ["remote"] = t.Remote,
                ["bindAddress"] = t.BindAddress, ["bindPort"] = t.BindPort,
                ["targetAddress"] = t.TargetAddress, ["targetPort"] = t.TargetPort,
                ["unverified"] = t.Unverified, ["browser"] = t.Browser,
            });
        return new JsonObject { ["version"] = 1, ["hosts"] = hosts, ["tunnels"] = tunnels };
    }
}

public sealed class StoreException(string message, Exception? inner = null) : Exception(message, inner);
