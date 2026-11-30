using System.Text.Json.Nodes;
namespace Bastion.Shell;

/// <summary>
/// Column widths for a plugin table (owner, 2026-11-28: auto-fit columns): each column as wide as its longest title
/// or value, estimated from characters and clamped, so short columns stay narrow and long ones do not push the rest
/// off screen. No WinUI here, so the unit test runs anywhere.
/// </summary>
internal static class PluginTableFit
{
    /// <summary>Rows read for the estimate; more would cost time on a long result for little gain.</summary>
    internal const int FitRows = 200;

    /// <summary>Which columns hold numbers: every non-null value among the first rows is a number cell or reads as one
    /// ("42", "-3.5", "1e6"). Those columns draw right-aligned. A column with no values is not numeric.</summary>
    internal static bool[] NumericColumns(int count, IReadOnlyList<IReadOnlyList<JsonNode?>> rows)
    {
        var numeric = new bool[count];
        for (var c = 0; c < count; c++)
        {
            var seen = false;
            var all = true;
            foreach (var r in rows.Take(FitRows))
            {
                if (c >= r.Count || r[c] is null) continue;
                seen = true;
                if (!IsNumber(r[c]!)) { all = false; break; }
            }
            numeric[c] = seen && all;
        }
        return numeric;
    }

    private static bool IsNumber(JsonNode cell) => cell is JsonValue v && (v.TryGetValue<double>(out _) ||
        (v.TryGetValue<string>(out var s) && s.Length is > 0 and < 64 && s.Trim() == s &&
         double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) &&
         !s.Contains(',') && s != "NaN" && !s.Contains("Infinity", StringComparison.Ordinal)));
    /// <summary>Width limits: a long text column (Ports, Command) stops at MaxWidth with an ellipsis and its full value in a
    /// tooltip, so the short columns after it stay on screen at 1280 (#1608).</summary>
    internal const double MinWidth = 64, MaxWidth = 240;
    /// <summary>The width of one average character of body text, and the room around a value.</summary>
    internal const double CharWidth = 7.5, Pad = 16;

    /// <param name="lead">Per column, the width of what a cell draws before its text (a status dot or a meter bar), so
    /// "— / 8.0 GiB" behind a bar is not cut (design audit U79). Missing entries count as 0.</param>
    /// <summary>Widths that fit <paramref name="available"/>: while the columns are wider, the widest column other than
    /// the last (long text such as Ports or Image) gives up width, down to MinWidth, so short columns and the last one keep
    /// theirs (#1608: Memory was cut at 1280). When even that is too wide, the rest scrolls.</summary>
    internal static double[] ShrinkToFit(IReadOnlyList<double> widths, double available)
    {
        var w = widths.ToArray();
        var over = w.Sum() - available;
        while (over > 0.5 && w.Length > 1)
        {
            var widest = Enumerable.Range(0, w.Length - 1).OrderByDescending(i => w[i]).First();
            if (w[widest] <= MinWidth) break;
            var next = Enumerable.Range(0, w.Length - 1).Where(i => i != widest).Select(i => w[i]).DefaultIfEmpty(MinWidth).Max();
            var cut = Math.Min(over, w[widest] - Math.Max(MinWidth, Math.Min(next, w[widest] - 1)));
            if (cut <= 0) cut = Math.Min(over, w[widest] - MinWidth);
            w[widest] -= cut;
            over -= cut;
        }
        return w;
    }

    internal static double[] Widths(IReadOnlyList<string> titles, IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<double>? lead = null)
    {
        var count = Math.Max(titles.Count, 1);
        var chars = new int[count];
        for (var i = 0; i < titles.Count; i++) chars[i] = titles[i].Length;
        foreach (var r in rows.Take(FitRows))
            for (var i = 0; i < Math.Min(r.Count, count); i++) chars[i] = Math.Max(chars[i], r[i].Length);
        return chars.Select((c, i) => Math.Clamp(c * CharWidth + Pad + (lead is not null && i < lead.Count ? lead[i] : 0), MinWidth, MaxWidth)).ToArray();
    }
}
