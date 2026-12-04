using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Bastion.Shell;

// LOG-CORE-02 on Windows (Native Mac: SessionLogsView.swift, SessionLogFiles.swift): the folder dashboard's Logs… lists
// the session logs of every connection in the folder and its subfolders. Where each connection's logs live comes from
// the core (session_log_plan). Filter by file or connection name, optionally by text inside the logs (first 8 MB of
// each); open, show in Explorer, export a copy. Read only: nothing here writes or deletes a log.
public sealed partial class MainWindow
{
    private sealed record LogFile(string Path, string Connection, DateTime Modified, long Bytes)
    {
        public string Name => System.IO.Path.GetFileName(Path);
    }

    /// <summary>Content search reads at most this much of each file (as the Mac).</summary>
    private const int LogSearchLimit = 8 * 1024 * 1024;

    private async Task ShowFolderLogsAsync(string folderId)
    {
        if (_modal is not null || TreeItem.Find(_roots, folderId) is not { } folder) return;
        await ShowSessionLogsAsync(folder.Name, AllConnections(folder.Children).Where(i => i.Connection is not null).ToList());
    }

    /// <summary>The connection page's Logs… (Mac ConnectionPage): the same list for one connection.</summary>
    private async Task ShowConnectionLogsAsync(TreeItem item)
    {
        if (_modal is not null || item.Connection is null) return;
        await ShowSessionLogsAsync(item.Name, [item]);
    }

    private async Task ShowSessionLogsAsync(string title, List<TreeItem> connections)
    {
        var (library, ctx) = (_library, SessionLogCtx);
        var files = await Task.Run(() => ListLogFiles(library, ctx, connections.Select(c => (c.Connection!.Id, c.Name)).ToList()));
        var shown = files;

        var filter = Ui.QuietField(new TextBox { PlaceholderText = "Filter", MinWidth = Ui.Double("Space32") * 4, MaxWidth = 320 });
        AutomationProperties.SetAutomationId(filter, "session-logs-filter");
        ToolTipService.SetToolTip(filter, "File or connection name");
        var content = new CheckBox { Content = "Search text", MinWidth = 0 };
        ToolTipService.SetToolTip(content, "Also match text inside the logs (first 8 MB of each)");
        var list = new ListView { SelectionMode = ListViewSelectionMode.Extended, Height = 320 };
        AutomationProperties.SetAutomationId(list, "session-logs");
        AutomationProperties.SetName(list, "Session logs");
        var none = Ui.Text("", "BodySecondaryTextStyle");
        none.HorizontalAlignment = HorizontalAlignment.Center;
        none.VerticalAlignment = VerticalAlignment.Center;
        var count = Ui.Text("", "CaptionSecondaryTextStyle");
        count.VerticalAlignment = VerticalAlignment.Center;
        var error = Ui.Text("", "CaptionTextStyle");

        // The selected logs, or all shown when none is selected (as the Mac's Export… and Show in Finder).
        List<LogFile> Chosen()
        {
            var picked = list.SelectedItems.OfType<ListViewItem>().Select(i => (LogFile)i.Tag).ToList();
            return picked.Count > 0 ? picked : shown;
        }
        void Show()
        {
            list.Items.Clear();
            foreach (var f in shown) list.Items.Add(LogRow(f));
            none.Text = shown.Count == 0 ? (files.Count == 0 ? "No session logs" : "No matches") : "";
            count.Text = shown.Count == 1 ? "1 file" : $"{shown.Count} files";
        }
        var version = 0;
        async Task Refilter()
        {
            var mine = ++version;
            var (q, deep) = (filter.Text.Trim(), content.IsChecked == true);
            var result = await Task.Run(() => FilterLogFiles(files, q, deep));
            if (mine != version) return; // a newer keystroke won
            shown = result;
            Show();
        }
        filter.TextChanged += (_, _) => _ = Refilter();
        content.Click += (_, _) => _ = Refilter();
        list.DoubleTapped += (_, _) => { foreach (var f in list.SelectedItems.OfType<ListViewItem>().Select(i => (LogFile)i.Tag)) OpenLogFile(f.Path); };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            foreach (var f in list.SelectedItems.OfType<ListViewItem>().Select(i => (LogFile)i.Tag)) OpenLogFile(f.Path);
        };

        var reveal = new Button { Content = "Show in Explorer" };
        ToolTipService.SetToolTip(reveal, "Reveal the selected log");
        reveal.Click += (_, _) => { if (Chosen().FirstOrDefault() is { } f) RevealInExplorer(f.Path); };
        var export = new Button { Content = "Export…" };
        ToolTipService.SetToolTip(export, "Copy the selected logs, or all shown, to a folder");
        AutomationProperties.SetAutomationId(export, "session-logs-export");
        export.Click += async (_, _) =>
        {
            var chosen = Chosen();
            if (chosen.Count == 0 || await PickExportFolder() is not { } dir) return;
            try { await Task.Run(() => ExportLogFiles(chosen, dir)); error.Text = ""; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error.Text = "Export failed: " + ex.Message; }
        };

