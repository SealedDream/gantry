using Bastion.Shell.Interop;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

/// <summary>
/// Settings › Terminal › Edit themes, laid out as the Mac's Terminal Themes sheet (audit row 59): the themes on the left
/// (Bundled, then Custom, each with a palette strip), the selected one on the right with Duplicate and Use as Default,
/// its source line, a terminal preview (prompt, listing, error and warning, the named colours and the 16-colour strip)
/// and the core's text contrast. A custom theme also shows its 18 colours to edit, Save and Delete. Bundled themes are
/// read-only; every rule (bad colour, duplicate name, contrast) comes from the core store.
/// </summary>
internal sealed class ThemeEditorForm
{
    private static readonly string[] AnsiNames =
        ["Black", "Red", "Green", "Yellow", "Blue", "Magenta", "Cyan", "White",
         "Bright black", "Bright red", "Bright green", "Bright yellow", "Bright blue", "Bright magenta", "Bright cyan", "Bright white"];
    private const int Red = 1, Green = 2, Yellow = 3, Blue = 4, Magenta = 5, Cyan = 6, White = 7, BrightBlack = 8, BrightMagenta = 13, BrightCyan = 14;
    private const double ListWidth = 240;
    private const double ChipSize = 18;
    private const double MinContrast = 4.5;
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    private readonly Action _changed;
    private readonly Action<string> _useAsDefault;
    private readonly ListView _picker = new() { SelectionMode = ListViewSelectionMode.Single, Width = ListWidth };
    private readonly TextBlock _title = Ui.Text("", "BodyStrongTextStyle");
    private readonly TextBlock _source = Ui.Text("", "CaptionSecondaryTextStyle");
    private readonly TextBox _name = new() { Header = "Name" };
    private readonly List<TextBox> _hex = [];
    private readonly List<Border> _swatches = [];
    private readonly Grid _colors = new() { ColumnSpacing = 12, RowSpacing = 4 };
    private readonly Border _preview = new() { Padding = new Thickness(16), CornerRadius = new CornerRadius(6) };
    private readonly StackPanel _previewLines = new() { Spacing = 2 };
    private readonly TextBlock _contrast = Ui.Text("", "CaptionSecondaryTextStyle");
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _duplicate = new() { Content = "Duplicate" };
    private readonly Button _useDefault = new() { Content = "Use as Default" };
    private readonly Button _save = new() { Content = "Save" };
    private readonly Button _delete = new() { Content = "Delete" };
    private readonly List<TermThemeDto?> _rows = []; // one per list item; null for a section heading
    private List<TermThemeDto> _themes = [];
    private TermThemeDto? _selected;
    private bool _loading;

    public Grid Body { get; } = new() { ColumnSpacing = 16, MinHeight = 480 };
    public Control Field => _picker;

