using System.Text.Json.Nodes;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Node = Bastion.Shell.PluginViewModel.Node;

namespace Bastion.Shell;

/// <summary>
/// PLUG-VIEW-WIN: a plugin's view in a normal tab, the Windows port of Native Mac's PluginTabView (#1351). The helper
/// starts when the tab opens and stops when it closes (<see cref="Dispose"/>); nothing starts at app launch. Draws the
/// node tree with app controls and theme resources; dialogs and confirmations show inside the tab, not in a window.
/// Stateful controls (fields, the SQL editor, tables, trees) are kept by node id across redraws, so an update never
/// loses what the user is typing.
/// </summary>
internal sealed partial class PluginTabView : UserControl, IDisposable
{
    private readonly PluginViewModel _model;
    private readonly DispatcherQueueSafe _ui;
    private readonly Grid _root = new();
    private readonly Grid _page = new() { RowSpacing = 0 };
    private readonly Grid _overlay = new() { Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, FrameworkElement> _kept = [];
    private PluginViewSession? _session;
    private bool _disposed;

    public PluginTabView(string pluginId)
    {
        _ui = new DispatcherQueueSafe(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
        _model = new PluginViewModel(pluginId, SendOffUi);
        _model.Changed += Redraw;
        AutomationProperties.SetAutomationId(this, "plugin-tab");
        AutomationProperties.SetName(this, pluginId);
        // The app's modal scrim (MainWindow's ModalHost), resolved once the tab knows its theme, and again when it changes:
        // the smoke brush resolved here in the constructor barely dimmed a dark page (docker logs).
        Loaded += (_, _) => _overlay.Background = Ui.Brush(this, "ScrimBrush");
        ActualThemeChanged += (_, _) => _overlay.Background = Ui.Brush(this, "ScrimBrush");
        _root.Children.Add(_page);
        _root.Children.Add(_overlay);
        Content = _root;
        KeyDown += OnKey;
        // Ctrl+Enter / F5 run the tab's SQL editor wherever focus is in the tab. Preview (tunnelling) so a focused button
        // or the editor never sees it first; marking it handled stops the editor's own handler, so it runs once
        // (q-pgredo-win3: focus was on a button after a click and nothing ran).
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnRunKey), handledEventsToo: true);
        TraceKeys(this, "tab");
        Redraw();
    }

    public string PluginId => _model.PluginId;
    internal PluginViewModel Model => _model;

    /// <summary>Opens the view off the UI thread (a cold open compiles first), then reads its updates.</summary>
    public Task OpenAsync(string dataDir, string viewName, bool allowUnverified)
    {
        var id = _model.PluginId;
        return OpenWithAsync(() => PluginViewSession.Open(dataDir, id, viewName, null, allowUnverified, safeMode: false));
    }

    /// <summary>The library entry this tab shows (PLUG-08-WIN), or null for a plugin's own view.</summary>
    public string? EntryId { get; init; }

    /// <summary>PVE-TLS: the banner's Trust Certificate… on the core's certificate refusal (set by the window).</summary>
    public Action<PluginTabView>? TrustCertificate { get; init; }

    /// <summary>The core's refusal when the server's certificate fails the entry's TLS mode (core broker/stream.rs).</summary>
    internal static bool IsCertificateRefusal(string text) => text.Contains("certificate did not pass the TLS mode", StringComparison.Ordinal);

    /// <summary>The banner's Unlock… (U77): opens saved logins, then opens the entry again so the view gets its login.</summary>
    public Action<PluginTabView>? UnlockLogins { get; init; }

    /// <summary>The core's refusal when an entry's view has no login to use (core/src/plugin/host/view.rs).</summary>
    internal const string NoLoginRefusal = "the entry has no saved login, or saved logins are locked";

    /// <summary>A core or plugin message as the view shows it (U77, as Mac PluginsText.refusal): sentence case, one closing
    /// full stop, and the no-login refusal in words. The raw text stays in the model for matching.</summary>
    internal static string Refusal(string text)
    {
        var t = text.Trim();
        if (t.Contains(NoLoginRefusal, StringComparison.Ordinal)) return "No saved login for this connection, or saved logins are locked.";
        if (t.Length == 0) return t;
        var cased = char.ToUpperInvariant(t[0]) + t[1..];
        return cased.EndsWith('.') || cased.EndsWith('?') || cased.EndsWith('!') || cased.EndsWith('…') ? cased : cased + ".";
    }

