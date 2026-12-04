using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

// Tasks page, design C (Native Mac TasksPage.swift, #1158): one row per task (V13-WIN-TASKS, was a card) with its command, scope and last result,
// Run (saved scope, else pick), Run on… and More (Edit, Favourite, Delete). Hooks attached to folders and connections are
// listed below. Ad-hoc commands go through Run Command… (Run Command on Hosts). The last result is a tally only.
public sealed partial class MainWindow
{
    private string _taskFilter = "";
    /// <summary>A long task name truncates here so the command keeps most of the row.</summary>
    private const double TaskNameMaxWidth = 240;
    private const double HookWhenWidth = 140;
    private const uint TaskExampleTimeoutSecs = 30;

    /// <summary>Built-in quick checks offered while the library has none of them (SSH, 30 s, trusted after save).</summary>
    private static readonly (string Name, string Program, string[] Args)[] TaskExamples =
    [
        ("Uptime check", "uptime", []),
        ("Disk space", "df", ["-h", "/"]),
    ];

    private void ShowTaskManagerPage()
    {
        if (_pageKind != "tasks") return;
        List<TaskDto> all;
        try { all = TaskClient.List(_library); }
        catch (BastionException ex) { ShowSheet("Tasks", CodedErrorText("APP", ex.Message)); return; }
        // As the Mac sheet (TasksPage.swift, parity row 51): saved tasks only. The built-in checks (Ping, DNS Lookup…) stay
        // in Run Task menus; the page starts empty with Add Examples in the title row.
        var ordered = all.Where(t => !t.Builtin).OrderByDescending(t => t.Favorite).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var content = new StackPanel { Spacing = Ui.Double("Space12") };
        if (ordered.Count == 0) content.Children.Add(Ui.Text("No saved tasks. Add the examples or create one.", "BodySecondaryTextStyle"));
        var built = ordered.Select(t => (Row: TaskRow(t), Task: t)).ToList();
        // V13-WIN-TASKS: one dense row per task across the sheet's full width (was fixed-width five-line cards that left
        // half the sheet empty). Rows sit in one stroked group, as GroupedRows (Settings).
        var rows = new StackPanel();
        AutomationProperties.SetName(rows, "Tasks");
        void Fill()
        {
            rows.Children.Clear();
            foreach (var (row, task) in built)
                if (FilterMatches(_taskFilter, task.Name, task.Program, string.Join(' ', task.Args), TaskSummary(task))) rows.Children.Add(row);
            for (var i = 0; i < rows.Children.Count; i++)
                ((Border)rows.Children[i]).BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0);
        }
        Fill();
        var list = new Border
        {
            BorderThickness = new Thickness(1),
            Background = Ui.Brush(RootGrid, "DialogCommandBackgroundBrush"),
            BorderBrush = Ui.Brush(RootGrid, "DialogStrokeBrush"),
            CornerRadius = Ui.Radius("RadiusLarge"),
            Child = rows,
            Visibility = ordered.Count == 0 ? Visibility.Collapsed : Visibility.Visible,
        };
        var actions = TaskPageActions(all);
        actions.Children.Insert(0, ListFilterBox(_taskFilter, "Name or command", f => { _taskFilter = f; Fill(); }));
        content.Children.Add(list);
        content.Children.Add(TaskHooksSection(all));
        ShowSheet("Tasks", content, meta: actions, wide: true, fullWidth: true);
    }

    private StackPanel TaskPageActions(List<TaskDto> all)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space4") };
        var missing = TaskExamples.Where(e => all.All(t => t.Name != e.Name)).ToList();
        if (missing.Count > 0)
        {
            var examples = PageAction("Add Examples", () => AddTaskExamples(missing), "GlyphSparkle");
            ToolTipService.SetToolTip(examples, "Add examples: " + string.Join(", ", missing.Select(e => e.Name)));
            bar.Children.Add(examples);
        }
        bar.Children.Add(PageAction("Run Command…", () => _ = MultiExecAsync(), "GlyphTerminal"));
        bar.Children.Add(PageAction("New Task…", () => _ = EditTaskAsync(null), "GlyphAdd"));
        return bar;
    }

    private static Button PageAction(string label, Action click, string glyph)
    {
        var b = new Button { Content = Ui.Icon(glyph), Style = Ui.Style("SubtleButtonStyle") };
        AutomationProperties.SetName(b, label.TrimEnd('…'));
        ToolTipService.SetToolTip(b, label.TrimEnd('…'));
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>
    /// One task row, the Mac card's information in its order: name (★), runs on; the command in mono; scope and last result;
    /// Run, Run on… and More at the right. Two text lines per task instead of five.
    /// </summary>
    private Border TaskRow(TaskDto t)
    {
        var scope = LoadTaskScope(t);
        var last = TaskLastResultStore.Load(TaskStoreKey.For(_library, t.Id));
        var commandText = t.Builtin ? TaskSummary(t) : string.Join(' ', new[] { t.Program }.Concat(t.Args));
        var command = new TextBlock { Text = commandText, FontFamily = Ui.Mono(), FontSize = Ui.Double("MonoFontSize"), TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true };
        ToolTipService.SetToolTip(command, commandText);
        var lastText = last is null ? "Not run yet" : $"{last.Summary} · {RelativeTime(last.At)}";
        var detail = new Grid { ColumnSpacing = Ui.Double("Space12") };
        detail.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detail.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var scopeLine = CardLine(TaskScopeText(scope));
        var lastLine = CardLine(lastText);
        Grid.SetColumn(lastLine, 1);
        detail.Children.Add(scopeLine);
        detail.Children.Add(lastLine);
        var text = new StackPanel { Spacing = Ui.Double("Space4"), VerticalAlignment = VerticalAlignment.Center, Children = { TaskRowHead(t, command), detail } };
        var buttons = TaskRowButtons(t, scope is not null);
        var grid = new Grid { ColumnSpacing = Ui.Double("Space12") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(text);
        grid.Children.Add(buttons);
        var row = new Border
        {
            Padding = new Thickness(Ui.Double("Space12"), Ui.Double("Space8"), Ui.Double("Space8"), Ui.Double("Space8")),
            BorderBrush = Ui.Brush(RootGrid, "DialogStrokeBrush"),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), // the whole row takes the right-click
            Child = grid,
        };
        AutomationProperties.SetName(row, "Task " + t.Name);
        AttachTaskMenu(row, t);
        return row;
    }

    /// <summary>Name (★) and runs-on, then the command filling the rest of the line.</summary>
    private static Grid TaskRowHead(TaskDto t, TextBlock command)
    {
        var title = Ui.Text(t.Name + (t.Favorite ? " ★" : ""), "BodyStrongTextStyle");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.MaxWidth = TaskNameMaxWidth;
        ToolTipService.SetToolTip(title, t.Name); // the full name when it is cut
        var runs = Ui.Text(t.Builtin ? "Built-in" : t.RunOn == "ssh" ? "SSH" : "This PC", "CaptionSecondaryTextStyle");
        command.VerticalAlignment = runs.VerticalAlignment = title.VerticalAlignment = VerticalAlignment.Center;
        var head = new Grid { ColumnSpacing = Ui.Double("Space8") };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(runs, 1);
        Grid.SetColumn(command, 2);
        head.Children.Add(title);
        head.Children.Add(runs);
        head.Children.Add(command);
        return head;
    }

    private StackPanel TaskRowButtons(TaskDto t, bool hasScope)
    {
        var run = new Button { Content = "Run", Style = Ui.Style("AccentButtonStyle") };
        AutomationProperties.SetName(run, "Run task " + t.Name);
        ToolTipService.SetToolTip(run, hasScope ? "Run on the saved scope" : "Choose a connection");
        run.Click += (_, _) => _ = RunTaskSavedAsync(t);
        var runOn = new Button { Content = "Run on…" };
        AutomationProperties.SetName(runOn, $"Run task {t.Name} on");
        runOn.Click += (_, _) => _ = RunTaskOnAsync(t);
        var more = new Button { Content = Ui.Icon("GlyphMore", "IconSize"), Style = Ui.Style("SubtleButtonStyle"), Flyout = TaskCardMenu(t) };
        AutomationProperties.SetName(more, "More for " + t.Name);
        ToolTipService.SetToolTip(more, "More");
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), VerticalAlignment = VerticalAlignment.Center, Children = { run, runOn, more } };
    }

    private static TextBlock CardLine(string text)
    {
        var line = Ui.Text(text, "CaptionSecondaryTextStyle");
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(line, text);
        return line;
    }

    private MenuFlyout TaskCardMenu(TaskDto t)
    {
        var menu = new MenuFlyout();
        foreach (var item in TaskMenuItems(t, withRun: false)) menu.Items.Add(item);
        return menu;
    }

    /// <summary>
    /// TABBAR-WIN (Mac #1277, owner round 3 item 9 and round 4 item 2): one task menu for the card's More button, a right-click on
    /// a card and a task row in the library tree. Built-in tasks edit in place; Restore Default drops the edit (the core keeps
    /// the built-in's hooks and favourite); Edit a Copy… saves a new task.
    /// </summary>
    private List<MenuFlyoutItemBase> TaskMenuItems(TaskDto t, bool withRun)
    {
        var items = new List<MenuFlyoutItemBase>();
        void Add(string text, string name, string? tip, Action click)
        {
            var item = new MenuFlyoutItem { Text = text };
            AutomationProperties.SetName(item, name);
            if (tip is not null) ToolTipService.SetToolTip(item, tip);
            item.Click += (_, _) => click();
            items.Add(item);
        }
        if (withRun)
        {
            Add("Run", "Run task " + t.Name, "Run on the saved scope, or choose", () => _ = RunTaskSavedAsync(t));
            Add("Run on…", $"Run task {t.Name} on", null, () => _ = RunTaskOnAsync(t));
            AutomationProperties.SetAutomationId(items[^1], "TaskRunOn");
            items.Add(new MenuFlyoutSeparator());
        }
        Add(t.Favorite ? "Remove from Favourites" : "Add to Favourites", (t.Favorite ? "Remove from favourites: " : "Add to favourites: ") + t.Name, null,
            () => SetTaskFavorite(t, !t.Favorite));
        Add("Edit…", "Edit task " + t.Name, t.Builtin ? "Edit this built-in task; Restore Default undoes it" : null, () => _ = EditTaskAsync(t));
        if (t.Builtin && t.Kind == "custom")
            Add("Restore Default", "Restore default: " + t.Name, "Drop your edit of this built-in task", () => _ = RestoreTaskDefaultAsync(t));
        Add("Edit a Copy…", "Edit a copy of task " + t.Name, "Save as a new task", () => _ = EditTaskAsync(t with { Id = "", Builtin = false, Favorite = false, Name = t.Name + " copy" }, copy: true));
        if (t.Builtin) return items;
        items.Add(new MenuFlyoutSeparator());
        Add("Delete", "Delete task " + t.Name, null, () => _ = RemoveTaskAsync(t));
        return items;
    }

    private Task RestoreTaskDefaultAsync(TaskDto t)
    {
        try
        {
            TaskClient.Remove(_library, t.Id); // on a built-in id the core restores the default
            Announce("Default restored " + t.Name);
        }
        catch (BastionException ex) { return ShowModal("Could not restore the default", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); }
        ShowTaskManagerPage();
        RefreshApplicationSection();
        return Task.CompletedTask;
    }

    private string TaskScopeText(TaskTargetChoice? scope)
    {
        if (scope is null) return "Scope: choose on first run";
        if (scope.FolderId is { } f) return "Scope: folder " + (FindFolder(f)?.Name ?? "(deleted)");
        var names = scope.ConnectionIds.Select(id => FindItem(_roots, id)?.Name).OfType<string>().ToList();
        return "Scope: " + (names.Count <= 3 ? string.Join(", ", names) : $"{names.Count} hosts");
    }

    private static string RelativeTime(DateTime at)
    {
        var ago = DateTime.UtcNow - at;
        return ago.TotalMinutes < 1 ? "just now"
            : ago.TotalHours < 1 ? $"{(int)ago.TotalMinutes} min ago"
            : ago.TotalDays < 1 ? $"{(int)ago.TotalHours} h ago"
            : at.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
    }

    /// <summary>Run: the saved scope straight into the grid; without one, the single-connection run (selection first).</summary>
    private async Task RunTaskSavedAsync(TaskDto t)
    {
        if (_modal is not null) return;
        if (LoadTaskScope(t) is not { } scope) { await RunTaskAsync(t, null); return; }
        var targets = TaskTargets(scope);
        if (targets.Count == 0) { await RunTaskOnAsync(t); return; }
        await RunTaskOnTargetsAsync(t, targets);
        ShowTaskManagerPage();
    }

    /// <summary>Every hook on every folder and connection: when, what, and where it is attached.</summary>
    private StackPanel TaskHooksSection(List<TaskDto> tasks)
    {
        var section = new StackPanel { Spacing = Ui.Double("Space4") };
        section.Children.Add(Ui.Text("Hooks", "SectionHeaderTextStyle"));
        var rows = new List<(string When, string What, string Owner)>();
        void Walk(IEnumerable<TreeItem> items)
        {
            foreach (var i in items.Where(i => !i.IsGroup && (i.Folder is not null || i.Connection is not null)))
            {
                try
                {
                    foreach (var h in TaskHookClient.Hooks(_library, i.Id))
                        rows.Add((HookWhen(h.When, h.TargetOrTask), h.TargetOrTask == "snippet" ? "Snippet" : tasks.FirstOrDefault(t => t.Id == h.TaskId)?.Name ?? "Missing task", i.Name));
                }
                catch (BastionException) { /* an item removed meanwhile */ }
                Walk(i.Children);
            }
        }
        Walk(_roots);
        if (rows.Count == 0)
        {
            var none = Ui.Text("None. Attach tasks to a folder or connection from its right-click menu (Attached Tasks…).", "CaptionSecondaryTextStyle");
            none.TextWrapping = TextWrapping.Wrap;
            section.Children.Add(none);
        }
        foreach (var (when, what, owner) in rows) section.Children.Add(HookLine(when, what, owner));
        return section;
    }

    private static Grid HookLine(string when, string what, string owner)
    {
        var line = new Grid { ColumnSpacing = Ui.Double("Space8") };
        foreach (var w in new[] { new GridLength(HookWhenWidth), new GridLength(1, GridUnitType.Star), GridLength.Auto })
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        TextBlock[] cells = [Ui.Text(when, "CaptionSecondaryTextStyle"), Ui.Text(what, "CaptionTextStyle"), Ui.Text(owner, "CaptionSecondaryTextStyle")];
        for (var c = 0; c < cells.Length; c++) { cells[c].TextTrimming = TextTrimming.CharacterEllipsis; Grid.SetColumn(cells[c], c); line.Children.Add(cells[c]); }
        AutomationProperties.SetName(line, $"{when}: {what} on {owner}");
        return line;
    }

    private static string HookWhen(string when, string target) => (when, target) switch
    {
        (_, "multi_host") => "All hosts",
        ("before_connect", _) => "Before connect",
        ("after_connect", _) => "After connect",
        ("after_disconnect", _) => "After disconnect",
        _ => when,
    };

    /// <summary>Saves the example checks the library lacks; each is trusted, as a task the user saves here is (T01).</summary>
    private void AddTaskExamples(IEnumerable<(string Name, string Program, string[] Args)> missing)
    {
        try
        {
            foreach (var e in missing)
            {
                var id = TaskClient.Save(_library, new TaskDto("", e.Name, false, false, "custom", e.Program, [.. e.Args], "ssh", TaskExampleTimeoutSecs));
                TaskHookClient.Trust(_library, id, SessionDataDir);
            }
            Announce("Examples added");
        }
        catch (BastionException ex) { _ = ShowModal("Could not add the examples", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); }
        ShowTaskManagerPage();
    }
}

