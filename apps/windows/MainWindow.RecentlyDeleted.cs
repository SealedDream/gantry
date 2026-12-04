using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Bastion.Shell;

// Recently Deleted (B10): Delete moves folders and connections here; Restore puts them back until the keep time
// (`library.deleted-retention-days`) passes. Inline secrets stay in the vault until then: every prune goes through
// bastion_credentials_prune_inline, which keeps the tree plus Recently Deleted. Ctrl+Z in the tree restores the last delete.
public sealed partial class MainWindow
{
    internal const string RetentionSetting = "library.deleted-retention-days";
    internal const string RestoreDeletedCapability = "restore-deleted";
    private DispatcherTimer? _purgeTimer;
    /// <summary>The last item deleted to Recently Deleted, for Ctrl+Z in the tree.</summary>
    private string? _lastTrashed;
    /// <summary>UI tests: seconds added to the clock, so a suite can pass the keep time.</summary>
    internal static long ClockOffsetForTest;

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ClockOffsetForTest;

    private uint RetentionDays()
    {
        try { return uint.TryParse(Settings.Get(RetentionSetting), out var d) ? d : 30; }
        catch (BastionException) { return 30; }
    }

    /// <summary>Once, from the constructor: the purge at start and every 24 hours, and Ctrl+Z in the tree.</summary>
    private void HookRecentlyDeleted()
    {
        // The first purge runs after the first frame (StartDeferredServices, WIN-STARTUP).
        _purgeTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(24) };
        _purgeTimer.Tick += (_, _) => PurgeDeleted();
        _purgeTimer.Start();
        var undo = new KeyboardAccelerator { Key = VirtualKey.Z, Modifiers = VirtualKeyModifiers.Control, ScopeOwner = Tree };
        undo.Invoked += (sender, e) => { e.Handled = true; _ = UndoDeleteAsync(); };
        Tree.KeyboardAccelerators.Add(undo);
        // No "Ctrl+Z" key-tip over the tree when it takes focus or the pointer rests on it (seen in the UI-3/4 shots).
        Tree.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    /// <summary>Delete inline secrets of connections in neither the tree nor Recently Deleted (only while the vault is open).</summary>
    private void PruneInlineSecrets()
    {
        if (_credentials is not { } vault) return;
        try { vault.PruneInline(_library); }
        catch (BastionException ex) { Announce("Could not tidy saved passwords: " + ex.Message); }
    }

    /// <summary>
    /// Forget the connection history of connections dropped for good, so connection-history.json holds live
    /// connections only (grow-only stores audit, 2026-11-16). History is informational: a failure is not announced.
    /// </summary>
    private void ForgetHistory(IReadOnlyList<string> goneConnectionIds)
    {
        if (_demo) return;
        foreach (var id in goneConnectionIds)
        {
            try { ConnectionHistory.Forget(HistoryDir, id); }
            catch (BastionException ex) { AppLog.Warn("connection history not pruned: " + ex.Message); return; }
        }
    }

    /// <summary>Drop what is past the keep time; prune and save only when something was dropped.</summary>
    internal void PurgeDeleted(uint? days = null)
    {
        try
        {
            if (_library.DeletedItems().Count == 0) return;
            var purged = _library.PurgeDeleted(Now(), days ?? RetentionDays());
            if (purged.Count == 0) return;
            ForgetHistory(purged);
            SaveLibrary();
            PruneInlineSecrets();
            if (_pageKind == "deleted") ShowRecentlyDeletedPage();
        }
        catch (BastionException ex) { Announce("Could not clear old deleted items: " + ex.Message); }
    }

    /// <summary>Delete one tree item the way the user does: to Recently Deleted, or for good when the keep time is Off.</summary>
    private void TrashItem(string id)
    {
        var days = RetentionDays();
        var gone = _library.Trash(id, Now(), days);
        _lastTrashed = days > 0 ? id : null;
        if (gone.Count == 0) return;
        PruneInlineSecrets();
        ForgetHistory(gone);
    }

    private async Task UndoDeleteAsync()
    {
        if (_lastTrashed is not { } id) return;
        _lastTrashed = null;
        // Restored or purged since (the Recently Deleted page): nothing to undo.
        try { if (_library.DeletedItems().All(d => d.Id != id)) return; }
        catch (BastionException) { return; }
        await RestoreDeletedAsync(id);
    }

    private void RecentlyDeleted_Click(object sender, RoutedEventArgs e) => OpenRecentlyDeleted();

    internal void OpenRecentlyDeleted()
    {
        _pageKind = "deleted";
        ShowRecentlyDeletedPage();
    }

