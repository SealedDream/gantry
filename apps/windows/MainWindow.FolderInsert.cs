using System.Collections.Generic;
using System.Linq;
using Bastion.Shell.Interop;

namespace Bastion.Shell;

/// <summary>
/// WIN-SPEED-NEWFOLDER (V13-SPEED-FIX-WIN): New Folder puts the new, empty folder into the shown tree itself instead of
/// re-reading the whole library from the core. On a 5,000-connection library that full read and rebuild held the UI
/// thread for about 100 ms on every New Folder (sheet-open stall 154 ms, click to rename field p95 269 ms on .100).
/// The core appends a new folder to its parent's children (core/src/model.rs Document::insert), and the tree lists a
/// folder's subfolders before its connections, so the row goes after the parent's last subfolder: the same place the
/// next full rebuild gives it, and that rebuild keeps this row object (TreeReuse).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// True when the tree shown is the current library's and a new folder can go straight into it. Otherwise (no tree yet,
    /// an empty library whose empty state must swap for the tree, a parent no longer in the tree, a dynamic folder's
    /// generated rows) New Folder takes the full reload.
    /// </summary>
    private bool CanInsertFolderInPlace(TreeItem? parent)
    {
        if (!ReferenceEquals(_rootsLibrary, _library) || _roots.Count == 0 || _dynamicResults.Count > 0) return false;
        if (parent is null) return true;
        return parent.IsFolder && parent.Folder is not null && ReferenceEquals(TreeItem.Find(_roots, parent.Id), parent);
    }

    /// <summary>Put the folder <paramref name="id"/>, just made by the core in <paramref name="parent"/>, into the tree and show it selected.</summary>
    private void InsertFolderInPlace(TreeItem? parent, string id, string name)
    {
        var dto = new FolderDto(id, name, [], []);
        // A new folder takes its parent's host colour (the core's inherited tone; none at the top level). HostColorFor reads
        // the map of the last full reload, which is empty after a repaint.
        var row = TreeItem.EmptyFolder(dto, parent?.Id, parent?.HostColor);
        if (parent is null)
        {
            _roots.Insert(FolderCount(_roots), row);
        }
        else
        {
            parent.Folder!.Folders.Add(dto); // the parent's core snapshot, read by its folder page, matches the core again
            parent.Children.Insert(FolderCount(parent.Children), row);
        }
        _libraryTags = null;
        ApplyFilter(keepSelection: false, id);
        UpdateWorkspace();
    }

    private static int FolderCount(IEnumerable<TreeItem> rows) => rows.TakeWhile(r => r.IsFolder).Count();
}
