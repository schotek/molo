using System.Security.Cryptography;
using System.Text;

namespace Molo.Ssh;

public enum HostKeyVerdict {
    // A line has this very key for the server.
    Known,
    // No line speaks of the server, or none with a key of this kind.
    Unknown,
    // A line has another key of this kind: the server changed, or isn't the server.
    Changed,
    // The key is marked @revoked.
    Revoked,
}

public sealed record KnownKey(string File, int Line, string KeyType, byte[] Key) {
    public string Fingerprint => KnownHosts.Fingerprint(Key);
}

// known_hosts as OpenSSH reads it: several files, names and patterns, hashed
// names, [host]:port for another port, and @revoked. Molo writes only to the
// first file, its own; the user's is read but never written.
public sealed class KnownHosts {
    sealed record Entry(string File, int Line, string Marker, string[] Names, string KeyType, byte[] Key);

    readonly List<Entry> entries = [];
    public IReadOnlyList<string> Files { get; }

    KnownHosts(IReadOnlyList<string> files) => Files = files;

    public static KnownHosts Load(params string[] files) {
        var known = new KnownHosts(files);
        foreach (var file in files) {
            if (!File.Exists(file))
                continue;
            var number = 0;
            foreach (var raw in File.ReadLines(file)) {
                number++;
                if (Parse(raw) is var (marker, names, type, key))
                    known.entries.Add(new Entry(file, number, marker, names, type, key));
            }
        }
        return known;
    }

    static (string, string[], string, byte[])? Parse(string raw) {
        var words = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words[0].StartsWith('#'))
            return null;
        var at = 0;
        var marker = "";
        if (words[0].StartsWith('@')) {
            marker = words[0];
            at = 1;
        }
        if (words.Length < at + 3)
            return null;
        try {
            return (marker, words[at].Split(','), words[at + 1], Convert.FromBase64String(words[at + 2]));
        } catch (FormatException) {
            return null;
        }
    }

    // How a server is named in known_hosts: by itself on port 22, in brackets with any other.
    public static string NameOf(string host, int port) => port == 22 ? host : $"[{host}]:{port}";

    public static string Fingerprint(byte[] key) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=');

    // The kind of key a type names, so rsa-sha2-512 finds a line written as ssh-rsa.
    static string Kind(string type) => type switch {
        "rsa-sha2-256" or "rsa-sha2-512" => "ssh-rsa",
        _ => type,
    };

    public HostKeyVerdict Check(string host, int port, string keyType, byte[] key, out IReadOnlyList<KnownKey> others) {
        var name = NameOf(host, port);
        var kind = Kind(keyType);
        var found = new List<KnownKey>();
        var verdict = HostKeyVerdict.Unknown;
        foreach (var e in entries) {
            if (e.Marker == "@revoked") {
                if (e.Key.AsSpan().SequenceEqual(key))
                    return Done(HostKeyVerdict.Revoked, out others, []);
                continue;
            }
            // Certificate authorities need certificates, which Molo doesn't take yet.
            if (e.Marker.Length > 0 || !Matches(e.Names, name))
                continue;
            if (Kind(e.KeyType) != kind)
                continue;
            if (e.Key.AsSpan().SequenceEqual(key))
                verdict = HostKeyVerdict.Known;
            else
                found.Add(new KnownKey(e.File, e.Line, e.KeyType, e.Key));
        }
        // As in OpenSSH, a line with this key is enough, whatever other lines say.
        if (verdict != HostKeyVerdict.Known && found.Count > 0)
            verdict = HostKeyVerdict.Changed;
        return Done(verdict, out others, found);
    }

    static HostKeyVerdict Done(HostKeyVerdict verdict, out IReadOnlyList<KnownKey> others, List<KnownKey> found) {
        others = found;
        return verdict;
    }

    // A name list matches when a pattern does and no negated one does.
    static bool Matches(string[] names, string name) {
        var matched = false;
        foreach (var pattern in names) {
            if (pattern.StartsWith("|1|")) {
                matched |= Hashed(pattern, name);
                continue;
            }
            var negated = pattern.StartsWith('!');
            if (Pattern.Matches(negated ? pattern[1..] : pattern, name)) {
                if (negated)
                    return false;
                matched = true;
            }
        }
        return matched;
    }

    // |1|salt|hash, the hash being HMAC-SHA1 of the name with the salt as its key.
    static bool Hashed(string entry, string name) {
        var parts = entry.Split('|');
        if (parts.Length != 4)
            return false;
        try {
            var salt = Convert.FromBase64String(parts[2]);
            var hash = Convert.FromBase64String(parts[3]);
            return CryptographicOperations.FixedTimeEquals(HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(name)), hash);
        } catch (FormatException) {
            return false;
        }
    }

    // Takes on a server's key in the first file, Molo's own. Lines there that
    // name the server with a key of this kind go, so the new one is the only one;
    // lines in other files are never touched.
    public void Trust(string host, int port, string keyType, byte[] key) {
        // Two connections to a new server at once would each write the file
        // without the other's line.
        lock (Writing)
            TrustNow(host, port, keyType, key);
    }

    static readonly object Writing = new();

    void TrustNow(string host, int port, string keyType, byte[] key) {
        var file = Files[0];
        var name = NameOf(host, port);
        var kind = Kind(keyType);
        var kept = new StringBuilder();
        if (File.Exists(file))
            foreach (var raw in File.ReadLines(file)) {
                if (Parse(raw) is var (marker, names, type, _) && marker.Length == 0 && Kind(type) == kind && Matches(names, name)
                    && names.All(n => n.StartsWith("|1|") || !Pattern.HasWildcards(n)))
                    continue;
                kept.Append(raw).Append('\n');
            }
        kept.Append(name).Append(' ').Append(keyType is "rsa-sha2-256" or "rsa-sha2-512" ? "ssh-rsa" : keyType).Append(' ').Append(Convert.ToBase64String(key)).Append('\n');
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        Store.Files.WriteAtomically(file, Encoding.UTF8.GetBytes(kept.ToString()));
        entries.RemoveAll(e => e.File == file && e.Marker.Length == 0 && Kind(e.KeyType) == kind && Matches(e.Names, name));
        entries.Add(new Entry(file, 0, "", [name], keyType, key));
    }
}

// The * and ? of ssh's patterns.
static class Pattern {
    public static bool HasWildcards(string pattern) => pattern.IndexOfAny(['*', '?']) >= 0;

    public static bool Matches(string pattern, string text) {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length) {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToLowerInvariant(pattern[p]) == char.ToLowerInvariant(text[t]))) {
                p++;
                t++;
            } else if (p < pattern.Length && pattern[p] == '*') {
                star = p++;
                mark = t;
            } else if (star >= 0) {
                p = star + 1;
                t = ++mark;
            } else {
                return false;
            }
        }
        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }

    // A comma or space separated list where !negation wins.
    public static bool ListMatches(IEnumerable<string> patterns, string text) {
        var matched = false;
        foreach (var raw in patterns) {
            var negated = raw.StartsWith('!');
            if (Matches(negated ? raw[1..] : raw, text)) {
                if (negated)
                    return false;
                matched = true;
            }
        }
        return matched;
    }
}