    private void ShowRecentlyDeletedPage()
    {
        if (_pageKind != "deleted") return;
        var days = RetentionDays();
        var content = new StackPanel { Spacing = Ui.Double("Space8") };
        var keep = Ui.Text(days == 0 ? "Keep: off" : $"Keep: {days} days", "CaptionSecondaryTextStyle");
        ToolTipService.SetToolTip(keep, "Items are deleted for good after this time. Change it in Settings › General.");
        AutomationProperties.SetName(keep, "Recently Deleted keep time");
        IReadOnlyList<DeletedItemDto> items = [];
        try { items = _library.DeletedItems(); }
        catch (BastionException ex) { content.Children.Add(CodedErrorText("APP", ex.Message)); }
        if (items.Count == 0)
            content.Children.Add(SheetEmptyState("GlyphDelete", "Nothing deleted", days == 0 ? "Keep time is off." : $"Deleted items stay here {days} days."));
        // As the Mac (PARITY-B11, audit row 70): a table (Name / From / Deleted); select rows, then Restore or Delete… in
        // the footer. Double-click or Enter restores, Delete asks to delete for good, right-click offers both.
        var list = DeletedTable(items, content);
        var empty = new Button { Content = "Empty…", IsEnabled = items.Count > 0 };
        ToolTipService.SetToolTip(empty, "Delete everything here for good");
        AutomationProperties.SetName(empty, "Empty Recently Deleted");
        empty.Click += (_, _) => _ = EmptyDeletedAsync();
        var delete = new Button { Content = "Delete…", IsEnabled = false };
        ToolTipService.SetToolTip(delete, "Delete the selected items for good");
        AutomationProperties.SetName(delete, "Delete the selected items permanently");
        delete.Click += (_, _) => _ = DeletePermanentlyAsync(SelectedDeleted(list));
        var restore = new Button { Content = "Restore", Style = Ui.Style("AccentButtonStyle"), IsEnabled = false };
        ToolTipService.SetToolTip(restore, "Put back in its folder, or at the top if the folder is gone");
        AutomationProperties.SetName(restore, "Restore the selected items");
        restore.Click += (_, _) => _ = RestoreDeletedAsync(SelectedDeleted(list));
        if (list is not null)
            list.SelectionChanged += (_, _) => restore.IsEnabled = delete.IsEnabled = list.SelectedItems.Count > 0;
        // V13 layout audit (b+c): with nothing deleted there is nothing to restore or empty, so no disabled actions;
        // the empty state is centred in the sheet.
        if (items.Count == 0)
        {
            ShowSheet("Recently Deleted", content, meta: keep, wide: true, empty: true);
            return;
        }
        ShowSheet("Recently Deleted", content, meta: keep, leading: [empty, delete], wide: true);
        PageFooterRight.Children.Add(restore); // after Done, as the Mac's default button
    }

    /// <summary>Fixed column widths shared by the header and the rows, so they line up.</summary>
    private static Grid DeletedColumns()
    {
        var g = new Grid { ColumnSpacing = Ui.Double("Space8") };
        foreach (var w in new[] { new GridLength(2, GridUnitType.Star), new GridLength(1, GridUnitType.Star), new GridLength(170) })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return g;
    }

