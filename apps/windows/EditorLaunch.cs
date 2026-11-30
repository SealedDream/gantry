using System.Diagnostics;

namespace Bastion.Shell;

// ER-C02: Edit locally opens the downloaded copy in Notepad, found at its known OS location, with shell execution off
// and the path as one argument. No file association is consulted, so a remote .bat, .cmd or .lnk is only ever text.
// Same contract as the Tauri app's editor_command (ui-tauri/src-tauri/src/filepanel.rs).
internal static class EditorLaunch
{
    /// <summary>The trusted editor: %SystemRoot%\System32\notepad.exe.</summary>
    public static string EditorPath => Path.Combine(Environment.SystemDirectory, "notepad.exe");

    /// <summary>The launch for <paramref name="path"/>: explicit program, no shell, the path as a single argument.</summary>
    public static ProcessStartInfo For(string path)
    {
        var info = new ProcessStartInfo(EditorPath) { UseShellExecute = false };
        info.ArgumentList.Add(path);
        return info;
    }

    /// <summary>Open <paramref name="path"/> in the editor; returns an error to show, or null.</summary>
    public static string? Open(string path)
    {
        if (!File.Exists(EditorPath)) return $"Notepad was not found at {EditorPath}.";
        try { Process.Start(For(path))?.Dispose(); return null; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return ex.Message; }
    }
}
