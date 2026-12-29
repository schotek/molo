using System.Collections.ObjectModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Molo.Store;
using Molo.Tabs;
using Molo.Tunnels;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using static Molo.Text.Tr;

namespace Molo.App;

public sealed partial class MainWindow : Window {
    readonly Workspace workspace = new();
    readonly Dictionary<int, Pane> panes = [];
    readonly List<Sizer> dividers = [];
    readonly ObservableCollection<RowItem> rows = [];
    readonly FileSystemWatcher watcher;
    readonly DispatcherTimer reloadSoon = new() { Interval = TimeSpan.FromMilliseconds(80) };
    readonly ObservableCollection<TunnelItem> tunnelRows = [];
    readonly Tray tray = new();
    // Which tunnels were on, so one that goes off takes its tab along.
    Dictionary<string, bool> tunnelsOn = [];
    int focusedBefore;
    // leaving: hidden in the notification area; closing: for good.
    bool syncingTabs, leaving, listsTunnels, quitting, closing;
    double sideWidthAtDrag;

    static App Molo => App.Current!;
    HostBook Hosts => Molo.Hosts;

    public MainWindow() {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        AppWindow.Resize(new SizeInt32(1200, 760));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "molo.ico"));
        AppWindow.Closing += OnClosing;

        Search.PlaceholderText = T("Search hosts") + "  (Ctrl+Shift+F)";
        AddText.Text = T("New host");
        ToolTipService.SetToolTip(AddButton, T("New host") + " (Ctrl+Shift+N)");
        ToolTipService.SetToolTip(HelpButton, T("Keyboard shortcuts") + " (Ctrl+Shift+H)");
        EmptyText.Text = T("Pick a host on the left to connect to it, or add one with Ctrl+Shift+N.");
        SideColumn.Width = new GridLength(Molo.Preferences.SideWidth);

        HostsItem.Text = T("Hosts");
        TunnelsItem.Text = T("Tunnels");
        SideSwitch.SelectionChanged += (_, _) => ListTunnels(SideSwitch.SelectedItem == TunnelsItem);
        Notice.Title = "";
        HostList.ItemsSource = rows;
        HostList.ItemClick += (_, e) => {
            if (e.ClickedItem is RowItem row) Activate(row);
            else if (e.ClickedItem is TunnelItem tunnel) Activate(tunnel);
        };
        HostList.KeyDown += OnListKey;
        HostList.RightTapped += OnListMenu;
        Search.TextChanged += (_, _) => FillList();
        Search.KeyDown += OnSearchKey;
        AddButton.Click += (_, _) => _ = listsTunnels ? EditTunnel("") : EditHost("");
        HelpButton.Click += (_, _) => _ = ShowHelp();
        Root.PreviewKeyDown += OnKey;

        SideSizer.Dragged += by => {
            var width = Math.Clamp(sideWidthAtDrag + by, Preferences.LeastSideWidth, Math.Max(Preferences.LeastSideWidth, Root.ActualWidth - 340));
            SideColumn.Width = new GridLength(width);
        };
        SideSizer.PointerPressed += (_, _) => sideWidthAtDrag = SideColumn.ActualWidth;
        SideSizer.Done += () => Molo.Preferences.SideWidth = SideColumn.ActualWidth;
        SideSizer.Reset += () => {
            SideColumn.Width = new GridLength(Preferences.UsualSideWidth);
            Molo.Preferences.SideWidth = Preferences.UsualSideWidth;
        };

        Tabs.SelectionChanged += (_, _) => {
            if (!syncingTabs && Tabs.SelectedIndex >= 0) {
                workspace.CurrentTab = Tabs.SelectedIndex;
                FocusPane();
            }
        };
        Tabs.TabCloseRequested += (sender, e) => _ = CloseTab(Tabs.TabItems.IndexOf(e.Tab));
        Tabs.SizeChanged += (_, _) => UpdateDragRegion();
        TabFooter.SizeChanged += (_, _) => UpdateDragRegion();
        PaneCanvas.SizeChanged += (_, _) => Layout();
        workspace.Changed += Sync;

        // An import in a terminal, or another Molo's change, shows up here.
        watcher = new FileSystemWatcher(Hosts.Directory, "hosts.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        // A lambda: a WinRT method handed over as the delegate doesn't marshal.
        void Soon() => DispatcherQueue.TryEnqueue(() => reloadSoon.Start());
        watcher.Changed += (_, _) => Soon();
        watcher.Created += (_, _) => Soon();
        watcher.Renamed += (_, _) => Soon();
        watcher.EnableRaisingEvents = true;
        reloadSoon.Tick += (_, _) => {
            reloadSoon.Stop();
            Hosts.Reload();
            FillList();
            Sync();
        };

        FillList();
        Sync();
        Root.Loaded += (_, _) => Search.Focus(FocusState.Programmatic);
    }

    // Once the app has what runs the tunnels.
    public void Start() {
        Molo.Tunnels.Changed += () => DispatcherQueue.TryEnqueue(TunnelsChanged);
        Molo.Tunnels.Failed += (_, message) => DispatcherQueue.TryEnqueue(() => ShowNotice(message));
        TunnelItem.Switched = (item, on) => _ = Switch(item.Row, on);
        tray.Clicked = Molo.ShowWindow;
        tray.Menu = () => [
            (T("Open Molo"), Molo.ShowWindow),
            ("", () => { }),
            (T("Stop the tunnels and quit"), Quit),
        ];
        TunnelsChanged();
        statsBar = new StatsBar(Molo.Stats, Molo.Sessions);
        Grid.SetRow(statsBar, 1);
        PaneHost.Children.Add(statsBar);
        WatchStats();
    }

    StatsBar? statsBar;

    // The server in front, while there is a connection to ask over: a live
    // terminal's, or the files'.
    void WatchStats() {
        if (Molo.Stats == null)
            return;
        var f = workspace.Panes.FirstOrDefault(p => p.Focused);
        Molo.Stats.Host = f != null && f.Host.Length > 0 && (f.Files || f.Live) ? f.Host : "";
        statsBar?.Refresh();
    }

    void ShowNotice(string message) {
        Notice.Message = message;
        Notice.IsOpen = true;
    }

    // ---- Tunnels ----

    void ListTunnels(bool tunnels) {
        if (listsTunnels == tunnels)
            return;
        listsTunnels = tunnels;
        SideSwitch.SelectedItem = tunnels ? TunnelsItem : HostsItem;
        HostList.ItemTemplateSelector = (DataTemplateSelector)Root.Resources[tunnels ? "TunnelTemplates" : "RowTemplates"];
        HostList.ItemsSource = tunnels ? tunnelRows : rows;
        Search.PlaceholderText = tunnels ? T("Search tunnels") + "  (Ctrl+Shift+P)" : T("Search hosts") + "  (Ctrl+Shift+F)";
        AddText.Text = tunnels ? T("New tunnel") : T("New host");
        ToolTipService.SetToolTip(AddButton, AddText.Text + " (Ctrl+Shift+N)");
        FillList();
    }

    void FillTunnels() {
        var now = Molo.Tunnels.Rows(Search.Text, Hosts.Folders, Molo.Preferences.ClosedTunnelFolders);
        // The same rows keep their items, so a switch isn't made anew under the pointer.
        if (now.Select(r => (r.Id, r.IsFolder, r.Name)).SequenceEqual(tunnelRows.Select(i => (i.Id, i.IsFolder, i.Row.Name))) && now.Count == tunnelRows.Count) {
            for (var i = 0; i < now.Count; i++)
                tunnelRows[i].Update(now[i]);
        } else {
            var selected = (HostList.SelectedItem as TunnelItem)?.Id;
            tunnelRows.Clear();
            foreach (var row in now)
                tunnelRows.Add(new TunnelItem(row));
            if (selected != null)
                HostList.SelectedItem = tunnelRows.FirstOrDefault(r => r.Id == selected && !r.IsFolder);
        }
        ListHint.Text = Molo.Tunnels.All().Count == 0 ? T("No tunnels yet. Add one with +").Replace("+", T("New tunnel")) : tunnelRows.Count == 0 ? T("No tunnel matches") : "";
        ListHint.Visibility = ListHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void TunnelsChanged() {
        if (Molo.Tunnels == null)
            return;
        var all = Molo.Tunnels.All();
        var on = Molo.Tunnels.OnCount;
        TunnelsItem.Text = on > 0 ? T("Tunnels (%1 on)", on.ToString()) : T("Tunnels");
        // One that was on and is now off, wherever that was, takes its tab along.
        var now = all.ToDictionary(t => t.Id, t => t.On);
        foreach (var (id, was) in tunnelsOn)
            if (was && now.TryGetValue(id, out var still) && !still && Molo.Tunnels.Row(id)?.State == TunnelState.Stopped)
                workspace.CloseTunnel(id);
        tunnelsOn = now;
        if (listsTunnels)
            FillTunnels();
        foreach (var pane in panes.Values.OfType<TunnelPane>())
            pane.Refresh();
        if (on > 0 && !AppWindow.IsVisible)
            tray.Show("Molo – " + T("Tunnels (%1 on)", on.ToString()));
        else
            tray.Hide();
        // Nothing keeps a closed window's Molo running any more.
        if (on == 0 && !AppWindow.IsVisible && leaving) {
            closing = true;
            Close();
        }
    }

    TunnelItem? PickedTunnel => HostList.SelectedItem as TunnelItem is { IsFolder: false } t ? t
        : Search.Text.Length > 0 ? tunnelRows.FirstOrDefault(t => !t.IsFolder) : null;

    void Activate(TunnelItem item) {
        if (item.IsFolder) {
            if (Search.Text.Length == 0) {
                Molo.Preferences.CloseTunnelFolder(item.Name, !item.Row.Closed);
                FillTunnels();
                HostList.SelectedItem = tunnelRows.FirstOrDefault(r => r.IsFolder && r.Name == item.Name);
            }
            return;
        }
        if (item.On)
            workspace.ShowTunnel(item.Id, item.Name);
        else
            _ = Switch(item.Row, true);
    }

    // An unverified one is asked about first: it may well open a port on the wrong side.
    async Task Switch(TunnelRow row, bool on) {
        if (!on) {
            Molo.Tunnels.Stop(row.Id);
            return;
        }
        var confirmed = false;
        if (row.Unverified) {
            if (!await Dialogs.Ask(Root.XamlRoot, T("Nobody has confirmed which way this tunnel goes. It would open %1 on the server and lead it to %2 on this computer. Start it?", row.From, row.To), T("Start"))) {
                TunnelsChanged();
                return;
            }
            confirmed = true;
        }
        Notice.IsOpen = false;
        workspace.ShowTunnel(row.Id, row.Name);
        Molo.Tunnels.Start(row.Id, confirmed);
    }

    async Task EditTunnel(string id) {
        if (Dialogs.Open > 0)
            return;
        var (outcome, saved) = await TunnelDialog.Edit(Root.XamlRoot, Hosts, id);
        if (outcome == Dialogs.HostOutcome.DeleteRequested) {
            var row = Molo.Tunnels.Row(id);
            if (row != null && await Dialogs.Ask(Root.XamlRoot, T("Delete the tunnel %1? This can't be undone.", row.Name), T("Delete"))) {
                workspace.CloseTunnel(id);
                Molo.Tunnels.Stop(id);
                Change(() => Hosts.RemoveTunnel(id));
            }
        } else if (outcome == Dialogs.HostOutcome.Saved) {
            Molo.Tunnels.Restart(saved);
            ListTunnels(true);
            FillList();
            Sync();
            if (tunnelRows.FirstOrDefault(r => r.Id == saved) is { } item)
                HostList.ScrollIntoView(item);
        }
    }

    void ShowTunnelMenu(TunnelItem item, UIElement at, Point where) {
        var menu = new MenuFlyout();
        void Add(string text, Action act, string keys = "") {
            var entry = new MenuFlyoutItem { Text = text, KeyboardAcceleratorTextOverride = keys };
            entry.Click += (_, _) => act();
            menu.Items.Add(entry);
        }
        if (item.IsFolder) {
            Add(T("Rename…"), () => _ = RenameFolder(item.Name));
        } else {
            Add(item.On ? T("Turn off") : T("Turn on"), () => _ = Switch(item.Row, !item.On));
            if (item.On)
                Add(T("Show"), () => workspace.ShowTunnel(item.Id, item.Name));
            menu.Items.Add(new MenuFlyoutSeparator());
            Add(T("Edit tunnel"), () => _ = EditTunnel(item.Id), "Ctrl+Shift+E");
            Add(T("Delete"), async () => {
                if (await Dialogs.Ask(Root.XamlRoot, T("Delete the tunnel %1? This can't be undone.", item.Name), T("Delete"))) {
                    workspace.CloseTunnel(item.Id);
                    Molo.Tunnels.Stop(item.Id);
                    Change(() => Hosts.RemoveTunnel(item.Id));
                }
            });
        }
        menu.ShowAt(at, where);
    }

    // ---- The side list ----

    void FillList() {
        if (listsTunnels) {
            FillTunnels();
            return;
        }
        var selected = (HostList.SelectedItem as RowItem)?.Id;
        var live = workspace.LiveHosts;
        rows.Clear();
        foreach (var row in Hosts.Rows(Search.Text, Molo.Preferences.ClosedFolders))
            rows.Add(new RowItem(row) { Live = live.ContainsKey(row.Id) });
        if (selected != null)
            HostList.SelectedItem = rows.FirstOrDefault(r => r.Id == selected && !r.IsFolder);
        ListHint.Text = Hosts.Error != null ? T("The hosts can't be read: %1", Hosts.Error)
            : Hosts.Store.Hosts.Count == 0 ? T("No hosts yet. Add one with the button below.")
            : rows.Count == 0 ? T("Nothing matches") : "";
        ListHint.Visibility = ListHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // Nothing is picked until the arrows go for a row; what is typed picks its first match.
    RowItem? Picked => HostList.SelectedItem as RowItem is { IsFolder: false } r ? r
        : Search.Text.Length > 0 ? rows.FirstOrDefault(r => !r.IsFolder) : null;

    void Activate(RowItem row) {
        if (row.IsFolder) {
            // While searching all of them are open.
            if (Search.Text.Length == 0) {
                Molo.Preferences.CloseFolder(row.Name, !row.Row.Closed);
                FillList();
                HostList.SelectedItem = rows.FirstOrDefault(r => r.IsFolder && r.Name == row.Name);
            }
            return;
        }
        Show(row.Id, row.Name);
    }

    void OnSearchKey(object sender, KeyRoutedEventArgs e) {
        switch (e.Key) {
        case VirtualKey.Down:
        case VirtualKey.Up:
            if (HostList.Items.Count == 0) break;
            HostList.SelectedIndex = e.Key == VirtualKey.Down ? 0 : HostList.Items.Count - 1;
            (HostList.ContainerFromIndex(HostList.SelectedIndex) as ListViewItem)?.Focus(FocusState.Keyboard);
            e.Handled = true;
            break;
        case VirtualKey.Escape:
            if (Search.Text.Length > 0) Search.Text = ""; else FocusPane();
            e.Handled = true;
            break;
        case VirtualKey.Enter:
            if (listsTunnels) {
                if (PickedTunnel is { } tunnel) _ = Switch(tunnel.Row, !tunnel.On);
            } else if (Picked is { } host)
                Show(host.Id, host.Name);
            e.Handled = true;
            break;
        }
    }

    void OnListKey(object sender, KeyRoutedEventArgs e) {
        if (e.Key == VirtualKey.Enter && HostList.SelectedItem is RowItem row) {
            Activate(row);
            e.Handled = true;
        } else if (e.Key == VirtualKey.Enter && HostList.SelectedItem is TunnelItem tunnel) {
            Activate(tunnel);
            e.Handled = true;
        } else if (e.Key == VirtualKey.Escape) {
            Search.Focus(FocusState.Keyboard);
            e.Handled = true;
        }
    }

    void OnListMenu(object sender, RightTappedRoutedEventArgs e) {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TunnelItem tunnel) {
            e.Handled = true;
            ShowTunnelMenu(tunnel, (UIElement)e.OriginalSource, e.GetPosition((UIElement)e.OriginalSource));
            return;
        }
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not RowItem row)
            return;
        e.Handled = true;
        var menu = new MenuFlyout();
        MenuFlyoutItem Item(string text, Action act, string? keys = null) {
            var item = new MenuFlyoutItem { Text = text, KeyboardAcceleratorTextOverride = keys ?? "" };
            item.Click += (_, _) => act();
            return item;
        }
        if (row.IsFolder) {
            menu.Items.Add(Item(T("Rename…"), () => _ = RenameFolder(row.Name)));
        } else {
            menu.Items.Add(Item(T("Connect"), () => Show(row.Id, row.Name)));
            menu.Items.Add(Item(T("New tab"), () => { workspace.OpenTab(row.Id, row.Name); }));
            menu.Items.Add(Item(T("Files of the host"), () => workspace.ShowFiles(row.Id, row.Name), "Ctrl+Shift+O"));
            if (workspace.FocusedPane != 0) {
                menu.Items.Add(Item(T("Split side by side"), () => workspace.Split(row.Id, row.Name, true)));
                menu.Items.Add(Item(T("Split top and bottom"), () => workspace.Split(row.Id, row.Name, false)));
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item(T("Edit host"), () => _ = EditHost(row.Id), "Ctrl+Shift+E"));
            var move = new MenuFlyoutSubItem { Text = T("Move to folder") };
            foreach (var folder in Hosts.Folders.Where(f => f != row.Row.Folder))
                move.Items.Add(Item(folder, () => Change(() => Hosts.MoveHost(row.Id, folder))));
            if (move.Items.Count > 0)
                move.Items.Add(new MenuFlyoutSeparator());
            move.Items.Add(Item(T("New folder…"), () => _ = NewFolder(row.Id)));
            if (row.Row.Folder.Length > 0)
                move.Items.Add(Item(T("Take out of the folder"), () => Change(() => Hosts.MoveHost(row.Id, ""))));
            menu.Items.Add(move);
            menu.Items.Add(Item(T("Delete"), () => _ = RemoveHost(row.Id)));
        }
        menu.ShowAt((UIElement)e.OriginalSource, e.GetPosition((UIElement)e.OriginalSource));
    }

    async void Change(Action change) {
        try {
            await Task.Run(change);
        } catch (StoreException e) {
            await Dialogs.Tell(Root.XamlRoot, e.Message);
        }
        FillList();
        Sync();
    }

    async Task NewFolder(string id) {
        if (await Dialogs.AskName(Root.XamlRoot, T("New folder"), "", T("Create")) is { } name)
            Change(() => Hosts.MoveHost(id, name));
    }

    async Task RenameFolder(string folder) {
        if (await Dialogs.AskName(Root.XamlRoot, T("Rename folder"), folder, T("Rename")) is not { } name || name == folder)
            return;
        var other = Hosts.Folders.FirstOrDefault(f => f != folder && string.Equals(f, name, StringComparison.OrdinalIgnoreCase));
        if (other != null && !await Dialogs.Ask(Root.XamlRoot, T("There already is a folder %1. Put the hosts of both together?", other), T("Put together")))
            return;
        var closed = Molo.Preferences.ClosedFolders.Contains(folder);
        Molo.Preferences.CloseFolder(folder, false);
        if (closed)
            Molo.Preferences.CloseFolder(name, true);
        Change(() => Hosts.RenameFolder(folder, name));
    }

    async Task EditHost(string id) {
        if (Dialogs.Open > 0)
            return;
        var (outcome, saved) = await Dialogs.EditHost(Root.XamlRoot, Hosts, id);
        if (outcome == Dialogs.HostOutcome.DeleteRequested)
            await RemoveHost(id);
        else if (outcome == Dialogs.HostOutcome.Saved) {
            FillList();
            Sync();
            if (rows.FirstOrDefault(r => r.Id == saved) is { } row)
                HostList.ScrollIntoView(row);
        }
    }

    async Task RemoveHost(string id) {
        var info = Hosts.Info(id);
        var question = info.Tunnels > 0
            ? N("Delete %1 and its %Ln tunnels? This can't be undone.", info.Tunnels, info.Host.Name)
            : T("Delete %1? This can't be undone.", info.Host.Name);
        if (await Dialogs.Ask(Root.XamlRoot, question, T("Delete"))) {
            // Its tunnels would otherwise run on unseen.
            foreach (var t in Hosts.Store.Tunnels.Where(t => t.Host == id))
                workspace.CloseTunnel(t.Id);
            Molo.Tunnels.StopHost(id);
            Change(() => Hosts.RemoveHost(id));
        }
    }

    // ---- Tabs and panes ----

    void Show(string id, string name) {
        var before = workspace.FocusedPane;
        workspace.Show(id, name);
        // Already in front, so nothing changed to move the keyboard there.
        if (workspace.FocusedPane == before)
            FocusPane();
    }

    Pane? Focused => panes.GetValueOrDefault(workspace.FocusedPane);
    TerminalPane? FocusedTerminal => Focused as TerminalPane;

    public void FocusPane() {
        if (Focused is { } pane)
            pane.TakeFocus();
        else
            Search.Focus(FocusState.Programmatic);
    }

    void Sync() {
        var placed = workspace.Panes;
        foreach (var p in placed.Where(p => !panes.ContainsKey(p.Id))) {
            Pane pane = p.Tunnel.Length > 0 ? new TunnelPane(p.Id, p.Host, p.Tunnel, p.Name)
                : p.Files ? new FilesPane(p.Id, p.Host, Hosts.NameOf(p.Host, p.Name), (DataTemplate)Root.Resources["FileTemplate"])
                : new TerminalPane(p.Id, p.Host, Hosts.NameOf(p.Host, p.Name));
            pane.Entered += t => workspace.FocusPane(t.PaneId);
            pane.LiveChanged += t => {
                workspace.SetLive(t.PaneId, t.Live);
                MarkLive();
            };
            pane.CloseRequested += t => _ = ClosePane(t);
            pane.CheckKeyRequested += t => _ = CheckKey(t);
            pane.ShortcutPressed += (_, key) => Do(key);
            if (pane is TerminalPane terminal)
                terminal.MenuRequested += ShowTerminalMenu;
            panes[p.Id] = pane;
            PaneCanvas.Children.Add(pane);
        }
        foreach (var id in panes.Keys.Where(id => placed.All(p => p.Id != id)).ToList()) {
            panes[id].Close();
            PaneCanvas.Children.Remove(panes[id]);
            panes.Remove(id);
        }
        Layout();

        syncingTabs = true;
        var tabs = workspace.Tabs;
        while (Tabs.TabItems.Count > tabs.Count)
            Tabs.TabItems.RemoveAt(Tabs.TabItems.Count - 1);
        while (Tabs.TabItems.Count < tabs.Count)
            Tabs.TabItems.Add(new TabViewItem());
        for (var i = 0; i < tabs.Count; i++) {
            var item = (TabViewItem)Tabs.TabItems[i];
            var glyph = tabs[i].Tunnel.Length > 0 ? "\xE71B" : tabs[i].Files ? "\xE8B7" : "\xE756";
            if ((item.IconSource as FontIconSource)?.Glyph != glyph)
                item.IconSource = new FontIconSource { Glyph = glyph };
            var name = tabs[i].Tunnel.Length > 0 ? Molo.Tunnels?.Row(tabs[i].Tunnel)?.Name ?? tabs[i].Name : Hosts.NameOf(tabs[i].Host, tabs[i].Name);
            if (tabs[i].Files)
                name = T("%1: files", name);
            if (!Equals(item.Header, name))
                item.Header = name;
            item.Opacity = tabs[i].Live || tabs[i].Files || tabs[i].Tunnel.Length > 0 ? 1 : 0.6;
        }
        Tabs.SelectedIndex = workspace.CurrentTab;
        syncingTabs = false;

        var focused = workspace.FocusedPane;
        Title = focused != 0 ? Hosts.NameOf(workspace.FocusedHost, workspace.FocusedName) + " – Molo" : "Molo";
        TitleText.Text = Title;
        Empty.Visibility = placed.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MarkLive();
        WatchStats();
        if (focused != focusedBefore) {
            focusedBefore = focused;
            // The last terminal is gone, and the keyboard with it.
            if (focused == 0 && Dialogs.Open == 0)
                Search.Focus(FocusState.Programmatic);
            else
                FocusPane();
        }
        DispatcherQueue.TryEnqueue(UpdateDragRegion);
    }

    void MarkLive() {
        var live = workspace.LiveHosts;
        foreach (var row in rows)
            row.Live = live.ContainsKey(row.Id);
    }

    void Layout() {
        double width = PaneCanvas.ActualWidth, height = PaneCanvas.ActualHeight;
        foreach (var p in workspace.Panes) {
            var pane = panes[p.Id];
            pane.Visibility = p.Shown ? Visibility.Visible : Visibility.Collapsed;
            pane.SetFocused(p.Focused, !p.Alone);
            if (!p.Shown)
                continue;
            double x = Math.Round(p.Area.X * width), y = Math.Round(p.Area.Y * height);
            Canvas.SetLeft(pane, x);
            Canvas.SetTop(pane, y);
            pane.Width = Math.Max(0, Math.Round(p.Area.Right * width) - x);
            pane.Height = Math.Max(0, Math.Round(p.Area.Bottom * height) - y);
        }
        foreach (var d in dividers)
            PaneCanvas.Children.Remove(d);
        dividers.Clear();
        foreach (var d in workspace.Dividers) {
            var sizer = new Sizer { Vertical = !d.SideBySide, ShowsLine = true };
            var a = d.Area;
            if (d.SideBySide) {
                sizer.Width = 8;
                sizer.Height = a.Height * height;
                Canvas.SetLeft(sizer, (a.X + a.Width * d.Ratio) * width - 4);
                Canvas.SetTop(sizer, a.Y * height);
            } else {
                sizer.Height = 8;
                sizer.Width = a.Width * width;
                Canvas.SetLeft(sizer, a.X * width);
                Canvas.SetTop(sizer, (a.Y + a.Height * d.Ratio) * height - 4);
            }
            var ratio = d.Ratio;
            sizer.Dragged += by => {
                var size = d.SideBySide ? a.Width * width : a.Height * height;
                if (size > 0)
                    workspace.SetRatio(d.Id, ratio + by / size);
            };
            sizer.Reset += () => workspace.SetRatio(d.Id, 0.5);
            dividers.Add(sizer);
            PaneCanvas.Children.Add(sizer);
        }
    }

    // Clicks on the tabs reach them; the rest of the title row drags the window.
    void UpdateDragRegion() {
        if (Root.XamlRoot == null || Tabs.ActualWidth <= 0)
            return;
        var scale = Root.XamlRoot.RasterizationScale;
        var tabs = Tabs.TransformToVisual(null).TransformBounds(new Rect(0, 0, Tabs.ActualWidth, Tabs.ActualHeight));
        var footer = TabFooter.TransformToVisual(null).TransformPoint(new Point(0, 0));
        var width = Math.Max(0, footer.X - tabs.X);
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        source.SetRegionRects(NonClientRegionKind.Passthrough, [
            new RectInt32((int)(tabs.X * scale), (int)(tabs.Y * scale), (int)(width * scale), (int)(tabs.Height * scale)),
        ]);
    }

    // Runs the action, after asking when it would cut live connections.
    async Task<bool> HangUpThen(int live, string name, Action action) {
        if (live == 0
            || (live == 1 && await Dialogs.Ask(Root.XamlRoot, T("Disconnect from %1? Whatever is running in the terminal ends.", name), T("Disconnect")))
            || (live > 1 && await Dialogs.Ask(Root.XamlRoot, N("Close %Ln live terminals? Whatever is running in them ends.", live), T("Disconnect")))) {
            action();
            return true;
        }
        return false;
    }

    async Task ClosePane(Pane pane) {
        if (pane is FilesPane) {
            if (await StopTransfers(pane.Live))
                workspace.ClosePane(pane.PaneId);
            return;
        }
        await HangUpThen(pane.Live ? 1 : 0, Hosts.NameOf(pane.HostId, pane.HostName), () => workspace.ClosePane(pane.PaneId));
    }

    // Whether there are none, or they may stop.
    async Task<bool> StopTransfers(bool any) =>
        !any || await Dialogs.Ask(Root.XamlRoot, T("Files are still being transferred. Stop that?"), T("Stop"));

    async Task CloseTab(int index) {
        if (index < 0 || index >= workspace.Tabs.Count)
            return;
        var tab = workspace.Tabs[index];
        if (await StopTransfers(workspace.TransfersIn(index)))
            await HangUpThen(workspace.LiveIn(index), Hosts.NameOf(tab.Host, tab.Name), () => workspace.CloseTab(index));
    }

    // The window's close button, Alt+F4 and Ctrl+Shift+Q all ask the same.
    void OnClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs e) {
        if (closing) {
            Shutdown();
            return;
        }
        e.Cancel = true;
        _ = TryClose();
    }

    async Task TryClose() {
        if (!await StopTransfers(workspace.TransfersIn(-1)))
            return;
        var first = workspace.LiveHosts.FirstOrDefault();
        if (workspace.LiveCount > 0 && !await HangUpThen(workspace.LiveCount, Hosts.NameOf(first.Key ?? "", first.Value ?? ""), () => { }))
            return;
        // Tunnels run inside Molo: closing the window leaves them on, in the notification area.
        if (!quitting && Molo.Tunnels.OnCount > 0) {
            leaving = true;
            foreach (var id in panes.Keys.ToList())
                if (panes[id] is not TunnelPane)
                    workspace.ClosePane(id);
            AppWindow.Hide();
            TunnelsChanged();
            return;
        }
        closing = true;
        Close();
    }

    // Back from the notification area, or from a second start.
    public void Reveal() {
        leaving = false;
        AppWindow.Show();
        Activate();
        TunnelsChanged();
    }

    // From the notification area: the tunnels end with Molo.
    void Quit() {
        quitting = true;
        Molo.Tunnels.Dispose();
        _ = TryClose();
    }

    void Shutdown() {
        tray.Dispose();
        Molo.Tunnels?.Dispose();
        foreach (var pane in panes.Values)
            pane.Close();
        watcher.Dispose();
        Molo.Stats?.Dispose();
        Molo.Sessions.Dispose();
    }

    async Task CheckKey(Pane pane) {
        if (pane.KeyChanged is not { } key)
            return;
        if (!await Dialogs.ChangedKey(Root.XamlRoot, key, Hosts.NameOf(pane.HostId, pane.HostName)))
            return;
        try {
            Molo.KnownHosts().Trust(key.Host, key.Port, key.KeyType, key.Key);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            await Dialogs.Tell(Root.XamlRoot, e.Message);
            return;
        }
        foreach (var other in panes.Values.Where(p => p.HostId == pane.HostId && p.KeyChanged != null).ToList())
            other.Reconnect();
    }

    void ShowTerminalMenu(TerminalPane pane, Point at, bool selection) {
        workspace.FocusPane(pane.PaneId);
        var menu = new MenuFlyout();
        void Add(string text, string keys, Action act, bool enabled = true) {
            var item = new MenuFlyoutItem { Text = text, KeyboardAcceleratorTextOverride = keys, IsEnabled = enabled };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        var info = Hosts.Info(pane.HostId);
        Add(T("Copy the selected text"), "Ctrl+Shift+C", () => _ = pane.Copy(), selection);
        Add(T("Paste"), "Ctrl+Shift+V", () => _ = pane.Paste(), pane.Live);
        Add(T("Type the stored password"), "Ctrl+Shift+K", () => _ = TypePassword(pane), pane.Live && info.HasPassword);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(T("Split side by side"), "Ctrl+Shift+D", () => Do("Ctrl+Shift+D"));
        Add(T("Split top and bottom"), "Ctrl+Shift+S", () => Do("Ctrl+Shift+S"));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(T("Bigger text"), "Ctrl++", () => Do("Ctrl++"));
        Add(T("Smaller text"), "Ctrl+-", () => Do("Ctrl+-"));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(T("Close"), "Ctrl+Shift+W", () => _ = ClosePane(pane));
        menu.ShowAt(pane, new Point(at.X, at.Y + 2));
    }

    async Task TypePassword(TerminalPane pane) {
        try {
            var id = pane.HostId;
            var password = await Task.Run(() => Hosts.PasswordToType(id));
            pane.Type(password);
        } catch (StoreException e) {
            await Dialogs.Tell(Root.XamlRoot, e.Message);
        }
    }

    void SetFontSize(double size) {
        Molo.Preferences.FontSize = size;
        foreach (var pane in panes.Values)
            pane.SetFontSize(Molo.Preferences.FontSize);
    }

    // ---- The keyboard ----

    static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // Outside a terminal; inside one, its page sends the same names.
    void OnKey(object sender, KeyRoutedEventArgs e) {
        bool ctrl = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift), alt = Down(VirtualKey.Menu);
        if (!ctrl || alt)
            return;
        var k = e.Key;
        string? name = k switch {
            VirtualKey.Tab => shift ? "Ctrl+Shift+Tab" : "Ctrl+Tab",
            >= VirtualKey.A and <= VirtualKey.Z when shift => "Ctrl+Shift+" + (char)k,
            VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down when shift => "Ctrl+Shift+" + k,
            VirtualKey.Add or (VirtualKey)187 => "Ctrl++",
            VirtualKey.Subtract or (VirtualKey)189 => "Ctrl+-",
            VirtualKey.Number0 or VirtualKey.NumberPad0 when !shift => "Ctrl+0",
            _ => null,
        };
        // A text field keeps its own Ctrl+Shift+arrows, for selecting words.
        if (name != null && name.Contains("Shift+") && k is VirtualKey.Left or VirtualKey.Right && FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox)
            return;
        if (name != null && Do(name))
            e.Handled = true;
    }

    public bool Do(string key) {
        if (Dialogs.Open > 0)
            return false;
        var pane = Focused;
        var host = workspace.FocusedHost;
        var hostName = Hosts.NameOf(host, workspace.FocusedName);
        var known = Hosts.Store.Host(host) != null;
        switch (key) {
        case "Ctrl+Shift+F":
        case "Ctrl+Shift+P":
            ListTunnels(key == "Ctrl+Shift+P");
            Search.Focus(FocusState.Keyboard);
            Search.SelectAll();
            return true;
        case "Ctrl+Shift+N":
            _ = listsTunnels ? EditTunnel("") : EditHost("");
            return true;
        case "Ctrl+Shift+O":
            if (HostList.FocusState != FocusState.Unfocused || Search.FocusState != FocusState.Unfocused || pane == null) {
                if (Picked is not { } picked)
                    return false;
                workspace.ShowFiles(picked.Id, picked.Name);
            } else if (known)
                workspace.ShowFiles(host, hostName);
            return true;
        case "Ctrl+Shift+E" when listsTunnels && PickedTunnel is { } picked:
            _ = EditTunnel(picked.Id);
            return true;
        case "Ctrl+Shift+E":
            if (HostList.FocusState != FocusState.Unfocused || Search.FocusState != FocusState.Unfocused ? Picked is { } p && Go(() => _ = EditHost(p.Id)) : known && Go(() => _ = EditHost(host)))
                return true;
            return false;
        case "Ctrl+Shift+H":
            _ = ShowHelp();
            return true;
        case "Ctrl+Shift+Q":
            _ = TryClose();
            return true;
        case "Ctrl+Tab":
            workspace.StepTab(1);
            return true;
        case "Ctrl+Shift+Tab":
            workspace.StepTab(-1);
            return true;
        case "Ctrl++":
            SetFontSize(Molo.Preferences.FontSize + 1);
            return true;
        case "Ctrl+-":
            SetFontSize(Molo.Preferences.FontSize - 1);
            return true;
        case "Ctrl+0":
            SetFontSize(Preferences.UsualFontSize);
            return true;
        }
        if (pane == null)
            return false;
        switch (key) {
        case "Ctrl+Shift+T": if (known) workspace.OpenTab(host, hostName); return true;
        case "Ctrl+Shift+D": if (known) workspace.Split(host, hostName, true); return true;
        case "Ctrl+Shift+S": if (known) workspace.Split(host, hostName, false); return true;
        case "Ctrl+Shift+Left": workspace.MoveFocus(Direction.Left); return true;
        case "Ctrl+Shift+Right": workspace.MoveFocus(Direction.Right); return true;
        case "Ctrl+Shift+Up": workspace.MoveFocus(Direction.Up); return true;
        case "Ctrl+Shift+Down": workspace.MoveFocus(Direction.Down); return true;
        case "Ctrl+Shift+C": if (pane is TerminalPane c) _ = c.Copy(); return true;
        case "Ctrl+Shift+V": if (pane is TerminalPane v) _ = v.Paste(); return true;
        case "Ctrl+Shift+K": if (pane is TerminalPane { Live: true } k) _ = TypePassword(k); return true;
        case "Ctrl+Shift+R": pane.Reconnect(); return true;
        case "Ctrl+Shift+W": _ = ClosePane(pane); return true;
        }
        return false;
    }

    static bool Go(Action act) {
        act();
        return true;
    }

    async Task ShowHelp() {
        if (Dialogs.Open > 0)
            return;
        var table = new Grid { ColumnSpacing = 24, RowSpacing = 6 };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        (string Keys, string What)[] all = [
            ("Ctrl+Shift+F", T("Search hosts")),
            ("Ctrl+Shift+P", T("Search tunnels")),
            ("Ctrl+Shift+N", T("New host")),
            ("Ctrl+Shift+E", T("Edit host")),
            ("Ctrl+Shift+O", T("Files of the host")),
            ("Ctrl+Shift+T", T("New tab")),
            ("Ctrl+Shift+D", T("Split side by side")),
            ("Ctrl+Shift+S", T("Split top and bottom")),
            ("Ctrl+Shift+" + T("arrows"), T("Move between terminals")),
            ("Ctrl+Tab", T("Next tab")),
            ("Ctrl+Shift+C / V", T("Copy and paste")),
            ("Ctrl+Shift+K", T("Type the stored password")),
            ("Ctrl+Shift+R", T("Connect again")),
            ("Ctrl+Shift+W", T("Close the terminal")),
            ("Ctrl++ / Ctrl+- / Ctrl+0", T("Text size")),
            ("Ctrl+Shift+Q", T("Quit")),
        ];
        for (var i = 0; i < all.Length; i++) {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var keys = Dialogs.Mono(all[i].Keys);
            Grid.SetRow(keys, i);
            var what = new TextBlock { Text = all[i].What, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(what, i);
            Grid.SetColumn(what, 1);
            table.Children.Add(keys);
            table.Children.Add(what);
        }
        await Dialogs.Show(new ContentDialog { Title = T("Keyboard shortcuts"), Content = new ScrollViewer { Content = table }, CloseButtonText = T("Close") }, Root.XamlRoot);
    }

    // ---- For the development pipe ----

    public object State() => new {
        tabs = workspace.Tabs.Select(t => new { t.Host, name = Hosts.NameOf(t.Host, t.Name), t.Live }),
        current = workspace.CurrentTab,
        panes = workspace.Panes.Select(p => new { p.Id, p.Host, p.Shown, p.Focused, p.Live, area = $"{p.Area.X:0.##} {p.Area.Y:0.##} {p.Area.Width:0.##} {p.Area.Height:0.##}" }),
        rows = rows.Select(r => (r.IsFolder ? "[" + r.Name + "]" : r.Name) + (r.Live ? " *" : "")),
        dialogs = Dialogs.Open,
        files = (Focused as FilesPane)?.State(),
        side = listsTunnels ? "tunnels" : "hosts",
        tunnels = Molo.Tunnels?.All().Select(t => new { t.Id, t.Name, t.From, t.To, state = t.State.ToString(), t.Error }),
        visible = AppWindow.IsVisible,
        stats = Molo.Stats?.Host + " " + statsBar?.Describe(),
    };

    public Task<object> Files(string verb, string rest) => Focused is FilesPane f ? f.Dev(verb, rest) : Task.FromResult<object>(false);

    public bool OpenByName(string name) {
        var host = Hosts.Store.Hosts.FirstOrDefault(h => h.Name == name || h.Id == name);
        if (host == null)
            return false;
        Show(host.Id, host.Name);
        return true;
    }

    public bool SwitchTunnel(string name, bool on) {
        var row = Molo.Tunnels.All().FirstOrDefault(t => t.Name == name || t.Id == name);
        if (row == null)
            return false;
        _ = Switch(row, on);
        return true;
    }

    public Task<string> Screen() => FocusedTerminal?.Screen() ?? Task.FromResult("");
    public Task<string> Eval(string script) => FocusedTerminal?.Eval(script) ?? Task.FromResult("");
    public void Type(string text) => FocusedTerminal?.Type(text);
}
