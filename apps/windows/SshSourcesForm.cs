using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

/// <summary>
/// Settings › SSH › SSH config sources: which OpenSSH files are read, the shared-config placeholders, and a preview of
/// what changed in those files since the last import (added / changed / removed hosts) with a Refresh that applies it.
/// Removed hosts are marked, never deleted. All rules live in the core (sshworkflow).
/// </summary>
internal sealed class SshSourcesForm
{
    private readonly string _dir;
    private readonly LibraryClient _library;
    private readonly Action _changed;
    // Design audit U53: the Mac's grouped form. Switches in card rows (label left, switch right), one card per section
    // (GroupedRows), the section headings above and the notes under each card.
    private readonly ToggleSwitch _configD = Switch("Scan config.d for files not included by config");
    private readonly ToggleSwitch _usePlaceholders = Switch("Placeholders such as <user>");
    private readonly ToggleSwitch _overrides = Switch("Personal overrides");
    private readonly ToggleSwitch _detect = Switch("Detect changes after a manual pull");
    private readonly TextBox _sshDir = new() { PlaceholderText = "%USERPROFILE%\\.ssh", MinWidth = DirBoxWidth };
    private readonly ToggleSwitch _importAdded = Switch("Also import new hosts", on: true);
    private readonly Border _placeholdersHost = new();
    private readonly Border _changesHost = new();
    private readonly List<FrameworkElement> _placeholderRows = [];
    private readonly List<FrameworkElement> _changeRows = [];
    private readonly TextBlock _lastSynced = Ui.Text("", "CaptionSecondaryTextStyle");
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private SshWorkflowSettings _settings = new(false, false, false, false, null);

    /// <summary>The directory box's width: a path, not a sentence (a genuine content constraint).</summary>
    private const double DirBoxWidth = 240;

    public StackPanel Body { get; } = new() { Spacing = Ui.Double("Space8") };
    public Control Field => _detect;

    public SshSourcesForm(string dataDir, LibraryClient library, Action changed)
    {
        _dir = dataDir; _library = library; _changed = changed;
        AutomationProperties.SetAutomationId(_configD, "ssh-configd");
        AutomationProperties.SetAutomationId(_detect, "ssh-detect");
        AutomationProperties.SetAutomationId(_usePlaceholders, "ssh-placeholders");
        AutomationProperties.SetAutomationId(_overrides, "ssh-overrides");
        AutomationProperties.SetAutomationId(_sshDir, "ssh-dir");
        AutomationProperties.SetName(_sshDir, "SSH directory");
        AutomationProperties.SetAutomationId(_status, "ssh-status");
        AutomationProperties.SetAutomationId(_lastSynced, "ssh-last-synced");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Assertive);
        var refresh = new Button { Content = "Check for changes", Style = Ui.Style("FilledButtonStyle") };
        var apply = new Button { Content = "Sync now", Style = Ui.Style("FilledButtonStyle") };
        AutomationProperties.SetAutomationId(refresh, "ssh-check");
        AutomationProperties.SetAutomationId(apply, "ssh-apply");

        Body.Children.Add(Heading("Sources"));
        Body.Children.Add(GroupedRows.Group(
            Row("Scan config.d for files not included by config", _configD),
            Row("Placeholders such as <user>", _usePlaceholders),
            Row("Personal overrides", _overrides),
            Row("Detect changes after a manual pull", _detect),
            Row("Directory", _sshDir)));
        Body.Children.Add(Caption("Each option works on its own. Config files are only read: Gantry never edits, commits or pushes them. Manual connections need none of this."));

        Body.Children.Add(Heading("Placeholder values"));
        Body.Children.Add(_placeholdersHost);

