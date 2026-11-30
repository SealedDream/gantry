using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

// WIN-PANEL-PARITY (owner 2026-11-27): the Application section (Tasks, Triggers) sits under the library tree, above
// Credentials, as a section of its own: collapsible from its heading and closable (heading menu, ⋯ › Application
// section brings it back). Same control as the Credentials section (CredentialsPane), same place as on the Mac.
public sealed partial class MainWindow
{
    private CredentialsPane? _applicationPane;
    private bool _applicationPaneWired;
    /// <summary>Application rows the user opened (Tasks), this run.</summary>
    private readonly HashSet<string> _applicationExpanded = [];
    /// <summary>The user folded the Application heading, this run.</summary>
    private bool _applicationCollapsed;

    /// <summary>Build the section beside the Credentials one (row 3; Credentials row 4).</summary>
    private void BuildApplicationPane()
    {
        if (_applicationPane is not null || _windowClosed) return;
        var pane = new CredentialsPane();
        pane.SetSectionName("Application section", "Application");
        Grid.SetRow(pane, 3);
        _applicationPane = pane;
        var at = _credentialsPane is { } creds ? NavPane.Children.IndexOf(creds) : NavPane.Children.IndexOf(NavBottomBar);
        NavPane.Children.Insert(at, pane);
    }

    /// <summary>Redraw the section (hidden while closed, or while a search matches none of its rows).</summary>
    private void RefreshApplicationPane()
    {
        if (_applicationPane is not { } pane) return;
        if (!_applicationPaneWired) WireApplicationPane(pane);
        pane.Show(_appearance.ApplicationHidden ? null : ApplicationSection());
        if (_titleBar?.NavApplicationToggle is { } toggle) toggle.IsChecked = !_appearance.ApplicationHidden;
    }

    private void WireApplicationPane(CredentialsPane pane)
    {
        _applicationPaneWired = true;
        pane.MenuFor = target => TaskRowMenu(target) is { } taskMenu ? taskMenu : ApplicationHeadingMenu();
        pane.ExpandedChanged = (id, open) =>
        {
            if (id == TreeItem.ApplicationGroupId) _applicationCollapsed = !open;
            else if (open) _applicationExpanded.Add(id);
            else _applicationExpanded.Remove(id);
        };
        pane.DragStart = (_, _) => false; // nothing in it moves
    }

    private List<MenuFlyoutItemBase> ApplicationHeadingMenu()
    {
        var tasks = new MenuFlyoutItem { Text = "Open Tasks" };
        tasks.Click += (_, _) => OpenTaskManager();
        var triggers = new MenuFlyoutItem { Text = "Open Triggers…" };
        triggers.Click += (_, _) => _ = TriggersAsync();
        var hide = new MenuFlyoutItem { Text = "Hide Application Section" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(hide, "Show it again from the ⋯ menu, Application section");
        hide.Click += (_, _) => SetApplicationShown(false);
        return [tasks, triggers, new MenuFlyoutSeparator(), hide];
    }

    private void SetApplicationShown(bool shown)
    {
        _appearance.SetApplicationHidden(!shown, save: !_demo);
        RefreshApplicationPane();
    }

    private void NavApplicationToggle_Click(object sender, RoutedEventArgs e) =>
        SetApplicationShown((sender as ToggleMenuFlyoutItem)?.IsChecked == true);
}
