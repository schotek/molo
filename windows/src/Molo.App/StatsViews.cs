using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Molo.Stats;
using Windows.Foundation;
using static Molo.Text.Tr;

namespace Molo.App;

static class Look {
    public static Brush Muted => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
    public static Brush Accent => (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
    public static Brush Critical => (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
    public static Brush Line => (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];

    // The same in little room, in the unit of the bigger one: "4,4 / 7,7 GB".
    public static string Brief(double used, double total) {
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        int unit = 0;
        double step = 1024;
        for (; total / step >= 1024 && unit < units.Length - 1; unit++)
            step *= 1024;
        var format = total / step < 10 ? "N1" : "N0";
        return (used / step).ToString(format, CultureInfo.CurrentCulture) + " / " + (total / step).ToString(format, CultureInfo.CurrentCulture) + " " + units[unit];
    }

    public static string Of(double used, double total) => T("%1 of %2", Units.Size(used), Units.Size(total));
    public static string Share(double share) => T("%1%", Math.Round(share * 100).ToString("N0", CultureInfo.CurrentCulture));
    public static string Speed(double bytes) => T("%1/s", Units.Size(bytes));
}

// A name, a bar and a number, in one line of small text.
sealed partial class Gauge : StackPanel {
    readonly TextBlock name = new() { FontSize = 11, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    readonly ProgressBar bar = new() { Width = 44, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock share = new() { FontSize = 11, MinWidth = 34, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock amount = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };

    public Gauge() {
        Orientation = Orientation.Horizontal;
        Spacing = 6;
        name.Foreground = Look.Muted;
        amount.Foreground = Look.Muted;
        Children.Add(name);
        Children.Add(bar);
        Children.Add(share);
        Children.Add(amount);
    }

    // Share from 0 to 1; below 0 when there is nothing to show.
    public void Show(string title, double value, string brief, string more, bool barred, bool roomy) {
        name.Text = title;
        bar.Visibility = barred ? Visibility.Visible : Visibility.Collapsed;
        bar.Value = Math.Clamp(value, 0, 1);
        // Nearly full wants to be seen.
        bar.ShowError = value >= 0.9;
        share.Text = value < 0 ? "–" : Look.Share(value);
        amount.Text = brief;
        amount.Visibility = roomy && brief.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(this, more.Length > 0 ? more : null);
    }
}

// How busy the server in front is and how fast the connection to it goes, in a
// thin line under the panes. It keeps its place while the numbers are on their
// way, so the terminal doesn't change its size twice.
sealed partial class StatsBar : Grid {
    readonly ServerStats stats;
    readonly Molo.Ssh.SessionPool pool;
    readonly Traffic traffic = new();
    readonly StackPanel gauges = new() { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 16, 0) };
    readonly Gauge cpu = new(), memory = new(), swap = new();
    readonly List<Gauge> disks = [];
    readonly TextBlock more = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock model = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 16, 0) };
    readonly TextBlock down = new() { FontSize = 11, MinWidth = 86, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock up = new() { FontSize = 11, MinWidth = 86, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer ticks = new() { Interval = TimeSpan.FromSeconds(1) };
    string measured = "";

    public StatsBar(ServerStats stats, Molo.Ssh.SessionPool pool) {
        this.stats = stats;
        this.pool = pool;
        Height = 28;
        BorderThickness = new Thickness(0, 1, 0, 0);
        BorderBrush = Look.Line;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        gauges.Children.Add(cpu);
        gauges.Children.Add(memory);
        gauges.Children.Add(swap);
        for (var i = 0; i < 3; i++) {
            disks.Add(new Gauge());
            gauges.Children.Add(disks[i]);
        }
        gauges.Children.Add(more);
        model.Foreground = Look.Muted;
        down.Foreground = up.Foreground = Look.Muted;
        var left = new Grid();
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        left.Children.Add(gauges);
        SetColumn(model, 1);
        left.Children.Add(model);
        Children.Add(left);
        var rates = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 12, 0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        rates.Children.Add(down);
        rates.Children.Add(up);
        ToolTipService.SetToolTip(rates, T("Received and sent over the connection that this server's terminals and files share"));
        SetColumn(rates, 2);
        Children.Add(rates);
        stats.Changed += () => DispatcherQueue.TryEnqueue(Refresh);
        SizeChanged += (_, _) => Refresh();
        ticks.Tick += (_, _) => Measure();
        ticks.Start();
        Visibility = Visibility.Collapsed;
    }

    void Measure() {
        var host = stats.Host;
        if (host != measured) {
            measured = host;
            traffic.Clear();
        }
        traffic.Measure(host.Length > 0 ? pool.Traffic(host) : null, Environment.TickCount64);
        down.Text = "↓ " + (traffic.Known ? Look.Speed(traffic.Down) : "–");
        up.Text = "↑ " + (traffic.Known ? Look.Speed(traffic.Up) : "–");
    }

    public void Refresh() {
        Visibility = stats.Host.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var now = stats.Values;
        gauges.Visibility = model.Visibility = now != null && !stats.Unsupported ? Visibility.Visible : Visibility.Collapsed;
        gauges.Opacity = model.Opacity = stats.Stale ? 0.4 : 1;
        if (now == null)
            return;
        // What fits: first the amounts go, then disks, then the bars.
        var room = ActualWidth - 200;
        bool roomy = room >= 780, barred = room >= 480;
        var most = room >= 1230 ? 3 : room >= 1010 ? 2 : room >= 300 ? 1 : 0;
        gauges.Spacing = roomy ? 16 : 12;
        cpu.Show(T("CPU"), now.Cpu, "", string.Join("\n", new[] { now.Model, T("Cores: %1", now.Cores > 0 ? now.Cores.ToString() : "–"), T("Load: %1", now.Load.Length > 0 ? now.Load : "–") }.Where(l => l.Length > 0)), barred, roomy);
        var mem = now.MemoryTotal > 0 ? now.MemoryUsed / now.MemoryTotal : -1;
        memory.Show(T("Memory"), mem, mem < 0 ? "" : Look.Brief(now.MemoryUsed, now.MemoryTotal), mem < 0 ? "" : Look.Of(now.MemoryUsed, now.MemoryTotal), barred, roomy);
        var sw = now.SwapTotal > 0 ? now.SwapUsed / now.SwapTotal : -1;
        swap.Show(T("Swap"), sw, sw < 0 ? "" : Look.Brief(now.SwapUsed, now.SwapTotal), sw < 0 ? T("The server has no swap") : Look.Of(now.SwapUsed, now.SwapTotal), barred, roomy);
        swap.Visibility = room >= 300 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < disks.Count; i++) {
            var shown = i < Math.Min(most, now.Disks.Count);
            disks[i].Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (shown) {
                var d = now.Disks[i];
                disks[i].Show(T("Disk %1", d.Place), d.Share, Look.Brief(d.Used, d.Total), d.Place + "\n" + Look.Of(d.Used, d.Total), barred, roomy);
            }
        }
        // The disks there is no room for; one of them nearly full wants to be seen too.
        var rest = now.Disks.Skip(most).ToList();
        more.Visibility = rest.Count > 0 && most > 0 ? Visibility.Visible : Visibility.Collapsed;
        more.Text = "+" + rest.Count;
        more.Foreground = rest.Any(d => d.Share >= 0.9) ? Look.Critical : Look.Muted;
        ToolTipService.SetToolTip(more, rest.Count > 0 ? string.Join("\n", rest.Select(d => d.Place + "  " + Look.Of(d.Used, d.Total))) : null);
        model.Text = (now.Cores > 0 ? now.Cores + " × " : "") + (now.Model.Length > 0 ? now.Model : T("CPU"));
    }

    public string Describe() {
        var v = stats.Values;
        return v == null ? (stats.Unsupported ? "unsupported" : "") : $"cpu={v.Cpu:0.00} mem={v.MemoryUsed / Math.Max(1, v.MemoryTotal):0.00} disks={v.Disks.Count} stale={stats.Stale} down={down.Text} up={up.Text}";
    }
}

// One direction of a connection over the last minute.
sealed partial class TrafficGraph : Grid {
    readonly bool downward;
    readonly TextBlock speed = new() { FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    readonly TextBlock total = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock top = new() { FontSize = 11, Margin = new Thickness(6) };
    readonly Canvas plot = new();
    readonly Polygon area = new();
    readonly Polyline line = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
    readonly List<Rectangle> rules = [];
    IReadOnlyList<Sample> samples = [];

    public TrafficGraph(string title, bool down) {
        downward = down;
        RowSpacing = 6;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 60 });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock { Text = title, Foreground = Look.Muted, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(name);
        SetColumn(speed, 1);
        head.Children.Add(speed);
        total.Foreground = Look.Muted;
        SetColumn(total, 2);
        head.Children.Add(total);
        Children.Add(head);

        var frame = new Border { CornerRadius = new CornerRadius(4), Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"] };
        var color = (Look.Accent as SolidColorBrush)?.Color ?? Microsoft.UI.Colors.SteelBlue;
        area.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, color.R, color.G, color.B));
        line.Stroke = Look.Accent;
        for (var i = 0; i < 3; i++) {
            var rule = new Rectangle { Height = 1, Fill = Look.Line };
            rules.Add(rule);
            plot.Children.Add(rule);
        }
        plot.Children.Add(area);
        plot.Children.Add(line);
        var inside = new Grid();
        inside.Children.Add(plot);
        top.Foreground = Look.Muted;
        top.HorizontalAlignment = HorizontalAlignment.Left;
        top.VerticalAlignment = VerticalAlignment.Top;
        inside.Children.Add(top);
        frame.Child = inside;
        frame.Clip = null;
        plot.SizeChanged += (_, _) => Draw();
        SetRow(frame, 1);
        Children.Add(frame);

        var foot = new Grid();
        foot.Children.Add(new TextBlock { Text = T("60 seconds ago"), FontSize = 11, Foreground = Look.Muted });
        foot.Children.Add(new TextBlock { Text = T("now"), FontSize = 11, Foreground = Look.Muted, HorizontalAlignment = HorizontalAlignment.Right });
        SetRow(foot, 2);
        Children.Add(foot);
    }

    // Speed below 0 when it isn't known; total too.
    public void Show(IReadOnlyList<Sample> now, double bytesPerSecond, double sum) {
        samples = [.. now];
        speed.Text = bytesPerSecond < 0 ? "–" : Look.Speed(bytesPerSecond);
        total.Text = sum < 0 ? "" : T("%1 in all", Units.Size(sum));
        Draw();
    }

    void Draw() {
        double width = plot.ActualWidth, height = plot.ActualHeight;
        for (var i = 0; i < rules.Count; i++) {
            rules[i].Width = width;
            Canvas.SetTop(rules[i], Math.Round(height * (i + 1) / 4));
        }
        double Of(Sample s) => downward ? s.Down : s.Up;
        var most = Math.Max(1024, samples.Count == 0 ? 0 : samples.Max(Of)) * 1.1;
        top.Text = Look.Speed(most);
        var points = new PointCollection();
        var fill = new PointCollection();
        if (samples.Count > 1 && width > 0) {
            var end = samples[^1].At;
            foreach (var s in samples)
                points.Add(new Point(Math.Max(0, width * (1 + (s.At - end) / (double)Traffic.Span)), height * (1 - Of(s) / most)));
            fill.Add(new Point(points[0].X, height));
            foreach (var p in points)
                fill.Add(p);
            fill.Add(new Point(width, height));
        }
        line.Points = points;
        area.Points = fill;
    }
}
