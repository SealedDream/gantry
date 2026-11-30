using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

/// <summary>
/// UI-5 (owner follow-up): the remote and local lists of the Files panel as the Mac's file table: a header row
/// (Name, Size, Modified) over rows with the same columns, so both lists line up, and an empty state inside each list.
/// </summary>
public sealed partial class SftpPanel
{
    private const double SizeColumn = 72;
    private const double ModifiedColumn = 116;
    private const double IconColumn = 16;
    // The ListViewItem's own content padding, so header captions sit over their cells.
    private static readonly Thickness ListHeaderMargin = new(16, 0, 12, 0);

    // Name keeps at least this much before Size or Modified may take space: a narrow pane (150 %, 800 px) drops
    // Modified first, then Size, so the file names always show.
    private const double NameMinColumn = 120;
    private const double ColumnGap = 8;

    private static Grid FileColumns()
    {
        var g = new Grid { ColumnSpacing = ColumnGap };
        foreach (var w in new[] { new GridLength(IconColumn), new GridLength(1, GridUnitType.Star), new GridLength(SizeColumn), new GridLength(ModifiedColumn) })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        g.SizeChanged += (_, e) => FitColumns(g, e.NewSize.Width);
        return g;
    }

    /// <summary>Which optional columns fit beside a Name of at least <see cref="NameMinColumn"/> (pure, for tests).</summary>
    internal static (bool Size, bool Modified) VisibleColumns(double width)
    {
        var baseWidth = IconColumn + ColumnGap + NameMinColumn;
        var withSize = baseWidth + ColumnGap + SizeColumn;
        var withBoth = withSize + ColumnGap + ModifiedColumn;
        return (width >= withSize, width >= withBoth);
    }

    private static void FitColumns(Grid g, double width)
    {
        var (size, modified) = VisibleColumns(width);
        Show(g, 2, size, SizeColumn);
        Show(g, 3, modified, ModifiedColumn);
    }

    private static void Show(Grid g, int column, bool on, double width)
    {
        g.ColumnDefinitions[column].Width = new GridLength(on ? width : 0);
        foreach (var child in g.Children)
            if (child is FrameworkElement f && Grid.GetColumn(f) == column) f.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Name, Size and Modified over a list, aligned with its rows.</summary>
    private static Grid FileHeader()
    {
        var g = FileColumns();
        g.Margin = ListHeaderMargin;
        foreach (var (col, text, right) in new[] { (1, "Name", false), (2, "Size", true), (3, "Modified", false) })
        {
            var t = Ui.Text(text, "CaptionSecondaryTextStyle");
            if (right) t.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(t, col);
            g.Children.Add(t);
        }
        AutomationProperties.SetAccessibilityView(g, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return g;
    }

    private static UIElement FileRow(object tag, bool isDir, string name, ulong size, DateTimeOffset? modified)
    {
        var g = FileColumns();
        g.Tag = tag;
        g.MinHeight = 28;
        var icon = isDir ? (FrameworkElement)new AppIcon { Kind = "Folder" } : Ui.Icon("GlyphDocument", "SmallIconSize");
        icon.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(icon);
        var text = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        var sizeText = Ui.Text(isDir ? "" : Size(size), "CaptionSecondaryTextStyle");
        sizeText.TextAlignment = TextAlignment.Right;
        sizeText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(sizeText, 2);
        g.Children.Add(sizeText);
        var when = modified is { } m ? m.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.CurrentCulture) : "";
        var whenText = Ui.Text(when, "CaptionSecondaryTextStyle");
        whenText.VerticalAlignment = VerticalAlignment.Center;
        whenText.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(whenText, 3);
        g.Children.Add(whenText);
        AutomationProperties.SetName(g, isDir ? $"{name}, folder" : $"{name}, {Size(size)}");
        return g;
    }

    /// <summary>A list under its header, with its empty-state text centred in the list area.</summary>
    private static Grid FileListArea(ListView list, TextBlock empty)
    {
        empty.Style = Ui.Style("CaptionSecondaryTextStyle");
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        empty.IsHitTestVisible = false;
        var g = new Grid { RowSpacing = 4 };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(FileHeader());
        var body = new Grid { Children = { list, empty } };
        Grid.SetRow(body, 1);
        g.Children.Add(body);
        return g;
    }
}