    public ThemeEditorForm(Action changed, Action<string> useAsDefault, string? select = null)
    {
        _changed = changed;
        _useAsDefault = useAsDefault;
        AutomationProperties.SetName(_picker, "Themes");
        AutomationProperties.SetAutomationId(_picker, "theme-picker");
        AutomationProperties.SetAutomationId(_name, "theme-name");
        AutomationProperties.SetAutomationId(_duplicate, "theme-duplicate");
        AutomationProperties.SetAutomationId(_useDefault, "theme-use-default");
        AutomationProperties.SetAutomationId(_save, "theme-save");
        AutomationProperties.SetAutomationId(_delete, "theme-delete");
        AutomationProperties.SetAutomationId(_status, "theme-status");
        AutomationProperties.SetAutomationId(_contrast, "theme-contrast");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Assertive);
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level2);

        Body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Body.Children.Add(_picker);

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _duplicate, _useDefault } };
        Grid.SetColumn(buttons, 1);
        header.Children.Add(_title);
        header.Children.Add(buttons);

        BuildColorGrid();
        _preview.Child = _previewLines;
        var right = new StackPanel { Spacing = 12 };
        right.Children.Add(header);
        right.Children.Add(_source);
        right.Children.Add(_preview);
        right.Children.Add(_contrast);
        right.Children.Add(_name);
        right.Children.Add(_colors);
        right.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _save, _delete } });
        right.Children.Add(_status);
        var scroll = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1);
        Body.Children.Add(scroll);

        _picker.SelectionChanged += (_, _) => { if (!_loading) LoadSelected(); };
        _duplicate.Click += (_, _) => Run(Duplicate);
        _useDefault.Click += (_, _) => Run(UseAsDefault);
        _save.Click += (_, _) => Run(Save);
        _delete.Click += (_, _) => Run(Delete);
        Reload(select);
    }

    /// <summary>Snapshot runs only: press a button or type a colour the way a user would.</summary>
    internal void ClickForSnapshot(string which) => Run(which switch
    {
        "duplicate" => Duplicate, "save" => Save, "delete" => Delete, "default" => UseAsDefault, _ => throw new ArgumentException(which),
    });
    internal void SetColorForSnapshot(int index, string hex) => _hex[index].Text = hex;
    internal string StatusForSnapshot => _status.Text;
    internal string SelectedNameForSnapshot => Selected.Name;

    private TermThemeDto Selected => _selected ?? _themes[0];

    private void BuildColorGrid()
    {
        _colors.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _colors.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _colors.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        for (var i = 0; i < 18; i++)
        {
            _colors.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = i == 0 ? "Foreground" : i == 1 ? "Background" : AnsiNames[i - 2];
            var swatch = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Colors.Gray) };
            var box = new TextBox { MaxLength = 7, PlaceholderText = "#rrggbb", Width = 120 };
            AutomationProperties.SetName(box, label + " colour");
            AutomationProperties.SetAutomationId(box, "theme-color-" + i);
            box.TextChanged += (_, _) => { if (!_loading) Refresh(); };
            var text = Ui.Text(label, "BodyTextStyle");
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(swatch, i); Grid.SetColumn(swatch, 0);
            Grid.SetRow(text, i); Grid.SetColumn(text, 1);
            Grid.SetRow(box, i); Grid.SetColumn(box, 2);
            _colors.Children.Add(swatch); _colors.Children.Add(text); _colors.Children.Add(box);
            _swatches.Add(swatch); _hex.Add(box);
        }
    }

    private void Reload(string? select)
    {
        _loading = true;
        try
        {
            _themes = TermThemes.List();
            _picker.Items.Clear();
            _rows.Clear();
            AddSection("Bundled", _themes.Where(t => t.Bundled));
            AddSection("Custom", _themes.Where(t => !t.Bundled));
            var pick = _themes.FirstOrDefault(t => t.Id == select) ?? _themes.FirstOrDefault();
            _selected = pick;
            _picker.SelectedIndex = pick is null ? -1 : _rows.IndexOf(pick);
        }
        finally { _loading = false; }
        LoadSelected();
    }

    private void AddSection(string heading, IEnumerable<TermThemeDto> themes)
    {
        var list = themes.ToList();
        if (list.Count == 0) return;
        var head = new ListViewItem { Content = Ui.Text(heading, "CaptionSecondaryTextStyle"), IsEnabled = false, IsTabStop = false };
        AutomationProperties.SetHeadingLevel(head, AutomationHeadingLevel.Level3);
        _picker.Items.Add(head);
        _rows.Add(null);
        foreach (var t in list)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(PaletteChip(t));
            row.Children.Add(new TextBlock { Text = t.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var item = new ListViewItem { Content = row };
            AutomationProperties.SetName(item, t.Bundled ? t.Name : t.Name + " (custom)");
            _picker.Items.Add(item);
            _rows.Add(t);
        }
    }

    /// <summary>The list's palette strip: four bars (red, green, yellow, blue) on the theme's background.</summary>
    private static Border PaletteChip(TermThemeDto t)
    {
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in new[] { Red, Green, Yellow, Blue }) bars.Children.Add(new Border { Width = 4, Height = 10, Background = Brush(Ansi(t, i)) });
        return new Border
        {
            Width = 28, Height = ChipSize, CornerRadius = new CornerRadius(3), Background = Brush(t.Background),
            BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Colors.Gray), Child = bars,
        };
    }

    private void LoadSelected()
    {
        if (_picker.SelectedIndex >= 0 && _picker.SelectedIndex < _rows.Count && _rows[_picker.SelectedIndex] is { } picked) _selected = picked;
        if (_themes.Count == 0) return;
        var t = Selected;
        _loading = true;
        _title.Text = t.Name;
        _source.Text = string.Join(" · ", new[] { t.Source, t.License }.Where(s => !string.IsNullOrWhiteSpace(s)))
            + (t.Bundled ? (t.Source is null && t.License is null ? "" : ". ") + "Duplicate it to change colours." : "");
        _name.Text = t.Name;
        _hex[0].Text = t.Foreground;
        _hex[1].Text = t.Background;
        for (var i = 0; i < 16; i++) _hex[i + 2].Text = i < t.Ansi.Count ? t.Ansi[i] : "";
        _loading = false;
        var visible = t.Bundled ? Visibility.Collapsed : Visibility.Visible;
        _name.Visibility = _colors.Visibility = _save.Visibility = _delete.Visibility = visible;
        Refresh();
        Say("");
    }

    /// <summary>The preview and contrast follow the colours as typed (custom) or stored (bundled).</summary>
    private void Refresh()
    {
        for (var i = 0; i < _hex.Count; i++) _swatches[i].Background = TryColor(_hex[i].Text) is { } c ? new SolidColorBrush(c) : null;
        var fg = TryColor(_hex[0].Text);
        var bg = TryColor(_hex[1].Text);
        _preview.Background = bg is { } b ? new SolidColorBrush(b) : null;
        _previewLines.Children.Clear();
        _previewLines.Children.Add(Line(("ops@web-01", Green), (":", -1), ("~/deploy", Blue), ("$ ls -l", -1)));
        _previewLines.Children.Add(Line(("drwxr-xr-x  ", -1), ("releases/", Blue), ("  ", -1), ("run.sh", Green)));
        _previewLines.Children.Add(Line(("error:", Red), (" disk 91% full  ", -1), ("warning:", Yellow), (" restart pending", -1)));
        _previewLines.Children.Add(Line(("magenta ", Magenta), ("cyan ", Cyan), ("white ", White), ("grey ", BrightBlack), ("bright magenta ", BrightMagenta), ("bright cyan", BrightCyan)));
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        for (var i = 2; i < 18; i++) strip.Children.Add(new Border { Width = ChipSize, Height = ChipSize, Background = TryColor(_hex[i].Text) is { } c ? new SolidColorBrush(c) : null });
        AutomationProperties.SetName(strip, "16 colours");
        _previewLines.Children.Add(strip);
        if (fg is { } f && bg is { } k)
        {
            var ratio = ContrastRatio(f, k);
            _contrast.Text = ratio >= MinContrast ? $"✓ Text contrast {ratio:0.0}:1" : $"⚠ Text contrast {ratio:0.0}:1, below {MinContrast}:1";
        }
        else _contrast.Text = "";

        TextBlock Line(params (string Text, int Ansi)[] runs)
        {
            // Wrapped (V13-B6 tester): as a page of the Settings window the preview is narrower than the old wide dialog,
            // and the longer lines ran past its right edge. A terminal wraps too, so this reads as one.
            var block = new TextBlock { FontFamily = Mono, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetAutomationId(block, "theme-preview-line"); // layout-fit measures these
            foreach (var (text, ansi) in runs)
            {
                var color = ansi < 0 ? fg : TryColor(_hex[ansi + 2].Text);
                block.Inlines.Add(new Run { Text = text, Foreground = color is { } c ? new SolidColorBrush(c) : null });
            }
            return block;
        }
    }

    private void Duplicate()
    {
        var copy = TermThemes.Duplicate(Selected.Id);
        _changed();
        Reload(copy.Id);
        Say("Duplicated as " + copy.Name + ".");
    }

    /// <summary>Settings › Terminal › Colour theme becomes this theme, as the Mac's Use as Default.</summary>
    private void UseAsDefault()
    {
        _useAsDefault(Selected.Id);
        Say(Selected.Name + " is the default theme.");
    }

    private void Delete()
    {
        var name = Selected.Name;
        TermThemes.Remove(Selected.Id);
        _changed();
        Reload(null);
        Say("Deleted " + name + ".");
    }

    private void Save()
    {
        var t = Selected;
        var edited = t with { Name = _name.Text.Trim(), Foreground = _hex[0].Text.Trim(), Background = _hex[1].Text.Trim(), Ansi = _hex.Skip(2).Select(b => b.Text.Trim()).ToList() };
        var warning = TermThemes.Put(edited);
        _changed();
        Reload(t.Id);
        Say(warning is null ? "Saved." : "Saved. " + warning);
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (BastionException ex) { Say(ex.Message); }
    }

    private void Say(string text)
    {
        _status.Text = text;
        AutomationProperties.SetName(_status, text);
    }

    private static string Ansi(TermThemeDto t, int i) => i < t.Ansi.Count ? t.Ansi[i] : "";

    private static SolidColorBrush? Brush(string hex) => TryColor(hex) is { } c ? new SolidColorBrush(c) : null;

    /// <summary>WCAG relative-luminance contrast, as the core's contrast check.</summary>
    private static double ContrastRatio(Windows.UI.Color a, Windows.UI.Color b)
    {
        static double Channel(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        static double Luminance(Windows.UI.Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (l1, l2) = (Luminance(a), Luminance(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static Windows.UI.Color? TryColor(string text)
    {
        var s = text.Trim();
        if (s.Length != 7 || s[0] != '#' || !int.TryParse(s.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var v)) return null;
        return Windows.UI.Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }
}
