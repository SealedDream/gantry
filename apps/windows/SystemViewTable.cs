using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

/// <summary>
/// UI-7: the Services, Processes and Event Log page body as a table (was a fixed-width monospace text box). The columns
/// share one definition between the header and the row template, so they line up and fill the page as it resizes
/// (star widths take the free space). A header click sorts by that column; a second click reverses. Proportional text,
/// monospace only for IDs. The Event Log shows one line per event and the whole message of the selected event below.
/// UI Automation: the list keeps the id SysViewRows (its items are named after their cells), the line under the bar
/// keeps SysViewStatus ("Windows · 12 of 277").
/// </summary>
internal sealed class SysViewTable
{
    private sealed record Column(string Key, string Header, GridLength Width, bool Mono = false, bool Right = false);

    private static readonly Dictionary<string, Column[]> Columns = new()
    {
        ["services"] = [new("Name", "Name", Star(1)), new("DisplayName", "Display name", Star(2)), new("Status", "Status", Px(120)), new("StartType", "Start type", Px(120))],
        ["processes"] = [new("Name", "Name", Star(2)), new("Pid", "PID", Px(80), Right: true), new("Cpu", "CPU", Px(90), Right: true),
            new("Memory", "Memory", Px(100), Right: true), new("User", "User", Star(1))],
        ["eventlog"] = [new("Time", "Time", Px(160)), new("Level", "Level", Px(120)), new("Source", "Source", Star(1)), new("EventId", "ID", Px(70), Mono: true, Right: true),
            new("Message", "Message", Star(3))],
        // U93/U94: a Linux host gets systemd's and ps's own columns, not the Windows ones with Linux values in them.
        ["services-linux"] = [new("Name", "Unit", Star(2)), new("DisplayName", "Description", Star(3)), new("Load", "Load", Px(100)),
            new("Status", "Active", Px(110)), new("Sub", "Sub", Px(100))],
        ["processes-linux"] = [new("Pid", "PID", Px(80), Right: true), new("User", "User", Px(120)), new("Cpu", "CPU", Px(80), Right: true),
            new("Memory", "Mem", Px(100), Right: true), new("Name", "Command", Star(1))],
    };
    private const string MonoFont = "Cascadia Mono, Consolas";
    private const double ColumnGap = 12;

    private readonly string _view;
    private Column[] _cols;
    private readonly List<object> _all = [];
    // Replaced as a whole on each change: one reset for the list, not a Clear and one Add per row (the Event Log's 5 s
    // poll did 500 adds each time, and its rows showed only the Level cell in the UI-7 after shots).
    private List<object> _shown = [];
    private readonly TextBox _filter = Ui.QuietField(new TextBox { PlaceholderText = "Filter", Width = 260, Padding = Ui.Thickness("SearchBoxPadding"), IsSpellCheckEnabled = false });
    private readonly StackPanel _bar;
    private readonly Grid _header;
    private readonly ListView _list;
    private readonly TextBlock _detailTitle = Ui.Text("", "BodyStrongTextStyle");
    private readonly TextBlock _detailMeta = Ui.Text("", "CaptionSecondaryTextStyle");
    private readonly TextBlock _detailText = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly Grid? _detail;
    private string _os = "";
    private string _sort;
    private bool _descending;

    public Grid Root { get; } = new() { RowSpacing = Ui.Double("Space8") };
    public TextBlock Status { get; } = Ui.Text("Loading…", "CaptionSecondaryTextStyle");

    // V13 layout audit (b): an empty table or a failed load shows a state in the table's place, not headers over a
    // blank body with the failure as a small caption. The page builds it (MainWindow.SheetEmptyState).
    private readonly Func<string, string, string, FrameworkElement> _stateFor;
    private readonly string _label;
    private FrameworkElement? _state;
    private string? _failure;

