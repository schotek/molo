using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Molo.FileManager;
using Molo.Ssh;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Text;
using static Molo.Text.Tr;

namespace Molo.App;

// One row of a panel.
public sealed partial class FileRow(FileEntry entry) {
    public FileEntry Entry { get; } = entry;
    public string Name => Entry.DriveLabel.Length > 0 ? Entry.Name + "  " + Entry.DriveLabel : Entry.Name;
    // Segoe Fluent Icons: up, drive, folder, a link to a folder, a link, a file.
    public string Glyph => Entry.Up ? "\xE74A" : Entry.DriveLabel.Length > 0 || Entry.Name.EndsWith(":\\") ? "\xEDA2"
        : Entry.IsDirectory ? "\xE8B7" : Entry.LinkToDirectory ? "\xE8DA" : Entry.IsLink ? "\xE71B" : "\xE8A5";
    public string Size => Entry.Enterable || Entry.Up ? "" : Units.Size(Entry.Size);
    public string Modified => Entry.Up || Entry.Modified == default ? "" : Entry.Modified.ToLocalTime().ToString("g");
    public double Opacity => Entry.Usable || Entry.Up ? 1 : 0.55;
    public FontWeight Weight => Entry.Enterable ? FontWeights.SemiBold : FontWeights.Normal;
    public override string ToString() => Entry.Name;
}

static partial class Units {
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int StrFormatByteSizeEx(ulong size, int flags, [Out] char[] buffer, uint length);

    // As Explorer writes it, in the language of Windows.
    public static string Size(double bytes) {
        var buffer = new char[64];
        return StrFormatByteSizeEx((ulong)Math.Max(0, bytes), 1, buffer, (uint)buffer.Length) == 0 ? new string(buffer).TrimEnd('\0') : ((long)bytes).ToString();
    }

    public static string Duration(double seconds) {
        var all = (long)Math.Round(seconds);
        long h = all / 3600, m = all / 60 % 60, s = all % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }
}

// One side of the file manager: a folder, its path and what is picked in it.
public sealed partial class FilePanel : Grid {
    readonly TextBlock title = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    readonly ProgressRing busy = new() { Width = 16, Height = 16, IsActive = false };
    readonly Border line = new() { Height = 2, CornerRadius = new CornerRadius(1) };
    readonly TextBox path = new();
    readonly StackPanel problem = new() { Spacing = 4, Visibility = Visibility.Collapsed };
    readonly TextBlock problemText = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    readonly StackPanel problemButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    readonly ObservableCollection<FileRow> rows = [];
    string lastPath = "", lastName = "";
    bool active;

    public Folder Folder { get; }
    public bool Remote { get; }
    public ListView List { get; } = new() { SelectionMode = ListViewSelectionMode.Extended, IsItemClickEnabled = false, CanDragItems = true, AllowDrop = true };
    public Connecting? Connecting { get; }

    public event Action<FilePanel>? Entered, SwitchRequested, TerminalRequested, RetryRequested;
    public event Action<FilePanel, string>? KeyPressed;
    public event Action<FilePanel, FileEntry>? ViewRequested;
    // Files dropped here: from Explorer as paths, or from the other panel.
    public event Action<FilePanel, DragEventArgs>? Dropped;
    public event Action<FilePanel, DragItemsStartingEventArgs>? ItemsDragStarting;

