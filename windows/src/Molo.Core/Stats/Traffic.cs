namespace Molo.Stats;

// At in milliseconds; down and up in bytes a second.
public readonly record struct Sample(long At, double Down, double Up);

// How fast a connection goes, from its counters read once a second.
public sealed class Traffic {
    // Milliseconds that samples go back.
    public const long Span = 60000;

    readonly List<Sample> samples = [];
    long at = -1, received = -1, sent = -1;

    // The last minute, oldest first.
    public IReadOnlyList<Sample> Samples => samples;
    // Whether Down and Up say how it is now.
    public bool Known { get; private set; }
    public double Down { get; private set; }
    public double Up { get; private set; }
    // Since the connection was made; below 0 before anything is known.
    public long Received => received;
    public long Sent => sent;

    // Counters is null while there is no connection.
    public void Measure((long Received, long Sent)? counters, long now) {
        if (counters is not { } c) {
            Known = false;
            Down = Up = 0;
            at = -1;
            return;
        }
        // Counters that went back are of a new connection.
        if (at >= 0 && now > at && c.Received >= received && c.Sent >= sent) {
            var seconds = (now - at) / 1000.0;
            Down = (c.Received - received) / seconds;
            Up = (c.Sent - sent) / seconds;
            Known = true;
            samples.Add(new Sample(now, Down, Up));
        } else {
            Known = false;
        }
        at = now;
        received = c.Received;
        sent = c.Sent;
        samples.RemoveAll(s => s.At < now - Span - 2000);
    }

    // For something else: what was measured is of the one before.
    public void Clear() {
        samples.Clear();
        at = received = sent = -1;
        Known = false;
        Down = Up = 0;
    }
}
