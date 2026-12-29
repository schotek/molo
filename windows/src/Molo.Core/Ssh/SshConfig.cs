using System.Text;

namespace Molo.Ssh;

// What ~/.ssh/config says about one host, after the command line: Molo gives
// the port and the user the way Linux gives them to ssh, as -p and -l.
public sealed class ResolvedHost {
    public string Alias { get; init; } = "";
    public string HostName { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    public List<string> IdentityFiles { get; } = [];
    public List<string> CertificateFiles { get; } = [];
    public bool IdentitiesOnly { get; set; }
    // "none" and empty both mean straight there.
    public List<JumpHost> ProxyJump { get; } = [];
    public string ProxyCommand { get; set; } = "";
    public string HostKeyAlias { get; set; } = "";
    public List<string> UserKnownHostsFiles { get; } = [];
    public string StrictHostKeyChecking { get; set; } = "";
    public int? ConnectTimeout { get; set; }
    public int? ServerAliveInterval { get; set; }
    public List<string> PreferredAuthentications { get; } = [];
    public bool PasswordAuthentication { get; set; } = true;
    public bool PubkeyAuthentication { get; set; } = true;
    public bool KbdInteractiveAuthentication { get; set; } = true;
    public string IdentityAgent { get; set; } = "";
    // What Molo can't do as ssh would, such as Match exec; shown, never hidden.
    public List<string> Unsupported { get; } = [];

    // Where the connection goes, as known_hosts names it.
    public string KeyName => HostKeyAlias.Length > 0 ? HostKeyAlias : HostName;
    public bool Behind => ProxyJump.Count > 0 || ProxyCommand.Length > 0;
}

public sealed record JumpHost(string Host, int? Port, string? User);

public sealed class SshConfig {
    // Condition: the Host or Match line a keyword is under, with its file's.
    sealed record Line(Func<string, bool> Applies, string Keyword, string[] Args, string Where);

    readonly List<Line> lines = [];
    readonly List<string> problems = [];
    readonly string home;
    readonly string sshDirectory;

    SshConfig(string home, string sshDirectory) {
        this.home = home;
        this.sshDirectory = sshDirectory;
    }

    public IReadOnlyList<string> Problems => problems;

    public static SshConfig Load(string? path = null, string? home = null) {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var ssh = Path.Combine(home, ".ssh");
        var config = new SshConfig(home, ssh);
        path ??= Path.Combine(ssh, "config");
        if (File.Exists(path))
            config.Read(path, _ => true, 0);
        return config;
    }

    public static SshConfig Parse(string text, string? home = null) {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var config = new SshConfig(home, Path.Combine(home, ".ssh"));
        config.ReadText(text, "config", _ => true, 0);
        return config;
    }

    void Read(string path, Func<string, bool> outer, int depth) {
        try {
            ReadText(File.ReadAllText(path), path, outer, depth);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            problems.Add($"{path}: {e.Message}");
        }
    }

    void ReadText(string text, string where, Func<string, bool> outer, int depth) {
        var current = outer;
        var number = 0;
        foreach (var raw in text.Split('\n')) {
            number++;
            var words = Split(raw.Trim());
            if (words.Count == 0)
                continue;
            var keyword = words[0].ToLowerInvariant();
            var args = words.Skip(1).ToArray();
            var at = $"{where}:{number}";
            switch (keyword) {
            case "host":
                var patterns = args;
                current = alias => outer(alias) && Pattern.ListMatches(patterns, alias);
                break;
            case "match":
                current = MatchCondition(args, at, outer);
                break;
            case "include":
                if (depth >= 16) {
                    problems.Add($"{at}: Include goes too deep");
                    break;
                }
                foreach (var file in args.SelectMany(Glob).ToList())
                    Read(file, current, depth + 1);
                break;
            default:
                lines.Add(new Line(current, keyword, args, at));
                break;
            }
        }
    }

