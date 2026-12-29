using System.Security.Cryptography;
using System.Text;
using Molo.Ssh;

namespace Molo.Tests;

public class KnownHostsTests {
    static readonly byte[] KeyA = RandomNumberGenerator.GetBytes(51), KeyB = RandomNumberGenerator.GetBytes(51), Rsa = RandomNumberGenerator.GetBytes(279);
    static string B(byte[] k) => Convert.ToBase64String(k);

    static string Hashed(string name) {
        var salt = RandomNumberGenerator.GetBytes(20);
        return $"|1|{B(salt)}|{B(HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(name)))}";
    }

    [Fact]
    public void KnownUnknownChanged() {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("kh"), $"# comment\nweb,10.0.0.1 ssh-ed25519 {B(KeyA)}\n[web]:2222 ssh-ed25519 {B(KeyB)}\n");
        var known = KnownHosts.Load(dir.File("kh"));
        Assert.Equal(HostKeyVerdict.Known, known.Check("web", 22, "ssh-ed25519", KeyA, out _));
        Assert.Equal(HostKeyVerdict.Known, known.Check("10.0.0.1", 22, "ssh-ed25519", KeyA, out _));
        Assert.Equal(HostKeyVerdict.Known, known.Check("web", 2222, "ssh-ed25519", KeyB, out _));
        Assert.Equal(HostKeyVerdict.Changed, known.Check("web", 22, "ssh-ed25519", KeyB, out var others));
        Assert.Equal(2, others.Single().Line);
        Assert.Equal(HostKeyVerdict.Unknown, known.Check("web", 22, "ssh-rsa", Rsa, out _));
        Assert.Equal(HostKeyVerdict.Unknown, known.Check("other", 22, "ssh-ed25519", KeyA, out _));
    }

    [Fact]
    public void HashedNamesPatternsAndNegation() {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("kh"), $"{Hashed("secret.example")} ssh-ed25519 {B(KeyA)}\n*.lan,!evil.lan ssh-rsa {B(Rsa)}\n");
        var known = KnownHosts.Load(dir.File("kh"));
        Assert.Equal(HostKeyVerdict.Known, known.Check("secret.example", 22, "ssh-ed25519", KeyA, out _));
        Assert.Equal(HostKeyVerdict.Known, known.Check("nas.lan", 22, "rsa-sha2-512", Rsa, out _));
        Assert.Equal(HostKeyVerdict.Unknown, known.Check("evil.lan", 22, "ssh-rsa", Rsa, out _));
    }

    [Fact]
    public void RevokedWinsAndAnyFileWithTheKeyIsEnough() {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("mine"), $"web ssh-ed25519 {B(KeyB)}\n");
        File.WriteAllText(dir.File("users"), $"web ssh-ed25519 {B(KeyA)}\n@revoked * ssh-rsa {B(Rsa)}\n");
        var known = KnownHosts.Load(dir.File("mine"), dir.File("users"), dir.File("missing"));
        Assert.Equal(HostKeyVerdict.Known, known.Check("web", 22, "ssh-ed25519", KeyB, out _));
        Assert.Equal(HostKeyVerdict.Revoked, known.Check("web", 22, "ssh-rsa", Rsa, out _));
    }

    [Fact]
    public void TrustWritesOnlyMoloFileAndReplacesTheOldKey() {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("mine"), $"web ssh-ed25519 {B(KeyA)}\nother ssh-ed25519 {B(KeyA)}\n");
        File.WriteAllText(dir.File("users"), $"web ssh-ed25519 {B(KeyA)}\n");
        var known = KnownHosts.Load(dir.File("mine"), dir.File("users"));
        known.Trust("web", 22, "ssh-ed25519", KeyB);
        known.Trust("new", 2200, "rsa-sha2-256", Rsa);
        Assert.Equal($"other ssh-ed25519 {B(KeyA)}\nweb ssh-ed25519 {B(KeyB)}\n[new]:2200 ssh-rsa {B(Rsa)}\n", File.ReadAllText(dir.File("mine")));
        Assert.Equal($"web ssh-ed25519 {B(KeyA)}\n", File.ReadAllText(dir.File("users")));
        Assert.Equal(HostKeyVerdict.Known, known.Check("web", 22, "ssh-ed25519", KeyB, out _));
        Assert.Equal(HostKeyVerdict.Known, KnownHosts.Load(dir.File("mine")).Check("new", 2200, "ssh-rsa", Rsa, out _));
    }

    [Fact]
    public void FingerprintIsOpenSshs() =>
        Assert.Equal("SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU", KnownHosts.Fingerprint([]));
}
