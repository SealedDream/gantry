using System.Security.Principal;

namespace Bastion.Shell;

/// <summary>
/// Whether the app runs elevated ("Run as administrator", or started by an all-users setup). Windows refuses OLE drag
/// and drop in an elevated app (StartDragAsync fails with COMException 0x80004005), so drags explain that instead.
/// </summary>
internal static class Elevation
{
    private static readonly Lazy<bool> s_elevated = new(() =>
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator); // true only for an elevated token under UAC
        }
        catch (System.Security.SecurityException) { return false; }
    });

    public static bool IsElevated => s_elevated.Value;

    public const string DragBlockedTitle = "Drag and drop is off while Gantry runs as administrator";
    public const string DragBlockedBody = "Windows blocks drag and drop in apps started as administrator. Quit Gantry and start it normally. "
        + "To assign a credential now, use the folder's or connection's Properties › Credentials.";
}

public sealed partial class MainWindow
{
    private bool _dragBlockedShown;

    /// <summary>True (and the drag is cancelled) when the app is elevated; the reason is shown once per run.</summary>
    private bool DragBlockedByElevation(Microsoft.UI.Xaml.DragStartingEventArgs args)
    {
        if (!Elevation.IsElevated) return false;
        args.Cancel = true;
        TraceDrag("drag refused: elevated");
        if (_dragBlockedShown) { Announce(Elevation.DragBlockedTitle); return true; }
        _dragBlockedShown = true;
        var body = Ui.Text(Elevation.DragBlockedBody, "BodyTextStyle");
        body.TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap;
        DispatcherQueue.TryEnqueue(() => _ = ShowModal(Elevation.DragBlockedTitle, body, primary: "OK", cancel: null));
        return true;
    }
}
