using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Molo.Secrets;
using static Molo.Text.Tr;

namespace Molo.Store;

public sealed record HostRow(string Id, string Name, string Detail, bool Ai, string Folder) {
    public bool IsFolder => Id.Length == 0;
    // A folder's row: its hosts, and whether it is shown closed.
    public bool Closed { get; init; }
    public IReadOnlyList<string> Hosts { get; init; } = [];
    public static HostRow ForFolder(string name, bool closed, IReadOnlyList<string> hosts) => new("", name, "", false, name) { Closed = closed, Hosts = hosts };
}

public sealed record HostInfo(Host Host, bool HasPassword, int SharedWith, int Tunnels);

public sealed record HostFields(string Id, string Label, string Address, string Port, string Username, bool? Ai, string? Folder);

// The hosts as the window shows them, and every change to them, each read from
// the file first, so what changed it meanwhile isn't undone and a damaged one
// isn't written over. As backend.cpp on Linux.
public sealed partial class HostBook(string directory, IKeyring keyring) {
    public string Directory { get; } = directory;
    public HostStore Store { get; private set; } = new();
    public IReadOnlyList<string> Folders { get; private set; } = [];
    public string? Error { get; private set; }

    public void Reload() {
        try {
            Store = HostStore.Load(Directory);
            Error = null;
        } catch (StoreException e) {
            Store = new HostStore();
            Error = e.Message;
        }
        Store.Hosts.Sort((a, b) => Compare(a.Name, b.Name));
        var folders = Store.Hosts.Select(h => h.Folder).Where(f => f.Length > 0).Distinct().ToList();
        folders.Sort(Compare);
        Folders = folders;
    }

    // Numbers as numbers, case aside, as Explorer sorts.
    public static int Compare(string a, string b) => StrCmpLogicalW(a, b);

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int StrCmpLogicalW(string a, string b);

    // Lower case without accents, so "prazsky" finds "Pražský".
    public static string Folded(string text) {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                plain.Append(char.ToLowerInvariant(c));
        return plain.ToString();
    }

    public static bool Matches(string text, string filter) {
        var plain = Folded(text);
        return Folded(filter).Split(' ', StringSplitOptions.RemoveEmptyEntries).All(plain.Contains);
    }

    // Names aren't unique, so each host also says where it leads.
    public static string Detail(Host host) {
        var detail = host.Username.Length == 0 ? host.Address : host.Username + "@" + host.Address;
        return host.Port != 22 ? detail + ":" + host.Port : detail;
    }

    // Hosts outside folders, then each folder with its own. Searching looks
    // into closed ones too.
    public IReadOnlyList<HostRow> Rows(string filter, ICollection<string> closedFolders) {
        var shown = Store.Hosts.Where(h => Matches(h.Name + " " + Detail(h) + " " + h.Folder, filter))
            .Select(h => new HostRow(h.Id, h.Name, Detail(h), h.Ai, h.Folder)).ToList();
        var rows = shown.Where(h => h.Folder.Length == 0).ToList();
        foreach (var name in Folders) {
            var inside = shown.Where(h => h.Folder == name).ToList();
            if (inside.Count == 0)
                continue;
            var closed = filter.Length == 0 && closedFolders.Contains(name);
            rows.Add(HostRow.ForFolder(name, closed, inside.Select(h => h.Id).ToList()));
            if (!closed)
                rows.AddRange(inside);
        }
        return rows;
    }

    public string NameOf(string id, string otherwise) => Store.Host(id)?.Name ?? otherwise;

    public HostInfo Info(string id) {
        var found = Store.Host(id);
        var host = found?.Clone() ?? new Host();
        return new HostInfo(host, host.Identity.Length > 0,
            Store.Hosts.Count(o => host.Identity.Length > 0 && o.Identity == host.Identity && o.Id != host.Id),
            found == null ? 0 : Store.Tunnels.Count(t => t.Host == host.Id));
    }

    static bool Spaced(string text) => text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    // The name as typed, or as a folder that differs only in case spells it, so
    // there aren't two that look the same.
    static string KnownFolder(HostStore store, string typed, Func<Host, bool> except) {
        var name = HostStore.FolderName(typed);
        return store.Hosts.FirstOrDefault(h => !except(h) && string.Equals(h.Folder, name, StringComparison.OrdinalIgnoreCase))?.Folder ?? name;
    }

    HostStore Fresh() {
        try {
            return HostStore.Load(Directory);
        } catch (StoreException e) {
            throw new StoreException(T("The hosts can't be read: %1", e.Message), e);
        }
    }

