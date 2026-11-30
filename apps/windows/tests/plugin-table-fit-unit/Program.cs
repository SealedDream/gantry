using System.Text.Json.Nodes;
using Bastion.Shell;

var failures = 0;
void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}"); if (!ok) failures++; }

var w = PluginTableFit.Widths(["id", "note"], [["1", "short"], ["22", "a longer value than the title"]]);
Check("a short column stays at the minimum", w[0] == PluginTableFit.MinWidth);
Check("a column fits its longest value", w[1] == "a longer value than the title".Length * PluginTableFit.CharWidth + PluginTableFit.Pad);

w = PluginTableFit.Widths(["description"], [[new string('x', 500)]]);
Check("a very long value is clamped", w[0] == PluginTableFit.MaxWidth);

w = PluginTableFit.Widths(["State", "Ports"], [["running", "0.0.0.0:60001-60010->60001-60010/udp, [::]:60001-60010->60001-60010/udp"]], [13, 0]);
Check("a dot column gets room for its dot", w[0] == 7 * PluginTableFit.CharWidth + PluginTableFit.Pad + 13);
Check("a long text column stops at 240", w[1] == 240);
var shrunk = PluginTableFit.ShrinkToFit([150, 80, 240, 240, 90, 70, 200], 1000);
Check("shrinking fits the pane", Math.Abs(shrunk.Sum() - 1000) < 1);
Check("the long text columns give way first", shrunk[2] < 240 && shrunk[3] < 240 && shrunk[0] == 150 && shrunk[1] == 80 && shrunk[6] == 200);
var floor = PluginTableFit.ShrinkToFit([100, 100, 100], 50);
Check("no column goes under the minimum; the last keeps its width", floor[0] == PluginTableFit.MinWidth && floor[1] == PluginTableFit.MinWidth && floor[2] == 100);
Check("a table that fits is left alone", PluginTableFit.ShrinkToFit([100, 100], 500).SequenceEqual([100.0, 100.0]));
w = PluginTableFit.Widths(["a_long_column_title", "b"], []);
Check("with no rows the title sets the width", w[0] == "a_long_column_title".Length * PluginTableFit.CharWidth + PluginTableFit.Pad);

w = PluginTableFit.Widths([], [["x"]]);
Check("no columns still gives one width", w.Length == 1);

var many = Enumerable.Range(0, 1000).Select(i => (IReadOnlyList<string>)[i == 999 ? new string('y', 100) : "1"]).ToList();
w = PluginTableFit.Widths(["n"], many);
Check("rows past the fit limit are not read", w[0] == PluginTableFit.MinWidth);

w = PluginTableFit.Widths(["memory", "x"], [["— / 8.0 GiB", "1"]], [66]);
Check("a meter before the text widens its column (U79)", w[0] == "— / 8.0 GiB".Length * PluginTableFit.CharWidth + PluginTableFit.Pad + 66);
Check("a column with no lead is unchanged", w[1] == PluginTableFit.MinWidth);

w = PluginTableFit.Widths(["a", "b"], [["only one"]]);
Check("a short row does not throw", w.Length == 2);

JsonNode? J(object? v) => v is null ? null : JsonValue.Create(v);
var rowsN = new List<IReadOnlyList<JsonNode?>> { new[] { J("1"), J("ann"), J(2.5), null }, new[] { J("-20.75"), J("12b"), J(3.0), null }, new[] { null, J("x"), J("1e6"), null } };
var num = PluginTableFit.NumericColumns(4, rowsN);
Check("text digits read as numbers", num[0]);
Check("a column with any non-number is text", !num[1]);
Check("number cells and exponent text are numbers", num[2]);
Check("a column with only nulls is not numeric", !num[3]);
Check("thousand separators are text", !PluginTableFit.NumericColumns(1, [new[] { J("1,000") }])[0]);
Check("NaN is text", !PluginTableFit.NumericColumns(1, [new[] { J("NaN") }])[0]);

return failures;
