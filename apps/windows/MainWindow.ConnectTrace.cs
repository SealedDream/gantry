namespace Bastion.Shell;

public sealed partial class MainWindow
{
    private static readonly object ConnectTraceGate = new();

    /// <summary>Test builds: one line per connect or sheet event (BASTION_CONNECT_TRACE), with time and managed thread.
    /// Names and states only, never a login or a password.</summary>
    private void ConnectTrace(string what)
    {
        if (TestHooks.ConnectTrace is not { } path) return;
        var line = $"{DateTime.UtcNow:HH:mm:ss.fff} t{Environment.CurrentManagedThreadId} modal={(_modal is not null ? 1 : 0)} connecting={(_connecting ? 1 : 0)} {what}{Environment.NewLine}";
        try { lock (ConnectTraceGate) System.IO.File.AppendAllText(path, line); } catch (System.IO.IOException) { }
    }
}
