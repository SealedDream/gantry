using System;
using System.Collections.Generic;

namespace Bastion.Shell;

/// <summary>Whole-tab viewport arithmetic for the horizontal tab strip (MainWindow.TabBar.cs). No WinUI types, so the
/// desktop-fit unit project links it.</summary>
public static class TabViewport
{
    /// <summary>The left edge of an item nearest <paramref name="offset"/>: the first at or after it when
    /// <paramref name="up"/>, else the last at or before it.</summary>
    public static double SnapToEdge(IReadOnlyList<(double Left, double Right)> edges, double offset, bool up)
    {
        if (edges.Count == 0) return 0;
        if (up)
        {
            foreach (var e in edges) if (e.Left >= offset - 0.5) return e.Left;
            return edges[^1].Left;
        }
        var best = 0.0;
        foreach (var e in edges) if (e.Left <= offset + 0.5) best = e.Left;
        return best;
    }

    /// <summary>Width of the whole items that fit in <paramref name="room"/> starting at <paramref name="offset"/>;
    /// <paramref name="room"/> when not even one fits (one tab wider than the bar keeps its left part).</summary>
    public static double WholeItemsWidth(IReadOnlyList<(double Left, double Right)> edges, double offset, double room)
    {
        var width = 0.0;
        foreach (var e in edges)
            if (e.Left >= offset - 0.5 && e.Right <= offset + room + 0.5) width = Math.Max(width, e.Right - offset);
        return width > 0 ? Math.Min(width, room) : room;
    }
}
