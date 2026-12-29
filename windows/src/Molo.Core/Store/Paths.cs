namespace Molo.Store;

public static class Paths {
    // MOLO_DATA_DIR; the package's LocalState when Molo runs from its package,
    // which the app and molo.exe share; %LOCALAPPDATA%\Molo otherwise.
    public static string DataDirectory() {
        var chosen = Environment.GetEnvironmentVariable("MOLO_DATA_DIR");
        if (!string.IsNullOrEmpty(chosen))
            return chosen;
        try {
            return Windows.Storage.ApplicationData.Current.LocalFolder.Path;
        } catch (InvalidOperationException) {
        } catch (System.Runtime.InteropServices.COMException) {
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Molo");
    }

    public static string UserSshDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
}
