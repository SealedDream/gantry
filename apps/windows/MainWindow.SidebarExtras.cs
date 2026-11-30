using Bastion.Shell.Interop;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Bastion.Shell;

// Native Mac parity (audit rows 5-6): the sidebar's workspace row under the search box (SidebarWorkspaceMenu) and the
// faint rotating tip at the library's foot (TipsLine, setting ui.tips). Both are built after the first frame.
public sealed partial class MainWindow
{
    private const string NoWorkspace = "No Workspace";
    private static readonly TimeSpan TipInterval = TimeSpan.FromMinutes(3);
    private static readonly (string Text, string Id)[] LibraryTips =
        [("hides this panel", "toggle-library"), ("filters connections", "focus-search"), ("opens the command palette", "palette")];

    private Button? _workspaceRow;
    private TextBlock? _workspaceLabel;
    private Grid? _tipLine;
    private TextBlock? _tipText;
    private DispatcherQueueTimer? _tipTimer;
    private bool _tipsDismissed;

    private void BuildSidebarExtras()
    {
        if (_workspaceRow is not null || _windowClosed) return;
        BuildWorkspaceRow();
        BuildTipLine();
    }

    // ---- Workspace row ----

    private void BuildWorkspaceRow()
    {
        _workspaceLabel = new TextBlock { Text = NoWorkspace, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnSpacing = Ui.Double("Space8") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = FluentIcons.Object("workspace"), FontSize = Ui.Double("IconSize"), VerticalAlignment = VerticalAlignment.Center };
        var chevron = new FontIcon { Glyph = "", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 };
        Grid.SetColumn(_workspaceLabel, 1);
        Grid.SetColumn(chevron, 2);
        grid.Children.Add(icon);
        grid.Children.Add(_workspaceLabel);
        grid.Children.Add(chevron);
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) => FillWorkspaceMenu(menu);
        _workspaceRow = new Button
        {
            Content = grid, Flyout = menu, Style = Ui.Style("SubtleButtonStyle"), MinHeight = 28,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(8, 0, 8, 4),
        };
        // "Workspaces", not "Workspace": that is the main area's landmark name (MainWindow.xaml), which UI tests and
        // screen-reader landmark navigation find by name. The same name here made them open this menu instead
        // (inspector-state 'Gantry menu has Inspector', WIN-INSPECTOR-MENU). The current one is in HelpText.
        AutomationProperties.SetName(_workspaceRow, "Workspaces");
        AutomationProperties.SetAutomationId(_workspaceRow, "SidebarWorkspace");
        NavHeaderStack.Children.Add(_workspaceRow);
        RefreshWorkspaceRow();
    }

    /// <summary>The row's label and tooltip follow the current workspace.</summary>
    private void RefreshWorkspaceRow()
    {
        if (_workspaceRow is null || _workspaceLabel is null) return;
        _workspaceLabel.Text = _currentWorkspace ?? NoWorkspace;
        ToolTipService.SetToolTip(_workspaceRow, _currentWorkspace is { } n ? $"Workspace “{n}”: open, save or manage workspaces" : "Open, save or manage workspaces");
        AutomationProperties.SetHelpText(_workspaceRow, _workspaceLabel.Text);
    }

    /// <summary>The Mac's WorkspaceMenuItems: each workspace (current one checked), Save Current Layout…, Manage Workspaces….</summary>
    private void FillWorkspaceMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        IReadOnlyList<WorkspaceDto> list;
        try { list = Workspaces.List(); }
        catch (BastionException ex) { Announce("Workspaces could not be read: " + ex.Message); list = []; }
        foreach (var ws in list)
        {
            var item = new ToggleMenuFlyoutItem { Text = ws.Name, IsChecked = ws.Name == _currentWorkspace };
            item.Click += (_, _) => _ = OpenWorkspaceAsync(ws);
            menu.Items.Add(item);
        }
        if (list.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        var save = new MenuFlyoutItem { Text = "Save Current Layout…", IsEnabled = SavableTabs().Count > 0 };
        save.Click += (_, _) => _ = SaveWorkspaceAsync();
        var manage = new MenuFlyoutItem { Text = "Manage Workspaces…" };
        manage.Click += (_, _) => OpenWorkspaceManager();
        menu.Items.Add(save);
        menu.Items.Add(manage);
    }

    // ---- Tip line ----

    private void BuildTipLine()
    {
        // Wraps to a second line in a narrow sidebar: a cut-off tip ("…opens the command…") said nothing (design rule TRIMMED).
        _tipText = new TextBlock { Style = Ui.Style("CaptionTertiaryTextStyle"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = new FontIcon { Glyph = "", FontSize = 10 }, Style = Ui.Style("SubtleButtonStyle"), MinWidth = 24, MinHeight = 24, Opacity = 0 };
        ToolTipService.SetToolTip(close, "Hide tips (turn off in Settings → General)");
        AutomationProperties.SetName(close, "Hide tips");
        close.Click += (_, _) => { _tipsDismissed = true; RefreshTipLine(); };
        _tipLine = new Grid { Padding = new Thickness(12, 0, 4, 0) };
        _tipLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _tipLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(close, 1);
        _tipLine.Children.Add(_tipText);
        _tipLine.Children.Add(close);
        _tipLine.PointerEntered += (_, _) => close.Opacity = 1;
        _tipLine.PointerExited += (_, _) => close.Opacity = 0;
        close.GotFocus += (_, _) => close.Opacity = 1;
        close.LostFocus += (_, _) => close.Opacity = 0;
        AutomationProperties.SetAutomationId(_tipLine, "LibraryTips");
        Grid.SetRow(_tipLine, 5);
        NavPane.Children.Insert(NavPane.Children.IndexOf(NavBottomBar), _tipLine);
        _tipTimer = DispatcherQueue.CreateTimer();
        _tipTimer.Interval = TipInterval;
        _tipTimer.Tick += (_, _) => RefreshTipLine();
        _tipTimer.Start();
        RefreshTipLine();
    }

    /// <summary>One tip, chosen by the clock (as the Mac's timeline); hidden when ui.tips is off, ✕ was used, or no tip has a key.</summary>
    private void RefreshTipLine()
    {
        if (_tipLine is null || _tipText is null) return;
        var lines = LibraryTips.Select(t => ShortcutText(t.Id) is { Length: > 0 } k ? $"{k} {t.Text}" : null).OfType<string>().ToList();
        var on = !_tipsDismissed && !_tipsNoRoom && lines.Count > 0 && SettingValue("ui.tips") == "true";
        _tipLine.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) { _tipTimer?.Stop(); return; }
        if (_tipTimer is { IsRunning: false } timer) timer.Start();
        var slot = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / (long)TipInterval.TotalSeconds);
        _tipText.Text = "Tip: " + lines[slot % lines.Count];
        AutomationProperties.SetName(_tipLine, _tipText.Text);
    }
}
