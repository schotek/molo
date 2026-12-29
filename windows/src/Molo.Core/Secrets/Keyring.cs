namespace Molo.Secrets;

// Where passwords go, one per identity. Tests put a dictionary here.
public interface IKeyring {
    void Store(string identity, string label, string password);
    // Null when there is none.
    string? Lookup(string identity);
    // Having nothing to remove is not an error.
    void Clear(string identity);
}

public sealed class KeyringException(string message) : Exception(message);

public sealed class MemoryKeyring : IKeyring {
    public Dictionary<string, (string Label, string Password)> Entries { get; } = [];
    public void Store(string identity, string label, string password) => Entries[identity] = (label, password);
    public string? Lookup(string identity) => Entries.TryGetValue(identity, out var e) ? e.Password : null;
    public void Clear(string identity) => Entries.Remove(identity);
}
