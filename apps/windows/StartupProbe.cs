using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

/// <summary>
/// BASTION_STARTUP_PROBE=&lt;file&gt;: once the window has painted two frames with the tree loaded, write the
/// milliseconds since process start to the file and exit. Used by tests\startup-budget.ps1; off otherwise.
/// </summary>
public static class StartupProbe
{
    public const string EnvVar = "BASTION_STARTUP_PROBE";
    private const int FramesToWait = Startup.FramesBeforeDeferredWork;
    private static readonly string? ProbePath = Environment.GetEnvironmentVariable(EnvVar);
    private static readonly List<string> Marks = [];

    /// <summary>V13-STARTUP-FLASH: the window's title bar and theme, marked as "state …" at the first painted frame.</summary>
    public static Func<string>? FirstFrameState { get; set; }

    /// <summary>
    /// BASTION_THEME_PROBE=&lt;file&gt; (startup-flash-ui-test.ps1): every theme change the main window handles appends
    /// its state line, so a runtime switch can be checked for exactly one reload. Off otherwise.
    /// </summary>
    public static void ThemeChanged(string state)
    {
        var path = Environment.GetEnvironmentVariable("BASTION_THEME_PROBE");
        if (string.IsNullOrWhiteSpace(path)) return;
        try { File.AppendAllText(path, state + Environment.NewLine); }
        catch (IOException e) { Debug.WriteLine("theme probe: " + e.Message); }
    }

    public static bool Active => !string.IsNullOrWhiteSpace(ProbePath);

    private static double SinceStart => (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;

    /// <summary>Note how far start-up has got; written next to the result as &lt;file&gt;.marks.</summary>
    public static void Mark(string what)
    {
        // Locked: the core image scan marks from a worker thread (ColdPrefetch.WarmCoreImage).
        if (Active) lock (Marks) Marks.Add(what + " " + SinceStart.ToString("F0", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// WIN-SPEED-STARTUP: the collector's work so far, as the mark <c>gc@&lt;where&gt;=&lt;gen0&gt;/&lt;gen1&gt;/&lt;gen2&gt;/&lt;pause ms&gt;</c>
    /// (collections since process start, and the total time managed threads were stopped for them).
    /// </summary>
    public static void MarkGc(string where)
    {
        if (!Active) return;
        Mark(string.Create(CultureInfo.InvariantCulture,
            $"gc@{where}={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}/{GC.GetTotalPauseDuration().TotalMilliseconds:F0}"));
    }

    /// <summary>Record why start-up failed, as &lt;file&gt;.err, so the budget script can show it.</summary>
    public static void Fail(Exception e)
    {
        if (!Active) return;
        try { File.WriteAllText(ProbePath + ".err", e.ToString()); }
        catch (IOException io) { Debug.WriteLine("startup probe: " + io.Message); }
    }

    public static void Arm(Window window)
    {
        if (!Active) return;
        var path = ProbePath!;
        var frames = 0;
        EventHandler<object>? onFrame = null;
        onFrame = (_, _) =>
        {
            Mark("frame" + (frames + 1).ToString(CultureInfo.InvariantCulture));
            if (frames == 0 && FirstFrameState is { } state) Mark("state " + state());
            if (++frames < FramesToWait) return;
            CompositionTarget.Rendering -= onFrame;
            var ms = SinceStart;
            MarkGc("painted");
            try
            {
                string[] marks;
                lock (Marks) marks = [.. Marks];
                File.WriteAllLines(path + ".marks", marks);
                File.WriteAllText(path, ms.ToString("F0", CultureInfo.InvariantCulture));
            }
            catch (IOException e) { Debug.WriteLine("startup probe: " + e.Message); }
            // Never close inside the Rendering callback: the close handler then tears down a large tree inside a
            // frame (re-entrant layout), which overflowed the stack (0xc00000fd) on a 5,000-connection library.
            // Close on the next dispatcher turn, as a user's close does.
            if (!window.DispatcherQueue.TryEnqueue(window.Close)) window.Close();
        };
        CompositionTarget.Rendering += onFrame;
    }
}
