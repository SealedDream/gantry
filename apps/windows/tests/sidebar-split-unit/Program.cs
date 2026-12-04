using Bastion.Shell;

// Unit tests for SidebarSplit (V13-TREE-150). One PASS or FAIL line per test; exit code = failures.
// Row height 45 = a 30 px row at 150 %; sections' minimum = header + one row (1 + 2 x 45 = 91).
var failures = 0;
void Test(string name, Action body)
{
    try { body(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failures++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}
void Near(double expected, double actual, string what)
{
    if (Math.Abs(expected - actual) > 0.5) throw new InvalidOperationException($"{what}: expected {expected}, got {actual}");
}
void True(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }
const double Row = 45, Token = 128, Min = 91;
double[] Mins(int n) => Enumerable.Repeat(Min, n).ToArray();

Test("tall pane, everything fits: no caps, tree keeps its floor", () =>
{
    var r = SidebarSplit.Split(900, Row, 20, Token, [200, 150], Mins(2));
    Near(450, r.TreeFloor, "tree = half the pane (beats 6 x 45)");
    True(r.Caps.All(double.IsPositiveInfinity), "uncapped");
});
Test("800x600 at 150 %: tree keeps heading + five rows, sections share the rest above their minimum", () =>
{
    var r = SidebarSplit.Split(460, Row, 13, Token, [300, 250], Mins(2));
    Near(270, r.TreeFloor, "6 x 45");
    Near(190, r.Caps.Sum(), "sections share 190");
    True(r.Caps.All(c => c >= Min - 0.5), "each keeps header + one row");
});
Test("640x480 at 150 %: tree yields, sections keep header + one row and never vanish", () =>
{
    var r = SidebarSplit.Split(300, Row, 13, Token, [300, 250], Mins(2));
    Near(118, r.TreeFloor, "300 - 2 x 91");
    Near(Min, r.Caps[0], "Application min"); Near(Min, r.Caps[1], "Credentials min");
});
Test("pane shorter than both minimums: tree 0, sections at their minimum (never 0)", () =>
{
    var r = SidebarSplit.Split(150, Row, 13, Token, [300, 250], Mins(2));
    Near(0, r.TreeFloor, "tree");
    True(r.Caps.All(c => c >= Min - 0.5), "sections keep their minimum");
});
Test("small library (3 rows): tree needs only its rows (token floor), sections get the rest", () =>
{
    var r = SidebarSplit.Split(440, Row, 3, Token, [300, 250], Mins(2));
    Near(135, r.TreeFloor, "3 x 45");
    Near(305, r.Caps.Sum(), "sections share 305");
});
Test("empty library: token floor only", () =>
{
    var r = SidebarSplit.Split(440, Row, 0, Token, [300, 250], Mins(2));
    Near(Token, r.TreeFloor, "token floor");
});
Test("collapsed folders: few open rows behave as a small library", () =>
{
    var r = SidebarSplit.Split(440, Row, 2, Token, [100, 100], Mins(2));
    Near(Token, r.TreeFloor, "token floor (2 x 45 < 128)");
    True(r.Caps.All(double.IsPositiveInfinity), "200 + 128 fits 440: uncapped");
});
Test("tree yields before a section drops under header + one row", () =>
{
    var r = SidebarSplit.Split(440, Row, 13, Token, [300, 250], Mins(2));
    Near(258, r.TreeFloor, "440 - 2 x 91 (under 6 x 45)");
    Near(Min, r.Caps[0], "Application min"); Near(Min, r.Caps[1], "Credentials min");
});
Test("a collapsed section (header only) keeps its natural height, the other takes the rest", () =>
{
    var r = SidebarSplit.Split(460, Row, 13, Token, [46, 400], Mins(2));
    Near(270, r.TreeFloor, "tree floor");
    Near(46, r.Caps[0], "header-only section");
    Near(144, r.Caps[1], "the rest");
});
Test("caps: the smaller section keeps its full height when it fits its share", () =>
{
    var c = SidebarSplit.Caps([60, 400], [60, Min], 300);
    Near(60, c[0], "small keeps 60"); Near(240, c[1], "large gets the rest");
});
Test("caps: equal share when both exceed it", () =>
{
    var c = SidebarSplit.Caps([300, 300], [Min, Min], 300);
    Near(150, c[0], "half"); Near(150, c[1], "half");
});
Test("no sections: the tree floor alone", () =>
{
    var r = SidebarSplit.Split(440, Row, 13, Token, [], []);
    Near(270, r.TreeFloor, "tree"); True(r.Caps.Length == 0, "no caps");
});
return failures;
