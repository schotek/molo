using System.Text.Json;
using System.Text.Json.Nodes;
using Molo.Store;

namespace Molo.Backups;

// Reads the decrypted Termius export: termius.json and, for the passwords,
// secrets.json beside it.
public sealed class TermiusImport {
    public HostStore Store { get; } = new();
    // Identity to password. Only ever handed to the keyring.
    public Dictionary<string, string> Passwords { get; } = [];
    // Hosts with no SSH configuration (telnet only), by name.
    public List<string> Skipped { get; } = [];

    static JsonObject ReadObject(string path) {
        try {
            return JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject ?? throw new BackupException(path + ": not a JSON object");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
            throw new BackupException(path + ": " + e.Message);
        }
    }

    // local_id is a number in the export; ids are strings everywhere in Molo.
    static string LocalId(JsonNode? record) =>
        record is JsonObject o && o["local_id"] is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? ((long)v.GetValue<double>()).ToString() : "";

    static Dictionary<string, JsonObject> ByLocalId(JsonNode? records) {
        var found = new Dictionary<string, JsonObject>();
        foreach (var record in Json.Objects(records))
            found[LocalId(record)] = record;
        return found;
    }

    public static TermiusImport Read(string directory) {
        var result = new TermiusImport();
        var data = ReadObject(Path.Combine(directory, "termius.json"));
        var secrets = ReadObject(Path.Combine(directory, "secrets.json"));
        var configs = ByLocalId(data["ssh_configs"]);
        var identities = ByLocalId(data["ssh_identities"]);

        foreach (var record in Json.Objects(data["hosts"])) {
            var host = new Host { Id = LocalId(record), Label = Json.Text(record["label"]).Trim(), Address = Json.Text(record["address"]).Trim() };
            var config = LocalId(record["ssh_config"]);
            if (config.Length == 0 || !configs.TryGetValue(config, out var c)) {
                result.Skipped.Add(host.Name);
                continue;
            }
            host.Port = Json.Int(c["port"], 22);
            var identity = LocalId(c["identity"]);
            if (identities.TryGetValue(identity, out var i)) {
                host.Identity = identity;
                host.Username = Json.Text(i["username"]);
            }
            result.Store.Hosts.Add(host);
        }

        foreach (var (identity, record) in identities) {
            var key = record["password"] is JsonObject p ? Json.Text(p["secret"]) : "";
            var password = Json.Text(secrets[key]);
            if (key.Length > 0 && password.Length == 0)
                throw new BackupException("secrets.json has no password for " + key);
            if (password.Length > 0)
                result.Passwords[identity] = password;
        }

        foreach (var record in Json.Objects(data["pf_rules"])) {
            var remote = Json.Text(record["pf_type"]) == "Remote Rule";
            result.Store.Tunnels.Add(new Tunnel {
                Id = LocalId(record), Label = Json.Text(record["label"]).Trim(), Host = LocalId(record["host"]),
                Remote = remote, Unverified = remote, BindAddress = Json.Text(record["bound_address"]),
                BindPort = Json.Int(record["local_port"]), TargetAddress = Json.Text(record["hostname"]), TargetPort = Json.Int(record["remote_port"]),
            });
        }
        return result;
    }
}
