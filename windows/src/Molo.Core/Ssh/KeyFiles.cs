using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;

namespace Molo.Ssh;

// Key files as ssh offers them: what isn't there is left out, and the
// passphrase of an encrypted one is asked only when the server would take it,
// which the public key beside it (.pub) lets Molo find out first.
static class KeyFiles {
    public static IEnumerable<IPrivateKeySource> Sources(IEnumerable<string> files, Func<string, string?> passphrase, List<string> problems) {
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase)) {
            if (!File.Exists(file))
                continue;
            IPrivateKeySource? source = null;
            try {
                source = new PrivateKeyFile(file);
            } catch (SshPassPhraseNullOrEmptyException) {
                source = Lazy(file, passphrase, problems);
            } catch (Exception e) when (e is SshException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
                problems.Add($"{file}: {e.Message}");
            }
            if (source != null)
                yield return source;
        }
    }

    static IPrivateKeySource? Lazy(string file, Func<string, string?> passphrase, List<string> problems) {
        var pub = file + ".pub";
        if (!File.Exists(pub)) {
            // Without the public key, ask now, as ssh would.
            var typed = passphrase(file);
            if (typed == null)
                return null;
            try {
                return new PrivateKeyFile(file, typed);
            } catch (Exception e) when (e is SshException or InvalidOperationException) {
                problems.Add($"{file}: {e.Message}");
                return null;
            }
        }
        var words = File.ReadAllText(pub).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2)
            return null;
        return new LazySource(file, words[0], Convert.FromBase64String(words[1]), passphrase, problems);
    }

    sealed class LazySource : IPrivateKeySource {
        readonly string file;
        readonly Func<string, string?> passphrase;
        readonly List<string> problems;
        PrivateKeyFile? key;
        bool refused;

        public LazySource(string file, string type, byte[] blob, Func<string, string?> passphrase, List<string> problems) {
            this.file = file;
            this.passphrase = passphrase;
            this.problems = problems;
            HostKeyAlgorithms = type == "ssh-rsa"
                ? [new Pending("rsa-sha2-512", blob, this), new Pending("rsa-sha2-256", blob, this)]
                : [new Pending(type, blob, this)];
        }

        public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; }

        byte[] Sign(string name, byte[] data) {
            while (key == null && !refused) {
                var typed = passphrase(file);
                if (typed == null) {
                    refused = true;
                    break;
                }
                try {
                    key = new PrivateKeyFile(file, typed);
                } catch (Exception e) when (e is SshException or InvalidOperationException) {
                    problems.Add($"{file}: {e.Message}");
                }
            }
            var algorithm = key?.HostKeyAlgorithms.FirstOrDefault(a => a.Name == name)
                ?? throw new SshAuthenticationException("No passphrase for " + file);
            return algorithm.Sign(data);
        }

        sealed class Pending(string name, byte[] blob, LazySource owner) : HostAlgorithm(name) {
            public override byte[] Data => blob;
            public override byte[] Sign(byte[] data) => owner.Sign(Name, data);
            public override bool VerifySignature(byte[] data, byte[] signature) => throw new NotSupportedException();
        }
    }
}
