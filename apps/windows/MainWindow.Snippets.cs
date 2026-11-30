using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

/// <summary>
/// Terminal tab menu → Start or Stop Session Log and Snippets… (as Native Mac's Session menu). Logging goes through the
/// core (C ABI 58; a saved connection's log is planned by the core, C ABI 138, MainWindow.SessionLog.cs); snippets use the shared core
/// store (C ABI 64), which refuses secrets and asks for a confirmation before a multi-line send.
/// </summary>
public sealed partial class MainWindow
{
    private string SessionLogsDir => Path.Combine(SessionDataDir, "session-logs");

    private SnippetStore? _snippets;
    private SnippetStore Snippets => _snippets ??= new SnippetStore(SessionDataDir);

    private static TerminalView? PaneOf(WorkspaceTab tab) => tab.Panes?.Focused ?? tab.View;

    private void AddSessionToolItems(MenuFlyout menu, WorkspaceTab tab)
    {
        if (tab.View is null) return;
        var log = new MenuFlyoutItem { Text = "Start Session Log" };
        var snippets = new MenuFlyoutItem { Text = "Snippets…" };
        AutomationProperties.SetName(snippets, "Snippets");
        log.Click += (_, _) => _ = ToggleSessionLogAsync(tab);
        snippets.Click += (_, _) => _ = ShowSnippetsAsync(tab);
        menu.Opening += (_, _) =>
        {
            var view = PaneOf(tab);
            var alive = view is not null && !view.Session.IsDisposed;
            log.Text = alive && view!.Session.IsLogging ? "Stop Session Log" : "Start Session Log";
            AutomationProperties.SetName(log, log.Text);
            log.IsEnabled = snippets.IsEnabled = alive;
        };
        menu.Items.Add(log);
        menu.Items.Add(snippets);
    }

    private async Task ToggleSessionLogAsync(WorkspaceTab tab)
    {
        if (PaneOf(tab) is not { } view || view.Session.IsDisposed) return;
        if (view.Session.IsLogging)
        {
            try { view.Session.FinishLog("stopped by user"); }
            catch (BastionException ex) { AppLog.Warn("Session log footer not written: " + ex.Message); }
            if (ReferenceEquals(view, tab.View)) { _loggedTabs.Remove(tab); tab.Bar?.SetLog(null); }
            await ShowModal("Session log stopped", Ui.Text($"{tab.Title} is no longer logged.", "BodyTextBlockStyle"), primary: "OK", cancel: null);
            return;
        }
        try
        {
            var path = StartTabLog(tab, view);
            if (ReferenceEquals(view, tab.View)) tab.Bar?.SetLog(path);
            await ShowModal("Session log started", Ui.Text(Path.GetFileName(path), "BodyStrongTextStyle"), primary: "OK", cancel: null, caption: path);
        }
        catch (Exception ex) when (ex is BastionException or IOException or UnauthorizedAccessException)
        {
            await ShowModal("Could not start the session log", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null);
        }
    }

    /// <summary>
    /// LOG-01: start the log on a saved connection's tab when its "Log session output" property is on (folder
    /// inheritance included), on open and after a reconnect swaps in a new session (each session gets a new file).
    /// No dialog: the session bar shows "Logging" with the path. A failure never stops the connection; it shows one
    /// message on the bar and is announced once.
    /// </summary>
    private void AutoStartSessionLog(WorkspaceTab tab)
    {
        if (tab.ConnectionId is not { } id || tab.View is not { } view || view.Session.IsDisposed || view.Session.IsLogging) return;
        try
        {
            if (!_library.SessionLog(id)) { tab.Bar?.SetLog(null); return; }
            tab.Bar?.SetLog(StartTabLog(tab, view));
        }
        catch (Exception ex) when (ex is BastionException or IOException or UnauthorizedAccessException)
        {
            var problem = "Session logging did not start: " + ex.Message;
            tab.Bar?.SetLog(null, problem);
            Announce(problem);
        }
    }

    /// <summary>Replace $Variables$ (Mac: snippets.substitute-variables); kept for this run.</summary>
    private bool _snippetVariables;

