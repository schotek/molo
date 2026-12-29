using Molo.Secrets;

namespace Molo.Tests;

// The servers the integration tests use, from the environment; a test whose
// server isn't given is skipped, never passed.
//   MOLO_TEST_SSH    host:port:user:<folder with client_ed25519, client_enc ("molo pass")>
//                    Logins and host keys only, no channels: Windows' sshd run
//                    as a user opens a console window for each, SFTP's too.
//   MOLO_TEST_LINUX  host:port:user, the password in Credential Manager as
//                    generic credential "Molo-test/linux".
static class Servers {
    public sealed record Local(string Host, int Port, string User, string Keys) {
        public string Key(string name) => Path.Combine(Keys, name);
    }
    public sealed record Linux(string Host, int Port, string User);

    public static Local LocalSsh() {
        var v = Environment.GetEnvironmentVariable("MOLO_TEST_SSH");
        Skip.If(string.IsNullOrEmpty(v), "MOLO_TEST_SSH isn't set");
        var p = v!.Split(':', 4);
        return new Local(p[0], int.Parse(p[1]), p[2], p[3]);
    }

    public static Linux LinuxSsh() {
        var v = Environment.GetEnvironmentVariable("MOLO_TEST_LINUX");
        Skip.If(string.IsNullOrEmpty(v), "MOLO_TEST_LINUX isn't set");
        var p = v!.Split(':', 3);
        Skip.If(new CredentialKeyring("Molo-test/").Lookup("linux") == null, "No Molo-test/linux credential");
        return new Linux(p[0], int.Parse(p[1]), p[2]);
    }
}
