using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Molo.Ssh;
using static Molo.Text.Tr;

namespace Molo.App;

// What sits in a place of the workspace: a terminal, or a host's files.
public abstract class Pane : Grid {
    protected readonly DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();
    protected readonly Border focusLine = new() { Height = 2, VerticalAlignment = VerticalAlignment.Top };

    protected Pane(int paneId, string hostId, string hostName) {
        PaneId = paneId;
        HostId = hostId;
        HostName = hostName;
    }

    public int PaneId { get; }
    public string HostId { get; }
    public string HostName { get; set; }
    // Whether closing it cuts something off: a connection, or a transfer.
    public abstract bool Live { get; }
    public virtual HostKeyChangedException? KeyChanged => null;

    public event Action<Pane>? Entered, LiveChanged, CloseRequested, CheckKeyRequested;
    public event Action<Pane, string>? ShortcutPressed;

    protected void OnEntered() => Entered?.Invoke(this);
    protected void OnLiveChanged() => LiveChanged?.Invoke(this);
    protected void OnCloseRequested() => CloseRequested?.Invoke(this);
    protected void OnCheckKeyRequested() => CheckKeyRequested?.Invoke(this);
    protected void OnShortcut(string key) => ShortcutPressed?.Invoke(this, key);

    public abstract void SetFocused(bool focused, bool showLine);
    public abstract void TakeFocus();
    public abstract void Reconnect();
    public abstract void Close();
    public virtual void SetFontSize(double size) { }

    protected void ShowLine(bool on) =>
        focusLine.Background = on ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : null;
}

// How far a connection is: shown only when it takes a while, so a quick one
// doesn't flash.
public sealed class Connecting : Grid {
    readonly TextBlock name = new() { FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock phaseText = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    readonly Rectangle[] pieces = new Rectangle[4];
    readonly Storyboard pulse = new() { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
    readonly DispatcherTimer patience = new() { Interval = TimeSpan.FromMilliseconds(150) };
    bool waiting;

    public Connecting() {
        Visibility = Visibility.Collapsed;
        var column = new StackPanel { Spacing = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 360 };
        column.Children.Add(new ProgressRing { IsActive = true, Width = 48, Height = 48 });
        column.Children.Add(name);
        phaseText.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        column.Children.Add(phaseText);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        for (var i = 0; i < pieces.Length; i++)
            row.Children.Add(pieces[i] = new Rectangle { Width = 44, Height = 4, RadiusX = 2, RadiusY = 2 });
        column.Children.Add(row);
        Children.Add(column);
        patience.Tick += (_, _) => {
            patience.Stop();
            if (waiting)
                Visibility = Visibility.Visible;
        };
    }

    public void Begin(string hostName) {
        name.Text = hostName;
        waiting = true;
        Phase(null);
        patience.Start();
    }

    public void Phase(ConnectPhase? phase) {
        var step = phase switch { null => 0, ConnectPhase.Connecting => 1, ConnectPhase.Verifying => 2, ConnectPhase.LoggingIn => 3, _ => 4 };
        phaseText.Text = step switch {
            0 => T("Looking the server up…"),
            1 => T("Reaching the server…"),
            2 => T("Checking that it is the right server…"),
            3 => T("Logging in…"),
            _ => T("Opening…"),
        };
        var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var rest = (Brush)Application.Current.Resources["ControlStrongFillColorDisabledBrush"];
        pulse.Stop();
        pulse.Children.Clear();
        for (var i = 0; i < pieces.Length; i++) {
            pieces[i].Fill = i <= step ? accent : rest;
            pieces[i].Opacity = 1;
        }
        if (step < pieces.Length) {
            var animation = new DoubleAnimation { To = 0.35, Duration = TimeSpan.FromMilliseconds(600), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Storyboard.SetTarget(animation, pieces[step]);
            Storyboard.SetTargetProperty(animation, "Opacity");
            pulse.Children.Add(animation);
            pulse.Begin();
        }
    }

    public void End() {
        waiting = false;
        patience.Stop();
        pulse.Stop();
        Visibility = Visibility.Collapsed;
    }
}
