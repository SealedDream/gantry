using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Bastion.Shell;

/// <summary>
/// U86: a breadcrumb path bar over a quiet path box. At rest the folder shows as quiet segment buttons (click one to go
/// there); a click on the empty part of the bar, or focus by keyboard or UI Automation, shows the box to type a path.
/// Enter goes there (the caller's own KeyDown), Esc puts the path back, and leaving the box shows the segments again.
/// The box stays in the tree with its name and value, so tests and screen readers read the full path.
/// </summary>
internal sealed class PathCrumbs
{
    private readonly TextBox _box;
    private readonly Func<string, IReadOnlyList<(string Label, string Path)>> _split;
    private readonly Action<string> _go;
    private readonly StackPanel _segments = new() { Orientation = Orientation.Horizontal, Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer _strip;
    private string _shown = "";

    public Grid Root { get; } = new();

    public PathCrumbs(TextBox box, string name, Func<string, IReadOnlyList<(string, string)>> split, Action<string> go)
    {
        _box = box;
        _split = split;
        _go = go;
        _strip = new ScrollViewer
        {
            Content = _segments,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // Transparent, not null: a click on the empty part reaches the strip and opens the box.
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            // V13-OFFCENTRE: the segments sat at the strip's top while the button beside the crumbs (Up) centred in the
            // row. The strip is ControlHeight (the box's and the buttons' height) and centred, like that button.
            Height = Ui.Double("ControlHeight"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_strip, name + " path");
        AutomationProperties.SetAccessibilityView(_strip, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        _strip.Tapped += (_, e) => { if (e.OriginalSource is not Button) { e.Handled = true; Edit(); } };
        _strip.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) Build(); };

        Root.Children.Add(_box);
        Root.Children.Add(_strip);
        _box.Opacity = 0;
        _box.GotFocus += (_, _) => { _shown = _box.Text; _box.Opacity = 1; _strip.Visibility = Visibility.Collapsed; _box.SelectAll(); };
        _box.LostFocus += (_, _) => Rest();
        _box.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            e.Handled = true;
            _box.Text = _shown;
            Rest();
        };
        _box.TextChanged += (_, _) => { if (_box.FocusState == FocusState.Unfocused) Build(); };
        Build();
    }

    private void Edit()
    {
        _box.Opacity = 1;
        _strip.Visibility = Visibility.Collapsed;
        _box.Focus(FocusState.Programmatic);
    }

    private void Rest()
    {
        _box.Opacity = 0;
        _strip.Visibility = Visibility.Visible;
        Build();
    }

    /// <summary>
    /// The segments, or, when they do not fit the bar, "… › last" with the hidden folders in the … menu, so the
    /// deepest folder's name always shows (a narrow Files pane at 150 % showed only "/ ›").
    /// </summary>
    private void Build()
    {
        var parts = _split(_box.Text ?? "");
        _strip.Content = _segments;
        Fill(parts);
        var room = _strip.ActualWidth;
        if (parts.Count > 1 && room > 0)
        {
            _segments.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            if (_segments.DesiredSize.Width > room) { _strip.Content = Collapsed(parts, room); _strip.ChangeView(0, null, null, true); return; }
        }
        ScrollToEnd();
    }

    private void Fill(IReadOnlyList<(string Label, string Path)> parts)
    {
        _segments.Children.Clear();
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0) _segments.Children.Add(Separator());
            _segments.Children.Add(Segment(parts[i].Label, parts[i].Path));
        }
    }

    /// <summary>
    /// "… › current folder" in a grid the bar's width bounds: the current folder takes the rest of the width and is
    /// ellipsis-trimmed, so it always shows. When even "… ›" plus a few characters do not fit, only the folder shows
    /// (the … folders are still one click away: a click on the bar opens the path box).
    /// </summary>
    private Grid Collapsed(IReadOnlyList<(string Label, string Path)> parts, double room)
    {
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        var hidden = HiddenMenu(parts.Take(parts.Count - 1));
        var sep = Separator();
        hidden.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        sep.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var withMenu = room - hidden.DesiredSize.Width - sep.DesiredSize.Width >= CurrentMinWidth;
        var (label, path) = parts[^1];
        var last = Segment(label, path);
        if (withMenu)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(hidden);
            Grid.SetColumn(sep, 1);
            g.Children.Add(sep);
            Grid.SetColumn(last, 2);
        }
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        last.HorizontalAlignment = HorizontalAlignment.Left;
        g.Children.Add(last);
        g.Width = room;
        return g;
    }

    // The fewest pixels the current folder keeps beside "… ›": a few characters and the ellipsis.
    private const double CurrentMinWidth = 48;

    private Button Segment(string label, string path)
    {
        var text = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        var b = new Button { Content = text, Style = Ui.Style("SubtleButtonStyle"), Padding = SegmentPadding, MinWidth = 0 };
        AutomationProperties.SetName(b, "Go to " + path);
        ToolTipService.SetToolTip(b, path);
        b.Click += (_, _) => _go(path);
        return b;
    }

    private static readonly Thickness SegmentPadding = new(6, 2, 6, 2);

    private static FrameworkElement Separator()
    {
        var sep = Ui.Icon("GlyphChevronRight", "SmallIconSize");
        sep.Opacity = 0.6;
        sep.Margin = new Thickness(2, 0, 2, 0);
        sep.VerticalAlignment = VerticalAlignment.Center;
        return sep;
    }

    /// <summary>"…": the folders above the last one, deepest first, each opens its folder.</summary>
    private Button HiddenMenu(IEnumerable<(string Label, string Path)> hidden)
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        foreach (var (_, path) in hidden.Reverse())
        {
            var item = new MenuFlyoutItem { Text = path };
            item.Click += (_, _) => _go(path);
            menu.Items.Add(item);
        }
        var b = new Button { Content = "…", Style = Ui.Style("SubtleButtonStyle"), Padding = SegmentPadding, MinWidth = 0, Flyout = menu };
        AutomationProperties.SetName(b, "Show the folders above");
        ToolTipService.SetToolTip(b, "Folders above");
        return b;
    }

    // The deepest folder stays in view if even the collapsed bar is wider than the strip.
    private void ScrollToEnd() => _strip.DispatcherQueue?.TryEnqueue(() => _strip.ChangeView(_strip.ScrollableWidth, null, null, true));

    /// <summary>"/a/b" → "/", "a", "b".</summary>
    public static IReadOnlyList<(string, string)> SplitRemote(string path)
    {
        var list = new List<(string, string)>();
        if (string.IsNullOrEmpty(path)) return list;
        if (!path.StartsWith('/')) return [(path, path)];
        list.Add(("/", "/"));
        var acc = "";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            acc += "/" + part;
            list.Add((part, acc));
        }
        return list;
    }

    /// <summary>"C:\Users\x" → "C:\", "Users", "x"; a UNC path keeps \\server\share as its first segment.</summary>
    public static IReadOnlyList<(string, string)> SplitLocal(string path)
    {
        var list = new List<(string, string)>();
        if (string.IsNullOrEmpty(path)) return list;
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return [(path, path)];
        list.Add((root.TrimEnd('\\').Length == 2 ? root : root.TrimEnd('\\'), root));
        var acc = root;
        foreach (var part in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            acc = Path.Combine(acc, part);
            list.Add((part, acc));
        }
        return list;
    }
}
