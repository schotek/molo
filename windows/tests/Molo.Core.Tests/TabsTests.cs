using Molo.Tabs;

namespace Molo.Tests;

public class TabsTests {
    static string AreaOf(Workspace w, int pane) {
        var a = w.Panes.Single(p => p.Id == pane).Area;
        return $"{Math.Round(a.X * 100)} {Math.Round(a.Y * 100)} {Math.Round(a.Width * 100)} {Math.Round(a.Height * 100)}";
    }

    [Fact]
    public void SplitsMoveFocusAndClose() {
        var w = new Workspace();
        w.OpenTab("1", "one");
        var left = w.FocusedPane;
        w.Split("2", "two", true);
        var right = w.FocusedPane;
        w.Split("3", "three", false);
        var low = w.FocusedPane;
        Assert.Equal("0 0 50 100", AreaOf(w, left));
        Assert.Equal("50 0 50 50", AreaOf(w, right));
        Assert.Equal("50 50 50 50", AreaOf(w, low));

        w.MoveFocus(Direction.Left);
        Assert.Equal(left, w.FocusedPane);
        w.MoveFocus(Direction.Left);
        Assert.Equal(left, w.FocusedPane);
        w.MoveFocus(Direction.Right);
        Assert.Equal(right, w.FocusedPane);
        w.MoveFocus(Direction.Down);
        Assert.Equal(low, w.FocusedPane);
        w.MoveFocus(Direction.Up);
        Assert.Equal(right, w.FocusedPane);

        var divider = w.Dividers[0].Id;
        w.SetRatio(divider, 0.3);
        Assert.Equal("0 0 30 100", AreaOf(w, left));
        Assert.Equal("30 50 70 50", AreaOf(w, low));
        w.SetRatio(divider, -1);
        Assert.Equal("0 0 10 100", AreaOf(w, left));

        w.ClosePane(right);
        Assert.Equal("10 0 90 100", AreaOf(w, low));
        Assert.Equal(low, w.FocusedPane);
        w.ClosePane(left);
        Assert.Equal("0 0 100 100", AreaOf(w, low));
        Assert.Empty(w.Dividers);
        w.ClosePane(low);
        Assert.Equal(0, w.FocusedPane);
        Assert.Empty(w.Tabs);
    }

    [Fact]
    public void ShowBringsBackAndTabsStep() {
        var w = new Workspace();
        w.Show("1", "one");
        w.Show("2", "two");
        w.Split("3", "three", true);
        Assert.Equal(2, w.Tabs.Count);
        w.Show("2", "two");
        Assert.Equal("2", w.FocusedHost);
        w.Show("1", "one");
        Assert.Equal(0, w.CurrentTab);
        Assert.Equal(2, w.Tabs.Count);
        w.StepTab(-1);
        Assert.Equal(1, w.CurrentTab);
        w.StepTab(1);
        Assert.Equal(0, w.CurrentTab);

        Assert.Equal(2, w.LiveIn(1));
        w.SetLive(w.FocusedPane, false);
        Assert.Equal(2, w.LiveCount);
        Assert.False(w.LiveHosts.ContainsKey("1"));

        w.CurrentTab = 1;
        w.CloseTab(0);
        Assert.Equal(0, w.CurrentTab);
        Assert.Equal("2", w.FocusedHost);
        w.CloseTab(0);
        Assert.Equal(-1, w.CurrentTab);
        Assert.Empty(w.Panes);
        Assert.Equal(0, w.LiveCount);
    }

    [Fact]
    public void TunnelsHaveTabsOfTheirOwn() {
        var w = new Workspace();
        w.Show("1", "one");
        w.ShowTunnel("t", "db");
        Assert.Equal("t", w.Tabs[1].Tunnel);
        Assert.Equal(1, w.LiveCount);
        Assert.Equal("", w.FocusedHost);
        w.Show("1", "one");
        Assert.Equal(0, w.CurrentTab);
        w.ShowTunnel("t", "db");
        Assert.Equal(1, w.CurrentTab);
        w.ShowTunnel("u", "back");
        w.CloseTunnel("t");
        Assert.Equal(2, w.Tabs.Count);
        Assert.Equal("u", w.Tabs[1].Tunnel);
        w.CloseTunnel("");
        Assert.Equal(2, w.Tabs.Count);
    }
}
