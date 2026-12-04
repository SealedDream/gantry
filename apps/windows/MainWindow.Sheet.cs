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
        IReadOnlyList<FrameworkElement>? leading = null, IReadOnlyList<FrameworkElement>? trailing = null, bool wide = false,
        bool fullWidth = false, bool empty = false)
    {
        // V13 layout audit: an empty sheet's body fills the card (no scroll) and its empty state sits in the middle.
        if (empty && content is FrameworkElement body) body.VerticalAlignment = VerticalAlignment.Center;
        ShowPage(null, title, content, meta, fill: empty);
        // fullWidth: a list that should use the whole sheet (Tasks, V13-WIN-TASKS) drops the page's readable-width cap;
        // the sheet's own MaxWidth still bounds it.
        if (fullWidth) PageContentColumn.MaxWidth = double.PositiveInfinity;
        SetSheetLayout(true, wide);
        // A wide sheet holds a table: its width is the sheet's (SheetWideWidth), not the 760 px readable-text cap, which
        // left the star columns short and cut Connection and Host with empty space right of Result (V13-PLUGIN-ACTIVITY).
        // ShowPage sets the cap again for the next page.
        if (wide) PageContentColumn.MaxWidth = double.PositiveInfinity;
        PageClose.Visibility = Visibility.Collapsed; // Done in the footer closes, as on the Mac; Esc still closes
        PageFooterLeft.Children.Clear();
        PageFooterRight.Children.Clear();
        foreach (var b in leading ?? []) PageFooterLeft.Children.Add(b);
        foreach (var b in trailing ?? []) PageFooterRight.Children.Add(b);
        var done = new Button { Content = "Done", Style = Ui.Style("DialogDismissButtonStyle") };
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
        // The sheet's scrim dims the window, so the caption buttons dim with it, on the frame that draws it (V13-B1).
        if (sheet) DimCaptionButtonsWhenDrawn(() => PageHost is { Visibility: Visibility.Visible, Background: not null });
        else UpdateCaptionDim();
        Grid.SetColumn(PageCard, sheet ? 0 : 1);
        Grid.SetColumnSpan(PageCard, sheet ? 2 : 1);
        // A wide sheet (Activity: a table) is 900 wide as the Mac's panel, never wider than the window allows.
        // MaxWidth with Stretch: centred at its width, narrower when the window is (no clipping at 800 px).
        PageCard.MaxWidth = !sheet ? double.PositiveInfinity : wide ? Ui.Double("SheetWideWidth") : Ui.Double("SheetWidth");
        PageCard.MinHeight = 0;
        PageCard.MaxHeight = double.PositiveInfinity;
        PageCard.Margin = default;
        if (sheet) FitSheet(); // margin clear of the caption band, height within the room
        // A sheet uses the one sheet inset (SheetInset); a page keeps the page padding.
        PageHeader.Padding = Ui.Thickness(sheet ? "SheetHeaderPadding" : "InspectorHeaderPadding");
        PageContent.Padding = Ui.Thickness(sheet ? "SheetBodyPadding" : "InspectorBodyPadding");
        PageFooter.Padding = Ui.Thickness(sheet ? "SheetFooterPadding" : "InspectorHeaderPadding");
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