    // Match all, Match host and Match originalhost; anything else, such as exec,
    // never matches, and says so.
    Func<string, bool> MatchCondition(string[] args, string at, Func<string, bool> outer) {
        var tests = new List<Func<string, bool>>();
        for (var i = 0; i < args.Length; i++) {
            var what = args[i].ToLowerInvariant();
            if (what == "all")
                continue;
            if (what is "host" or "originalhost" && i + 1 < args.Length) {
                var patterns = args[++i].Split(',');
                tests.Add(alias => Pattern.ListMatches(patterns, alias));
                continue;
            }
            problems.Add($"{at}: Match {args[i]} isn't supported, so this block is left out");
            return _ => false;
        }
        return alias => outer(alias) && tests.All(t => t(alias));
    }

    IEnumerable<string> Glob(string pattern) {
        var path = ExpandHome(pattern);
        if (!Path.IsPathRooted(path))
            path = Path.Combine(sshDirectory, path);
        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        if (!Pattern.HasWildcards(name))
            return File.Exists(path) ? [path] : [];
        return Directory.Exists(directory)
            ? Directory.GetFiles(directory).Where(f => Pattern.Matches(name, Path.GetFileName(f))).Order(StringComparer.Ordinal)
            : [];
    }

    string ExpandHome(string path) => path == "~" ? home : path.StartsWith("~/") || path.StartsWith("~\\") ? Path.Combine(home, path[2..]) : path;

    // Words as ssh splits them: spaces, an optional "=" after the keyword, quotes, and # comments.
    static List<string> Split(string line) {
        var words = new List<string>();
        var word = new StringBuilder();
        var quoted = false;
        var any = false;
        for (var i = 0; i < line.Length; i++) {
            var c = line[i];
            if (c == '"') {
                quoted = !quoted;
                any = true;
            } else if (!quoted && c == '#' && word.Length == 0 && !any) {
                break;
            } else if (!quoted && (char.IsWhiteSpace(c) || (c == '=' && words.Count == 0))) {
                if (word.Length > 0 || any) {
                    words.Add(word.ToString());
                    word.Clear();
                    any = false;
                }
            } else {
                word.Append(c);
            }
        }
        if (word.Length > 0 || any)
            words.Add(word.ToString());
        return words;
    }

