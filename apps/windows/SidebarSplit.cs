namespace Bastion.Shell;

/// <summary>
/// V13-TREE-150: how the navigation pane splits its free height (the height left for the Library tree and the sections
/// under it, after the search, message, tip line and bottom bar) between the tree and the Application and Credentials
/// sections. Pure, so it has unit tests (tests/sidebar-split-unit); Native Mac has the same rule (SidebarFit.split).
/// Order of priority when the pane is short:
///   1. every visible section keeps its header and one item row (it scrolls the rest), and never disappears;
///   2. the tree keeps its floor (the Library heading and five connections, or half the pane), limited to its rows;
///   3. the sections share what is left; one that fits its share keeps its full height.
/// The tree's floor yields to (1): in a very short pane the tree has fewer rows, never the sections none.
/// </summary>
public static class SidebarSplit
{
    /// <summary>Tree rows kept when the pane has room: the Library heading and five connections.</summary>
    public const int TreeMinRows = 6;
    /// <summary>Share of the free height the tree keeps when it has rows to fill it.</summary>
    public const double TreeMinShare = 0.5;

    /// <summary>The result: the tree's minimum height and each section's height cap (PositiveInfinity = uncapped).</summary>
    public sealed record Result(double TreeFloor, double[] Caps);

    /// <summary>
    /// The tree's floor before the sections' minimums: enough for its open rows, up to the larger of
    /// <see cref="TreeMinRows"/> rows and <see cref="TreeMinShare"/> of <paramref name="free"/>; at least
    /// <paramref name="tokenFloor"/> (an empty library still shows its message), never above <paramref name="free"/>.
    /// </summary>
    public static double TreeWant(double free, double rowHeight, int openRows, double tokenFloor)
    {
        free = Math.Max(0, free);
        var want = Math.Max(TreeMinRows * rowHeight, TreeMinShare * free);
        var need = Math.Min(Math.Max(openRows, 1) * rowHeight, want);
        return Math.Min(free, Math.Max(tokenFloor, need));
    }

    /// <summary>
    /// Split <paramref name="free"/> between the tree and sections of the given natural heights, each with a minimum
    /// (its header and one row; a section shorter than that keeps its natural height).
    /// </summary>
    public static Result Split(double free, double rowHeight, int openRows, double tokenFloor,
                               IReadOnlyList<double> natural, IReadOnlyList<double> minimum)
    {
        free = Math.Max(0, free);
        var mins = natural.Select((n, i) => Math.Min(n, Math.Max(0, minimum[i]))).ToArray();
        var tree = Math.Max(0, Math.Min(TreeWant(free, rowHeight, openRows, tokenFloor), free - mins.Sum()));
        return new Result(tree, Caps(natural, mins, free - tree));
    }

    /// <summary>
    /// Heights for sections sharing <paramref name="room"/>: uncapped when all fit; otherwise a water level L with
    /// cap = min(natural, max(minimum, L)) summing to the room (a section under L keeps its height, the others share
    /// equally). With less room than the minimums, each gets its minimum (the pane is shorter than its headers).
    /// </summary>
    public static double[] Caps(IReadOnlyList<double> natural, IReadOnlyList<double> minimum, double room)
    {
        var n = natural.Count;
        if (natural.Sum() <= room) return Enumerable.Repeat(double.PositiveInfinity, n).ToArray();
        var mins = Enumerable.Range(0, n).Select(i => Math.Min(natural[i], minimum[i])).ToArray();
        if (mins.Sum() >= room) return mins;
        double Total(double level) => Enumerable.Range(0, n).Sum(i => Math.Min(natural[i], Math.Max(mins[i], level)));
        double lo = 0, hi = natural.Max();
        for (var k = 0; k < 60; k++) { var mid = (lo + hi) / 2; if (Total(mid) > room) hi = mid; else lo = mid; }
        return Enumerable.Range(0, n).Select(i => Math.Min(natural[i], Math.Max(mins[i], lo))).ToArray();
    }
}
