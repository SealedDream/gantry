using System;
using System.Globalization;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

// Connection history, shown on the connection page (design audit U29): "Last connected: <time> as <user>" and "Last result: OK / <short
// error>". The core keeps the history next to the library, owner-only and secret-free; the app only records outcomes.
public sealed partial class MainWindow
{
    /// <summary>
    /// Activity: session state and favourite (design audit U8). The history (Last connected, Last result) is on the
    /// connection page only (U29, coordinator 2026-11-28): the inspector does not repeat it.
    /// </summary>
    private void AddActivitySection(ConnectionDto c, string session)
    {
        var content = new StackPanel { Spacing = InspectorRowSpacing, Children = { TextRowsGrid(("Session", session), ("Favorite", c.Favorite ? "Yes" : "No")) } };
        InspectorBody.Children.Add(SectionToggle("Activity", content));
        InspectorBody.Children.Add(content);
    }

    /// <summary>"Today 14:05", "Yesterday 09:12", or a short date and time.</summary>
    internal static string FormatWhen(DateTimeOffset when, DateTimeOffset now)
    {
        var time = when.ToString("t", CultureInfo.CurrentCulture);
        var days = (now.Date - when.Date).Days;
        return days switch
        {
            0 => "Today " + time,
            1 => "Yesterday " + time,
            _ => when.ToString("d", CultureInfo.CurrentCulture) + " " + time,
        };
    }

    /// <summary>Record a successful connect and refresh the inspector if it shows this connection.</summary>
    private void RecordConnected(string connectionId, string? user)
    {
        if (_library.IsQuickConnect) return;
        // B5: on the next turn, so an SSH tab is tied to its connection first (Supervise) and a snippet hook finds it.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => RunHooks("after_connect", connectionId));
        try { ConnectionHistory.Success(HistoryDir, connectionId, user); }
        catch (BastionException) { } // history is informational; a failed write must never block a session
        RefreshInspectorFor(connectionId);
    }

    /// <summary>Record a failed connect (the core shortens the message and drops anything secret-looking).</summary>
    private void RecordFailed(string connectionId, string error)
    {
        if (_library.IsQuickConnect) return;
        RecordFailedActivity(connectionId, ActivityClient.FailureReason(error));
        try { ConnectionHistory.Failure(HistoryDir, connectionId, error); }
        catch (BastionException) { }
        RefreshInspectorFor(connectionId);
    }

    /// <summary>V13-PLUGIN-RECENTS: a plugin entry's view opened (or was refused), recorded like a connect so the entry
    /// shows in Recent sessions, and (V13-PLUGIN-ACTIVITY) in the Activity log until its tab closes. No hooks.</summary>
    /// <summary>What history keeps when a plugin view did not open; never the refusal itself.</summary>
    internal const string PluginOpenFailureText = "Plugin not opened";

    private void RecordPluginOpen(string connectionId, string? error, PluginTabView view)
    {
        if (_library.IsQuickConnect) return;
        // Activity: the view is a session until its tab closes; a refused open is one record with the fixed reason
        // "failed" (never the plugin's text). The inspector's History reloads once the record is written.
        var written = error is null ? BeginPluginActivity(view, connectionId) : RecordFailedActivity(connectionId, "failed");
        _ = written.ContinueWith(_ => DispatcherQueue.TryEnqueue(() => { if (!_windowClosed) RefreshInspectorFor(connectionId); }),
            TaskScheduler.Default);
        try
        {
            if (error is null) ConnectionHistory.Success(HistoryDir, connectionId, null);
            // A fixed text: a plugin's or server's refusal is untrusted and could carry a secret (review LOW).
            else ConnectionHistory.Failure(HistoryDir, connectionId, PluginOpenFailureText);
        }
        catch (BastionException) { } // history is informational
        RefreshInspectorFor(connectionId);
    }
}
