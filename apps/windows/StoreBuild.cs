namespace Bastion.Shell;

/// <summary>
/// V13-MSIX: the Microsoft Store build (<c>-p:BastionStore=true</c>, packaged as an MSIX by package-windows.ps1 -Msix).
/// The Store installs and updates the app, so the in-app updater is off: no Check for Updates, no launch check, no
/// Settings › Updates page. The setup and zip builds are unchanged.
/// </summary>
internal static class StoreBuild
{
#if BASTION_STORE
    public const bool IsStore = true;
#else
    public const bool IsStore = false;
#endif

    /// <summary>
    /// A per-user folder for files that programs outside the package must read (WSL reads the Ansible inventory through
    /// /mnt/c). In the MSIX, writes under %LOCALAPPDATA% go to a private per-package copy that WSL never sees, so the Store
    /// build uses the package's real LocalCache folder; other builds keep %LOCALAPPDATA%\Gantry.
    /// </summary>
    public static string SharedLocalDir(string name) =>
#if BASTION_STORE
        Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, name);
#else
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gantry", name);
#endif
}
