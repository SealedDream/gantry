using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.System;

namespace Bastion.Shell;

/// <summary>
/// Preview (owner, Mac look): Settings in a window of its own with a category sidebar, as the macOS Settings window
/// (apps/macos/Sources/Bastion/SettingsView.swift). One at a time: <see cref="MainWindow.OpenSettings"/> reuses it.
/// The main window builds the sidebar and the page (MainWindow.Settings.cs); this window only frames them. Dialogs
/// opened from a setting (themes, SSH config sources, type defaults) show over this window, as the Mac's sheets do.
/// </summary>
internal sealed partial class SettingsWindow : Window, IModalWindow
{
    /// <summary>Opening size in DIPs: above the Mac window's minimum (680 x 420), with room for a page. The height shows
    /// every category (15 rows of 40, the search box and the title bar; audit U44: at 640 the last one was cut off with
    /// no visible scroll bar). It is clamped to the work area; a shorter window scrolls the list.</summary>
    private const double OpenWidth = 900;
    private const double OpenHeight = 740;
    /// <summary>Sidebar width (DIPs): the Mac sidebar's ideal width plus room for the search box.</summary>
    private const double SidebarWidth = 220;
    /// <summary>A readable page width (DIPs), the same cap the main-window page had.</summary>
    private const double PageMaxWidth = 760;

    private readonly ContentControl _sidebar;
    private readonly TextBlock _title;
    private readonly ContentControl _content;

    public Grid Root { get; }

    /// <summary>appearance.zoom as a factor (1 = 100%): Settings follows the main window's zoom (WIN-EVEN-01).</summary>
    private double _zoom = 1;

    public SettingsWindow(ElementTheme theme, KeyEventHandler modalKeys, Func<bool> escape)
    {
        Title = "Gantry Settings"; // the name the settings UI tests look for (SettingsWin)
        Root = new Grid { RequestedTheme = theme };
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidebarWidth) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetAutomationId(Root, "SettingsWindow");
        AutomationProperties.SetName(Root, "Settings");

