using System.Security.Cryptography;
using Molo.FileManager;
using Molo.Secrets;
using Molo.Ssh;

namespace Molo.Tests;

public class NamesTests {
    [Theory]
    [InlineData("notes.txt", true)]
    [InlineData("a:b", false)]
    [InlineData("CON", false)]
    [InlineData("con.txt", false)]
    [InlineData("console", true)]
    [InlineData("ends with dot.", false)]
    [InlineData("what?", false)]
    [InlineData("..", false)]
    [InlineData("tab\there", false)]
    [InlineData("žluťoučký kůň", true)]
    public void WhatWindowsAllows(string name, bool fits) => Assert.Equal(fits, Names.FitsWindows(name));

    [Fact]
    public void FoldersFirstAndNumbersAsNumbers() {
        var arranged = Names.Arrange([
            new FileEntry("file10", 1, default, false), new FileEntry("file9", 1, default, false),
            new FileEntry("zeta", 0, default, true), new FileEntry("link", 0, default, false, IsLink: true, LinkToDirectory: true)], canGoUp: true);
        Assert.Equal(["..", "link", "zeta", "file9", "file10"], arranged.Select(e => e.Name));
        Assert.True(arranged[0].Up);
        Assert.False(arranged[0].Usable);
    }

    [Fact]
    public void TakenNamesOnWindowsIgnoreCase() {
        FileEntry[] there = [new("Report.PDF", 1, default, false), FileEntry.Parent()];
        Assert.Equal(["report.pdf"], Names.Taken(["report.pdf", "other", ".."], there, ignoreCase: true));
        Assert.Empty(Names.Taken(["report.pdf"], there, ignoreCase: false));
    }
}

public class LocalFolderTests : IDisposable {
    readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    [Fact]
    public void TypedPaths() {
        Assert.Equal(LocalFiles.Home, LocalFiles.Resolve(dir.Path, "~"));
        Assert.Equal(Path.Combine(dir.Path, "a"), LocalFiles.Resolve(dir.Path, "a\\"));
        Assert.Equal(Path.GetDirectoryName(dir.Path), LocalFiles.Resolve(dir.Path, ".."));
        Assert.Equal("C:\\", LocalFiles.Resolve(dir.Path, "C:\\"));
        Assert.Equal("C:\\", LocalFiles.Parent("C:\\Windows"));
        Assert.Equal("", LocalFiles.Parent("C:\\"));
    }

    [Fact]
    public async Task MakesRenamesAndSaysWhy() {
        var folder = new Folder(new LocalSide());
        await folder.OpenAsync(dir.Path);
        Assert.True(folder.Ready);
        Assert.Equal("..", Assert.Single(folder.Entries).Name);

        await folder.MakeFolderAsync("Nová složka");
        Assert.Equal("", folder.Error);
        Assert.Contains(folder.Entries, e => e.Name == "Nová složka" && e.IsDirectory);
        await folder.MakeFolderAsync("nová SLOŽKA");
        Assert.NotEqual("", folder.Error);
        await folder.MakeFolderAsync("a/b");
        Assert.NotEqual("", folder.Error);

        File.WriteAllText(dir.File("x.txt"), "x");
        await folder.RefreshAsync();
        Assert.Equal(["X.TXT"], folder.Taken(["X.TXT", "y"]));
        await folder.RenameAsync("x.txt", "Nová složka");
        Assert.NotEqual("", folder.Error);
        await folder.RenameAsync("x.txt", "X.txt");
        Assert.Equal("", folder.Error);
        Assert.Contains(folder.Entries, e => e.Name == "X.txt");

        string? stood = null;
        folder.Opened += name => stood = name;
        await folder.EnterAsync("Nová složka");
        await folder.UpAsync();
        Assert.Equal(dir.Path, folder.Path);
        Assert.Equal("Nová složka", stood);
    }

