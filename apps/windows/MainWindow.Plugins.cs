using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

// PLUG-06b (Native Windows): Application › Plugins, the same page as Native Mac (PLUG-06a part 1). Three views:
// Installed (name, version, badge, what the policy decides, Open, Remove), Catalogue (the signed offers: name,
// description, version, Install) and Updates (the update plan). V13-PLUGINS-PAGE: names in place of ids (the id is the
// tooltip), the catalogue as a list, and the outcome of an action in an InfoBar under the view tabs, not the footer. Install from File: a file has no signed record, so it is Unverified; refused at once when the
// policy forbids it, otherwise one confirm per install. All trust decisions are the core's (C ABI 120 and the PLUG-02c
// broker). Core calls run off the UI thread. Running plugins is PLUG-06b part 2.
public sealed partial class MainWindow
{
    public sealed class PluginRow(InstalledPluginDto p, string? block)
    {
        public InstalledPluginDto Plugin { get; } = p;
        public string Id { get; } = p.Id;
        public string Title { get; } = p.Title;
        public string Version { get; } = p.Version;
        public string Badge { get; } = PluginsText.Badge(p.Tier);
        public string Status { get; } = block ?? "Allowed";
        public string Name => $"{Title}, {Version}, {Badge}, {Status}";
    }

    public sealed class PluginUpdateRow(PluginUpdateDto u)
    {
        public string Id { get; } = u.Id;
        public string From { get; } = u.From;
        public string To { get; } = u.To;
        public string Note { get; } = PluginsText.UpdateNote(u);
        public string Name => $"{Id}, {From} to {To}{(Note.Length > 0 ? ", " + Note : "")}";
    }

    private static readonly string[] PluginViews = ["Installed", "Catalogue", "Updates"];
    // V13 Plugins pass: the actions column has a fixed width. As Auto it was sized separately in the header (empty) and in
    // each row (Open + Remove), so the star columns differed and every heading sat ~57 px right of its values.
    // The actions column sizes to its buttons (Auto), so it cannot clip at 125/150 %. Every row has the same buttons and the
    // header holds an invisible copy of them, so the Auto column is the same width in the header and in every row.
    private static readonly GridLength[] InstalledWidths = [new(2, GridUnitType.Star), new(90), new(100), new(1.5, GridUnitType.Star), GridLength.Auto];
    private static readonly GridLength[] CatalogueWidths = [new(1.5, GridUnitType.Star), new(3, GridUnitType.Star), new(90), new(100), new(100)];
    private static readonly GridLength[] UpdateWidths = [new(2, GridUnitType.Star), new(90), new(90), new(1.5, GridUnitType.Star)];

    private string _pluginView = "Installed";
    private readonly List<PluginRow> _pluginRows = [];
    private readonly List<PluginUpdateRow> _pluginUpdates = [];
    private readonly List<CatalogueEntryDto> _pluginCatalogue = [];
    private bool _pluginMessageIsError;
    private PluginPolicyDto? _pluginPolicy;
    private string? _pluginRefresh, _pluginMessage;
    private bool _pluginBusy;

    internal void OpenPlugins()
    {
        _pageKind = "plugins";
        _pluginView = "Installed";
        SetPluginMessage(null);
        ShowPluginsPage();
        _ = ReloadPluginsAsync();
    }

    /// <summary>Settings › Plugins shows the manager inline, as the Mac (PluginsView in SettingsView, parity row 64).</summary>
    private bool PluginsInSettings => _pageKind != "plugins" && SettingsOpen && _settingsCategory == PluginsCategory && _settingsQuery.Length == 0;

    private void ShowPluginsPage()
    {
        // U36: the manager fills the page (the table takes the free height), as the other table pages.
        if (_pageKind == "plugins") ShowPage(null, "Plugins", PluginsContent(), fill: true);
        else if (PluginsInSettings) ShowSettingsPage();
    }

