using System;
using System.IO;

namespace Bastion.Shell;

/// <summary>
/// 1.1: the Personal library cannot open because this device has no key for it (a stale or copied profile). The
/// recovery screen offers another file, a new empty library with the old file moved aside, or quit. Nothing is deleted.
/// No WinUI types, so the desktop-fit unit project links it.
/// </summary>
public static class LibraryRecovery
{
    /// <summary>The core's message for a document whose device key is missing (core/src/personal.rs).</summary>
    public const string MissingKeyText = "no device key for";

    public static bool IsMissingDeviceKey(string? message) =>
        message is not null && message.Contains(MissingKeyText, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the unopenable file goes: next to it, "Personal.unopened-20261127-142501.gantry", with a
    /// counter when that name is taken. <paramref name="exists"/> is File.Exists, injectable for tests.</summary>
    public static string AsidePath(string path, DateTime now, Func<string, bool> exists)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var stem = $"{name}.unopened-{now:yyyyMMdd-HHmmss}";
        var candidate = Path.Combine(dir, stem + ext);
        for (var n = 2; exists(candidate); n++) candidate = Path.Combine(dir, $"{stem}-{n}{ext}");
        return candidate;
    }

    /// <summary>Moves <paramref name="path"/> aside (rename, never a delete) and returns where it went; null when
    /// there was no file.</summary>
    public static string? MoveAside(string path)
    {
        if (!File.Exists(path)) return null;
        var aside = AsidePath(path, DateTime.Now, File.Exists);
        File.Move(path, aside);
        return aside;
    }
}
