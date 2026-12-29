using Molo.Ssh;

namespace Molo.Tests;

public class SshConfigTests {
    const string Home = @"C:\Users\tester";

    [Fact]
    public void FirstValueWinsAndIdentityFilesAddUp() {
        var config = SshConfig.Parse("""
            Host web
              HostName web.example.com
              User deploy
              IdentityFile ~/.ssh/web
            Host *
              User nobody
              Port=2222
              IdentityFile "~/.ssh/all keys"
              ServerAliveInterval 15
            """, Home);
        var web = config.Resolve("web");
        Assert.Equal(("web.example.com", "deploy", 2222, 15), (web.HostName, web.User, web.Port, web.ServerAliveInterval!.Value));
        Assert.Equal([@"C:\Users\tester\.ssh\web", @"C:\Users\tester\.ssh\all keys"], web.IdentityFiles.Select(Path.GetFullPath));
        var other = config.Resolve("other");
        Assert.Equal(("other", "nobody"), (other.HostName, other.User));
    }

    [Fact]
    public void MolosPortAndUserWinLikeTheCommandLine() {
        var config = SshConfig.Parse("Host web\n  Port 2222\n  User deploy\n", Home);
        var r = config.Resolve("web", port: 22, user: "admin");
        Assert.Equal((22, "admin"), (r.Port, r.User));
        Assert.Equal("deploy", config.Resolve("web", port: 22, user: "").User);
    }

    [Fact]
    public void PatternsNegationAndDefaults() {
        var config = SshConfig.Parse("Host *.lan !nas.lan\n  User lan\n", Home);
        Assert.Equal("lan", config.Resolve("pi.lan").User);
        Assert.Equal(Environment.UserName, config.Resolve("nas.lan").User);
        Assert.Contains(config.Resolve("x").IdentityFiles, f => f.EndsWith("id_ed25519"));
    }

    [Fact]
    public void ProxyJumpAndProxyCommandTakeTurns() {
        var config = SshConfig.Parse("""
            Host inner
              ProxyJump admin@bastion:2200,ssh://second
              ProxyCommand nc %h %p
            Host direct
              ProxyJump none
            Host *
              ProxyJump bastion
            """, Home);
        var inner = config.Resolve("inner");
        Assert.Equal([new JumpHost("bastion", 2200, "admin"), new JumpHost("second", null, null)], inner.ProxyJump);
        Assert.Equal("", inner.ProxyCommand);
        Assert.True(inner.Behind);
        Assert.False(config.Resolve("direct").Behind);
        Assert.Equal(new JumpHost("::1", 22, "u"), SshConfig.ParseJump("u@[::1]:22"));
    }

    [Fact]
    public void TokensAndAlias() {
        var config = SshConfig.Parse("Host box\n  HostName %h.example.com\n  HostKeyAlias boxkey\n  IdentityFile ~/.ssh/%r@%h\n  User me\n", Home);
        var r = config.Resolve("box");
        Assert.Equal("box.example.com", r.HostName);
        Assert.Equal("boxkey", r.KeyName);
        Assert.EndsWith(@"me@box.example.com", r.IdentityFiles[0]);
    }

    [Fact]
    public void IncludeAndMatch() {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, ".ssh", "conf.d"));
        File.WriteAllText(Path.Combine(dir.Path, ".ssh", "conf.d", "a.conf"), "Host a\n  User from-include\n");
        File.WriteAllText(Path.Combine(dir.Path, ".ssh", "config"), "Include conf.d/*.conf\nMatch host b\n  User matched\nMatch exec \"true\"\n  User never\n");
        var config = SshConfig.Load(home: dir.Path);
        Assert.Equal("from-include", config.Resolve("a").User);
        Assert.Equal("matched", config.Resolve("b").User);
        Assert.Contains(config.Problems, p => p.Contains("Match exec"));
        Assert.NotEqual("never", config.Resolve("c").User);
    }

    [Fact]
    public void CommentsAndQuotes() {
        var config = SshConfig.Parse("# all\nHost q # trailing\n  User \"two words\"\n", Home);
        Assert.Equal("two words", config.Resolve("q").User);
    }
}
