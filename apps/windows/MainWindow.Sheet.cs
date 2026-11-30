using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

// Manager sheets (parity batch 2, row 16): Recently Deleted, Workspaces, Tunnels, Gateways and Tasks open as a centred
// sheet over the dimmed window, as on the Mac (title row with an optional meta line on the right, the list or an empty
// state, footer buttons with Done on the right). One host: PageHost/PageCard in MainWindow.xaml, also used by full pages.
public sealed partial class MainWindow
{
    /// <summary>Show a manager sheet. <paramref name="leading"/> sit bottom left (Empty…, +), <paramref name="trailing"/> before Done.</summary>
    private void ShowSheet(string title, UIElement content, FrameworkElement? meta = null,
        IReadOnlyList<FrameworkElement>? leading = null, IReadOnlyList<FrameworkElement>? trailing = null, bool wide = false)
    {
        ShowPage(null, title, content, meta);
        SetSheetLayout(true, wide);
        PageClose.Visibility = Visibility.Collapsed; // Done in the footer closes, as on the Mac; Esc still closes
        PageFooterLeft.Children.Clear();
        PageFooterRight.Children.Clear();
        foreach (var b in leading ?? []) PageFooterLeft.Children.Add(b);
        foreach (var b in trailing ?? []) PageFooterRight.Children.Add(b);
        var done = new Button { Content = "Done" };
        AutomationProperties.SetAutomationId(done, "PageClose"); // the header X is hidden; suites close pages by this id
        AutomationProperties.SetName(done, "Done, close " + title);
        done.Click += (_, _) => ClosePage();
        PageFooterRight.Children.Add(done);
        PageFooter.Visibility = Visibility.Visible;
    }

    /// <summary>Sheet: over the whole window (title bar included, so no title-bar tooltip lands on it), centred, dimmed behind.</summary>
    private void SetSheetLayout(bool sheet, bool wide = false)
    {
        if (PageCard is null) return;
        Grid.SetRow(PageHost, sheet ? 0 : 1);
        Grid.SetRowSpan(PageHost, sheet ? 2 : 1);
        PageHost.Background = sheet ? Ui.Brush(RootGrid, "ScrimBrush") : null;
        Grid.SetColumn(PageCard, sheet ? 0 : 1);
        Grid.SetColumnSpan(PageCard, sheet ? 2 : 1);
        // A wide sheet (Activity: a table) is 900 wide as the Mac's panel, never wider than the window allows.
        // MaxWidth with Stretch: centred at its width, narrower when the window is (no clipping at 800 px).
        PageCard.MaxWidth = !sheet ? double.PositiveInfinity : wide ? Ui.Double("SheetWideWidth") : Ui.Double("SheetWidth");
        PageCard.MinHeight = sheet ? Ui.Double("SheetMinHeight") : 0;
        PageCard.Margin = sheet ? Ui.Thickness("SheetOuterMargin") : default;
        PageCard.HorizontalAlignment = HorizontalAlignment.Stretch;
        PageCard.VerticalAlignment = sheet ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        PageCard.CornerRadius = sheet ? Ui.Radius("RadiusLarge") : Ui.Radius("LayerCornerRadius");
        if (!sheet)
        {
            PageFooter.Visibility = Visibility.Collapsed;
            PageFooterLeft.Children.Clear();
            PageFooterRight.Children.Clear();
            PageClose.Visibility = Visibility.Visible;
        }
    }

    /// <summary>The Mac's empty state: icon, bold title, one line, and an optional action button.</summary>
    private StackPanel SheetEmptyState(string glyphKey, string title, string line, string? action = null, Action? onAction = null)
    {
        var panel = new StackPanel
        {
            Spacing = Ui.Double("Space8"), HorizontalAlignment = HorizontalAlignment.Center,
            Margin = Ui.Thickness("SheetOuterMargin"),
        };
        var icon = Ui.Icon(glyphKey, "EmptyStateIconSize");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.Foreground = Ui.Brush(RootGrid, "TextSecondaryBrush");
        panel.Children.Add(icon);
        var head = Ui.Text(title, "BodyStrongTextStyle");
        head.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(head);
        var body = Ui.Text(line, "BodySecondaryTextStyle");
        body.HorizontalAlignment = HorizontalAlignment.Center;
        body.TextAlignment = TextAlignment.Center;
        body.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(body);
        if (action is not null && onAction is not null)
        {
            var b = new Button { Content = action, HorizontalAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => onAction();
            panel.Children.Add(b);
        }
        return panel;
    }
}
