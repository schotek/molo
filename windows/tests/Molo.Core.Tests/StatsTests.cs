using System.Text;
using Molo.Secrets;
using Molo.Ssh;
using Molo.Stats;

namespace Molo.Tests;

public class StatsReaderTests {
    const string Round = """
        @
        cpu  {0} 0 {1} {2} 0 0 0 0 0 0
        load 0.52 0.40 0.31 1/234 5678
        MemTotal:        8000000 kB
        MemFree:         1000000 kB
        MemAvailable:    6000000 kB
        Buffers:          100000 kB
        Cached:          2000000 kB
        SwapTotal:       2000000 kB
        SwapFree:        1500000 kB
        Filesystem     1024-blocks      Used Available Capacity Mounted on
        udev               4000000         0   4000000       0% /dev
        tmpfs               800000      1000    799000       1% /run
        /dev/sda2        100000000  40000000  60000000      40% /
        /dev/sdb1        900000000 810000000  90000000      90% /data
        /dev/sdb1        900000000 810000000  90000000      90% /srv/data
        /dev/loop0           60000     60000         0     100% /snap/core/1
        /dev/sda1           500000      6000    494000       2% /boot/efi
        .

        """;

    [Fact]
    public void ReadsRoundsAfterWhatTheShellSays() {
        var reader = new StatsReader();
        var rounds = new List<ServerValues>();
        reader.Round += rounds.Add;
        reader.Take(Encoding.UTF8.GetBytes("Welcome!\n@\nmolo-stats\nmodel name\t: Intel(R) Core(TM) i5\ncores 4\n"));
        var text = string.Format(Round, 100, 50, 850) + string.Format(Round, 160, 70, 870);
        // In pieces that cut lines anywhere.
        var bytes = Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"));
        for (var i = 0; i < bytes.Length; i += 7)
            reader.Take(bytes.AsSpan(i, Math.Min(7, bytes.Length - i)));
        Assert.True(reader.Started);
        Assert.Equal(2, rounds.Count);
        Assert.Equal(-1, rounds[0].Cpu);
        var v = rounds[1];
        // 80 busy of 100.
        Assert.Equal(0.8, v.Cpu, 3);
        Assert.Equal(("Intel(R) Core(TM) i5", 4, "0.52  0.40  0.31"), (v.Model, v.Cores, v.Load));
        Assert.Equal(2000000.0 * 1024, v.MemoryUsed);
        Assert.Equal(500000.0 * 1024, v.SwapUsed);
        Assert.Equal(["/", "/data"], v.Disks.Select(d => d.Place));
        Assert.Equal(0.9, v.Disks[1].Share, 3);
    }

    [Fact]
    public void TrafficIsTheChangeOfTheCounters() {
        var t = new Traffic();
        t.Measure((1000, 100), 0);
        Assert.False(t.Known);
        t.Measure((3000, 600), 2000);
        Assert.Equal((true, 1000.0, 250.0), (t.Known, t.Down, t.Up));
        // A new connection starts from nothing.
        t.Measure((10, 10), 3000);
        Assert.False(t.Known);
        t.Measure(null, 4000);
        Assert.False(t.Known);
        Assert.Single(t.Samples);
        t.Measure((10, 10), 5000);
        t.Measure((10, 10), 70000);
        Assert.Single(t.Samples);
    }
}

public class ServerStatsTests : IDisposable {
    readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    [SkippableFact]
    public async Task ComeOverTheOpenConnectionOnly() {
        var s = Servers.LinuxSsh();
        var connector = new Connector(SshConfig.Parse("Host *\n  IdentityFile " + dir.File("none") + "\n  IdentityAgent none\n  StrictHostKeyChecking accept-new\n", dir.Path),
            () => KnownHosts.Load(dir.File("known_hosts")), new CredentialKeyring("Molo-test/"), new Answers()) { IdentityOf = (_, _, _) => "linux" };
        using var pool = new SessionPool(connector);
        using var stats = new ServerStats(pool);
        var came = new TaskCompletionSource();
        stats.Changed += () => { if (stats.Values is { Cpu: >= 0 }) came.TrySetResult(); };
        stats.Host = "h";
        await Task.Delay(1500);
        // Nothing logs in for it.
        Assert.Null(stats.Values);
        Assert.False(pool.IsOpen("h"));
        using (await pool.AcquireAsync("h", new ConnectRequest(s.Host, s.Port, s.User, "linux"))) {
            await came.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var v = stats.Values!;
            Assert.True(v.MemoryTotal > 0 && v.Cores > 0);
            Assert.Contains(v.Disks, d => d.Place == "/");
            Assert.False(stats.Unsupported);
        }
        stats.Host = "";
        Assert.Null(stats.Values);
    }
}
