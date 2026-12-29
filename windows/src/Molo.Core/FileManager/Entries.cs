using System.Text.RegularExpressions;

namespace Molo.FileManager;

// One row of a folder, on either side. A name that can't be worked with (not
// valid text) can be seen but not used; Up is the ".." that leads out.
public sealed record FileEntry(string Name, long Size, DateTime Modified, bool IsDirectory, bool IsLink = false, bool LinkToDirectory = false, bool Usable = true) {
    public bool Up { get; init; }
    // A drive's name, at the top of this computer.
    public string DriveLabel { get; init; } = "";
    // Something to go into: a folder, or a link to one.
    public bool Enterable => IsDirectory || LinkToDirectory;
    public static FileEntry Parent() => new("..", 0, default, true) { Up = true, Usable = false };
}

// How far a transfer is. Files counts the finished ones, and Current is the
// one under way, by its path inside the folder.
public sealed record Tally(long Done, long Total, int Files, int FilesTotal, string Current = "");

public static partial class Names {
    // Folders first, after a ".." when there is a way up; numbers as numbers.
    public static List<FileEntry> Arrange(IEnumerable<FileEntry> entries, bool canGoUp) {
        var sorted = entries.OrderBy(e => e.Enterable ? 0 : 1).ThenBy(e => e.Name, Comparer<string>.Create(Store.HostBook.Compare)).ToList();
        if (canGoUp)
            sorted.Insert(0, FileEntry.Parent());
        return sorted;
    }

    // Whether the name is one, and not a way out of its folder.
    public static bool IsPlain(string name) => name.Length > 0 && name is not "." and not ".." && name.IndexOfAny(['/', '\\', '\0']) < 0;

    // Whether this computer can have a file of that name: some a server may have
    // can't be on Windows, and those are left out of a download.
    public static bool FitsWindows(string name) =>
        IsPlain(name) && name.IndexOfAny(['<', '>', ':', '"', '|', '?', '*', '\xFFFD']) < 0 && !name.Any(char.IsControl)
        && !name.EndsWith('.') && !name.EndsWith(' ') && !Reserved().IsMatch(name);

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();

    // Those of the names that are taken among the entries.
    public static IReadOnlyList<string> Taken(IEnumerable<string> names, IEnumerable<FileEntry> entries, bool ignoreCase) {
        var there = new HashSet<string>(entries.Where(e => !e.Up).Select(e => e.Name), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        return names.Where(there.Contains).ToList();
    }
}
