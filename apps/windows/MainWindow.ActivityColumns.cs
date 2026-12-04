using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

// V13-ACTIVITY-ADAPTIVE (Native Windows): the Activity table's column widths come from the measured text (headers and the
// rows shown), not fixed shares. Every column gets at least its widest text; Connection and Host take the spare width.
// When the seven columns do not fit, User and Duration are hidden; each row's tooltip (its full description) still has
// them, and Export… writes them. No per-size values: the threshold is the measured sum.
public sealed partial class MainWindow
{
    internal static readonly string[] ActivityKeys = ["Started", "Connection", "Protocol", "Host", "User", "Duration", "Result"];
    private const int ActivityUserColumn = 4, ActivityDurationColumn = 5;
    private const double ActivityColumnSpacing = 8;
    /// <summary>A cell's left and right margin (template Margin="4,0,4,0").</summary>
    private const double ActivityCellInset = 8;

    private double[] _activityWidths = new double[ActivityKeys.Length];
    /// <summary>Natural widths of the rows shown, measured when the rows change (ShowActivityRows); a resize only lays
    /// them out (review M1).</summary>
    private double[]? _activityNatural;
    private bool _activityCompact;
    private Grid? _activityHeader;
    private ListView? _activityList;
    private readonly TextBlock _activityMeasure = new();
    private readonly TextBlock _activityHeaderMeasure = new();

    private double MeasureActivityText(string text, TextBlock? measurer = null)
    {
        var m = measurer ?? _activityMeasure;
        m.Text = text;
        m.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(m.DesiredSize.Width);
    }

    /// <summary>Each column's natural width: the widest of its header (with room for the sort arrow, so sorting never moves
    /// the columns) and its cells in the rows shown.</summary>
    private double[] NaturalActivityWidths()
    {
        // Headers are Ui.SortHeader: the title in TableHeaderTextStyle, then (sorted column only) Space4 and a SortGlyphSize
        // glyph; every header keeps room for the glyph so sorting never moves the columns.
        var glyph = Ui.Double("Space4") + Ui.Double("SortGlyphSize");
        var buttonChrome = ActivityHeaderPadding.Left + ActivityHeaderPadding.Right; // SubtleButtonStyle has no border
        var widths = ActivityKeys.Select(k => MeasureActivityText(k, _activityHeaderMeasure) + glyph + buttonChrome).ToArray();
        Func<ActivityRow, string>[] cells = [r => r.Started, r => r.Connection, r => r.Protocol, r => r.Target, r => r.User, r => r.Duration, r => r.Result];
        for (var i = 0; i < cells.Length; i++)
        {
            var measured = _activityShown.Select(cells[i]).Distinct().Select(t => MeasureActivityText(t) + ActivityCellInset).Order().ToList();
            if (measured.Count == 0) continue;
            // Connection and Host trim with a tooltip: they size from the typical (median) value, so one long name
            // neither hides User and Duration nor forces the others to shrink. The other columns take their widest.
            widths[i] = Math.Max(widths[i], i is 1 or 3 ? measured[measured.Count / 2] : measured[^1]);
        }
        // Each column's width includes the gap after it.
        return widths.Select(w => w + ActivityColumnSpacing).ToArray();
    }

    /// <summary>Lay the columns out for <paramref name="available"/> width: natural widths, spare to Connection and Host;
    /// User and Duration hidden when all seven do not fit; Connection and Host shrink (trim, tooltip) only past that.</summary>
    internal static (double[] Widths, bool Compact) LayoutActivityColumns(double[] natural, double available)
    {
        double Sum(IEnumerable<int> cols) => cols.Sum(i => natural[i]);
        var all = Enumerable.Range(0, natural.Length).ToArray();
        var compact = Sum(all) > available;
        var shown = compact ? all.Where(i => i is not ActivityUserColumn and not ActivityDurationColumn).ToArray() : all;
        var widths = new double[natural.Length];
        foreach (var i in shown) widths[i] = natural[i];
        int[] growing = [1, 3]; // Connection, Host
        var spare = available - Sum(shown);
        var growNatural = growing.Sum(i => natural[i]);
        foreach (var i in growing)
            widths[i] = Math.Max(24 + ActivityColumnSpacing, natural[i] + spare * natural[i] / growNatural);
        return (widths, compact);
    }