/// <summary>A task's last run on this PC: the tally only ("3 ok · 1 failed") and when, never the output.</summary>
public sealed record TaskLastResult(string Summary, DateTime At);

/// <summary>Each task's last result, in %LOCALAPPDATA%\Bastion\task-last.json (task ids, tallies and times; no output, no secrets).</summary>
internal static class TaskLastResultStore
{
    private static string Path => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gantry", "task-last.json");

    private static Dictionary<string, TaskLastResult> Read()
    {
        try { return File.Exists(Path) ? JsonSerializer.Deserialize(File.ReadAllText(Path), TaskLastJson.Default.DictionaryStringTaskLastResult) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    internal static TaskLastResult? Load(string key) => Read().GetValueOrDefault(key);

    internal static void Save(string key, string summary)
    {
        if (summary.Length == 0) return;
        var all = new Dictionary<string, TaskLastResult>(Read()) { [key] = new TaskLastResult(summary, DateTime.UtcNow) };
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, JsonSerializer.Serialize(all, TaskLastJson.Default.DictionaryStringTaskLastResult));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine($"task result not saved: {ex.Message}"); }
    }
}

[JsonSerializable(typeof(Dictionary<string, TaskLastResult>))]
internal sealed partial class TaskLastJson : JsonSerializerContext { }

/// <summary>The key both task stores use: the library file and the task id, so libraries never share a scope or a result.</summary>
internal static class TaskStoreKey
{
    internal static string For(LibraryClient library, string taskId) =>
        (library.Path.Length == 0 ? "" : System.IO.Path.GetFullPath(library.Path).ToLowerInvariant()) + "|" + taskId;
}
