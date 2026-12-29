using Molo.Secrets;

namespace Molo.Tests;

// The real Credential Manager, under a prefix of its own that nothing else uses.
public class KeyringTests {
    [Fact]
    public void StoresLooksUpAndClears() {
        var keyring = new CredentialKeyring("Molo-test/");
        var identity = Guid.NewGuid().ToString();
        try {
            Assert.Null(keyring.Lookup(identity));
            keyring.Store(identity, "Molo: test", "heslo ěščř 🔑");
            Assert.Equal("heslo ěščř 🔑", keyring.Lookup(identity));
            keyring.Store(identity, "Molo: test", "");
            Assert.Equal("", keyring.Lookup(identity));
        } finally {
            keyring.Clear(identity);
        }
        Assert.Null(keyring.Lookup(identity));
        keyring.Clear(identity);
    }
}