    // The command line's port and user win over the file, as -p and -l do.
    public ResolvedHost Resolve(string alias, int? port = null, string? user = null) {
        var resolved = new ResolvedHost { Alias = alias };
        var seen = new HashSet<string>();
        bool First(string keyword) => seen.Add(keyword);
        resolved.Unsupported.AddRange(problems);

        foreach (var line in lines) {
            if (!line.Applies(alias) || line.Args.Length == 0)
                continue;
            var arg = line.Args[0];
            switch (line.Keyword) {
            case "hostname" when First("hostname"): resolved.HostName = arg; break;
            case "port" when First("port"): if (int.TryParse(arg, out var p)) resolved.Port = p; break;
            case "user" when First("user"): resolved.User = arg; break;
            case "identityfile": resolved.IdentityFiles.Add(arg); break;
            case "certificatefile": resolved.CertificateFiles.Add(arg); break;
            case "identitiesonly" when First("identitiesonly"): resolved.IdentitiesOnly = Yes(arg); break;
            case "proxyjump" when First("proxyjump") && First("proxycommand"):
                if (!arg.Equals("none", StringComparison.OrdinalIgnoreCase))
                    resolved.ProxyJump.AddRange(arg.Split(',').Select(ParseJump));
                break;
            case "proxycommand" when First("proxycommand") && First("proxyjump"):
                if (!arg.Equals("none", StringComparison.OrdinalIgnoreCase))
                    resolved.ProxyCommand = string.Join(' ', line.Args);
                break;
            case "hostkeyalias" when First("hostkeyalias"): resolved.HostKeyAlias = arg; break;
            case "userknownhostsfile" when First("userknownhostsfile"):
                if (!arg.Equals("none", StringComparison.OrdinalIgnoreCase))
                    resolved.UserKnownHostsFiles.AddRange(line.Args);
                break;
            case "stricthostkeychecking" when First("stricthostkeychecking"): resolved.StrictHostKeyChecking = arg.ToLowerInvariant(); break;
            case "connecttimeout" when First("connecttimeout"): if (int.TryParse(arg, out var t)) resolved.ConnectTimeout = t; break;
            case "serveraliveinterval" when First("serveraliveinterval"): if (int.TryParse(arg, out var s)) resolved.ServerAliveInterval = s; break;
            case "preferredauthentications" when First("preferredauthentications"): resolved.PreferredAuthentications.AddRange(arg.Split(',')); break;
            case "passwordauthentication" when First("passwordauthentication"): resolved.PasswordAuthentication = Yes(arg); break;
            case "pubkeyauthentication" when First("pubkeyauthentication"): resolved.PubkeyAuthentication = Yes(arg); break;
            case "kbdinteractiveauthentication" or "challengeresponseauthentication" when First("kbdinteractiveauthentication"):
                resolved.KbdInteractiveAuthentication = Yes(arg);
                break;
            case "identityagent" when First("identityagent"): resolved.IdentityAgent = arg; break;
            }
        }

        if (resolved.HostName.Length == 0)
            resolved.HostName = alias;
        resolved.HostName = Expand(resolved.HostName, alias, resolved, hostName: alias);
        if (port is { } givenPort)
            resolved.Port = givenPort;
        if (!string.IsNullOrEmpty(user))
            resolved.User = user;
        if (resolved.User.Length == 0)
            resolved.User = Environment.UserName;
        if (resolved.IdentityFiles.Count == 0)
            foreach (var name in new[] { "id_rsa", "id_ecdsa", "id_ecdsa_sk", "id_ed25519", "id_ed25519_sk" })
                resolved.IdentityFiles.Add("~/.ssh/" + name);
        for (var i = 0; i < resolved.IdentityFiles.Count; i++)
            resolved.IdentityFiles[i] = ExpandHome(Expand(resolved.IdentityFiles[i], alias, resolved));
        for (var i = 0; i < resolved.CertificateFiles.Count; i++)
            resolved.CertificateFiles[i] = ExpandHome(Expand(resolved.CertificateFiles[i], alias, resolved));
        for (var i = 0; i < resolved.UserKnownHostsFiles.Count; i++)
            resolved.UserKnownHostsFiles[i] = ExpandHome(Expand(resolved.UserKnownHostsFiles[i], alias, resolved));
        return resolved;
    }

    static bool Yes(string value) => value.Equals("yes", StringComparison.OrdinalIgnoreCase);

    // [user@]host[:port], or ssh://[user@]host[:port].
    public static JumpHost ParseJump(string text) {
        var rest = text.Trim();
        if (rest.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
            rest = rest[6..].TrimEnd('/');
        string? user = null;
        var at = rest.LastIndexOf('@');
        if (at >= 0) {
            user = rest[..at];
            rest = rest[(at + 1)..];
        }
        int? port = null;
        if (rest.StartsWith('[')) {
            var close = rest.IndexOf(']');
            if (close > 0) {
                if (close + 1 < rest.Length && rest[close + 1] == ':' && int.TryParse(rest[(close + 2)..], out var bp))
                    port = bp;
                rest = rest[1..close];
            }
        } else if (rest.Count(c => c == ':') == 1) {
            var colon = rest.IndexOf(':');
            if (int.TryParse(rest[(colon + 1)..], out var p))
                port = p;
            rest = rest[..colon];
        }
        return new JumpHost(rest, port, user);
    }

    // %h, %p, %r, %u, %d, %n and %% as ssh expands them in these keywords.
    string Expand(string text, string alias, ResolvedHost resolved, string? hostName = null) {
        if (!text.Contains('%'))
            return text;
        var result = new StringBuilder();
        for (var i = 0; i < text.Length; i++) {
            if (text[i] != '%' || i + 1 == text.Length) {
                result.Append(text[i]);
                continue;
            }
            var c = text[++i];
            result.Append(c switch {
                '%' => "%",
                'h' => hostName ?? resolved.HostName,
                'p' => resolved.Port.ToString(),
                'r' => resolved.User,
                'u' => Environment.UserName,
                'd' => home,
                'n' => alias,
                _ => "%" + c,
            });
        }
        return result.ToString();
    }
}
