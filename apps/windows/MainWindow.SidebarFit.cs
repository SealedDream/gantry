using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

// Small windows (640×480, 800×600 at 150 %): the Application and Credentials sections are Auto rows under the Library
// tree's star row, so they took their full height and squeezed the tree to one clipped row (nw-creds C6). The tree row
// now has a minimum (NavTreeMinHeight), and the two sections share only the height left over: each is capped and
// scrolls its own rows, the smaller one keeping its full height when it fits in half.
// V13-TREE-150: the minimum was a fixed 128 px, so at 150 % text scaling (taller rows) it held only about 2.5 rows and the
// sections took everything else. The split is now SidebarSplit (pure, unit-tested): each section keeps its header and
// one row, the tree keeps the Library heading and five rows (or half the pane), and the sections scroll inside the rest.
public sealed partial class MainWindow
{
    private bool _sidebarFitWired;
    /// <summary>The sidebar is too short for the tip line: it is the least useful row, so it goes first (MainWindow.SidebarExtras.cs).</summary>
    private bool _tipsNoRoom;
    private double _tipHeight;
    private bool _sidebarFitting;

    /// <summary>Split the pane's free height between the Library tree and the Application and Credentials sections (SidebarSplit).</summary>
    private void FitSidebarSections()
    {
        if (_sidebarFitting || NavPane.ActualHeight <= 0) return;
        var sections = new[] { _applicationPane, _credentialsPane }.OfType<CredentialsPane>().Where(s => s.Visibility == Visibility.Visible).ToList();
        _sidebarFitting = true;
        try
        {
            WireSidebarFit();
            var width = NavPane.ActualWidth;
            // Everything in the pane other than the tree, the two sections and the tip line keeps its own height.
            var others = NavPane.Children.OfType<FrameworkElement>()
                .Where(c => c.Visibility == Visibility.Visible && !ReferenceEquals(c, Tree) && !ReferenceEquals(c, _tipLine) && !sections.Contains(c))
                .Sum(c => c.ActualHeight + c.Margin.Top + c.Margin.Bottom);
            // The pane's slot, not the pane: once its rows overflowed the window, NavPane.ActualHeight included the
            // overflow, so the caps kept it and the foot bar (Add, Hide Library) sat below the window's edge (nw-creds C6,
            // dark, 640x480: 'small target'; m3, 1.1 regression).
            var paneHeight = Body.ActualHeight > 0 ? Math.Min(NavPane.ActualHeight, Body.ActualHeight) : NavPane.ActualHeight;
            // Free: the height for the tree and the sections (same definition as Native Mac's SidebarFit.split).
            var free = Math.Max(0, paneHeight - others);
            var rowHeight = Tree.DrawnRowHeight;
            foreach (var s in sections) s.MatchRowHeight(rowHeight);
            var natural = sections.Select(s => Natural(s, width)).ToList();
            var minimum = sections.Select(s => s.MinimumHeight(rowHeight)).ToList();
            var split = SidebarSplit.Split(free, rowHeight, Tree.OpenRowCount, Ui.Double("NavTreeMinHeight"), natural, minimum);
            // The tip line shows only when it, the tree's floor and both sections fit in full; in a short sidebar it would
            // be clipped below its 24 px button (nw-creds at 150 %, 640×480 and 800×600). Its height while shown is kept
            // while it is hidden (a collapsed line measures 0 and would come straight back).
            if (_tipLine is { Visibility: Visibility.Visible } line) _tipHeight = Math.Max(_tipHeight, Natural(line, width));
            var tipHeight = _tipLine is null ? 0 : _tipHeight;
            var noRoom = split.TreeFloor + natural.Sum() + tipHeight > free;
            if (noRoom != _tipsNoRoom) { _tipsNoRoom = noRoom; RefreshTipLine(); }
            if (_tipLine is { Visibility: Visibility.Visible })
                split = SidebarSplit.Split(free - tipHeight, rowHeight, Tree.OpenRowCount, Ui.Double("NavTreeMinHeight"), natural, minimum);
            if (NavPane.RowDefinitions.Count > 2) NavPane.RowDefinitions[2].MinHeight = split.TreeFloor;
            for (var i = 0; i < sections.Count; i++) sections[i].MaxHeight = split.Caps[i];
        }
        finally { _sidebarFitting = false; }
    }

    // The height a section wants with no cap, at the pane's width.
    private static double Natural(FrameworkElement section, double width)
    {
        var cap = section.MaxHeight;
        section.MaxHeight = double.PositiveInfinity;
        section.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        var h = section.DesiredSize.Height;
        section.MaxHeight = cap;
        return h;
    }

    // A section that opens or closes rows (or appears) changes the split; the guard keeps the caps from re-triggering.
    private void WireSidebarFit()
    {
        if (_sidebarFitWired) return;
        _sidebarFitWired = true;
        foreach (var s in new FrameworkElement?[] { _applicationPane, _credentialsPane, NavMessage, _tipLine })
            if (s is not null) s.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(FitSidebarSections);
        // Rows loaded or opened change the tree's floor; Low so the new rows are realised (and measured) first.
        Tree.RowsChanged += () => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitSidebarSections);
        // The slot can shrink while an overflowing pane keeps its height (and raises no SizeChanged of its own).
        Body.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(FitSidebarSections);
    }
}
