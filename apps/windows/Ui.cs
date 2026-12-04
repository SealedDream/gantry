using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

/// <summary>
/// Access to the design tokens (Themes/*.xaml) from code. Code-built UI (tabs, inspector rows, dialog forms) uses
/// these instead of literals, like the XAML does.
/// </summary>
internal static class Ui
{
    private static readonly Windows.UI.ViewManagement.AccessibilitySettings Accessibility = new();

    private static object Res(string key) => Application.Current.Resources[key];

    public static double Double(string key) => (double)Res(key);
    public static string String(string key) => (string)Res(key);
    public static Thickness Thickness(string key) => (Thickness)Res(key);
    public static CornerRadius Radius(string key) => (CornerRadius)Res(key);
    public static GridLength Length(string key) => (GridLength)Res(key);
    /// <summary>V13 visual audit V7: a sortable column header's content: TableHeaderTextStyle and, when sorted, the one glyph pair.</summary>
    public static StackPanel SortHeader(string title, bool sorted, bool descending, out TextBlock text)
    {
        text = Text(title, sorted ? "TableHeaderSortedTextStyle" : "TableHeaderTextStyle");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Double("Space4"), Children = { text } };
        if (sorted)
            row.Children.Add(new FontIcon
            {
                Glyph = (string)Res(descending ? "GlyphSortDescending" : "GlyphSortAscending"),
                FontFamily = (FontFamily)Res("SymbolFontFamily"), FontSize = Double("SortGlyphSize"),
                VerticalAlignment = VerticalAlignment.Center,
            });
        return row;
    }

    /// <summary>The heading button's accessible name, with the sort state on the sorted column.</summary>
    public static string SortName(string title, bool sorted, bool descending) =>
        sorted ? $"Sort by {title}, sorted {(descending ? "descending" : "ascending")}" : "Sort by " + title;

    /// <summary>V13 visual audit V6: a table-like list's row container: stock row at TableRowHeight, content stretched.</summary>
    public static Style TableRowStyle()
    {
        var style = new Style(typeof(Microsoft.UI.Xaml.Controls.ListViewItem)) { BasedOn = (Style)Res("DefaultListViewItemStyle") };
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, Double("TableRowHeight")));
        style.Setters.Add(new Setter(Microsoft.UI.Xaml.Controls.Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        return style;
    }

    /// <summary>The MonoFontFamily token (command lines, run output, addresses).</summary>
    public static Microsoft.UI.Xaml.Media.FontFamily Mono() => (Microsoft.UI.Xaml.Media.FontFamily)Res("MonoFontFamily");
    public static Style Style(string key) => (Style)Res(key);

    /// <summary>
    /// Whether a high-contrast theme is on. Read once and then kept current by the settings' change event: each live read
    /// is a WinRT call (3-4 ms per UI stall while library rows are built, WIN-SPEED-ROOTCAUSE), and every row icon asks.
    /// </summary>
    public static bool HighContrast => _highContrast ??= WatchHighContrast();

    private static bool? _highContrast;

    private static bool WatchHighContrast()
    {
        try
        {
            Accessibility.HighContrastChanged += (s, _) => { try { _highContrast = s.HighContrast; } catch { _highContrast = false; } };
            return Accessibility.HighContrast;
        }
        catch { return false; }
    }

    /// <summary>
    /// A colour token for the theme <paramref name="scope"/> is actually drawn in. Application.Current.Resources
    /// would answer for the app's theme instead, which is wrong for an element with its own RequestedTheme (the
    /// snapshot renderer switches the root between Light and Dark), so this reads the theme dictionaries directly.
    /// </summary>
    public static Brush Brush(FrameworkElement scope, string key)
    {
        var theme = HighContrast ? "HighContrast" : EffectiveTheme(scope) == ElementTheme.Light ? "Light" : "Dark";
        foreach (var dictionary in Application.Current.Resources.MergedDictionaries)
        {
            if (dictionary.ThemeDictionaries.TryGetValue(theme, out var themed)
                && themed is ResourceDictionary rd && rd.TryGetValue(key, out var value) && value is Brush brush)
                return brush;
        }
        return (Brush)Res(key);
    }

    /// <summary>
    /// Light or dark as <paramref name="scope"/> will be drawn. Before an element is loaded its ActualTheme is not
    /// resolved (V13-STARTUP-FLASH: the first tree took the wrong theme's icon tints, then flipped on Loaded), so this
    /// takes the nearest explicit RequestedTheme up the parent chain, else the app theme (the system setting).
    /// </summary>
    public static ElementTheme EffectiveTheme(FrameworkElement scope)
    {
        if (scope.IsLoaded) return scope.ActualTheme == ElementTheme.Dark ? ElementTheme.Dark : ElementTheme.Light;
        for (var e = scope; e is not null; e = e.Parent as FrameworkElement)
            if (e.RequestedTheme != ElementTheme.Default) return e.RequestedTheme;
        return Application.Current.RequestedTheme == ApplicationTheme.Dark ? ElementTheme.Dark : ElementTheme.Light;
    }

    /// <summary>A Color or SolidColorBrush token from one theme dictionary ("Light", "Dark"), or null if absent.</summary>
    public static Windows.UI.Color? ThemeColor(string theme, string key)
    {
        foreach (var dictionary in Application.Current.Resources.MergedDictionaries)
        {
            if (!dictionary.ThemeDictionaries.TryGetValue(theme, out var themed) || themed is not ResourceDictionary rd || !rd.TryGetValue(key, out var value)) continue;
            if (value is Windows.UI.Color color) return color;
            if (value is SolidColorBrush brush) return brush.Color;
        }
        return null;
    }

    /// <summary>Make a text box a quiet field (Themes/QuietField.xaml): soft fill, no border at rest, stock focus look.</summary>
    public static TextBox QuietField(TextBox box)
    {
        box.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("ms-appx:///Themes/QuietField.xaml") });
        return box;
    }

    /// <summary>Make a toggle look like the subtle icon buttons beside it (Themes/SubtleToggle.xaml): no fill at rest,
    /// a soft fill and an accent glyph when checked.</summary>
    public static ToggleButton SubtleToggle(ToggleButton toggle)
    {
        toggle.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("ms-appx:///Themes/SubtleToggle.xaml") });
        // The same box as SubtleButtonStyle (WIN-EVEN-01). The stock ToggleButton padding made it 30 px tall beside
        // 32-px icon buttons: centred in their row it sat 1 px off, which shows as 1 px OFF-CENTRE at 90% (V13-OFFCENTRE).
        toggle.MinHeight = Double("ControlHeight");
        toggle.MinWidth = Double("ControlHeight");
        toggle.Padding = Thickness("IconButtonPadding");
        toggle.VerticalAlignment = VerticalAlignment.Center;
        return toggle;
    }

    /// <summary>A symbol-font icon (Segoe Fluent Icons, falling back to Segoe MDL2 Assets on Windows 10).</summary>
    /// A glyph above U+FFFF (Material, e.g. GlyphSparkle U+F0674) takes the bundled Nerd Font directly: the Segoe list does
    /// not fall back to it there and drew a missing-glyph box (V13, Add Examples).
    public static FontIcon Icon(string glyphKey, string sizeKey = "IconSize")
    {
        var glyph = (string)Res(glyphKey);
        return new FontIcon { Glyph = glyph, FontFamily = FluentIcons.FamilyFor(glyph), FontSize = FluentIcons.SizeFor(glyph, Double(sizeKey)) };
    }

    /// <summary>Turn a text button into a quiet icon button with a tooltip (button restyle). The text becomes its automation name
    /// unless one is already set, so tests and screen readers still find it.</summary>
    public static Button Quiet(this Button b, string glyph, string tip)
    {
        if (b.Content is string text && string.IsNullOrEmpty(AutomationProperties.GetName(b))) AutomationProperties.SetName(b, text);
        b.Content = Icon(glyph);
        b.Style = Style("SubtleButtonStyle");
        ToolTipService.SetToolTip(b, tip);
        return b;
    }

    /// <summary>A text block in one of the type-ramp styles (Themes/Tokens.xaml).</summary>
    public static TextBlock Text(string text, string styleKey) => new() { Text = text, Style = Style(styleKey) };

    /// <summary>Icon followed by a label, the content of toolbar-style buttons.</summary>
    public static StackPanel IconLabel(IconElement icon, string label) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = Double("Space8"),
        Children = { icon, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } },
    };
}