    public FilePanel(Folder folder, bool remote, string name, DataTemplate template) {
        Folder = folder;
        Remote = remote;
        RowSpacing = 6;
        for (var i = 0; i < 5; i++)
            RowDefinitions.Add(new RowDefinition { Height = i == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });

        var header = new Grid { ColumnSpacing = 8, Height = 24 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Text = name;
        header.Children.Add(title);
        SetColumn(busy, 1);
        header.Children.Add(busy);
        Children.Add(header);
        SetRow(line, 1);
        Children.Add(line);

        path.PlaceholderText = T("Folder");
        // A path reads left to right in every language.
        path.FlowDirection = FlowDirection.LeftToRight;
        path.KeyDown += OnPathKey;
        SetRow(path, 2);
        Children.Add(path);

        problemText.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        problem.Children.Add(problemText);
        var terminal = new Button { Content = T("Connect in a terminal") };
        terminal.Click += (_, _) => TerminalRequested?.Invoke(this);
        var again = new Button { Content = T("Try again") };
        again.Click += (_, _) => RetryRequested?.Invoke(this);
        problemButtons.Children.Add(terminal);
        problemButtons.Children.Add(again);
        problem.Children.Add(problemButtons);
        SetRow(problem, 3);
        Children.Add(problem);

        List.ItemsSource = rows;
        List.ItemTemplate = template;
        // Denser than a list of hosts, as Explorer's details are.
        var compact = new Style(typeof(ListViewItem));
        compact.Setters.Add(new Setter(MinHeightProperty, 32));
        compact.Setters.Add(new Setter(PaddingProperty, new Thickness(12, 0, 12, 0)));
        compact.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        List.ItemContainerStyle = compact;
        List.DoubleTapped += (_, _) => Open(Current);
        List.GotFocus += (_, _) => Entered?.Invoke(this);
        path.GotFocus += (_, _) => Entered?.Invoke(this);
        List.SelectionChanged += (_, _) => {
            if (Current is { } c && Folder.Path == lastPath)
                lastName = c.Name;
        };
        List.PreviewKeyDown += OnListKey;
        List.DragItemsStarting += (_, e) => ItemsDragStarting?.Invoke(this, e);
        List.DragOver += OnDragOver;
        List.Drop += (_, e) => Dropped?.Invoke(this, e);
        SetRow(List, 4);
        Children.Add(List);
        if (remote) {
            Connecting = new Connecting();
            SetRow(Connecting, 4);
            Children.Add(Connecting);
        }

        folder.Changed += Show;
        folder.Opened += OnOpened;
        SetActive(false);
        Show();
    }

    public bool Ready => Folder.Ready;
    public FileEntry? Current => (List.SelectedItem as FileRow)?.Entry;
    // The selected ones; with only ".." picked, nothing.
    public IReadOnlyList<FileEntry> Picked => List.SelectedItems.OfType<FileRow>().Select(r => r.Entry).Where(e => e.Usable).ToList();
    public bool HasKeyboard => List.FocusState != FocusState.Unfocused || path.FocusState != FocusState.Unfocused;

    // Copy, delete and the like ask for it; drives can't be worked with.
    public bool CanWork => Ready && !(Folder.Side is LocalSide && LocalFiles.IsTop(Folder.Path));

    // The keyboard goes and comes back to the row it was on.
    public void TakeFocus() {
        if (List.SelectedIndex < 0 && rows.Count > 0)
            List.SelectedIndex = 0;
        if (List.ContainerFromIndex(Math.Max(0, List.SelectedIndex)) is ListViewItem item)
            item.Focus(FocusState.Keyboard);
        else
            List.Focus(FocusState.Keyboard);
    }

    public void SetActive(bool on) {
        active = on;
        line.Background = (Brush)Application.Current.Resources[on ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush"];
        title.Foreground = (Brush)Application.Current.Resources[on ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"];
    }

    public void ShowTitle(string text) => title.Text = text;

    // Problems that only a terminal can fix, before there is any folder.
    public void ShowProblemButtons(bool on) => problemButtons.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    void Show() {
        busy.IsActive = Folder.Busy && Folder.Started;
        busy.Opacity = busy.IsActive ? 1 : 0;
        problemText.Text = Folder.Error;
        problem.Visibility = Folder.Error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowProblemButtons(Remote && !Folder.Started && !Folder.Busy);
        path.IsEnabled = Folder.Started;
    }

    void OnOpened(string select) {
        var same = Folder.Path == lastPath;
        var name = select.Length > 0 && Folder.Find(select) != null ? select : same ? lastName : "";
        rows.Clear();
        foreach (var e in Folder.Entries)
            rows.Add(new FileRow(e));
        lastPath = Folder.Path;
        var at = Math.Max(0, Folder.Entries.ToList().FindIndex(e => e.Name == name && !e.Up));
        if (rows.Count > 0) {
            List.SelectedIndex = at;
            List.ScrollIntoView(rows[at]);
        }
        path.Text = Folder.Path;
        Show();
        if (HasKeyboard)
            DispatcherQueue.TryEnqueue(TakeFocus);
    }

    // Into a folder; a file is shown.
    public void Open(FileEntry? entry) {
        if (entry == null || !Ready)
            return;
        if (entry.Up)
            _ = Folder.UpAsync();
        else if (entry.Enterable && entry.Usable)
            _ = Folder.EnterAsync(entry.Name);
        else if (entry.Usable)
            ViewRequested?.Invoke(this, entry);
    }

    public void FocusPath() {
        path.Focus(FocusState.Keyboard);
        path.SelectAll();
    }

    void OnPathKey(object sender, KeyRoutedEventArgs e) {
        switch (e.Key) {
        case VirtualKey.Enter:
            if (!Folder.Busy) {
                _ = Folder.OpenAsync(path.Text);
                TakeFocus();
            }
            e.Handled = true;
            break;
        case VirtualKey.Escape:
            path.Text = Folder.Path;
            TakeFocus();
            e.Handled = true;
            break;
        case VirtualKey.Tab:
            SwitchRequested?.Invoke(this);
            e.Handled = true;
            break;
        }
    }

    static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    void OnListKey(object sender, KeyRoutedEventArgs e) {
        bool ctrl = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift), alt = Down(VirtualKey.Menu);
        if (alt && e.Key == VirtualKey.D || ctrl && !shift && e.Key == VirtualKey.L) {
            FocusPath();
            e.Handled = true;
            return;
        }
        if (alt && e.Key == VirtualKey.Up) {
            if (Ready) _ = Folder.UpAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && e.Key == VirtualKey.R) {
            KeyPressed?.Invoke(this, "Refresh");
            e.Handled = true;
            return;
        }
        if (ctrl || alt)
            return;
        string? key = e.Key switch {
            VirtualKey.F2 => "F2", VirtualKey.F3 => "F3", VirtualKey.F5 => "F5", VirtualKey.F7 => "F7",
            VirtualKey.F8 or VirtualKey.Delete => "F8",
            _ => null,
        };
        e.Handled = true;
        if (key != null && !shift) {
            KeyPressed?.Invoke(this, key);
            return;
        }
        switch (e.Key) {
        case VirtualKey.Tab: SwitchRequested?.Invoke(this); break;
        case VirtualKey.Enter: Open(Current); break;
        case VirtualKey.Back: if (Ready) _ = Folder.UpAsync(); break;
        case VirtualKey.Escape: if (List.SelectedItems.Count > 1 && Current is { } c) { var row = List.SelectedItem; List.SelectedItems.Clear(); List.SelectedItem = row; } break;
        default: e.Handled = false; break;
        }
    }

    void OnDragOver(object sender, DragEventArgs e) {
        var mine = e.DataView.Properties.TryGetValue("molo-from", out var from) && ReferenceEquals(from, this);
        if (!mine && Ready && (e.DataView.Contains(StandardDataFormats.StorageItems) && Remote || e.DataView.Properties.ContainsKey("molo-remote") && !Remote && CanWork)) {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = Remote ? T("Copy to the server") : T("Copy to this computer");
        } else
            e.AcceptedOperation = DataPackageOperation.None;
    }

    public void Detach() {
        Folder.Changed -= Show;
        Folder.Opened -= OnOpened;
    }
}

// What is on its way between the two sides.
sealed partial class TransferRow : Grid {
    readonly TextBlock name = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock state = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly ProgressBar bar = new() { Maximum = 1 };
    readonly TextBlock facts = new() { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
    readonly TextBlock current = new() { TextTrimming = TextTrimming.CharacterEllipsis, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
    readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], IsTextSelectionEnabled = true };
    readonly Button dismiss = new() { Content = new FontIcon { Glyph = "\xE711", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center, Width = 36, Height = 32, Padding = new Thickness(0) };
    public int Id { get; }

    public TransferRow(int id, Action<int> onDismiss) {
        Id = id;
        Padding = new Thickness(12, 6, 8, 6);
        ColumnSpacing = 8;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var column = new StackPanel { Spacing = 4 };
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(name);
        SetColumn(state, 1);
        top.Children.Add(state);
        column.Children.Add(top);
        column.Children.Add(bar);
        var muted = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        facts.Foreground = muted;
        current.Foreground = muted;
        column.Children.Add(facts);
        column.Children.Add(current);
        column.Children.Add(error);
        Children.Add(column);
        SetColumn(dismiss, 1);
        dismiss.Click += (_, _) => onDismiss(Id);
        Children.Add(dismiss);
    }

    public void Update(Transfer t) {
        var runs = t.State == TransferState.Running;
        var failed = t.State == TransferState.Failed;
        name.Text = (t.Up ? "↑ " : "↓ ") + t.Name;
        name.FontWeight = runs ? FontWeights.SemiBold : FontWeights.Normal;
        var share = t.State == TransferState.Done ? 1 : t.Tally.Total > 0 ? Math.Min(1, (double)t.Tally.Done / t.Tally.Total) : 0;
        state.Text = runs ? Math.Floor(share * 100) + " %"
            : t.State switch { TransferState.Waiting => T("Waiting"), TransferState.Stopped => T("Stopped"), TransferState.Failed => T("Failed"), _ => T("Done") };
        state.FontWeight = runs ? FontWeights.SemiBold : FontWeights.Normal;
        state.Foreground = (Brush)Application.Current.Resources[failed ? "SystemFillColorCriticalBrush" : runs ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"];
        bar.Value = share;
        bar.IsIndeterminate = runs && t.Tally.Total == 0 && t.Tally.Done == 0;
        bar.ShowError = failed;
        bar.ShowPaused = t.State == TransferState.Stopped;
        var says = new List<string>();
        if (t.State != TransferState.Waiting) {
            says.Add(t.State == TransferState.Done ? Units.Size(t.Tally.Done) : T("%1 of %2", Units.Size(t.Tally.Done), Units.Size(t.Tally.Total)));
            if (runs) {
                says.Add(T("%1/s", Units.Size(t.Speed)));
                if (t.Left >= 0)
                    says.Add(T("%1 left", Units.Duration(t.Left)));
                says.Add(T("running %1", Units.Duration(t.Elapsed.TotalSeconds)));
            } else {
                says.Add(t.Elapsed.TotalSeconds < 1 ? T("under a second") : T("took %1", Units.Duration(t.Elapsed.TotalSeconds)));
                if (t.Elapsed.TotalSeconds >= 1 && t.Tally.Done > 0)
                    says.Add(T("%1/s on average", Units.Size(t.Speed)));
            }
            if (t.Tally.FilesTotal > 1)
                says.Add(T("%1 of %2 files", t.Tally.Files.ToString(), t.Tally.FilesTotal.ToString()));
        }
        facts.Text = string.Join("  ·  ", says);
        facts.Visibility = says.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        current.Text = t.Tally.Current;
        current.Visibility = runs && t.Tally.Current.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        error.Text = t.Error;
        error.Foreground = (Brush)Application.Current.Resources[failed ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush"];
        error.Visibility = t.Over && t.State != TransferState.Stopped && t.Error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // One that went well goes away by itself.
        dismiss.Visibility = t.State == TransferState.Done && t.Error.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var label = t.Over ? T("Close") : T("Stop");
        ToolTipService.SetToolTip(dismiss, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dismiss, label);
    }
}

// A two-panel file manager: this computer on the left, the host on the right,
// and under them what is on its way between the two.
public sealed partial class FilesPane : Pane {
    readonly DataTemplate template;
    readonly FilePanel here;
    FilePanel there;
    HostFiles files;
    readonly Grid panels = new() { ColumnSpacing = 12 };
    readonly CommandBar commands = new() { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, HorizontalAlignment = HorizontalAlignment.Left, IsDynamicOverflowEnabled = true };
    readonly AppBarButton rename = new(), view = new(), copy = new(), newFolder = new(), remove = new(), refresh = new();
    readonly StackPanel transferList = new();
    readonly ScrollViewer transferScroll = new() { Visibility = Visibility.Collapsed, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly Dictionary<int, TransferRow> transferRows = [];
    bool onRemote, wasLive, updateQueued, closed, wantsFocus;
    CancellationTokenSource starting = new();

    public FilesPane(int paneId, string hostId, string hostName, DataTemplate template) : base(paneId, hostId, hostName) {
        this.template = template;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Padding = new Thickness(12, 4, 12, 12);
        RowSpacing = 8;

        Button(rename, "\xE8AC", T("Rename"), "F2", () => Rename());
        Button(view, "\xE890", T("View"), "F3", () => View());
        Button(copy, "\xE8C8", T("Copy to the server"), "F5", () => Copy());
        Button(newFolder, "\xE8F4", T("New folder"), "F7", () => MakeFolder());
        Button(remove, "\xE74D", T("Delete"), "F8", () => Remove());
        commands.PrimaryCommands.Add(new AppBarSeparator());
        Button(refresh, "\xE72C", T("Read the folder again"), "Ctrl+R", () => Refresh());
        Children.Add(commands);

        panels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // This computer stays on the left in every language.
        panels.FlowDirection = FlowDirection.LeftToRight;
        SetRow(panels, 1);
        Children.Add(panels);

        here = Wire(new FilePanel(new Folder(new LocalSide()), false, T("This computer"), template));
        panels.Children.Add(here);
        (files, there) = MakeRemote();

        transferScroll.Content = transferList;
        SetRow(transferScroll, 2);
        Children.Add(transferScroll);
        SizeChanged += (_, _) => transferScroll.MaxHeight = Math.Max(80, ActualHeight * 0.38);

        Children.Add(focusLine);
        SetRowSpan(focusLine, 3);
        focusLine.Margin = new Thickness(-12, -4, -12, 0);

        _ = here.Folder.StartAsync();
        Start();
        Commands();
    }

    public override bool Live => files.Transferring;
    public HostFiles Files => files;

    void Button(AppBarButton button, string glyph, string label, string keys, Action act) {
        button.Icon = new FontIcon { Glyph = glyph };
        button.Label = label;
        button.KeyboardAcceleratorTextOverride = keys;
        ToolTipService.SetToolTip(button, label + " (" + keys + ")");
        button.Click += (_, _) => act();
        commands.PrimaryCommands.Add(button);
    }

    (HostFiles, FilePanel) MakeRemote() {
        var host = App.Current!.Hosts.Store.Host(HostId);
        var made = new HostFiles(App.Current.Sessions, HostId, new ConnectRequest(host?.Address ?? "", host?.Port ?? 22, host?.Username ?? "", host?.Identity ?? ""));
        var panel = Wire(new FilePanel(new Folder(made), true, HostName, template));
        SetColumn(panel, 1);
        panels.Children.Add(panel);
        made.Phase += p => ui.TryEnqueue(() => panel.Connecting?.Phase(p));
        made.TransfersChanged += () => {
            lock (transferRows) {
                if (updateQueued)
                    return;
                updateQueued = true;
            }
            ui.TryEnqueue(ShowTransfers);
        };
        made.Downloaded += folder => ui.TryEnqueue(() => _ = here.Folder.TouchedAsync(folder));
        made.Uploaded += folder => ui.TryEnqueue(() => _ = panel.Folder.TouchedAsync(folder));
        made.ReadyToView += path => ui.TryEnqueue(() => Launch(path));
        return (made, panel);
    }

    FilePanel Wire(FilePanel panel) {
        panel.Entered += p => { SetSide(p.Remote); OnEntered(); };
        panel.SwitchRequested += p => (p.Remote ? here : there).TakeFocus();
        panel.TerminalRequested += _ => OnShortcut("Ctrl+Shift+T");
        panel.RetryRequested += _ => Reconnect();
        panel.ViewRequested += (p, e) => View(p, e);
        panel.KeyPressed += (p, key) => {
            SetSide(p.Remote);
            switch (key) {
            case "F2": Rename(); break;
            case "F3": View(); break;
            case "F5": Copy(); break;
            case "F7": MakeFolder(); break;
            case "F8": Remove(); break;
            case "Refresh": Refresh(); break;
            }
        };
        panel.Folder.Changed += Commands;
        panel.List.SelectionChanged += (_, _) => Commands();
        panel.ItemsDragStarting += OnDragStarting;
        panel.Dropped += OnDrop;
        return panel;
    }

    void Start() {
        var host = App.Current!.Hosts.Store.Host(HostId);
        if (host == null) {
            there.ShowProblemButtons(false);
            return;
        }
        HostName = host.Name;
        there.ShowTitle(HostName);
        there.Connecting!.Begin(HostName);
        var token = starting.Token;
        _ = Started();
        async Task Started() {
            await there.Folder.StartAsync(token);
            there.Connecting?.End();
            Commands();
            if (wantsFocus && !here.HasKeyboard && there.Folder.Started && onRemote)
                there.TakeFocus();
        }
    }

    FilePanel Side => onRemote ? there : here;
    FilePanel Other => onRemote ? here : there;

    void SetSide(bool remote) {
        onRemote = remote;
        here.SetActive(!remote);
        there.SetActive(remote);
        Commands();
    }

    void Commands() {
        var side = Side;
        var current = side.Current;
        rename.IsEnabled = side.CanWork && current is { Usable: true };
        view.IsEnabled = side.Ready && current is { Usable: true, Enterable: false };
        copy.Label = onRemote ? T("Copy to this computer") : T("Copy to the server");
        copy.IsEnabled = CanCopy;
        newFolder.IsEnabled = side.CanWork;
        remove.IsEnabled = side.CanWork && side.Picked.Count > 0;
        remove.Label = onRemote ? T("Delete") : T("Move to the trash");
        refresh.IsEnabled = !side.Folder.Busy;
    }

    bool CanCopy => here.CanWork && there.CanWork && Side.Picked.Count > 0;

    XamlRoot Root => XamlRoot;

    // Goes ahead when nothing is in the way, and asks otherwise.
    async Task<bool?> Replacing(IReadOnlyList<string> taken) {
        if (taken.Count == 0)
            return false;
        var question = taken.Count == 1 ? T("%1 exists there already. Replace it?", taken[0]) : N("%Ln of them exist there already. Replace them?", taken.Count);
        return await Dialogs.Ask(Root, question, T("Replace")) ? true : null;
    }

    // From the side with the keyboard to the folder open on the other.
    async void Copy() {
        if (!CanCopy)
            return;
        var from = Side;
        var picked = from.Picked;
        if (onRemote) {
            if (await Replacing(here.Folder.Taken(picked.Select(e => e.Name))) is not { } replace)
                return;
            files.Download(picked, there.Folder.Path, here.Folder.Path, replace);
        } else
            await Send(picked.Select(e => here.Folder.Side.Join(here.Folder.Path, e.Name)).ToList());
    }

    async Task Send(IReadOnlyList<string> paths) {
        if (!there.CanWork || paths.Count == 0)
            return;
        if (await Replacing(there.Folder.Taken(paths.Select(p => Path.GetFileName(Path.TrimEndingDirectorySeparator(p))))) is not { } replace)
            return;
        files.Upload(paths, there.Folder.Path, replace);
    }

    async void Rename() {
        var side = Side;
        if (!side.CanWork || side.Current is not { Usable: true } entry)
            return;
        if (await Dialogs.AskName(Root, T("Rename"), entry.Name, T("Rename"), file: !entry.Enterable) is { } name && name != entry.Name)
            await side.Folder.RenameAsync(entry.Name, name);
    }

    async void MakeFolder() {
        var side = Side;
        if (side.CanWork && await Dialogs.AskName(Root, T("New folder"), "", T("Create")) is { } name)
            await side.Folder.MakeFolderAsync(name);
    }

    async void Remove() {
        var side = Side;
        var picked = side.Picked;
        if (!side.CanWork || picked.Count == 0)
            return;
        var names = picked.Select(e => e.Name).ToList();
        string question, button;
        if (!side.Remote) {
            question = names.Count > 1 ? N("Move %Ln items to the trash?", names.Count) : T("Move %1 to the trash?", names[0]);
            button = T("Move to the trash");
        } else {
            question = names.Count > 1 ? N("Delete %Ln items from %1, folders with everything in them? This can't be undone.", names.Count, HostName)
                : picked[0].IsDirectory && !picked[0].IsLink ? T("Delete the folder %1 and everything in it from %2? This can't be undone.", names[0], HostName)
                : T("Delete %1 from %2? This can't be undone.", names[0], HostName);
            button = T("Delete");
        }
        if (await Dialogs.Ask(Root, question, button))
            await side.Folder.RemoveAsync(names);
    }

    void View() {
        if (Side.Current is { Usable: true, Enterable: false } entry)
            View(Side, entry);
    }

    void View(FilePanel side, FileEntry entry) {
        if (side.Remote)
            files.View(entry, there.Folder.Path);
        else
            Launch(here.Folder.Side.Join(here.Folder.Path, entry.Name));
    }

    // In the program Windows opens it with, as Explorer would.
    async void Launch(string path) {
        try {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (!await Launcher.LaunchFileAsync(file))
                await Dialogs.Tell(Root, T("No program opens %1", Path.GetFileName(path)));
        } catch (Exception e) {
            await Dialogs.Tell(Root, e.Message);
        }
    }

    void Refresh() {
        if (!there.Folder.Started && !there.Folder.Busy) {
            Reconnect();
            return;
        }
        if (!Side.Folder.Busy)
            _ = Side.Folder.RefreshAsync();
    }

    void OnDragStarting(FilePanel panel, DragItemsStartingEventArgs e) {
        var entries = e.Items.OfType<FileRow>().Select(r => r.Entry).Where(x => x.Usable).ToList();
        if (entries.Count == 0 || !panel.CanWork) {
            e.Cancel = true;
            return;
        }
        e.Data.Properties["molo-from"] = panel;
        e.Data.RequestedOperation = DataPackageOperation.Copy;
        if (panel.Remote) {
            e.Data.Properties["molo-remote"] = entries;
            return;
        }
        // Explorer and other programs take them as files.
        var paths = entries.Select(x => here.Folder.Side.Join(here.Folder.Path, x.Name)).ToList();
        e.Data.SetDataProvider(StandardDataFormats.StorageItems, async request => {
            var deferral = request.GetDeferral();
            try {
                var items = new List<IStorageItem>();
                foreach (var p in paths)
                    items.Add(Directory.Exists(p) ? await StorageFolder.GetFolderFromPathAsync(p) : await StorageFile.GetFileFromPathAsync(p));
                request.SetData(items);
            } catch (Exception ex) {
                App.Log("drag: " + ex.Message);
            } finally {
                deferral.Complete();
            }
        });
    }

    async void OnDrop(FilePanel panel, DragEventArgs e) {
        if (e.DataView.Properties.TryGetValue("molo-from", out var from) && ReferenceEquals(from, panel))
            return;
        if (!panel.Remote && e.DataView.Properties.TryGetValue("molo-remote", out var remote) && remote is List<FileEntry> entries) {
            if (await Replacing(here.Folder.Taken(entries.Select(x => x.Name))) is { } replace)
                files.Download(entries, there.Folder.Path, here.Folder.Path, replace);
            return;
        }
        if (panel.Remote && e.DataView.Contains(StandardDataFormats.StorageItems)) {
            var deferral = e.GetDeferral();
            IReadOnlyList<IStorageItem> items;
            try {
                items = await e.DataView.GetStorageItemsAsync();
            } finally {
                deferral.Complete();
            }
            await Send(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList());
        }
    }

    void ShowTransfers() {
        lock (transferRows)
            updateQueued = false;
        if (closed)
            return;
        var all = files.Transfers;
        foreach (var gone in transferRows.Keys.Where(id => all.All(t => t.Id != id)).ToList()) {
            transferList.Children.Remove(transferRows[gone]);
            transferRows.Remove(gone);
        }
        foreach (var t in all) {
            if (!transferRows.TryGetValue(t.Id, out var row)) {
                row = new TransferRow(t.Id, id => files.Dismiss(id));
                transferRows[t.Id] = row;
                transferList.Children.Add(row);
            }
            row.Update(t);
        }
        transferScroll.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Keeps the running one in sight.
        if (all.FirstOrDefault(t => t.State == TransferState.Running) is { } running && transferRows.TryGetValue(running.Id, out var shown))
            shown.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        if (Live != wasLive) {
            wasLive = Live;
            OnLiveChanged();
        }
    }

    public override void SetFocused(bool focused, bool showLine) {
        ShowLine(focused && showLine);
        wantsFocus = focused;
    }

    public override void TakeFocus() {
        wantsFocus = true;
        Side.TakeFocus();
    }

    // A connection that ended, or never came, is started again; transfers under way go on.
    public override void Reconnect() {
        if (there.Folder.Started && files.Connection?.IsConnected == true) {
            Refresh();
            return;
        }
        if (files.Transferring)
            return;
        starting.Cancel();
        starting = new CancellationTokenSource();
        there.Detach();
        panels.Children.Remove(there);
        files.Dispose();
        (files, there) = MakeRemote();
        transferList.Children.Clear();
        transferRows.Clear();
        transferScroll.Visibility = Visibility.Collapsed;
        SetSide(onRemote);
        Start();
    }

    public override void Close() {
        closed = true;
        starting.Cancel();
        there.Connecting?.End();
        files.Dispose();
    }

    // ---- For the development pipe ----

    public object State() => new {
        side = onRemote ? "remote" : "local",
        local = Describe(here),
        remote = Describe(there),
        transfers = files.Transfers.Select(t => new { t.Id, t.Name, t.Up, state = t.State.ToString(), t.Tally.Done, t.Tally.Total, t.Error }),
        commands = new { rename = rename.IsEnabled, view = view.IsEnabled, copy = copy.IsEnabled, copyLabel = copy.Label, newFolder = newFolder.IsEnabled, remove = remove.IsEnabled },
    };

    static object Describe(FilePanel p) => new {
        path = p.Folder.Path, busy = p.Folder.Busy, error = p.Folder.Error,
        current = p.Current?.Name, picked = p.Picked.Select(e => e.Name),
        entries = p.Folder.Entries.Take(40).Select(e => e.Name + (e.Enterable && !e.Up ? "/" : "")),
    };

    // "local|remote <path>" opens; "pick local|remote a|b" selects; a key presses it.
    public async Task<object> Dev(string verb, string rest) {
        var parts = rest.Split(' ', 2);
        var panel = parts[0] == "remote" ? there : here;
        var arg = parts.Length > 1 ? parts[1] : "";
        switch (verb) {
        case "go":
            SetSide(panel.Remote);
            await panel.Folder.OpenAsync(arg);
            return true;
        case "pick":
            SetSide(panel.Remote);
            panel.List.SelectedItems.Clear();
            foreach (var row in panel.List.Items.OfType<FileRow>().Where(r => arg.Split('|').Contains(r.Entry.Name)))
                panel.List.SelectedItems.Add(row);
            Commands();
            return panel.Picked.Count;
        case "press":
            switch (rest) {
            case "F2": Rename(); break;
            case "F3": View(); break;
            case "F5": Copy(); break;
            case "F7": MakeFolder(); break;
            case "F8": Remove(); break;
            case "Enter": Side.Open(Side.Current); break;
            case "Back": _ = Side.Folder.UpAsync(); break;
            case "Tab": Other.TakeFocus(); SetSide(!onRemote); break;
            default: return false;
            }
            return true;
        }
        return false;
    }
}
