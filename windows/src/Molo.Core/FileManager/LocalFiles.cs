using Microsoft.VisualBasic.FileIO;
using static Molo.Text.Tr;

namespace Molo.FileManager;

// This computer's side. The top, "", lists the drives; deleting moves to the
// Recycle Bin, as Explorer does.
public static class LocalFiles {
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static bool IsTop(string path) => path.Length == 0;

    public static string Parent(string path) {
        if (IsTop(path))
            return "";
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        return parent ?? "";
    }

    public static string Join(string folder, string name) => Path.Combine(folder, name);

    // As typed: absolute, or from the open folder; ~ is home.
    public static string Resolve(string folder, string typed) {
        typed = typed.Trim().Trim('"');
        if (typed.Length == 0)
            return folder;
        if (typed == "~" || typed.StartsWith("~\\") || typed.StartsWith("~/"))
            typed = Home + typed[1..];
        typed = Environment.ExpandEnvironmentVariables(typed);
        var full = Path.IsPathFullyQualified(typed) ? typed : Path.Combine(IsTop(folder) ? Home : folder, typed);
        full = Path.GetFullPath(full);
        return Path.GetPathRoot(full) == full ? full : Path.TrimEndingDirectorySeparator(full);
    }

    // Explorer's own choice: whether hidden files, and those of Windows itself, show.
    static (bool Hidden, bool System) Shown() {
        try {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            return (key?.GetValue("Hidden") is 1, key?.GetValue("ShowSuperHidden") is 1);
        } catch (Exception) {
            return (false, false);
        }
    }

    public static List<FileEntry> List(string path) {
        if (IsTop(path))
            return DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => {
                var label = "";
                try { label = d.VolumeLabel; } catch (IOException) { }
                return new FileEntry(d.Name, 0, default, true) { DriveLabel = label };
            }).ToList();
        var folder = new DirectoryInfo(path);
        if (!folder.Exists)
            throw new IOException(T("%1 doesn't exist", path));
        var found = new List<FileEntry>();
        var (showHidden, showSystem) = Shown();
        foreach (var info in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false })) {
            var attributes = info.Attributes;
            // What Explorer keeps out of sight unless asked.
            if ((attributes & FileAttributes.Hidden) != 0 && (!showHidden || (attributes & FileAttributes.System) != 0 && !showSystem))
                continue;
            var link = info.LinkTarget != null;
            var directory = (attributes & FileAttributes.Directory) != 0;
            found.Add(new FileEntry(info.Name, info is FileInfo f ? f.Length : 0, info.LastWriteTimeUtc, directory && !link, link, link && directory));
        }
        return found;
    }

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    public static void MakeFolder(string path) {
        if (Exists(path))
            throw new IOException(T("%1 exists already", Path.GetFileName(path)));
        Directory.CreateDirectory(path);
    }

    // Fails when the new name is taken; one that differs only in case is the same file.
    public static void Rename(string from, string to) {
        var caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && Exists(to))
            throw new IOException(T("The name is taken"));
        if (Directory.Exists(from))
            Directory.Move(from, to);
        else
            File.Move(from, to);
    }

    public static void Trash(string path) {
        if (Directory.Exists(path) && !new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint))
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        else
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
    }
}
