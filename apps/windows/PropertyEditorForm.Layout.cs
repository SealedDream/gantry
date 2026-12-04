using System.Runtime.CompilerServices;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Bastion.Shell;

/// <summary>
/// The Properties sheet's layout (WIN-PROPS-REDESIGN, owner pick B 2026-11-28; Native Windows only, the Mac keeps its
/// editor): a header with the type icon, name and target, Find on the right; one tab per page with "More" listing every
/// page when the strip runs out of room; the page's fields in two columns, label left and control right, one column when
/// the sheet is narrow. Only the fields scroll: header, tabs, hint line and the dialog's command row stay put.
/// </summary>
internal sealed partial class PropertyEditorForm
{
    /// <summary>Label column width; long labels wrap under themselves.</summary>
    private const double LabelWidth = 160;

    /// <summary>The Reset dot's hit target (layout-fit minimum is 24) and the dot drawn in it.</summary>
    private const double DotTarget = 24;
    private const double DotSize = 8;

    /// <summary>Find box width in the header; it shrinks with the header in a narrow sheet.</summary>
    private const double SearchWidth = 260;

    /// <summary>One page: its rows (fields), or one whole element (plugin page, Icon and properties).</summary>
    private sealed class Section(string name, TextBlock header, Grid grid, FrameworkElement? whole)
    {
        public string Name { get; } = name;
        public TextBlock Header { get; } = header;
        public Grid Grid { get; } = grid;
        public FrameworkElement? Whole { get; } = whole;
        public List<FrameworkElement> Rows { get; } = new();
        public void Add(FrameworkElement row) { Rows.Add(row); Grid.Children.Add(row); }
    }

    private readonly List<Section> _sections = new();
    private readonly StackPanel _sectionsPanel = new() { Spacing = 8 };
    private readonly ListView _tabs = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly DropDownButton _more = new() { Content = "More", Visibility = Visibility.Collapsed };
    private readonly TextBlock _noMatch = Ui.Text("No setting matches.", "BodySecondaryTextStyle");
    private int _columns = 1;

    /// <summary>A theme brush set when <paramref name="element"/> is in the tree and again when its theme changes.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Themed(FrameworkElement element, string key, Action<Brush> set)
    {
        element.Loaded += (_, _) => set(Ui.Brush(element, key));
        element.ActualThemeChanged += (_, _) => set(Ui.Brush(element, key));
    }

    private string? CurrentPage => _tabs.SelectedIndex is >= 0 and var i && i < _sections.Count ? _sections[i].Name : null;

    private Section AddSection(string name, FrameworkElement? whole = null, bool first = false)
    {
        var header = Ui.Text(name, "SectionHeaderTextStyle");
        AutomationProperties.SetHeadingLevel(header, AutomationHeadingLevel.Level2);
        header.Margin = new Thickness(0, 8, 0, 0);
        var grid = new Grid { ColumnSpacing = Ui.Double("Space32") };
        var section = new Section(name, header, grid, whole);
        if (whole is not null) grid.Children.Add(whole);
        if (first) _sections.Insert(0, section); else _sections.Add(section);
        return section;
    }

    /// <summary>
    /// One field: the label (and, while inherited, where the value comes from) on the left, the control and anything that
    /// belongs under it on the right, the Reset dot at the end. The long help is the label's and the control's tooltip.
    /// </summary>
    private static Grid FieldRow(string label, string? source, string help, Control control, IEnumerable<FrameworkElement> below, FrameworkElement? dot)
    {
        var row = new Grid { ColumnSpacing = Ui.Double("Space12"), Padding = new Thickness(0, 6, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(DotTarget) });

        var name = Ui.Text(label, "BodyTextStyle");
        name.TextWrapping = TextWrapping.Wrap;
        // The control carries the label as its accessible name; a second element with the same name made screen readers
        // read it twice and UI Automation find the 160 px label instead of the field (fonts-page, 1.1 regression).
        AutomationProperties.SetAccessibilityView(name, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name } };
        if (source is not null) labels.Children.Add(Ui.Text(source, "CaptionSecondaryTextStyle"));
        if (help.Length > 0)
        {
            ToolTipService.SetToolTip(labels, help);
            ToolTipService.SetToolTip(control, help);
        }

