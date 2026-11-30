using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

/// <summary>
/// A plugin tree with columns drawn as a table (WIT <c>tree</c>: "With columns it is a tree table"; the first column is
/// the item's label, <c>cells</c> fill the rest), and sortable column headers for tables and tree tables. Before this,
/// a tree drew its labels only: Docker's containers showed bare names and PostgreSQL's plan lost its cost and time
/// columns (DOCKER-REDESIGN). A header click sends <c>sorted</c> (column, ascending); the plugin sorts and sends the
/// node again, which reloads it.
/// </summary>
internal sealed partial class PluginTabView
{
    /// <summary>Indent per tree level, the size of the disclosure button and of the sort arrow.</summary>
    private const double TreeIndent = 16, DisclosureSize = 24, SortGlyphSize = 10;
    private const string SortUpGlyph = "", SortDownGlyph = "";

    /// <summary>The last sort the user picked, per node: drawn as the arrow on that header.</summary>
    private readonly Dictionary<int, (int Column, bool Ascending)> _sorts = [];
    /// <summary>The selected item of each tree table (its key), kept across redraws.</summary>
    private readonly Dictionary<int, string> _treeSelection = [];

    private static List<JsonObject> ColumnsOf(JsonObject rec) => (rec["columns"] as JsonArray ?? []).OfType<JsonObject>().ToList();

    private static bool IsTreeTable(JsonObject rec) => ColumnsOf(rec).Count >= 2;

