using Bastion.Shell;

// Unit tests for PropertySheetSize (WIN-PROPS-REDESIGN). One PASS or FAIL line per test; exit code = failures.
var failures = 0;
void Test(string name, Action body)
{
    try { body(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failures++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}
void True(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }

Test("a typical window: about three quarters of it", () =>
{
    var (w, h) = PropertySheetSize.For(1280, 860);
    True(Math.Abs(w - 1280 * PropertySheetSize.WidthShare) < 0.5, $"width {w}");
    True(Math.Abs(h - 860 * PropertySheetSize.HeightShare) < 0.5, $"height {h}");
});
Test("1366x768 at 150 %: the minimum, inside the room", () =>
{
    var (w, h) = PropertySheetSize.For(1366 / 1.5, (768 - 48) / 1.5);
    True(w >= PropertySheetSize.MinWidth && w <= 1366 / 1.5 - 32, $"width {w}");
    True(h >= PropertySheetSize.MinHeight && h <= 480 - 32, $"height {h}");
});
Test("640x480: a top margin of the caption band keeps the sheet clear of it", () =>
{
    var (_, h) = PropertySheetSize.For(640, 480, 48);
    True(h <= 480 - 48 - PropertySheetSize.Margin, $"height {h}");
    var (_, h16) = PropertySheetSize.For(640, 480, 8);
    True(h16 <= 480 - 2 * PropertySheetSize.Margin, $"a smaller margin never goes below Margin: height {h16}");
});
Test("tokens agree: one sheet inset, and the dialog margin is PropertySheetSize.Margin", () =>
{
    var dir = AppContext.BaseDirectory;
    while (dir is not null && !File.Exists(Path.Combine(dir, "Themes", "Tokens.xaml"))) dir = Path.GetDirectoryName(dir);
    True(dir is not null, "Themes/Tokens.xaml not found above " + AppContext.BaseDirectory);
    var xaml = File.ReadAllText(Path.Combine(dir!, "Themes", "Tokens.xaml"));
    string Token(string key)
    {
        var m = System.Text.RegularExpressions.Regex.Match(xaml, "x:Key=\"" + key + "\">([^<]+)<");
        True(m.Success, "no token " + key);
        return m.Groups[1].Value.Trim();
    }
    double[] Sides(string t) { var p = t.Split(',').Select(double.Parse).ToArray(); return p.Length == 1 ? new[] { p[0], p[0], p[0], p[0] } : p; }
    var inset = double.Parse(Token("SheetInset"));
    True(Sides(Token("DialogPadding"))[0] == inset && Sides(Token("DialogPadding"))[2] == inset, "DialogPadding sides vs SheetInset");
    foreach (var k in new[] { "SheetHeaderPadding", "SheetBodyPadding", "SheetFooterPadding" })
        True(Sides(Token(k))[0] == inset, k + " left vs SheetInset");
    foreach (var k in new[] { "SheetBodyPadding", "SheetFooterPadding" })
        True(Sides(Token(k))[2] == inset, k + " right vs SheetInset");
    True(Sides(Token("DialogOuterMargin"))[0] == PropertySheetSize.Margin, "DialogOuterMargin vs PropertySheetSize.Margin");
});
Test("4K and ultrawide: capped", () =>
{
    var (w, h) = PropertySheetSize.For(3840, 2100);
    True(w == PropertySheetSize.MaxWidth && h == PropertySheetSize.MaxHeight, $"{w}x{h}");
    (w, _) = PropertySheetSize.For(5120, 1400);
    True(w == PropertySheetSize.MaxWidth, $"ultrawide width {w}");
});
Test("a room smaller than the minimum: never spills out", () =>
{
    var (w, h) = PropertySheetSize.For(500, 380);
    True(w == 500 - 32 && h == 380 - 32, $"{w}x{h}");
});
Test("not laid out yet (0x0): the clamped default", () =>
{
    var (w, h) = PropertySheetSize.For(0, 0);
    True(w == PropertySheetSize.MinWidth && h == PropertySheetSize.MinHeight, $"{w}x{h}");
});
Test("every width from 300 to 6000 stays within the clamp and the room", () =>
{
    for (var rw = 300; rw <= 6000; rw += 7)
        for (var rh = 300; rh <= 3000; rh += 53)
        {
            var (w, h) = PropertySheetSize.For(rw, rh);
            True(w <= PropertySheetSize.MaxWidth && h <= PropertySheetSize.MaxHeight, $"over max at {rw}x{rh}");
            True(w <= rw - 32 && h <= rh - 32, $"outside room at {rw}x{rh}");
            True(w >= Math.Min(PropertySheetSize.MinWidth, rw - 32) && h >= Math.Min(PropertySheetSize.MinHeight, rh - 32), $"under min at {rw}x{rh}");
        }
});
Test("columns: two when wide, one when narrow", () =>
{
    True(PropertySheetSize.Columns(PropertySheetSize.MaxWidth) == 2, "max");
    True(PropertySheetSize.Columns(PropertySheetSize.TwoColumnMinWidth) == 2, "at threshold");
    True(PropertySheetSize.Columns(PropertySheetSize.TwoColumnMinWidth - 1) == 1, "below");
    True(PropertySheetSize.Columns(PropertySheetSize.MinWidth) == 1, "min");
    // 800 px window at 100 %: the sheet is one column; 1280 px: two.
    True(PropertySheetSize.Columns(PropertySheetSize.For(800, 700).Width) == 1, "800 window");
    True(PropertySheetSize.Columns(PropertySheetSize.For(1280, 860).Width) == 2, "1280 window");
});

Console.WriteLine($"{failures} failed");
return failures;
