using System.Runtime.InteropServices;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Bastion.Shell;

// Settings (core/src/settings.rs over C ABI 16): categories, rows and search come from the core registry, the values from
// settings.json next to the library, the same file and rules as the macOS Settings window. The page shows only what the
// Windows app honours (NotOnWindows lists the rest, FEATURE_MATRIX.md says why). Also here: the Credential Manager window's page,
// Lock Credentials and idle auto-lock, and the configurable shortcuts (shortcuts.json) with their dispatcher.
public sealed partial class MainWindow
{
    /// <summary>Settings the core lists that Windows does not apply yet; hidden rather than shown and ignored.</summary>
    private static readonly HashSet<string> NotOnWindows = [];

    /// <summary>Settings whose core text names a macOS feature, worded for Windows.</summary>
    private static readonly Dictionary<string, (string Label, string Help)> WindowsWording = new()
    {
        // Audit row 54: the Mac calls the app's own scale "Interface size" and puts it first on Appearance.
        ["appearance.zoom"] = ("Interface size", "Text and controls of the app. Ctrl+= and Ctrl+- zoom the session instead."),
        ["terminal.osc52"] = ("Remote clipboard copy (OSC 52)", "Programs on a server may put text on this PC's clipboard; they can never read it. A managed policy can turn this off."),
    };

    private static SettingDefDto ForWindows(SettingDefDto d) => WindowsWording.TryGetValue(d.Id, out var w) ? d with { Label = w.Label, Help = w.Help } : d;

    /// <summary>Commands the dispatcher below runs; the Keyboard page lists only these.</summary>
    private static readonly HashSet<string> WindowsCommands =
    [
        "add", "new-folder", "local-shell", "focus-search", "toggle-library", "toggle-inspector", "credential-manager", "lock-credentials", "activity", "audit-log",
        "default-action", "split-right", "split-down", "next-tab", "previous-tab", "tab-overview", "all-tabs", "focus-pane-left", "focus-pane-right",
        "focus-pane-up", "focus-pane-down", "next-pane", "previous-pane", "save-workspace", "workspace-manager", "quick-connect", "palette",
        "ui-zoom-in", "ui-zoom-out", "ui-zoom-reset", "zoom-in", "zoom-out", "zoom-reset", "find", "find-next", "find-previous", "copy", "paste", "clear-scrollback", "previous-prompt", "next-prompt",
        "close-pane", "send-break",
        "tab:1", "tab:2", "tab:3", "tab:4", "tab:5", "tab:6", "tab:7", "tab:8", "tab:9",
    ];

    private const string LibraryAutoHideSetting = "tree.auto-hide";
    private const string FullScreenDockSetting = "tree.full-screen-dock";

    private SettingsClient? _settings;
    private ShortcutsClient? _shortcuts;
    /// <summary>Command id → Windows chord (<c>ctrl+shift+p</c>), for the dispatcher and the tooltips.</summary>
    private Dictionary<string, string> _keys = new();
    private DispatcherQueueTimerHolder? _idle;
    private string _settingsQuery = "";
    private string _settingsCategory = "general";
    private bool _pluginsLoadedInSettings;
    private string _pageKind = "";

    private string ConfigDir => Path.GetDirectoryName(Path.GetFullPath(_personal.Path))!;

    private string SettingsPath => Path.Combine(ConfigDir, "settings.json");
    private SettingsClient Settings => _settings ??= SettingsClient.Open(SettingsPath);

    private ShortcutsClient Shortcuts => _shortcuts ??= ShortcutsClient.Open(Path.Combine(ConfigDir, "shortcuts.json"));

    /// <summary>Read the settings and shortcuts at startup and apply what Windows honours. A damaged file is reported once.</summary>
    private void InitSettings()
    {
        try
        {
            if (!_demo) ApplyAppearanceMode(Settings.Get("appearance.mode"));
            ApplyAppearance();
            _idle = new DispatcherQueueTimerHolder(DispatcherQueue, TimeSpan.FromSeconds(30), CheckIdleLock);
        }
        catch (BastionException ex)
        {
            ApplyHeader(); // unreadable settings: the header still needs its first layout
            LogStartupError("settings", ex);
            DispatcherQueue.TryEnqueue(() => _ = ShowModal("Settings could not be read", ErrorText(ex.Message + " Defaults are used until the file is fixed or removed."), primary: "OK", cancel: null));
        }
        ReloadShortcuts();
    }

    /// <summary>
    /// Write a start-up error to startup-errors.log beside the settings file (and the start-up probe), so a caught
    /// error is never silent. Only the error's type and message: settings errors carry no secrets.
    /// </summary>
    private void LogStartupError(string where, Exception ex)
    {
        StartupProbe.Mark($"error-{where}");
        try { File.AppendAllText(Path.Combine(ConfigDir, "startup-errors.log"), $"{DateTime.Now:O} {where}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}"); }
        catch (Exception io) when (io is IOException or UnauthorizedAccessException) { /* the dialog still reports it */ }
    }

    private void ReloadShortcuts()
    {
        try { _keys = Shortcuts.List().Where(s => s.Chord is not null && WindowsCommands.Contains(s.Id)).ToDictionary(s => s.Id, s => s.Chord!); }
        catch (BastionException) { _keys = new(); }
        // WIN-STARTUP: the toolbar is collapsed until after the first frame, so its tooltips are set then
        // (StartDeferredServices); a later shortcut change sets them again here.
        if (_toolbarTipsReady) ApplyToolbarTips();
        // The empty state's hints show the keys as configured; a command without a shortcut drops its line.
        foreach (var (label, keys, id) in new[] { (HintNewConnection, HintNewConnectionKeys, "add"), (HintQuickConnect, HintQuickConnectKeys, "quick-connect"), (HintPalette, HintPaletteKeys, "palette"), (HintNewFolder, HintNewFolderKeys, "new-folder") })
        {
            keys.Text = ShortcutText(id) ?? "";
            label.Visibility = keys.Visibility = keys.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private bool _toolbarTipsReady;

    /// <summary>Toolbar tooltips and accelerator names with the keys as configured.</summary>
    private void ApplyToolbarTips()
    {
        _toolbarTipsReady = true;
        void Tip(Button b, string label, string id)
        {
            var keys = ShortcutText(id);
            var tip = keys is null ? label : $"{label} ({keys})";
            ToolTipService.SetToolTip(b, tip);
            AutomationProperties.SetHelpText(b, tip); // screen readers and UI tests read the tip without a hover popup
            AutomationProperties.SetAcceleratorKey(b, keys?.Replace("Ctrl", "Control") ?? "");
        }
        Tip(NewTerminalButton, "New terminal: local shell", "local-shell");
    }

    /// <summary>
    /// Toolbar labels: shown while every button fits with its label, icons only (with tooltips) once the window is too
    /// narrow, so the toolbar never runs under More options.
    /// </summary>
    private bool _toolbarFitPending;

    /// <summary>
    /// Called from SizeChanged and LayoutUpdated: the fit pass changes visibility and moves the tab bar, which inside the
    /// same layout pass can feed back (LayoutCycleException at some window widths). Run it once, after this pass.
    /// </summary>
    private void UpdateToolbarLabels()
    {
        if (_toolbarFitPending) return;
        _toolbarFitPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _toolbarFitPending = false;
            if (!_windowClosed) UpdateToolbarLabelsNow();
        });
    }

    private void UpdateToolbarLabelsNow()
    {
        if (_titleBar is null) return; // built after the first frame, which runs this again (WIN-COLD-LIGHT)
        Toolbar.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        // The tab bar shares the title bar: labels show only while the actions still leave it TabBarMinWidth.
        // What the tab bar needs in the title bar: its own buttons plus one tab (never less than TabBarMinWidth). The
        // same rule as CheckTabBarRoom, so the two never disagree and bounce the tab bar between rows.
        // Labels give way to tabs: room for the open tabs as they are (up to three tab widths), not just one, so a few
        // short tabs and a group chip never scroll off at 1280 px while labels are shown.
        TabStrip.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var tabsWanted = Math.Max(Ui.Double("TabMinWidth"), Math.Min(TabStrip.DesiredSize.Width, 3 * Ui.Double("TabMaxWidth")));
        var tabBarNeed = Math.Max(Ui.Double("TabBarMinWidth"), TabBarFixedWidth() + tabsWanted);
        var fits = ToolbarActionsWidth() + tabBarNeed <= RootGrid.ActualWidth;
        // Icons only: the tab bar stays in the title bar while its buttons and one tab still fit beside them, and
        // never moves back up until the window is wider than where it last had to drop (the post-layout check).
        var tabsFit = (fits || ToolbarActionsWidth() + TabBarFixedWidth() + ActiveTabRoom() <= RootGrid.ActualWidth) && RootGrid.ActualWidth > _tabBarDroppedAt;
        PlaceTabBar(tabsFit);
        if (tabsFit) _tabBarDroppedAt = 0;
        MoreQuickConnect.Visibility = Visibility.Collapsed; // W20: Quick Connect lives in Go to… (and its shortcut)
        MorePalette.Visibility = Visibility.Visible; // also in the menu and on Ctrl+Shift+P. The title bar palette button (PaletteButton) follows the Mac, which added it 2026-11-17 after the 2026-11-15 note (parity row 22)
    }

    private double _tabBarDroppedAt;

    private bool _tabBarDropPending;

    /// <summary>
    /// After layout: if the tabs really got less than one tab's width (fonts, zoom or a long caption inset the measure
    /// missed), drop the tab bar to its own row and remember the width, so it does not bounce back on the next pass.
    /// </summary>
    /// <summary>
    /// Room the title-bar tab area needs: one tab, plus the active tab's group chip (arranged width only, so safe on
    /// LayoutUpdated). Without the chip the strip kept one tab in the title row and scrolled its chip out of view at 800 px
    /// (WIN-MAC-LAYOUT, runner 1); now the tab bar takes its own row instead and the chip stays whole.
    /// </summary>
    private double ActiveTabRoom() =>
        Ui.Double("TabMinWidth") + (_active?.Group is { } g && _chips.TryGetValue(g, out var chip) ? chip.ActualWidth : 0);