    [Fact]
    public async Task TheTopListsTheDrives() {
        var folder = new Folder(new LocalSide());
        await folder.OpenAsync("C:\\");
        await folder.UpAsync();
        Assert.Equal("", folder.Path);
        Assert.Contains(folder.Entries, e => e.Name == "C:\\");
        Assert.DoesNotContain(folder.Entries, e => e.Up);
    }
}

// Against the Linux server, since every channel is one: see Servers.
public class HostFilesTests : IDisposable {
    readonly TempDir dir = new();
    readonly List<IDisposable> owned = [];
    public void Dispose() {
        foreach (var o in Enumerable.Reverse(owned))
            o.Dispose();
        dir.Dispose();
    }

    HostFiles Open(Servers.Linux s) {
        var connector = new Connector(SshConfig.Parse("Host *\n  IdentityFile " + dir.File("none") + "\n  IdentityAgent none\n  StrictHostKeyChecking accept-new\n", dir.Path),
            () => KnownHosts.Load(dir.File("known_hosts")), new CredentialKeyring("Molo-test/"), new Answers()) { IdentityOf = (_, _, _) => "linux" };
        var pool = new SessionPool(connector) { Linger = TimeSpan.Zero };
        var files = new HostFiles(pool, "linux", new ConnectRequest(s.Host, s.Port, s.User, "linux"));
        owned.Add(pool);
        owned.Add(files);
        return files;
    }

    // A folder of the test's own where the user may write.
    static async Task<string> Scratch(Folder folder) {
        var name = "molo-test-" + Guid.NewGuid().ToString("N")[..6];
        foreach (var under in new[] { folder.Path, Sftp.Join(folder.Path, "home"), "/tmp" }) {
            await folder.OpenAsync(under);
            await folder.MakeFolderAsync(name);
            if (folder.Error == "" && folder.Find(name) != null) {
                await folder.EnterAsync(name);
                return folder.Path;
            }
        }
        throw new InvalidOperationException("Nowhere to write on the server");
    }

    static async Task Settle(HostFiles files) {
        for (var i = 0; i < 600 && files.Transfers.Any(t => !t.Over); i++)
            await Task.Delay(100);
    }

