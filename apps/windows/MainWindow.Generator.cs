using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Bastion.Shell;

// Password generator and "Send text with variables…" (C ABI 26). Generation and the strength estimate are the core's;
// substitution happens in the core, which knows only plain variables (name, host, port, user, folder, custom fields) and
// refuses secret ones such as $Password$, so a typed template can never paste a stored secret into a session.
public sealed partial class MainWindow
{
    private void PasswordGenerator_Click(object sender, RoutedEventArgs e) => _ = PasswordGeneratorAsync();

    private async Task PasswordGeneratorAsync()
    {
        // As on the Mac: the password on top, Length, the strength line, Regenerate and Copy, then Done. Copy keeps it open.
        var panel = new PasswordGeneratorPanel(p => SecretClipboard.Copy(p, SecretClipboard.ConfiguredLifetime(SettingsPath)));
        await ShowModal("Password Generator", panel.Body, primary: "Done", cancel: null, focus: panel.FirstField, wide: true);
    }

    private void SendWithVariables_Click(object sender, RoutedEventArgs e) => _ = SendWithVariablesAsync();

    private async Task SendWithVariablesAsync()
    {
        if (_active is not { ConnectionId: { } id, Panes: { } panes }) return;
        VariablesDto vars;
        try { vars = _library.Variables(id); }
        catch (BastionException ex) { await ShowModal("Could not read the variables", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); return; }
        var text = new TextBox
        {
            Header = "Text", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsSpellCheckEnabled = false, Height = 120,
            PlaceholderText = "ssh $Username$@$Host$", FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
        };
        var preview = Ui.Text("", "CaptionSecondaryTextStyle");
        preview.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetName(preview, "Preview");
        string? result = null;
        void Update()
        {
            try { result = _library.Substitute(id, text.Text); preview.Text = result.Length == 0 ? "" : "Sends: " + result; }
            catch (BastionException ex) { result = null; preview.Text = ex.Message; }
        }
        text.TextChanged += (_, _) => Update();
        var help = VariablesTable(vars.Plain.Select(v => (v.Name, v.Value)).ToList(), vars.Secret);
        var body = new StackPanel { Spacing = Ui.Double("Space12"), Children = { text, preview, new ScrollViewer { Content = help, MaxHeight = Ui.Double("DialogWidth") / 3 } } };
        if (!await ShowModal("Send Text with Variables", body, primary: "Send", cancel: "Cancel", focus: text, wide: true,
                validate: () => { Update(); return result is { Length: > 0 }; })) return;
        if (result is { Length: > 0 } send) await panes.Focused.PasteText(send);
    }

    /// <summary>
    /// Design audit U19: the variables as two columns, $Name$ (mono) and its value; secret ones are listed greyed out
    /// with "secret, not available"; then the $$ note.
    /// </summary>
    private static StackPanel VariablesTable(IReadOnlyList<(string Name, string Value)> plain, IReadOnlyList<string> secret)
    {
        var mono = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas");
        var grid = new Grid { ColumnSpacing = Ui.Double("Space12"), RowSpacing = Ui.Double("Space4") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Row(string name, string value, string style)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var n = Ui.Text($"${name}$", style);
            n.FontFamily = mono;
            n.IsTextSelectionEnabled = true;
            var v = Ui.Text(value, style);
            v.TextWrapping = TextWrapping.Wrap;
            v.IsTextSelectionEnabled = true;
            Grid.SetRow(n, row);
            Grid.SetRow(v, row);
            Grid.SetColumn(v, 1);
            grid.Children.Add(n);
            grid.Children.Add(v);
        }
        foreach (var (name, value) in plain) Row(name, value, "CaptionTextStyle");
        foreach (var name in secret) Row(name, "secret, not available", "CaptionTertiaryTextStyle");
        AutomationProperties.SetName(grid, "Variables");
        return new StackPanel { Spacing = Ui.Double("Space8"), Children = { grid, Ui.Text("$$ is a literal $.", "CaptionSecondaryTextStyle") } };
    }
}