        Body.Children.Add(Heading("Changes since the last import"));
        _lastSynced.VerticalAlignment = VerticalAlignment.Center;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), Children = { refresh, apply } };
        Body.Children.Add(GroupedRows.Group(Row(actions, _lastSynced), Row("Also import new hosts", _importAdded)));
        Body.Children.Add(_changesHost);
        Body.Children.Add(Caption("Changed hosts are updated; your favourites, tags, notes and overrides stay. Removed hosts are kept and marked, not deleted."));
        Body.Children.Add(_status);

        _configD.Toggled += (_, _) => SaveIfChanged();
        _detect.Toggled += (_, _) => SaveIfChanged();
        _usePlaceholders.Toggled += (_, _) => SaveIfChanged();
        _overrides.Toggled += (_, _) => SaveIfChanged();
        _sshDir.LostFocus += (_, _) => { if (_sshDir.Text.Trim() != (_settings.SshDir ?? "")) Save(); };
        refresh.Click += (_, _) => Run(ShowChanges);
        apply.Click += (_, _) => Run(Apply);
        Run(Load);
    }

    /// <summary>A switch with no On/Off text beside it (the row's label says what it is).</summary>
    private static ToggleSwitch Switch(string name, bool on = false)
    {
        var t = new ToggleSwitch { IsOn = on, OnContent = null, OffContent = null, MinWidth = 0 };
        AutomationProperties.SetName(t, name);
        return t;
    }

    /// <summary>A card row: the label on the left, the control on the right.</summary>
    private static Grid Row(string label, FrameworkElement control)
    {
        var text = Ui.Text(label, "BodyTextStyle");
        text.TextWrapping = TextWrapping.Wrap;
        return Row(text, control);
    }

    private static Grid Row(FrameworkElement left, FrameworkElement right)
    {
        var row = new Grid { ColumnSpacing = Ui.Double("Space12"), MinHeight = Ui.Double("ControlHeight") };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.VerticalAlignment = VerticalAlignment.Center;
        right.VerticalAlignment = VerticalAlignment.Center;
        right.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        return row;
    }

    private static TextBlock Heading(string text)
    {
        var t = Ui.Text(text, "BodyStrongTextStyle");
        t.Margin = new Thickness(0, Ui.Double("Space8"), 0, 0);
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
        return t;
    }

    private static TextBlock Caption(string text)
    {
        var t = Ui.Text(text, "CaptionSecondaryTextStyle");
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    /// <summary>Load sets the switches too; only a change by the user saves.</summary>
    private bool _loading;
    private void SaveIfChanged() { if (!_loading) Save(); }

    /// <summary>Snapshot runs only: what the dialog shows, as text.</summary>
    internal IEnumerable<string> LinesForSnapshot() =>
        _placeholderRows.Concat(_changeRows).Select(c => c switch { TextBox b => $"{AutomationProperties.GetName(b)} = {b.Text}", TextBlock t => t.Text, _ => "" })
            .Prepend($"config.d={_configD.IsOn} placeholders={_usePlaceholders.IsOn} overrides={_overrides.IsOn} watch={_detect.IsOn} dir={_sshDir.Text}").Append("status: " + _status.Text);

    private void Load()
    {
        _settings = SshWorkflow.Settings(_dir);
        _loading = true;
        try
        {
            _configD.IsOn = _settings.ScanConfigD;
            _detect.IsOn = _settings.ChangeDetection;
            _usePlaceholders.IsOn = _settings.Placeholders;
            _overrides.IsOn = _settings.Overrides;
        }
        finally { _loading = false; }
        _sshDir.Text = _settings.SshDir ?? "";
        ShowPlaceholders();
        ShowChanges();
    }

    /// <summary>The placeholder card: one row per name (mono, with how often it is used) and its value box.</summary>
    private void ShowPlaceholders()
    {
        _placeholderRows.Clear();
        var rows = new List<UIElement>();
        if (_usePlaceholders.IsOn != true) rows.Add(Keep(Note("Placeholders are off.")));
        else
        {
            var p = SshWorkflow.Placeholders(_dir);
            var names = p.Values.Keys.Union(p.Used.Keys).OrderBy(n => n).ToList();
            if (names.Count == 0) rows.Add(Keep(Note("No placeholders found in the sources.")));
            foreach (var name in names)
            {
                var label = new StackPanel { Spacing = 0 };
                var mono = Ui.Text("<" + name + ">", "BodyTextStyle");
                mono.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas");
                label.Children.Add(mono);
                if (p.Used.TryGetValue(name, out var n)) label.Children.Add(Ui.Text($"used by {n} host{(n == 1 ? "" : "s")}", "CaptionSecondaryTextStyle"));
                var box = new TextBox { Text = p.Values.GetValueOrDefault(name, ""), MinWidth = DirBoxWidth };
                AutomationProperties.SetName(box, "Placeholder " + name);
                box.LostFocus += (_, _) => Run(() => { SshWorkflow.SetPlaceholder(_dir, name, box.Text); Say("Saved placeholder " + name + "."); });
                _placeholderRows.Add(box);
                rows.Add(Row(label, box));
            }
        }
        _placeholdersHost.Child = GroupedRows.Group(rows);
    }

    /// <summary>Remember a row's text for the snapshot, and return it.</summary>
    private TextBlock Keep(TextBlock t) { _placeholderRows.Add(t); return t; }

    private void Save() => Run(() =>
    {
        var dir = _sshDir.Text.Trim();
        var next = _settings with
        {
            ScanConfigD = _configD.IsOn, Placeholders = _usePlaceholders.IsOn,
            Overrides = _overrides.IsOn, ChangeDetection = _detect.IsOn, SshDir = dir.Length == 0 ? null : dir,
        };
        SshWorkflow.SetSettings(_dir, next);
        _settings = next;
        Say("Saved.");
        ShowPlaceholders();
        ShowChanges();
    });

    /// <summary>The change card: one row per added, changed or removed host, or a note.</summary>
    private void ShowChanges()
    {
        _changeRows.Clear();
        var rows = new List<UIElement>();
        TextBlock Line(TextBlock t) { _changeRows.Add(t); rows.Add(t); return t; }
        if (_detect.IsOn != true) Line(Note("Change watching is off."));
        else
        {
            var c = SshWorkflow.Changes(_dir);
            _lastSynced.Text = c.LastSyncedSecs is { } s ? "Last synced " + DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime.ToString("g") : "Never synced";
            // Like the macOS sheet: without a baseline the note comes first and every host is still listed as new.
            if (!c.HasBaseline) Line(Note("No baseline yet: every host counts as new. Importing or refreshing sets the baseline."));
            if (c.Hosts.Count == 0) Line(Note("No changes: the library matches the config files."));
            foreach (var h in c.Hosts)
            {
                var detail = h.Kind == "changed" ? ": " + string.Join(", ", h.Fields.Select(f => $"{f.Field} {f.Old ?? "—"} → {f.New ?? "—"}")) : "";
                var t = Ui.Text($"{Char.ToUpper(h.Kind[0])}{h.Kind[1..]}: {h.Alias}{detail}", "BodyTextStyle");
                t.TextWrapping = TextWrapping.Wrap;
                Line(t);
            }
        }
        _changesHost.Child = GroupedRows.Group(rows);
    }

    private void Apply()
    {
        var r = SshWorkflow.ApplyRefresh(_dir, _library, _importAdded.IsOn);
        _changed();
        ShowChanges();
        Say($"Synced: {r.Added} added, {r.Updated} updated, {r.MarkedRemoved} marked removed.");
    }

    /// <summary>A secondary line that wraps to the dialog width instead of running past its edge.</summary>
    private static TextBlock Note(string text)
    {
        var t = Ui.Text(text, "BodySecondaryTextStyle");
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    private void Run(Action a)
    {
        try { a(); }
        catch (BastionException ex) { Say(ex.Message); }
    }

    private void Say(string text) { _status.Text = text; AutomationProperties.SetName(_status, text); }
}
