using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Molo.Stats;

public sealed record Disk(string Place, double Used, double Total, double Share);

// One second of a server. Cpu is from 0 to 1, or below 0 until it is known;
// the rest is in bytes.
public sealed record ServerValues(string Model, int Cores, string Load, double Cpu,
    double MemoryUsed, double MemoryTotal, double SwapUsed, double SwapTotal, IReadOnlyList<Disk> Disks);

// Reads what the statistics script prints, as Linux's ServerStats does.
public sealed partial class StatsReader {
    // For any shell the user may have there, so in quotes, with none inside.
    // df asks only about local disks where it can: one over a network that is
    // gone would keep it waiting.
    public const int CannotTell = 3;
    public static readonly string Script =
        "exec sh -c '[ -r /proc/stat ] && [ -r /proc/meminfo ] || exit " + CannotTell + "; " +
        "LC_ALL=C; export LC_ALL; l=; df -kPl / >/dev/null 2>&1 && l=l; " +
        "echo molo-stats; grep \"^model name\" /proc/cpuinfo | head -n 1; echo cores $(grep -c \"^cpu[0-9]\" /proc/stat); " +
        "while echo @; do head -n 1 /proc/stat; echo load $(cat /proc/loadavg); " +
        "grep -E \"^(MemTotal|MemFree|MemAvailable|Buffers|Cached|SwapTotal|SwapFree):\" /proc/meminfo; " +
        "df -kP$l 2>/dev/null; echo .; sleep 1; done'";

    readonly List<byte> line = [];
    readonly Dictionary<string, double> memory = [];
    readonly List<Disk> disks = [];
    readonly HashSet<string> devices = [];
    bool inRound;
    long busy = -1, all = -1;
    string model = "", load = "";
    int cores;
    double cpu = -1;

    // The script got going: a shell's startup files may print something first.
    public bool Started { get; private set; }
    public event Action<ServerValues>? Round;

    public void Take(ReadOnlySpan<byte> bytes) {
        foreach (var b in bytes) {
            if (b != (byte)'\n') {
                // No line of it is near that long, whatever the server is up to.
                if (line.Count < 65536)
                    line.Add(b);
                continue;
            }
            Read(Encoding.UTF8.GetString([.. line]).Trim());
            line.Clear();
        }
    }

    static double Number(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    void Read(string text) {
        if (!Started) {
            Started = text == "molo-stats";
            return;
        }
        if (text == "@") {
            inRound = true;
            memory.Clear();
            disks.Clear();
            devices.Clear();
            return;
        }
        text = Spaces().Replace(text, " ");
        var words = text.Split(' ');
        if (!inRound) {
            if (text.StartsWith("model name", StringComparison.Ordinal)) {
                var m = text[(text.IndexOf(':') + 1)..].Trim();
                model = m.Length > 80 ? m[..80] : m;
            } else if (words.Length == 2 && words[0] == "cores" && int.TryParse(words[1], out var c)) {
                cores = Math.Clamp(c, 0, 9999);
            }
            return;
        }
        if (text == ".") {
            inRound = false;
            double Bytes(string key) => memory.GetValueOrDefault(key);
            // Old kernels don't say how much is available.
            var free = memory.ContainsKey("MemAvailable") ? Bytes("MemAvailable") : Bytes("MemFree") + Bytes("Buffers") + Bytes("Cached");
            // The system's first, then the biggest.
            var sorted = disks.Select((d, i) => (d, i)).OrderBy(x => x.d.Place == "/" ? 0 : 1).ThenByDescending(x => x.d.Total).ThenBy(x => x.i).Select(x => x.d).ToList();
            Round?.Invoke(new ServerValues(model, cores, load, cpu,
                Math.Clamp(Bytes("MemTotal") - free, 0, Bytes("MemTotal")), Bytes("MemTotal"),
                Math.Clamp(Bytes("SwapTotal") - Bytes("SwapFree"), 0, Bytes("SwapTotal")), Bytes("SwapTotal"), sorted));
        } else if (words[0] == "cpu" && words.Length >= 5) {
            // user nice system idle iowait irq softirq steal; the guests' time
            // that follows is in user already.
            long sum = 0;
            for (var i = 1; i < Math.Min(9, words.Length); i++)
                sum += long.TryParse(words[i], out var v) ? v : 0;
            long Word(int i) => i < words.Length && long.TryParse(words[i], out var v) ? v : 0;
            var nowBusy = sum - Word(4) - Word(5);
            if (all >= 0 && sum > all)
                cpu = Math.Clamp((double)(nowBusy - busy) / (sum - all), 0, 1);
            busy = nowBusy;
            all = sum;
        } else if (words[0] == "load" && words.Length >= 4) {
            var l = string.Join("  ", words[1..4]);
            load = l.Length > 40 ? l[..40] : l;
        } else if (words.Length == 3 && words[0].EndsWith(':') && words[2] == "kB") {
            memory[words[0][..^1]] = Math.Max(0, Number(words[1])) * 1024;
        } else {
            ReadDisk(text);
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"^(.+?) (\d+) (\d+) (\d+) (\d+)% (/.*)$")]
    private static partial Regex Columns();
    // What lives in memory, images of packages, layers of containers and the
    // firmware's partition aren't disks anybody runs out of. The root is one
    // whatever it is on.
    [GeneratedRegex(@"^(/dev/loop.*|[a-z]*tmpfs|udev|dev|run|none|shm|overlay|efivarfs)$")]
    private static partial Regex NotADisk();
    [GeneratedRegex(@"^(/dev|/run|/sys|/proc|/snap|/boot/efi|/efi)(/|$)")]
    private static partial Regex NotAPlace();

    void ReadDisk(string text) {
        var m = Columns().Match(text);
        if (!m.Success || disks.Count >= 32)
            return;
        var device = m.Groups[1].Value;
        var place = m.Groups[6].Value;
        if (place.Length > 200)
            place = place[..200];
        var total = Number(m.Groups[2].Value) * 1024;
        if (total <= 0 || place != "/" && (NotADisk().IsMatch(device) || NotAPlace().IsMatch(place)))
            return;
        // One disk can be in several places.
        if (!devices.Add(device))
            return;
        disks.Add(new Disk(place, Number(m.Groups[3].Value) * 1024, total, Math.Clamp(Number(m.Groups[5].Value) / 100, 0, 1)));
    }
}