    /// <summary>The manager: Installed / Catalogue / Updates, the policy banner, the list and the footer.</summary>
    private Grid PluginsContent()
    {
        var content = new Grid { RowSpacing = Ui.Double("Space8") };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            content.RowDefinitions.Add(new RowDefinition { Height = h });

        // U36: the actions sit beside the view tabs (as the Mac's footer actions sit with the list), not under the table.
        var head = new Grid { ColumnSpacing = Ui.Double("Space8") };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(PluginViewBar());
        var actions = PluginActions();
        actions.VerticalAlignment = VerticalAlignment.Center;
        AddCell(head, actions, 1);
        content.Children.Add(head);

        // Policy banner and the last action's outcome sit between the tabs and the list they are about.
        var notes = new StackPanel { Spacing = Ui.Double("Space8") };
        if (_pluginPolicy is { } pol && PluginsText.PolicyBanner(pol) is { } banner)
        {
            var b = Ui.Text(banner, "BodyStrongTextStyle");
            b.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(b, banner);
            AutomationProperties.SetName(b, "Plugin policy");
            notes.Children.Add(b);
        }
        if (PluginMessageBar() is { } bar) notes.Children.Add(bar);
        Grid.SetRow(notes, 1);
        content.Children.Add(notes);

        FrameworkElement body = _pluginView switch
        {
            "Catalogue" => PluginCatalogueView(),
            "Updates" => PluginUpdatesView(),
            _ => PluginInstalledView(),
        };
        Grid.SetRow(body, 2);
        content.Children.Add(body);
        return content;
    }

    private SelectorBar PluginViewBar()
    {
        var bar = new SelectorBar();
        AutomationProperties.SetName(bar, "Plugin views");
        foreach (var v in PluginViews)
        {
            var item = new SelectorBarItem { Text = v, IsSelected = v == _pluginView };
            AutomationProperties.SetName(item, v);
            bar.Items.Add(item);
        }
        bar.SelectionChanged += (s, _) =>
        {
            if (s.SelectedItem?.Text is not { } v || v == _pluginView) return;
            _pluginView = v;
            ShowPluginsPage();
        };
        return bar;
    }

    private static Grid PluginColumns(GridLength[] widths)
    {
        var g = new Grid { ColumnSpacing = 8 };
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return g;
    }

    private static void AddCell(Grid g, FrameworkElement e, int col)
    {
        Grid.SetColumn(e, col);
        g.Children.Add(e);
    }

    private static TextBlock Cell(string text)
    {
        var t = Ui.Text(text, "BodyTextStyle");
        t.VerticalAlignment = VerticalAlignment.Center;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        if (text.Length > 0) ToolTipService.SetToolTip(t, text);
        return t;
    }

