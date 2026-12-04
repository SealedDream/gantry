using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Bastion.Shell;

// Rename in place on a tree row, as the Mac outline does after New Folder (parity row 62): a text box over the row's name,
// text selected; Enter or leaving it renames, Esc keeps the current name. The core refuses a blank or clashing name.
public sealed partial class MainWindow
{
    private Popup? _inlineRename;
    private Action? _commitInlineRename;

    /// <summary>Close with the editor open: keep the typed name (the close handler saves nothing after this).</summary>
    private void CommitInlineRename() => _commitInlineRename?.Invoke();

    /// <summary>Open the editor on the row for <paramref name="id"/> once the tree has laid it out.</summary>
    /// The first folder in an empty library swaps the empty state for the tree, so its row can take a few layout passes:
    /// retry until it is there (batch 10 runner: save-on-close, persist-close and bulk-edit found no editor).
    private void BeginInlineRename(string id, long deadline = 0)
    {
        if (deadline == 0) deadline = Environment.TickCount64 + InlineRenameGiveUpMs;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (TreeItem.Find(ShownLibrary, id) is not { } item) return;
            if (Tree.ContainerFromItem(item) is not { } row || FindText(row, item.Name) is not { } label)
            {
                if (Environment.TickCount64 < deadline) _ = RetryInlineRenameAsync(id, deadline);
                return;
            }
            var at = label.TransformToVisual(RootGrid).TransformPoint(default);
            var rowAt = row.TransformToVisual(RootGrid).TransformPoint(default);
            var box = new TextBox
            {
                Text = item.Name, MinWidth = InlineRenameMinWidth, IsSpellCheckEnabled = false,
                Width = Math.Max(InlineRenameMinWidth, rowAt.X + row.ActualWidth - at.X - Ui.Double("Space8")),
            };
            AutomationProperties.SetName(box, "Folder name");
            var popup = _inlineRename = new Popup
            {
                Child = box, XamlRoot = RootGrid.XamlRoot,
                HorizontalOffset = at.X - Ui.Double("Space4"), VerticalOffset = rowAt.Y + (row.ActualHeight - InlineRenameHeight) / 2,
            };
            // The row's own name is hidden while the editor is over it: an unfocused TextBox's fill is see-through (the
            // refusal dialog takes focus), and the old name showed behind the typed one (q-dup2 shot).
            var labelOpacity = label.Opacity;
            label.Opacity = 0;
            var done = false;
            var refusing = false;
            void Finish(bool commit)
            {
                if (done || refusing) return;
                var name = box.Text.Trim();
                if (commit && name.Length > 0 && name != item.Name && FolderNameClash(item, name) is { } clash)
                {
                    // Refused: the editor stays open with the name selected, as the Mac's. The dialog opens after the key
                    // event: opened inside the editor's Enter, the same key press reached its OK at once, so it closed
                    // unseen and focus fell to the library switcher (q-dup manual capture, Windows 11).
                    refusing = true;
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
                    {
                        await ShowModal("Could not rename " + item.Name, Ui.Text(clash, "BodyTextStyle"), primary: "OK", cancel: null);
                        refusing = false;
                        if (done) return;
                        box.Focus(FocusState.Programmatic);
                        box.SelectAll();
                    });
                    return;
                }
                done = true;
                // The popup closes on the next turn, after focus has left the box: Enter and Escape land here from inside
                // the box's own key event, and closing it there faulted in WinUIEdit (WIN-MODAL-CLOSE-TEXTBOX).
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { popup.IsOpen = false; popup.Child = null; label.Opacity = labelOpacity; });
                _inlineRename = null;
                _commitInlineRename = null;
                if (commit && name.Length > 0 && name != item.Name)
                    _ = Mutate(() => { _library.Rename(id, name); return id; }, "Could not rename " + item.Name);
                FocusTreeSelection();
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Enter) { e.Handled = true; Finish(true); }
                else if (e.Key == VirtualKey.Escape) { e.Handled = true; Finish(false); }
            };
            // The + menu's flyout hands focus back to its button as it closes, after the editor took it: that early
            // focus loss closed the editor with the name unchanged, so the typed name never arrived (library-ui, no
            // duplicate dialog, 1.1 regression). Until the editor has settled a focus loss is not a commit; then focus
            // is taken back once, as ShowModal does for a dialog opened from a menu.
            var settled = false;
            box.LostFocus += (_, _) => { if (settled) Finish(true); };
            _commitInlineRename = () => Finish(true);
            popup.IsOpen = true;
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                settled = true;
                if (done || ReferenceEquals(FocusedElement, box)) return;
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            });
        });
    }

    /// <summary>
    /// Try again once the tree has laid out again (the new row is usually there after its next pass), or after
    /// <see cref="InlineRenameRetryMs"/> when no layout comes, whichever is first. Waiting the fixed delay alone added up
    /// to 50 ms to every New Folder whose row was not yet realized (V13-SPEED-FIX-WIN, click to field).
    /// </summary>
    private async Task RetryInlineRenameAsync(string id, long deadline)
    {
        using var stop = new CancellationTokenSource();
        var next = new TaskCompletionSource();
        void OnLayout(object? sender, object e) => next.TrySetResult();
        Tree.LayoutUpdated += OnLayout;
        try
        {
            var delay = Task.Delay(InlineRenameRetryMs, stop.Token);
            await Task.WhenAny(next.Task, delay);
            stop.Cancel(); // the layout came first: drop the fallback timer
        }
        finally { Tree.LayoutUpdated -= OnLayout; }
        BeginInlineRename(id, deadline);
    }

    /// <summary>The core allows twin names; the old New Folder dialog refused them, so the inline editor does too.</summary>
    private string? FolderNameClash(TreeItem item, string name)
    {
        var parent = item.ParentId is { } pid ? TreeItem.Find(_roots, pid) : null;
        var siblings = parent?.Children ?? (IEnumerable<TreeItem>)_roots;
        if (!siblings.Any(i => i.IsFolder && i.Id != item.Id && string.Equals(i.Name, name, StringComparison.CurrentCultureIgnoreCase))) return null;
        return $"A folder named “{name}” already exists {(parent is null ? "at the top level" : "in " + parent.Name)}.";
    }

    /// <summary>How long the editor waits for its row (wall time; layout passes can come much faster than 50 ms).</summary>
    private const int InlineRenameGiveUpMs = 1000;
    private const int InlineRenameRetryMs = 50;
    private const double InlineRenameMinWidth = 120;
    private const double InlineRenameHeight = 32;

    private static TextBlock? FindText(DependencyObject root, string text)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock t && t.Text == text) return t;
            if (FindText(child, text) is { } found) return found;
        }
        return null;
    }
}
