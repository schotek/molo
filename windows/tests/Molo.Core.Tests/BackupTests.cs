using System.Text;
using Molo.Backups;
using Molo.Secrets;
using Molo.Store;

namespace Molo.Tests;

public class BackupTests {
    static Backup Sample() {
        var backup = new Backup();
        backup.Store.Hosts.Add(new Host { Id = "h1", Label = "One", Address = "one.example", Username = "u", Identity = "shared", Ai = true });
        backup.Store.Hosts.Add(new Host { Id = "h2", Label = "Two", Address = "two.example", Identity = "shared" });
        backup.Store.Tunnels.Add(new Tunnel { Id = "t1", Host = "h1", BindAddress = "127.0.0.1", BindPort = 8080, TargetAddress = "localhost", TargetPort = 80 });
        backup.Passwords["shared"] = "pass";
        backup.KnownHosts = "one.example ssh-ed25519 AAAA\n";
        return backup;
    }

    [Fact]
    public void PlainRoundTrip() {
        var packed = Sample().Pack("");
        Assert.False(Backup.IsEncrypted(packed));
        Assert.Equal(UnpackResult.Opened, Backup.Unpack(packed, "", out var back));
        Assert.Equal(2, back.Store.Hosts.Count);
        Assert.Equal("pass", back.Passwords["shared"]);
        Assert.Equal("one.example ssh-ed25519 AAAA\n", back.KnownHosts);
    }

    [Fact]
    public void EncryptedRoundTripAndWrongPassword() {
        var packed = Sample().Pack("tajné");
        Assert.True(Backup.IsEncrypted(packed));
        Assert.DoesNotContain("one.example", Encoding.UTF8.GetString(packed));
        Assert.Equal(UnpackResult.Locked, Backup.Unpack(packed, "", out _));
        Assert.Equal(UnpackResult.Locked, Backup.Unpack(packed, "wrong", out _));
        Assert.Equal(UnpackResult.Opened, Backup.Unpack(packed, "tajné", out var back));
        Assert.Equal("one.example", back.Store.Hosts[0].Address);
    }

    // Written by Node's OpenSSL, as Linux writes it; the password typed in
    // decomposed form still opens it, because both sides take it as NFC.
    [Fact]
    public void OpensAnExportFromLinux() {
        var contents = File.ReadAllBytes(Fixture.Path("encrypted.molo"));
        var decomposed = "Žluťoučký kůň".Normalize(NormalizationForm.FormD);
        Assert.Equal(UnpackResult.Opened, Backup.Unpack(contents, decomposed, out var backup));
        Assert.Equal(3, backup.Store.Hosts.Count);
        Assert.Equal(2222, backup.Store.Hosts[0].Port);
        Assert.Equal("Prod", backup.Store.Hosts[0].Folder);
        Assert.Equal("heslo s mezerou a ěščř", backup.Passwords["shared"]);
        Assert.False(backup.Store.Tunnels[0].Browser);
        Assert.StartsWith("web.example.com ssh-ed25519", backup.KnownHosts);
    }

    [Fact]
    public void PlainExportFromLinuxDropsPasswordsThatSpanLines() {
        Assert.Equal(UnpackResult.Opened, Backup.Unpack(File.ReadAllBytes(Fixture.Path("plain.molo")), "", out var backup));
        Assert.Equal("Home lab", backup.Store.Hosts[0].Folder);
        Assert.True(backup.Passwords.ContainsKey("id-1"));
        Assert.False(backup.Passwords.ContainsKey("two-lines"));
    }

    [Fact]
    public void RefusesWhatIsntAnExport() {
        Assert.Throws<BackupException>(() => Backup.Unpack("{}"u8.ToArray(), "", out _));
        Assert.Throws<BackupException>(() => Backup.Unpack("""{"format":"molo-export","version":2,"hosts":[]}"""u8.ToArray(), "", out _));
        Assert.Throws<BackupException>(() => Backup.Unpack("not json"u8.ToArray(), "", out _));
    }

