using System.Collections.ObjectModel;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Bastion.Shell;

// LOG-NATIVE-01 item 5 (Windows): Application › Audit log. A read-only table of the security audit log, newest first,
// in pages of 500, with the hash chain's state on top: "Log intact" or "Changed at record N". Nothing here writes to or
// deletes from the log (core audit_view, C ABI 123). A virtualised ListView, no animated templates.
public sealed partial class MainWindow
{
    /// <summary>One row; plain properties for the template's bindings.</summary>
    [WinRT.GeneratedBindableCustomProperty] // AOT: {Binding} in XamlReader templates reads properties through this, not reflection
    public sealed partial class AuditRow(AuditRecordDto r)
    {
        public string Time { get; } = AuditFormat.Time(r.TsUnixMs);
        public string Category { get; } = AuditFormat.Category(r.Category);
        public string Action { get; } = r.Action;
        public string Target { get; } = r.Target ?? "";
        public string Outcome { get; } = AuditFormat.Outcome(r.Outcome);
        public string Details { get; } = AuditFormat.Details(r.Details);
        // A failed outcome reads in the error tint with an error icon; every other outcome stays plain text.
        private bool IsFailure { get; } = string.Equals(r.Outcome, "failure", StringComparison.OrdinalIgnoreCase);
        public Visibility PlainOutcome => IsFailure ? Visibility.Collapsed : Visibility.Visible;
        public Visibility FailedOutcome => IsFailure ? Visibility.Visible : Visibility.Collapsed;
        public string Name => $"{Time}, {Category}, {Action}, {Target}, {Outcome}, {Details}";
    }

    private readonly List<AuditRecordDto> _auditLoaded = [];
    private readonly ObservableCollection<AuditRow> _auditShown = [];
    private int _auditTotal, _auditRead; // _auditRead: lines read so far (a damaged line is read but not shown)
    private string _auditText = "";
    private TextBlock? _auditStatus, _auditCount;
    private Button? _auditMoreButton;
    private string _auditSort = "Time";
    private bool _auditDescending = true;
    // The sort buttons' padding: no left inset, so each caption starts where its cells do (AuditHeaderMargin).
    private static readonly Thickness AuditHeaderPadding = new(0, 2, 4, 2);

    internal void OpenAuditLog()
    {
        _pageKind = "audit";
        _auditLoaded.Clear();
        _auditShown.Clear();
        _auditTotal = _auditRead = 0;
        ShowAuditLogPage();
        _ = LoadAuditAsync(verify: true);
    }

    private Ellipse? _auditDot;
    private TextBlock? _auditDetailTitle, _auditDetailText;
    private Grid? _auditDetail;
    private FrameworkElement? _auditEmpty;
    private TextBlock? _auditEmptyTitle, _auditEmptyLine;
    // The ListViewItem's own content padding, so header captions sit over their cells (as the system views, UI-7).
    private static readonly Thickness AuditHeaderMargin = new(16, 0, 12, 0);