/// <summary>The generated password (mono, on top), a Length slider with its value, the core's strength estimate,
/// Regenerate and Copy: the Mac's PasswordGeneratorSheet.</summary>
internal sealed class PasswordGeneratorPanel
{
    private readonly Slider _length = new()
    {
        Minimum = PasswordGenerator.MinLength, Maximum = PasswordGenerator.MaxLength, Value = PasswordGenerator.DefaultLength,
        StepFrequency = 1, SmallChange = 1, IsThumbToolTipEnabled = false, MinWidth = 220,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _lengthValue = Ui.Text("", "BodyTextBlockStyle");
    // V13 layout audit (d): the password is a selectable mono line on a quiet field surface with Copy inside it,
    // not a read-only TextBox. It wraps rather than scrolls so long passwords stay fully visible.
    private readonly TextBlock _result = new()
    {
        IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        FontFamily = Ui.Mono(), FontSize = Ui.Double("MonoFontSize"),
    };
    private readonly TextBlock _strength = Ui.Text("", "CaptionSecondaryTextStyle");
    private readonly Button _copy = new Button { Content = "Copy" }.Quiet("GlyphCopy", "Copy");
    private readonly Action<string> _onCopy;

    public StackPanel Body { get; }
    public Control FirstField => _length;
    public string Password => _result.Text;

    public PasswordGeneratorPanel(Action<string> onCopy)
    {
        _onCopy = onCopy;
        AutomationProperties.SetName(_length, "Length");
        AutomationProperties.SetName(_result, "Generated password");
        AutomationProperties.SetName(_strength, "Strength");
        AutomationProperties.SetName(_copy, "Copy");
        _lengthValue.MinWidth = 32;
        _lengthValue.TextAlignment = TextAlignment.Right;
        _lengthValue.VerticalAlignment = VerticalAlignment.Center;
        var again = new Button { Content = "Regenerate" };
        AutomationProperties.SetName(again, "Regenerate");
        again.Click += (_, _) => Generate();
        _copy.Click += (_, _) => Copy();
        _length.ValueChanged += (_, _) => Generate();
        var lengthLabel = Ui.Text("Length", "BodyTextBlockStyle");
        lengthLabel.VerticalAlignment = VerticalAlignment.Center;
        var lengthRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space12"), Children = { lengthLabel, _length, _lengthValue } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), Children = { again } };
        Body = new StackPanel { Spacing = Ui.Double("Space12"), Children = { OutputField(), lengthRow, _strength, buttons } };
        Generate();
    }

    /// <summary>The output line: password (star) and the Copy icon, on the quiet field fill with the small radius.</summary>
    private Border OutputField()
    {
        var grid = new Grid { ColumnSpacing = Ui.Double("Space8") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _copy.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_copy, 1);
        grid.Children.Add(_result);
        grid.Children.Add(_copy);
        var field = new Border
        {
            Child = grid, CornerRadius = Ui.Radius("RadiusSmall"),
            Padding = new Thickness(Ui.Double("Space12"), Ui.Double("Space4"), Ui.Double("Space4"), Ui.Double("Space4")),
        };
        void Paint() => field.Background = Ui.Brush(field, "QuietFillBrush");
        field.Loaded += (_, _) => Paint();
        field.ActualThemeChanged += (_, _) => Paint();
        AutomationProperties.SetName(field, "Password output");
        return field;
    }

    private void Generate()
    {
        var length = (int)Math.Round(_length.Value);
        _lengthValue.Text = length.ToString(System.Globalization.CultureInfo.CurrentCulture);
        ToolTipService.SetToolTip(_copy, "Copy");
        try
        {
            _result.Text = PasswordGenerator.Generate(length);
            _strength.Text = StrengthText(_result.Text);
        }
        catch (BastionException ex) { _result.Text = ""; _strength.Text = ex.Message; }
        _copy.IsEnabled = _result.Text.Length > 0;
    }

    private void Copy()
    {
        if (_result.Text.Length == 0) return;
        _onCopy(_result.Text);
        ToolTipService.SetToolTip(_copy, "Copied");
    }

    /// <summary>"Very strong: about 140 bits", the Mac's wording and thresholds.</summary>
    internal static string StrengthText(string password)
    {
        var bits = PasswordGenerator.StrengthBits(password);
        return $"{PasswordGenerator.StrengthLabel(bits)}: about {bits:0} bits";
    }
}