    [Fact]
    public void WrittenFileIsTheOwnersAlone() {
        using var dir = new TempDir();
        var path = dir.File("a.molo");
        Backup.Write(path, Sample().Pack(""));
        var security = new FileInfo(path).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);
        Assert.Single(security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)));
    }

    [Fact]
    public void MergeAddsSkipsAndKeeps() {
        using var dir = new TempDir();
        var keyring = new MemoryKeyring();
        Backup.Unpack(File.ReadAllBytes(Fixture.Path("plain.molo")), "", out var backup);
        var first = backup.MergeInto(dir.Path, keyring, replace: false);
        Assert.Equal(2, first.Added);       // the host and its tunnel
        Assert.Equal(3, first.Skipped);     // a spaced address, a bad id, a tunnel to nobody
        var store = HostStore.Load(dir.Path);
        Assert.False(store.Hosts[0].Ai);    // a file never lets AI in
        Assert.Equal("secret", keyring.Lookup(store.Hosts[0].Identity));

        var again = backup.MergeInto(dir.Path, keyring, replace: false);
        Assert.Equal(2, again.Kept);
        Assert.Equal(0, again.Added);
    }

    [Fact]
    public void MergeKeepsTicksAndFoldersOfWhatItReplaces() {
        using var dir = new TempDir();
        var keyring = new MemoryKeyring();
        var mine = new HostStore();
        mine.Hosts.Add(new Host { Id = "h1", Address = "one.example", Ai = true, Folder = "Mine", Identity = "old" });
        mine.Save(dir.Path);
        keyring.Store("old", "", "other");

        var backup = Sample();
        backup.Store.Hosts[0].Folder = "";
        var outcome = backup.MergeInto(dir.Path, keyring, replace: true);
        Assert.Equal(1, outcome.Replaced);
        var h1 = HostStore.Load(dir.Path).Host("h1")!;
        Assert.True(h1.Ai);
        Assert.Equal("Mine", h1.Folder);
        // "shared" wasn't in use here, so it is taken as it is; "old" is nobody's now.
        Assert.Equal("shared", h1.Identity);
        Assert.Null(keyring.Lookup("old"));
    }

    [Fact]
    public void MergeNeverWritesOverAPasswordInUse() {
        using var dir = new TempDir();
        var keyring = new MemoryKeyring();
        var mine = new HostStore();
        mine.Hosts.Add(new Host { Id = "mine", Address = "mine.example", Identity = "shared" });
        mine.Save(dir.Path);
        keyring.Store("shared", "", "my own");

        Sample().MergeInto(dir.Path, keyring, replace: false);
        var store = HostStore.Load(dir.Path);
        Assert.Equal("my own", keyring.Lookup("shared"));
        var h1 = store.Host("h1")!;
        Assert.NotEqual("shared", h1.Identity);
        Assert.Equal("pass", keyring.Lookup(h1.Identity));
        Assert.Equal(h1.Identity, store.Host("h2")!.Identity);
    }

    [Fact]
    public void MergeNeverKeepsTheNameOfAPasswordItDoesntHave() {
        using var dir = new TempDir();
        var backup = Sample();
        backup.Passwords.Clear();
        backup.MergeInto(dir.Path, new MemoryKeyring(), replace: false);
        Assert.All(HostStore.Load(dir.Path).Hosts, h => Assert.Equal("", h.Identity));
    }

    [Fact]
    public void KnownHostsGainOnlyServersTheyDontKnow() {
        using var dir = new TempDir();
        var path = dir.File("known_hosts");
        File.WriteAllText(path, "one.example ssh-ed25519 MINE");
        var backup = Sample();
        backup.KnownHosts = "one.example ssh-ed25519 THEIRS\nnew.example ssh-ed25519 NEW\n*.example ssh-rsa MANY\n";
        backup.MergeInto(dir.Path, new MemoryKeyring(), replace: false);
        Assert.Equal("one.example ssh-ed25519 MINE\nnew.example ssh-ed25519 NEW\n", File.ReadAllText(path));
    }

    [Fact]
    public void CollectTakesPasswordsFromTheKeyring() {
        using var dir = new TempDir();
        var keyring = new MemoryKeyring();
        Sample().MergeInto(dir.Path, keyring, replace: false);
        var collected = Backup.Collect(dir.Path, keyring);
        Assert.Equal(2, collected.Store.Hosts.Count);
        Assert.Equal("pass", collected.Passwords.Values.Single());
        Assert.Contains("one.example", collected.KnownHosts);
    }

    [Fact]
    public void ScryptMatchesRfc7914() {
        Assert.Equal("77d6576238657b203b19ca42c18a0497f16b4844e3074ae8dfdffa3fede21442fcd0069ded0948f8326a753a0fc81f17e8d3e0fb2e0d3628cf35e20c38d18906",
            Convert.ToHexStringLower(Scrypt.Derive([], [], 16, 1, 1, 64)));
        Assert.Equal("fdbabe1c9d3472007856e7190d01e9fe7c6ad7cbc8237830e77376634b3731622eaf30d92e22a3886ff109279d9830dac727afb94a83ee6d8360cbdfa2cc0640",
            Convert.ToHexStringLower(Scrypt.Derive("password"u8.ToArray(), "NaCl"u8.ToArray(), 1024, 8, 16, 64)));
    }

    [Fact]
    public void TermiusExport() {
        var import = TermiusImport.Read(Fixture.Path("termius"));
        Assert.Equal(2, import.Store.Hosts.Count);
        var web = import.Store.Hosts[0];
        Assert.Equal(("1", "Web", "web.example.com", 2222, "deploy", "100"), (web.Id, web.Label, web.Address, web.Port, web.Username, web.Identity));
        Assert.Equal(22, import.Store.Hosts[1].Port);
        Assert.Equal(["Telnet box"], import.Skipped);
        Assert.Equal("termius-heslo", import.Passwords["100"]);
        Assert.False(import.Store.Tunnels[0].Remote);
        Assert.True(import.Store.Tunnels[1].Remote && import.Store.Tunnels[1].Unverified);
    }
}