    // Checks what can be checked at once; null when it is fine.
    public static string? Problem(HostFields fields, string password) {
        var address = fields.Address.Trim();
        if (address.Length == 0 || Spaced(address))
            return T("Enter an address without spaces");
        if (!int.TryParse(fields.Port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port < 1 || port > 65535)
            return T("The port is a number from 1 to 65535");
        if (Spaced(fields.Username.Trim()))
            return T("The user name can't have spaces");
        if (password.Contains('\n') || password.Contains('\r'))
            return T("The password can't have line breaks");
        return null;
    }

    // Returns the host's id. A password changes for the hosts that share it
    // only when "everywhere" says so; otherwise this one gets its own.
    public string SaveHost(HostFields fields, string password, bool everywhere) {
        if (Problem(fields, password) is { } problem)
            throw new StoreException(problem);
        var id = fields.Id.Length == 0 ? Guid.NewGuid().ToString() : fields.Id;
        var store = Fresh();
        var host = store.Host(id);
        if (host == null) {
            if (fields.Id.Length > 0)
                throw new StoreException(T("The host no longer exists"));
            store.Hosts.Add(host = new Host { Id = id });
        }
        host.Label = fields.Label.Trim();
        host.Address = fields.Address.Trim();
        host.Port = int.Parse(fields.Port.Trim(), CultureInfo.InvariantCulture);
        host.Username = fields.Username.Trim();
        if (fields.Ai is { } ai)
            host.Ai = ai;
        if (fields.Folder is { } folder)
            host.Folder = KnownFolder(store, folder, h => h.Id == id);

        string? added = null;
        if (password.Length > 0) {
            var shared = store.Hosts.Any(h => h.Id != id && h.Identity == host.Identity);
            if (host.Identity.Length == 0 || (shared && !everywhere))
                host.Identity = added = Guid.NewGuid().ToString();
            try {
                keyring.Store(host.Identity, "Molo: " + host.Name, password);
            } catch (KeyringException e) {
                throw new StoreException(T("The keyring didn't take the password: %1", e.Message), e);
            }
        }
        try {
            store.Save(Directory);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            if (added != null)
                try { keyring.Clear(added); } catch (KeyringException) { }
            throw new StoreException(T("The host can't be saved: %1", e.Message), e);
        }
        Reload();
        return id;
    }

    void SortInto(string folder, Func<Host, bool> which) {
        var store = Fresh();
        var name = KnownFolder(store, folder, which);
        foreach (var host in store.Hosts.Where(which))
            host.Folder = name;
        Save(store, "The hosts can't be saved: %1");
    }

    public void MoveHost(string id, string folder) => SortInto(folder, h => h.Id == id);

    public void RenameFolder(string from, string to) {
        if (from.Length > 0)
            SortInto(to, h => h.Folder == from);
    }

    // Its tunnels go with it, and its password when nobody else uses it.
    public void RemoveHost(string id) {
        var store = Fresh();
        var found = store.Host(id);
        if (found == null)
            return;
        var identity = found.Identity;
        store.Hosts.RemoveAll(h => h.Id == id);
        store.Tunnels.RemoveAll(t => t.Host == id);
        Save(store, "The host can't be saved: %1");
        if (identity.Length > 0 && !store.Hosts.Any(h => h.Identity == identity))
            try {
                keyring.Clear(identity);
            } catch (KeyringException e) {
                throw new StoreException(T("The host is gone, but its password stayed in the keyring: %1", e.Message), e);
            }
    }

    void Save(HostStore store, string message) {
        try {
            store.Save(Directory);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new StoreException(T(message, e.Message), e);
        }
        Reload();
    }

    // For Ctrl+Shift+K: one with a line break would run as a command where it isn't asked for.
    public string PasswordToType(string id) {
        var host = Store.Host(id);
        if (host == null || host.Identity.Length == 0)
            throw new StoreException(T("This host has no stored password"));
        string? password;
        try {
            password = keyring.Lookup(host.Identity);
        } catch (KeyringException e) {
            throw new StoreException(T("The keyring didn't give the password: %1", e.Message), e);
        }
        if (string.IsNullOrEmpty(password))
            throw new StoreException(T("This host has no stored password"));
        if (password.Any(char.IsControl))
            throw new StoreException(T("The stored password can't be typed into a terminal"));
        return password;
    }

    public string? StoredPassword(string identity) {
        try {
            return identity.Length == 0 ? null : keyring.Lookup(identity);
        } catch (KeyringException) {
            return null;
        }
    }
}
