using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Molo.Secrets;
using Molo.Store;

namespace Molo.Backups;

public enum UnpackResult { Opened, Locked }

public sealed class MergeOutcome {
    public int Added, Replaced, Kept;
    // Hosts and tunnels that make no sense, such as one with no address.
    public int Skipped;
    public List<string> ReplacedTunnels { get; } = [];
}

public sealed class BackupException(string message) : Exception(message);

// Molo's own export: hosts, tunnels, their passwords and the keys of known
// servers in one JSON file, as it is or encrypted with a password. Version 1,
// the same on Linux, the Mac and Windows.
public sealed partial class Backup {
    const string Format = "molo-export";
    const int Version = 1, SaltSize = 16, NonceSize = 12, TagSize = 16, KeySize = 32;
    public const long Largest = 16 * 1024 * 1024;

    public HostStore Store { get; set; } = new();
    // Identity to password.
    public Dictionary<string, string> Passwords { get; set; } = [];
    public string KnownHosts { get; set; } = "";

    // Everything there is in the directory and the keyring.
    public static Backup Collect(string directory, IKeyring keyring) {
        var backup = new Backup();
        try {
            backup.Store = HostStore.Load(directory);
        } catch (StoreException e) {
            throw new BackupException("The hosts can't be read: " + e.Message);
        }
        foreach (var host in backup.Store.Hosts) {
            if (host.Identity.Length == 0 || backup.Passwords.ContainsKey(host.Identity))
                continue;
            string? password;
            try {
                password = keyring.Lookup(host.Identity);
            } catch (KeyringException e) {
                throw new BackupException("The keyring didn't hand out the passwords: " + e.Message);
            }
            if (!string.IsNullOrEmpty(password))
                backup.Passwords[host.Identity] = password;
        }
        var known = Path.Combine(directory, "known_hosts");
        if (File.Exists(known))
            backup.KnownHosts = File.ReadAllText(known, Encoding.UTF8);
        return backup;
    }

