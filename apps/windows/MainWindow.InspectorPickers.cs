using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

// Inspector controls the Mac shows inline (InspectorView.swift, parity row 12): Protocol and Credential pickers, and
// the Icon grid (OwnIconPicker). Each change goes through Mutate, so it is saved and the tree and inspector refresh.
public sealed partial class MainWindow
{
    /// <summary>A section whose rows may hold controls; text rows look as in <see cref="AddSection"/>.</summary>
    private void AddControlSection(string title, params (string Label, FrameworkElement Value)[] rows)
    {
        var grid = new Grid { ColumnSpacing = Ui.Double("Space12"), RowSpacing = InspectorRowSpacing };
        InspectorBody.Children.Add(SectionToggle(title, grid));
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Length("LabelColumnWidth") });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = Ui.Text(rows[i].Label, "BodySecondaryTextStyle");
            label.TextWrapping = TextWrapping.Wrap;
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(label, i);
            Grid.SetRow(rows[i].Value, i);
            Grid.SetColumn(rows[i].Value, 1);
            grid.Children.Add(label);
            grid.Children.Add(rows[i].Value);
        }
        // The header only folds the grid: the grid itself goes under it (as AddSection does), or the section shows empty.
        InspectorBody.Children.Add(grid);
    }

    /// <summary>A text value for <see cref="AddControlSection"/>.</summary>
    private static TextBlock InspectorValue(string text)
    {
        var value = Ui.Text(text, "BodyTextStyle");
        value.IsTextSelectionEnabled = true;
        value.TextWrapping = TextWrapping.Wrap;
        return value;
    }

    /// <summary>Protocol as a picker for the switchable protocols (SSH, RDP, VNC, Telnet); others show as text.</summary>
    private FrameworkElement ProtocolPicker(ConnectionDto c, string label)
    {
        var current = c.Protocol.ToLowerInvariant();
        var index = Array.FindIndex(SwitchableProtocols, p => p.Id == current);
        if (index < 0) return InspectorValue(label);
        var box = new ComboBox
        {
            ItemsSource = SwitchableProtocols.Select(p => p.Label).ToList(), SelectedIndex = index,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(box, "Protocol");
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0 || box.SelectedIndex == index) return;
            var id = SwitchableProtocols[box.SelectedIndex].Id;
            _ = Mutate(() => { _library.SetProperty(c.Id, "protocol", id); return c.Id; }, "Could not change the protocol");
        };
        return box;
    }

    /// <summary>
    /// Credential as a picker: "Inherit (what applies)" then the vault's credentials. A locked vault shows the label only,
    /// so selecting never opens the vault.
    /// </summary>
    private FrameworkElement CredentialPicker(ConnectionDto c)
    {
        var label = EffectiveCredentialLabel(c);
        if (CredentialsIfOpen is not { } store) return InspectorValue(label);
        IReadOnlyList<CredentialDto> all;
        try { all = store.List().OrderBy(x => x.Folder ?? "").ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
        catch (BastionException) { return InspectorValue(label); }
        var ids = new List<string?> { null };
        var names = new List<string> { c.CredentialId is null ? label : "Inherit" };
        foreach (var x in all)
        {
            ids.Add(x.Id);
            names.Add(x.Folder is { Length: > 0 } f ? $"{f} › {x.Name}" : x.Name);
        }
        var selected = Math.Max(0, ids.IndexOf(c.CredentialId));
        var box = new ComboBox { ItemsSource = names, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(box, "Credential");
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0 || box.SelectedIndex == selected) return;
            var id = ids[box.SelectedIndex];
            _ = Mutate(() => { _library.SetCredential(c.Id, id); return c.Id; }, "Could not set the credential");
        };
        return box;
    }

    /// <summary>The Icon section: the current choice, then a grid of "Default" and every icon (Mac OwnIconPicker).</summary>
    private void AddIconSection(ConnectionDto c, string typeLabel)
    {
        var current = c.OwnIcon;
        var panel = new StackPanel { Spacing = Ui.Double("Space4") };
        panel.Children.Add(Ui.Text(current is null ? "Default for " + typeLabel : ItemExtrasEdits.IconLabel(current), "CaptionSecondaryTextStyle"));
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = IconCell, ItemHeight = IconCell };
        AutomationProperties.SetName(grid, "Icon");
        grid.Children.Add(IconChoice(c, null, FluentIcons.Object(c.Protocol.ToLowerInvariant()), "Default", current is null));
        IReadOnlyList<string> names;
        try { names = LibraryClient.ConnectionIconNames(); }
        catch (BastionException) { names = []; }
        foreach (var name in names) grid.Children.Add(IconChoice(c, name, FluentIcons.Object(name), ItemExtrasEdits.IconLabel(name), current == name));
        panel.Children.Add(grid);
        InspectorBody.Children.Add(SectionToggle("Icon", panel));
        InspectorBody.Children.Add(panel);
    }

    private const double IconCell = 32;

    private Button IconChoice(ConnectionDto c, string? name, string glyph, string label, bool selected)
    {
        var b = new Button
        {
            Style = Ui.Style("SubtleButtonStyle"), Width = IconCell - 4, Height = IconCell - 4, Padding = default,
            Content = new FontIcon { Glyph = glyph, FontFamily = FluentIcons.FamilyFor(glyph), FontSize = FluentIcons.SizeFor(glyph, Ui.Double("IconSize")) },
            BorderThickness = new Thickness(selected ? 1.5 : 0),
            BorderBrush = selected ? Ui.Brush(RootGrid, "AccentBrush") : null,
        };
        ToolTipService.SetToolTip(b, label);
        AutomationProperties.SetName(b, label + (selected ? ", selected" : ""));
        if (!selected) b.Click += (_, _) => _ = Mutate(() => { _library.SetIcon(c.Id, name); return c.Id; }, "Could not set the icon");
        return b;
    }
}