    /// <summary>The header row: a sortable column is a quiet button with the sort arrow when it is the sorted one.</summary>
    private Border SortableHeader(int id, IReadOnlyList<JsonObject> columns, double[] widths, bool[]? numeric = null)
    {
        var header = GridRow(widths);
        header.Padding = new Thickness(TableCellInset, 0, TableCellInset, 0);
        for (var i = 0; i < columns.Count; i++)
        {
            var titleText = PluginViewModel.Str(columns[i], "title") ?? "";
            var title = Ui.Text(titleText, "BodyStrongTextStyle");
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.VerticalAlignment = VerticalAlignment.Center;
            PluginDashboardParts.TipWhenTrimmed(title);
            var right = numeric is not null && i < numeric.Length && numeric[i];
            if (right) title.HorizontalAlignment = HorizontalAlignment.Right;
            if (!(PluginViewModel.Bool(columns[i], "sortable") ?? false))
            {
                AddGridCell(header, title, i, columns.Count);
                continue;
            }
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space4"), Children = { title } };
            var sorted = _sorts.TryGetValue(id, out var s) && s.Column == i;
            if (sorted)
            {
                content.Children.Add(new FontIcon
                {
                    Glyph = s.Ascending ? SortUpGlyph : SortDownGlyph,
                    FontFamily = (FontFamily)Application.Current.Resources["SymbolFontFamily"],
                    FontSize = SortGlyphSize,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            var b = new Button
            {
                Content = content,
                Style = Ui.Style("SubtleButtonStyle"),
                Padding = new Thickness(0),
                MinHeight = TableRowHeight,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(b, $"Sort by {titleText}");
            AutomationProperties.SetAutomationId(b, $"plugin-sort-{id}-{i}");
            ToolTipService.SetToolTip(b, sorted ? (s.Ascending ? "Sorted ascending; click for descending" : "Sorted descending; click for ascending") : $"Sort by {titleText}");
            var column = i;
            b.Click += (_, _) =>
            {
                var ascending = !(_sorts.TryGetValue(id, out var now) && now.Column == column && now.Ascending);
                _sorts[id] = (column, ascending);
                _model.SortInput(id, column, ascending);
            };
            AddGridCell(header, b, i, columns.Count);
        }
        return new Border { BorderBrush = Ui.Brush(this, "DividerBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
    }

    /// <summary>The grid of a header or row: a header's Border, a table row's band Border, a tree row's list item.</summary>
    private static Grid? RowGridOf(object? o) => o switch
    {
        Grid g => g,
        Border b => RowGridOf(b.Child),
        ContentControl c => RowGridOf(c.Content),
        _ => null,
    };

    /// <summary>Gives every row (and the header) the same column widths; the last column keeps the rest.</summary>
    private static void ApplyWidths(UIElement header, ListView list, double[] widths)
    {
        foreach (var g in list.Items.Prepend(header).Select(RowGridOf).OfType<Grid>())
            for (var i = 0; i < Math.Min(widths.Length, g.ColumnDefinitions.Count); i++)
            {
                if (i == widths.Length - 1) g.ColumnDefinitions[i].MinWidth = widths[i];
                else g.ColumnDefinitions[i].Width = new GridLength(widths[i]);
            }
    }

    /// <summary>Column widths from real text: the estimate (PluginTableFit) undercounts wide letters, so "Command" was
    /// cut to "Comma…" (#1608). Each column's three longest values and its title are measured.</summary>
    private static double[] Measured(IReadOnlyList<string> titles, IReadOnlyList<IReadOnlyList<string>> rows, double[] widths, IReadOnlyList<double>? lead)
    {
        var w = widths.ToArray();
        for (var i = 0; i < w.Length; i++)
        {
            var values = rows.Take(PluginTableFit.FitRows).Select(r => i < r.Count ? r[i] : "").OrderByDescending(v => v.Length).Take(3);
            var widest = values.Select(v => TextWidth(v, "BodyTextStyle")).Append(i < titles.Count ? TextWidth(titles[i], "BodyStrongTextStyle") + SortGlyphSize + 4 : 0).Max();
            var room = widest + PluginTableFit.Pad + (lead is not null && i < lead.Count ? lead[i] : 0);
            w[i] = Math.Clamp(Math.Max(w[i], room), PluginTableFit.MinWidth, PluginTableFit.MaxWidth);
        }
        return w;
    }

    private static double TextWidth(string text, string style)
    {
        if (text.Length == 0) return 0;
        var t = Ui.Text(text, style);
        t.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return t.DesiredSize.Width;
    }

    /// <summary>The header and the rows in one sideways scroller: as wide as the visible area. Too narrow for the columns,
    /// the long text columns give way first (ShrinkToFit); only past their minimums does it scroll.</summary>
    private static ScrollViewer Sideways(UIElement header, ListView list, double[] widths)
    {
        var grid = new StackPanel { Children = { header, list } };
        var sideways = new ScrollViewer
        {
            Content = grid,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
        };
        const double edges = 2 * TableCellInset + 24;
        sideways.SizeChanged += (_, e) =>
        {
            var fitted = PluginTableFit.ShrinkToFit(widths, e.NewSize.Width - edges);
            ApplyWidths(header, list, fitted);
            grid.Width = Math.Max(e.NewSize.Width, fitted.Sum() + edges);
        };
        return sideways;
    }

    private FrameworkElement EmptyLine(int id)
    {
        var none = Ui.Text("Nothing to show.", "BodyTextStyle");
        none.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
        none.Margin = new Thickness(TableCellInset, 8, TableCellInset, 8);
        AutomationProperties.SetAutomationId(none, $"plugin-table-empty-{id}");
        return none;
    }

    /// <summary>One visible item of a tree table and how deep it sits.</summary>
    private sealed record TreeLine(JsonObject Item, int Depth);

    /// <summary>The items shown now: each level in the plugin's order, an open item's children under it. A level not
    /// read yet is asked for; it draws when the answer comes (the tree's version changes).</summary>
    private List<TreeLine> VisibleRows(int id, string? parent, int depth, List<TreeLine> into)
    {
        var items = _model.Children(id, parent);
        if (items is null) { _model.AskChildren(id, parent); return into; }
        foreach (var item in items)
        {
            into.Add(new TreeLine(item, depth));
            var key = PluginViewModel.Str(item, "key") ?? "";
            if ((PluginViewModel.Bool(item, "has-children") ?? false) && _openTree.Contains(PluginViewModel.ChildKey(id, key)))
                VisibleRows(id, key, depth + 1, into);
        }
        return into;
    }

    /// <summary>An item's cells as values, as the table's rows are decoded (WIT cells arrive as {kind, value}).</summary>
    private static IReadOnlyList<JsonNode?> CellsOf(JsonObject item) =>
        (item["cells"] as JsonArray ?? []).Select(c => c is JsonObject o && o["kind"] is not null ? PluginViewModel.Cell(o) : c).ToList();

    /// <summary>A tree with columns: header, then one row per visible item (indent, disclosure, label, cells), single
    /// selection (sent as <c>selected</c>), the item's menu on right-click, and <c>open</c> on double-click.</summary>
    private StackPanel TreeTable(int id, JsonObject rec)
    {
        var columns = ColumnsOf(rec);
        var titles = columns.Select(c => PluginViewModel.Str(c, "title") ?? "").ToList();
        var rows = VisibleRows(id, null, 0, []);
        // A flat list (no item has children) draws its labels without the tree's indent and disclosure room.
        var flat = rows.All(r => r.Depth == 0 && !(PluginViewModel.Bool(r.Item, "has-children") ?? false));
        var texts = rows.Take(PluginTableFit.FitRows)
            .Select(r => (IReadOnlyList<string>)new[] { (flat ? "" : new string(' ', r.Depth * 2 + 4)) + (PluginViewModel.Str(r.Item, "label") ?? "") }
                .Concat(CellsOf(r.Item).Select(PluginViewModel.CellText)).ToList())
            .ToList();
        var extra = new double[columns.Count];
        foreach (var r in rows.Take(PluginTableFit.FitRows))
        {
            var cells = CellsOf(r.Item);
            for (var i = 0; i < Math.Min(cells.Count, columns.Count - 1); i++) extra[i + 1] = Math.Max(extra[i + 1], PluginDashboardParts.LeadWidth(cells[i]));
        }
        var widths = Measured(titles, texts, PluginTableFit.Widths(titles, texts, extra), extra);
        var panel = new StackPanel { Spacing = 4 };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 480, ItemContainerStyle = CompactRowStyle() };
        AccentSelection(list);
        var band = Ui.Brush(this, "SubtleFillColorSecondaryBrush");
        for (var k = 0; k < rows.Count; k++)
        {
            var item = TreeTableRow(id, rows[k], widths, columns.Count, flat);
            // Alternating bands on the row's content, as the plain table (#1578), so the selection's accent shows through.
            if (k % 2 == 1 && item.Content is Panel row) row.Background = band;
            list.Items.Add(item);
        }
        var picked = _treeSelection.GetValueOrDefault(id);
        if (picked is not null)
        {
            var at = rows.FindIndex(r => PluginViewModel.Str(r.Item, "key") == picked);
            if (at >= 0) list.SelectedIndex = at;
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= rows.Count) return;
            var key = PluginViewModel.Str(rows[list.SelectedIndex].Item, "key") ?? "";
            if (key.Length == 0 || key == _treeSelection.GetValueOrDefault(id)) return;
            _treeSelection[id] = key;
            _model.SelectTreeItem(id, key);
        };
        AutomationProperties.SetName(list, "Plugin tree table");
        AutomationProperties.SetAutomationId(list, $"plugin-treetable-{id}");
        panel.Children.Add(Sideways(SortableHeader(id, columns, widths), list, widths));
        if (rows.Count == 0 && _model.Children(id, null) is { Count: 0 }) panel.Children.Add(EmptyLine(id));
        return panel;
    }

    private ListViewItem TreeTableRow(int id, TreeLine row, double[] widths, int columnCount, bool flat)
    {
        var item = row.Item;
        var key = PluginViewModel.Str(item, "key") ?? "";
        var label = PluginViewModel.Str(item, "label") ?? key;
        var g = GridRow(widths);
        var first = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space4"), VerticalAlignment = VerticalAlignment.Center };
        if (!flat) first.Children.Add(new Border { Width = row.Depth * TreeIndent });
        if (!flat && (PluginViewModel.Bool(item, "has-children") ?? false))
        {
            var open = _openTree.Contains(PluginViewModel.ChildKey(id, key));
            var disclose = new Button
            {
                Content = Ui.Icon(open ? "GlyphChevronDown" : "GlyphChevronRight", "SmallIconSize"),
                Style = Ui.Style("SubtleButtonStyle"),
                Width = DisclosureSize, Height = DisclosureSize, MinHeight = 0, Padding = new Thickness(0),
            };
            AutomationProperties.SetName(disclose, open ? $"Collapse {label}" : $"Expand {label}");
            disclose.Click += (_, _) =>
            {
                var ck = PluginViewModel.ChildKey(id, key);
                if (!_openTree.Remove(ck)) _openTree.Add(ck);
                _model.TouchChildren();
            };
            first.Children.Add(disclose);
        }
        else if (!flat) first.Children.Add(new Border { Width = DisclosureSize });
        var text = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        first.Children.Add(text);
        AddGridCell(g, first, 0, columnCount);
        var cells = CellsOf(item);
        for (var i = 0; i < Math.Min(cells.Count, columnCount - 1); i++) AddGridCell(g, PluginDashboardParts.Cell(this, cells[i]), i + 1, columnCount);
        if (PluginViewModel.IsDimmed(cells)) g.Opacity = 0.5;
        // The row (its list item: a Grid has no automation peer) is found by its label, by UI tests and screen
        // readers, as the label-only tree's buttons were; its menu opens on right-click anywhere on the row.
        var container = new ListViewItem { Content = g };
        AutomationProperties.SetName(container, label);
        AttachMenu(container, id, key, item);
        if (item["menu"] is JsonArray menu && menu.OfType<JsonObject>().Any(m => PluginViewModel.Str(m, "id") == "open"))
            container.DoubleTapped += (_, _) => _model.MenuInput(id, key, "open");
        return container;
    }
}
