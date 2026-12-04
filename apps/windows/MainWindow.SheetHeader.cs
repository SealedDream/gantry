using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

// V13 layout audit (c): a manager sheet's actions live in its title row (the ShowSheet meta slot), one Add per sheet,
// and never under an empty state. The filter (if any) comes first, then the icon actions, as the Tasks page header.
public sealed partial class MainWindow
{
    /// <summary>The title-row actions: <paramref name="filter"/> (optional) then <paramref name="actions"/>, right-aligned.</summary>
    private static StackPanel SheetHeaderActions(FrameworkElement? filter, params FrameworkElement[] actions)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space4"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(bar, "SheetHeaderActions");
        if (filter is not null)
        {
            filter.Margin = new Thickness(0, 0, Ui.Double("Space4"), 0);
            bar.Children.Add(filter);
        }
        foreach (var a in actions) bar.Children.Add(a);
        return bar;
    }

    /// <summary>The sheet's one Add: a + icon named <paramref name="name"/> (tests and screen readers) with <paramref name="tip"/>.</summary>
    private static Button HeaderAdd(string name, string tip, Action click) => FooterIcon("GlyphAdd", name, tip, click);
}