    public SysViewTable(string view, string label, Func<string, string, string, FrameworkElement> stateFor)
    {
        _stateFor = stateFor;
        _label = label;
        _view = Columns.ContainsKey(view) ? view : "eventlog";
        _cols = Columns[_view];
        // Newest events first; busiest processes first; services by name.
        (_sort, _descending) = _view switch { "eventlog" => ("Time", true), "processes" => ("Cpu", true), _ => ("Name", false) };

        AutomationProperties.SetName(_filter, "Filter");
        _filter.VerticalAlignment = VerticalAlignment.Center;
        _filter.TextChanged += (_, _) => Show();
        // U85: a search-style box like the sidebar's (MainWindow.xaml SearchPlaceholder): the magnifier sits inside its padding.
        var glass = Ui.Icon("GlyphSearch", "SmallIconSize");
        glass.Foreground = Ui.Brush(Root, "TextSecondaryBrush");
        Root.ActualThemeChanged += (_, _) => glass.Foreground = Ui.Brush(Root, "TextSecondaryBrush");
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.VerticalAlignment = VerticalAlignment.Center;
        glass.Margin = Ui.Thickness("SearchIconMargin");
        glass.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(glass, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        AutomationProperties.SetLandmarkType(_filter, Microsoft.UI.Xaml.Automation.Peers.AutomationLandmarkType.Search);
        var search = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { _filter, glass } };
        _bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), Children = { search } };
        AutomationProperties.SetAutomationId(Status, "SysViewStatus");

        _header = ColumnGrid();
        _header.Margin = new Thickness(16, 0, 12, 0); // the ListViewItem's own content padding, so header and cells line up
        _list = new ListView { SelectionMode = ListViewSelectionMode.Single, ItemTemplate = Template() };
        // U85: compact rows in all three views (a ListViewItem's own MinHeight, 40, overrode the template's 32).
        var compact = new Style(typeof(ListViewItem));
        compact.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, Ui.Double("TableRowHeight")));
        compact.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        _list.ItemContainerStyle = compact;
        AutomationProperties.SetName(_list, label);
        AutomationProperties.SetAutomationId(_list, "SysViewRows");

        var heights = new List<GridLength> { GridLength.Auto, GridLength.Auto, GridLength.Auto, new(1, GridUnitType.Star) };
        if (_view == "eventlog")
        {
            heights.Add(new GridLength(170));
            _detail = BuildDetail();
            _list.SelectionChanged += (_, _) => ShowDetail();
        }
        foreach (var h in heights) Root.RowDefinitions.Add(new RowDefinition { Height = h });
        Add(_bar, 0);
        Add(Status, 1);
        Add(_header, 2);
        Add(_list, 3);
        if (_detail is not null) Add(_detail, 4);
        BuildHeader();
        // Status colours come from the theme the page is drawn in: rebuild the rows when it changes.
        Root.Loaded += (_, _) => Repaint();
        Root.ActualThemeChanged += (_, _) => { Repaint(); Rebuild(); };
    }

    /// <summary>Filter, then the view's own controls (the log choice, Refresh), on one row.</summary>
    public void AddToBar(params FrameworkElement[] items)
    {
        foreach (var i in items) _bar.Children.Add(i);
    }

    /// <summary>New rows from the core: replace them, or append (the Event Log's tail) and keep the newest <paramref name="max"/>.</summary>
    public void SetData(IReadOnlyList<object> rows, bool append, int max, string os)
    {
        _os = os;
        UseColumns(os == "Linux" && Columns.TryGetValue(_view + "-linux", out var linux) ? linux : Columns[_view]);
        // A tail poll with nothing new (most of them) leaves the rows, the scroll position and the selection alone.
        if (append && rows.Count == 0) return;
        if (!append) _all.Clear();
        _all.AddRange(rows);
        if (_all.Count > max) _all.RemoveRange(0, _all.Count - max);
        Rebuild();
    }

    private void Rebuild()
    {
        var b = SysViewBrushes.For(Root);
        _rows = _all.Select(r => r switch
        {
            SysServiceDto s => (object)new SysServiceRow(s, b),
            SysProcessDto p => new SysProcessRow(p),
            SysEventDto e => new SysEventRow(e, b),
            _ => r,
        }).ToList();
        Show();
    }

    private List<object> _rows = [];

    private void Show()
    {
        var q = _filter.Text.Trim();
        var selected = (_list.SelectedItem as SysEventRow)?.Dto.Cursor;
        IEnumerable<object> shown = q.Length == 0 ? _rows : _rows.Where(r => Search(r).Contains(q, StringComparison.CurrentCultureIgnoreCase));
        shown = _descending ? shown.OrderByDescending(SortKey, Comparer<IComparable>.Default) : shown.OrderBy(SortKey, Comparer<IComparable>.Default);
        _shown = shown.ToList();
        _list.ItemsSource = _shown;
        if (selected is not null) _list.SelectedItem = _shown.OfType<SysEventRow>().FirstOrDefault(r => r.Dto.Cursor == selected);
        var text = $"{_os} · {_shown.Count} of {_rows.Count}";
        Status.Text = text;
        AutomationProperties.SetName(Status, text);
        _failure = null;
        ShowState();
        ShowDetail();
    }

    /// <summary>The load failed: the reason in the table's place (the rows already shown are kept underneath).</summary>
    public void ShowFailure(string message)
    {
        _failure = message;
        // The reason is in the state; the status line only says it failed, so the text is not shown twice.
        Status.Text = "Failed";
        AutomationProperties.SetName(Status, "Failed");
        ShowState();
    }

    /// <summary>Rows, or one state where they would be: failed, nothing on the host, or nothing matching the filter.</summary>
    private void ShowState()
    {
        if (_state is not null) Root.Children.Remove(_state);
        _state = _failure is { } why ? _stateFor("GlyphError", $"Could not load {_label}", why)
            : _rows.Count == 0 && Status.Text != "Loading…" ? _stateFor("GlyphList", $"No {_label.ToLowerInvariant()}", "Nothing to show on this host.")
            : _rows.Count > 0 && _shown.Count == 0 ? _stateFor("GlyphSearch", "No matches", "Clear the filter to see every row.")
            : null;
        var table = _state is null ? Visibility.Visible : Visibility.Collapsed;
        _header.Visibility = _list.Visibility = table;
        if (_state is null) return;
        _state.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(_state, "SysViewState");
        Grid.SetRow(_state, 3);
        Root.Children.Add(_state);
    }

    private static string Search(object r) => r switch
    {
        SysServiceRow s => $"{s.Name} {s.DisplayName} {s.Load} {s.Status} {s.StartType}",
        SysProcessRow p => $"{p.Name} {p.Pid} {p.User}",
        SysEventRow e => e.SearchText,
        _ => "",
    };

    private IComparable SortKey(object r) => (r, _sort) switch
    {
        (SysServiceRow s, "DisplayName") => s.DisplayName,
        (SysServiceRow s, "Status") => s.Status,
        (SysServiceRow s, "StartType") => s.StartType,
        (SysServiceRow s, "Load") => s.Load,
        (SysServiceRow s, "Sub") => s.Sub,
        (SysServiceRow s, _) => s.Name,
        (SysProcessRow p, "Pid") => p.Dto.Pid,
        (SysProcessRow p, "Cpu") => p.CpuSort,
        (SysProcessRow p, "Memory") => p.Dto.MemBytes,
        (SysProcessRow p, "User") => p.User,
        (SysProcessRow p, _) => p.Name,
        // ISO UTC sorts as text; the cursor (RecordId / journal order) breaks ties in the order the log wrote them.
        (SysEventRow e, "Level") => e.Level,
        (SysEventRow e, "Source") => e.Source,
        (SysEventRow e, "EventId") => int.TryParse(e.EventId, out var id) ? id : -1,
        (SysEventRow e, "Message") => e.Message,
        (SysEventRow e, _) => e.Dto.Time + "\u0001" + e.Dto.Cursor.PadLeft(20, '0'),
        _ => "",
    };

    private void BuildHeader()
    {
        _header.Children.Clear();
        for (var i = 0; i < _cols.Length; i++)
        {
            var c = _cols[i];
            var on = c.Key == _sort;
            var row = Ui.SortHeader(c.Header, on, _descending, out _);
            var b = new Button
            {
                Content = row, Style = Ui.Style("SubtleButtonStyle"), Padding = new Thickness(0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = c.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(b, Ui.SortName(c.Header, on, _descending));
            var key = c.Key;
            b.Click += (_, _) =>
            {
                // A new column starts in its natural order (times and numbers newest/biggest first); the same column flips.
                _descending = key == _sort ? !_descending : key is "Time" or "Cpu" or "Memory";
                _sort = key;
                BuildHeader();
                Show();
            };
            Grid.SetColumn(b, i);
            _header.Children.Add(b);
        }
    }

    /// <summary>Switch the header and the row template to another column set (the host's OS is known after the first fetch).</summary>
    private void UseColumns(Column[] cols)
    {
        if (ReferenceEquals(cols, _cols)) return;
        _cols = cols;
        if (!_cols.Any(c => c.Key == _sort)) (_sort, _descending) = ("Name", false);
        _header.ColumnDefinitions.Clear();
        foreach (var c in _cols) _header.ColumnDefinitions.Add(new ColumnDefinition { Width = c.Width });
        _list.ItemTemplate = Template();
        BuildHeader();
    }

    private Grid ColumnGrid()
    {
        var g = new Grid { ColumnSpacing = ColumnGap };
        foreach (var c in _cols) g.ColumnDefinitions.Add(new ColumnDefinition { Width = c.Width });
        return g;
    }

    /// <summary>The row template: the same column widths as the header, one cell per column.</summary>
    private DataTemplate Template()
    {
        static string W(GridLength w) => w.IsStar ? $"{w.Value}*" : $"{w.Value}";
        var defs = string.Concat(_cols.Select(c => $"<ColumnDefinition Width=\"{W(c.Width)}\"/>"));
        var cells = string.Concat(_cols.Select((c, i) => Cell(c, i)));
        return (DataTemplate)XamlReader.Load($$"""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid ColumnSpacing="{{ColumnGap}}" MinHeight="32" AutomationProperties.Name="{Binding AutomationName}">
                <Grid.ColumnDefinitions>{{defs}}</Grid.ColumnDefinitions>
                {{cells}}
              </Grid>
            </DataTemplate>
            """);
    }

    private static string Cell(Column c, int i)
    {
        var text = $"Text=\"{{Binding {c.Key}}}\" VerticalAlignment=\"Center\" TextTrimming=\"CharacterEllipsis\" TextWrapping=\"NoWrap\""
                   + (c.Mono ? $" FontFamily=\"{MonoFont}\"" : "") + (c.Right ? " TextAlignment=\"Right\"" : "");
        return c.Key switch
        {
            // A small coloured glyph (theme token) and the level's own word; a Grid (not a StackPanel) so the word trims with "…".
            "Level" => $$"""<Grid Grid.Column="{{i}}" ColumnSpacing="6" VerticalAlignment="Center"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><FontIcon Glyph="{Binding Glyph}" FontSize="12" Foreground="{Binding LevelBrush}"/><TextBlock Grid.Column="1" {{text}}/></Grid>""",
            // A small dot and the state in words.
            "Status" => $$"""<Grid Grid.Column="{{i}}" ColumnSpacing="8" VerticalAlignment="Center"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Ellipse Width="8" Height="8" Fill="{Binding StatusBrush}"/><TextBlock Grid.Column="1" {{text}}/></Grid>""",
            "DisplayName" or "User" or "Source" or "Message" or "Time" => $$"""<TextBlock Grid.Column="{{i}}" {{text}} Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>""",
            _ => $$"""<TextBlock Grid.Column="{{i}}" {{text}}/>""",
        };
    }

    /// <summary>Theme-token brushes set in code (header text, the detail divider), for the theme the page is drawn in.</summary>
    private void Repaint()
    {
        BuildHeader();
        if (_detail is not null) _detail.BorderBrush = Ui.Brush(Root, "CardStrokeColorDefaultBrush");
    }

    private Grid BuildDetail()
    {
        var g = new Grid { RowSpacing = 4, Padding = new Thickness(16, 8, 12, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) }) g.RowDefinitions.Add(new RowDefinition { Height = h });
        var scroll = new ScrollViewer { Content = _detailText, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(scroll, "Event message");
        AutomationProperties.SetAutomationId(_detailText, "SysViewDetail");
        Grid.SetRow(_detailMeta, 1);
        Grid.SetRow(scroll, 2);
        g.Children.Add(_detailTitle);
        g.Children.Add(_detailMeta);
        g.Children.Add(scroll);
        return g;
    }

    private void ShowDetail()
    {
        if (_detail is null) return;
        if (_list.SelectedItem is not SysEventRow e)
        {
            _detailTitle.Text = "";
            _detailMeta.Text = "";
            _detailText.Text = _shown.Count > 0 ? "Select an event to read its whole message." : "";
            return;
        }
        _detailTitle.Text = e.EventId.Length > 0 ? $"{e.Source} · ID {e.EventId}" : e.Source;
        _detailMeta.Text = $"{e.Level} · {e.Time} · {e.Dto.Time}";
        _detailText.Text = e.Dto.Message.Trim();
    }

    private void Add(FrameworkElement e, int row)
    {
        Grid.SetRow(e, row);
        Root.Children.Add(e);
    }

    private static GridLength Star(double n) => new(n, GridUnitType.Star);
    private static GridLength Px(double n) => new(n);
}
