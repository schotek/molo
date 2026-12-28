// Phase 0 probe: can one SSH.NET session carry everything Molo does over one
// login? Usage: SshProbe <host> <port> <user> <key-dir>
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Sftp;
using SshProbe;

string host = args[0], user = args[2], keys = args[3];
int port = int.Parse(args[1]);
int failures = 0;

void Check(string what, bool ok, string detail = "") {
    Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}{(detail.Length > 0 ? ": " + detail : "")}");
    if (!ok) failures++;
}

async Task Step(string what, Func<Task<string>> body) {
    try { Check(what, true, await body()); }
    catch (Exception e) { Check(what, false, e.GetType().Name + ": " + e.Message); }
}

SshClient Connect(int relayPort, string keyFile, string? jumpLabel = null) {
    var info = new ConnectionInfo("127.0.0.1", relayPort, user, new PrivateKeyAuthenticationMethod(user, new PrivateKeyFile(Path.Combine(keys, keyFile))));
    // SSH.NET offers aes-ctr first; OpenSSH prefers the AEAD ciphers, and so does Molo.
    foreach (var name in new[] { "aes128-ctr", "aes192-ctr", "aes256-ctr", "aes128-cbc", "aes192-cbc", "aes256-cbc", "3des-cbc" })
        if (info.Encryptions.TryGetValue(name, out var cipher)) {
            info.Encryptions.Remove(name);
            info.Encryptions.Add(name, cipher);
        }
    var client = new SshClient(info);
    // Through the relay ssh sees 127.0.0.1; Molo checks the key against the real
    // host's entry in its own known_hosts.
    client.HostKeyReceived += (_, e) => {
        Console.WriteLine($"     host key {e.HostKeyName} SHA256:{e.FingerPrintSHA256}{(jumpLabel != null ? " via " + jumpLabel : "")}");
        e.CanTrust = true;
    };
    client.Connect();
    return client;
}

// 1. One login, through a counting relay.
using var relay = Relay.Direct(host, port);
var clock = Stopwatch.StartNew();
using var client = Connect(relay.Port, "client_ed25519");
var ci = client.ConnectionInfo;
Check("login with an ed25519 key", client.IsConnected, $"{clock.ElapsedMilliseconds} ms, {ci.ServerVersion}");
Console.WriteLine($"     kex {ci.CurrentKeyExchangeAlgorithm}, cipher {ci.CurrentClientEncryption}, mac {ci.CurrentClientHmacAlgorithm}, host key {ci.CurrentHostKeyAlgorithm}");

// 2. Everything at once over that one session.
var echo = OperatingSystem.IsWindows() ? "echo" : "echo";
await Task.WhenAll(
    Step("exec channel (the stats command uses one)", async () => {
        using var cmd = client.CreateCommand("echo exec-ok");
        await cmd.ExecuteAsync();
        return $"exit {cmd.ExitStatus}, {cmd.Result.Trim()}";
    }),
    Step("two terminals with a pty", async () => {
        var seen = new List<string>();
        foreach (var n in new[] { 1, 2 }) {
            var shell = client.CreateShellStream("xterm-256color", 120, 30, 0, 0, 4096);
            shell.WriteLine($"echo shell-{n}-ok");
            // A Windows server draws through ConPTY, which repaints the screen with
            // escape sequences, so wait for the echo and look at the plain text.
            var text = new StringBuilder();
            var until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until && Answered(text.ToString(), n) < 2) {
                if (shell.DataAvailable) text.Append(shell.Read());
                else await Task.Delay(50);
            }
            if (Environment.GetEnvironmentVariable("PROBE_DUMP") == "1") Console.WriteLine("     raw: " + System.Text.Json.JsonSerializer.Serialize(text.ToString()));
            shell.ChangeWindowSize(100, 40, 0, 0);
            seen.Add(Answered(text.ToString(), n) >= 2 ? $"shell {n} answered" : "nothing");
        }
        if (seen.Contains("nothing")) throw new Exception(string.Join(", ", seen));
        return string.Join(", ", seen);
    }),
    Step("SFTP on the same session", async () => {
        var sftp = client.ServiceFactory.CreateSftpSession(client.Session, 30000, Encoding.UTF8, new SftpResponseFactory());
        sftp.Connect();
        var home = sftp.GetCanonicalPath(".");
        var file = home.TrimEnd('/') + "/molo-probe.bin";
        var data = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
        var t = Stopwatch.StartNew();
        var handle = sftp.RequestOpen(file, Flags.Write | Flags.CreateNewOrOpen | Flags.Truncate);
        int chunk = (int)sftp.CalculateOptimalWriteLength(32 * 1024, handle);
        for (int off = 0; off < data.Length; off += chunk)
            await sftp.RequestWriteAsync(handle, (ulong)off, data, off, Math.Min(chunk, data.Length - off), default);
        sftp.RequestClose(handle);
        var upMs = t.ElapsedMilliseconds;
        handle = sftp.RequestOpen(file, Flags.Read);
        using var back = new MemoryStream();
        for (ulong off = 0; ; ) {
            var part = sftp.RequestRead(handle, off, 32 * 1024);
            if (part.Length == 0) break;
            back.Write(part);
            off += (ulong)part.Length;
        }
        sftp.RequestClose(handle);
        var dir = sftp.RequestOpenDir(home);
        int entries = 0;
        for (var batch = sftp.RequestReadDir(dir); batch != null; batch = sftp.RequestReadDir(dir)) entries += batch.Length;
        sftp.RequestClose(dir);
        var size = sftp.RequestStat(file).Size;
        sftp.RequestRemove(file);
        sftp.Disconnect();
        if (!back.ToArray().AsSpan().SequenceEqual(data)) throw new Exception("what came back differs");
        return $"home {home}, 5 MiB up in {upMs} ms and back intact, stat {size} B, {entries} entries listed";
    }),
    Step("local tunnel on the same session", async () => {
        var forward = new ForwardedPortLocal("127.0.0.1", 0, "127.0.0.1", (uint)port);
        client.AddForwardedPort(forward);
        forward.Start();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", (int)forward.BoundPort);
        var buffer = new byte[64];
        int n = await tcp.GetStream().ReadAsync(buffer);
        forward.Stop();
        client.RemoveForwardedPort(forward);
        var banner = Encoding.ASCII.GetString(buffer, 0, n).Trim();
        if (!banner.StartsWith("SSH-")) throw new Exception(banner);
        return $"port {forward.BoundPort} reached {banner}";
    }));

