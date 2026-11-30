using Bastion.Shell;

// Unit tests for DesktopFitRules (RDP-VNC-FIT). One PASS or FAIL line per test; exit code = failures.
var failures = 0;
void Test(string name, Action body)
{
    try { body(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failures++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}
void Equal<T>(T expected, T actual, string what)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"{what}: expected [{expected}], got [{actual}]");
}

Test("parse: fit is the default", () =>
{
    Equal(DesktopFit.Fit, DesktopFitRules.Parse(null), "null");
    Equal(DesktopFit.Fit, DesktopFitRules.Parse(""), "empty");
    Equal(DesktopFit.Fit, DesktopFitRules.Parse("bogus"), "unknown");
    Equal(DesktopFit.Fixed, DesktopFitRules.Parse("fixed"), "fixed");
    Equal(DesktopFit.Scale, DesktopFitRules.Parse(" Scale "), "scale");
});
Test("resolution: WxH parses, window and junk do not", () =>
{
    Equal<(int, int)?>((1920, 1080), DesktopFitRules.ParseResolution("1920x1080"), "1920x1080");
    Equal<(int, int)?>(null, DesktopFitRules.ParseResolution("window"), "window");
    Equal<(int, int)?>(null, DesktopFitRules.ParseResolution("0x10"), "zero");
    Equal<(int, int)?>(null, DesktopFitRules.ParseResolution("1x2x3"), "three parts");
});
Test("tab pixels: device pixels, clamped, fallback before layout", () =>
{
    Equal((1500, 900), DesktopFitRules.TabPixels(1000, 600, 1.5), "150%");
    Equal((DesktopFitRules.FallbackWidth, DesktopFitRules.FallbackHeight), DesktopFitRules.TabPixels(0, 0, 1), "not laid out");
    Equal((200, 8192), DesktopFitRules.TabPixels(50, 9000, 1), "clamped");
});
Test("connect size: fit uses the tab, fixed and scale use Desktop size", () =>
{
    var tab = (1600, 900);
    Equal(tab, DesktopFitRules.ConnectSize(DesktopFit.Fit, "1920x1080", tab), "fit ignores Desktop size");
    Equal((1920, 1080), DesktopFitRules.ConnectSize(DesktopFit.Fixed, "1920x1080", tab), "fixed");
    Equal((1280, 720), DesktopFitRules.ConnectSize(DesktopFit.Scale, "1280x720", tab), "scale");
    Equal(tab, DesktopFitRules.ConnectSize(DesktopFit.Fixed, "window", tab), "fixed + window = tab");
});
Test("placement: fit and scale fill one side, centred, never stretched", () =>
{
    var (x, y, s) = DesktopFitRules.Placement(DesktopFit.Scale, 1000, 500, 800, 800, 1);
    Equal(0.8, s, "scale"); Equal(0.0, x, "x"); Equal(200.0, y, "y");
    (x, y, s) = DesktopFitRules.Placement(DesktopFit.Fit, 800, 800, 800, 800, 1);
    Equal(1.0, s, "matching fit is 1:1"); Equal(0.0, x + y, "no margin");
});
Test("placement: fixed is one desktop pixel per device pixel, centred, clipped when larger", () =>
{
    var (x, y, s) = DesktopFitRules.Placement(DesktopFit.Fixed, 1000, 500, 800, 800, 1.25);
    Equal(0.8, s, "1/raster scale"); Equal(0.0, x, "x"); Equal(200.0, y, "y");
    (x, _, _) = DesktopFitRules.Placement(DesktopFit.Fixed, 2000, 500, 800, 800, 1);
    Equal(-600.0, x, "larger desktop overhangs both sides equally");
});
Test("pointer: maps through the placement, null outside", () =>
{
    Equal<(int, int)?>((500, 250), DesktopFitRules.ToDesktop(DesktopFit.Scale, 1000, 500, 800, 800, 1, 400, 400), "centre");
    Equal<(int, int)?>(null, DesktopFitRules.ToDesktop(DesktopFit.Scale, 1000, 500, 800, 800, 1, 400, 100), "letterbox");
    Equal<(int, int)?>((1000, 250), DesktopFitRules.ToDesktop(DesktopFit.Fixed, 2000, 500, 800, 800, 1, 400, 400), "fixed centre");
    Equal<(int, int)?>(null, DesktopFitRules.ToDesktop(DesktopFit.Fit, 0, 0, 800, 800, 1, 1, 1), "no frame");
});

