using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.ComponentModel;
using Molo.Store;

namespace Molo.App;

// One row of the side list: a host, or a folder of them.
public sealed partial class RowItem(HostRow row) : INotifyPropertyChanged {
    public HostRow Row { get; } = row;
    public string Id => Row.Id;
    public string Name => Row.Name;
    public string Detail => Row.Detail;
    public bool IsFolder => Row.IsFolder;
    public Thickness Indent => !IsFolder && Row.Folder.Length > 0 ? new Thickness(24, 0, 4, 0) : new Thickness(0, 0, 4, 0);
    // Segoe Fluent Icons: chevron right for a closed folder, down for an open one.
    public string Chevron => Row.Closed ? "\xE76C" : "\xE70D";
    public string Count => Row.Closed ? Row.Hosts.Count.ToString() : "";

    bool live;
    public bool Live {
        get => live;
        set {
            if (live == value) return;
            live = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LiveVisibility)));
        }
    }
    public Visibility LiveVisibility => live ? Visibility.Visible : Visibility.Collapsed;
    public event PropertyChangedEventHandler? PropertyChanged;
    public override string ToString() => Name;
}

public sealed partial class RowTemplates : DataTemplateSelector {
    public DataTemplate? Host { get; set; }
    public DataTemplate? Folder { get; set; }
    protected override DataTemplate? SelectTemplateCore(object item) => item is RowItem { IsFolder: true } ? Folder : Host;
    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

// A thin edge that is dragged: the side list's, or the one between two terminals.
public sealed partial class Sizer : Grid {
    bool dragging, vertical;
    double start;

    public bool Vertical {
        get => vertical;
        set {
            vertical = value;
            ProtectedCursor = InputSystemCursor.Create(value ? InputSystemCursorShape.SizeNorthSouth : InputSystemCursorShape.SizeWestEast);
        }
    }

    // How far from where the drag started, in pixels.
    public event Action<double>? Dragged;
    public event Action? Done;
    public event Action? Reset;

    // A hairline in the middle, where the edge is.
    public bool ShowsLine {
        set {
            if (!value) return;
            Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle {
                Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Width = vertical ? double.NaN : 1, Height = vertical ? 1 : double.NaN,
                HorizontalAlignment = vertical ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
                VerticalAlignment = vertical ? VerticalAlignment.Center : VerticalAlignment.Stretch,
            });
        }
    }

    public Sizer() {
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Vertical = false;
        PointerPressed += (_, e) => {
            dragging = CapturePointer(e.Pointer);
            start = Position(e);
            e.Handled = true;
        };
        PointerMoved += (_, e) => {
            if (dragging)
                Dragged?.Invoke(Position(e) - start);
        };
        PointerReleased += (_, e) => {
            if (!dragging) return;
            dragging = false;
            ReleasePointerCapture(e.Pointer);
            Done?.Invoke();
        };
        PointerCaptureLost += (_, _) => {
            if (!dragging) return;
            dragging = false;
            Done?.Invoke();
        };
        DoubleTapped += (_, _) => Reset?.Invoke();
    }

    double Position(PointerRoutedEventArgs e) {
        var p = e.GetCurrentPoint(XamlRoot.Content).Position;
        return vertical ? p.Y : p.X;
    }
}