await Step("session lives on after SFTP closed", async () => {
    using var cmd = client.CreateCommand("echo still-here");
    await cmd.ExecuteAsync();
    return cmd.Result.Trim();
});
Check("traffic counted by the relay", relay.Down > 0 && relay.Up > 5_000_000, $"↓ {relay.Down:N0} B, ↑ {relay.Up:N0} B, one TCP connection for all of the above");

// 3. Other key formats.
await Step("login with an RSA key in PEM", async () => {
    using var r = Relay.Direct(host, port);
    using var c = Connect(r.Port, "client_rsa_pem");
    await Task.CompletedTask;
    return c.ConnectionInfo.CurrentHostKeyAlgorithm;
});

// 4. ProxyJump: the second host is reached through a port the first one forwards.
await Step("ProxyJump through the first session", async () => {
    var forward = new ForwardedPortLocal("127.0.0.1", 0, host, (uint)port);
    client.AddForwardedPort(forward);
    forward.Start();
    using var r = Relay.Direct("127.0.0.1", (int)forward.BoundPort);
    using var inner = Connect(r.Port, "client_ed25519", "jump");
    using var cmd = inner.CreateCommand("echo behind-the-jump");
    await cmd.ExecuteAsync();
    forward.Stop();
    return $"{cmd.Result.Trim()}, ↓ {r.Down:N0} B ↑ {r.Up:N0} B counted for the inner connection";
});

// 5. scrypt for .molo backups.
await Step("scrypt RFC 7914 test vector", async () => {
    await Task.CompletedTask;
    var got = Convert.ToHexStringLower(Scrypt.Derive("pleaseletmein"u8.ToArray(), "SodiumChloride"u8.ToArray(), 16384, 8, 1, 64));
    const string want = "7023bdcb3afd7348461c06cd81fd38ebfda8fbba904f8e3ea9b543f6545da1f2d5432955613f0fcf62d49705242a9af9e61e85dc0d651e40dfcf017b45575887";
    if (got != want) throw new Exception(got);
    return "matches";
});
await Step("scrypt with Molo's parameters (N=2^17, r=8, p=1)", async () => {
    await Task.CompletedTask;
    var t = Stopwatch.StartNew();
    Scrypt.Derive("password"u8.ToArray(), RandomNumberGenerator.GetBytes(16), 1 << 17, 8, 1, 32);
    return $"{t.ElapsedMilliseconds} ms";
});

client.Disconnect();

// The command line echoed, then its output: two of them once the shell has answered.
static int Answered(string raw, int n) => System.Text.RegularExpressions.Regex.Matches(
    System.Text.RegularExpressions.Regex.Replace(raw, @"\x1b(\[[0-9;?]*[ -/]*[@-~]|\][^\x07]*\x07|[()][0-9A-Za-z])", ""), $"shell-{n}-ok").Count;
Console.WriteLine(failures == 0 ? "ALL OK" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;