    /// <summary>A header row and a scrolling list below it; <paramref name="empty"/> shows when there are no rows.</summary>
    /// <summary>A header row and a scrolling list below it; with no rows, <paramref name="empty"/> (an empty state) in
    /// place of both (U36: was a header over a one-cell "No plugins installed" row).</summary>
    private static Grid PluginTable(GridLength[] widths, string[] names, string listName, FrameworkElement empty, IEnumerable<Grid> rows, FrameworkElement? lastHeaderCell = null)
    {
        var panel = new Grid { RowSpacing = 4 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var list = new StackPanel { Spacing = 2 };
        foreach (var r in rows) list.Children.Add(r);
        if (list.Children.Count == 0)
        {
            // The empty state sits in the named list, so the view keeps its name (plug06b finds "Installed plugins").
            empty.VerticalAlignment = VerticalAlignment.Center;
            var none = new ScrollViewer { Content = empty, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(none, listName);
            Grid.SetRowSpan(none, 2);
            panel.Children.Add(none);
            return panel;
        }
        var header = PluginColumns(widths);
        for (var i = 0; i < names.Length; i++) AddCell(header, Ui.Text(names[i], "TableHeaderTextStyle"), i);
        if (lastHeaderCell is not null)
        {
            lastHeaderCell.Opacity = 0;
            lastHeaderCell.IsHitTestVisible = false;
            AutomationProperties.SetAccessibilityView(lastHeaderCell, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            // The copy only sizes the column. Raw is not inherited, so each of its buttons is taken out of UIA (they carry
            // the first row's names: a phantom "Open"/"Remove") and out of the Tab order too.
            if (lastHeaderCell is Panel copy)
                foreach (var c in copy.Children.OfType<Control>())
                {
                    AutomationProperties.SetAccessibilityView(c, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                    c.IsTabStop = false;
                }
            AddCell(header, lastHeaderCell, names.Length - 1);
        }
        panel.Children.Add(header);
        var scroll = new ScrollViewer { Content = list };
        AutomationProperties.SetName(scroll, listName);
        Grid.SetRow(scroll, 1);
        panel.Children.Add(scroll);
        return panel;
    }

    private Grid PluginInstalledView() => PluginTable(InstalledWidths, ["Plugin", "Version", "Badge", "Status", ""], "Installed plugins",
        // V13 layout audit (c): no Browse Catalogue button; the Catalogue tab above is the way there.
        SheetEmptyState("GlyphPlugins", "No plugins installed", "Plugins add views for Proxmox, VMware, PostgreSQL and more. Install them from the Catalogue tab."),
        _pluginRows.Select(r =>
        {
            var g = PluginColumns(InstalledWidths);
            g.MinHeight = 32;
            AutomationProperties.SetName(g, r.Name);
            AddCell(g, TitleCell(r.Title, r.Id), 0);
            AddCell(g, Cell(r.Version), 1);
            AddCell(g, Cell(r.Badge), 2);
            AddCell(g, Cell(r.Status), 3);
            AddCell(g, PluginRowActions(r), 4);
            return g;
        }).ToList(),
        _pluginRows.Count > 0 ? PluginRowActions(_pluginRows[0]) : null);

    private StackPanel PluginRowActions(PluginRow r)
    {
        var remove = new Button { Content = "Remove…", IsEnabled = !_pluginBusy }.Quiet("GlyphDelete", "Remove");
        AutomationProperties.SetName(remove, "Remove " + r.Id);
        var p = r.Plugin;
        remove.Click += (_, _) => _ = RemovePluginAsync(p);
        // PLUG-VIEW-WIN: Open runs the plugin's view in a normal tab (Native Mac #1351); refused by policy = disabled.
        var open = new Button { Content = "Open", IsEnabled = !_pluginBusy && r.Status == "Allowed" };
        AutomationProperties.SetName(open, "Open " + r.Id);
        ToolTipService.SetToolTip(open, r.Status == "Allowed" ? "Open in a tab" : r.Status);
        open.Click += (_, _) => _ = OpenPluginAsync(p);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), Children = { open, remove } };
    }

    private Grid PluginUpdatesView() => PluginTable(UpdateWidths, ["Plugin", "From", "To", "Note"], "Plugin updates",
        SheetEmptyState("GlyphRefresh", "No updates", "Installed plugins are up to date."),
        _pluginUpdates.Select(u =>
        {
            var g = PluginColumns(UpdateWidths);
            g.MinHeight = 32;
            AutomationProperties.SetName(g, u.Name);
            AddCell(g, Cell(u.Id), 0);
            AddCell(g, Cell(u.From), 1);
            AddCell(g, Cell(u.To), 2);
            AddCell(g, Cell(u.Note), 3);
            return g;
        }).ToList());

    /// <summary>A cell that wraps instead of eliding: names and catalogue descriptions are short (≤ 32 / 120 characters)
    /// but must read whole at 125 % in a narrow window (layout-fit, V13-PLUGINS-PAGE). Ids wrap anywhere.</summary>
    private static TextBlock WrapCell(string text)
    {
        var t = Cell(text);
        t.TextTrimming = TextTrimming.None;
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, 4, 0, 4);
        return t;
    }

    /// <summary>The name, with the id in its tooltip (V13-PLUGINS-PAGE); the id alone when there is no name.</summary>
    private static TextBlock TitleCell(string title, string id)
    {
        var t = WrapCell(title);
        ToolTipService.SetToolTip(t, title == id ? id : $"{title} ({id})");
        return t;
    }

    /// <summary>The catalogue's state (not checked, up to date, unreachable…) over the offers it lists.</summary>
    private Grid PluginCatalogueView()
    {
        var g = new Grid { RowSpacing = Ui.Double("Space8") };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var state = Ui.Text(PluginsText.Catalogue(_pluginRefresh), "CaptionSecondaryTextStyle");
        state.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetAutomationId(state, "plugins-catalogue-state");
        ToolTipService.SetToolTip(state, "Only signed catalogue entries are offered");
        g.Children.Add(state);
        var table = PluginTable(CatalogueWidths, ["Plugin", "Description", "Version", "Badge", ""], "Plugin catalogue",
            SheetEmptyState("GlyphRefresh", "Nothing to show", "Refresh the catalogue to see signed plugins."),
            _pluginCatalogue.Select(CatalogueRow).ToList());
        Grid.SetRow(table, 1);
        g.Children.Add(table);
        return g;
    }

    private Grid CatalogueRow(CatalogueEntryDto e)
    {
        var g = PluginColumns(CatalogueWidths);
        g.MinHeight = 32;
        var action = PluginsText.CatalogueAction(e);
        AutomationProperties.SetName(g, $"{e.Title}, {e.Version}, {PluginsText.Badge(e.Tier)}");
        AddCell(g, TitleCell(e.Title, e.Id), 0);
        AddCell(g, WrapCell(e.Description ?? ""), 1);
        AddCell(g, Cell(e.Version), 2);
        AddCell(g, Cell(PluginsText.Badge(e.Tier)), 3);
        var off = _pluginBusy || _pluginPolicy is null || _pluginPolicy.PluginsDisabled || action == "Installed";
        var install = new Button { Content = action, IsEnabled = !off };
        AutomationProperties.SetName(install, $"{action} {e.Id}");
        ToolTipService.SetToolTip(install, action == "Installed" ? $"Version {e.Version} is installed" : $"{action} {e.Title} {e.Version}");
        install.Click += (_, _) => _ = InstallCataloguePluginAsync(e);
        AddCell(g, install, 4);
        return g;
    }

    private void SetPluginMessage(string? message, bool isError = false)
    {
        _pluginMessage = message;
        _pluginMessageIsError = isError;
    }

    /// <summary>The last action's outcome as an InfoBar (the app's pattern for messages: PluginTabView, ssh offer).</summary>
    private InfoBar? PluginMessageBar()
    {
        if (_pluginMessage is not { Length: > 0 } m) return null;
        var bar = new InfoBar { Message = m, IsOpen = true, IsClosable = true, Severity = _pluginMessageIsError ? InfoBarSeverity.Error : InfoBarSeverity.Success };
        AutomationProperties.SetAutomationId(bar, "plugins-message");
        AutomationProperties.SetName(bar, m);
        bar.Closed += (_, _) => SetPluginMessage(null);
        return bar;
    }

    /// <summary>Refresh Catalogue and Install from File, beside the view tabs.</summary>
    private StackPanel PluginActions()
    {
        var off = _pluginBusy || _pluginPolicy is null || _pluginPolicy.PluginsDisabled;
        var refresh = new Button { Content = "Refresh Catalogue", IsEnabled = !off }.Quiet("GlyphRefresh", "Fetch the signed plugin catalogue");
        refresh.Click += (_, _) => _ = RefreshPluginsAsync();
        var install = new Button { Content = "Install from File…", IsEnabled = !off }.Quiet("GlyphImport", "Install a .gantryplugin file");
        install.Click += (_, _) => _ = PickPluginFileAsync();
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), Children = { refresh, install } };
    }

    // ---- Actions ----

    private async Task ReloadPluginsAsync()
    {
        var dir = SessionDataDir;
        try
        {
            var (policy, rows, (updates, catalogue)) = await Task.Run(() =>
            {
                var pol = PluginClient.Policy();
                // Running plugins is not wired yet, so the status shows what the policy decides; Safe mode is off.
                var r = PluginClient.Installed(dir).Select(p => new PluginRow(p, PluginClient.MayLoad(p.Id, p.Tier, p.Tier == "unverified", false))).ToList();
                var u = PluginClient.Updates(dir).Select(x => new PluginUpdateRow(x)).ToList();
                var c = CatalogueRowsForPage(dir);
                return (pol, r, (u, c));
            });
            _pluginPolicy = policy;
            _pluginRows.Clear();
            _pluginRows.AddRange(rows);
            _pluginUpdates.Clear();
            _pluginUpdates.AddRange(updates);
            _pluginCatalogue.Clear();
            _pluginCatalogue.AddRange(catalogue);
        }
        catch (BastionException ex) { SetPluginMessage("Plugins unavailable: " + ex.Message, isError: true); }
        ShowPluginsPage();
    }

    /// <summary>One core action off the UI thread; its result (or the error) becomes the footer message.</summary>
    private async Task RunPluginActionAsync(Func<string, string> action, string failPrefix)
    {
        var dir = SessionDataDir;
        _pluginBusy = true;
        ShowPluginsPage();
        try { SetPluginMessage(await Task.Run(() => action(dir))); }
        catch (BastionException ex) { SetPluginMessage(failPrefix + ex.Message, isError: true); }
        finally { _pluginBusy = false; _pluginTypes = null; } // an install or removal changes the connection types
        await ReloadPluginsAsync();
    }

    private Task RefreshPluginsAsync()
    {
        var mirror = TestHooks.PluginMirror;
        return RunPluginActionAsync(dir =>
        {
            var outcome = PluginClient.Refresh(dir, mirror);
            _pluginRefresh = outcome;
            return PluginsText.Catalogue(outcome);
        }, "Refresh failed: ");
    }

    /// <summary>The core's catalogue offers; a test build may list rows from a file instead (layout tests).</summary>
    private static List<CatalogueEntryDto> CatalogueRowsForPage(string dir)
    {
        if (TestHooks.PluginCatalogueRows is { } file)
            return PluginClient.ParseCatalogue(File.ReadAllText(file));
        return PluginClient.Catalogue(dir);
    }

    /// <summary>A first install, or an update that adds permissions, asks first and lists them (review H1); the core
    /// refuses such an install without the answer.</summary>
    private async Task InstallCataloguePluginAsync(CatalogueEntryDto e)
    {
        if (_modal is not null) return;
        string? consent = null;
        if (e.NeedsConsent)
        {
            var (title, lead) = PluginsText.Consent(e);
            var body = new StackPanel { Spacing = Ui.Double("Space8") };
            body.Children.Add(Ui.Text(lead, "BodyTextStyle"));
            foreach (var p in e.ConsentPermissions ?? []) body.Children.Add(Ui.Text("• " + p, "BodyTextStyle"));
            AutomationProperties.SetName(body, "Plugin permissions");
            if (!await ShowModal(title, body, primary: e.InstalledVersion is null ? "Install" : "Update", cancel: "Cancel", focusCancel: true)) return;
            consent = e.ConsentToken;
        }
        var mirror = TestHooks.PluginMirror;
        await RunPluginActionAsync(dir => PluginsText.InstallFromCatalogue(PluginClient.InstallCatalogue(dir, e.Id, mirror, consent), e.Title), "Not installed: ");
    }

    private async Task PickPluginFileAsync()
    {
        if (_modal is not null) return;
        if (_pluginPolicy is not { } policy)
        {
            SetPluginMessage("Policy forbids unverified plugins", isError: true);
            ShowPluginsPage();
            return;
        }
        var path = TestHooks.PluginInstallPath;
        if (path is null)
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".gantryplugin");
            picker.FileTypeFilter.Add(".bastionplugin"); // packs made before the rename
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSingleFileAsync() is not { } file) return;
            path = file.Path;
        }
        var name = Path.GetFileName(path);
        // A signed record beside the file installs it at its tier with no question (PLUG-12).
        var unverified = false;
        await RunPluginActionAsync(dir =>
        {
            var kind = PluginClient.InstallSigned(dir, path);
            unverified = kind is null;
            return kind is null ? "" : PluginsText.Install(kind, name);
        }, "Not installed: ");
        if (!unverified) return;
        if (PluginsText.FileInstallForbidden(policy))
        {
            SetPluginMessage("Policy forbids unverified plugins", isError: true);
            ShowPluginsPage();
            return;
        }
        var body = Ui.Text("No signed record: Gantry cannot check who made it.", "BodyTextStyle");
        body.TextWrapping = TextWrapping.Wrap;
        if (!await ShowModal("Install an unverified plugin?", body, primary: "Install", cancel: "Cancel", focusCancel: true)) return;
        await RunPluginActionAsync(dir => PluginsText.Install(PluginClient.InstallFile(dir, path, allowUnverified: true), name), "Not installed: ");
    }

    private async Task RemovePluginAsync(InstalledPluginDto p)
    {
        if (_modal is not null) return;
        var deleteData = new CheckBox { Content = "Also delete its data" };
        if (!await ShowModal($"Remove {p.Title}?", deleteData, primary: "Remove", cancel: "Cancel", focusCancel: true)) return;
        var withData = deleteData.IsChecked == true;
        var id = p.Id;
        await RunPluginActionAsync(dir =>
        {
            PluginClient.Remove(dir, id, withData);
            return withData ? $"Removed {p.Title} and its data" : $"Removed {p.Title}";
        }, "Not removed: ");
    }

    // ---- Plugin view tabs (PLUG-VIEW-WIN) ----

    /// <summary>The plugin's tab, selected if already open, else a new one whose helper starts now. Nothing starts at
    /// app launch; the helper stops when the tab closes (CloseTab → PluginTabView.Dispose).</summary>
    internal void OpenPluginTab(string pluginId, bool allowUnverified)
    {
        // The page covers the tabs (as the Mac's Plugins sheet dismisses on Open): close it so the plugin's tab shows.
        if (_pageKind.Length > 0) ClosePage();
        if (_tabs.FirstOrDefault(t => t.Plugin?.PluginId == pluginId) is { } open) { PickTab(open); return; }
        var view = new PluginTabView(pluginId);
        var tab = AddTab(pluginId, null, plugin: view, glyph: "GlyphList");
        tab.FocusContent(FocusState.Programmatic);
        _ = view.OpenAsync(SessionDataDir, "settings", allowUnverified);
    }

    /// <summary>As on Native Mac: an Unverified plugin asks first, each time (no stored "Allow unverified" setting yet).</summary>
    private async Task OpenPluginAsync(InstalledPluginDto p)
    {
        if (_modal is not null) return;
        var unverified = p.Tier == "unverified";
        if (unverified)
        {
            var body = Ui.Text("Unverified plugin: no known publisher signature. It runs in the plugin sandbox.", "BodyTextStyle");
            body.TextWrapping = TextWrapping.Wrap;
            if (!await ShowModal("Open an unverified plugin?", body, primary: "Open", cancel: "Cancel", focusCancel: true)) return;
        }
        OpenPluginTab(p.Id, unverified);
    }

    /// <summary>The open plugin view of <paramref name="pluginId"/> (UI tests).</summary>
    internal PluginViewModel? PluginViewFor(string pluginId) => _tabs.FirstOrDefault(t => t.Plugin?.PluginId == pluginId)?.Plugin?.Model;

    // ---- Snapshot hooks ----

    internal string PluginsStateForSnapshot() => $"installed={_pluginRows.Count} updates={_pluginUpdates.Count} offers={_pluginCatalogue.Count} catalogue={PluginsText.Catalogue(_pluginRefresh)}";
}
