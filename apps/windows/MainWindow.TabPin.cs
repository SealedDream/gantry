using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

// Pinned tabs (Native Mac TabMenu "Pin Tab" / "Unpin Tab", Sessions.setPinned): a pinned tab sits at the start of the
// strip as its icon only, leaves its group and offers no group entries; unpinning gives it back its title. Torn-off
// tabs unpin, as on the Mac. The state lives for the tab's life.
public sealed partial class MainWindow
{
    /// <summary>A pinned tab is its icon with even padding: a control-height square plus the tab's side padding.</summary>
    private static double PinnedTabWidth => Ui.Double("ControlHeight") + 2 * Ui.Double("Space8");

    private void SetPinned(WorkspaceTab tab, bool pinned)
    {
        if (tab.Pinned == pinned) return;
        tab.Pinned = pinned;
        if (pinned) tab.Group = null; // a pinned tab leaves its group (Mac: removeFromGroup)
        var others = _tabs.Where(t => !ReferenceEquals(t, tab)).ToList();
        // Pinning puts it after the other pinned tabs; unpinning puts it first among the unpinned ones (Mac: move to the pinned count).
        others.Insert(others.Count(t => t.Pinned), tab);
        TabStore.Reorder(this, others);
        RenderStrip();
        UpdateWorkspace();
        Announce(pinned ? $"{tab.Title} pinned" : $"{tab.Title} unpinned");
    }

    /// <summary>Pinned tabs stay first whatever moved them (a drag, a restore); the relative order is kept.</summary>
    private void KeepPinnedFirst()
    {
        if (!_tabs.SkipWhile(t => t.Pinned).Any(t => t.Pinned)) return;
        TabStore.Reorder(this, _tabs.Where(t => t.Pinned).Concat(_tabs.Where(t => !t.Pinned)).ToList());
    }

    /// <summary>Horizontal strip: a pinned tab shows only its icon (title in the tooltip and UIA name); the vertical list keeps titles.</summary>
    private void StylePinned(WorkspaceTab tab)
    {
        var compact = tab.Pinned && !VerticalTabs;
        tab.Label.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        tab.Close.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        tab.Header.MinWidth = compact ? 0 : Ui.Double("TabMinWidth");
        tab.Header.Width = compact ? PinnedTabWidth : double.NaN;
        tab.Header.MaxWidth = compact ? PinnedTabWidth : double.PositiveInfinity;
        AutomationProperties.SetItemType(tab.Select, tab.Pinned ? "Pinned tab" : "");
    }

    /// <summary>"Pin Tab" / "Unpin Tab" for the tab menu; the text follows the state when the menu opens.</summary>
    private MenuFlyoutItem PinTabItem(MenuFlyout menu, WorkspaceTab tab)
    {
        var pin = new MenuFlyoutItem { Text = "Pin Tab" };
        AutomationProperties.SetAutomationId(pin, "TabPin");
        pin.Click += (_, _) => SetPinned(tab, !tab.Pinned);
        menu.Opening += (_, _) =>
        {
            pin.Text = tab.Pinned ? "Unpin Tab" : "Pin Tab";
            pin.Visibility = tab.Window is null ? Visibility.Visible : Visibility.Collapsed;
        };
        return pin;
    }

    /// <summary>"Move Tab to Main Window" (Mac TabMenu): shown only for a torn-off tab.</summary>
    private MenuFlyoutItem RedockTabItem(MenuFlyout menu, WorkspaceTab tab)
    {
        var redock = new MenuFlyoutItem { Text = "Move Tab to Main Window" };
        AutomationProperties.SetAutomationId(redock, "TabRedock");
        redock.Click += (_, _) => RedockFromWindow(tab);
        menu.Opening += (_, _) => redock.Visibility = tab.Window is null ? Visibility.Collapsed : Visibility.Visible;
        return redock;
    }
}
