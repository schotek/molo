using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Molo.Secrets;

// Windows Credential Manager, as generic credentials named "Molo/<identity>".
// They stay on this computer: they don't roam with the account, and a backup
// is how passwords move to another one.
[SupportedOSPlatform("windows")]
public sealed partial class CredentialKeyring(string prefix = "Molo/") : IKeyring {
    const int Generic = 1, LocalMachine = 2, NotFound = 1168;

    public static string Target(string prefix, string identity) => prefix + identity;

    public unsafe void Store(string identity, string label, string password) {
        // As cmdkey writes them: UTF-16, so either can read what the other wrote.
        var blob = Encoding.Unicode.GetBytes(password);
        if (blob.Length > 5 * 512)
            throw new KeyringException("The password is too long for Windows' credentials");
        fixed (byte* data = blob)
        fixed (char* target = Target(prefix, identity), comment = label, user = identity) {
            var credential = new Credential {
                Type = Generic, TargetName = target, Comment = comment, UserName = user,
                CredentialBlobSize = (uint)blob.Length, CredentialBlob = data, Persist = LocalMachine,
            };
            if (!CredWrite(ref credential, 0))
                throw new KeyringException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
        }
        CryptographicOperations.ZeroMemory(blob);
    }

    public unsafe string? Lookup(string identity) {
        if (!CredRead(Target(prefix, identity), Generic, 0, out var found)) {
            var error = Marshal.GetLastPInvokeError();
            if (error == NotFound)
                return null;
            throw new KeyringException(new Win32Exception(error).Message);
        }
        try {
            var c = (Credential*)found;
            return c->CredentialBlobSize == 0 ? "" : new string((char*)c->CredentialBlob, 0, (int)c->CredentialBlobSize / 2);
        } finally {
            CredFree(found);
        }
    }

    public void Clear(string identity) {
        if (!CredDelete(Target(prefix, identity), Generic, 0)) {
            var error = Marshal.GetLastPInvokeError();
            if (error != NotFound)
                throw new KeyringException(new Win32Exception(error).Message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct Credential {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public byte* CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(ref Credential credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(IntPtr buffer);
}