        _sidebar = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, IsTabStop = false };
        Grid.SetRow(_sidebar, 1);
        Root.Children.Add(_sidebar);
        _titleBar = BuildTitleBar();
        Root.Children.Add(_titleBar);

        var page = _page = new Grid { BorderThickness = new Thickness(1, 0, 0, 0) };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(page, 1);
        Grid.SetRow(page, 1);

        var header = _header = new Border
        {
            Padding = (Thickness)Application.Current.Resources["InspectorHeaderPadding"],
            BorderThickness = (Thickness)Application.Current.Resources["BottomDividerThickness"],
        };
        // Audit row 31: the page name is a heading over the divider, not a large title in the content. V13 type audit:
        // the same Title style as every other page title (16 SemiBold), at full ink so it outranks the rows below it.
        _title = new TextBlock { Style = (Style)Application.Current.Resources["TitleTextStyle"], VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(_title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        AutomationProperties.SetAutomationId(_title, "SettingsTitle");
        header.Child = _title;
        page.Children.Add(header);

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = PageMaxWidth });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _content = new ContentControl
        {
            Padding = (Thickness)Application.Current.Resources["PagePadding"],
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsTabStop = false,
        };
        columns.Children.Add(_content);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = columns };
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);
        Root.Children.Add(page);

        // The dialog keys (Esc, Enter) as on the main window; then Esc closes the window when no dialog took it.
        Root.AddHandler(UIElement.KeyDownEvent, modalKeys, true);
        Root.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape || e.Handled) return;
            e.Handled = escape();
        };

        Content = Root;
        // Brushes are read for the resolved theme; a theme change (or Use system theme) re-reads them, so no surface
        // keeps the other theme's colour (mac-windows-diff row 2).
        ApplyBrushes();
        Root.ActualThemeChanged += (_, _) => ApplyBrushes();
        // Windows 10 drops caption colours set before the first load (MainWindow.ApplyTitleBarTheme), so set them again.
        Root.Loaded += (_, _) => { ApplyBrushes(); ApplyCaptionTheme(Root.RequestedTheme); };
        // No system title bar (owner, 2026-11-27): the app's own title row, as on the main window (MainWindow.TitleBar.cs).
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
        scale *= _zoom; // the page keeps its logical size at any zoom
        // Never larger than the work area of the main window's screen (at 150% the open size ran past a 1024 px screen).
        var work = DisplayArea.GetFromRect(main, DisplayAreaFallback.Nearest).WorkArea;
        var w = Math.Min((int)(OpenWidth * scale), work.Width);
        var h = Math.Min((int)(OpenHeight * scale), work.Height);
        var x = Math.Clamp(main.X + (main.Width - w) / 2, work.X, work.X + work.Width - w);
        var y = Math.Clamp(main.Y + (main.Height - h) / 2, work.Y, work.Y + work.Height - h);
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        if (AppWindow.Presenter is OverlappedPresenter p) p.IsMinimizable = false;
    }

    /// <summary>Apply appearance.zoom (factor, 1 = 100%) to the whole Settings window.</summary>
    public void SetZoom(double zoom)
    {
        _zoom = zoom;
        MainWindow.ScaleToZoom(Root, Bounds, zoom);
        // V13-OFFCENTRE: the caption buttons do not zoom, so the title row stays 48 px on screen.
        _titleBar.Height = MainWindow.CaptionBand(zoom);
    }

    public void Show(UIElement sidebar, string title, UIElement content)
    {
        _sidebar.Content = sidebar;
        _title.Text = title;
        _content.Content = content;
    }

    /// <summary>The page heading alone (a search changes it without swapping the sidebar).</summary>
    public void SetTitle(string title) => _title.Text = title;

    /// <summary>The page heading shown now, and the sidebar, kept when a subpage replaces the page (Edit themes).</summary>
    public string PageTitle => _title.Text;
    public UIElement? Sidebar => _sidebar.Content as UIElement;

    public ContentControl PageContent => _content;

    public void SetTheme(ElementTheme theme)
    {
        Root.RequestedTheme = theme;
        ApplyCaptionTheme(theme);
    }

    private readonly Grid _titleBar;
    private readonly Grid _page;
    private readonly Border _header;
    private TextBlock? _windowName;

    private void ApplyBrushes()
    {
        Root.Background = Ui.Brush(Root, "ShellBackgroundBrush");
        _titleBar.Background = Root.Background;
        _page.Background = Ui.Brush(Root, "LayerBackgroundBrush");
        _page.BorderBrush = _header.BorderBrush = Ui.Brush(Root, "DividerBrush");
        if (_windowName is not null) _windowName.Foreground = Ui.Brush(Root, "TextSecondaryBrush");
    }

    /// <summary>The draggable title row: the window name at the left, the caption buttons' room kept at the right.</summary>
    private Grid BuildTitleBar()
    {
        var bar = new Grid { Height = Ui.Double("TitleBarHeight") };
        Grid.SetColumnSpan(bar, 2);
        var name = _windowName = new TextBlock
        {
            Text = "Settings",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(Ui.Double("Space16"), 0, 0, 0),
        };
        AutomationProperties.SetAutomationId(name, "SettingsWindowTitle");
        bar.Children.Add(name);
        return bar;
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
            System.Diagnostics.Debug.WriteLine($"Gantry: settings caption colours not set: {e.Message}");
        }
    }

    /// <summary>Put the main window's dialog surface over this window while a dialog opened from Settings is up.</summary>
    public void HostModal(FrameworkElement modal)
    {
        Grid.SetColumnSpan(modal, 2);
        Grid.SetRowSpan(modal, 2);
        Root.Children.Add(modal);
    }

    public void ReleaseModal(FrameworkElement modal)
    {
        Root.Children.Remove(modal);
        Grid.SetColumnSpan(modal, 1);
        Grid.SetRowSpan(modal, 1);
    }
}
