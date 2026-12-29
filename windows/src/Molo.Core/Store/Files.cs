using System.Security.AccessControl;
using System.Security.Principal;

namespace Molo.Store;

public static class Files {
    // Written beside the target and moved over it, so a crash leaves the old
    // file or the new one, never half of one.
    public static void WriteAtomically(string path, byte[] contents, bool ownerOnly = false) {
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                if (ownerOnly)
                    RestrictToOwner(temp);
                stream.Write(contents);
                stream.Flush(true);
            }
            // Someone reading the old one holds it for a moment: wait that out.
            for (var attempt = 0; ; attempt++) {
                try {
                    File.Move(temp, path, overwrite: true);
                    break;
                } catch (Exception e) when (e is UnauthorizedAccessException or IOException && attempt < 20) {
                    Thread.Sleep(25);
                }
            }
        } finally {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    // For this user alone, whatever the folder it is in would let others do,
    // as the owner-only permissions are on Linux.
    public static void RestrictToOwner(string path) {
        var info = new FileInfo(path);
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
        info.SetAccessControl(security);
    }
}
