using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

/// <summary>
/// Settings › Import and Export (WIN-MENU-IMPORT): what used to fill the ⋯ menu. The Mac keeps these in its File menu;
/// Windows has no menu bar, so they live with the settings. OpenSSH can be read from %USERPROFILE%\.ssh (or the folder
/// set under SSH config sources), from another folder, or from one config file.
/// </summary>
public sealed partial class MainWindow
{
    private const string ImportCategory = "import-export";

    private void FillImportPage(StackPanel content)
    {
        content.Children.Add(SectionHeader("Import"));
        content.Children.Add(GroupedRows.Group(new UIElement[]
        {
            ActionRow("Connections", "CSV, .rdp, .reg, JSON, .rdg or XML from another app.", "Import…", (_, _) => _ = OverSettingsAsync(ImportConnectionsAsync), "Import Connections"),
            ActionRow("KeePass file", "Entries from a .kdbx file.", "Import…", ImportKeePass_Click, "Import KeePass File"),
        }));
        content.Children.Add(SectionHeader("OpenSSH"));
        var userDir = SshWorkflow.UserDir(SessionDataDir);
        var from = Ui.Text("Reads " + userDir, "CaptionSecondaryTextStyle");
        from.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(from);
        // Audit U43: one card of rows, as every other page; three buttons side by side ran past the right edge.
        content.Children.Add(GroupedRows.Group(new UIElement[]
        {
            ActionRow("SSH config", "Hosts from config, its Includes and config.d. Nothing in them is run.", "Import…",
                (_, _) => _ = OverSettingsAsync(() => ImportSshAsync(userDir, SshConfigLocation.SystemFile)), "Import SSH Config"),
            ActionRow("One config file", "Import hosts from one OpenSSH config file.", "Choose File…", (_, _) => _ = ImportSshFromFileAsync(), "Choose File"),
            ActionRow("A folder like .ssh", "Config, its Includes and config.d.", "Choose Folder…", (_, _) => _ = ImportSshFromFolderAsync(), "Choose Folder"),
            ActionRow("Config sources", "Which files are read, placeholders, and changes since the last import.", "Edit…", (_, _) => _ = OverSettingsAsync(EditSshSourcesAsync), "SSH Config Sources"),
        }));
        content.Children.Add(SectionHeader("Export"));
        content.Children.Add(GroupedRows.Group(new UIElement[]
        {
            ActionRow("Connections file", "Folders and connections, without passwords: a backup, or to import on another PC.", "Export…", ExportLibrary_Click, "Export Connections to a File"),
            ActionRow("ssh_config", "SSH connections as OpenSSH Host entries.", "Export…", ExportSsh_Click, "Export to ssh_config"),
            ActionRow("Ansible inventory", "SSH connections as an Ansible inventory.", "Export…", ExportAnsible_Click, "Export Ansible Inventory"),
        }));
    }

    /// <summary>One config file: its folder is the root (so relative Includes resolve), the file is read as an extra file.</summary>
    internal async Task ImportSshFromFileAsync()
    {
        if (_modal is not null) return;
        var path = TestHooks.SshPath;
        if (path is null)
        {
            path = await PickSshPathAsync(async () =>
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, PickerOwner());
                return (await picker.PickSingleFileAsync())?.Path;
            });
            if (path is null) return;
        }
        if (Path.GetDirectoryName(path) is not { Length: > 0 } dir) return;
        await OverSettingsAsync(() => ImportSshAsync(dir, path));
    }

    /// <summary>A folder laid out like .ssh (config, Includes, config.d); the system-wide file is not added.</summary>
    internal async Task ImportSshFromFolderAsync()
    {
        if (_modal is not null) return;
        var dir = TestHooks.SshPath;
        if (dir is null)
        {
            dir = await PickSshPathAsync(async () =>
            {
                var picker = new Windows.Storage.Pickers.FolderPicker();
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, PickerOwner());
                return (await picker.PickSingleFolderAsync())?.Path;
            });
            if (dir is null) return;
        }
        await OverSettingsAsync(() => ImportSshAsync(dir, null));
    }

    /// <summary>Run a file or folder picker; a picker that cannot open (no desktop broker, a session without a shell)
    /// is reported in the window instead of ending the app from an unobserved async exception.</summary>
    private async Task<string?> PickSshPathAsync(Func<Task<string?>> pick)
    {
        try { return await pick(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Error("OpenSSH import: the picker did not open: " + ex.Message);
            await ShowModal("Could not open the picker", Ui.Text(ex.Message, "BodyTextStyle"), primary: "OK", cancel: null);
            return null;
        }
    }

    /// <summary>The picker belongs to the Settings window when it is open, so it opens in front of it.</summary>
    private IntPtr PickerOwner() => WinRT.Interop.WindowNative.GetWindowHandle(_settingsWindow is { } w ? w : this);
}
