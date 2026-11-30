using System.Runtime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

/// <summary>
/// WIN-SPEED-STARTUP: no garbage collection between the App constructor and the main window's first painted frames.
/// With 5,000 connections start-up allocates its tree (the parsed core JSON and the rows' items, nearly all of it kept),
/// and the collections that ran in the middle of it stopped the UI thread to copy that live data, once per generation
/// it moved through. The collector instead gets an allowance that covers start-up; once the first frames are painted the
/// normal mode returns and the first collection after it moves the start-up data once. If start-up allocates more than
/// the allowance, the runtime collects and leaves the mode by itself, as it did before. Only the timing of collections
/// changes; what is allocated and kept is the same.
/// </summary>
internal static class StartupGc
{
    /// <summary>Start-up's allocations with room to spare (5,000-connection library: see docs/evidence/WIN-SPEED-STARTUP.md).</summary>
    private const long AllowanceBytes = 64L * 1024 * 1024;

    private static bool _on;

    /// <summary>Called first in the App constructor. Test builds: BASTION_STARTUP_GC=1 keeps the normal mode (A/B).</summary>
    internal static void Begin()
    {
        if (TestHooks.StartupGcNormal) { StartupProbe.Mark("nogc-off"); return; }
        try { _on = GC.TryStartNoGCRegion(AllowanceBytes); }
        catch (Exception e) when (e is ArgumentOutOfRangeException or InvalidOperationException)
        {
            // Not available (an allowance this runtime refuses, or already in the mode): start up as before.
            _on = false;
        }
        StartupProbe.Mark(_on ? "nogc-on" : "nogc-refused");
    }

    /// <summary>Back to the normal mode once <paramref name="window"/> has painted its first frames (before the deferred
    /// start-up work that follows them). Any window App shows first: the main window, or the welcome and unlock pages.</summary>
    internal static void EndAfterFirstFrames(Window window)
    {
        if (!_on) return;
        var frames = 0;
        EventHandler<object>? onFrame = null;
        onFrame = (_, _) =>
        {
            if (++frames < Startup.FramesBeforeDeferredWork) return;
            CompositionTarget.Rendering -= onFrame;
            End();
        };
        CompositionTarget.Rendering += onFrame;
        window.Closed += (_, _) => { CompositionTarget.Rendering -= onFrame; End(); };
    }

    private static void End()
    {
        if (!_on) return;
        _on = false;
        if (GCSettings.LatencyMode != GCLatencyMode.NoGCRegion) { StartupProbe.Mark("nogc-ran-out"); return; }
        try
        {
            GC.EndNoGCRegion();
            StartupProbe.Mark("nogc-end");
        }
        catch (InvalidOperationException)
        {
            StartupProbe.Mark("nogc-ran-out"); // the allowance was used up and a collection already ended the mode
        }
    }
}
