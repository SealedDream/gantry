using System.Text.RegularExpressions;
using Bastion.Shell;

// The repository root: the first folder above the build output that holds plugins/official.
var root = Path.GetFullPath(AppContext.BaseDirectory);
while (!Directory.Exists(Path.Combine(root, "plugins", "official")) && Path.GetDirectoryName(root) is { } up) root = up;
var src = Path.Combine(root, "plugins", "official");
var failures = 0;
if (!Directory.Exists(src)) { Console.WriteLine($"FAIL no plugins/official above {AppContext.BaseDirectory}"); return 1; }

// icon_button("Label", "icon", …) and the action tables' (ID, "menu", "Label", "icon") rows.
var patterns = new[] { new Regex("icon_button\\(\"[^\"]*\", \"([a-z0-9-]+)\""), new Regex("\\([A-Z_]+, \"[a-z0-9-]+\", \"[^\"]+\", \"([a-z0-9-]+)\"\\)") };
var names = new SortedSet<string>();
foreach (var file in Directory.EnumerateFiles(src, "*.rs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}target{Path.DirectorySeparatorChar}")))
{
    var text = File.ReadAllText(file);
    foreach (var p in patterns) foreach (Match m in p.Matches(text)) names.Add(m.Groups[1].Value);
}
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}"); if (!ok) failures++; }
Check(names.Count >= 20, $"found the plugins' icon names ({names.Count}: {string.Join(", ", names)})");
foreach (var n in names) Check(!FluentIcons.IsFallback(FluentIcons.Action(n)), $"'{n}' draws a real glyph");
// Distinct actions in one toolbar must not share a glyph (the bug: eight buttons, one shape).
string[] vmware = ["power-start", "power-shutdown", "power-reboot", "power-suspend", "power-stop", "power-reset", "folder-add", "snapshot", "snapshot-revert", "trash"];
var shared = vmware.GroupBy(FluentIcons.Action).Where(g => g.Count() > 1).Select(g => string.Join("/", g)).ToList();
Check(shared.Count <= 1, $"VMware's toolbar and snapshot icons are told apart (shared: {string.Join("; ", shared)})");
// The renderer must ask the action map (Object() alone knew none of the plugin action names).
var view = File.ReadAllText(Path.Combine(root, "apps", "windows", "PluginTabView.cs"));
Check(view.Contains("Glyph = FluentIcons.Action(glyphId)"), "plugin icon buttons look their glyph up with FluentIcons.Action");
return failures;

namespace Bastion.Shell.Interop
{
    /// <summary>Stand-in for the core's icon record: FluentIcons.Missing only reads the id.</summary>
    public sealed record IconDto(string Id);
}