    /// <summary>U35: a full-width table (the page fills the window), Filter and the chain check on one row (the check as a
    /// small status chip), header captions over their cells, and the selected record in full in a pane under the table.</summary>
    private void ShowAuditLogPage()
    {
        if (_pageKind != "audit") return;
        var content = new Grid { RowSpacing = Ui.Double("Space8") };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            content.RowDefinitions.Add(new RowDefinition { Height = h });

        var search = Ui.QuietField(new TextBox { PlaceholderText = "Filter", Text = _auditText, Width = 260, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetName(search, "Filter by action, target, category or details");
        ToolTipService.SetToolTip(search, "Action, target, category or details");
        search.TextChanged += (_, _) => { _auditText = search.Text.Trim(); ShowAuditRows(); };

        _auditStatus = Ui.Text("Checking…", "CaptionTextStyle");
        _auditStatus.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(_auditStatus, "Log status");
        _auditDot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Fill = Ui.Brush(content, "TextTertiaryBrush") };
        var chip = new Border
        {
            Padding = new Thickness(10, 4, 10, 4), CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"], VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _auditDot, _auditStatus } },
        };
        ToolTipService.SetToolTip(chip, "Each record holds a hash of the one before it, so an edit, a deletion or a reorder shows here. A local administrator can still rewrite the whole file.");
        var bar = new Grid { ColumnSpacing = Ui.Double("Space8") };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(search);
        Grid.SetColumn(chip, 2);
        bar.Children.Add(chip);
        content.Children.Add(bar);

        var header = AuditColumns();
        header.Margin = AuditHeaderMargin;
        // V13 layout audit (b): the same sortable header as Activity (Ui.SortHeader); Time, newest first, by default.
        var col = 0;
        var sorts = new List<(string Key, Button Button)>();
        void PaintSorts() { foreach (var (key, b) in sorts) b.Content = Ui.SortHeader(key, key == _auditSort, _auditDescending, out _); }
        foreach (var name in new[] { "Time", "Category", "Action", "Target", "Outcome", "Details" })
        {
            var b = new Button
            {
                Style = Ui.Style("SubtleButtonStyle"), Padding = AuditHeaderPadding, MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(b, "Sort by " + name);
            var key = name;
            b.Click += (_, _) =>
            {
                _auditDescending = _auditSort == key ? !_auditDescending : key == "Time";
                _auditSort = key;
                PaintSorts();
                ShowAuditRows();
            };
            sorts.Add((name, b));
            Grid.SetColumn(b, col++);
            header.Children.Add(b);
        }
        PaintSorts();
        Grid.SetRow(header, 1);
        content.Children.Add(header);

        var list = new ListView { ItemsSource = _auditShown, SelectionMode = ListViewSelectionMode.Single, ItemTemplate = AuditTemplate.Value, ItemContainerStyle = Ui.TableRowStyle() };
        AutomationProperties.SetName(list, "Audit records");
        list.SelectionChanged += (_, _) => ShowAuditDetail(list.SelectedItem as AuditRow);
        Grid.SetRow(list, 2);
        content.Children.Add(list);
        // An empty table says so in its body, centred (not a blank area beside the chip); hidden until a load has finished.
        var empty = SheetEmptyState("GlyphHistory", "No audit records yet", "Vault unlocks, credential use and host key changes appear here.");
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        empty.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(empty, "AuditEmpty");
        _auditEmpty = empty;
        var texts = empty.Children.OfType<TextBlock>().ToList();
        _auditEmptyTitle = texts.ElementAtOrDefault(0);
        _auditEmptyLine = texts.ElementAtOrDefault(1);
        Grid.SetRow(empty, 2);
        content.Children.Add(empty);

        _auditDetailTitle = Ui.Text("", "BodyStrongTextStyle");
        _auditDetailText = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        AutomationProperties.SetAutomationId(_auditDetailText, "AuditDetail");
        // The pane, not its row, is 120 px: a fixed row stayed empty while the pane was collapsed (no record selected), so the
        // list ended 259 px above the bottom (layout-fit DEAD-SPACE, 150 %, 1280 px).
        var detail = new Grid { Height = 120, RowSpacing = 4, Padding = new Thickness(16, 8, 12, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        detail.Children.Add(_auditDetailTitle);
        var detailScroll = new ScrollViewer { Content = _auditDetailText, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(detailScroll, "Record details");
        Grid.SetRow(detailScroll, 1);
        detail.Children.Add(detailScroll);
        void PaintDetail() => detail.BorderBrush = Ui.Brush(content, "DividerStrokeColorDefaultBrush");
        content.Loaded += (_, _) => { PaintDetail(); PaintAuditDot(); };
        content.ActualThemeChanged += (_, _) => { PaintDetail(); PaintAuditDot(); };
        Grid.SetRow(detail, 3);
        content.Children.Add(detail);
        _auditDetail = detail;
        ShowAuditDetail(null);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8") };
        _auditCount = Ui.Text("", "CaptionSecondaryTextStyle");
        _auditCount.VerticalAlignment = VerticalAlignment.Center;
        _auditMoreButton = new Button { Content = "Show more", Style = Ui.Style("SubtleButtonStyle"), Visibility = Visibility.Collapsed };
        _auditMoreButton.Click += (_, _) => _ = LoadAuditAsync(verify: false);
        footer.Children.Add(_auditCount);
        footer.Children.Add(_auditMoreButton);
        Grid.SetRow(footer, 4);
        content.Children.Add(footer);

        AddPageNote(content, "Security record: vault unlocks, credential use, host keys, exports. Append-only.", "Session activity", OpenActivity);
        ShowPage(null, "Audit log", content, fill: true);
    }

    /// <summary>The chain check's dot: intact green, changed red, no records or checking neutral (theme tokens).</summary>
    private void PaintAuditDot()
    {
        if (_auditDot is not { } dot || _auditStatus is not { } st) return;
        var key = st.Text == "Log intact" ? "StatusConnectedBrush" : st.Text.StartsWith("Changed", StringComparison.Ordinal) || st.Text.StartsWith("Could not", StringComparison.Ordinal) ? "StatusFailedBrush" : "TextTertiaryBrush";
        dot.Fill = Ui.Brush(dot, key);
    }

    private void ShowAuditDetail(AuditRow? r)
    {
        if (_auditDetailTitle is null || _auditDetailText is null) return;
        // The detail pane shows only for a selected record (no empty pane under the table).
        if (_auditDetail is { } pane) pane.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        if (r is null)
        {
            _auditDetailTitle.Text = "";
            _auditDetailText.Text = "";
            return;
        }
        _auditDetailTitle.Text = $"{r.Action}{(r.Target.Length > 0 ? " · " + r.Target : "")}";
        _auditDetailText.Text = $"{r.Time} · {r.Category} · {r.Outcome}\n{r.Details}";
    }

    private static Grid AuditColumns()
    {
        var g = new Grid { ColumnSpacing = 12 };
        foreach (var w in new[] { new GridLength(150), new GridLength(140), new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star), new GridLength(80), new GridLength(2, GridUnitType.Star) })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return g;
    }

    private static readonly Lazy<DataTemplate> AuditTemplate = new(() => (DataTemplate)XamlReader.Load(
        """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <Grid ColumnSpacing="12" MinHeight="32" AutomationProperties.Name="{Binding Name}">
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width="150"/><ColumnDefinition Width="140"/><ColumnDefinition Width="*"/>
              <ColumnDefinition Width="*"/><ColumnDefinition Width="80"/><ColumnDefinition Width="2*"/>
            </Grid.ColumnDefinitions>
            <TextBlock Grid.Column="0" Text="{Binding Time}" VerticalAlignment="Center" Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
            <TextBlock Grid.Column="1" Text="{Binding Category}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="2" Text="{Binding Action}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="3" Text="{Binding Target}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="4" Text="{Binding Outcome}" VerticalAlignment="Center" Visibility="{Binding PlainOutcome}"/>
            <StackPanel Grid.Column="4" Orientation="Horizontal" Spacing="4" VerticalAlignment="Center" Visibility="{Binding FailedOutcome}">
              <FontIcon Glyph="&#xEA39;" FontSize="12" Foreground="{ThemeResource SystemFillColorCriticalBrush}" AutomationProperties.AccessibilityView="Raw"/>
              <TextBlock Text="{Binding Outcome}" Foreground="{ThemeResource SystemFillColorCriticalBrush}" TextTrimming="CharacterEllipsis"/>
            </StackPanel>
            <TextBlock Grid.Column="5" Text="{Binding Details}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"
                       ToolTipService.ToolTip="{Binding Details}" Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
          </Grid>
        </DataTemplate>
        """));

    /// <summary>The next page (and, when opening, the chain check), off the UI thread.</summary>
    private async Task LoadAuditAsync(bool verify)
    {
        var dir = SessionDataDir;
        var offset = _auditRead;
        try
        {
            var (page, check) = await Task.Run(() => (AuditClient.Read(dir, offset), verify ? AuditClient.Verify(dir) : null));
            if (_pageKind != "audit" || offset != _auditRead) return;
            if (check is not null && _auditStatus is { } st) st.Text = AuditFormat.Status(check);
            PaintAuditDot();
            _auditTotal = page.Total;
            _auditLoaded.AddRange(page.Records);
            _auditRead = Math.Min(page.Total, offset + AuditClient.PageSize);
            ShowAuditRows();
        }
        catch (BastionException ex)
        {
            if (_auditStatus is { } s) s.Text = "Could not read the audit log: " + ex.Message;
            PaintAuditDot();
        }
    }

    private void ShowAuditRows()
    {
        _auditShown.Clear();
        foreach (var r in SortedAudit()) _auditShown.Add(new AuditRow(r));
        if (_auditCount is { } c) c.Text = $"{Plural(_auditShown.Count, "record")} of {_auditTotal}";
        if (_auditMoreButton is { } more) more.Visibility = _auditRead < _auditTotal ? Visibility.Visible : Visibility.Collapsed;
        if (_auditEmpty is { } empty)
        {
            var filtered = _auditText.Length > 0 && _auditLoaded.Count > 0;
            if (_auditEmptyTitle is { } t) t.Text = filtered ? "No matching records" : "No audit records yet";
            if (_auditEmptyLine is { } l) l.Text = filtered ? "Clear the filter to see every record." : "Vault unlocks, credential use and host key changes appear here.";
            empty.Visibility = _auditShown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>The loaded records that match the filter, in the chosen column order (the core reads newest first).</summary>
    private IEnumerable<AuditRecordDto> SortedAudit()
    {
        var rows = _auditLoaded.Where(r => AuditFormat.Matches(r, _auditText));
        Func<AuditRecordDto, string> key = _auditSort switch
        {
            "Category" => r => AuditFormat.Category(r.Category),
            "Action" => r => r.Action,
            "Target" => r => r.Target ?? "",
            "Outcome" => r => AuditFormat.Outcome(r.Outcome),
            "Details" => r => AuditFormat.Details(r.Details),
            _ => r => "",
        };
        if (_auditSort == "Time") return _auditDescending ? rows.OrderByDescending(r => r.TsUnixMs) : rows.OrderBy(r => r.TsUnixMs);
        return _auditDescending ? rows.OrderByDescending(key, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(key, StringComparer.CurrentCultureIgnoreCase);
    }

    // ---- Snapshot hooks ----

    internal string AuditStatusForSnapshot() => _auditStatus?.Text ?? "";
}