    private void CheckTabBarRoom()
    {
        if (_tabBarDropPending || !_tabBarInTitleRow || VerticalTabs || TabBar.ActualWidth <= 0) return;
        // Runs on LayoutUpdated: read arranged sizes only. Measuring the live tab bar here (as TabBarFixedWidth does)
        // flips the tab scroller's desired size every pass and WinUI throws LayoutCycleException (found with
        // BASTION_LAYOUT_TRACE=1 at 640-1024 px). TabArea is what is left for the tabs after the tab bar's buttons.
        if (_tabs.Count == 0 || TabAreaAvailableWidth() + 0.5 >= ActiveTabRoom()) return;
        _tabBarDroppedAt = RootGrid.ActualWidth;
        _tabBarDropPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _tabBarDropPending = false;
            if (!_windowClosed && _tabBarInTitleRow) PlaceTabBar(inTitleBar: false);
        });
    }

    /// <summary>"Ctrl+Shift+P" for a command, or null when it has no shortcut.</summary>
    private string? ShortcutText(string id) => _keys.TryGetValue(id, out var c) ? Chords.Display(c) : null;

    // ---- Shortcut dispatcher ----

    /// <summary>
    /// Run the command whose configured chord this key press is. In a focused terminal, Ctrl with a letter, [, \ or ] and
    /// nothing else stays with the program (Ctrl+D, Ctrl+L, Ctrl+] mean something to shells and telnet), as in Windows
    /// Terminal; Ctrl with a digit, = or - is free for tabs and zoom.
    /// </summary>
    private bool DispatchShortcut(VirtualKey key, bool ctrl, bool alt, bool shift, bool inTerminal)
    {
        if (ZoomKeypadKey(key, ctrl, alt, shift)) return true;
        if (inTerminal && ctrl && !alt && !shift && Chords.KeyName(key) is { Length: 1 } k && (char.IsAsciiLetter(k[0]) || k is "[" or "\\" or "]")) return false;
        var id = _keys.FirstOrDefault(k => Chords.Matches(k.Value, key, ctrl, alt, shift)).Key;
        return id is not null && RunCommand(id);
    }

    private bool RunCommand(string id)
    {
        var panes = _active?.Panes;
        switch (id)
        {
            case "add": _ = NewConnectionAsync(); return true;
            case "new-folder": _ = NewFolderAsync(); return true;
            case "local-shell": NewLocalShell(); return true;
            case "focus-search": FocusSearch(); return true;
            case "toggle-library": ToggleNav(); return true; // Ctrl+Alt+N (Windows default); docked in full screen it pins the pane
            case "toggle-inspector": ToggleInspector(); return true;
            case "credential-manager": OpenCredentialManager(); return true;
            case "lock-credentials": LockCredentials(); return true;
            case "activity": OpenActivity(); return true;
            case "audit-log": OpenAuditLog(); return true;
            // A plugin tab keeps Ctrl+Enter (its SQL editor runs the query); the library's Connect would re-open the tab
            // and take the focus (PLUG-PG-REDO-WIN, q-pgredo-win4).
            case "default-action" when FindAncestor<PluginTabView>(FocusedElement) is not null: return false;
            case "default-action" when Selected is { } item: _ = DefaultActionAsync(item); return true;
            case "split-right": return SplitActive(SplitAxis.Right) is not null;
            case "split-down": return SplitActive(SplitAxis.Down) is not null;
            case "tab-overview": ToggleTabOverview(); return true;
            // Ctrl+Shift+A in a terminal stays Select All, as in Windows Terminal.
            case "all-tabs" when FindAncestor<TerminalView>(FocusedElement) is null && _tabs.Count > 0: ShowAllTabs(); return true;
            case "next-tab" or "next-tab-alt" when _tabs.Count > 0: CycleTab(1); return true;
            case "previous-tab" or "previous-tab-alt" when _tabs.Count > 0: CycleTab(-1); return true;
            case "focus-pane-left" when panes is not null: return panes.MoveFocus(PaneDirection.Left);
            case "focus-pane-right" when panes is not null: return panes.MoveFocus(PaneDirection.Right);
            case "focus-pane-up" when panes is not null: return panes.MoveFocus(PaneDirection.Up);
            case "focus-pane-down" when panes is not null: return panes.MoveFocus(PaneDirection.Down);
            case "next-pane" or "previous-pane" when panes is { Panes.Count: > 1 }:
                var at = panes.Panes.ToList().IndexOf(panes.Focused);
                panes.Panes[(at + (id == "next-pane" ? 1 : -1) + panes.Panes.Count) % panes.Panes.Count].Focus(FocusState.Keyboard);
                return true;
            case "save-workspace": _ = SaveWorkspaceAsync(); return true;
            case "workspace-manager": OpenWorkspaceManager(); return true;
            // Ctrl+L focuses "Search or connect" (owner 2026-11-15, as on the Mac); the Quick Connect dialog stays in menus and Go to.
            case "quick-connect": ShowQuickConnectFlyout(); return true; // the Mac popover (parity row 63), not the sidebar box
            case "palette": _ = PaletteAsync(); return true;
            // Owner point 13: Ctrl+= / Ctrl+- / Ctrl+0 size the terminal text only; app UI zoom is the Appearance setting.
            case "ui-zoom-in": return Zoom(+1);
            case "ui-zoom-out": return Zoom(-1);
            case "ui-zoom-reset": return Zoom(0);
            case "zoom-in": return Zoom(+1);
            case "zoom-out": return Zoom(-1);
            case "zoom-reset": return Zoom(0);
            case "find" when FocusedPane is { } pane: pane.ShowFind(); return true;
            case "copy" when FocusedPane is { } pane: return pane.CopySelection();
            case "paste" when FocusedPane is { } pane: _ = pane.PasteFromClipboard(); return true;
            case "clear-scrollback" when FocusedPane is { } pane: pane.ClearScrollback(); return true;
            case "previous-prompt" when FocusedPane is { } pane: pane.JumpPrompt(forward: false); return true;
            case "next-prompt" when FocusedPane is { } pane: pane.JumpPrompt(forward: true); return true;
            case "find-next" when FocusedPane is { } pane: pane.FindAgain(forward: true); return true;
            case "find-previous" when FocusedPane is { } pane: pane.FindAgain(forward: false); return true;
            case "select-all" when FocusedPane is { } pane: pane.SelectAll(); return true;
            case "send-break" when FocusedPane is { } pane: pane.SendBreak(); return true;
            case "close-pane" when _active is { Panes: { } closing } tab: _ = RequestClosePane(tab, closing.Focused, FocusState.Keyboard); return true;
            case { } tab when tab.StartsWith("tab:", StringComparison.Ordinal) && int.TryParse(tab[4..], out var n) && n <= _tabs.Count:
                PickTab(_tabs[n - 1]);
                return true;
            default: return false;
        }
    }

    /// <summary>Snapshot mode: a setting's current value.</summary>
    internal string SettingValueForSnapshot(string id) => SettingValue(id);

    /// <summary>Snapshot mode: run a shortcut command as its key would.</summary>
    internal bool RunCommandForSnapshot(string id) => RunCommand(id);

    /// <summary>Snapshot mode: the font size of each tab's first pane, in tab order.</summary>
    internal IReadOnlyList<double> TabFontSizesForSnapshot() => _tabs.Select(t => t.View?.FontSizeForSnapshot ?? 0).ToList();

    /// <summary>The terminal pane of the shown tab that has (or last had) focus.</summary>
    private TerminalView? FocusedPane => _active?.Panes?.Focused;

    /// <summary>
    /// Zoom the shown tab's terminals by one point (0 resets to <c>terminal.font-size</c>). Zoom is per tab and never
    /// saved, as on macOS: other tabs and the setting keep their size.
    /// </summary>
    private bool Zoom(int step)
    {
        if (_active is not { Panes: not null } tab) return false;
        var def = SettingsClient.Definitions().FirstOrDefault(d => d.Id == "terminal.font-size");
        var size = step == 0 ? BaseFontSize(tab) : Math.Clamp(TabFontSize(tab) + step, (double)(def?.Min ?? 9), (double)(def?.Max ?? 24));
        tab.Zoom = size - BaseFontSize(tab);
        foreach (var pane in tab.AllPanes) pane.SetFontSize(size);
        Announce(tab.Zoom == 0 ? "Actual size" : $"Text size {size}");
        return true;
    }

    /// <summary>The setting plus the tab's own zoom.</summary>
    private double TabFontSize(WorkspaceTab tab) => BaseFontSize(tab) + tab.Zoom;

    /// <summary>The connection's <c>terminal_font_size</c>, else the setting.</summary>
    private double BaseFontSize(WorkspaceTab tab) => tab.View?.FontOverride.Size ?? TerminalFontSize;

    /// <summary>The tree's default action: the core's primary entry (Connect / Show Session), or Properties when Settings says so.</summary>
    private async Task DefaultActionAsync(TreeItem item)
    {
        var full = TreeItem.Find(_roots, item.Id) ?? item;
        if (full.Connection is not null && SettingValue("tree.double-click") == "properties") { await PropertiesAsync(full); return; }
        // PLUG-03a: the core's menu has no primary action for a type this build does not know, so Enter and a double
        // click would do nothing. ConnectAsync says why it cannot open.
        if (full.Connection is { IsUnavailable: true }) { await ConnectAsync(full); return; }
        List<MenuItemDto> menu;
        try { menu = _library.Menu(full.Id, Handled, ConnectedIds); }
        catch (BastionException) { return; }
        if (menu.FirstOrDefault(m => m.Primary) is { } primary) await PerformAsync(primary, full);
    }

    private void Tree_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Folders keep the tree's own double-click (open and close); a connection runs the default action.
        // UI-05: a session row does what a single click does (focus its tab), never connects again.
        if (Tree.SelectedItem is TreeItem { IsSession: true } session) { e.Handled = true; InvokeSessionRow(session); return; }
        // PLUG-API-13: a row of a plugin's tree sends its "open" item (Connect); a branch without one opens and closes.
        if (Tree.SelectedItem is TreeItem { IsPluginRow: true } plugin) { if (ActivatePluginRow(plugin)) e.Handled = true; return; }
        if (FindAncestor<LibraryRow>(e.OriginalSource as DependencyObject) is null || Selected is not { Connection: not null } item) return;
        e.Handled = true;
        _ = DefaultActionAsync(item);
    }

    private string SettingValue(string id)
    {
        // The library's auto-hide and full-screen dock live in the window's appearance file (the ⋯ menu toggles them);
        // Settings › General shows and changes the same values.
        if (id == LibraryAutoHideSetting) return _appearance.NavAutoHide ? "true" : "false";
        if (id == FullScreenDockSetting) return _appearance.FullScreenAutoDock ? "true" : "false";
        try { return Settings.Get(id); }
        catch (BastionException) { return ""; }
    }

    // ---- Appearance and Lock Credentials ----

    private void ApplyAppearanceMode(string mode)
    {
        RootGrid.RequestedTheme = mode switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        _settingsWindow?.SetTheme(RootGrid.RequestedTheme);
        SetToolWindowsTheme(RootGrid.RequestedTheme);
    }

    /// <summary>
    /// Lock Credentials (menu, palette, idle, screen lock): the session manager first forgets its vault and revokes its
    /// broker leases (credential epoch bump), then Vaultwarden locks and the local vault's key leaves memory (Windows
    /// unwraps it again on next use). Live, already authenticated sessions keep running.
    /// </summary>
    internal void LockCredentials()
    {
        LockTrace(RevokeManagerCredentials());
        _vaultwarden?.Lock();
        _providers?.LockAll();
        _credentials?.Dispose();
        _credentials = null;
        _helloConfirmed = false;
        ForgetAllLogins(); // a remembered password must not outlive Lock (owner points 2, 3)
        ClearTabPreviews(); // no remote screen in a preview while locked (B11)
        LockDocuments();
        ApplyFilter(keepSelection: true);
        Announce("Credentials locked");
        ShowCredentialManagerPage();
    }

    /// <summary>Revoke the core's credentials and leases. "absent" when no manager was ever opened (nothing to revoke).</summary>
    private string RevokeManagerCredentials()
    {
        if (_sessions is null) return "absent";
        try
        {
            _sessions.LockCredentials();
            return "revoked";
        }
        catch (BastionException ex)
        {
            Announce("Could not lock the session manager's credentials: " + ex.Message);
            return "failed";
        }
    }

    /// <summary>Test seam: BASTION_LOCK_TRACE names a file that records each global lock's manager outcome.</summary>
    private static void LockTrace(string managerOutcome)
    {
        if (TestHooks.LockTrace is not { } path) return;
        try { System.IO.File.AppendAllText(path, $"lock manager={managerOutcome}\n"); }
        catch (System.IO.IOException) { }
    }

    /// <summary>Why the last unlock failed, shown on the Credential Manager page.</summary>
    private string? _vaultError;

    /// <summary>Load the vault key (DPAPI); a failure is kept for the Credential Manager page.</summary>
    private void UnlockLocalVault()
    {
        try
        {
            _ = OpenCredentials();
            _vaultError = null;
        }
        catch (BastionException ex) { _vaultError = ex.Message; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>
    /// Idle auto-lock (Settings › Security), two independent limits: no input for <c>security.auto-lock</c> locks both
    /// credential stores (and documents); no input for the document limit — <c>document.auto-lock-minutes</c> capped by
    /// the managed policy, skipped while "Remember unlock until I quit" is on — locks every protected document even
    /// when neither credential store was opened (Codex W03).
    /// </summary>
    private void CheckIdleLock()
    {
        var credentialsOpen = _vaultwarden is { IsUnlocked: true } || _credentials is not null;
        if (!credentialsOpen && !HasUnlockedProtectedDocument()) return;
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return;
        var idle = TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
        var due = credentialsOpen && SettingsClient.AutoLockDue(SettingValue("security.auto-lock"), idle);
        // Test seam: each check with credentials open, so a run can tell "no idle time reached" (input from elsewhere
        // on the machine) from "idle reached and not locked".
        if (credentialsOpen && TestHooks.LockTrace is { } trace)
        {
            try { System.IO.File.AppendAllText(trace, $"idle check idle={(int)idle.TotalSeconds}s due={due}\n"); }
            catch (System.IO.IOException) { }
        }
        if (due)
        {
            LockCredentials();
            return;
        }
        if (DocumentLockDue(idle, screenLocked: false, asleep: false) == AutoLockReason.Idle) LockDocumentsFor(AutoLockReason.Idle);
    }

    /// <summary>The core's document lock rule for this idle time and OS state, with the policy-capped idle limit.</summary>
    private AutoLockReason DocumentLockDue(TimeSpan idle, bool screenLocked, bool asleep)
    {
        var userMinutes = uint.TryParse(SettingValue(DocumentClient.AutoLockSettingId), out var m) ? m : 0;
        var minutes = DocumentClient.PolicyAutoLockMinutes(userMinutes);
        // "Keep unlocked until screen locks" (start window) holds off the idle lock only.
        var remember = SettingValue("document.remember-unlock") == "true" || (_keepUnlockedUntilScreenLock && !screenLocked && !asleep);
        return DocumentClient.AutoLockDue(minutes, (ulong)Math.Max(0, idle.TotalSeconds), screenLocked, asleep, remember);
    }

    // ---- The page host: full pages over the main window ----

    /// <summary>
    /// From the Bastion menu: open once the menu has closed. The closing flyout hands the focus back to the main
    /// window, which would otherwise land on top of (or fight) the Settings window activating in the same pass.
    /// </summary>
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => OpenSettings(null));
        else OpenSettings(null);
    }

    private void CredentialManager_Click(object sender, RoutedEventArgs e) => OpenCredentialManager();

    internal void OpenSettings(string? category)
    {
        if (category is not null)
        {
            _settingsCategory = category;
            _settingsQuery = "";
        }
        ShowSettingsPage();
    }

    internal void OpenCredentialManager()
    {
        // Opening the window is a use of the vault; a lock while it is open stays locked until Unlock.
        UnlockLocalVault();
        ShowCredentialManagerPage(open: true);
    }

    internal void ClosePage()
    {
        if (PageHost is null) return;
        if (_pageKind == "sysview") CloseSystemView();
        CloseTranscript();
        PageHost.Visibility = Visibility.Collapsed;
        UpdateCaptionDim(); // a closed sheet gives the caption buttons their colour back
        PageSidebar.Content = PageContent.Content = PageActions.Content = null;
        _pageKind = "";
        Body.Visibility = Visibility.Visible;
        UpdatePanes();
        if (_pendingSelect is { } id)
        {
            _pendingSelect = null;
            SelectItem(id);
        }
        FocusTreeSelection();
    }

    private void PageHost_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || _modal is not null) return;
        e.Handled = true;
        ClosePage();
    }

    private void PageClose_Click(object sender, RoutedEventArgs e) => ClosePage();

    private const double PageReadableWidth = 760;

    /// <summary>Show a full-window page (frame in MainWindow.xaml): a sidebar (may be null), a title, actions and content.
    /// Readable-width form pages by default; <paramref name="fill"/> for tables and viewers: full width, the viewport's
    /// height (the outer page does not scroll; the table or text scrolls itself).</summary>
    private void ShowPage(UIElement? sidebar, string title, UIElement content, FrameworkElement? actions = null, bool fill = false)
    {
        RealiseHosts();
        SetSheetLayout(false); // ShowSheet switches it back on after this
        if (_pageKind != "transcript") CloseTranscript(); // another page replaced the viewer: stop its read
        PageSidebar.Content = sidebar;
        // A third of the page, never wider than the navigation pane: at 640 px and 150 % the content keeps two thirds.
        PageSidebarColumn.Width = sidebar is null ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        PageSidebarColumn.MaxWidth = Ui.Length("NavPaneWidth").Value;
        PageTitle.Text = title;
        PageActions.Content = actions;
        AutomationProperties.SetName(PageClose, "Close " + title);
        PageContentColumn.MaxWidth = fill ? double.PositiveInfinity : PageReadableWidth;
        PageScroll.VerticalScrollMode = fill ? ScrollMode.Disabled : ScrollMode.Enabled;
        PageScroll.VerticalScrollBarVisibility = fill ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        PageContent.VerticalContentAlignment = fill ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        PageContent.Content = content;
        Body.Visibility = Visibility.Collapsed;
        PageHost.Visibility = Visibility.Visible;
        UpdatePanes(); // no details pane over a page
    }

    // ---- Settings window (owner preview: Mac look) ----

    private SettingsWindow? _settingsWindow;

    /// <summary>
    /// Settings opens in its own window with a category sidebar, as on the Mac (SettingsView.swift); one at a time, so a
    /// second open (menu, Ctrl+,, palette) brings the open one forward with the page asked for.
    /// </summary>
    private void ShowSettingsWindow(UIElement sidebar, string title, UIElement content)
    {
        var w = _settingsWindow;
        if (w is null)
        {
            w = _settingsWindow = new SettingsWindow(RootGrid.RequestedTheme, Modal_KeyDown, () =>
            {
                if (_modal is not null) return false;
                // Esc on a subpage (Edit themes) goes back to its category page, as Back does.
                if (_leaveSettingsSubpage is not null) { ShowSettingsPage(); return true; }
                // Closed on the next turn, not inside the focused TextBox's own Esc (WinUIEdit fault, WIN-MODAL-CLOSE-TEXTBOX).
                var closing = _settingsWindow;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (ReferenceEquals(_settingsWindow, closing)) CloseSettings(); });
                return true;
            });
            w.SetZoom(ZoomPercent / (double)ActualSizePercent);
            var scale = Math.Max(96u, GetDpiForWindow(Hwnd)) / 96.0;
            w.PlaceOver(new Windows.Graphics.RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height), scale);
            w.Closed += (_, _) => { if (ReferenceEquals(_settingsWindow, w)) { _settingsWindow = null; LeaveSettingsSubpage(); } };
        }
        w.Show(sidebar, title, content);
        if (_demo) w.AppWindow.Show(activateWindow: false); // snapshot runs never take the shared desktop's foreground
        else w.Activate();
    }

    internal void CloseSettings()
    {
        var w = _settingsWindow;
        _settingsWindow = null;
        w?.Close();
    }

    private bool SettingsOpen => _settingsWindow is not null;

    /// <summary>
    /// Show a dialog opened from Settings over the Settings window, as the Mac's sheets attach to it: the main window's
    /// dialog surface moves there while the dialog is up and comes back after. Without the window, the main window shows it.
    /// </summary>
    private Task OverSettingsAsync(Func<Task> show) => _settingsWindow is { } w ? OverWindowAsync(w, show) : show();

    /// <summary>A Settings page's question (the Keyboard page's Replace) over the Settings window, not behind it.</summary>
    private async Task<bool> ModalOverSettingsAsync(Func<Task<bool>> show)
    {
        var answer = false;
        await OverSettingsAsync(async () => answer = await show());
        return answer;
    }

    /// <summary>The element the open dialog sizes itself to: the Settings window while it hosts the dialog.</summary>
    private FrameworkElement ModalRoom => _modalWindow?.Root ?? RootGrid;

    /// <summary>A page of the main window opened from Settings (Credential Manager, Workspaces): bring the main window forward.</summary>
    private void FrontMainFromSettings()
    {
        if (SettingsOpen && !_demo) Activate();
    }

    internal bool SettingsOpenForSnapshot => SettingsOpen;

    internal FrameworkElement? SettingsRootForSnapshot => _settingsWindow?.Root;

    /// <summary>Snapshot only: resize the Settings window, let the layout settle, then report whether the page's controls fit.</summary>
    internal async Task<string> SettingsFitForSnapshot(int width, int height)
    {
        if (_settingsWindow is not { } w) return "settings window not open";
        var scale = Math.Max(96u, GetDpiForWindow(Hwnd)) / 96.0;
        w.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(width * scale), (int)(height * scale)));
        await Task.Delay(700);
        var root = w.Root;
        root.UpdateLayout();
        var page = new Windows.Foundation.Rect(0, 0, root.ActualWidth, root.ActualHeight);
        var bad = new List<string>();
        foreach (var c in SettingsDescendants(w.PageContent).OfType<Control>().Where(c => c.Visibility == Visibility.Visible && c.ActualWidth > 0))
        {
            var r = c.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(0, 0, c.ActualWidth, c.ActualHeight));
            if (r.X < page.X - 0.5 || r.Right > page.Right + 0.5) bad.Add($"{(AutomationProperties.GetName(c) is { Length: > 0 } n ? n : c.GetType().Name)} {r.X:0}..{r.Right:0}");
            if (bad.Count > 8) break;
        }
        return (bad.Count == 0 ? "fits" : "CLIPPED " + string.Join("; ", bad)) + $": window {page.Width:0}x{page.Height:0}";
    }

    private static IEnumerable<DependencyObject> SettingsDescendants(DependencyObject parent)
    {
        var n = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var d in SettingsDescendants(child)) yield return d;
        }
    }

    // ---- Settings page ----

    /// <summary>W28: one colour per settings category icon, in sidebar order (readable on light and dark).</summary>
    private static readonly Windows.UI.Color[] SettingsIconColors =
    [
        Windows.UI.Color.FromArgb(255, 0x3B, 0x82, 0xF6), // blue
        Windows.UI.Color.FromArgb(255, 0xA8, 0x55, 0xF7), // purple
        Windows.UI.Color.FromArgb(255, 0xF5, 0x9E, 0x0B), // amber
        Windows.UI.Color.FromArgb(255, 0x10, 0xB9, 0x81), // green
        Windows.UI.Color.FromArgb(255, 0xEC, 0x48, 0x99), // pink
        Windows.UI.Color.FromArgb(255, 0x06, 0xB6, 0xD4), // cyan
        Windows.UI.Color.FromArgb(255, 0xEF, 0x44, 0x44), // red
        Windows.UI.Color.FromArgb(255, 0x84, 0xCC, 0x16), // lime
    ];

    /// <summary>
    /// The core's categories and definitions, read once per run (V13-B7). They are fixed for a build (the handled links
    /// and the Windows wording are constants), but every page open and every category click parsed both again.
    /// </summary>
    private (List<SettingCategoryDto> Categories, List<SettingDefDto> Defs)? _settingsModel;

    private (List<SettingCategoryDto> Categories, List<SettingDefDto> Defs) SettingsModel() =>
        _settingsModel ??= (SettingsClient.Categories(), SettingsClient.Definitions().Where(d => !NotOnWindows.Contains(d.Id) && !(StoreBuild.IsStore && d.Category == "updates")).Select(ForWindows).ToList());

    private void ShowSettingsPage()
    {
        var openT0 = PerfTrace.Now();
        LeaveSettingsSubpage();
        // V13-B7B: on the first open the window and its sidebar are shown first; the page is built after the window's
        // first frames. Building it before the window drew anything held the whole window back (~0.6 s on Win11).
        var firstOpen = _settingsWindow is null;
        List<SettingCategoryDto> categories;
        List<SettingDefDto> defs;
        try { (categories, defs) = SettingsModel(); }
        catch (BastionException ex) { _ = ShowModal("Settings", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); return; }
        categories = categories.Where(c => c.Id == "about" || defs.Any(d => d.Category == c.Id)).ToList();
        // Not a core settings category: the administrator's managed policy, read-only (as on macOS).
        categories.Insert(Math.Max(0, categories.FindIndex(c => c.Id == "about")), new SettingCategoryDto(PolicyCategory, "Managed Policy", "security"));
        // Not a core settings category either: Plugins (install, catalogue, updates), as on the Mac.
        categories.Insert(categories.FindIndex(c => c.Id == PolicyCategory), new SettingCategoryDto(PluginsCategory, "Plugins", "app-plugins"));
        // Imports and exports (WIN-MENU-IMPORT): out of the ⋯ menu; the Mac has them in its File menu.
        categories.Insert(categories.FindIndex(c => c.Id == PluginsCategory), new SettingCategoryDto(ImportCategory, "Import and Export", "app-import"));
        // 1.1: the library file, its last backup and Back Up Now (as on the Mac).
        if (App.Personal is not null) categories.Insert(categories.FindIndex(c => c.Id == ImportCategory), new SettingCategoryDto(LibraryFileCategory, "Library", "app-library"));
        if (categories.All(c => c.Id != _settingsCategory)) _settingsCategory = categories.FirstOrDefault()?.Id ?? "about";

        var search = new TextBox { PlaceholderText = "Search settings", Text = _settingsQuery, IsSpellCheckEnabled = false, Margin = Ui.Thickness("NavSearchMargin") };
        AutomationProperties.SetName(search, "Search settings");
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection() };
        AutomationProperties.SetName(list, "Settings categories");
        // W28 (Tabby-inspired): each category has its own icon colour. The open one uses the list's own selection (a
        // pale fill and the accent bar) with normal text: an accent background under white text was painted over by
        // that selection, leaving white text on a pale row (contrast bug, 2026-11-21).
        for (var n = 0; n < categories.Count; n++)
        {
            var c = categories[n];
            var icon = new FontIcon
            {
                Glyph = FluentIcons.Setting(c.Icon),
                FontFamily = (FontFamily)Application.Current.Resources["SymbolFontFamily"],
                FontSize = Ui.Double("IconSize"),
                Foreground = new SolidColorBrush(SettingsIconColors[n % SettingsIconColors.Length]),
            };
            var row = Ui.IconLabel(icon, c.Label);
            row.Spacing = Ui.Double("Space12");
            row.Padding = new Thickness(0, Ui.Double("Space4"), 0, Ui.Double("Space4"));
            AutomationProperties.SetName(row, c.Label);
            var item = new ListViewItem { Content = row, Tag = c.Id, CornerRadius = new CornerRadius(Ui.Double("Space4")) };
            list.Items.Add(item);
        }
        list.SelectedIndex = _settingsQuery.Length > 0 ? -1 : categories.FindIndex(c => c.Id == _settingsCategory);
        var sidebar = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() } };
        sidebar.Children.Add(search);
        Grid.SetRow(list, 1);
        sidebar.Children.Add(list);

        var content = new StackPanel { Spacing = Ui.Double("SectionGap") };
        string Title() => _settingsQuery.Length > 0 ? "Search results" : categories.FirstOrDefault(c => c.Id == _settingsCategory)?.Label ?? "Settings";
        if (!firstOpen) FillSettings(content, categories, defs);
        // V13-B7: a category click swaps only the page. It used to rebuild the whole window (core definitions, the
        // sidebar list with its icons, the search box) for every click.
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not ListViewItem { Tag: string id }) return;
            var leftSubpage = LeaveSettingsSubpage();
            if (id == _settingsCategory && _settingsQuery.Length == 0 && !leftSubpage) return;
            var switchT0 = PerfTrace.Now();
            _settingsCategory = id;
            _settingsQuery = "";
            if (search.Text.Length > 0) search.Text = ""; // its TextChanged refills the page below
            var page = new StackPanel { Spacing = Ui.Double("SectionGap") };
            FillSettings(page, categories, defs);
            content = page;
            ShowSettingsWindow(sidebar, Title(), page);
            PerfTrace.Write("settings-switch-build", PerfTrace.Ms(switchT0));
            PerfTrace.AfterFrame("settings-switch", switchT0);
        };
        search.TextChanged += (_, _) =>
        {
            var query = search.Text.Trim();
            if (query == _settingsQuery) return;
            _settingsQuery = query;
            list.SelectedIndex = query.Length > 0 ? -1 : categories.FindIndex(c => c.Id == _settingsCategory);
            content.Children.Clear();
            FillSettings(content, categories, defs);
            if (LeaveSettingsSubpage()) ShowSettingsWindow(sidebar, Title(), content); // typed over Edit themes: back to results
            else _settingsWindow?.SetTitle(Title());
        };
        ShowSettingsWindow(sidebar, Title(), content);
        PerfTrace.Write("settings-open-build", PerfTrace.Ms(openT0));
        if (firstOpen && _settingsWindow is { } shell)
        {
            PerfTrace.AfterFrame("settings-open-shell", openT0);
            var firstPage = content;
            Startup.AfterFirstFrame(shell, () =>
            {
                // Skipped when the window closed, another page replaced this one, or a search already filled it.
                if (!ReferenceEquals(_settingsWindow, shell) || !ReferenceEquals(shell.PageContent.Content, firstPage) || firstPage.Children.Count > 0) return;
                FillSettings(firstPage, categories, defs);
                PerfTrace.AfterFrame("settings-open", openT0);
            });
        }
        else PerfTrace.AfterFrame("settings-open", openT0);
        if (_settingsQuery.Length > 0) search.Focus(FocusState.Programmatic);
        else list.Focus(FocusState.Programmatic);
    }

    private void FillSettings(StackPanel content, List<SettingCategoryDto> categories, List<SettingDefDto> defs)
    {
        if (_settingsQuery.Length > 0)
        {
            List<string> hits;
            try { hits = SettingsClient.Search(_settingsQuery); }
            catch (BastionException) { hits = []; }
            var found = hits.Select(id => defs.FirstOrDefault(d => d.Id == id)).OfType<SettingDefDto>().ToList();
            foreach (var group in found.GroupBy(d => d.Category))
            {
                content.Children.Add(SectionHeader(categories.FirstOrDefault(c => c.Id == group.Key)?.Label ?? group.Key));
                content.Children.Add(GroupedRows.Group(group.Select(d => (UIElement)SettingRow(d))));
            }
            // Shortcuts match by command name too, as on macOS.
            List<string> keys;
            try { keys = ShortcutsClient.Search(_settingsQuery).Where(WindowsCommands.Contains).ToList(); }
            catch (BastionException) { keys = []; }
            if (keys.Count > 0)
            {
                content.Children.Add(SectionHeader("Keyboard shortcuts"));
                var page = NewKeyboardPage();
                page.Filter(_settingsQuery);
                content.Children.Add(page.Body);
            }
            if (found.Count == 0 && keys.Count == 0) content.Children.Add(Ui.Text($"No settings match “{_settingsQuery}”.", "BodySecondaryTextStyle"));
            return;
        }
        switch (_settingsCategory)
        {
            case "keyboard":
                content.Children.Add(NewKeyboardPage().Body);
                return;
            case PolicyCategory:
                FillPolicyPage(content);
                return;
            case ImportCategory:
                FillImportPage(content);
                return;
            case LibraryFileCategory:
                FillLibraryFilePage(content);
                return;
            case PluginsCategory:
                // Inline, as the Mac's Settings › Plugins (parity row 64); the first showing loads the lists.
                var plugins = PluginsContent();
                plugins.Height = Ui.Double("SettingsPluginsHeight");
                content.Children.Add(plugins);
                if (!_pluginsLoadedInSettings) { _pluginsLoadedInSettings = true; _ = ReloadPluginsAsync(); }
                return;
            case "about":
                // Audit row 60, as on the Mac: a three-part version, the library and settings paths; updates are on their own page.
                // Export Diagnostics stays here: the Mac has it in the Help menu, and Windows has no menu bar.
                content.Children.Add(GroupedRows.Group(new[] { ("Version", typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "—"), ("Library", _library.Path), ("Settings", Path.Combine(ConfigDir, "settings.json")) }
                    .Select(p => (UIElement)LabelValue(p.Item1, p.Item2))));
                // LOG-ERRCODES: the About page is hand-built, so its core settings (Detailed logging) are added here, in one
                // card with Export Diagnostics (audit U45: the button sat loose between two cards).
                var aboutRows = new List<UIElement> { ActionRow("Diagnostics", "A zip of the app log and settings, without secrets or names.", "Export…", ExportDiagnostics_Click, "Export Diagnostics") };
                aboutRows.AddRange(defs.Where(d => d.Category == "about").Select(d => (UIElement)SettingRow(d)));
                content.Children.Add(GroupedRows.Group(aboutRows));
                return;
        }
        var rows = RowsWithPreview(defs.Where(d => d.Category == _settingsCategory).OrderBy(d => d.Id == "appearance.zoom" ? 0 : 1)).ToList();
        if (rows.Count > 0) content.Children.Add(GroupedRows.Group(rows));
        // W6: what used to sit in the "…" menu lives with its settings.
        switch (_settingsCategory)
        {
            case "terminal":
                content.Children.Add(Ui.Text("Ctrl+= and Ctrl+- change the text size of the open session only; Ctrl+0 resets it.", "CaptionTextStyle"));
                break;
            // Audit row 55: the core's four defaults rows are the page, as on the Mac. The other types' defaults stay in
            // the ⋯ menu › Type defaults.
        }
    }

    /// <summary>A card row with an action (audit U43/U45): title and caption on the left, one natural-width button on
    /// the right, like every setting row. The button's UIA name is <paramref name="name"/> (the action's full name, which
    /// UI tests use); its text can be a short verb.</summary>
    private static Grid ActionRow(string title, string? help, string button, RoutedEventHandler click, string? name = null)
    {
        var row = new Grid { ColumnSpacing = Ui.Double("Space16"), MinHeight = Ui.Double("ControlHeight") };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(title, "BodyTextStyle") } };
        if (help is not null)
        {
            var caption = Ui.Text(help, "CaptionSecondaryTextStyle");
            caption.TextWrapping = TextWrapping.Wrap;
            text.Children.Add(caption);
        }
        row.Children.Add(text);
        var b = new Button { Content = button, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(b, name ?? title);
        if (help is not null) AutomationProperties.SetHelpText(b, help);
        b.Click += click;
        Grid.SetColumn(b, 1);
        row.Children.Add(b);
        return row;
    }

    private static UIElement SettingsAction(string text, string? help, RoutedEventHandler click)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(button, text.TrimEnd('…'));
        if (help is not null) AutomationProperties.SetHelpText(button, help);
        button.Click += click;
        if (help is null) return button;
        var stack = new StackPanel { Spacing = Ui.Double("Space4") };
        stack.Children.Add(button);
        stack.Children.Add(Ui.Text(help, "CaptionTextStyle"));
        return stack;
    }

    private const string PolicyCategory = "managed-policy";
    private const string PluginsCategory = "plugins";
    private const string LibraryFileCategory = "library-file";

    private void FillLibraryFilePage(StackPanel content)
    {
        var path = PersonalDocument.ChosenPath;
        var last = Ui.Text(LibraryFile.LastBackupText(LibraryFile.LastBackup), "BodyTextStyle");
        AutomationProperties.SetAutomationId(last, "SettingsLibraryLastBackup");
        content.Children.Add(GroupedRows.Group(new UIElement[] { LabelValue("File", path), LabelValue("Backups", LibraryFile.BackupFolder) }));
        var lastRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8") };
        lastRow.Children.Add(Ui.Text("Last backup:", "BodySecondaryTextStyle"));
        lastRow.Children.Add(last);
        content.Children.Add(lastRow);
        content.Children.Add(SettingsAction("Back Up Now", $"Keeps the newest {LibraryFile.MaxBackups}.", (_, _) =>
        {
            BackUpPersonal();
            last.Text = LibraryFile.LastBackupText(LibraryFile.LastBackup);
        }));
        content.Children.Add(SettingsAction("Show in Explorer", null, (_, _) => ShowPersonalInExplorer()));
    }

    /// <summary>What the managed policy enforces. Nothing here can change it: an administrator owns the file.</summary>
    private static void FillPolicyPage(StackPanel content)
    {
        PolicyStateDto p;
        try { p = PolicyClient.State(); }
        catch (BastionException ex) { content.Children.Add(CodedErrorText("APP", ex.Message)); return; }
        if (p.Error is { } error) content.Children.Add(ErrorText(error));
        // Audit U46: status and file in one card, as About.
        content.Children.Add(GroupedRows.Group(new UIElement[]
        {
            LabelValue("Status", p.Error is not null ? "Not applied" : p.Source is null ? "No managed policy is installed; Gantry's defaults apply." : "Applied"),
            LabelValue("Policy file", p.ManagedPath),
        }));
        if (p.Source is null || p.Error is not null) return;
        static string YesNo(bool b) => b ? "Yes" : "No";
        static string List(List<string> l) => l.Count == 0 ? "None" : string.Join(", ", l);
        content.Children.Add(SectionHeader("Enforced"));
        content.Children.Add(GroupedRows.Group(new[]
        {
            ("Blocked protocols", List(p.DeniedProtocols)),
            ("Legacy protocols", p.ForbidLegacy ? "Forbidden" : List(p.AllowedLegacy)),
            ("Credentials across customers", p.AllowCrossCustomerCredentials ? "Allowed" : "Refused"),
            ("Confirm bulk actions from", p.BulkConfirmThreshold.ToString(System.Globalization.CultureInfo.CurrentCulture) + " items"),
            ("Lock after inactivity", p.InactivityLockSecs is { } secs ? $"{secs / 60} min" : "Not required"),
            ("Lock on screen lock", YesNo(p.LockCredentialsOnOsLock)),
            ("Session recording", p.AllowSessionRecording ? "Allowed" : "Refused"),
            ("Clipboard writes from programs (OSC 52)", p.ForbidOsc52Write ? "Refused" : "Allowed"),
            ("RDP requires NLA", YesNo(p.RequireRdpNla)),
            ("Document auto-lock maximum", p.DocumentAutoLockMaxMinutes is { } max ? $"{max} min" : "Not required"),
            ("Document unlock", p.PasswordOnlyDocumentUnlock ? "Password only" : "Password or Windows Hello"),
        }.Select(r => (UIElement)LabelValue(r.Item1, r.Item2))));
    }

    internal static string PolicyLinesForSnapshot()
    {
        var p = PolicyClient.State();
        return $"source={p.Source ?? "none"} error={p.Error ?? "none"} denied=[{string.Join(",", p.DeniedProtocols)}] osc52={(p.ForbidOsc52Write ? "refused" : "allowed")} docAutoLockMax={p.DocumentAutoLockMaxMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"} passwordOnlyDocs={p.PasswordOnlyDocumentUnlock}";
    }

    internal void OpenPolicyPageForSnapshot()
    {
        _settingsCategory = PolicyCategory;
        _settingsQuery = "";
        ShowSettingsPage();
    }

    private KeyboardPage NewKeyboardPage() => new(Shortcuts, WindowsCommands,
        confirm: (title, text) => ModalOverSettingsAsync(() => ShowModal(title, ErrorText(text), primary: "Replace", cancel: "Cancel", focusCancel: true)),
        refuse: why => _ = ModalOverSettingsAsync(() => ShowModal("Shortcut not changed", CodedErrorText("APP", why), primary: "OK", cancel: null)),
        changed: ReloadShortcuts);

    private static TextBlock SectionHeader(string text)
    {
        var header = Ui.Text(text, "SectionHeaderTextStyle");
        header.Margin = Ui.Thickness("InspectorSectionMargin");
        AutomationProperties.SetHeadingLevel(header, AutomationHeadingLevel.Level2);
        return header;
    }

    private static Grid LabelValue(string label, string value)
    {
        var grid = new Grid { ColumnSpacing = Ui.Double("Space12") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Length("LabelColumnWidth") });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Ui.Text(label, "BodySecondaryTextStyle");
        l.TextWrapping = TextWrapping.Wrap;
        grid.Children.Add(l);
        var v = Ui.Text(value, "BodyTextStyle");
        v.IsTextSelectionEnabled = true;
        v.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(v, 1);
        grid.Children.Add(v);
        return grid;
    }

    /// <summary>One setting: label and help on the left, its control on the right; every change saves at once.</summary>
    private FrameworkElement SettingRow(SettingDefDto d)
    {
        var row = new Grid { ColumnSpacing = Ui.Double("Space16"), MinHeight = Ui.Double("ControlHeight") };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        // The control column fits its value (a 220 px column clipped "Remember last size and position" and long font
        // names, audit row 25); 220 stays the minimum so the rows still line up, and the label column keeps the rest.
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var help = Ui.Text(d.Help, "CaptionSecondaryTextStyle");
        help.TextWrapping = TextWrapping.Wrap;
        // The label wraps like its help: the control column keeps its minimum, so in a narrow window (640x480) a one-line
        // label was cut ("Lock the doc…", V13-SEC-TITLES).
        var label = Ui.Text(d.Label, "BodyTextStyle");
        label.TextWrapping = TextWrapping.Wrap;
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { label, help } });
        FrameworkElement control;
        var current = d.Id == "terminal.theme" ? _appearance.TerminalTheme : SettingValue(d.Id);
        switch (d.Kind)
        {
            case "choice" when d.Id == "appearance.accent":
                control = AccentSwatches(d, current);
                break;
            case "choice":
                // High contrast is a Windows setting that apps follow, not one they can switch on.
                var options = d.Options.Where(o => !(d.Id == "appearance.mode" && o.Id == "high-contrast")).ToList();
                // Audit row 61: a long list (Colour theme) opened centred on its choice and ran past the window's top; a
                // capped list height keeps the open list inside the Settings window.
                var combo = new ComboBox { ItemsSource = options.Select(o => o.Label).ToList(), SelectedIndex = options.FindIndex(o => o.Id == current), HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = SettingDropDownMaxHeight };
                combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) SetSetting(d.Id, options[combo.SelectedIndex].Id); };
                // Design audit U59: the list still opened over the window's top edge with its first rows cut off (Interface
                // size, Colour theme). Its popup may leave the window, as the Mac's menus do, so every row shows.
                combo.Loaded += (_, _) =>
                {
                    if (FindChild(combo, "Popup") is Microsoft.UI.Xaml.Controls.Primitives.Popup popup) popup.ShouldConstrainToRootBounds = false;
                };
                // Scrolled into view (keyboard focus, UI Automation), a drop-down lands in the middle of the page, not on its
                // bottom edge: its list opens over the drop-down with the chosen row on it, so at the bottom edge of a short
                // window the rows below the chosen one ran past the window (layout fit, 800 px, B4-WIN round 2). The request's
                // ratio is read-only, so the plain request is replaced by one that asks for the middle (that one passes through).
                combo.BringIntoViewRequested += (_, e) =>
                {
                    if (e.VerticalAlignmentRatio == 0.5) return;
                    e.Handled = true;
                    combo.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
                };
                control = combo;
                break;
            case "toggle" when d.Id == TelnetSerial.AllowSetting:
                control = AllowTelnetSwitch(current);
                break;
            case "toggle": // V13 visual audit V9: no On/Off label, as the Mac; the row label is the switch's name (SetName below)
                var toggle = new ToggleSwitch { IsOn = current == "true", OnContent = null, OffContent = null, MinHeight = Ui.Double("ControlHeight") };
                toggle.Toggled += (_, _) => SetSetting(d.Id, toggle.IsOn ? "true" : "false");
                control = toggle;
                break;
            case "integer" when d.Id == DocumentClient.AutoLockSettingId && DocumentAutoLockCap() is { } cap:
                control = CappedAutoLockBox(d, current, cap, help);
                break;
            case "integer":
                var number = new NumberBox { Minimum = d.Min, Maximum = d.Max, Value = double.TryParse(current, out var v) ? v : d.Min, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
                number.ValueChanged += (_, _) => { if (!double.IsNaN(number.Value)) SetSetting(d.Id, ((long)number.Value).ToString()); };
                control = number;
                break;
            case "text" or "multiline":
                control = TextSettingBox(d, current);
                break;
            default:
                if (IsNavigationLink(d.Link)) return NavigationRow(d, row, help);
                // Audit U47: a button is as wide as its text, at the right, not as wide as a drop-down.
                var open = new Button { Content = LinkLabel(d), HorizontalAlignment = HorizontalAlignment.Right };
                open.Click += (_, _) => _ = OpenLinkAsync(d.Link ?? "");
                control = open;
                break;
        }
        AutomationProperties.SetName(control, d.Label);
        AutomationProperties.SetHelpText(control, help.Text);
        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is not Button) control.MinWidth = SettingControlMinWidth;
        control.MaxWidth = SettingControlMaxWidth;
        if (d.Kind == "integer" && d.Unit.Length > 0) control = WithUnit(control, d.Unit);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    /// <summary>A free-text setting (session log folder, redaction patterns): saved when focus leaves the box, so a
    /// half-typed path or pattern is never checked. The core refuses an invalid value and the box goes back.</summary>
    private TextBox TextSettingBox(SettingDefDto d, string current)
    {
        var multi = d.Kind == "multiline";
        var box = new TextBox { Text = current, AcceptsReturn = multi, TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (d.Max > 0) box.MaxLength = (int)Math.Min(d.Max, int.MaxValue);
        if (multi) box.MinHeight = Ui.Double("ControlHeight") * 3;
        ToolTipService.SetToolTip(box, d.Help);
        var saved = current;
        box.LostFocus += (_, _) =>
        {
            if (box.Text == saved) return;
            SetSetting(d.Id, box.Text);
            saved = SettingValue(d.Id);
            if (box.Text.Trim() != saved) box.Text = saved; // refused: show what is in force
        };
        return box;
    }

    /// <summary>The managed policy's document auto-lock maximum in minutes, or null when none is set.</summary>
    private static uint? DocumentAutoLockCap()
    {
        try { return PolicyClient.State().DocumentAutoLockMaxMinutes is { } max and > 0 ? max : null; }
        catch (BastionException) { return null; } // the core still applies the policy when it locks
    }

    /// <summary>
    /// Document auto-lock under a policy maximum: 1 to <paramref name="cap"/> minutes ("never" is not allowed), showing the
    /// limit in force (the core's stricter value), and a stored value above the cap is saved down to it.
    /// </summary>
    private NumberBox CappedAutoLockBox(SettingDefDto d, string current, uint cap, TextBlock help)
    {
        var user = uint.TryParse(current, out var u) ? u : 0;
        var effective = DocumentClient.PolicyAutoLockMinutes(user);
        help.Text = $"{d.Help} Your administrator's policy caps this at {cap} min.";
        var number = new NumberBox { Minimum = 1, Maximum = cap, Value = effective, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        AutomationProperties.SetAutomationId(number, "DocumentAutoLockMinutes");
        if (effective != user) SetSetting(d.Id, effective.ToString(System.Globalization.CultureInfo.InvariantCulture));
        number.ValueChanged += (_, _) =>
        {
            if (double.IsNaN(number.Value)) return;
            var clamped = DocumentClient.PolicyAutoLockMinutes((uint)Math.Clamp(number.Value, 1, cap));
            if (number.Value != clamped) number.Value = clamped;
            else SetSetting(d.Id, clamped.ToString(System.Globalization.CultureInfo.InvariantCulture));
        };
        return number;
    }

    private const double SettingControlMinWidth = 220;
    private const double SettingControlMaxWidth = 360;
    private const string TerminalFontSizeSetting = "terminal.font-size";
    private const string TerminalFontFamilySetting = "terminal.font-family";
    private const string FontPreviewSample = "user@host:~$ ls -la  0O 1lI {}[]()";
    private TextBlock? _fontPreview;

    /// <summary>"13 pt", as the Mac shows the font size.</summary>
    private static FrameworkElement WithUnit(FrameworkElement control, string unit)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(control);
        panel.Children.Add(new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center, Style = Ui.Style("BodyTextStyle") });
        return panel;
    }

    /// <summary>The Mac's font preview strip under Font: a line of terminal text in the chosen font and size.</summary>
    private UIElement FontPreview()
    {
        _fontPreview = new TextBlock { Text = FontPreviewSample, TextTrimming = TextTrimming.CharacterEllipsis, Padding = new Thickness(Ui.Double("Space8")) };
        AutomationProperties.SetName(_fontPreview, "Font preview");
        AutomationProperties.SetAutomationId(_fontPreview, "FontPreview");
        UpdateFontPreview();
        return _fontPreview;
    }

    private void UpdateFontPreview()
    {
        if (_fontPreview is null) return;
        // U40: the setting holds a font id ("bundled", "courier-new", empty = default); the terminal maps it, so the
        // preview uses the same mapping (it used the UI font for the default and a bogus family for the ids).
        _fontPreview.FontFamily = TerminalView.FontFor(SettingValue(TerminalFontFamilySetting));
        _fontPreview.FontSize = TerminalFontSize;
    }

    /// <summary>A page's rows; Font is followed by its preview, as on the Mac.</summary>
    private IEnumerable<UIElement> RowsWithPreview(IEnumerable<SettingDefDto> defs) =>
        defs.SelectMany(d => d.Id == TerminalFontFamilySetting ? new[] { (UIElement)SettingRow(d), FontPreview() } : new[] { (UIElement)SettingRow(d) });

    /// <summary>Links that open another screen (the Mac's › rows); the rest are actions and keep their button.</summary>
    private static bool IsNavigationLink(string? link) =>
        link is "credential-manager" or "vaultwarden" or "keyboard-shortcuts" or "workspace-manager" or "terminal-themes" or "ssh-sources"
        || link?.StartsWith("defaults:", StringComparison.Ordinal) == true;

    /// <summary>Audit row 56: the whole row opens the screen and ends in a chevron, as on the Mac.</summary>
    private FrameworkElement NavigationRow(SettingDefDto d, Grid row, TextBlock help)
    {
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(chevron, 1);
        row.Children.Add(chevron);
        var button = new Button
        {
            Content = row, Style = Ui.Style("SubtleButtonStyle"), Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(button, d.Label);
        AutomationProperties.SetHelpText(button, help.Text);
        button.Click += (_, _) => _ = OpenLinkAsync(d.Link ?? "");
        return button;
    }

    /// <summary>Audit row 54: the accent colours as swatches, as on the Mac; the name is in the tooltip and UIA name.</summary>
    private FrameworkElement AccentSwatches(SettingDefDto d, string current)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8") };
        Dictionary<string, string> accents;
        try { accents = _accents ??= LibraryClient.ThemeAccents(); }
        catch (BastionException) { accents = []; }
        var buttons = new List<(Button Button, string Id)>();
        foreach (var o in d.Options)
        {
            if (!accents.TryGetValue(o.Id, out var hex)) continue;
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = AccentDot, Height = AccentDot, Fill = new SolidColorBrush(ParseHex(hex)) };
            var b = new Button { Content = dot, Style = Ui.Style("SubtleButtonStyle"), Padding = new Thickness(2), MinWidth = 28, MinHeight = 28, CornerRadius = new CornerRadius(14) };
            ToolTipService.SetToolTip(b, o.Label);
            AutomationProperties.SetName(b, o.Label);
            var id = o.Id;
            b.Click += (_, _) => { SetSetting(d.Id, id); MarkAccent(buttons, id); };
            buttons.Add((b, id));
            panel.Children.Add(b);
        }
        MarkAccent(buttons, current);
        return panel;
    }

    private const double AccentDot = 20;
    private const double SettingDropDownMaxHeight = 320;

    private static void MarkAccent(List<(Button Button, string Id)> buttons, string selected)
    {
        foreach (var (b, id) in buttons)
        {
            b.BorderThickness = new Thickness(id == selected ? 2 : 0);
            b.BorderBrush = id == selected ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] : null;
            AutomationProperties.SetItemStatus(b, id == selected ? "Selected" : "");
        }
    }

    private static string LinkLabel(SettingDefDto d) => d.Link switch
    {
        "lock-credentials" => "Lock Now",
        "ssh-import" => "Import…",
        "ssh-sources" => "Configure…",
        "window-current-size" => "Use Current Size",
        "terminal-themes" => "Edit Themes…",
        "check-updates" => "Check Now",
        "keyboard-shortcuts" => "Change Shortcuts",
        "workspace-manager" => "Manage…",
        { } l when l.StartsWith("defaults:", StringComparison.Ordinal) => "Edit Defaults…",
        _ => "Open…",
    };

    /// <summary>Snapshot mode: change a setting as the Settings page does.</summary>
    internal void SetSettingForSnapshot(string id, string value) => SetSetting(id, value);

    private void SetSetting(string id, string value)
    {
        // B10: Off deletes what Recently Deleted keeps, so it asks first (MainWindow.RecentlyDeleted.cs).
        if (id == RetentionSetting && value == "0" && Settings.Get(RetentionSetting) != "0") { _ = SetRetentionOffAsync(); return; }
        try
        {
            if (id == "terminal.theme") SetTerminalTheme(value);
            Settings.Set(id, value);
            switch (id)
            {
                case "appearance.mode": ApplyAppearanceMode(value); break;
                case LibraryAutoHideSetting: SetLibraryAutoHide(value == "true"); break;
                case FullScreenDockSetting: SetFullScreenAutoDock(value == "true"); break;
                case "tabs.auto-group": QueueAutoGroup(settingChanged: true); break;
                case "ui.tips": RefreshTipLine(); break;
                case "appearance.accent": ApplyAccent(value); SyncSessionSurface(); break;
                case WindowTonesSetting: SyncSessionSurface(); break;
                case "appearance.density": ApplyDensity(value); break;
                case "tabs.vertical": ApplyTabOrientation(value == "true"); break;
                case "appearance.zoom": ApplyZoom(); break; // app UI zoom: a setting only (owner point 13)
                case TerminalFontSizeSetting: ApplyTerminalFontSize(TerminalFontSize); UpdateFontPreview(); break;
                case "terminal.font-family": UpdateFontPreview(); foreach (var pane in _tabs.SelectMany(t => t.AllPanes).Where(p => p.FontOverride.Family is null)) pane.SetFont(value); break;
                case "terminal.ligatures": foreach (var pane in _tabs.SelectMany(t => t.AllPanes).Where(p => p.FontOverride.Ligatures is null)) pane.Ligatures = value != "false"; break;
                case "terminal.bell": foreach (var pane in _tabs.SelectMany(t => t.AllPanes)) pane.BellMode = value; break;
                case SessionBarSetting: ApplySessionBarSetting(value); break;
                case "terminal.copy-on-select": foreach (var pane in _tabs.SelectMany(t => t.AllPanes)) pane.CopyOnSelect = value == "true"; break;
                case "terminal.cursor-style": foreach (var pane in _tabs.SelectMany(t => t.AllPanes)) pane.CursorStyle = value; break;
                case "terminal.scrollback": foreach (var pane in _tabs.SelectMany(t => t.AllPanes)) ApplyScrollback(pane, value); break;
                case "terminal.osc52": foreach (var pane in _tabs.SelectMany(t => t.AllPanes)) pane.ApplyClipboardPolicy(ClipboardPolicy()); break;
                case DetailedLogSetting: DetailedLogChanged(value); break;
            }
        }
        catch (BastionException ex)
        {
            _ = ShowModal("Setting not changed", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null);
        }
    }

    /// <summary>Settings › Terminal › Edit themes. Changes reach open tabs and the colours menu when the editor closes.</summary>
    internal ThemeEditorForm? ThemeEditorForSnapshot { get; private set; }
    internal Task EditThemesForSnapshot() => EditThemesAsync();

    private async Task EditThemesAsync()
    {
        if (_modal is not null) return;
        var dirty = false;
        var form = new ThemeEditorForm(() => dirty = true, id => { SetSetting("terminal.theme", id); dirty = true; }, _appearance.TerminalTheme);
        ThemeEditorForSnapshot = form;
        void Apply()
        {
            if (!dirty) return;
            dirty = false;
            BuildTerminalColorsMenu();
            SetTerminalTheme(_appearance.TerminalTheme);
        }
        // V13-B6: from Settings it is a page of the Settings window (heading, Back to Terminal), like every other page,
        // not a dialog over it. Without the Settings window (snapshot runs) it stays a dialog.
        if (_settingsWindow is not null)
        {
            ShowSettingsSubpage("Terminal themes", form.Body, form.Field, Apply);
            return;
        }
        await ShowModal("Terminal themes", form.Body, primary: "Close", cancel: null, focus: form.Field, wide: true);
        Apply();
    }

    /// <summary>What leaving the open Settings subpage must do (apply its changes); null when a category page is shown.</summary>
    private Action? _leaveSettingsSubpage;

    /// <summary>
    /// A page opened from a Settings row (Edit themes), shown in the Settings window's own page area with the page
    /// heading and a Back row to the category, as the category pages are. The sidebar stays; a category click, Back,
    /// Esc or closing the window leaves it and runs <paramref name="leave"/>.
    /// </summary>
    private void ShowSettingsSubpage(string title, UIElement body, Control? focus, Action leave)
    {
        if (_settingsWindow is not { } w) return;
        LeaveSettingsSubpage();
        var parent = _settingsCategory;
        var back = new HyperlinkButton { Content = Ui.IconLabel(new FontIcon { Glyph = "\uE72B", FontSize = 12 }, w.PageTitle), Padding = new Thickness(0) };
        AutomationProperties.SetName(back, "Back to " + w.PageTitle);
        AutomationProperties.SetAutomationId(back, "SettingsSubpageBack");
        back.Click += (_, _) => { _settingsCategory = parent; ShowSettingsPage(); };
        var page = new StackPanel { Spacing = Ui.Double("Space12"), Children = { back, body } };
        _leaveSettingsSubpage = leave;
        w.Show(w.Sidebar, title, page);
        focus?.Focus(FocusState.Programmatic);
    }

    /// <summary>Leave the open subpage, if any (its changes are applied). True when one was open.</summary>
    private bool LeaveSettingsSubpage()
    {
        if (_leaveSettingsSubpage is not { } leave) return false;
        _leaveSettingsSubpage = null;
        leave();
        return true;
    }

    /// <summary>Settings › SSH › SSH config sources: sources, placeholders, change preview and refresh.</summary>
    internal SshSourcesForm? SshSourcesForSnapshot { get; private set; }
    internal Task EditSshSourcesForSnapshot() => EditSshSourcesAsync();

    private async Task EditSshSourcesAsync()
    {
        if (_modal is not null) return;
        var form = SshSourcesForSnapshot = new SshSourcesForm(SessionDataDir, _library, () => ReloadThenSave(null));
        await ShowModal("SSH config sources", form.Body, primary: "Close", cancel: null, focus: form.Field, wide: true);
    }

    /// <summary>The settings' links, each to the Windows page that does it (SettingsClient.HandledLinks lists them).</summary>
    private async Task OpenLinkAsync(string link)
    {
        switch (link)
        {
            case "credential-manager": OpenCredentialManager(); break;
            case "vaultwarden": await OverSettingsAsync(VaultwardenAsync); break;
            case "lock-credentials": LockCredentials(); break;
            case "keyboard-shortcuts": OpenSettings("keyboard"); break;
            case "window-current-size": UseCurrentWindowSize(); break;
            case "workspace-manager": OpenWorkspaceManager(); FrontMainFromSettings(); break;
            case "terminal-themes": await EditThemesAsync(); break; // a Settings page now (V13-B6), not a dialog over it
            case "ssh-sources": await OverSettingsAsync(EditSshSourcesAsync); break;
            case "check-updates": await OverSettingsAsync(CheckForUpdatesAsync); break;
            case "ssh-import": await OverSettingsAsync(() => ImportSshAsync(SshWorkflow.UserDir(SessionDataDir), SshConfigLocation.SystemFile)); break;
            case { } d when d.StartsWith("defaults:", StringComparison.Ordinal):
                var protocol = d["defaults:".Length..];
                // The same label as More › Type defaults ("Web defaults", not "WEB defaults").
                var label = AddConnectionForm.Protocols.FirstOrDefault(p => p.Id == protocol).Label ?? protocol.ToUpperInvariant();
                await OverSettingsAsync(() => EditDefaultsAsync(new EditorTarget.Type(protocol, label)));
                break;
        }
    }

    // ---- Credential Manager page: the local vault and Vaultwarden in one place ----

    /// <summary>Build the Credential Manager window's page; <paramref name="open"/> false only refreshes an open window.</summary>
    private void ShowCredentialManagerPage(bool open = false)
    {
        if (!open && !ToolWindowOpen(CredentialsWindowId)) return;
        var content = new StackPanel { Spacing = Ui.Double("SectionGap") };
        content.Children.Add(SectionHeader("Local vault"));
        var vaultNote = Ui.Text("Passwords and SSH keys saved on this PC. The vault key is protected by Windows for your account (DPAPI).", "CaptionSecondaryTextStyle");
        vaultNote.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(vaultNote);
        StackPanel? add = new() { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8") };
        if (_credentials is null)
        {
            // Locked: listing would open the vault again, so a lock (by hand or after idle) would undo itself here.
            content.Children.Add(Ui.Text("Locked. The key is not in memory; Windows unwraps it again when a credential is used.", "BodyTextStyle"));
            if (_vaultError is { } why) content.Children.Add(CodedErrorText("APP", why));
            add.Children.Add(PageButton("Unlock", async () =>
            {
                if (await ConfirmVaultOpenAsync()) UnlockLocalVault();
                ShowCredentialManagerPage();
            }));
        }
        else
        {
            try
            {
                var list = OpenCredentials().List();
                if (list.Count == 0)
                {
                    // V13 layout audit (c): an empty state with no buttons; the header's + adds.
                    content.Children.Add(CredentialsEmptyState());
                }
                foreach (var c in list) content.Children.Add(CredentialRow(c));
            }
            catch (BastionException ex)
            {
                content.Children.Add(CodedErrorText("APP", ex.Message));
            }
        }
        if (add is { Children.Count: > 0 }) content.Children.Add(add); // locked: Unlock

        content.Children.Add(SectionHeader("Vaultwarden"));
        var unlocked = _vaultwarden is { IsUnlocked: true };
        var setUp = false;
        string status;
        try
        {
            var config = Vaultwarden.Config;
            setUp = config.ServerUrl is { Length: > 0 };
            status = unlocked ? $"Unlocked as {config.Email} on {config.ServerUrl}"
                : config.ServerUrl is { Length: > 0 } ? $"Locked ({config.Email} on {config.ServerUrl})" : "Not set up";
        }
        catch (BastionException ex) { status = ex.Message; }
        // U33: Vaultwarden is one row: its status, and its action at the right.
        var vwRow = new Grid { ColumnSpacing = Ui.Double("Space12") };
        vwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        vwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var vwStatus = Ui.Text(status, "BodyTextStyle");
        vwStatus.TextWrapping = TextWrapping.Wrap;
        vwStatus.VerticalAlignment = VerticalAlignment.Center;
        vwRow.Children.Add(vwStatus);
        var vw = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8") };
        vw.Children.Add(PageButton(unlocked ? "Logins and Re-sync…" : setUp ? "Unlock…" : "Set Up…", () => _ = VaultwardenFromPageAsync()));
        if (unlocked) vw.Children.Add(PageButton("Lock Vaultwarden", () => { _vaultwarden?.Lock(); ShowCredentialManagerPage(); }));
        Grid.SetColumn(vw, 1);
        vwRow.Children.Add(vw);
        content.Children.Add(vwRow);
        if (unlocked)
        {
            try
            {
                var items = Vaultwarden.Items.Items;
                content.Children.Add(Ui.Text($"{items.Count} login{(items.Count == 1 ? "" : "s")}", "CaptionSecondaryTextStyle"));
                foreach (var i in items.Take(50)) content.Children.Add(LabelValue(i.Name, i.Username ?? "—"));
            }
            catch (BastionException ex) { content.Children.Add(CodedErrorText("APP", ex.Message)); }
        }
        // U33: the shortcut is in the tooltip, not the label; the external providers (KeePass, HashiCorp Vault…, as in
        // the Mac's Credential Manager, diff row 17) are in the header's "…" menu.
        var lockAll = new Button { Content = "Lock Credentials", Style = Ui.Style("SubtleButtonStyle") };
        AutomationProperties.SetName(lockAll, "Lock Credentials");
        ToolTipService.SetToolTip(lockAll, ShortcutText("lock-credentials") is { } k ? $"Lock Credentials ({k})" : "Lock Credentials");
        lockAll.Click += (_, _) => LockCredentials();
        var providers = new MenuFlyoutItem { Text = "Credential Providers…" };
        providers.Click += (_, _) => _ = ShowProvidersAsync();
        var more = new Button { Content = Ui.Icon("GlyphMore", "IconSize"), Style = Ui.Style("SubtleButtonStyle"), Flyout = new MenuFlyout { Items = { providers } } };
        AutomationProperties.SetName(more, "More actions");
        ToolTipService.SetToolTip(more, "More actions");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space4"), Children = { CredentialAddMenu(), lockAll, more } };
        ShowToolWindow(CredentialsWindowId, "Credential Manager", CredentialsWindowSize, content, actions, open);
    }

    /// <summary><c>terminal.scrollback</c> on one pane; the core validated the value when it was saved.</summary>
    private static void ApplyScrollback(TerminalView pane, string value)
    {
        if (!int.TryParse(value, out var lines)) return;
        try { pane.SetScrollback(lines); }
        catch (BastionException) { /* the pane keeps its current history size */ }
    }

    /// <summary>V13 layout audit (c): the Credential Manager's one add, a + menu in its header (Add Password…, Add SSH
    /// Key…); disabled while the local vault is locked (Unlock is in the page).</summary>
    private Button CredentialAddMenu()
    {
        var password = new MenuFlyoutItem { Text = "Add Password…" };
        password.Click += (_, _) => _ = NewCredentialFromPageAsync(sshKey: false);
        var key = new MenuFlyoutItem { Text = "Add SSH Key…" };
        key.Click += (_, _) => _ = NewCredentialFromPageAsync(sshKey: true);
        var add = new Button
        {
            Content = Ui.Icon("GlyphAdd", "IconSize"), Style = Ui.Style("SubtleButtonStyle"), IsEnabled = _credentials is not null,
            Flyout = new MenuFlyout { Items = { password, key } },
        };
        AutomationProperties.SetName(add, "Add credential");
        ToolTipService.SetToolTip(add, "Add a password or SSH key");
        return add;
    }

    /// <summary>U33: no vault entries yet. An icon, a title and one line; the adds are in the header.</summary>
    private StackPanel CredentialsEmptyState()
    {
        var icon = new FontIcon { Glyph = FluentIcons.Object("credential"), FontFamily = FluentIcons.FamilyFor(FluentIcons.Object("credential")), FontSize = Ui.Double("EmptyStateIconSize"), Foreground = Ui.Brush(RootGrid, "TextTertiaryBrush") };
        return new StackPanel
        {
            Spacing = Ui.Double("Space8"), HorizontalAlignment = HorizontalAlignment.Center, Padding = Ui.Thickness("EmptyStatePadding"),
            Children =
            {
                icon,
                // V13 visual audit V4: the shared empty-state order (icon, bold title, one line, actions), as SheetEmptyState.
                new TextBlock { Text = "No credentials", Style = Ui.Style("BodyStrongTextStyle"), HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Use + to add a password or SSH key.", Style = Ui.Style("BodySecondaryTextStyle"), HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
    }

    /// <summary>A page action in the start page's quiet style (design audit U33: no default bordered buttons).</summary>
    private static Button PageButton(string label, Action click)
    {
        var b = new Button { Content = label, Style = Ui.Style("FilledButtonStyle") };
        b.Click += (_, _) => click();
        return b;
    }

    private Grid CredentialRow(CredentialDto c)
    {
        var row = new Grid { ColumnSpacing = Ui.Double("Space12"), MinHeight = Ui.Double("ControlHeight") };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var detail = $"{c.KindLabel} for {c.Username}{(c.Folder is { Length: > 0 } f ? " · " + f : "")}";
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(c.Name, "BodyTextStyle"), Ui.Text(detail, "CaptionSecondaryTextStyle") } });
        var edit = new Button { Style = Ui.Style("SubtleButtonStyle"), Content = Ui.Icon("GlyphEdit", "IconSize") };
        ToolTipService.SetToolTip(edit, "Edit");
        AutomationProperties.SetName(edit, "Edit " + c.Name);
        edit.Click += (_, _) => _ = EditCredentialFromPageAsync(c);
        var remove = new Button { Style = Ui.Style("SubtleButtonStyle"), Content = Ui.Icon("GlyphDelete", "IconSize") };
        ToolTipService.SetToolTip(remove, "Remove");
        AutomationProperties.SetName(remove, "Remove " + c.Name);
        remove.Click += (_, _) => _ = RemoveCredentialFromPageAsync(c);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space4"), Children = { edit, remove } };
        Grid.SetColumn(actions, 1);
        row.Children.Add(actions);
        return row;
    }

    private async Task NewCredentialFromPageAsync(bool sshKey)
    {
        await OverToolAsync(CredentialsWindowId, () => SaveCredentialAsync(new NewCredentialForm(sshKey, pickKeyFile: PickUploadFile)));
        ShowCredentialManagerPage();
    }

    private async Task EditCredentialFromPageAsync(CredentialDto c)
    {
        await OverToolAsync(CredentialsWindowId, () => SaveCredentialAsync(new NewCredentialForm(false, c, PickUploadFile)));
        ShowCredentialManagerPage();
    }

    private async Task RemoveCredentialFromPageAsync(CredentialDto c)
    {
        var body = ErrorText($"“{c.Name}” ({c.KindLabel.ToLowerInvariant()} for {c.Username}) will be deleted from the vault. Connections that use it will have no credential.");
        await OverToolAsync(CredentialsWindowId, async () =>
        {
            if (!await ShowModal("Remove credential?", body, primary: "Remove", cancel: "Cancel", focusCancel: true)) return;
            try
            {
                OpenCredentials().Remove(c.Id);
                OpenCredentials().Save();
                UpdateInspector(Selected);
            }
            catch (BastionException ex) { await ShowModal("Could not remove the credential", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); }
        });
        ShowCredentialManagerPage();
    }

    private async Task VaultwardenFromPageAsync()
    {
        await OverToolAsync(CredentialsWindowId, VaultwardenAsync);
        ShowCredentialManagerPage();
    }

    // ---- Snapshot mode hooks (SnapshotRunner, BASTION_SNAPSHOT_SETTINGS) ----

    internal void SearchSettingsForSnapshot(string query)
    {
        _settingsQuery = query;
        ShowSettingsPage();
    }

    /// <summary>Snapshot only: record a chord on the Keyboard page as a key press would.</summary>
    internal Task RecordShortcutForSnapshot(string id, string chord) => NewKeyboardPage().RecordForSnapshot(id, chord);

    internal IReadOnlyList<string> ShortcutLinesForSnapshot() =>
        Shortcuts.List().Where(s => WindowsCommands.Contains(s.Id)).Select(s => $"{s.Label}: {(s.Chord is null ? "none" : Chords.Display(s.Chord))}{(s.IsDefault ? "" : " (changed)")}").ToList();

    internal bool DispatchForSnapshot(VirtualKey key, bool ctrl, bool alt, bool shift, bool inTerminal) => DispatchShortcut(key, ctrl, alt, shift, inTerminal);

    internal bool PageOpenForSnapshot => PageHost?.Visibility == Visibility.Visible;

    internal int TabCountForSnapshot => _tabs.Count;

    /// <summary>Snapshot only: pick an option in the open dialog's list with this header and scroll it into view.</summary>
    internal string ChooseModalOptionForSnapshot(string header, string option)
    {
        static IEnumerable<DependencyObject> All(DependencyObject d)
        {
            yield return d;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                foreach (var c in All(VisualTreeHelper.GetChild(d, i))) yield return c;
        }
        var combos = All(ModalBody).OfType<ComboBox>().ToList();
        if (combos.FirstOrDefault(c => c.Header as string == header) is not { } combo) return $"no list {header} among {combos.Count}";
        combo.SelectedItem = option;
        if (FindAncestor<ScrollViewer>(combo) is not { Content: UIElement list } scroller) return "no scroller";
        var y = combo.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        combo.Focus(FocusState.Programmatic); // the focused first field would scroll itself back into view
        var moved = scroller.ChangeView(null, Math.Max(0, y - 40), null, disableAnimation: true);
        return $"scroll to {y:F0} of {scroller.ScrollableHeight:F0}: {moved}";
    }
}

/// <summary>A repeating UI-thread timer that lives as long as the window.</summary>
internal sealed class DispatcherQueueTimerHolder
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;

    public DispatcherQueueTimerHolder(Microsoft.UI.Dispatching.DispatcherQueue queue, TimeSpan interval, Action tick)
    {
        _timer = queue.CreateTimer();
        _timer.Interval = interval;
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => tick();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();
}
