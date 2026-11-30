using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

// Multi-key folders (owner 2026-11-27): a folder holds a main login and ordered backups. Its connections use the first
// without asking; when the server refuses it, the core tries the next in this order (like OpenSSH trying each
// IdentityFile), and the sign-in sheet shows only when all are refused. The core keeps the order (bastion_core::logins).
public sealed partial class MainWindow
{
    private async Task ShowFolderKeysDialogAsync(TreeItem folder)
    {
        var (folderId, name) = (folder.Id, folder.Name);
        if (_modal is not null || !await ConfirmVaultOpenAsync()) return;
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 280, MinWidth = 320 };
        AutomationProperties.SetName(list, "Folder logins");
        AutomationProperties.SetAutomationId(list, "FolderKeysList");
        var add = new ComboBox { Header = "Add a saved credential", HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Choose…" };
        AutomationProperties.SetAutomationId(add, "FolderKeysAdd");
        Button Action(string text, string id)
        {
            var b = new Button { Content = text, Style = Ui.Style("FilledButtonStyle") };
            AutomationProperties.SetAutomationId(b, id);
            return b;
        }
        var up = Action("Move Up", "FolderKeysUp");
        var down = Action("Move Down", "FolderKeysDown");
        var remove = Action("Remove", "FolderKeysRemove");
        // Design audit U54: with no logins the list and the reorder buttons give way to one line saying what to do.
        var empty = Ui.Text("No logins yet. Add a saved credential below.", "BodySecondaryTextStyle");
        empty.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(empty, "FolderKeysEmpty");
        StackPanel? buttons = null;
        var note = Ui.Text("", "BodySecondaryTextStyle");
        note.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(note, "FolderKeysNote");
        List<string> order = [];
        List<CredentialDto> all = [];
        List<CredentialDto> addable = [];

        void Refresh(int select = -1)
        {
            try
            {
                order = OpenCredentials().NodeLogins(_library, folderId).ToList();
                all = OpenCredentials().List().ToList();
            }
            catch (BastionException ex) { note.Text = ex.Message; return; }
            var byId = all.ToDictionary(c => c.Id);
            list.Items.Clear();
            for (var i = 0; i < order.Count; i++)
            {
                var label = byId.TryGetValue(order[i], out var c) ? $"{c.Name} ({c.Username})" + (c.IsSshKey ? "  ·  key" : "") : "Missing credential";
                list.Items.Add((i == 0 ? "Main: " : $"Backup {i}: ") + label);
            }
            addable = all.Where(c => !order.Contains(c.Id)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            add.Items.Clear();
            foreach (var c in addable) add.Items.Add($"{c.Name} ({c.Username})");
            if (select >= 0 && select < order.Count) list.SelectedIndex = select;
            var none = order.Count == 0;
            empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
            if (buttons is not null) buttons.Visibility = list.Visibility;
            UpdateButtons();
        }

        void UpdateButtons()
        {
            var i = list.SelectedIndex;
            up.IsEnabled = i > 0;
            down.IsEnabled = i >= 0 && i < order.Count - 1;
            remove.IsEnabled = i >= 0;
        }

        void Change(Action edit, int select)
        {
            try
            {
                edit();
                SaveLibrary();
                note.Text = "";
            }
            catch (BastionException ex) { note.Text = ex.Message; return; }
            Refresh(select);
        }

        void Move(int by)
        {
            if (list.SelectedIndex is not (>= 0 and var i) || i + by < 0 || i + by >= order.Count) return;
            var next = order.ToList();
            (next[i], next[i + by]) = (next[i + by], next[i]);
            Change(() => OpenCredentials().ReorderLogins(_library, folderId, next), i + by);
        }

        list.SelectionChanged += (_, _) => UpdateButtons();
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        remove.Click += (_, _) =>
        {
            if (list.SelectedIndex is not (>= 0 and var i) || i >= order.Count) return;
            var id = order[i];
            Change(() => OpenCredentials().RemoveLogin(_library, folderId, id), Math.Min(i, order.Count - 2));
        };
        add.SelectionChanged += (_, _) =>
        {
            if (add.SelectedIndex is not (>= 0 and var i) || i >= addable.Count) return;
            var id = addable[i].Id;
            Change(() => OpenCredentials().AddLogin(_library, folderId, id), order.Count);
        };
        Refresh();
        var hint = Ui.Text("Connections in this folder sign in with the main login. If the server refuses it, the backups are tried in order.", "BodySecondaryTextStyle");
        hint.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(hint, "FolderKeysHint");
        buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), Children = { up, down, remove }, Visibility = list.Visibility };
        var body = new StackPanel { Spacing = Ui.Double("Space12"), Children = { hint, empty, list, buttons, add, note } };
        await ShowModal("Logins for " + name, body, primary: "Done", cancel: null);
        // Connections remember the login that worked this run; a new order must win over it.
        foreach (var id in ConnectionIdsUnder(folder)) ForgetLogin(id);
        Reload(folderId);
    }

    /// <summary>Snapshot/UI tests: open the folder Logins dialog for a named folder.</summary>
    internal Task ShowFolderKeysForSnapshot(string name) =>
        LibraryItemForSnapshot(name) is { Folder: not null } item ? ShowFolderKeysDialogAsync(item) : Task.CompletedTask;
}