        var header = new Grid { ColumnSpacing = Ui.Double("Space8") };
        foreach (var w in LogColumnWidths) header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        var titles = new[] { "Modified", "Connection", "File", "Size" };
        for (var i = 0; i < titles.Length; i++)
        {
            var t = Ui.Text(titles[i], "TableHeaderTextStyle");
            Grid.SetColumn(t, i);
            header.Children.Add(t);
        }
        header.Padding = new Thickness(Ui.Double("Space12"), 0, Ui.Double("Space12"), 0);
        var table = new Grid { Children = { list, none } };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), Children = { count, reveal, export } };
        var body = new StackPanel
        {
            Spacing = Ui.Double("Space8"),
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), Children = { filter, content } }, header, table, footer, error },
        };
        Show();
        reveal.IsEnabled = export.IsEnabled = files.Count > 0;
        await ShowModal(title, body, primary: "Done", cancel: null, wide: true, focus: filter);
    }

    /// <summary>Modified, Connection, File, Size (a genuine layout constraint: header and rows share them).</summary>
    private static readonly double[] LogColumnWidths = [150, 140, 260, 70];

    private static ListViewItem LogRow(LogFile f)
    {
        var row = new Grid { ColumnSpacing = 8 };
        foreach (var w in LogColumnWidths) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        string[] cells = [f.Modified.ToString("g"), f.Connection, f.Name, FileSize(f.Bytes)];
        for (var i = 0; i < cells.Length; i++)
        {
            var t = new TextBlock { Text = cells[i], TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            if (i == 2) ToolTipService.SetToolTip(t, f.Path);
            Grid.SetColumn(t, i);
            row.Children.Add(t);
        }
        var item = new ListViewItem { Content = row, Tag = f };
        AutomationProperties.SetName(item, $"{f.Name}, {f.Connection}, {cells[0]}, {cells[3]}");
        return item;
    }

    private static string FileSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };

    /// <summary>Log files (.log and rotated .log.N) directly in each connection's log folder, newest first.</summary>
    private static List<LogFile> ListLogFiles(LibraryClient library, SessionLogContext ctx, List<(string Id, string Name)> connections)
    {
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in connections)
        {
            try
            {
                if (Path.GetDirectoryName(library.SessionLogPlan(id, ctx).Path) is { Length: > 0 } dir) folders.TryAdd(dir, name);
            }
            catch (BastionException) { } // a connection without a log plan has no logs to list
        }
        var files = new List<LogFile>();
        foreach (var (dir, name) in folders)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var info in new DirectoryInfo(dir).EnumerateFiles())
                    if (IsLogName(info.Name) && !info.Attributes.HasFlag(FileAttributes.Hidden))
                        files.Add(new LogFile(info.FullName, name, info.LastWriteTime, info.Length));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("session logs not listed: " + ex.GetType().Name); }
        }
        return files.OrderByDescending(f => f.Modified).ThenByDescending(f => f.Name, StringComparer.Ordinal).ToList();
    }

    private static bool IsLogName(string name)
    {
        if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) return true;
        var i = name.LastIndexOf(".log.", StringComparison.OrdinalIgnoreCase);
        return i >= 0 && name.Length > i + 5 && name[(i + 5)..].All(char.IsAsciiDigit);
    }

    private static List<LogFile> FilterLogFiles(List<LogFile> files, string query, bool content)
    {
        if (query.Length == 0) return files;
        return files.Where(f => f.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || f.Connection.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || (content && LogContains(f.Path, query))).ToList();
    }

    private static bool LogContains(string path, string text)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[(int)Math.Min(stream.Length, LogSearchLimit)];
            var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Encoding.UTF8.GetString(buffer, 0, read).Contains(text, StringComparison.CurrentCultureIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Copies each log into <paramref name="dir"/>; an existing name gets " 2", " 3"… (never overwrites).</summary>
    private static void ExportLogFiles(List<LogFile> files, string dir)
    {
        foreach (var f in files)
        {
            var target = Path.Combine(dir, f.Name);
            for (var n = 2; File.Exists(target); n++) target = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(f.Name)} {n}{Path.GetExtension(f.Name)}");
            File.Copy(f.Path, target);
        }
    }

    private static void OpenLogFile(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) { AppLog.Warn("open log failed: " + ex.NativeErrorCode); }
    }

    private async Task<string?> PickExportFolder()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFolderAsync())?.Path;
    }
}
