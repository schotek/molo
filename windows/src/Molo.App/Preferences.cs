using Windows.Storage;

namespace Molo.App;

// What the window remembers between starts, on this computer.
public sealed class Preferences {
    public const double UsualFontSize = 13, UsualSideWidth = 280, LeastSideWidth = 200;
    readonly ApplicationDataContainer settings = ApplicationData.Current.LocalSettings;

    T Get<T>(string key, T otherwise) => settings.Values.TryGetValue(key, out var v) && v is T t ? t : otherwise;

    public double FontSize {
        get => Math.Clamp(Get("fontSize", UsualFontSize), 6, 40);
        set => settings.Values["fontSize"] = Math.Clamp(value, 6, 40);
    }

    public double SideWidth {
        get => Math.Max(LeastSideWidth, Get("sideWidth", UsualSideWidth));
        set => settings.Values["sideWidth"] = Math.Max(LeastSideWidth, value);
    }

    public HashSet<string> ClosedFolders {
        get => [.. Get("closedFolders", "").Split('\n', StringSplitOptions.RemoveEmptyEntries)];
        set => settings.Values["closedFolders"] = string.Join('\n', value);
    }

    public void CloseFolder(string name, bool closed) {
        var all = ClosedFolders;
        if (closed) all.Add(name); else all.Remove(name);
        ClosedFolders = all;
    }
}