    /// <summary>The rows changed: measure again, then lay out.</summary>
    private void MeasureActivityColumns()
    {
        _activityNatural = _activityHeader is null ? null : NaturalActivityWidths();
        ApplyActivityColumns();
    }

    private void ApplyActivityColumns()
    {
        if (_activityHeader is not { Width: > 0 } header) return;
        _activityNatural ??= NaturalActivityWidths();
        (_activityWidths, _activityCompact) = LayoutActivityColumns(_activityNatural, header.Width);
        // Review M3: a hidden column cannot stay the sort; back to Started, newest first (after this layout pass).
        if (_activityCompact && _activitySort is "User" or "Duration")
        {
            _activitySort = "Started";
            _activityDescending = true;
            DispatcherQueue.TryEnqueue(() => { if (_pageKind == "activity") { ShowActivityPage(); ShowActivityRows(); } });
        }
        ApplyActivityWidths(header);
        foreach (var b in header.Children.OfType<Button>())
            b.Visibility = _activityWidths[Grid.GetColumn(b)] > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_activityList is { } list)
            for (var i = 0; i < list.Items.Count; i++)
                if (list.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: Grid g } item) ApplyActivityRow(g, item.Content as ActivityRow);
    }

    /// <summary>Pixel columns, no grid spacing: each width already holds its trailing gap, and a hidden column is 0.</summary>
    private void ApplyActivityWidths(Grid g)
    {
        g.ColumnSpacing = 0;
        for (var i = 0; i < g.ColumnDefinitions.Count && i < _activityWidths.Length; i++)
            g.ColumnDefinitions[i].Width = new GridLength(_activityWidths[i]);
    }

    private void ApplyActivityRow(Grid g, ActivityRow? row)
    {
        ApplyActivityWidths(g);
        foreach (var t in g.Children.OfType<TextBlock>())
            t.Visibility = _activityWidths[Grid.GetColumn(t)] > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Review M4: every cell has a tooltip; when compact each one is the row's full description, so the hidden User and
        // Duration show wherever the pointer is (the Mac does the same).
        if (row is null) return;
        foreach (var t in g.Children.OfType<TextBlock>())
        {
            var tip = _activityCompact ? row.Name : Grid.GetColumn(t) switch
            {
                1 => row.Connection,
                2 => row.ProtocolTip,
                3 => row.Target,
                _ => null,
            };
            ToolTipService.SetToolTip(t, tip);
            // WinUI does not report a tooltip as UI Automation help: set it, so screen readers (and the UI test) get the
            // hidden values too.
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(t, tip ?? "");
        }
    }

    private void WireActivityColumns(Canvas host, Grid header, ListView list)
    {
        _activityHeader = header;
        _activityList = list;
        _activityMeasure.Style = (Style)Application.Current.Resources["BodyTextBlockStyle"];
        _activityMeasure.TextWrapping = TextWrapping.NoWrap;
        _activityHeaderMeasure.Style = Ui.Style("TableHeaderTextStyle");
        _activityHeaderMeasure.TextWrapping = TextWrapping.NoWrap;
        _activityNatural = null;
        // The host follows the sheet's width (it asks for none); the header gets that width less the row padding.
        host.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width == e.PreviousSize.Width) return;
            header.Width = Math.Max(0, e.NewSize.Width - header.Margin.Left - header.Margin.Right);
            ApplyActivityColumns();
        };
        header.SizeChanged += (_, e) => host.Height = e.NewSize.Height + header.Margin.Top + header.Margin.Bottom;
        list.ContainerContentChanging += (_, e) =>
        {
            if (!e.InRecycleQueue && e.ItemContainer.ContentTemplateRoot is Grid g) ApplyActivityRow(g, e.Item as ActivityRow);
        };
    }
}
