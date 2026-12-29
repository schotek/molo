using Molo.Secrets;
using Molo.Store;
using Molo.Text;

namespace Molo.Tests;

public class HostBookTests : IDisposable {
    readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    static HostFields Fields(string address, string label = "", string folder = "", string id = "", string port = "22", string user = "") =>
        new(id, label, address, port, user, null, folder);

    [Fact]
    public void SearchIgnoresAccentsAndCase() {
        Assert.True(HostBook.Matches("Pražský hrad root@10.0.0.1", "prazsky ROOT"));
        Assert.False(HostBook.Matches("Pražský hrad", "brno"));
        Assert.True(HostBook.Matches("anything", "  "));
    }

    [Fact]
    public void RowsSortNumericallyAndGroupIntoFolders() {
        var keyring = new MemoryKeyring();
        var book = new HostBook(dir.Path, keyring);
        book.SaveHost(Fields("a", "web10"), "", false);
        book.SaveHost(Fields("b", "web9"), "", false);
        book.SaveHost(Fields("c", "Žižkov", "Praha"), "", false);
        book.SaveHost(Fields("d", "db", "praha "), "", false);
        Assert.Equal(["Praha"], book.Folders);

        var rows = book.Rows("", new HashSet<string>());
        Assert.Equal(["web9", "web10", "Praha", "db", "Žižkov"], rows.Select(r => r.Name));
        Assert.True(rows[2].IsFolder);
        Assert.Equal(2, rows[2].Hosts.Count);

        var closed = book.Rows("", new HashSet<string> { "Praha" });
        Assert.Equal(["web9", "web10", "Praha"], closed.Select(r => r.Name));
        Assert.True(closed[2].Closed);
        // Searching looks into closed folders.
        Assert.Equal(["Praha", "Žižkov"], book.Rows("zizk", new HashSet<string> { "Praha" }).Select(r => r.Name));
    }

    [Fact]
    public void PasswordsAreSharedOnlyWhenAsked() {
        var keyring = new MemoryKeyring();
        var book = new HostBook(dir.Path, keyring);
        var a = book.SaveHost(Fields("a"), "one", false);
        var identity = book.Info(a).Host.Identity;
        var b = book.SaveHost(Fields("b"), "", false);
        // As an import would leave them: two hosts with one login.
        var store = HostStore.Load(dir.Path);
        store.Host(b)!.Identity = identity;
        store.Save(dir.Path);
        book.Reload();
        Assert.Equal(1, book.Info(a).SharedWith);

        book.SaveHost(Fields("b", id: b), "two", everywhere: false);
        Assert.NotEqual(identity, book.Info(b).Host.Identity);
        Assert.Equal("one", keyring.Lookup(identity));
        Assert.Equal("two", book.PasswordToType(b));

        book.SaveHost(Fields("a", id: a), "three", everywhere: true);
        Assert.Equal("three", keyring.Lookup(identity));

        book.RemoveHost(a);
        Assert.Null(keyring.Lookup(identity));
        Assert.Throws<StoreException>(() => book.SaveHost(Fields("a", id: a), "", false));
    }

    [Theory]
    [InlineData("", "22", "", "")]
    [InlineData("a b", "22", "", "")]
    [InlineData("a", "0", "", "")]
    [InlineData("a", "70000", "", "")]
    [InlineData("a", "x", "", "")]
    [InlineData("a", "22", "r oot", "")]
    [InlineData("a", "22", "", "two\nlines")]
    public void ChecksWhatIsTyped(string address, string port, string user, string password) {
        Assert.NotNull(HostBook.Problem(Fields(address, port: port, user: user), password));
    }

    [Fact]
    public void FoldersKeepOneSpellingAndRename() {
        var book = new HostBook(dir.Path, new MemoryKeyring());
        var a = book.SaveHost(Fields("a", folder: "Praha"), "", false);
        var b = book.SaveHost(Fields("b"), "", false);
        book.MoveHost(b, "PRAHA");
        Assert.Equal("Praha", book.Info(b).Host.Folder);
        book.RenameFolder("Praha", "Brno");
        Assert.Equal(["Brno"], book.Folders);
        Assert.Equal("Brno", book.Info(a).Host.Folder);
    }

    [Fact]
    public void PasswordWithControlCharactersIsNotTyped() {
        var keyring = new MemoryKeyring();
        var book = new HostBook(dir.Path, keyring);
        var a = book.SaveHost(Fields("a"), "ok", false);
        keyring.Store(book.Info(a).Host.Identity, "", "bad\x1b[");
        Assert.Throws<StoreException>(() => book.PasswordToType(a));
        var b = book.SaveHost(Fields("b"), "", false);
        Assert.Throws<StoreException>(() => book.PasswordToType(b));
    }
}

public class TranslatorTests {
    static readonly string Catalogs = Fixture.Path("i18n");

    [Fact]
    public void CzechWithPluralsAndFallback() {
        var cs = new Translator("cs", [Catalogs]);
        Assert.Equal("%1 má jiný klíč", cs["%1 has another key"]);
        Assert.Equal("Pražský má jiný klíč", cs.Format("%1 has another key", "Pražský"));
        Assert.Equal("2 z nich už tam jsou. Nahradit?", cs.Get("%Ln of them exist there already. Replace them?", 2));
        Assert.Equal("5 z nich už tam je. Nahradit?", cs.Get("%Ln of them exist there already. Replace them?", 5));
        Assert.Equal("Not in any catalog", cs["Not in any catalog"]);
        // An argument is put in once, never read again.
        Assert.Equal("%2 má jiný klíč", cs.Format("%1 has another key", "%2", "x"));
        Assert.Equal("cs", Translator.LanguageOf(new System.Globalization.CultureInfo("cs-CZ")));
        Assert.Equal("pt-BR", Translator.LanguageOf(new System.Globalization.CultureInfo("pt-BR")));
    }
}
