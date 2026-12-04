using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

/// <summary>What the property editor edits: one connection, a folder's Default Settings, or a type's.</summary>
internal abstract record EditorTarget
{
    public sealed record Connection(string Id, string Name, string Protocol, string? OwnIcon = null) : EditorTarget;
    public sealed record Folder(string Id, string Name) : EditorTarget;
    public sealed record Type(string Protocol, string Label) : EditorTarget;
}

/// <summary>
/// Schema-driven property editor, the Windows counterpart of apps/macos PropertyEditor.swift. The fields come from the
/// core, so only settings the core honours appear. Each field shows its own value; when it is empty the placeholder
/// shows the value that applies instead and the caption says where it comes from (folder, type default, built-in).
/// For defaults the caption lists the connections a value would reach. Save applies every change through the core,
/// which validates it; on the first refusal the earlier changes are rolled back and the message shows under the field.
/// </summary>
internal sealed partial class PropertyEditorForm
{
    private readonly LibraryClient _library;
    private readonly EditorTarget _target;
    private readonly List<Field> _fields = new();
    private readonly TextBox _search;
    /// <summary>Icon and custom properties (connections only).</summary>
    private readonly ItemExtrasPage? _extras;
    private readonly PluginEntryPage? _plugin;

    /// <summary>
    /// One editor row: a text box, or for <c>choice</c> a combo box and for <c>toggle</c> a switch (core kinds). <c>Row</c> is
    /// what the tabs and Find show or hide; <c>Overridden</c> is the blue dot (Reset), shown while the row has its own value.
    /// </summary>
    private sealed record Field(PropertyDefDto Def, Control Control, Func<string?> Read, FieldMessage Error, string? Own,
        FrameworkElement Row, FrameworkElement Overridden, InheritFlag Inherit);

    /// <summary>Set by Reset on a combo box or switch (which cannot show "empty"); cleared when the user changes the control again.</summary>
    private sealed class InheritFlag { public bool On; }

    public FrameworkElement Body { get; }
    public Control? FirstField => _search;

    /// <summary>Saves without closing; the caller puts it in the dialog's command row, left of Cancel and Save.</summary>
    public Button ApplyButton { get; }

    /// <summary>Called after Apply saved the changes without closing, so the caller can save the library and refresh the tree.</summary>
    public Action? Applied { get; init; }

    /// <summary>W8 (Mac points 5, 16): a connection's Credentials page also takes the password. Called on Save/Apply with
    /// the user name and the typed password; it saves the password to the vault and assigns it, so connecting asks nothing.</summary>
    public Action<string, string>? SavePassword { get; init; }

    private PasswordBox? _password;
    private Func<string?>? _readUser;

