namespace Bastion.Shell;

/// <summary>No-op stand-in for the app's AppLog (Diagnostics.cs needs the core interop): PluginViewModel.cs logs through it.</summary>
internal static class AppLog
{
    public static void Info(string message) { }
    public static void Warn(string message) { }
    public static void Error(string message) { }
}