        control.HorizontalAlignment = control is ToggleSwitch ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        control.VerticalAlignment = VerticalAlignment.Center;
        var right = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { control } };
        foreach (var e in below) right.Children.Add(e);
        Grid.SetColumn(right, 1);
        row.Children.Add(labels);
        row.Children.Add(right);
        if (dot is not null)
        {
            Grid.SetColumn(dot, 2);
            row.Children.Add(dot);
            // The same Reset from the row's context menu, offered only while the dot is (the value is set here).
            var reset = new MenuFlyoutItem { Text = "Reset to inherited" };
            reset.Click += (_, _) => Invoke(dot);
            var menu = new MenuFlyout { Items = { reset } };
            menu.Opening += (_, _) => reset.IsEnabled = dot.Visibility == Visibility.Visible;
            row.ContextFlyout = menu;
        }
        return row;
    }

    /// <summary>Press the Reset dot from code (context menu), through its automation peer as a click would.</summary>
    private static void Invoke(FrameworkElement dot)
    {
        if (dot is ButtonBase b && Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(b)
            ?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) is Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke)
            invoke.Invoke();
    }

    /// <summary>Type icon, name, "SSH · admin@web-01:22 · Production / Web", and Find.</summary>
    private Grid Header(EditorTarget target, IReadOnlyDictionary<string, PropertyValueDto> byKey, string? location, string? typeLabel)
    {
        string? Value(string key) => byKey.TryGetValue(key, out var v) ? v.Own ?? v.Effective : null;
        var (icon, title, parts) = target switch
        {
            EditorTarget.Connection c => (c.Protocol, c.Name, new[] { typeLabel ?? c.Protocol.ToUpperInvariant(), Endpoint(Value("username"), Value("host"), Value("port")), location }),
            EditorTarget.Folder f => ("folder", f.Name, new[] { "Folder default settings", location }),
            EditorTarget.Type t => (t.Protocol, $"{t.Label} defaults", new[] { "Default settings for a connection type" }),
            _ => ("folder", "Properties", Array.Empty<string?>()),
        };
        var grid = new Grid { ColumnSpacing = Ui.Double("Space12"), Padding = new Thickness(Ui.Double("SheetInset"), 20, Ui.Double("SheetInset"), 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });

        var art = new ConnectionIcon { IconId = icon, Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(art, AccessibilityView.Raw);
        var name = Ui.Text(title, "TitleTextStyle");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetHeadingLevel(name, AutomationHeadingLevel.Level1);
        var sub = Ui.Text(string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p))), "CaptionSecondaryTextStyle");
        sub.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(sub, sub.Text);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, sub } };
        Grid.SetColumn(text, 1);

        _search.VerticalAlignment = VerticalAlignment.Center;
        _search.Width = SearchWidth;
        Grid.SetColumn(_search, 2);
        grid.Children.Add(art);
        grid.Children.Add(text);
        grid.Children.Add(_search);
        // A narrow sheet: Find gives up width before the name does, never below a usable box.
        grid.SizeChanged += (_, e) => _search.Width = Math.Clamp(e.NewSize.Width * 0.32, 160, SearchWidth);
        return grid;
    }

    /// <summary>"admin@web-01.example.com:22", or what of it is known.</summary>
    internal static string? Endpoint(string? user, string? host, string? port)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var at = string.IsNullOrWhiteSpace(user) ? "" : user.Trim() + "@";
        var colon = string.IsNullOrWhiteSpace(port) ? "" : ":" + port.Trim();
        return at + host.Trim() + colon;
    }

    private Grid BuildSheet(Grid header, string hint)
    {
        BuildTabs();
        BuildMore();
        var tabRow = BuildTabRow();
        var scroll = BuildContent();
        var hintRow = BuildHint(hint);
        var sheet = BuildFrame(header, tabRow, scroll, hintRow);
        AddFind(sheet);
        WatchColumns(sheet);
        return sheet;
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // AOT stack traces name the step (q-propsredesign cast hunt)
    private void BuildTabs()
    {
        // Tabs: a horizontal list named "Setting pages", each tab a ListItem named after its page (keyboard: arrows move,
        // Tab leaves the strip; UIA tests select pages as before). The selected tab is underlined, not filled.
        // As<T> asks the native object (QueryInterface): in the AOT build a C# cast of this resource fails because the
        // projection hands back the base FrameworkTemplate wrapper (InvalidCastException, q-propsredesign).
        _tabs.ItemsPanel = WinRT.CastExtensions.As<ItemsPanelTemplate>(Application.Current.Resources["HorizontalItemsPanel"]);
        ScrollViewer.SetHorizontalScrollMode(_tabs, ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_tabs, ScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollMode(_tabs, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_tabs, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_tabs, "Setting pages");
        foreach (var s in _sections) _tabs.Items.Add(Tab(s.Name));
        _tabs.SelectionChanged += (_, _) =>
        {
            foreach (ListViewItem item in _tabs.Items) Underline(item);
            if (_search.Text.Length > 0) _search.Text = ""; // picking a tab ends Find (Filter runs from the text change)
            else Filter();
            if (_tabs.SelectedItem is { } sel) _tabs.ScrollIntoView(sel);
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // AOT stack traces name the step (q-propsredesign cast hunt)
    private void BuildMore()
    {
        // More: every page by name, so a page past the strip's edge is one click away and plainly listed.
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        for (var i = 0; i < _sections.Count; i++)
        {
            var index = i;
            var item = new MenuFlyoutItem { Text = _sections[i].Name };
            item.Click += (_, _) => SelectPage(index);
            menu.Items.Add(item);
        }
        _more.Flyout = menu;
        AutomationProperties.SetName(_more, "More pages");
        ToolTipService.SetToolTip(_more, "Every page");
        _tabs.SizeChanged += (_, _) => UpdateMore();
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // AOT stack traces name the step (q-propsredesign cast hunt)
    private Grid BuildTabRow()
    {
        var tabRow = new Grid { Padding = new Thickness(Ui.Double("SheetInset"), 0, Ui.Double("SheetInset"), 0), ColumnSpacing = Ui.Double("Space8"), BorderThickness = new Thickness(0, 0, 0, 1) };
        Themed(tabRow, "DividerBrush", b => tabRow.BorderBrush = b);
        tabRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tabRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _more.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_more, 1);
        tabRow.Children.Add(_tabs);
        tabRow.Children.Add(_more);
        return tabRow;
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // AOT stack traces name the step (q-propsredesign cast hunt)
    private ScrollViewer BuildContent()
    {
        foreach (var s in _sections) { _sectionsPanel.Children.Add(s.Header); _sectionsPanel.Children.Add(s.Grid); }
        _noMatch.Visibility = Visibility.Collapsed;
        _sectionsPanel.Children.Add(_noMatch);
        var scroll = new ScrollViewer
        {
            Content = _sectionsPanel, Padding = new Thickness(Ui.Double("SheetInset"), 8, Ui.Double("SheetInset"), 16),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled,
        };
        return scroll;
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // AOT stack traces name the step (q-propsredesign cast hunt)
    private Border BuildHint(string hint)
    {
        var hintText = Ui.Text(hint, "CaptionSecondaryTextStyle");
        hintText.TextWrapping = TextWrapping.Wrap;
        var hintRow = new Border { Child = hintText, Padding = new Thickness(Ui.Double("SheetInset"), 8, Ui.Double("SheetInset"), 8), BorderThickness = new Thickness(0, 1, 0, 0) };
        Themed(hintRow, "DividerBrush", b => hintRow.BorderBrush = b);
        return hintRow;
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // AOT stack traces name the step (q-propsredesign cast hunt)
    private static Grid BuildFrame(Grid header, Grid tabRow, ScrollViewer scroll, Border hintRow)
    {
        var sheet = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            sheet.RowDefinitions.Add(new RowDefinition { Height = h });
        Grid.SetRow(tabRow, 1); Grid.SetRow(scroll, 2); Grid.SetRow(hintRow, 3);
        sheet.Children.Add(header); sheet.Children.Add(tabRow); sheet.Children.Add(scroll); sheet.Children.Add(hintRow);
        return sheet;
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // AOT stack traces name the step (q-propsredesign cast hunt)
    private void AddFind(Grid sheet)
    {
        // Ctrl+F reaches Find from anywhere in the sheet; Find searches every page.
        var find = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
        find.Invoked += (_, e) => { _search.Focus(FocusState.Keyboard); _search.SelectAll(); e.Handled = true; };
        sheet.KeyboardAccelerators.Add(find);
        sheet.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // AOT stack traces name the step (q-propsredesign cast hunt)
    private void WatchColumns(Grid sheet)
    {
        // Two columns when there is room, one when the sheet is narrow (window, zoom or display scale).
        sheet.SizeChanged += (_, e) =>
        {
            var columns = PropertySheetSize.Columns(e.NewSize.Width);
            if (columns == _columns) return;
            _columns = columns;
            Relayout();
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ListViewItem Tab(string name)
    {
        var text = Ui.Text(name, "BodyTextStyle");
        var bar = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Height = 3, RadiusX = 1.5, RadiusY = 1.5,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed,
        };
        Themed(bar, "AccentBrush", b => bar.Fill = b);
        var content = new Grid { Padding = new Thickness(0, 10, 0, 10), Children = { text, bar } };
        bar.Margin = new Thickness(0, 0, 0, -10);
        var item = new ListViewItem { Content = content, MinWidth = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0) };
        // No filled background or side pill on the selected tab: the underline marks it (restrained, like Settings).
        // Set as the item's own resources, so they hold before its template applies: the app-wide selection tint
        // (Accent.xaml SelectionFillBrush) is for rows, not tabs, and the Loaded hook below did not always reach the presenter.
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var key in new[] { "ListViewItemBackgroundSelected", "ListViewItemBackgroundSelectedPointerOver", "ListViewItemBackgroundSelectedPressed", "ListViewItemSelectionIndicatorBrush", "ListViewItemSelectionIndicatorPointerOverBrush", "ListViewItemSelectionIndicatorPressedBrush" })
            item.Resources[key] = clear;
        AutomationProperties.SetName(item, name);
        item.Loaded += (_, _) =>
        {
            if (VisualTreeHelper.GetChildrenCount(item) > 0 && VisualTreeHelper.GetChild(item, 0) is ListViewItemPresenter p)
            {
                p.SelectionIndicatorVisualEnabled = false;
                p.SelectedBackground = p.SelectedPointerOverBackground = p.SelectedPressedBackground = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
            Underline(item);
            UpdateMore();
        };
        return item;
    }

    private static void Underline(ListViewItem item)
    {
        if (item.Content is not Grid { Children: [TextBlock text, FrameworkElement bar] }) return;
        bar.Visibility = item.IsSelected ? Visibility.Visible : Visibility.Collapsed;
        text.FontWeight = item.IsSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    }

    /// <summary>More shows only when some tab is past the strip's edge.</summary>
    private void UpdateMore()
    {
        var total = _tabs.Items.OfType<ListViewItem>().Sum(i => i.ActualWidth);
        _more.Visibility = total > _tabs.ActualWidth + 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectPage(int index)
    {
        if (index < 0 || index >= _sections.Count) return;
        if (_tabs.SelectedIndex == index) { _search.Text = ""; Filter(); return; }
        _tabs.SelectedIndex = index;
    }

    private void SelectPage(string page) => SelectPage(_sections.FindIndex(s => s.Name == page));

    /// <summary>With Find text, every matching setting from all pages, under its page's name; otherwise the selected tab.</summary>
    private void Filter()
    {
        var query = _search.Text.Trim();
        var searching = query.Length > 0;
        var page = CurrentPage;
        var shown = 0;
        foreach (var f in _fields)
        {
            var visible = searching
                ? f.Def.Label.Contains(query, StringComparison.OrdinalIgnoreCase) || f.Def.Help.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || f.Def.Key.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || PageOf(f.Def).Contains(query, StringComparison.OrdinalIgnoreCase)
                : PageOf(f.Def) == page;
            f.Row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible) shown++;
        }
        foreach (var s in _sections.Where(s => s.Whole is not null))
        {
            var words = s.Whole == _plugin?.Body ? "certificate tls test " + s.Name : "icon custom properties " + s.Name;
            var visible = searching ? words.Contains(query, StringComparison.OrdinalIgnoreCase) : s.Name == page;
            s.Whole!.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible) shown++;
        }
        _tabs.Opacity = searching ? 0.5 : 1;
        _noMatch.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var s in _sections)
        {
            var any = s.Whole is { Visibility: Visibility.Visible } || s.Rows.Any(r => r.Visibility == Visibility.Visible);
            s.Grid.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            s.Header.Visibility = any && searching ? Visibility.Visible : Visibility.Collapsed; // the tab names the page otherwise
        }
        Relayout();
    }

    /// <summary>Flow each page's visible rows into one or two columns: the first half left, the rest right.</summary>
    private void Relayout()
    {
        foreach (var s in _sections)
        {
            var g = s.Grid;
            g.ColumnDefinitions.Clear();
            for (var c = 0; c < _columns; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (s.Whole is not null) { Grid.SetColumnSpan(s.Whole, _columns); continue; }
            var visible = s.Rows.Where(r => r.Visibility == Visibility.Visible).ToList();
            var perColumn = (visible.Count + _columns - 1) / Math.Max(1, _columns);
            g.RowDefinitions.Clear();
            for (var r = 0; r < Math.Max(1, perColumn); r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < visible.Count; i++)
            {
                Grid.SetColumn(visible[i], perColumn == 0 ? 0 : i / perColumn);
                Grid.SetRow(visible[i], perColumn == 0 ? 0 : i % perColumn);
            }
        }
    }
}
