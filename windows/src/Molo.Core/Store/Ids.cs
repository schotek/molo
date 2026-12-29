using System.Text.RegularExpressions;

namespace Molo.Store;

public static partial class Ids {
    // As on Linux, where an id names a systemd unit: letters, digits and dashes.
    [GeneratedRegex(@"\A[A-Za-z0-9-]{1,64}\z")]
    private static partial Regex Valid();

    public static bool IsValid(string id) => Valid().IsMatch(id);

    public static string New() => Guid.NewGuid().ToString();
}
