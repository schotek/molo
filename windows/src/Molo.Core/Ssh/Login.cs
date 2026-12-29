using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Molo.Ssh;

public sealed record Prompt(string Text, bool Echo);

// What only the user can answer while Molo logs in. Each may return null for
// "no answer", and is called off the UI thread.
public interface ILoginPrompts {
    string? Password(string user, string host);
    string? Passphrase(string keyFile);
    // keyboard-interactive: one answer per prompt, or null.
    string[]? Questions(string name, string instruction, IReadOnlyList<Prompt> prompts);
    // A server no known_hosts knows yet. True takes its key on.
    bool NewHostKey(string host, int port, string keyType, string fingerprint);
}

// Nobody to ask, as for a tunnel at login: only what is stored is used.
public sealed class NoPrompts : ILoginPrompts {
    public string? Password(string user, string host) => null;
    public string? Passphrase(string keyFile) => null;
    public string[]? Questions(string name, string instruction, IReadOnlyList<Prompt> prompts) => null;
    public bool NewHostKey(string host, int port, string keyType, string fingerprint) => false;
}

// The stored password goes first, once, as the askpass helper hands it to ssh
// on Linux; after a refusal the user is asked, three times at most, as ssh does.
sealed class StoredPassword(string? stored) {
    string? left = stored;
    public string? Take() => Interlocked.Exchange(ref left, null);
}

sealed partial class PasswordLogin(string user, string host, StoredPassword stored, ILoginPrompts prompts) : AuthenticationMethod(user) {
    public override string Name => "password";

    public override AuthenticationResult Authenticate(Session session) {
        for (var attempt = 0; attempt < 3; attempt++) {
            var password = stored.Take() ?? prompts.Password(Username, host);
            if (password == null)
                return AuthenticationResult.Failure;
            using var inner = new PasswordAuthenticationMethod(Username, password);
            var result = inner.Authenticate(session);
            if (result != AuthenticationResult.Failure)
                return result;
        }
        return AuthenticationResult.Failure;
    }

    // "user@host's password: ", or "(user@host) Password: " through keyboard-interactive.
    [GeneratedRegex(@"^(?:\([^)]*\) ?|[^ ]+'s )?password: ?$", RegexOptions.IgnoreCase)]
    public static partial Regex AsksForPassword();
}

static class KeyboardLogin {
    public static KeyboardInteractiveAuthenticationMethod Create(string user, StoredPassword stored, ILoginPrompts prompts) {
        var method = new KeyboardInteractiveAuthenticationMethod(user);
        method.AuthenticationPrompt += (_, e) => {
            if (e.Prompts.Count == 0)
                return;
            // A server that only wants the password gets the stored one.
            if (e.Prompts.Count == 1 && !e.Prompts[0].IsEchoed && PasswordLogin.AsksForPassword().IsMatch(e.Prompts[0].Request.Trim() + " ")
                && stored.Take() is { } password) {
                e.Prompts[0].Response = password;
                return;
            }
            var answers = prompts.Questions(e.Username, e.Instruction, e.Prompts.Select(p => new Prompt(p.Request, p.IsEchoed)).ToList());
            for (var i = 0; i < e.Prompts.Count; i++)
                e.Prompts[i].Response = answers != null && i < answers.Length ? answers[i] : "";
        };
        return method;
    }
}
