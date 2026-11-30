using System;
using System.IO;
using System.Linq;

namespace Bastion.Shell;

/// <summary>
/// 1.1 (first-launch document): where the Personal library file lives and its backups. The chosen path is stored in the
/// data folder (<c>library-location</c>, one line); without it the default Documents\Gantry\Personal.gantry is used, so
/// existing installs keep working with no prompt. The same rules as the Mac (LibraryFile.swift).
/// </summary>
public static class LibraryFile
{
    public const string DefaultName = "My Connections";
    public const string Extension = "gantry";
    public const int MaxBackups = 10;

    private static string DataDir => Path.GetDirectoryName(LibraryLocation.Resolve())!;
    private static string LocationFile => Path.Combine(DataDir, "library-location");
    public static string BackupFolder => Path.Combine(DataDir, "Backups");

    /// <summary>The path the user picked (first launch or Open Existing), if any.</summary>
    public static string? Stored
    {
        get
        {
            try
            {
                if (!File.Exists(LocationFile)) return null;
                var path = File.ReadAllText(LocationFile).Trim();
                return path.Length == 0 ? null : path;
            }
            catch (IOException e) { AppLog.Error($"Library location unreadable: {e.Message}"); return null; }
        }
    }

    public static void Store(string path) => File.WriteAllText(LocationFile, Path.GetFullPath(path) + Environment.NewLine);

    public static void Forget()
    {
        try { File.Delete(LocationFile); } catch (IOException e) { AppLog.Error($"Library location not removed: {e.Message}"); }
    }

    /// <summary>Documents\Gantry: the first-launch form's suggested folder.</summary>
    public static string DefaultFolder => TestHooks.ForceFirstLaunch ? DataDir :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), AppRename.NewName);

    /// <summary>First launch: real launch, nothing chosen, no Personal file at the default path, no older library.json.</summary>
    public static bool NeedsFirstLaunch()
    {
        // Test builds: BASTION_FIRST_LAUNCH=1 shows the form with a BASTION_LIBRARY test folder (screenshots, suites).
        if (TestHooks.ForceFirstLaunch) return Stored is null;
        if (TestHooks.LibraryOverride is not null || TestHooks.PersonalPathOverride is not null || Stored is not null) return false;
        return !File.Exists(Interop.PersonalDocument.DefaultPath) && !File.Exists(LibraryLocation.Resolve());
    }

    /// <summary>&lt;folder&gt;\&lt;name&gt;.gantry; characters Windows forbids in file names become dashes.</summary>
    public static string Target(string name, string folder)
    {
        var safe = string.Concat(name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));
        return Path.Combine(folder, $"{safe}.{Extension}");
    }

    /// <summary>Copy the library file to Backups\&lt;stem&gt; &lt;date&gt;.&lt;ext&gt; and keep the newest ten.</summary>
    public static string BackUp(string file)
    {
        Directory.CreateDirectory(BackupFolder);
        var stem = Path.GetFileNameWithoutExtension(file);
        var dest = Path.Combine(BackupFolder, $"{stem} {DateTime.Now:yyyy-MM-dd HHmmss}{Path.GetExtension(file)}");
        File.Copy(file, dest, overwrite: true);
        foreach (var old in Backups(stem).Skip(MaxBackups))
        {
            try { File.Delete(old.FullName); } catch (IOException e) { AppLog.Error($"Old backup not removed: {e.Message}"); }
        }
        return dest;
    }

    /// <summary>The newest backup's time, or null when there is none.</summary>
    public static DateTime? LastBackup => Backups(null).FirstOrDefault()?.LastWriteTime;

    public static string LastBackupText(DateTime? at) => at is { } t ? t.ToString("g") : "Never";

    private static FileInfo[] Backups(string? stem)
    {
        if (!Directory.Exists(BackupFolder)) return Array.Empty<FileInfo>();
        return new DirectoryInfo(BackupFolder).GetFiles()
            .Where(f => stem is null || f.Name.StartsWith(stem + " ", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
    }
}

/// <summary>First launch: no library yet; the window shows the create form instead of opening one.</summary>
public sealed class FirstLaunchRequiredException : Exception
{
    public FirstLaunchRequiredException() : base("No library yet.") { }
}

/// <summary>Personal has a master password; the window asks for it.</summary>
public sealed class PersonalLockedException : Exception
{
    public PersonalLockedException(string message) : base(message) { }
}
