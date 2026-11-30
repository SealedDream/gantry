using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Windows.UI.Core;

namespace Bastion.Shell;

/// <summary>
/// A splitter that sets the width of one grid column, or (with <see cref="Row"/>) the height of one grid row. Drag it with mouse, pen or touch, or focus it and use
/// Left/Right (Shift for larger steps), Home/End for the limits and Enter (or a double-click) for the default width.
/// WinUI 3 has no GridSplitter; this avoids a toolkit dependency. Its only feedback is a plain colour change on
/// hover and while dragging: no animation (docs/TESTING.md, "WinUI CPU spin").
/// </summary>
public sealed partial class PaneSplitter : ContentControl
{
    private const double KeyStep = 8, LargeKeyStep = 48;
    private readonly Rectangle _line = new() { HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
    private bool _dragging, _hover;
    private double _startX, _startWidth;

    /// <summary>The column this splitter resizes.</summary>
    public ColumnDefinition? Column { get; set; }

    /// <summary>The row this splitter resizes instead: a horizontal bar dragged up and down (Up/Down keys).</summary>
    public RowDefinition? Row
    {
        get => _row;
        set
        {
            _row = value;
            _line.Width = double.NaN;
            _line.Height = Ui.Double("SplitterLineWidth");
            _line.HorizontalAlignment = HorizontalAlignment.Stretch;
            _line.VerticalAlignment = VerticalAlignment.Center;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
        }
    }
    private RowDefinition? _row;

    private double Size => _row?.ActualHeight ?? Column?.ActualWidth ?? 0;
    private bool HasTarget => _row is not null || Column is not null;

    /// <summary>True when the column lies to the right of the splitter, so dragging left widens it.</summary>
    public bool ColumnIsAfter { get; set; }

    public double MinValue { get; set; } = 160;
    public double MaxValue { get; set; } = 600;
    public double DefaultValue { get; set; } = 260;

    /// <summary>Raised when a drag ends or a key changed the width.</summary>
    public event EventHandler? WidthCommitted;

    public PaneSplitter()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        _line.Width = Ui.Double("SplitterLineWidth");
        // A transparent (not null) background makes the whole width hit-testable.
        Content = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { _line } };
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);

        PointerEntered += (_, _) => { _hover = true; UpdateLine(); };
        PointerExited += (_, _) => { _hover = false; UpdateLine(); };
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += (_, e) => EndDrag(e.Pointer);
        PointerCaptureLost += (_, _) => EndDrag(null);
        DoubleTapped += (_, e) => { Commit(DefaultValue); e.Handled = true; };
        KeyDown += OnKey;
        ActualThemeChanged += (_, _) => UpdateLine();
    }

    private void UpdateLine() =>
        _line.Fill = _hover || _dragging ? Ui.Brush(this, "SplitterHoverBrush") : null;

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!HasTarget) return;
        var point = e.GetCurrentPoint(null);
        if (point.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed) return;
        _dragging = CapturePointer(e.Pointer);
        _startX = _row is null ? point.Position.X : point.Position.Y;
        _startWidth = Size;
        Focus(FocusState.Pointer);
        UpdateLine();
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || !HasTarget) return;
        var p = e.GetCurrentPoint(null).Position;
        var dx = (_row is null ? p.X : p.Y) - _startX;
        Apply(_startWidth + (ColumnIsAfter ? -dx : dx));
        e.Handled = true;
    }

    private void EndDrag(Pointer? pointer)
    {
        if (!_dragging) return;
        _dragging = false;
        if (pointer is not null) ReleasePointerCapture(pointer);
        UpdateLine();
        WidthCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (!HasTarget) return;
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        var step = shift ? LargeKeyStep : KeyStep;
        var (more, less) = _row is null ? (VirtualKey.Right, VirtualKey.Left) : (VirtualKey.Down, VirtualKey.Up);
        var wider = ColumnIsAfter ? less : more;
        var narrower = ColumnIsAfter ? more : less;
        var width = Size;
        if (e.Key == wider) Commit(width + step);
        else if (e.Key == narrower) Commit(width - step);
        else if (e.Key == VirtualKey.Home) Commit(MinValue);
        else if (e.Key == VirtualKey.End) Commit(MaxValue);
        else if (e.Key == VirtualKey.Enter) Commit(DefaultValue);
        else return;
        e.Handled = true;
    }

    private void Commit(double width)
    {
        Apply(width);
        WidthCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void Apply(double width)
    {
        var size = new GridLength(Math.Round(Math.Clamp(width, MinValue, Math.Max(MinValue, MaxValue))));
        if (_row is not null) _row.Height = size;
        else if (Column is not null) Column.Width = size;
    }
}