    [SkippableFact]
    public async Task FoldersGoThereAndBack() {
        var files = Open(Servers.LinuxSsh());
        var phases = new List<ConnectPhase>();
        files.Phase += phases.Add;
        var folder = new Folder(files);
        await folder.StartAsync();
        Assert.Equal("", folder.Error);
        Assert.Contains(ConnectPhase.Ready, phases);
        var scratch = await Scratch(folder);
        try {
            var source = Directory.CreateDirectory(dir.File("Projekt ěšč")).FullName;
            var data = RandomNumberGenerator.GetBytes(2 * 1024 * 1024 + 7);
            File.WriteAllBytes(Path.Combine(source, "big.bin"), data);
            Directory.CreateDirectory(Path.Combine(source, "sub", "deeper"));
            File.WriteAllText(Path.Combine(source, "sub", "deeper", "a.txt"), "ahoj");
            File.WriteAllText(dir.File("lone.txt"), "lone");

            var uploaded = new List<string>();
            files.Uploaded += uploaded.Add;
            files.Upload([source, dir.File("lone.txt")], scratch, replace: false);
            await Settle(files);
            var over = files.Transfers;
            Assert.All(over, t => Assert.Equal(TransferState.Done, t.State));
            Assert.Equal(2, over.Count);
            Assert.Equal(data.Length + 4, over[0].Tally.Done);
            Assert.Equal(2, over[0].Tally.FilesTotal);
            Assert.Equal([scratch, scratch], uploaded);

            await folder.RefreshAsync();
            Assert.Equal(["..", "Projekt ěšč", "lone.txt"], folder.Entries.Select(e => e.Name));
            Assert.Equal(["lone.txt"], folder.Taken(["lone.txt", "Lone.txt"]));

            // Again without replacing: it says so, and nothing changes.
            files.Upload([dir.File("lone.txt")], scratch, replace: false);
            await Settle(files);
            Assert.Equal(TransferState.Failed, files.Transfers[^1].State);
            Assert.Contains("lone.txt", files.Transfers[^1].Error);

            var back = Directory.CreateDirectory(dir.File("back")).FullName;
            files.Download(folder.Entries.Where(e => !e.Up), scratch, back, replace: false);
            await Settle(files);
            Assert.True(File.ReadAllBytes(Path.Combine(back, "Projekt ěšč", "big.bin")).AsSpan().SequenceEqual(data));
            Assert.Equal("ahoj", File.ReadAllText(Path.Combine(back, "Projekt ěšč", "sub", "deeper", "a.txt")));
            Assert.Equal("lone", File.ReadAllText(Path.Combine(back, "lone.txt")));
            Assert.Empty(Directory.GetFiles(back, "*.part", SearchOption.AllDirectories));

            // Replacing merges a folder and writes over a file.
            File.WriteAllText(Path.Combine(back, "lone.txt"), "old");
            files.Download(folder.Entries.Where(e => e.Name == "lone.txt"), scratch, back, replace: true);
            await Settle(files);
            Assert.Equal("lone", File.ReadAllText(Path.Combine(back, "lone.txt")));

            string? viewed = null;
            files.ReadyToView += path => viewed = path;
            files.View(folder.Find("lone.txt")!, scratch);
            // A quick one isn't among the transfers at all.
            for (var i = 0; i < 300 && viewed == null; i++)
                await Task.Delay(100);
            Assert.DoesNotContain(files.Transfers, t => t.Name == "lone.txt" && !t.Up && t.Where != back);
            Assert.NotNull(viewed);
            Assert.Equal("lone", File.ReadAllText(viewed));

            await folder.RenameAsync("lone.txt", "Projekt ěšč");
            Assert.NotEqual("", folder.Error);
            await folder.RemoveAsync(["Projekt ěšč", "lone.txt"]);
            Assert.Equal("", folder.Error);
            Assert.Equal(["..",], folder.Entries.Select(e => e.Name));
        } finally {
            await folder.UpAsync();
            await folder.RemoveAsync([Path.GetFileName(scratch)]);
        }
        Assert.Null(folder.Find(Path.GetFileName(scratch)));
    }

    [SkippableFact]
    public async Task StoppingLeavesNoHalfFile() {
        var files = Open(Servers.LinuxSsh());
        var folder = new Folder(files);
        await folder.StartAsync();
        var scratch = await Scratch(folder);
        try {
            File.WriteAllBytes(dir.File("huge.bin"), RandomNumberGenerator.GetBytes(64 * 1024 * 1024));
            files.Upload([dir.File("huge.bin")], scratch, replace: false);
            for (var i = 0; i < 200 && files.Transfers.All(t => t.Tally.Done == 0); i++)
                await Task.Delay(50);
            var t = Assert.Single(files.Transfers);
            Assert.Equal(TransferState.Running, t.State);
            files.Dismiss(t.Id);
            await Settle(files);
            Assert.Equal(TransferState.Stopped, t.State);
            await folder.RefreshAsync();
            Assert.Null(folder.Find("huge.bin"));
            files.Dismiss(t.Id);
            Assert.Empty(files.Transfers);
        } finally {
            await folder.UpAsync();
            await folder.RemoveAsync([Path.GetFileName(scratch)]);
        }
    }

    [SkippableFact]
    public async Task TypedPathsOnTheServer() {
        var files = Open(Servers.LinuxSsh());
        var folder = new Folder(files);
        await folder.StartAsync();
        var home = folder.Path;
        await folder.OpenAsync("/");
        Assert.Equal("/", folder.Path);
        Assert.DoesNotContain(folder.Entries, e => e.Up);
        await folder.OpenAsync("~");
        Assert.Equal(home, folder.Path);
        await folder.OpenAsync("/no/such/place");
        Assert.NotEqual("", folder.Error);
        Assert.Equal(home, folder.Path);
    }
}
