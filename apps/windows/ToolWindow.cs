using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace Bastion.Shell;

/// <summary>A window the main window's dialogs can move onto while a dialog opened from it is up.</summary>
internal interface IModalWindow
{
    Grid Root { get; }
    void HostModal(FrameworkElement modal);
    void ReleaseModal(FrameworkElement modal);
    void Activate();
}

/// <summary>
/// A manager in a window of its own, as the Mac opens them (CredentialManager.swift, HostCAManager.swift): the app's own
/// title row (no system title bar), a page header with the title and its actions, and the page below. The main window
/// builds the page (MainWindow.ToolWindows.cs); this window only frames it. One window per manager: opening it again
/// brings it forward.
/// </summary>
internal sealed partial class ToolWindow : Window, IModalWindow
{
    private readonly Grid _titleBar;
    private readonly TextBlock _windowName;
    private readonly Border _header;
    private readonly TextBlock _title;
    private readonly ContentControl _actions;
    private readonly ContentControl _content;
    private readonly Size _openSize;
    private double _zoom = 1;

    public Grid Root { get; }

    /// <param name="title">The window and page title, also its UI Automation name.</param>
    /// <param name="automationId">The root's AutomationId (tests).</param>
    /// <param name="openSize">Opening size in DIPs.</param>
    public ToolWindow(string title, string automationId, Size openSize, ElementTheme theme, KeyEventHandler modalKeys, Func<bool> escape)
    {
        Title = title;
        _openSize = openSize;
        Root = new Grid { RequestedTheme = theme };
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetAutomationId(Root, automationId);
        AutomationProperties.SetName(Root, title);

        _titleBar = new Grid { Height = Ui.Double("TitleBarHeight") };
        _windowName = new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(Ui.Double("Space16"), 0, 0, 0),
        };
        _titleBar.Children.Add(_windowName);
        Root.Children.Add(_titleBar);

        _header = new Border
        {
            Padding = (Thickness)Application.Current.Resources["InspectorHeaderPadding"],
            BorderThickness = (Thickness)Application.Current.Resources["BottomDividerThickness"],
        };
        var headerRow = new Grid { ColumnSpacing = Ui.Double("Space12") };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition());
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _title = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["TitleTextStyle"], VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetHeadingLevel(_title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        headerRow.Children.Add(_title);
        _actions = new ContentControl { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_actions, 1);
        headerRow.Children.Add(_actions);
        _header.Child = headerRow;
        Grid.SetRow(_header, 1);
        Root.Children.Add(_header);

        var columns = new Grid();
        // Design audit U23: both managers (credentials, host CAs) are tables, so the page fills the window; the 760 px
        // reading cap stays on Settings, which is a form.
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _content = new ContentControl
        {
            Padding = (Thickness)Application.Current.Resources["InspectorBodyPadding"],
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsTabStop = false,
        };
        columns.Children.Add(_content);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = columns };
        Grid.SetRow(scroll, 2);
        Root.Children.Add(scroll);

        // The dialog keys (Esc, Enter) as on the main window; then Esc closes the window when no dialog took it.
        Root.AddHandler(UIElement.KeyDownEvent, modalKeys, true);
        Root.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape || e.Handled) return;
            e.Handled = escape();
        };

        Content = Root;
        ApplyBrushes();
        Root.ActualThemeChanged += (_, _) => ApplyBrushes();
        Root.Loaded += (_, _) => ApplyBrushes();
        // No system title bar (owner, 2026-11-27): the app's own title row, as on the main and Settings windows.
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        SetTitleBar(_titleBar);
        ApplyCaptionTheme(theme);
        SizeChanged += (_, _) => MainWindow.ScaleToZoom(Root, Bounds, _zoom);
        MainWindow.SetWindowIcon(this);
    }

    /// <summary>Size the window and centre it over the main window (screen pixels, at the main window's scale).</summary>
    public void PlaceOver(RectInt32 main, double scale)
    {
        scale *= _zoom;
        var work = DisplayArea.GetFromRect(main, DisplayAreaFallback.Nearest).WorkArea;
        var w = Math.Min((int)(_openSize.Width * scale), work.Width);
        var h = Math.Min((int)(_openSize.Height * scale), work.Height);
        var x = Math.Clamp(main.X + (main.Width - w) / 2, work.X, work.X + work.Width - w);
        var y = Math.Clamp(main.Y + (main.Height - h) / 2, work.Y, work.Y + work.Height - h);
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        if (AppWindow.Presenter is OverlappedPresenter p) p.IsMinimizable = false;
    }

    public void SetZoom(double zoom)
    {
        _zoom = zoom;
        MainWindow.ScaleToZoom(Root, Bounds, zoom);
        // V13-OFFCENTRE: the caption buttons do not zoom, so the title row stays 48 px on screen.
        _titleBar.Height = MainWindow.CaptionBand(zoom);
    }

    public void Show(UIElement content, FrameworkElement? actions)
    {
        _content.Content = content;
        _actions.Content = actions;
    }

    public void SetTheme(ElementTheme theme)
    {
        Root.RequestedTheme = theme;
        ApplyCaptionTheme(theme);
    }

    public void HostModal(FrameworkElement modal)
    {
        Grid.SetRowSpan(modal, 3);
        Root.Children.Add(modal);
    }

    public void ReleaseModal(FrameworkElement modal)
    {
        Root.Children.Remove(modal);
        Grid.SetRowSpan(modal, 1);
    }

    private void ApplyBrushes()
    {
        Root.Background = Ui.Brush(Root, "LayerBackgroundBrush");
        _titleBar.Background = Ui.Brush(Root, "ShellBackgroundBrush");
        _header.BorderBrush = Ui.Brush(Root, "DividerBrush");
        _windowName.Foreground = Ui.Brush(Root, "TextSecondaryBrush");
    }

    /// <summary>Caption buttons in the theme's shell colours, as the main window's (MainWindow.ApplyTitleBarTheme).</summary>
    private void ApplyCaptionTheme(ElementTheme theme)
    {
        try
        {
            var dark = theme == ElementTheme.Dark
                || (theme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
            var bar = AppWindow.TitleBar;
            if (Ui.HighContrast) { bar.PreferredTheme = TitleBarTheme.UseDefaultAppMode; bar.ResetToDefault(); return; }
            var key = dark ? "Dark" : "Light";
            bar.PreferredTheme = dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
            if (!AppWindowTitleBar.IsCustomizationSupported()) return;
            var transparent = Microsoft.UI.Colors.Transparent;
            bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = transparent;
            bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = Ui.ThemeColor(key, "TitleBarForegroundColor");
            bar.ButtonInactiveForegroundColor = Ui.ThemeColor(key, "TitleBarInactiveForegroundColor");
            bar.ButtonHoverBackgroundColor = Ui.ThemeColor(key, "TitleBarButtonHoverColor");
            bar.ButtonPressedBackgroundColor = Ui.ThemeColor(key, "TitleBarButtonPressedColor");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            System.Diagnostics.Debug.WriteLine($"Gantry: {Title} caption colours not set: {e.Message}");
        }
    }
}