    /// <param name="plugin">PVE-TLS: the installed type and data folder when the target is a plugin entry.</param>
    /// <param name="typeLabel">The type's name in the header for a plugin entry ("Proxmox VE"); else the protocol.</param>
    /// <param name="location">The folder path shown in the header ("Production / Web"), or null at the root.</param>
    public PropertyEditorForm(LibraryClient library, EditorTarget target, IReadOnlyList<CredentialDto>? credentials = null,
        (PluginTypeDto Type, string DataDir)? plugin = null, Action? pluginRuleChanged = null,
        Func<string, int, Func<ProbeStepDto>?>? pluginLoginTest = null, string? location = null, string? typeLabel = null)
    {
        _library = library;
        _credentials = credentials ?? [];
        _target = target;
        var (defs, values) = target switch
        {
            EditorTarget.Connection c => (LibraryClient.PropertySchema(c.Protocol, false), library.PropertyValues(c.Id)),
            EditorTarget.Folder f => (LibraryClient.PropertySchema(null, true), library.PropertyValues(f.Id)),
            EditorTarget.Type t => (LibraryClient.PropertySchema(t.Protocol, true), library.TypeDefaultValues(t.Protocol)),
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
        var byKey = values.ToDictionary(v => v.Key);

        _search = Ui.QuietField(new TextBox { PlaceholderText = "Find a setting (Ctrl+F)" });
        AutomationProperties.SetName(_search, "Search settings");
        _search.TextChanged += (_, _) => Filter();

        foreach (var group in defs.GroupBy(PageOf))
        {
            var section = AddSection(group.Key);
            foreach (var def in group)
            {
                byKey.TryGetValue(def.Key, out var v);
                var error = new FieldMessage();
                var inherit = new InheritFlag { On = v?.Own is null && def.Kind is "choice" or "toggle" };
                var (control, read) = def.Kind switch
                {
                    "choice" => ChoiceField(def, v, error, inherit),
                    "toggle" => ToggleField(def, v, error, inherit),
                    "gateway" => GatewayField(def, v, error),
                    "credential" => CredentialField(def, v, error),
                    "terminaltheme" => ThemeField(def, v, error),
                    "tags" => TagsField(def, v, error),
                    _ => TextField(def, v, error),
                };
                AutomationProperties.SetName(control, def.Label);
                AutomationProperties.SetHelpText(control, def.Help);
                var dot = ResetDot(def, control, inherit, v);
                dot.Visibility = v?.Own is null ? Visibility.Collapsed : Visibility.Visible;
                var below = new List<FrameworkElement>();
                if (def.Key == AlgorithmsKey && control is TextBox algorithms) below.Add(AlgorithmsPreview(algorithms, v));
                below.Add(error.Element);
                FrameworkElement row = FieldRow(def.Label, SourceText(v), Caption(def, v), control, below, dot);
                if (def.Key == "username" && target is EditorTarget.Connection)
                {
                    // Its own row under the user name, kept together with it by tabs and Find, so nothing typed is lost
                    // when switching tabs (a hidden row keeps its value).
                    _password = new PasswordBox { PlaceholderText = "Unchanged" };
                    AutomationProperties.SetName(_password, "Password");
                    AutomationProperties.SetHelpText(_password, "Saved encrypted in this library and used when connecting, so no password is asked.");
                    var passwordRow = FieldRow("Password", null, "Saved encrypted in this library; connecting will not ask again.", _password, [], null);
                    row = new StackPanel { Children = { row, passwordRow } };
                    _readUser = read;
                }
                section.Add(row);
                _fields.Add(new Field(def, control, () => inherit.On ? null : read(), error, v?.Own, row, dot, inherit));
            }
        }

        if (target is EditorTarget.Connection pc && plugin is { } p)
        {
            _plugin = new PluginEntryPage(library, p.DataDir, pc.Id, p.Type)
            {
                Target = () => (FieldText("host") ?? "", int.TryParse(FieldText("port"), out var port) ? port : null),
                RuleChanged = pluginRuleChanged,
                LoginTest = pluginLoginTest,
            };
            AddSection(_plugin.PageName, _plugin.Body, first: true);
        }

        if (target is EditorTarget.Connection conn)
        {
            _extras = new ItemExtrasPage(library, conn.Id, conn.OwnIcon);
            AddSection(ItemExtrasPage.PageName, _extras.Body);
        }

        ApplyButton = new Button { Content = "Apply" };
        AutomationProperties.SetHelpText(ApplyButton, "Save the changes and keep the dialog open");
        ApplyButton.Click += (_, _) =>
        {
            if (!Apply()) return;
            Applied?.Invoke();
            Refresh();
        };

        var hint = target switch
        {
            EditorTarget.Folder => "Connections and sub-folders inside inherit these unless they set their own.",
            EditorTarget.Type t => $"Applies to every {t.Label} connection unless a folder or the connection sets its own.",
            _ => "Grey values are inherited.",
        } + " A blue dot marks a value set here: click it to inherit again.";
        Body = BuildSheet(Header(target, byKey, location, typeLabel), hint);
        SelectPage(0);
    }

    /// <summary>Page title for the Fonts page (E2, same as Native Mac #1129).</summary>
    internal const string FontsPage = "Fonts";

    /// <summary>The page a setting is shown on: its core category, except the terminal font settings, which get their own
    /// Fonts page beside Terminal (Mac <c>EditorPage.pageId</c>). Only types that have them (SSH, Telnet, Local) show it.</summary>
    internal static string PageOf(PropertyDefDto def) => def.Key switch
    {
        "terminal_font_family" or "terminal_font_size" or "terminal_ligatures" => FontsPage,
        _ => def.Category,
    };

    /// <summary>
    /// The blue dot beside a field with its own value (owner pick B, 2026-11-28): its tooltip says what it means, a click
    /// (or Enter) empties the field so Save or Apply hands the key back to inheritance, and the row's context menu does the
    /// same. A HyperlinkButton named "Reset …", as the old link was, so keyboard users and UI Automation reach it.
    /// </summary>
    private FrameworkElement ResetDot(PropertyDefDto def, Control control, InheritFlag inherit, PropertyValueDto? v)
    {
        var dot = new HyperlinkButton
        {
            Width = DotTarget, Height = DotTarget, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var mark = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = DotSize, Height = DotSize };
        Themed(mark, "AccentBrush", b => mark.Fill = b);
        dot.Content = mark;
        AutomationProperties.SetName(dot, $"Reset {def.Label}");
        ToolTipService.SetToolTip(dot, $"Set here. Click to inherit again{InheritedFrom(v)}.");
        dot.Click += (_, _) =>
        {
            if (control is TextBox box) box.Text = "";
            else if (control is TagTokens tags) tags.Clear();
            else if (control is ComboBox combo && def.Kind is "gateway" or "terminaltheme" or "credential") combo.SelectedIndex = 0;
            else if (control is ContentControl { Content: StackPanel { Children: [ComboBox picker, ..] } }) picker.SelectedIndex = 0; // credential picker + filter
            else if (control is ComboBox { IsEditable: true } free) { free.SelectedIndex = -1; free.Text = ""; }
            inherit.On = control is not (TextBox or TagTokens) && def.Kind is not ("gateway" or "terminaltheme" or "credential");
            dot.Visibility = Visibility.Collapsed;
            control.Focus(FocusState.Programmatic);
        };
        return dot;
    }

    /// <summary>" from Production", " from the SSH defaults", or "" when nothing is inherited.</summary>
    private static string InheritedFrom(PropertyValueDto? v) => v?.Source switch
    {
        "inherited" when v.From is { Length: > 0 } f => $" from {f}",
        "typedefault" => $" from the {v.From?.ToUpperInvariant()} defaults",
        "builtin" => " (built-in value)",
        _ => "",
    };

    /// <summary>The short grey line under a label while the value is inherited: "from Production", "built-in".</summary>
    private static string? SourceText(PropertyValueDto? v) => v is null || v.Own is not null ? null : v.Source switch
    {
        "inherited" when v.From is { Length: > 0 } f => $"from {f}",
        "typedefault" => $"{v.From?.ToUpperInvariant()} defaults",
        "builtin" => "built-in",
        _ => null,
    };

    /// <summary>The text field <paramref name="key"/> holds now (saved or typed), or null.</summary>
    private string? FieldText(string key) =>
        _fields.FirstOrDefault(f => f.Def.Key == key) is { } f && f.Read() is { Length: > 0 } t ? t.Trim() : null;

    /// <summary>After Apply: the saved values become each field's own value, so Unchanged and the badges start from them.</summary>
    private void Refresh()
    {
        for (var i = 0; i < _fields.Count; i++)
        {
            var f = _fields[i];
            var own = f.Read();
            f.Inherit.On = false;
            f.Overridden.Visibility = own is null ? Visibility.Collapsed : Visibility.Visible;
            _fields[i] = f with { Own = own };
        }
    }

    private static (Control, Func<string?>) TextField(PropertyDefDto def, PropertyValueDto? v, FieldMessage error)
    {
        var multi = def.Kind == "multiline";
        var box = new TextBox
        {
            Text = v?.Own ?? "",
            PlaceholderText = v?.Own is null && v?.Effective is { } eff ? eff : "",
            IsSpellCheckEnabled = multi,
            AcceptsReturn = multi,
            TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Height = multi ? 96 : double.NaN,
            InputScope = def.Kind is "port" or "seconds" ? NumberScope() : null,
        };
        box.TextChanged += (_, _) => error.Hide();
        return (box, () => Normal(box.Text));
    }

    private const string AlgorithmsKey = "ssh_algorithms";

    /// <summary>Advanced › Algorithms: what the connection would offer (C ABI 33 preview), updated as the user types.</summary>
    private static TextBlock AlgorithmsPreview(TextBox box, PropertyValueDto? v)
    {
        var preview = Ui.Text("", "CaptionSecondaryTextStyle");
        preview.TextWrapping = TextWrapping.Wrap;
        preview.IsTextSelectionEnabled = true;
        AutomationProperties.SetName(preview, "Algorithms preview");
        void Update()
        {
            preview.Text = AlgorithmPreviewText(Normal(box.Text) ?? v?.Effective);
            AutomationProperties.SetHelpText(preview, preview.Text); // the name is fixed, so screen readers and tests read the lists here
        }
        box.TextChanged += (_, _) => Update();
        Update();
        return preview;
    }

    internal static string AlgorithmPreviewText(string? settingsJson)
    {
        AlgorithmPreviewDto p;
        try { p = LibraryClient.AlgorithmPreview(settingsJson); }
        catch (BastionException ex) { return "Preview unavailable: " + ex.Message; }
        if (p.Error is { } err) return "Not usable: " + err;
        var lines = new List<string>
        {
            "Key exchange: " + string.Join(", ", p.Kex),
            "Ciphers: " + string.Join(", ", p.Ciphers),
            "MACs: " + string.Join(", ", p.Macs),
            "Host keys: " + string.Join(", ", p.HostKeys),
        };
        if (p.WeakEnabled.Count > 0) lines.Add("Weak, allowed for this host: " + string.Join(", ", p.WeakEnabled));
        if (p.ForbidWeak) lines.Add("Policy forbids weak algorithms.");
        lines.AddRange(p.Warnings);
        return string.Join("\n", lines);
    }

    /// <summary>Tags as tokens; the inherited tags show as the placeholder while the connection has none of its own.</summary>
    private static (Control, Func<string?>) TagsField(PropertyDefDto def, PropertyValueDto? v, FieldMessage error)
    {
        var placeholder = v?.Own is null && v?.Effective is { } eff ? eff : null;
        var tags = new TagTokens("", v?.Own, placeholder);
        tags.Changed += (_, _) => error.Hide();
        return (tags, () => tags.Value);
    }

    /// <summary>A fixed list from the core (Environment); the stored id goes back unchanged.</summary>
    private static (Control, Func<string?>) ChoiceField(PropertyDefDto def, PropertyValueDto? v, FieldMessage error, InheritFlag inherit)
    {
        var options = def.Key == LocalShells.ShellKey
            ? LocalShells.Options(LocalShells.Distros(), includeHidden: false, v?.Own ?? v?.Effective).Select(o => new PropertyOptionDto(o.Id, o.Label)).ToList()
            : def.Options ?? [];
        var combo = new ComboBox { ItemsSource = options.Select(o => o.Label).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
        combo.SelectedIndex = options.FindIndex(o => o.Id == (v?.Own ?? v?.Effective));
        combo.SelectionChanged += (_, _) => { error.Hide(); inherit.On = false; };
        if (def.Key == HostColorKey) return FreeChoice(combo, options, v, error, inherit);
        return (combo, () => combo.SelectedIndex >= 0 ? options[combo.SelectedIndex].Id : v?.Own);
    }

    private const string HostColorKey = "host_color";

    /// <summary>
    /// Host colour: the presets plus a free <c>#rrggbb</c> typed in the box; the core validates and normalises it. The box
    /// decides inheritance itself (UI Automation can type without raising a selection event): left showing the inherited
    /// colour, or emptied (Reset), it stores nothing.
    /// </summary>
    private static (Control, Func<string?>) FreeChoice(ComboBox combo, IReadOnlyList<PropertyOptionDto> options, PropertyValueDto? v, FieldMessage error, InheritFlag inherit)
    {
        combo.IsEditable = true;
        inherit.On = false;
        if (combo.SelectedIndex < 0 && (v?.Own ?? v?.Effective) is { } shown) combo.Text = shown;
        string Id(string typed) => options.FirstOrDefault(o => o.Label.Equals(typed, StringComparison.OrdinalIgnoreCase) || o.Id.Equals(typed, StringComparison.OrdinalIgnoreCase))?.Id ?? typed;
        combo.TextSubmitted += (_, _) => error.Hide();
        return (combo, () =>
        {
            var typed = combo.Text?.Trim() ?? "";
            if (typed.Length == 0) return null;
            var id = Id(typed);
            return v?.Own is null && string.Equals(id, v?.Effective, StringComparison.OrdinalIgnoreCase) ? null : id;
        });
    }

    /// <summary>
    /// The library's gateways by name, first "None": empty inherits (or means direct), as for any text field. The stored id goes
    /// back unchanged; a reference to a gateway that no longer exists is shown as such and left for the user to change.
    /// </summary>
    private readonly IReadOnlyList<CredentialDto> _credentials;

    /// <summary>
    /// Vault credentials by name, first "Inherit (name)" or "None": empty means the nearest folder's credential, as in
    /// Royal TS. With the vault locked the names are unknown; a stored id is kept and shown as "Locked credential".
    /// </summary>
    private (Control, Func<string?>) CredentialField(PropertyDefDto def, PropertyValueDto? v, FieldMessage error)
    {
        string Name(string id) => _credentials.FirstOrDefault(c => c.Id == id)?.Name ?? "locked";
        var ids = new List<string?> { null };
        var labels = new List<string> { v?.Own is null && v?.Effective is { Length: > 0 } eff ? $"Inherit ({Name(eff)})" : "None" };
        foreach (var c in _credentials)
        {
            ids.Add(c.Id);
            labels.Add(c.Name);
        }
        if (v?.Own is { } own && !ids.Contains(own))
        {
            ids.Add(own);
            labels.Add(_credentials.Count == 0 ? "Locked credential" : "Missing credential");
        }
        // CRED-PICK: a filter box narrows the list as the user types; Enter chooses the first match. The shown rows map
        // back to `ids` through `shown`, and the current choice always stays in the list.
        var shown = Enumerable.Range(0, ids.Count).ToList();
        var combo = new ComboBox { ItemsSource = labels, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = Math.Max(0, ids.IndexOf(v?.Own)) };
        string? Chosen() => combo.SelectedIndex is >= 0 and var i && i < shown.Count ? ids[shown[i]] : null;
        AutomationProperties.SetName(combo, def.Label); // the label sits beside the picker now; UIA and screen readers still read "Credential"
        combo.SelectionChanged += (_, _) => error.Hide();
        var filter = Ui.QuietField(new TextBox { PlaceholderText = "Filter credentials", MinWidth = 160 });
        AutomationProperties.SetName(filter, "Filter credentials");
        ToolTipService.SetToolTip(filter, "Type part of a credential or username; Enter chooses the first match");
        filter.TextChanged += (_, _) =>
        {
            var keep = Chosen();
            shown = CredentialFilter.Rows(ids, labels, _credentials, filter.Text, keep);
            combo.ItemsSource = shown.Select(i => labels[i]).ToList();
            combo.SelectedIndex = Math.Max(0, shown.FindIndex(i => ids[i] == keep));
        };
        filter.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            var first = CredentialFilter.FirstMatch(ids, shown, Chosen());
            if (first is { } row) combo.SelectedIndex = row;
            e.Handled = true;
        };
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(combo);
        panel.Children.Add(filter);
        return (new ContentControl { Content = panel, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch, IsTabStop = false }, Chosen);
    }

    private (Control, Func<string?>) GatewayField(PropertyDefDto def, PropertyValueDto? v, FieldMessage error)
    {
        IReadOnlyList<GatewayDto> gateways;
        try { gateways = _library.Gateways(); }
        catch (BastionException) { gateways = []; }
        var ids = new List<string?> { null };
        var labels = new List<string> { v?.Own is null && v?.Effective is { } eff ? $"Inherit ({GatewayLabel(gateways, eff)})" : "None" };
        foreach (var g in gateways)
        {
            ids.Add(g.Id);
            labels.Add($"{g.Name} ({g.Host}:{g.Port ?? 22})");
        }
        if (v?.Own is { } own && !ids.Contains(own))
        {
            ids.Add(own);
            labels.Add("Missing gateway");
        }
        var combo = new ComboBox { ItemsSource = labels, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = Math.Max(0, ids.IndexOf(v?.Own)) };
        combo.SelectionChanged += (_, _) => error.Hide();
        return (combo, () => combo.SelectedIndex > 0 ? ids[combo.SelectedIndex] : null);
    }

    /// <summary>
    /// Terminal theme: the bundled and custom themes by name, first "App theme" (or "Inherited (name)" when a folder sets
    /// one), which stores nothing. An id whose theme was deleted is shown as such and kept until the user picks another.
    /// </summary>
    private static (Control, Func<string?>) ThemeField(PropertyDefDto def, PropertyValueDto? v, FieldMessage error)
    {
        List<(string Id, string Name)> themes;
        try { themes = TermThemes.List().Select(t => (t.Id, t.Name)).ToList(); }
        catch (BastionException) { themes = TerminalThemes.All.ToList(); }
        string Name(string id) => themes.FirstOrDefault(t => t.Id == id).Name ?? id;
        var ids = new List<string?> { null };
        var labels = new List<string> { v?.Own is null && v?.Effective is { Length: > 0 } eff ? $"Inherited ({Name(eff)})" : "App theme" };
        foreach (var (id, name) in themes) { ids.Add(id); labels.Add(name); }
        if (v?.Own is { Length: > 0 } own && !ids.Contains(own)) { ids.Add(own); labels.Add("Missing theme"); }
        var combo = new ComboBox { ItemsSource = labels, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = Math.Max(0, ids.IndexOf(v?.Own)) };
        combo.SelectionChanged += (_, _) => error.Hide();
        return (combo, () => combo.SelectedIndex > 0 ? ids[combo.SelectedIndex] : null);
    }

    private static string GatewayLabel(IReadOnlyList<GatewayDto> gateways, string id) =>
        gateways.FirstOrDefault(g => g.Id == id)?.Name ?? "missing gateway";

    /// <summary>On or off, stored as <c>true</c> / <c>false</c> as the core parses it.</summary>
    private static (Control, Func<string?>) ToggleField(PropertyDefDto def, PropertyValueDto? v, FieldMessage error, InheritFlag inherit)
    {
        var toggle = new ToggleSwitch { IsOn = (v?.Own ?? v?.Effective) == "true" };
        toggle.Toggled += (_, _) => { error.Hide(); inherit.On = false; };
        return (toggle, () => toggle.IsOn ? "true" : "false");
    }

    private static Microsoft.UI.Xaml.Input.InputScope NumberScope() =>
        new() { Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number) } };

    private string Caption(PropertyDefDto def, PropertyValueDto? v)
    {
        var parts = new List<string> { def.Help };
        if (v is not null && v.Own is null)
        {
            var from = v.Source switch
            {
                "inherited" => $"Inherited from {v.From}.",
                "typedefault" => $"From the {v.From?.ToUpperInvariant()} type defaults.",
                "builtin" => "Built-in value.",
                _ => null,
            };
            if (from is not null) parts.Add(from);
        }
        if (_target is EditorTarget.Folder or EditorTarget.Type)
        {
            try
            {
                var affected = _target is EditorTarget.Folder f ? _library.AffectedByDefault(f.Id, null, def.Key) : _library.AffectedByDefault(null, ((EditorTarget.Type)_target).Protocol, def.Key);
                parts.Add(affected.Count == 0 ? "No connection takes this value from here."
                    : $"Applies to {affected.Count}: {string.Join(", ", affected.Take(4))}{(affected.Count > 4 ? ", …" : "")}.");
            }
            catch (BastionException) { }
        }
        return string.Join(" ", parts);
    }

    /// <summary>A refused field may sit on another page or be hidden by search: clear the search and open its page.</summary>
    private void ShowRow(FrameworkElement row, PropertyDefDto def)
    {
        if (row.Visibility == Visibility.Visible) return;
        _search.Text = "";
        SelectPage(PageOf(def));
    }

    private static string? Normal(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private void Set(string key, string? value)
    {
        switch (_target)
        {
            case EditorTarget.Connection c: _library.SetProperty(c.Id, key, value); break;
            case EditorTarget.Folder f: _library.SetProperty(f.Id, key, value); break;
            case EditorTarget.Type t: _library.SetTypeDefault(t.Protocol, key, value); break;
        }
    }

    /// <summary>True when there is nothing to change.</summary>
    public bool Unchanged => _fields.All(f => f.Read() == Normal(f.Own ?? ""));

    /// <summary>
    /// Apply every changed field in memory. On the first refusal, undo the ones already applied, show the message
    /// under that field, focus it and return false (the dialog stays open). The caller saves the library.
    /// </summary>
    public bool Apply()
    {
        var done = new List<(string Key, string? Old)>();
        foreach (var (def, control, read, error, own, row, _, _) in _fields)
        {
            var value = read();
            if (value == Normal(own ?? "")) continue;
            try
            {
                Set(def.Key, value);
                done.Add((def.Key, own));
            }
            catch (BastionException ex)
            {
                foreach (var (key, old) in Enumerable.Reverse(done))
                {
                    try { Set(key, old); } catch (BastionException) { /* the old value was accepted before */ }
                }
                ShowRow(row, def);
                error.Show(ex.Message.StartsWith("invalid input: ", StringComparison.Ordinal) ? ex.Message["invalid input: ".Length..] : ex.Message);
                control.Focus(FocusState.Programmatic);
                if (control is TextBox box) box.SelectAll();
                else if (control is TagTokens tags) tags.FocusEntry();
                return false;
            }
        }
        if (_plugin is not null && !_plugin.Apply())
        {
            SelectPage(_plugin.PageName);
            return false;
        }
        if (_extras is not null && !_extras.Apply())
        {
            SelectPage(ItemExtrasPage.PageName);
            return false;
        }
        if (_password is { Password.Length: > 0 } typed && SavePassword is { } save)
        {
            var user = _readUser?.Invoke() ?? "";
            save(user, typed.Password);
            typed.Password = "";
        }
        return true;
    }
}