    // scrypt with N = 2^17, r = 8, p = 1: 128 MiB and most of a second for every
    // guess. The numbers belong to version 1, so a file can't ask for more.
    static byte[] DeriveKey(string password, byte[] salt) =>
        Scrypt.Derive(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), salt, 1 << 17, 8, 1, KeySize);

    JsonObject Contents() {
        var json = Store.ToJson();
        var secrets = new JsonObject();
        foreach (var (identity, password) in Passwords)
            secrets[identity] = password;
        json["format"] = Format;
        json["version"] = Version;
        json["passwords"] = secrets;
        json["knownHosts"] = KnownHosts;
        return json;
    }

    // The file, in the open when the password is empty.
    public byte[] Pack(string password) {
        var json = Contents();
        if (password.Length == 0)
            return Encoding.UTF8.GetBytes(json.ToJsonString(Json.Indented));
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var plain = Encoding.UTF8.GetBytes(json.ToJsonString(Json.Compact));
        var sealedData = new byte[plain.Length + TagSize];
        using (var aes = new AesGcm(DeriveKey(password, salt), TagSize))
            aes.Encrypt(nonce, plain, sealedData.AsSpan(0, plain.Length), sealedData.AsSpan(plain.Length));
        CryptographicOperations.ZeroMemory(plain);
        var outer = new JsonObject {
            ["format"] = Format, ["version"] = Version, ["encryption"] = "scrypt+aes-256-gcm",
            ["salt"] = Convert.ToBase64String(salt), ["nonce"] = Convert.ToBase64String(nonce), ["data"] = Convert.ToBase64String(sealedData),
        };
        return Encoding.UTF8.GetBytes(outer.ToJsonString(Json.Indented));
    }

    public static bool IsEncrypted(byte[] contents) =>
        Parse(contents) is JsonObject json && json.ContainsKey("encryption");

    // Locked when the contents are encrypted and the password isn't the one.
    public static UnpackResult Unpack(byte[] contents, string password, out Backup backup) {
        backup = new Backup();
        if (Parse(contents) is not JsonObject json || Json.Text(json["format"]) != Format)
            throw new BackupException("This isn't a Molo export");
        if (Json.Int(json["version"]) != Version)
            throw new BackupException("The export is from a newer Molo");
        if (json.ContainsKey("encryption")) {
            if (password.Length == 0)
                return UnpackResult.Locked;
            byte[] salt, nonce, data;
            try {
                salt = Convert.FromBase64String(Json.Text(json["salt"]));
                nonce = Convert.FromBase64String(Json.Text(json["nonce"]));
                data = Convert.FromBase64String(Json.Text(json["data"]));
            } catch (FormatException) {
                throw new BackupException("The export is damaged");
            }
            if (salt.Length != SaltSize || nonce.Length != NonceSize || data.Length < TagSize)
                throw new BackupException("The export is damaged");
            var plain = new byte[data.Length - TagSize];
            try {
                using var aes = new AesGcm(DeriveKey(password, salt), TagSize);
                aes.Decrypt(nonce, data.AsSpan(0, plain.Length), data.AsSpan(plain.Length), plain);
            } catch (AuthenticationTagMismatchException) {
                return UnpackResult.Locked;
            }
            json = Parse(plain) as JsonObject ?? throw new BackupException("The export is damaged");
        }
        if (json["hosts"] is not JsonArray)
            throw new BackupException("The export is damaged");
        backup.Store = HostStore.FromJson(json);
        if (json["passwords"] is JsonObject secrets)
            foreach (var (identity, value) in secrets) {
                var secret = Json.Text(value);
                // ssh reads a password up to the end of the line, and so does every Molo.
                if (identity.Length > 0 && secret.Length > 0 && !secret.Contains('\n') && !secret.Contains('\r'))
                    backup.Passwords[identity] = secret;
            }
        backup.KnownHosts = Json.Text(json["knownHosts"]);
        return UnpackResult.Opened;
    }

    static JsonNode? Parse(byte[] contents) {
        try {
            return JsonNode.Parse(contents);
        } catch (JsonException) {
            return null;
        }
    }

    // The file is for its owner alone, encrypted or not.
    public static void Write(string path, byte[] contents) {
        try {
            Files.WriteAtomically(path, contents, ownerOnly: true);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new BackupException("The export can't be saved: " + e.Message);
        }
    }

    public static byte[] Read(string path) {
        try {
            using var stream = File.OpenRead(path);
            if (stream.Length > Largest)
                throw new BackupException("This isn't a Molo export");
            var contents = new byte[stream.Length];
            stream.ReadExactly(contents);
            return contents;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new BackupException("The file can't be read: " + e.Message);
        }
    }

    // How many of the hosts and tunnels the store has already.
    public int KnownTo(HostStore there) =>
        Store.Hosts.Count(h => there.Hosts.Any(o => o.Id == h.Id)) + Store.Tunnels.Count(t => there.Tunnels.Any(o => o.Id == t.Id));

    static bool Printable(string text) => text.All(c => !char.IsWhiteSpace(c) && !char.IsControl(c));
    static bool ValidPort(int port) => port is > 0 and < 65536;

    static bool Usable(Host host) =>
        Ids.IsValid(host.Id) && host.Address.Length > 0 && Printable(host.Address) && Printable(host.Username) && ValidPort(host.Port);

    // ssh takes a tunnel apart at the colons.
    [GeneratedRegex(@"\A[A-Za-z0-9._:*-]*\z")]
    private static partial Regex TunnelAddress();

    static bool Usable(Tunnel t) =>
        Ids.IsValid(t.Id) && TunnelAddress().IsMatch(t.BindAddress) && t.TargetAddress.Length > 0 && TunnelAddress().IsMatch(t.TargetAddress)
        && ValidPort(t.BindPort) && ValidPort(t.TargetPort);

    // Adds what isn't there yet. What is there stays as it is, or is replaced
    // when asked to; nothing is ever removed.
    public MergeOutcome MergeInto(string directory, IKeyring keyring, bool replace) {
        var outcome = new MergeOutcome();
        HostStore there;
        try {
            there = HostStore.Load(directory);
        } catch (StoreException e) {
            throw new BackupException("The hosts can't be read: " + e.Message);
        }

        var incoming = new List<Host>();
        var coming = new HashSet<string>();
        foreach (var host in Store.Hosts) {
            if (!Usable(host) || coming.Contains(host.Id))
                outcome.Skipped++;
            else if (there.Host(host.Id) != null && !replace)
                outcome.Kept++;
            else {
                coming.Add(host.Id);
                incoming.Add(host.Clone());
            }
        }
        var before = there.Hosts.Select(h => h.Identity).ToHashSet();

        var settled = new Dictionary<string, string>();
        var added = new List<string>();
        void Undo() {
            foreach (var identity in added)
                try { keyring.Clear(identity); } catch (KeyringException) { }
        }
        try {
            foreach (var host in incoming) {
                // A file doesn't let AI in; that is ticked here.
                var mine = there.Host(host.Id);
                host.Ai = mine != null && mine.Ai && mine.Address == host.Address;
                // One from before there were folders doesn't take it out of its own.
                if (host.Folder.Length == 0 && mine != null)
                    host.Folder = mine.Folder;
                var given = host.Identity;
                if (!Passwords.TryGetValue(given, out var password)) {
                    // Never the name of a password without the password: the host would
                    // send what is stored here under that name to its own address.
                    host.Identity = mine != null && mine.Address == host.Address && mine.Port == host.Port ? mine.Identity : "";
                    continue;
                }
                if (!settled.TryGetValue(given, out var identity)) {
                    identity = given;
                    var stored = false;
                    // One in use is never written over: another host may log in with it,
                    // and it has to be there still if this comes to nothing.
                    if (before.Contains(given)) {
                        stored = keyring.Lookup(given) == password;
                        if (!stored)
                            identity = Ids.New();
                    }
                    if (!stored) {
                        keyring.Store(identity, "Molo: " + host.Name, password);
                        added.Add(identity);
                    }
                    settled[given] = identity;
                }
                host.Identity = identity;
            }
        } catch (KeyringException e) {
            Undo();
            throw new BackupException("The keyring didn't take the passwords: " + e.Message);
        }

        foreach (var host in incoming) {
            var at = there.Hosts.FindIndex(h => h.Id == host.Id);
            if (at >= 0) {
                there.Hosts[at] = host;
                outcome.Replaced++;
            } else {
                there.Hosts.Add(host);
                outcome.Added++;
            }
        }
        var seen = new HashSet<string>();
        foreach (var tunnel in Store.Tunnels) {
            var at = there.Tunnels.FindIndex(t => t.Id == tunnel.Id);
            if (!Usable(tunnel) || there.Host(tunnel.Host) == null || !seen.Add(tunnel.Id)) {
                outcome.Skipped++;
            } else if (at < 0) {
                there.Tunnels.Add(tunnel.Clone());
                outcome.Added++;
            } else if (replace) {
                there.Tunnels[at] = tunnel.Clone();
                outcome.Replaced++;
                outcome.ReplacedTunnels.Add(tunnel.Id);
            } else {
                outcome.Kept++;
            }
        }

        try {
            Directory.CreateDirectory(directory);
            AddKnownHosts(Path.Combine(directory, "known_hosts"), KnownHosts);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Undo();
            throw new BackupException("The keys of known servers can't be saved: " + e.Message);
        }
        try {
            there.Save(directory);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Undo();
            throw new BackupException("The hosts can't be saved: " + e.Message);
        }
        // Passwords nobody uses any more.
        foreach (var host in there.Hosts)
            before.Remove(host.Identity);
        foreach (var identity in before)
            if (identity.Length > 0)
                try { keyring.Clear(identity); } catch (KeyringException) { }
        return outcome;
    }

    [GeneratedRegex("[*?!@#]")]
    private static partial Regex Many();

    // Adds the servers the file there doesn't know. One it knows keeps its key, or
    // a file from elsewhere could vouch for another; for the same reason lines that
    // speak for many servers at once are left out.
    static void AddKnownHosts(string path, string lines) {
        var there = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
        var known = new HashSet<string>();
        foreach (var line in there.Split('\n'))
            foreach (var name in Simplified(line).Split(' ')[0].Split(','))
                known.Add(name);
        var addedLines = new StringBuilder();
        foreach (var line in lines.Split('\n')) {
            var clean = Simplified(line);
            var names = clean.Split(' ')[0];
            if (names.Length == 0 || Many().IsMatch(names) || names.Split(',').Any(known.Contains))
                continue;
            addedLines.Append(clean).Append('\n');
        }
        if (addedLines.Length == 0)
            return;
        if (there.Length > 0 && !there.EndsWith('\n'))
            addedLines.Insert(0, '\n');
        using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        file.Write(Encoding.UTF8.GetBytes(addedLines.ToString()));
    }

    static string Simplified(string line) => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