    private ListView? DeletedTable(IReadOnlyList<DeletedItemDto> items, StackPanel content)
    {
        if (items.Count == 0) return null;
        var header = DeletedColumns();
        header.Padding = new Thickness(Ui.Double("Space12"), 0, Ui.Double("Space12"), 0);
        foreach (var (col, text) in new[] { (0, "Name"), (1, "From"), (2, "Deleted") })
        {
            var h = Ui.Text(text, "CaptionSecondaryTextStyle");
            Grid.SetColumn(h, col);
            header.Children.Add(h);
        }
        content.Children.Add(header);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Extended, MaxHeight = Ui.Double("SheetMinHeight") };
        AutomationProperties.SetName(list, "Deleted items");
        foreach (var d in items.OrderByDescending(i => i.DeletedAt)) list.Items.Add(DeletedRow(d));
        list.DoubleTapped += (_, _) => { if (list.SelectedItems.Count > 0) _ = RestoreDeletedAsync(SelectedDeleted(list)); };
        list.KeyDown += (sender, e) =>
        {
            if (list.SelectedItems.Count == 0) return;
            if (e.Key == VirtualKey.Enter) { _ = RestoreDeletedAsync(SelectedDeleted(list)); e.Handled = true; }
            else if (e.Key == VirtualKey.Delete) { _ = DeletePermanentlyAsync(SelectedDeleted(list)); e.Handled = true; }
        };
        list.ContextRequested += (sender, e) =>
        {
            if (list.SelectedItems.Count == 0) return;
            var restore = new MenuFlyoutItem { Text = "Restore" };
            restore.Click += (_, _) => _ = RestoreDeletedAsync(SelectedDeleted(list));
            var remove = new MenuFlyoutItem { Text = "Delete Permanently…" };
            remove.Click += (_, _) => _ = DeletePermanentlyAsync(SelectedDeleted(list));
            var menu = new MenuFlyout { Items = { restore, new MenuFlyoutSeparator(), remove } };
            if (e.TryGetPosition(list, out var at)) menu.ShowAt(list, at); else menu.ShowAt(list);
            e.Handled = true;
        };
        content.Children.Add(list);
        return list;
    }

    private static List<DeletedItemDto> SelectedDeleted(ListView? list) =>
        list is null ? [] : list.SelectedItems.OfType<ListViewItem>().Select(i => i.Tag).OfType<DeletedItemDto>().ToList();

    private static ListViewItem DeletedRow(DeletedItemDto d)
    {
        var row = DeletedColumns();
        row.MinHeight = Ui.Double("ControlHeight");
        var when = DateTimeOffset.FromUnixTimeSeconds(d.DeletedAt).ToLocalTime().ToString("g");
        var name = Ui.Text(d.Name, "BodyTextStyle");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        if (d.Kind == "folder") ToolTipService.SetToolTip(name, Plural(d.ConnectionCount, "connection"));
        var from = Ui.Text(d.ParentName ?? "Library", "BodySecondaryTextStyle");
        from.TextTrimming = TextTrimming.CharacterEllipsis;
        from.VerticalAlignment = VerticalAlignment.Center;
        var deleted = Ui.Text(when, "BodySecondaryTextStyle");
        deleted.TextTrimming = TextTrimming.CharacterEllipsis;
        deleted.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(from, 1);
        Grid.SetColumn(deleted, 2);
        row.Children.Add(name);
        row.Children.Add(from);
        row.Children.Add(deleted);
        var item = new ListViewItem { Content = row, Tag = d, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(item, $"{d.Name}, from {d.ParentName ?? "the top of the library"}, deleted {when}");
        return item;
    }

    internal Task RestoreDeletedAsync(string id) => RestoreDeletedAsync(_library.DeletedItems().Where(d => d.Id == id).ToList());

    private async Task RestoreDeletedAsync(IReadOnlyList<DeletedItemDto> items)
    {
        if (items.Count == 0) return;
        var movedToTop = false;
        await Mutate(() =>
        {
            foreach (var d in items) movedToTop |= _library.Restore(d.Id).AtRootBecauseParentMissing;
            return items.Count == 1 ? items[0].Id : null;
        }, "Could not restore");
        if (movedToTop) Announce("Its folder is gone: restored to the top of the library.");
        if (_pageKind == "deleted") ShowRecentlyDeletedPage();
    }

    private async Task DeletePermanentlyAsync(IReadOnlyList<DeletedItemDto> items)
    {
        if (items.Count == 0) return;
        // As the Mac: the question names one item or the count, the names are listed, and Delete is red.
        var title = items.Count == 1 ? $"Delete “{items[0].Name}” permanently?" : $"Delete {items.Count} items permanently?";
        // Design audit U18: the names scroll inside the dialog, so a long selection keeps Delete and Cancel on screen.
        var names = Ui.Text(string.Join("\n", items.Select(d => d.Name)), "BodyTextStyle");
        names.TextWrapping = TextWrapping.Wrap;
        var body = new ScrollViewer { Content = names, MaxHeight = Ui.Double("DialogWidth") / 2, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(body, "Items to delete");
        if (!await ShowModal(title, body, primary: "Delete", cancel: "Cancel", focusCancel: true, destructive: true)) return;
        var gone = new List<string>();
        await Mutate(() => { foreach (var d in items) gone.AddRange(_library.DeletePermanently(d.Id)); return null; }, "Could not delete permanently");
        ForgetHistory(gone);
        PruneInlineSecrets();
        ShowRecentlyDeletedPage();
    }

    private async Task EmptyDeletedAsync()
    {
        var count = _library.DeletedItems().Count;
        var body = Ui.Text($"{Plural(count, "item")} cannot be restored afterwards.", "BodyTextStyle");
        body.TextWrapping = TextWrapping.Wrap;
        if (!await ShowModal("Empty Recently Deleted?", body, primary: "Empty", cancel: "Cancel", focusCancel: true, destructive: true)) return;
        IReadOnlyList<string> gone = [];
        await Mutate(() => { gone = _library.EmptyDeleted(); return null; }, "Could not empty Recently Deleted");
        ForgetHistory(gone);
        PruneInlineSecrets();
        ShowRecentlyDeletedPage();
    }

    private async Task SetRetentionOffAsync()
    {
        try
        {
            if (await ConfirmRetentionOffAsync()) Settings.Set(RetentionSetting, "0");
        }
        catch (BastionException ex) { await ShowModal("Setting not changed", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); }
        if (SettingsOpen) ShowSettingsPage();
    }

    /// <summary>Settings: switching the keep time to Off asks before what is kept is deleted; false keeps the old value.</summary>
    private async Task<bool> ConfirmRetentionOffAsync()
    {
        var count = _library.DeletedItems().Count;
        if (count == 0) return true;
        var body = Ui.Text($"{Plural(count, "kept item")} will be deleted for good.", "BodyTextStyle");
        body.TextWrapping = TextWrapping.Wrap;
        if (!await ShowModal("Turn off Recently Deleted?", body, primary: "Delete", cancel: "Cancel", focusCancel: true)) return false;
        PurgeDeleted(0);
        return true;
    }
}