// ER-W06: button presses outside the picture send nothing; a drag that ends outside still lets go.
(RemoteButtonGate Gate, List<string> Sent) Recorder()
{
    var sent = new List<string>();
    return (new RemoteButtonGate((x, y) => sent.Add($"move {x},{y}"), (b, d) => sent.Add($"{b} {(d ? "down" : "up")}")), sent);
}
(int, int)? Margin() => DesktopFitRules.ToDesktop(DesktopFit.Scale, 1000, 500, 800, 800, 1, 400, 100);
(int, int)? Inside() => DesktopFitRules.ToDesktop(DesktopFit.Scale, 1000, 500, 800, 800, 1, 400, 400);
Test("buttons: a press and release in the margin send nothing", () =>
{
    var (g, sent) = Recorder();
    Equal(false, g.Press(RemoteButton.Left, Margin()), "press sent");
    Equal(false, g.Release(RemoteButton.Left, Margin()), "release sent");
    Equal(0, sent.Count, "remote input");
});
Test("buttons: before the first frame nothing is sent", () =>
{
    var (g, sent) = Recorder();
    var none = DesktopFitRules.ToDesktop(DesktopFit.Fit, 0, 0, 800, 800, 1, 400, 400);
    g.Press(RemoteButton.Right, none); g.Release(RemoteButton.Right, none); g.Wheel(true, none);
    Equal(0, sent.Count, "remote input");
});
Test("buttons: a click inside moves there, then down and up", () =>
{
    var (g, sent) = Recorder();
    g.Press(RemoteButton.Left, Inside()); g.Release(RemoteButton.Left, Inside());
    Equal("move 500,250|Left down|move 500,250|Left up", string.Join("|", sent), "sequence");
});
Test("buttons: a drag from inside that ends outside sends one release at the last position", () =>
{
    var (g, sent) = Recorder();
    g.Press(RemoteButton.Left, Inside());
    Equal(true, g.Release(RemoteButton.Left, Margin()), "release sent");
    Equal("move 500,250|Left down|Left up", string.Join("|", sent), "sequence");
    Equal(false, g.Release(RemoteButton.Left, Inside()), "a second release");
});
Test("buttons: a release for a press never sent is dropped", () =>
{
    var (g, sent) = Recorder();
    g.Press(RemoteButton.Left, Margin());
    Equal(false, g.Release(RemoteButton.Left, Inside()), "unmatched release");
    Equal(0, sent.Count, "remote input");
});
Test("buttons: capture lost lets go of every held button, then a click works", () =>
{
    var (g, sent) = Recorder();
    g.Press(RemoteButton.Left, Inside()); g.Press(RemoteButton.Right, Inside());
    g.ReleaseAll();
    Equal(0, g.HeldCount, "held");
    Equal(1, sent.Count(s => s == "Left up"), "left up"); Equal(1, sent.Count(s => s == "Right up"), "right up");
    sent.Clear();
    g.Press(RemoteButton.Left, Inside()); g.Release(RemoteButton.Left, Inside());
    Equal("move 500,250|Left down|move 500,250|Left up", string.Join("|", sent), "next click");
});
Test("buttons: a rapid double click and a repeated press leave nothing held", () =>
{
    var (g, sent) = Recorder();
    for (var i = 0; i < 2; i++) { g.Press(RemoteButton.Left, Inside()); g.Release(RemoteButton.Left, Inside()); }
    g.Press(RemoteButton.Middle, Inside()); g.Press(RemoteButton.Middle, Inside()); g.Release(RemoteButton.Middle, Inside());
    Equal(0, g.HeldCount, "held");
    Equal(sent.Count(s => s.EndsWith(" down")), sent.Count(s => s.EndsWith(" up")), "downs match ups");
});
Test("wheel: inside scrolls at the pointer, the margin sends nothing", () =>
{
    var (g, sent) = Recorder();
    Equal(false, g.Wheel(false, Margin()), "margin");
    Equal(true, g.Wheel(false, Inside()), "inside");
    Equal("move 500,250|WheelDown down|WheelDown up", string.Join("|", sent), "sequence");
});

// 1.1 library recovery: a missing device key is recognised, and the old file is renamed aside, never overwritten.
Test("library recovery: recognises the core's missing-key error only", () =>
{
    Equal(true, LibraryRecovery.IsMissingDeviceKey("not found: no device key for 1b2c"), "core text");
    Equal(false, LibraryRecovery.IsMissingDeviceKey("wrong password"), "other error");
    Equal(false, LibraryRecovery.IsMissingDeviceKey(null), "null");
});
Test("library recovery: aside name keeps the extension and never reuses a taken name", () =>
{
    var now = new DateTime(2026, 11, 27, 14, 25, 1);
    var dir = Path.Combine("docs", "Gantry");
    var first = Path.Combine(dir, "Personal.unopened-20261127-142501.gantry");
    Equal(first, LibraryRecovery.AsidePath(Path.Combine(dir, "Personal.gantry"), now, _ => false), "free");
    Equal(Path.Combine(dir, "Personal.unopened-20261127-142501-2.gantry"),
        LibraryRecovery.AsidePath(Path.Combine(dir, "Personal.gantry"), now, p => p == first), "taken");
});
Test("library recovery: move aside renames the file and keeps its bytes", () =>
{
    var dir = Directory.CreateTempSubdirectory("gantry-recovery-").FullName;
    try
    {
        var file = Path.Combine(dir, "Personal.gantry");
        File.WriteAllText(file, "data");
        var aside = LibraryRecovery.MoveAside(file)!;
        Equal(false, File.Exists(file), "old name gone");
        Equal("data", File.ReadAllText(aside), "bytes kept");
        Equal<string?>(null, LibraryRecovery.MoveAside(file), "nothing to move");
    }
    finally { Directory.Delete(dir, true); }
});

// 1.1 tab hit targets: an overflowing strip shows whole tabs only (TabViewport).
var strip = new List<(double Left, double Right)> { (0, 112), (116, 228), (232, 344), (348, 460) };
Test("tab viewport: snaps back to the edge at or before an offset", () =>
{
    Equal(116.0, TabViewport.SnapToEdge(strip, 200, up: false), "mid tab 2");
    Equal(232.0, TabViewport.SnapToEdge(strip, 200, up: true), "forward");
    Equal(0.0, TabViewport.SnapToEdge(strip, -5, up: false), "before start");
    Equal(348.0, TabViewport.SnapToEdge(strip, 999, up: true), "past end");
});
Test("tab viewport: width covers whole tabs only, never a sliver", () =>
{
    // 300 px of room from 0: two tabs (228); the third would show 72 px cut, so it is left out.
    Equal(228.0, TabViewport.WholeItemsWidth(strip, 0, 300), "two whole");
    Equal(228.0, TabViewport.WholeItemsWidth(strip, 116, 300), "from tab 2");
    Equal(80.0, TabViewport.WholeItemsWidth(strip, 0, 80), "one tab wider than the room keeps the room");
});

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
return failures;
