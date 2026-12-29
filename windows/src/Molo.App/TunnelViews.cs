using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Molo.Tunnels;
using static Molo.Text.Tr;

namespace Molo.App;

// One row of the list of tunnels: a tunnel, or a folder of them.
public sealed partial class TunnelItem(TunnelRow row) : INotifyPropertyChanged {
    // What a switch asks for; the window says how.
    public static Action<TunnelItem, bool>? Switched;

    public TunnelRow Row { get; private set; } = row;
    public string Id => Row.Id;
    public string Name => Row.Name;
    public bool IsFolder => Row.IsFolder;
    public string Route => Row.From + " → " + Row.To;
    public string Status => Row.State switch {
        TunnelState.Starting => T("Connecting…"),
        TunnelState.Retrying => T("Lost, connecting again…"),
        _ when Row.Unverified => T("Direction not confirmed, via %1", Row.Via),
        _ => T("via %1", Row.Via),
    };
    public string Error => Row.State == TunnelState.Failed ? (Row.Error.Length > 0 ? Row.Error : T("The connection failed")) : Row.Error;
    public Visibility ErrorVisibility => Error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public bool On => Row.On;
    public Thickness Indent => !IsFolder && Row.Folder.Length > 0 ? new Thickness(24, 0, 0, 0) : new Thickness(0);
    public string Chevron => Row.Closed ? "\xE76C" : "\xE70D";
    public string Count => Row.Closed ? Row.Tunnels.Count.ToString() : "";
    // A folder with one that is on shows it, and one in trouble more so.
    public Visibility OnVisibility => IsFolder && Row.On ? Visibility.Visible : Visibility.Collapsed;
    public Brush OnBrush => (Brush)Application.Current.Resources[Row.Trouble ? "SystemFillColorCautionBrush" : "SystemFillColorSuccessBrush"];

    // The same row with news, without making the list anew.
    public void Update(TunnelRow now) {
        Row = now;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
    }

    public void OnToggled(object sender, RoutedEventArgs e) {
        if (sender is ToggleSwitch s && s.IsOn != Row.On)
            Switched?.Invoke(this, s.IsOn);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public override string ToString() => Name;
}

public sealed partial class TunnelTemplates : DataTemplateSelector {
    public DataTemplate? Tunnel { get; set; }
    public DataTemplate? Folder { get; set; }
    protected override DataTemplate? SelectTemplateCore(object item) => item is TunnelItem { IsFolder: true } ? Folder : Tunnel;
    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

// What goes through a tunnel. The tunnel runs on its own: closing this leaves
// it as it is.
public sealed partial class TunnelPane : Pane {
    readonly TextBlock name = new() { FontSize = 20, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock route = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock note = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock total = new() { FontSize = 20, HorizontalAlignment = HorizontalAlignment.Right };
    readonly StackPanel totals = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
    readonly TrafficGraph down = new("↓ " + T("Received"), true) { Height = 150 }, up = new("↑ " + T("Sent"), false) { Height = 150 };
    readonly Molo.Stats.Traffic traffic = new();
    readonly Button toggle = new();
    readonly DispatcherTimer ticks = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled };

    public string TunnelId { get; }
    public override bool Live => false;

    public TunnelPane(int paneId, string hostId, string tunnelId, string tunnelName) : base(paneId, hostId, tunnelName) {
        TunnelId = tunnelId;
        IsTabStop = true;
        var muted = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        route.Foreground = muted;
        var column = new StackPanel { Spacing = 14, Padding = new Thickness(24, 20, 24, 20), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        var top = new Grid { ColumnSpacing = 16 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        totals.Children.Add(new TextBlock { Text = T("Transferred in all"), Foreground = muted, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], HorizontalAlignment = HorizontalAlignment.Right });
        totals.Children.Add(total);
        SetColumn(totals, 1);
        top.Children.Add(totals);
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(name);
        titles.Children.Add(route);
        top.Children.Add(titles);
        toggle.VerticalAlignment = VerticalAlignment.Center;
        toggle.Click += (_, _) => { if (App.Current!.Tunnels.Row(TunnelId) is { } r) TunnelItem.Switched?.Invoke(new TunnelItem(r), !r.On); };
        SetColumn(toggle, 2);
        top.Children.Add(toggle);
        column.Children.Add(top);
        column.Children.Add(note);
        column.Children.Add(down);
        column.Children.Add(up);
        column.Children.Add(new TextBlock { Text = T("With what SSH itself adds. The graphs start when this is opened, the totals when the tunnel connected."), FontSize = 11, Foreground = muted, TextWrapping = TextWrapping.Wrap });
        scroll.Content = column;
        Children.Add(scroll);
        Children.Add(focusLine);
        ticks.Tick += (_, _) => Refresh();
        ticks.Start();
        Refresh();
    }

    public void Refresh() {
        var row = App.Current!.Tunnels.Row(TunnelId);
        if (row == null) {
            name.Text = HostName;
            route.Text = "";
            note.Text = T("The tunnel no longer exists");
            toggle.Visibility = Visibility.Collapsed;
            return;
        }
        HostName = row.Name;
        name.Text = row.Name;
        route.Text = row.From + " → " + row.To + "  ·  " + T("via %1", row.Via);
        toggle.Content = row.On ? T("Turn off") : T("Turn on");
        toggle.Style = row.On ? null : (Style)Application.Current.Resources["AccentButtonStyle"];
        var failed = row.State == TunnelState.Failed || row.State == TunnelState.Running && row.Error.Length > 0;
        note.Text = row.State switch {
            TunnelState.Failed => row.Error.Length > 0 ? row.Error : T("The connection failed"),
            TunnelState.Stopped => T("The tunnel is off"),
            TunnelState.Retrying => T("Lost, connecting again…"),
            TunnelState.Starting => T("Connecting…"),
            _ => row.Error,
        };
        note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        note.Foreground = (Brush)Application.Current.Resources[failed ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush"];
        var known = row.State == TunnelState.Running;
        traffic.Measure(known ? (row.Received, row.Sent) : null, Environment.TickCount64);
        totals.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        total.Text = Units.Size(row.Received + row.Sent);
        down.Show(traffic.Samples, traffic.Known ? traffic.Down : -1, known ? row.Received : -1);
        up.Show(traffic.Samples, traffic.Known ? traffic.Up : -1, known ? row.Sent : -1);
    }

    public override void SetFocused(bool focused, bool showLine) => ShowLine(focused && showLine);
    public override void TakeFocus() => toggle.Focus(FocusState.Programmatic);
    public override void Reconnect() {
        if (App.Current!.Tunnels.Row(TunnelId) is { On: false } r)
            TunnelItem.Switched?.Invoke(new TunnelItem(r), true);
    }
    public override void Close() => ticks.Stop();
}