    /// <summary>True when a banner in the view already carries <paramref name="text"/> (the plugin repeats a refusal).</summary>
    private bool ShowsBanner(string text)
    {
        var wanted = text.Trim();
        if (wanted.Length == 0) return false;
        return _model.Nodes.Any(n => n.Kind == "banner" && n.Value is JsonObject b && PluginViewModel.Str(b, "text") is { } s
            && (s.Contains(wanted, StringComparison.OrdinalIgnoreCase) || wanted.Contains(s, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The gateway route the entry's streams use; the tab owns it and closes it with the view.</summary>
    public IDisposable? Route { get; set; }

    /// <summary>Opens with <paramref name="open"/> off the UI thread (a cold open compiles first), then reads updates.</summary>
    /// <summary>V13-PLUGIN-RECENTS: raised on the UI thread when the open ends: null when the view opened, else the
    /// core's refusal. The window records it in connection history so the entry shows in Recent sessions.</summary>
    public event Action<string?>? OpenFinished;

    public async Task OpenWithAsync(Func<PluginViewSession> open)
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "bastion-plugin-host.exe");
        try
        {
            var started = DateTime.UtcNow;
            // Diagnostic (PLUG-08-WIN q-plug08w4: the open never returned): say when it is still waiting.
            // The UI line shows whether the window's thread is still free (a lock held there would block it too).
            using var watchdog = new System.Threading.Timer(_ =>
            {
                AppLog.Warn($"Plugin view still opening after {(DateTime.UtcNow - started).TotalSeconds:0} s");
                _ui.Post(() => AppLog.Info("Plugin view: UI thread free"));
            }, null, 10000, 10000);
            var s = await Task.Run(() =>
            {
                AppLog.Info("Plugin view: helper path");
                PluginViewSession.EnsureHelper(helper);
                AppLog.Info("Plugin view: core open");
                var opened = open();
                AppLog.Info($"Plugin view: core open returned after {(DateTime.UtcNow - started).TotalMilliseconds:0} ms");
                return opened;
            });
            if (_disposed)
            {
                // The tab closed during a cold open: stop the helper that just started.
                AppLog.Warn("Plugin view: the tab closed while the view opened; helper stopped");
                _ = Task.Run(() => { s.Close(); s.Free(); });
                return;
            }
            _session = s;
            OpenFinished?.Invoke(null);
            var seen = 0;
            s.StartReading(text =>
            {
                var ended = IsEnded(text);
                // Diagnostic (PLUG-08-WIN): the first updates' types and any end reason; never their contents.
                var type = UpdateType(text);
                if (seen++ < 20 || ended || type.StartsWith("open-", StringComparison.Ordinal)) AppLog.Info($"Plugin view: update {type}{(ended ? " (" + EndReason(text) + ")" : "")}{(type == "refuse" ? ": " + RefuseText(text) : "")}");
                _ui.Post(() =>
                {
                    if (_disposed) { AppLog.Warn("Plugin view: update after the tab closed"); return; }
                    try { _model.ApplyText(text); }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or System.Text.Json.JsonException)
                    {
                        AppLog.Warn($"Plugin view: update not applied ({ex.GetType().Name}): {ex.Message}");
                    }
                });
                return ended;
            });
            AppLog.Info("Plugin view: reading updates");
        }
        catch (BastionException ex) { AppLog.Warn("Plugin view not opened: " + ex.Message); _model.OpenFailed(ex.Message); OpenFinished?.Invoke(ex.Message); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or ArgumentException)
        {
            // Never a silent empty tab: an interop or argument failure shows in the tab and in the app log.
            AppLog.Warn($"Plugin view not opened ({ex.GetType().Name}): {ex.Message}");
            _model.OpenFailed(ex.Message);
            OpenFinished?.Invoke(ex.Message);
        }
    }

    private static string UpdateType(string text)
    {
        try { return JsonNode.Parse(text) is JsonObject o ? PluginViewModel.Str(o, "type") ?? "?" : "?"; }
        catch (System.Text.Json.JsonException) { return "unreadable"; }
    }

    /// <summary>A refusal's ask and words (the plugin's or core's error text; never row data).</summary>
    private static string RefuseText(string text)
    {
        try { return JsonNode.Parse(text) is JsonObject o ? $"ask {o["ask"]?.ToJsonString() ?? "-"} '{PluginViewModel.Str(o, "message") ?? ""}'" : ""; }
        catch (System.Text.Json.JsonException) { return ""; }
    }

    private int _draws;

    private static string EndReason(string text)
    {
        try { return JsonNode.Parse(text) is JsonObject o ? PluginViewModel.Str(o, "reason") ?? "" : ""; }
        catch (System.Text.Json.JsonException) { return ""; }
    }

    private static bool IsEnded(string text)
    {
        try { return JsonNode.Parse(text) is JsonObject o && PluginViewModel.Str(o, "type") == "ended"; }
        catch (System.Text.Json.JsonException) { return false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _model.Changed -= Redraw;
        if (_session is { } s) _ = Task.Run(s.Close);
        _session = null;
        Route?.Dispose();
        Route = null;
    }

    private void SendOffUi(string json)
    {
        if (_session is not { } s) return;
        _ = Task.Run(() =>
        {
            try { s.Send(json); }
            catch (BastionException ex) { _ui.Post(() => { _model.Message = ex.Message; Redraw(); }); }
        });
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || _overlay.Visibility != Visibility.Visible) return;
        e.Handled = true;
        if (_model.PendingOpen is { } o) _model.AnswerOpen(o, false, o.Route, false);
        else if (_model.PendingConfirm is { } c) _model.Answer(c, false);
        else _model.DismissTopDialog();
    }

    // ---- drawing ----

    /// <summary>PLUG-API-13: the session behind an entry's tree in the library. Nothing but its sheets (the core's open
    /// sheet) is drawn; the window shows this view over the library while one is up.</summary>
    public bool SheetsOnly { get; init; }

    /// <summary>With <see cref="SheetsOnly"/>: a sheet appeared (true) or went (false); also after every update.</summary>
    public event Action<bool>? SheetChanged;

    private void Redraw()
    {
        if (_disposed) return;
        if (SheetsOnly)
        {
            DrawOverlay();
            SheetChanged?.Invoke(_overlay.Visibility == Visibility.Visible);
            return;
        }
        var draw = ++_draws;
        if (draw <= 20) AppLog.Info($"Plugin view: draw {draw} start, nodes {_model.Nodes.Count}, message {(_model.Message is null ? "no" : "yes")}");
        foreach (var holder in _hosts.Values) holder.Child = null; // kept controls leave the old tree before it is cleared
        _page.Children.Clear();
        _page.RowDefinitions.Clear();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            _page.RowDefinitions.Add(new RowDefinition { Height = h });

        // U77: one place per error. A refusal the view's own banner already shows is not repeated above it.
        if (_model.Message is { } m && !ShowsBanner(m))
        {
            var bar = new InfoBar { Message = Refusal(m), Severity = InfoBarSeverity.Warning, IsOpen = true, IsClosable = true };
            AutomationProperties.SetAutomationId(bar, "plugin-message");
            bar.Closed += (_, _) => { _model.Message = null; Redraw(); };
            _page.Children.Add(bar);
        }
        if (_model.Ended is { } ended)
        {
            var t = Ui.Text(ended, "BodyTextStyle");
            t.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
            t.Margin = new Thickness(12, 8, 12, 8);
            AutomationProperties.SetAutomationId(t, "plugin-ended");
            Grid.SetRow(t, 1);
            _page.Children.Add(t);
        }
        FrameworkElement body;
        if (_model.Nodes.Count == 0 && _model.Ended is null)
        {
            var ring = new ProgressRing { IsActive = true, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(ring, "plugin-loading");
            AutomationProperties.SetName(ring, "Loading plugin");
            body = ring;
        }
        else
        {
            body = new ScrollViewer
            {
                Content = Children(null, _model.Nodes, vertical: true),
                Padding = Ui.Thickness("PagePadding"),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
        }
        Grid.SetRow(body, 2);
        _page.Children.Add(body);
        DrawOverlay();
        if (draw <= 20) AppLog.Info($"Plugin view: draw {draw} end");
    }

    private int _shownOpen = -1;

    private void DrawOverlay()
    {
        _overlay.Children.Clear();
        FrameworkElement? card = null;
        if (_model.PendingOpen is { } o)
        {
            if (_shownOpen != o.Id) AppLog.Info($"Plugin view: open sheet build ({o.Protocol}, thread ui={DispatcherQueue.HasThreadAccess})");
            card = OpenCard(o);
            if (_shownOpen != o.Id) { _shownOpen = o.Id; AppLog.Info($"Plugin view: open sheet shown ({o.Protocol}, reported {o.Reported})"); }
        }
        else if (_model.PendingConfirm is { } c) card = ConfirmCard(c);
        else if (_model.Dialogs.Count > 0) card = DialogCard(_model.Dialogs[^1]);
        _overlay.Visibility = card is null ? Visibility.Collapsed : Visibility.Visible;
        if (card is null) return;
        if (card.Parent is not null) AppLog.Warn("Plugin view: overlay card already has a parent");
        _overlay.Children.Add(card);
        if (_model.PendingOpen is not null) AppLog.Info("Plugin view: open sheet added to overlay");
        // Focus the card's first control. TryMoveFocus(Next/Previous) with FindNextElementOptions throws ArgumentException
        // in Loaded, and WinUI turns that into a fail-fast 0xC000027B (q-pve02w5b).
        card.Loaded += (_, _) => { if (FocusManager.FindFirstFocusableElement(card) is Control first) first.Focus(FocusState.Programmatic); };
    }

    /// <summary>Share of the tab a document dialog (a log) takes, and its smallest size.</summary>
    private const double DocumentShare = 0.85, DocumentMinWidth = 480, DocumentMinHeight = 320;

    private Border Card(string title, string automationId, FrameworkElement content, StackPanel buttons, string? subtitle = null, bool document = false)
    {
        buttons.Orientation = Orientation.Horizontal;
        buttons.Spacing = Ui.Double("Space8");
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        // Title, an optional subtitle, the content (which takes the room in a document dialog), the command row.
        var layout = new Grid { RowSpacing = 12 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = document ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(Ui.Text(title, "TitleTextStyle"));
        if (subtitle is { Length: > 0 })
        {
            var sub = Ui.Text(subtitle, "CaptionTextStyle");
            sub.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
            AutomationProperties.SetAutomationId(sub, $"{automationId}-subtitle");
            header.Children.Add(sub);
        }
        layout.Children.Add(header);
        Grid.SetRow(content, 1);
        layout.Children.Add(content);
        Grid.SetRow(buttons, 2);
        layout.Children.Add(buttons);
        var card = new Border
        {
            Child = layout,
            Padding = new Thickness(16),
            MinWidth = 360,
            MaxWidth = document ? double.PositiveInfinity : 640,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = (CornerRadius)Application.Current.Resources["RadiusLarge"],
            BorderThickness = new Thickness(1),
            // The app's dialog surface and stroke, as MainWindow's ModalHost card.
            Background = Ui.Brush(this, "DialogCommandBackgroundBrush"),
            BorderBrush = Ui.Brush(this, "DialogStrokeBrush"),
        };
        if (document)
        {
            // A log viewer: most of the tab, and it follows the window's size.
            void Fit(double w, double h)
            {
                card.Width = Math.Max(DocumentMinWidth, w * DocumentShare);
                card.Height = Math.Max(DocumentMinHeight, h * DocumentShare);
            }
            Fit(_overlay.ActualWidth, _overlay.ActualHeight);
            _overlay.SizeChanged += (_, e) => Fit(e.NewSize.Width, e.NewSize.Height);
        }
        AutomationProperties.SetAutomationId(card, automationId);
        AutomationProperties.SetName(card, title);
        return card;
    }

    private Border ConfirmCard(PluginViewModel.Confirm c)
    {
        // Design audit U90: the title is the plugin's question and the button its verb; the body is what follows, then the entry.
        var text = new TextBlock { Text = string.Join("\n", new[] { c.Detail, c.Entry }.Where(s => !string.IsNullOrEmpty(s))), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var ok = new Button { Content = c.Action };
        AutomationProperties.SetAutomationId(ok, "plugin-confirm-ok");
        ok.Click += (_, _) => _model.Answer(c, true);
        var cancel = new Button { Content = "Cancel", Style = Ui.Style("AccentButtonStyle") }; // the safe choice is the default
        cancel.Click += (_, _) => _model.Answer(c, false);
        return Card(c.Title, "plugin-confirm", text, new StackPanel { Children = { ok, cancel } });
    }

    /// <summary>PLUG-OPEN-WIN: the open sheet (Mac PluginOpenSheet.swift). The words are the app's; the plugin's label is
    /// shown after a fixed prefix. Not reported by the server: a warning, and Cancel is the default button.</summary>
    private Border OpenCard(PluginViewModel.OpenRequest r)
    {
        var proto = r.Protocol.ToUpperInvariant();
        var stack = new StackPanel { Spacing = Ui.Double("Space8") };
        stack.Children.Add(Ui.Text($"{r.Plugin} · {r.EntryName}", "BodyTextStyle"));
        var label = Ui.Text("From the plugin: " + r.Label, "BodyTextStyle");
        label.FontStyle = Windows.UI.Text.FontStyle.Italic;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.MaxLines = 1;
        ToolTipService.SetToolTip(label, r.Label);
        stack.Children.Add(label);
        // Plain selectable text, as the Mac's PluginOpenSheet (audit U21): a read-only box looked editable. Its UIA name
        // is the address itself.
        var dest = new TextBlock
        {
            Text = $"{r.Protocol}://{(r.Host.Contains(':') ? "[" + r.Host + "]" : r.Host)}:{r.Port}",
            IsTextSelectionEnabled = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetAutomationId(dest, "plugin-open-destination");
        stack.Children.Add(dest);
        ComboBox? routePick = null;
        if (r.EntryRoute == "direct")
            stack.Children.Add(Ui.Text("Route: direct", "CaptionTextStyle"));
        else
        {
            routePick = new ComboBox { Header = "Route", ItemsSource = new[] { "The entry's route", "Direct" }, SelectedIndex = r.Route == "direct" ? 1 : 0, MinWidth = 200 };
            AutomationProperties.SetAutomationId(routePick, "plugin-open-route");
            stack.Children.Add(routePick);
        }
        var reported = Ui.Text(r.Reported ? "Reported by the server." : "Not reported by the server. Check the address before you connect.", "CaptionTextStyle");
        reported.TextWrapping = TextWrapping.Wrap;
        if (!r.Reported) reported.Foreground = Ui.Brush(this, "SystemFillColorCautionBrush");
        AutomationProperties.SetAutomationId(reported, r.Reported ? "plugin-open-reported" : "plugin-open-warning");
        stack.Children.Add(reported);
        var save = new CheckBox { Content = "Save as a library entry", IsChecked = false };
        ToolTipService.SetToolTip(save, "Saved beside the plugin entry, with the route above. No password is copied.");
        AutomationProperties.SetAutomationId(save, "plugin-open-save");
        stack.Children.Add(save);
        string Route() => routePick is null ? r.Route : routePick.SelectedIndex == 1 ? "direct" : "entry";
        var open = new Button { Content = "Connect" };
        AutomationProperties.SetAutomationId(open, "plugin-open-connect");
        open.Click += (_, _) => _model.AnswerOpen(r, true, Route(), save.IsChecked == true);
        var cancel = new Button { Content = "Cancel" };
        AutomationProperties.SetAutomationId(cancel, "plugin-open-cancel");
        cancel.Click += (_, _) => _model.AnswerOpen(r, false, Route(), false);
        // The default (accent) button: Connect when the server reported the address, Cancel when it did not.
        (r.Reported ? open : cancel).Style = Ui.Style("AccentButtonStyle");
        return Card($"Open {proto} connection?", "plugin-open-sheet", stack, new StackPanel { Children = { cancel, open } });
    }

    private Border DialogCard(PluginViewModel.Dialog d)
    {
        var close = new Button { Content = "Close" };
        ToolTipService.SetToolTip(close, "Close (Esc)");
        close.Click += (_, _) => _model.DismissTopDialog();
        // A document dialog (a read-only code editor: Docker's Logs) is a large viewer; a label before the editor is its
        // subtitle in the header ("Last 500 lines"), not a line in the content.
        // The dialog's nodes sit under its root stack.
        var roots = PluginViewModel.Kids(null, d.Nodes).ToList();
        var top = roots is [{ Kind: "stack" } root] ? PluginViewModel.Kids(root.Id, d.Nodes).ToList() : roots;
        var editor = top.FirstOrDefault(n => n.Kind == "code-editor" && n.Value is JsonObject r && (PluginViewModel.Bool(r, "read-only") ?? false));
        if (editor is null) return Card(d.Title, "plugin-dialog", Children(null, d.Nodes, vertical: true), new StackPanel { Children = { close } });
        var subtitle = top.Count == 2 && top[0].Kind == "label" ? (top[0].Value as JsonValue)?.GetValue<string>() : null;
        var body = Element(editor, d.Nodes);
        body.VerticalAlignment = VerticalAlignment.Stretch;
        return Card(d.Title, "plugin-dialog", body, new StackPanel { Children = { close } }, subtitle, document: true);
    }

    private Panel Children(int? parent, IReadOnlyList<Node> list, bool vertical)
    {
        var kids = PluginViewModel.Kids(parent, list).ToList();
        // A row of stat tiles (API 1.6) shares the width evenly, like the Mac's HStack of tiles.
        if (!vertical && kids.Count > 0 && kids.All(k => k.Kind == "stat"))
        {
            var row = new Grid { ColumnSpacing = Ui.Double("Space8") };
            for (var i = 0; i < kids.Count; i++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var tile = Element(kids[i], list);
                Grid.SetColumn(tile, i);
                row.Children.Add(tile);
            }
            return row;
        }
        var p = new StackPanel { Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal, Spacing = Ui.Double("Space8") };
        if (!vertical)
        {
            foreach (var n in kids) p.Children.Add(Element(n, list));
            return p;
        }
        // Audit U4: buttons next to each other in a column become one command row (the first is the accent action, the
        // rest the default bordered button), not a stack of default buttons.
        for (var i = 0; i < kids.Count;)
        {
            if (kids[i].Kind != "button") { p.Children.Add(Element(kids[i++], list)); continue; }
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8") };
            AutomationProperties.SetAutomationId(row, $"plugin-commands-{kids[i].Id}");
            for (var first = true; i < kids.Count && kids[i].Kind == "button"; i++, first = false)
            {
                var el = Element(kids[i], list);
                if (el is Button b && first) b.Style = Ui.Style("AccentButtonStyle");
                row.Children.Add(el);
            }
            p.Children.Add(row);
        }
        return p;
    }

    /// <summary>One node's control. A control without its own automation id gets <c>plugin-node-&lt;id&gt;</c>, so UI tests
    /// can read any node (status lines, the DDL) by the plugin's id.</summary>
    private FrameworkElement Element(Node n, IReadOnlyList<Node> list)
    {
        var e = ElementOf(n, list);
        // A kept control comes in a Border holder, which UI Automation does not show: the id goes on the control.
        var target = e is Border { Child: FrameworkElement kept } && _hosts.TryGetValue(kept, out var h) && h == e ? kept : e;
        if (string.IsNullOrEmpty(AutomationProperties.GetAutomationId(target))) AutomationProperties.SetAutomationId(target, $"plugin-node-{n.Id}");
        return e;
    }

    private FrameworkElement ElementOf(Node n, IReadOnlyList<Node> list)
    {
        var rec = n.Value as JsonObject ?? [];
        var str = (n.Value as JsonValue)?.TryGetValue<string>(out var s) == true ? s : null;
        switch (n.Kind)
        {
            case "stack": return Children(n.Id, list, vertical: str != "horizontal");
            case "tab": return Children(n.Id, list, vertical: true);
            case "split": return Split(n, list, str == "vertical");
            case "tabs": return Tabs(n, list);
            case "toolbar": return Toolbar(n.Id, list);
            case "label":
                var text = new TextBlock { Text = str ?? "", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                if (list.FirstOrDefault(p => p.Id == n.Parent)?.Kind == "toolbar")
                {
                    // A toolbar's leading label is its pane's header (a snapshot pane's "Snapshots of web"); other
                    // labels in a toolbar are secondary notes (a summary after Refresh).
                    var leads = list.FirstOrDefault(k => k.Parent == n.Parent)?.Id == n.Id;
                    if (leads) text.Style = Ui.Style("BodyStrongTextBlockStyle");
                    else text.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
                    text.TextWrapping = TextWrapping.NoWrap;
                    text.TextTrimming = TextTrimming.CharacterEllipsis;
                    text.VerticalAlignment = VerticalAlignment.Center;
                }
                return text;
            case "banner":
                var bannerText = PluginViewModel.Str(rec, "text") ?? "";
                var banner = new InfoBar
                {
                    Message = Refusal(bannerText),
                    IsOpen = true,
                    IsClosable = false,
                    Severity = PluginViewModel.Str(rec, "level") switch { "error" => InfoBarSeverity.Error, "warning" => InfoBarSeverity.Warning, _ => InfoBarSeverity.Informational },
                };
                if (EntryId is not null && TrustCertificate is { } trust && IsCertificateRefusal(bannerText))
                {
                    var button = new Button { Content = "Trust Certificate…" };
                    AutomationProperties.SetName(button, "Trust Certificate");
                    AutomationProperties.SetAutomationId(button, "plugin-banner-trust");
                    ToolTipService.SetToolTip(button, "Read the server's certificate, compare its SHA-256 fingerprint, then pin it");
                    button.Click += (_, _) => trust(this);
                    banner.ActionButton = button;
                }
                else if (EntryId is not null && UnlockLogins is { } unlock && bannerText.Contains(NoLoginRefusal, StringComparison.Ordinal))
                {
                    var button = new Button { Content = "Unlock…" };
                    AutomationProperties.SetName(button, "Unlock");
                    AutomationProperties.SetAutomationId(button, "plugin-banner-unlock");
                    ToolTipService.SetToolTip(button, "Open saved logins, then load this connection again");
                    button.Click += (_, _) => unlock(this);
                    banner.ActionButton = button;
                }
                return banner;
            case "progress":
                var v = (n.Value as JsonValue)?.TryGetValue<double>(out var d) == true ? d : (double?)null;
                return v is { } pv ? new ProgressBar { Minimum = 0, Maximum = 1, Value = pv } : new ProgressBar { IsIndeterminate = true };
            case "stat": return PluginDashboardParts.StatTile(this, rec);
            case "empty-state":
                var es = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
                es.Children.Add(Ui.Text(PluginViewModel.Str(rec, "title") ?? "", "BodyStrongTextStyle"));
                var et = Ui.Text(PluginViewModel.Str(rec, "text") ?? "", "BodyTextStyle");
                et.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
                es.Children.Add(et);
                return es;
            case "button":
                var b = new Button { Content = PluginViewModel.Str(rec, "label") ?? "", IsEnabled = PluginViewModel.Bool(rec, "enabled") ?? true };
                // Design audit U87: a button with an icon is a quiet icon button; its label is the tooltip and the
                // automation name, so tests and screen readers still find "Delete Pod".
                if (PluginViewModel.Str(rec, "icon") is { Length: > 0 } glyphId)
                {
                    var tip = PluginViewModel.Str(rec, "label") ?? glyphId;
                    // Secondary when on, the disabled fill when off, so an off action reads as off.
                    b.Content = new FontIcon
                    {
                        Glyph = FluentIcons.Action(glyphId), FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["SymbolFontFamily"], FontSize = Ui.Double("SmallIconSize"),
                        Foreground = Ui.Brush(this, b.IsEnabled ? "TextFillColorSecondaryBrush" : "TextFillColorDisabledBrush"),
                    };
                    b.Style = Ui.Style("SubtleButtonStyle");
                    b.MinWidth = 32; b.MinHeight = 32;
                    AutomationProperties.SetName(b, tip);
                    var bidIcon = n.Id;
                    b.Click += (_, _) => _model.Pressed(bidIcon);
                    // A disabled control gets no pointer events, so the tooltip sits on a transparent wrapper.
                    var wrap = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
                    wrap.Children.Add(b);
                    ToolTipService.SetToolTip(wrap, tip);
                    return wrap;
                }
                var bid = n.Id;
                b.Click += (_, _) => _model.Pressed(bid);
                return b;
            case "text-field": return Keep(n, () => Field(n.Id, rec, TextField(n.Id, rec, InBar(n, list))));
            case "number-field": return Keep(n, () => Field(n.Id, rec, NumberField(n.Id, rec, InBar(n, list))));
            case "choice": return Keep(n, () => Field(n.Id, rec, Choice(n.Id, rec, InBar(n, list))));
            case "toggle": return Keep(n, () => Field(n.Id, rec, Toggle(n.Id, rec, InBar(n, list))));
            case "code-editor": return Keep(n, () => CodeEditor(n.Id, rec));
            case "table": return Keep(n, () => Table(n.Id, rec), rowsOf: n.Id);
            case "tree" when IsTreeTable(rec): return Keep(n, () => TreeTable(n.Id, rec));
            case "tree": return Keep(n, () => Tree(n.Id, null, (rec["columns"] as JsonArray ?? []).OfType<JsonObject>().Select(c => PluginViewModel.Str(c, "title") ?? "").ToList()));
            default:
                var u = Ui.Text("Unsupported element: " + n.Kind, "BodyTextStyle");
                u.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
                return u;
        }
    }

    /// <summary>The control already made for this node and value, or a new one. A table is remade when its rows change.</summary>
    private FrameworkElement Keep(Node n, Func<FrameworkElement> make, int? rowsOf = null)
    {
        var key = $"{n.Id}|{n.Kind}|{n.Value?.ToJsonString()}";
        if (rowsOf is { } r) key += $"|{_model.Rows.GetValueOrDefault(r)?.Count ?? -1}|{_model.Totals.GetValueOrDefault(r, -1)}|{_model.TableMessages.GetValueOrDefault(r)}";
        if (n.Kind == "tree") key += "|" + TreeVersion;
        foreach (var stale in _kept.Keys.Where(k => k.StartsWith($"{n.Id}|", StringComparison.Ordinal) && k != key).ToList())
        {
            if (_kept.Remove(stale, out var gone) && _hosts.Remove(gone, out var oldHost)) oldHost.Child = null;
        }
        if (!_kept.TryGetValue(key, out var el))
        {
            el = make();
            _kept[key] = el;
        }
        // Every draw gives a kept control a new holder and empties the old one first. Finding the old parent through
        // the tree missed a control left in the previous draw's split grid (q-plug08w8: 0x800F1000 "already the child
        // of another element" in Split on draw 4); the holder we made ourselves is always known.
        if (_hosts.TryGetValue(el, out var previous)) previous.Child = null;
        Detach(el);
        var host = new Border { Child = el };
        _hosts[el] = host;
        return host;
    }

    private readonly Dictionary<FrameworkElement, Border> _hosts = [];

    private static void Detach(FrameworkElement el)
    {
        switch (VisualTreeHelper.GetParent(el))
        {
            case Panel p: p.Children.Remove(el); break;
            case Border b when b.Child == el: b.Child = null; break;
            case ContentPresenter cp when cp.Content == el: cp.Content = null; break;
        }
        if (el.Parent is ContentControl cc && cc.Content == el) cc.Content = null;
        if (el.Parent is Border pb && pb.Child == el) pb.Child = null;
        if (el.Parent is Panel pp) pp.Children.Remove(el);
    }

    /// <summary>A navigator pane (a tree first in a side-by-side split, PostgreSQL's) starts at this width; the
    /// splitter keeps the user's width for the life of the tab, as the Mac's HSplitView does.</summary>
    private const double NavigatorWidth = 300, NavigatorMinWidth = 200, NavigatorMaxWidth = 520;

    private Grid Split(Node n, IReadOnlyList<Node> list, bool vertical)
    {
        var kids = PluginViewModel.Kids(n.Id, list).ToList();
        if (!vertical && kids.Count == 2 && kids[0].Kind == "tree") return NavigatorSplit(n.Id, kids, list);
        if (vertical && kids.Count == 2) return RowSplit(n.Id, kids, list);
        var g = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        var i = 0;
        foreach (var k in PluginViewModel.Kids(n.Id, list))
        {
            var el = Element(k, list);
            if (vertical) { g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); Grid.SetRow(el, i++); }
            else { g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); Grid.SetColumn(el, i++); }
            g.Children.Add(el);
        }
        return g;
    }

    /// <summary>The navigator's width and whether it is hidden, per node, kept for the app's run (as the main
    /// window's sidebar width is), so a new tab opens as the last one was left.</summary>
    private static readonly Dictionary<int, double> s_splitWidths = [];
    private static readonly HashSet<int> s_splitHidden = [];
    private const double NavigatorBarWidth = 40;

    /// <summary>Two panes one above the other with a draggable bar between them (audit U83); the top pane's height is
    /// kept for the app's run, as the navigator's width is.</summary>
    private Grid RowSplit(int id, List<Node> kids, IReadOnlyList<Node> list)
    {
        var top = new RowDefinition { Height = s_splitWidths.TryGetValue(id, out var h) ? new GridLength(h) : new GridLength(1, GridUnitType.Star), MinHeight = RowSplitMin };
        var g = new Grid { RowDefinitions = { top, new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = RowSplitMin } } };
        var upper = Element(kids[0], list);
        var lower = Element(kids[1], list);
        var bar = new PaneSplitter { Row = top, Height = Ui.Double("SplitterWidth"), MinValue = RowSplitMin, MaxValue = RowSplitMax, DefaultValue = RowSplitDefault };
        AutomationProperties.SetName(bar, "Pane height");
        AutomationProperties.SetAutomationId(bar, $"plugin-split-{id}");
        bar.WidthCommitted += (_, _) => s_splitWidths[id] = top.ActualHeight;
        Grid.SetRow(bar, 1);
        Grid.SetRow(lower, 2);
        g.Children.Add(upper);
        g.Children.Add(bar);
        g.Children.Add(lower);
        return g;
    }

    private const double RowSplitMin = 120, RowSplitMax = 2000, RowSplitDefault = 320;

    private Grid NavigatorSplit(int id, List<Node> kids, IReadOnlyList<Node> list)
    {
        var g = new Grid();
        var nav = new ColumnDefinition { Width = new GridLength(s_splitWidths.GetValueOrDefault(id, NavigatorWidth)) };
        g.ColumnDefinitions.Add(nav);
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tree = new ScrollViewer
        {
            Content = Element(kids[0], list),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var toggle = new Button { Style = Ui.Style("SubtleButtonStyle"), MinWidth = 32, MinHeight = 32, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAutomationId(toggle, $"plugin-split-toggle-{id}");
        Grid.SetRow(tree, 1);
        var pane = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star) } }, Children = { toggle, tree } };
        var divider = new Border { BorderBrush = Ui.Brush(this, "DividerBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Child = pane };
        var splitter = new PaneSplitter
        {
            Column = nav, Width = Ui.Double("SplitterWidth"),
            MinValue = NavigatorMinWidth, MaxValue = NavigatorMaxWidth, DefaultValue = NavigatorWidth,
        };
        AutomationProperties.SetName(splitter, "Navigator width");
        AutomationProperties.SetAutomationId(splitter, $"plugin-split-{id}");
        splitter.WidthCommitted += (_, _) => s_splitWidths[id] = nav.ActualWidth;
        void Show()
        {
            var hidden = s_splitHidden.Contains(id);
            tree.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            splitter.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            nav.Width = new GridLength(hidden ? NavigatorBarWidth : s_splitWidths.GetValueOrDefault(id, NavigatorWidth));
            toggle.Content = Ui.Icon(hidden ? "GlyphPaneRight" : "GlyphPaneLeft", "SmallIconSize");
            toggle.HorizontalAlignment = hidden ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            var name = hidden ? "Show navigator" : "Hide navigator";
            AutomationProperties.SetName(toggle, name);
            ToolTipService.SetToolTip(toggle, name);
        }
        toggle.Click += (_, _) =>
        {
            if (!s_splitHidden.Remove(id)) { s_splitWidths[id] = nav.ActualWidth; s_splitHidden.Add(id); }
            Show();
        };
        Show();
        var main = Element(kids[1], list);
        main.Margin = new Thickness(Ui.Double("Space8"), 0, 0, 0);
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(main, 2);
        g.Children.Add(divider);
        g.Children.Add(splitter);
        g.Children.Add(main);
        return g;
    }

    private (int Id, SqlEditor Editor)? _runEditor;
    private readonly HashSet<SqlEditor> _traced = [];

    /// <summary>With BASTION_KEY_TRACE=1 (test runs only), logs each key event an element sees, handled or not.</summary>
    internal static void TraceKeys(UIElement el, string where)
    {
        if (!TestHooks.KeyTrace) return;
        static string Mods() => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ? "ctrl" : "-";
        el.AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) => AppLog.Info($"Key trace: {where} preview {e.Key} {Mods()} handled {e.Handled}")), handledEventsToo: true);
        el.AddHandler(KeyDownEvent, new KeyEventHandler((_, e) => AppLog.Info($"Key trace: {where} down {e.Key} {Mods()} handled {e.Handled}")), handledEventsToo: true);
    }

    private void OnRunKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled && !(e.Key == VirtualKey.Enter || e.Key == VirtualKey.F5)) return;
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (e.Key == VirtualKey.Enter) AppLog.Info($"Plugin view: Enter in tab, ctrl {ctrl}, editor {(_runEditor is null ? "none" : "yes")}");
        if (!(e.Key == VirtualKey.F5 || (e.Key == VirtualKey.Enter && ctrl))) return;
        if (_runEditor is not { } r || r.Editor.XamlRoot is null) { AppLog.Info("Plugin view: run key, no editor in the tree"); return; }
        AppLog.Info($"Plugin view: run key sends run to node {r.Id} ({r.Editor.Text.Length} chars)");
        e.Handled = true;
        _model.RunInput(r.Id, r.Editor.Text);
    }

    private readonly Dictionary<int, int> _tabPick = [];
    private int? _tabClicked;

    private StackPanel Tabs(Node n, IReadOnlyList<Node> list)
    {
        var tabs = PluginViewModel.Kids(n.Id, list).ToList();
        var bar = new SelectorBar();
        AutomationProperties.SetName(bar, "Plugin tabs");
        var pick = Math.Clamp(_tabPick.GetValueOrDefault(n.Id), 0, Math.Max(0, tabs.Count - 1));
        for (var i = 0; i < tabs.Count; i++)
        {
            var title = (tabs[i].Value as JsonValue)?.TryGetValue<string>(out var t) == true ? t : "";
            bar.Items.Add(new SelectorBarItem { Text = title, IsSelected = i == pick });
        }
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        if (tabs.Count > 0) host.Content = Children(tabs[pick].Id, list, vertical: true);
        var id = n.Id;
        // A pick redraws the view, so the clicked bar is replaced. Focus fell to the new bar as keyboard focus and drew
        // the black focus box round the tab (owner, 2026-11-28); give the new bar pointer focus, which draws none.
        if (_tabClicked == id)
        {
            _tabClicked = null;
            bar.Loaded += (_, _) => { if (bar.SelectedItem is SelectorBarItem picked) picked.Focus(FocusState.Pointer); };
        }
        bar.SelectionChanged += (s, _) =>
        {
            var i = s.Items.IndexOf(s.SelectedItem);
            if (i < 0 || i == _tabPick.GetValueOrDefault(id)) return;
            _tabPick[id] = i;
            _tabClicked = id;
            Redraw();
        };
        return new StackPanel { Spacing = 8, Children = { bar, host } };
    }

    private static bool InBar(Node n, IReadOnlyList<Node> list) => list.FirstOrDefault(p => p.Id == n.Parent)?.Kind == "toolbar";

    /// <summary>A field in a toolbar has no header above it (headers pushed the switch and number boxes off the button
    /// row's centre line): its label sits to its left, as the Mac's toolbar fields, and the control keeps the node's
    /// automation id and the label as its name. Elsewhere the control is returned as it is, with its header.</summary>
    private FrameworkElement Field(int id, JsonObject rec, Control control)
    {
        if (control.Tag as string != InlineTag) return control;
        var label = PluginViewModel.Str(rec, "label") ?? "";
        if (control is TextBox search && IsSearchField(rec)) return SearchField(id, label, search);
        AutomationProperties.SetAutomationId(control, $"plugin-node-{id}");
        AutomationProperties.SetName(control, label);
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        AutomationProperties.SetAccessibilityView(text, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        control.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnSpacing = Ui.Double("Space8"), VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(control, 1);
        row.Children.Add(text);
        row.Children.Add(control);
        AutomationProperties.SetAutomationId(row, $"plugin-field-{id}");
        return row;
    }

    /// <summary>A toolbar's one-line Filter or Search field draws search-style: no label beside it, a leading icon
    /// inside, the placeholder, Enter applies and the clear button applies the empty text (owner, #1578).</summary>
    private static bool IsSearchField(JsonObject rec) =>
        !(PluginViewModel.Bool(rec, "multi-line") ?? false) && PluginViewModel.Str(rec, "label") is "Filter" or "Search";

    private const double SearchIconInset = 10, SearchTextInset = 34;

    private Grid SearchField(int id, string label, TextBox tb)
    {
        AutomationProperties.SetAutomationId(tb, $"plugin-node-{id}");
        AutomationProperties.SetName(tb, label);
        tb.VerticalAlignment = VerticalAlignment.Center;
        tb.Padding = new Thickness(SearchTextInset, 5, 6, 6);
        tb.TextChanged += (_, _) => { if (tb.Text.Length == 0) _model.TextInput(id, ""); };
        var icon = Ui.Icon("GlyphSearch", "SmallIconSize");
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(SearchIconInset, 0, 0, 0);
        icon.IsHitTestVisible = false;
        icon.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
        AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { tb, icon } };
        AutomationProperties.SetAutomationId(g, $"plugin-field-{id}");
        return g;
    }

    private const string InlineTag = "inline";
    /// <summary>Room for a five-digit value and the compact spin buttons.</summary>
    private const double InlineNumberMinWidth = 96;

    private TextBox TextField(int id, JsonObject rec, bool inline = false)
    {
        var multi = PluginViewModel.Bool(rec, "multi-line") ?? false;
        var tb = new TextBox
        {
            Tag = inline ? InlineTag : null,
            Header = inline ? null : PluginViewModel.Str(rec, "label"),
            Text = PluginViewModel.Str(rec, "value") ?? "",
            PlaceholderText = PluginViewModel.Str(rec, "placeholder") ?? "",
            AcceptsReturn = multi,
            TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multi ? 80 : 0,
        };
        // Enter sends (Ctrl+Enter in a multi-line field), as the Mac's onSubmit; leaving the field sends too.
        tb.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            if (multi && !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            _model.TextInput(id, tb.Text);
        };
        var sent = tb.Text;
        tb.LostFocus += (_, _) => { if (tb.Text != sent) { sent = tb.Text; _model.TextInput(id, tb.Text); } };
        return tb;
    }

    private NumberBox NumberField(int id, JsonObject rec, bool inline = false)
    {
        var nb = new NumberBox { Tag = inline ? InlineTag : null, Header = inline ? null : PluginViewModel.Str(rec, "label"), Value = PluginViewModel.Num(rec, "value") ?? 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        if (inline) nb.MinWidth = InlineNumberMinWidth;
        nb.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) _model.NumberInput(id, e.NewValue); };
        return nb;
    }

    private ComboBox Choice(int id, JsonObject rec, bool inline = false)
    {
        var cb = new ComboBox { Tag = inline ? InlineTag : null, Header = inline ? null : PluginViewModel.Str(rec, "label") };
        foreach (var o in rec["options"] as JsonArray ?? []) cb.Items.Add(o is JsonValue v && v.TryGetValue<string>(out var s) ? s : "");
        cb.SelectedIndex = PluginViewModel.Int(rec, "selected") ?? -1;
        cb.SelectionChanged += (_, _) => { if (cb.SelectedIndex >= 0) _model.ChoiceInput(id, cb.SelectedIndex); };
        return cb;
    }

    private ToggleSwitch Toggle(int id, JsonObject rec, bool inline = false)
    {
        var ts = new ToggleSwitch { Header = PluginViewModel.Str(rec, "label"), IsOn = PluginViewModel.Bool(rec, "value") ?? false };
        if (inline)
        {
            // The label is beside it; no On/Off text, so the switch is as wide as its track.
            ts.Tag = InlineTag;
            ts.Header = null;
            ts.OnContent = null;
            ts.OffContent = null;
            ts.MinWidth = 0;
        }
        ts.Toggled += (_, _) => _model.ToggleInput(id, ts.IsOn);
        return ts;
    }

    /// <summary>The stand-alone SQL editor (PLUG-06c-WIN) on a code-editor node: Ctrl+Enter / F5 sends <c>run</c>,
    /// completions come from the plugin (<c>completions</c> → <c>provide-completions</c>), ranked by the core.</summary>
    private Grid CodeEditor(int id, JsonObject rec)
    {
        var editor = new SqlEditor(PluginViewModel.Str(rec, "language") ?? "sql")
        {
            Text = PluginViewModel.Str(rec, "text") ?? "",
            IsReadOnly = PluginViewModel.Bool(rec, "read-only") ?? false,
            MinHeight = 160,
        };
        editor.RunRequested += text => _model.RunInput(id, text);
        editor.CompletionSource = (text, ctx) => _model.AskCompletions(id, text, ctx.CharOffset);
        // The keys hint belongs to an editor that runs; a read-only one (Docker's Logs, PostgreSQL's DDL) has none.
        var hint = Ui.Text(editor.IsReadOnly ? "" : "Ctrl+Space completions · Ctrl+/ comment · Ctrl+Enter run", "CaptionTextStyle");
        if (editor.IsReadOnly)
        {
            hint.Visibility = Visibility.Collapsed;
            // A read-only plain-text log opens at its end, where its newest lines are; code (PostgreSQL's DDL) at its top.
            if ((PluginViewModel.Str(rec, "language") ?? "sql") == "text") editor.Loaded += (_, _) => editor.ScrollToEnd();
        }
        hint.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
        hint.TextTrimming = TextTrimming.CharacterEllipsis;
        var g = new Grid { RowSpacing = 4, MinHeight = 200 };
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.Children.Add(editor);
        Grid.SetRow(hint, 1);
        g.Children.Add(hint);
        // Ctrl+Enter runs the view's editable editor; a read-only one (PostgreSQL's DDL) never takes its place.
        if (!editor.IsReadOnly) _runEditor = (id, editor);
        if (!_traced.Contains(editor)) { _traced.Add(editor); TraceKeys(editor, "editor"); }
        return g;
    }

    private StackPanel Table(int id, JsonObject rec)
    {
        var columnRecs = ColumnsOf(rec);
        var columns = columnRecs.Select(c => PluginViewModel.Str(c, "title") ?? "").ToList();
        var rows = _model.Rows.GetValueOrDefault(id);
        var panel = new StackPanel { Spacing = 4 };
        var sample = (rows ?? []).Take(PluginTableFit.FitRows).ToList();
        // Room for a cell's status dot or meter before its text (design audit U75).
        var lead = Enumerable.Range(0, columns.Count).Select(i => sample.Select(r => i < r.Count ? PluginDashboardParts.LeadWidth(r[i]) : 0).DefaultIfEmpty(0).Max()).ToList();
        var sampleTexts = sample.Select(r => (IReadOnlyList<string>)r.Select(PluginViewModel.CellText).ToList()).ToList();
        var widths = Measured(columns, sampleTexts, PluginTableFit.Widths(columns, sampleTexts, lead), lead);
        var numeric = PluginTableFit.NumericColumns(columns.Count, rows ?? []);
        // As the Mac grid (#1578): each column as wide as its content, the last one takes the rest, numbers
        // right-aligned under right-aligned titles, a hairline under each row (no column rules or bands); sortable titles.
        var headerRule = SortableHeader(id, columnRecs, widths, numeric);
        // Rows are selectable (PLUG-PVE-02): the selection's row keys go to the plugin. Shift/Ctrl-click selects several
        // (Save as Connection on many guests, plugin API 1.6), as the Mac table does. The rows use the same inset and
        // column widths as the header, so titles sit over their cells (owner, 2026-11-28), and a compact height.
        var list = new ListView { SelectionMode = ListViewSelectionMode.Extended, MaxHeight = 480, ItemContainerStyle = CompactRowStyle() };
        AccentSelection(list);
        foreach (var r in rows ?? [])
        {
            var g = GridRow(widths);
            for (var i = 0; i < Math.Min(r.Count, Math.Max(columns.Count, 1)); i++)
            {
                var cell = PluginDashboardParts.Cell(this, r[i]);
                // Numbers read right-aligned in tabular digits, so they line up (audit U83).
                if (i < numeric.Length && numeric[i])
                {
                    cell.HorizontalAlignment = HorizontalAlignment.Right;
                    if (cell is TextBlock tb) Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(tb, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
                }
                AddGridCell(g, cell, i, widths.Length);
            }
            if (PluginViewModel.IsDimmed(r)) g.Opacity = 0.5;
            // V13 plugin pass: a hairline under each row instead of alternating bands, as the Mac table; the list item
            // stays the row, for selection and UI tests.
            list.Items.Add(new Border { BorderBrush = Ui.Brush(this, "DividerBrush"), BorderThickness = Ui.Thickness("BottomDividerThickness"), Child = g });
        }
        list.SelectionChanged += (_, _) => _model.SelectRows(id, list.SelectedItems.Select(i => list.Items.IndexOf(i)).Where(i => i >= 0).ToList());
        AutomationProperties.SetName(list, "Plugin table");
        AutomationProperties.SetAutomationId(list, $"plugin-table-{id}");
        // Wide results scroll sideways together with their header.
        panel.Children.Add(Sideways(headerRule, list, widths));
        if (_model.Totals.TryGetValue(id, out var total) && (rows?.Count ?? 0) < total)
        {
            var more = new Button { Content = "More Rows" };
            var have = rows?.Count ?? 0;
            more.Click += (_, _) => _model.AskRows(id, have);
            panel.Children.Add(more);
        }
        // Audit U3: an empty table says so instead of leaving a blank body.
        if (rows is { Count: 0 } && !_model.TableMessages.ContainsKey(id)) panel.Children.Add(EmptyLine(id));
        if (_model.TableMessages.TryGetValue(id, out var refused))
        {
            var msg = Ui.Text(refused, "BodyTextStyle");
            msg.TextWrapping = TextWrapping.Wrap;
            msg.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
            AutomationProperties.SetAutomationId(msg, "plugin-table-message");
            panel.Children.Add(msg);
        }
        else if (rows is null) _model.AskRows(id, 0);
        return panel;
    }

    /// <summary>Left and right inset of a table row, header included.</summary>
    private const double TableCellInset = 8;
    /// <summary>A grid row: every column at its fitted width, the last one also taking the spare width.</summary>
    private static Grid GridRow(double[] widths)
    {
        var g = new Grid { ColumnSpacing = 0, MinHeight = Ui.Double("TableRowHeight") };
        for (var i = 0; i < widths.Length; i++)
            g.ColumnDefinitions.Add(i == widths.Length - 1
                ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = widths[i] }
                : new ColumnDefinition { Width = new GridLength(widths[i]) });
        return g;
    }

    /// <summary>A cell with room on both sides and a rule on its right, except in the last column.</summary>
    private void AddGridCell(Grid g, FrameworkElement e, int col, int count)
    {
        var box = new Border
        {
            Child = e,
            Padding = new Thickness(GridCellPad, 0, GridCellPad, 0),
            // V13 plugin pass (owner: "looks like a table with the lines"): no rule between columns, as the Mac table.
        };
        e.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(box, col);
        g.Children.Add(box);
    }

    private const double GridCellPad = 6;

    /// <summary>The selected row takes the accent fill (stack run: the default grey barely showed beside the row bands,
    /// which are translucent, so the accent shows through them too). Tables and tree tables alike.</summary>
    private static void AccentSelection(ListView list)
    {
        foreach (var (key, brush) in new[]
        {
            ("ListViewItemBackgroundSelected", "SystemControlHighlightListAccentLowBrush"),
            ("ListViewItemBackgroundSelectedPointerOver", "SystemControlHighlightListAccentMediumBrush"),
            ("ListViewItemBackgroundSelectedPressed", "SystemControlHighlightListAccentHighBrush"),
        })
            list.Resources[key] = Application.Current.Resources[brush];
    }

    private static Style CompactRowStyle()
    {
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(TableCellInset, 0, TableCellInset, 0)));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, Ui.Double("TableRowHeight")));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        return style;
    }

    private static void AddCell(Grid g, FrameworkElement e, int col)
    {
        Grid.SetColumn(e, col);
        g.Children.Add(e);
    }

    /// <summary>Bumped when any tree's children arrive, so kept trees redraw.</summary>
    private int TreeVersion => _model.ChildrenVersion;

    private StackPanel Tree(int id, string? parent, IReadOnlyList<string> columns)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(parent is null ? 0 : 16, 0, 0, 0) };
        // A tree with columns is a tree table: a header over the first level, the item's cells beside its label.
        if (parent is null && columns.Count > 1)
        {
            var head = TreeGrid(columns.Count);
            for (var i = 0; i < columns.Count; i++)
            {
                var t = Ui.Text(columns[i], "CaptionTextStyle");
                t.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
                t.Margin = new Thickness(i == 0 ? 8 : 0, 0, 0, 0);
                AddCell(head, t, i);
            }
            panel.Children.Add(head);
        }
        var items = _model.Children(id, parent);
        if (items is null) { _model.AskChildren(id, parent); return panel; }
        foreach (var item in items)
        {
            var key = PluginViewModel.Str(item, "key") ?? "";
            var label = PluginViewModel.Str(item, "label") ?? key;
            if (PluginViewModel.Bool(item, "has-children") ?? false)
            {
                var open = _openTree.Contains(PluginViewModel.ChildKey(id, key));
                var b = new Button
                {
                    Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Ui.Icon(open ? "GlyphChevronDown" : "GlyphChevronRight", "SmallIconSize"), new TextBlock { Text = label } } },
                    Style = Ui.Style("SubtleButtonStyle"),
                    MinHeight = 24,
                };
                AutomationProperties.SetName(b, label);
                var k = key;
                b.Click += (_, _) =>
                {
                    var ck = PluginViewModel.ChildKey(id, k);
                    if (!_openTree.Remove(ck)) _openTree.Add(ck);
                    _model.SelectTreeItem(id, k);   // a click also selects it (PostgreSQL's Object tab)
                    _model.TouchChildren();
                };
                AttachMenu(b, id, key, item);
                panel.Children.Add(TreeRow(id, key, b, item, columns.Count));
                if (open) panel.Children.Add(Tree(id, key, columns));
            }
            else
            {
                // A leaf is a row the user can click to select (the plugin shows its details).
                var leaf = new Button
                {
                    Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
                    Style = Ui.Style("SubtleButtonStyle"),
                    MinHeight = 24,
                    Margin = new Thickness(columns.Count > 1 ? 0 : 20, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                AutomationProperties.SetName(leaf, label);
                var lk = key;
                leaf.Click += (_, _) => { _model.SelectTreeItem(id, lk); _model.TouchChildren(); };
                AttachMenu(leaf, id, key, item);
                panel.Children.Add(TreeRow(id, key, leaf, item, columns.Count));
            }
        }
        return panel;
    }

    /// <summary>The label column is twice as wide as each value column.</summary>
    private static Grid TreeGrid(int columns)
    {
        var g = new Grid { ColumnSpacing = 8 };
        for (var i = 0; i < columns; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i == 0 ? 2 : 1, GridUnitType.Star) });
        return g;
    }

    /// <summary>One tree item: its label button, then its cells under the columns; the selected item is highlighted.</summary>
    private FrameworkElement TreeRow(int id, string key, Button label, JsonObject item, int columns)
    {
        FrameworkElement row = label;
        if (columns > 1)
        {
            var g = TreeGrid(columns);
            AddCell(g, label, 0);
            var cells = item["cells"] as JsonArray ?? [];
            for (var i = 1; i < columns && i - 1 < cells.Count; i++) AddCell(g, PluginDashboardParts.Cell(this, PluginViewModel.Cell(cells[i - 1] as JsonObject)), i);
            row = g;
        }
        var selected = _model.TreeSelected.GetValueOrDefault(id) == key;
        return new Border
        {
            Child = row,
            CornerRadius = new CornerRadius(4),
            Background = selected ? Ui.Brush(this, "SubtleFillColorSecondaryBrush") : null,
        };
    }

    /// <summary>The tree item's menu from the plugin, as a right-click flyout (Mac: contextMenu, #1380).</summary>
    private void AttachMenu(FrameworkElement target, int id, string key, JsonObject item)
    {
        if (item["menu"] is not JsonArray menu || menu.Count == 0) return;
        var flyout = new MenuFlyout();
        var items = menu.OfType<JsonObject>().Select(m => (Id: PluginViewModel.Str(m, "id") ?? "", Title: PluginViewModel.Str(m, "title") ?? PluginViewModel.Str(m, "id") ?? ""));
        foreach (var mi in PluginMenuIcons.Build(items, mid => _model.MenuInput(id, key, mid))) flyout.Items.Add(mi);
        target.ContextFlyout = flyout;
    }

    private readonly HashSet<string> _openTree = [];
}

/// <summary>Posts to the UI thread; a post after the window closed is dropped.</summary>
internal readonly struct DispatcherQueueSafe(Microsoft.UI.Dispatching.DispatcherQueue q)
{
    // An exception that leaves a DispatcherQueue callback is not routed to Application.UnhandledException: the process
    // fails fast (0xc000027b, PLUG-08-WIN q-plug08w6/w7, no crash.log). Log it with its stack instead; the tab stays.
    public void Post(Action a) => q.TryEnqueue(() =>
    {
        try { a(); }
        catch (Exception ex) { AppLog.Warn($"Plugin view: UI step failed ({ex.GetType().Name}): {ex}"); }
    });
}
