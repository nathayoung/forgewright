using WinUIMail.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WinUIMail.Views;

/// <summary>
/// The thin line between two panes that can be dragged to resize them. It draws a 1 px divider
/// but catches the mouse over a wider strip, shows the resize cursor, and reports how far it
/// was dragged; the page decides what that means. Double-click asks for the default size.
/// </summary>
public sealed partial class PaneSplitter : Grid
{
    /// <summary>Width of the strip that reacts to the mouse.</summary>
    private const double GripSize = 8;

    private readonly Rectangle _line = new();
    private Orientation _orientation = Orientation.Vertical;
    private Windows.Foundation.Point? _start;

    public PaneSplitter()
    {
        // Transparent (not null) so the whole strip is hit-testable.
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _line.Follow(Shape.FillProperty, "DividerStrokeColorDefaultBrush");
        Children.Add(_line);
        IsTabStop = false;
        ApplyOrientation();

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += (_, _) => Finish();
        DoubleTapped += (_, _) => ResetRequested?.Invoke(this, EventArgs.Empty);
        ToolTipService.SetToolTip(this, "Drag to resize. Double-click to reset.");
    }

    /// <summary>Vertical: a line between side-by-side panes (drags left and right). Horizontal: between stacked panes.</summary>
    public Orientation Orientation
    {
        get => _orientation;
        set
        {
            _orientation = value;
            ApplyOrientation();
        }
    }

    /// <summary>Raised while dragging with the distance from where the drag started, in view pixels.</summary>
    public event EventHandler<double>? Dragging;

    /// <summary>Raised when the drag ends, to save the new size.</summary>
    public event EventHandler? DragCompleted;

    /// <summary>Raised on double-click.</summary>
    public event EventHandler? ResetRequested;

    private void ApplyOrientation()
    {
        var vertical = _orientation == Orientation.Vertical;
        // The strip is GripSize wide but takes only 1 px of layout: the negative margins let it
        // hang over both panes.
        Width = vertical ? GripSize : double.NaN;
        Height = vertical ? double.NaN : GripSize;
        Margin = vertical ? new Thickness(-(GripSize - 1) / 2, 0, -(GripSize - 1) / 2, 0) : new Thickness(0, -(GripSize - 1) / 2, 0, -(GripSize - 1) / 2);
        _line.Width = vertical ? 1 : double.NaN;
        _line.Height = vertical ? double.NaN : 1;
        _line.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        _line.VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        ProtectedCursor = InputSystemCursor.Create(vertical ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (XamlRoot?.Content is not UIElement root) return;
        _start = e.GetCurrentPoint(root).Position;
        CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_start is not { } start || XamlRoot?.Content is not UIElement root) return;
        var now = e.GetCurrentPoint(root).Position;
        Dragging?.Invoke(this, _orientation == Orientation.Vertical ? now.X - start.X : now.Y - start.Y);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        ReleasePointerCapture(e.Pointer);
        Finish();
        e.Handled = true;
    }

    private void Finish()
    {
        if (_start is null) return;
        _start = null;
        DragCompleted?.Invoke(this, EventArgs.Empty);
    }
}