    /// <summary>
    /// As the Mac sheet (TerminalTools.swift, parity row 33): Search at the top; the list, or the empty state with
    /// Add Snippet…; Add/Edit swap in the form; a bar with Replace $Variables$, + ✎ 🗑 and "Sends to the focused session";
    /// Done and Send.
    /// </summary>
    private async Task ShowSnippetsAsync(WorkspaceTab tab)
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = Ui.Double("DialogWidth") / 2 };
        AutomationProperties.SetName(list, "Snippet list");
        var error = Ui.Text("", "CaptionTextStyle");
        error.TextWrapping = TextWrapping.Wrap;
        var filterText = "";
        var emptyTitle = Ui.Text("No snippets", "BodyStrongTextStyle");
        var empty = new StackPanel { Spacing = Ui.Double("Space8"), HorizontalAlignment = HorizontalAlignment.Center };
        var listView = new StackPanel { Spacing = Ui.Double("Space8") };
        var editView = new StackPanel { Spacing = Ui.Double("Space8"), Visibility = Visibility.Collapsed };
        SnippetDto? editing = null;

        var name = new TextBox { Header = "Name" };
        AutomationProperties.SetName(name, "New snippet name");
        var text = new TextBox { Header = "Command", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64 };
        AutomationProperties.SetName(text, "New snippet command");

        void ShowEdit(SnippetDto? s)
        {
            editing = s;
            name.Text = s?.Name ?? "";
            text.Text = s?.Text ?? "";
            error.Text = "";
            listView.Visibility = Visibility.Collapsed;
            editView.Visibility = Visibility.Visible;
            name.Focus(FocusState.Programmatic);
        }

        void ShowList()
        {
            editView.Visibility = Visibility.Collapsed;
            listView.Visibility = Visibility.Visible;
        }

        void Reload()
        {
            list.Items.Clear();
            try
            {
                foreach (var s in Snippets.Search().Where(s => FilterMatches(filterText, s.Name, s.Text)))
                {
                    var item = new ListViewItem { Content = s.Name, Tag = s };
                    AutomationProperties.SetName(item, s.Name);
                    ToolTipService.SetToolTip(item, s.Text);
                    list.Items.Add(item);
                }
                error.Text = "";
            }
            catch (BastionException ex) { error.Text = ex.Message; }
            emptyTitle.Text = filterText.Length == 0 ? "No snippets" : "No matches";
            empty.Visibility = list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = list.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        SnippetDto? Selected() => list.SelectedItem is ListViewItem { Tag: SnippetDto s } ? s : null;

        var emptyIcon = Ui.Icon("GlyphDocument", "EmptyStateIconSize");
        emptyIcon.HorizontalAlignment = emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
        var emptyLine = Ui.Text("Save commands you type often and send them to a session.", "BodySecondaryTextStyle");
        emptyLine.TextWrapping = TextWrapping.Wrap;
        emptyLine.TextAlignment = TextAlignment.Center;
        var addFirst = new Button { Content = "Add Snippet…", HorizontalAlignment = HorizontalAlignment.Center, Style = Ui.Style("AccentButtonStyle") };
        addFirst.Click += (_, _) => ShowEdit(null);
        empty.Children.Add(emptyIcon);
        empty.Children.Add(emptyTitle);
        empty.Children.Add(emptyLine);
        empty.Children.Add(addFirst);

        var add = new Button().Quiet("GlyphAdd", "Add Snippet…");
        AutomationProperties.SetName(add, "New snippet");
        add.Click += (_, _) => ShowEdit(null);
        var edit = new Button().Quiet("GlyphEdit", "Edit…");
        AutomationProperties.SetName(edit, "Edit snippet");
        edit.Click += (_, _) => { if (Selected() is { } s) ShowEdit(s); };
        var delete = new Button().Quiet("GlyphDelete", "Delete");
        AutomationProperties.SetName(delete, "Delete snippet");
        delete.Click += (_, _) =>
        {
            if (Selected() is not { } s) return;
            try { Snippets.Remove(s.Id); Reload(); }
            catch (BastionException ex) { error.Text = ex.Message; }
        };
        list.SelectionChanged += (_, _) => edit.IsEnabled = delete.IsEnabled = Selected() is not null;

        var save = new Button { Content = "Save", Style = Ui.Style("AccentButtonStyle") };
        AutomationProperties.SetName(save, "Add snippet");
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrEmpty(text.Text)) { error.Text = "Enter a name and a command."; return; }
            try
            {
                if (editing is { } old && old.Name != name.Text.Trim()) Snippets.Remove(old.Id);
                Snippets.Put(name.Text.Trim(), NormalizeNewlines(text.Text));
                ShowList();
                Reload();
            }
            catch (BastionException ex) { error.Text = ex.Message; }
        };
        var cancelEdit = new Button { Content = "Cancel" };
        AutomationProperties.SetName(cancelEdit, "Cancel snippet edit");
        cancelEdit.Click += (_, _) => { ShowList(); error.Text = ""; };

        var variables = new CheckBox { Content = "Replace $Variables$", IsChecked = _snippetVariables };
        ToolTipService.SetToolTip(variables, "Fill $Host$, $Username$, $Port$ and the like from the focused session's connection before sending; $$ sends a literal $.");
        variables.Click += (_, _) => _snippetVariables = variables.IsChecked == true;
        var note = Ui.Text("Sends to the focused session", "CaptionSecondaryTextStyle");
        note.VerticalAlignment = VerticalAlignment.Center;

        Reload();
        var filter = ListFilterBox("", "Search", f => { filterText = f; Reload(); }); // TABBAR-WIN
        filter.HorizontalAlignment = HorizontalAlignment.Right;
        listView.Children.Add(filter);
        listView.Children.Add(empty);
        listView.Children.Add(list);
        listView.Children.Add(variables);
        listView.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space4"),
            Children = { add, edit, delete, note },
        });
        editView.Children.Add(name);
        editView.Children.Add(text);
        editView.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancelEdit, save },
        });
        var body = new StackPanel { Spacing = Ui.Double("Space8"), Children = { listView, editView, error } };
        bool Validate()
        {
            if (editView.Visibility == Visibility.Visible) { error.Text = "Save or cancel the snippet first."; return false; }
            if (Selected() is not null) return true;
            error.Text = "Choose a snippet to send.";
            return false;
        }
        if (!await ShowModal("Snippets", body, primary: "Send", cancel: "Done", validate: Validate, focus: list, wide: true)) return;
        if (Selected() is not { } chosen) return;
        if (_snippetVariables) await SendSnippetWithVariablesAsync(tab, chosen);
        else await SendSnippetAsync(tab, chosen);
    }

    /// <summary>Replace $Variables$ from the tab's saved connection, then send to the focused pane (Mac SnippetVariables).</summary>
    private async Task SendSnippetWithVariablesAsync(WorkspaceTab tab, SnippetDto snippet)
    {
        if (PaneOf(tab) is not { } view || view.Session.IsDisposed) return;
        string filled;
        try
        {
            if (tab.ConnectionId is not { } id) throw new BastionException("The focused session has no saved connection to fill variables from.");
            filled = _library.Substitute(id, snippet.Text);
        }
        catch (BastionException ex) { await ShowModal("Snippet not sent", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); return; }
        var lines = filled.Trim('\r', '\n');
        if (lines.Contains('\n'))
        {
            var ask = Ui.Text($"“{snippet.Name}” has {snippet.Lines} lines. Each line runs as it arrives.", "BodyTextBlockStyle");
            if (!await ShowModal($"Send to {tab.Title}?", ask, primary: "Send", cancel: "Cancel", focusCancel: true)) return;
            view.Session.Paste(lines);
            view.Session.Write("\r");
        }
        else view.Session.Write(lines + "\r");
    }

    private async Task SendSnippetAsync(WorkspaceTab tab, SnippetDto snippet)
    {
        if (PaneOf(tab) is not { } view || view.Session.IsDisposed) return;
        var targets = new[] { view.Session };
        try
        {
            var r = Snippets.Send(snippet.Id, targets, confirmed: false, Sessions);
            if (!r.NeedsConfirm) return;
            var ask = Ui.Text($"“{snippet.Name}” has {snippet.Lines} lines. Each line runs as it arrives.", "BodyTextBlockStyle");
            if (!await ShowModal($"Send to {tab.Title}?", ask, primary: "Send", cancel: "Cancel", focusCancel: true)) return;
            Snippets.Send(snippet.Id, targets, confirmed: true, Sessions);
        }
        catch (BastionException ex) { await ShowModal("Snippet not sent", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); }
    }

    /// <summary>WinUI's TextBox ends lines with a lone CR; the core store counts lines by LF.</summary>
    private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}
