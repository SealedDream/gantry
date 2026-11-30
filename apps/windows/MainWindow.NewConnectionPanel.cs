using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Bastion.Shell;

// New Connection as an inline right-hand panel, as on the Mac (NewConnectionOverlay, parity row 11): the form sits over
// the trailing edge of the window body, the tree and sessions stay usable beside it, and the footer has Cancel and
// Add Connection. Enter adds, Esc cancels. One panel at a time.
public sealed partial class MainWindow
{
    private Border? _newConnectionPanel;

    /// <summary>Show <paramref name="body"/> in the panel; true when Add Connection was pressed and the form validated.</summary>
    private Task<bool> ShowNewConnectionPanelAsync(UIElement body, AddConnectionForm form)
    {
        var done = new TaskCompletionSource<bool>();
        var title = Ui.Text("New Connection", "BodyStrongTextStyle");
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var cancel = new Button { Content = "Cancel" };
        var add = new Button { Content = "Add Connection", Style = Ui.Style("AccentButtonStyle") };
        AutomationProperties.SetAutomationId(add, "NewConnectionAdd");
        // The divider is the footer's, across the panel's full width; only the buttons sit right (a right-aligned panel
        // carrying the border drew the line over the buttons alone, wfit5).
        var footer = new Border
        {
            Padding = Ui.Thickness("InspectorHeaderPadding"),
            BorderBrush = Ui.Brush(RootGrid, "DividerBrush"), BorderThickness = Ui.Thickness("TopDividerThickness"),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, add } },
        };
        // Design audit U10: a close X in the header, as the inspector's Hide button (Esc and Cancel do the same).
        var close = new Button { Style = Ui.Style("SubtleButtonStyle"), Content = Ui.Icon("GlyphClose", "SmallIconSize"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(close, "Close");
        ToolTipService.SetToolTip(close, "Close (Esc)");
        var headerRow = new Grid { Children = { title, close } };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(close, 1);
        var header = new Border
        {
            Padding = Ui.Thickness("InspectorHeaderPadding"), Child = headerRow,
            BorderBrush = Ui.Brush(RootGrid, "DividerBrush"), BorderThickness = Ui.Thickness("BottomDividerThickness"),
        };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = new ScrollViewer { Content = new Border { Padding = Ui.Thickness("InspectorBodyPadding"), Child = body } };
        Grid.SetRow(scroll, 1);
        Grid.SetRow(footer, 2);
        layout.Children.Add(header);
        layout.Children.Add(scroll);
        layout.Children.Add(footer);
        var panel = _newConnectionPanel = new Border
        {
            Width = Ui.Double("NewConnectionPanelWidth"), HorizontalAlignment = HorizontalAlignment.Right,
            Background = Ui.Brush(RootGrid, "LayerBackgroundBrush"),
            BorderBrush = Ui.Brush(RootGrid, "DividerBrush"), BorderThickness = Ui.Thickness("LeftDividerThickness"),
            Child = layout,
        };
        AutomationProperties.SetName(panel, "New Connection");
        AutomationProperties.SetLandmarkType(panel, Microsoft.UI.Xaml.Automation.Peers.AutomationLandmarkType.Form);
        Grid.SetRow(panel, 1);

        // Design audit U9: the body makes room for the panel instead of running under it, so the start page reflows and
        // centres its empty state in what is left (the panel's width is the one margin; nothing else moves).
        // Only while the workspace keeps a usable width beside it (WorkspaceMinWidth): an 800 px window with the Library
        // open left the middle column ~140 px wide, its title, counts and labels cut (wfit3). Narrower than that, the
        // panel covers the whole workspace column, so no page is left half cut behind it (wfit4: Filter and toolbar cut
        // with no edge). Sessions keep running under it. Re-decided on resize.
        // Covered, a page (folder dashboard, connection page, start page) is collapsed, so what is behind the panel is
        // neither half drawn nor read by a screen reader as if it were beside the form (wfit5: its texts and buttons were
        // measured against the panel's). Sessions are never collapsed: they keep their size and keep running.
        var bodyMargin = Body.Margin;
        var panelWidth = panel.Width;
        var workspaceWidth = Workspace.ActualWidth; // tracked by the window's width while the workspace is collapsed
        var workspaceLeft = Workspace.TransformToVisual(RootGrid).TransformPoint(default).X;
        var rootWidth = RootGrid.ActualWidth;
        var collapsedPage = false;
        void MakeRoom()
        {
            if (collapsedPage) workspaceWidth += RootGrid.ActualWidth - rootWidth;
            else { workspaceWidth = Workspace.ActualWidth + (Body.Margin.Right - bodyMargin.Right); workspaceLeft = Workspace.TransformToVisual(RootGrid).TransformPoint(default).X; }
            rootWidth = RootGrid.ActualWidth;
            var keep = workspaceWidth - panelWidth >= Ui.Double("WorkspaceMinWidth");
            Body.Margin = new Thickness(bodyMargin.Left, bodyMargin.Top, bodyMargin.Right + (keep ? panelWidth : 0), bodyMargin.Bottom);
            panel.Width = keep ? panelWidth : Math.Max(panelWidth, rootWidth - workspaceLeft);
            collapsedPage = !keep && SessionHost.Visibility != Visibility.Visible;
            Workspace.Visibility = collapsedPage ? Visibility.Collapsed : Visibility.Visible;
        }
        SizeChangedEventHandler resized = (_, _) => MakeRoom();
        MakeRoom();
        RootGrid.SizeChanged += resized;

        void Finish(bool ok)
        {
            if (_newConnectionPanel != panel) return;
            _newConnectionPanel = null;
            RootGrid.Children.Remove(panel);
            RootGrid.SizeChanged -= resized;
            Body.Margin = bodyMargin;
            Workspace.Visibility = Visibility.Visible;
            done.TrySetResult(ok);
            FocusTreeSelection();
        }

        cancel.Click += (_, _) => Finish(false);
        close.Click += (_, _) => Finish(false);
        add.Click += (_, _) => { if (form.Validate()) Finish(true); };
        panel.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape) { e.Handled = true; Finish(false); }
            else if (e.Key == VirtualKey.Enter && e.OriginalSource is not Button) { e.Handled = true; if (form.Validate()) Finish(true); }
        };
        // Under pages and dialogs (a modal opened from the form, a sheet) and over the body.
        RealiseHosts();
        var at = RootGrid.Children.IndexOf(PageHost);
        RootGrid.Children.Insert(at < 0 ? RootGrid.Children.Count : at, panel);
        form.FirstField.Loaded += (_, _) => form.FirstField.Focus(FocusState.Programmatic);
        return done.Task;
    }
}
