using System.Text.Json.Nodes;
using Molo.Store;

namespace Molo.Tests;

public class StoreTests {
    [Fact]
    public void MissingFileIsEmpty() {
        using var dir = new TempDir();
        var store = HostStore.Load(dir.Path);
        Assert.Empty(store.Hosts);
        Assert.Empty(store.Tunnels);
    }

    [Fact]
    public void DamagedFileIsAnErrorNotEmpty() {
        using var dir = new TempDir();
        File.WriteAllText(HostStore.FileIn(dir.Path), "{ not json");
        Assert.Throws<StoreException>(() => HostStore.Load(dir.Path));
        File.WriteAllText(HostStore.FileIn(dir.Path), "[]");
        Assert.Throws<StoreException>(() => HostStore.Load(dir.Path));
    }

    [Fact]
    public void RoundTripsEveryField() {
        using var dir = new TempDir();
        var store = new HostStore();
        store.Hosts.Add(new Host { Id = "h1", Label = "Žluťoučký", Address = "a.example", Port = 2200, Username = "u", Identity = "i", Ai = true, Folder = "F" });
        store.Tunnels.Add(new Tunnel { Id = "t1", Label = "T", Host = "h1", Remote = true, BindAddress = "0.0.0.0", BindPort = 1, TargetAddress = "b", TargetPort = 2, Unverified = true, Browser = false });
        store.Save(dir.Path);
        var back = HostStore.Load(dir.Path);
        Assert.Equal(store.ToJson().ToJsonString(), back.ToJson().ToJsonString());
        Assert.Equal(1, (int)JsonNode.Parse(File.ReadAllText(HostStore.FileIn(dir.Path)))!["version"]!);
    }

    [Fact]
    public void ReadsWhatLinuxLeavesOutAsDefaults() {
        var store = HostStore.FromJson(JsonNode.Parse("""{"hosts":[{"id":"x","address":"a","port":"22"}],"tunnels":[{"id":"t"}]}""")!.AsObject());
        Assert.Equal(22, store.Hosts[0].Port);
        Assert.False(store.Hosts[0].Ai);
        Assert.True(store.Tunnels[0].Browser);
        Assert.Equal("a", store.Hosts[0].Name);
    }

    [Theory]
    [InlineData("  Home \t lab ", "Home lab")]
    [InlineData("a\x200Bb", "ab")]
    [InlineData("x\x0007y", "xy")]
    public void FolderNamesAreOneVisibleLine(string typed, string expected) => Assert.Equal(expected, HostStore.FolderName(typed));

    [Fact]
    public void FolderNamesStopAtAHundred() => Assert.Equal(100, HostStore.FolderName(new string('x', 300)).Length);

    [Theory]
    [InlineData("abc-123", true)]
    [InlineData("", false)]
    [InlineData("a/b", false)]
    [InlineData("a b", false)]
    public void Ids(string id, bool valid) => Assert.Equal(valid, Store.Ids.IsValid(id));
}
