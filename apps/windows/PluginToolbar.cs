using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Node = Bastion.Shell.PluginViewModel.Node;

namespace Bastion.Shell;

/// <summary>
/// A plugin view's toolbar (owner pick "C", 2026-11-23), the Windows port of Native Mac's PluginToolbar.swift: Refresh
/// as a quiet icon button with the time of the last update, the plugin's labels and other buttons in order, and one
/// accent Connect split button on the right for the run of connection-type buttons (the first is the default action,
/// the others are in its menu).
/// </summary>
internal sealed partial class PluginTabView
{
    /// <summary>Icon names drawn as connection types; a toolbar's buttons with these become one Connect button.</summary>
    private static readonly HashSet<string> ConnectIcons = ["ssh", "rdp", "vnc", "telnet", "web"];
    /// <summary>Icon names drawn as quiet icon buttons in one group at the toolbar's right end: paging, and a result's
    /// copy and export (audit U80, U82). The label is the tooltip and the accessible name.</summary>
    private static readonly Dictionary<string, string> AsideIcons = new()
    {
        ["previous"] = "GlyphChevronLeft", ["next"] = "GlyphChevronRight", ["copy"] = "GlyphCopy", ["export"] = "GlyphDownload",
    };
    /// <summary>The two Explain kinds: one split button, the first is its click, both are in its menu (audit U81).</summary>
    private static readonly string[] ExplainIcons = ["explain", "explain-analyze"];
    /// <summary>Selection actions drawn as quiet icon buttons in place (Docker's containers, DOCKER-REDESIGN): the label
    /// is the tooltip and the accessible name. <c>stop</c> keeps its own case.</summary>
    private static readonly Dictionary<string, string> ActionIcons = new()
    {
        ["start"] = "GlyphPlay", ["restart"] = "GlyphRestart", ["logs"] = "GlyphDocument", ["shell"] = "GlyphTerminal", ["remove"] = "GlyphDelete",
    };
    internal const string ConnectDisabledHint = "Select a row first";

    private static string? IconOf(Node n) => n.Kind == "button" && n.Value is JsonObject r ? PluginViewModel.Str(r, "icon") : null;
    private static JsonObject RecOf(Node n) => n.Value as JsonObject ?? [];
    private static bool EnabledOf(Node n) => PluginViewModel.Bool(RecOf(n), "enabled") ?? true;

    private FrameworkElement Toolbar(int id, IReadOnlyList<Node> list)
    {
        var kids = PluginViewModel.Kids(id, list).ToList();
        var connect = kids.Where(k => IconOf(k) is { } i && ConnectIcons.Contains(i)).ToList();
        var aside = kids.Where(k => IconOf(k) is { } i && AsideIcons.ContainsKey(i)).ToList();
        var explain = kids.Where(k => IconOf(k) is { } i && ExplainIcons.Contains(i)).ToList();
        // Settings (switches, number boxes, a picker) sit in a compact group on the right (audit U81); a picker with one
        // choice or none says nothing and is left out (U82).
        var settings = kids.Where(k => k.Kind is "toggle" or "number-field" || (k.Kind == "choice" && OptionCount(k) > 1)).ToList();
        var hidden = kids.Where(k => k.Kind == "choice" && OptionCount(k) <= 1).ToList();
        // One row on one centre line: every item is an Auto column, a text field takes the spare width (the Data tab's
        // filter), and the groups sit at the right end, as the Mac's HStack with a Spacer.
        var grid = new Grid { ColumnSpacing = Ui.Double("Space8"), MinHeight = 32 };
        var primary = PrimaryButtonOf(id, kids, list);
        var stretched = false;
        void Add(FrameworkElement el, bool stretch = false)
        {
            stretched |= stretch;
            el.VerticalAlignment = VerticalAlignment.Center;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = stretch ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(el, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(el);
        }
        StackPanel Group(int spacing) => new() { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        var explainAdded = false;
        foreach (var k in kids.Except(connect).Except(aside).Except(settings).Except(hidden))
        {
            switch (IconOf(k))
            {
                case "refresh":
                    var refresh = Group((int)Ui.Double("Space8"));
                    AddRefresh(refresh, k);
                    Add(refresh);
                    continue;
                case "run":
                    Add(RunButton(k));
                    continue;
                case "stop":
                    Add(IconButton(k, "GlyphStop"));
                    continue;
                case "explain" or "explain-analyze":
                    if (!explainAdded) Add(ExplainButton(explain));
                    explainAdded = true;
                    continue;
                case { } icon when ActionIcons.TryGetValue(icon, out var glyph):
                    Add(IconButton(k, glyph));
                    continue;
            }
            var el = Element(k, list);
            // The others keep the app's default bordered button: quiet (subtle) ones read as bare text (#1578).
            if (el is Button b && k.Id == primary) b.Style = Ui.Style("AccentButtonStyle");
            Add(el, stretch: k.Kind == "text-field");
        }
        // Without a stretching field a filler column keeps the items at the left and the groups at the right.
        if (!stretched) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (settings.Count > 0)
        {
            var group = Group((int)Ui.Double("Space12"));
            foreach (var k in settings) group.Children.Add(Element(k, list));
            Add(group);
        }
        if (aside.Count > 0)
        {
            var group = Group((int)Ui.Double("Space4"));
            foreach (var k in aside) group.Children.Add(IconButton(k, AsideIcons[IconOf(k)!]));
            Add(group);
        }
        if (connect.Count > 0) Add(ConnectButton(connect));
        return grid;
    }

    private static int OptionCount(Node n) => (RecOf(n)["options"] as JsonArray)?.Count ?? 0;

    /// <summary>A quiet icon button: the label is its tooltip and accessible name, off when the plugin says so.</summary>
    private Button IconButton(Node n, string glyph)
    {
        var label = PluginViewModel.Str(RecOf(n), "label") ?? "";
        var b = new Button
        {
            Content = Ui.Icon(glyph, "SmallIconSize"),
            Style = Ui.Style("SubtleButtonStyle"),
            IsEnabled = EnabledOf(n),
            MinWidth = 32, MinHeight = 32, Padding = new Thickness(0),
        };
        AutomationProperties.SetName(b, label);
        AutomationProperties.SetAutomationId(b, $"plugin-node-{n.Id}");
        ToolTipService.SetToolTip(b, label);
        var id = n.Id;
        b.Click += (_, _) => _model.Pressed(id);
        return b;
    }

    /// <summary>Run: the accent default action, a play glyph and its label (Ctrl+Enter does the same).</summary>
    private Button RunButton(Node n)
    {
        var label = PluginViewModel.Str(RecOf(n), "label") ?? "";
        var content = Group(6);
        content.Children.Add(Ui.Icon("GlyphPlay", "SmallIconSize"));
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = content, Style = Ui.Style("AccentButtonStyle"), IsEnabled = EnabledOf(n), MinHeight = 32 };
        AutomationProperties.SetName(b, label);
        AutomationProperties.SetAutomationId(b, $"plugin-node-{n.Id}");
        ToolTipService.SetToolTip(b, $"{label} (Ctrl+Enter)");
        var id = n.Id;
        b.Click += (_, _) => _model.Pressed(id);
        return b;
        static StackPanel Group(int spacing) => new() { Orientation = Orientation.Horizontal, Spacing = spacing };
    }

    private SplitButton ExplainButton(List<Node> nodes)
    {
        var first = nodes[0];
        var firstLabel = PluginViewModel.Str(RecOf(first), "label") ?? "";
        var menu = new MenuFlyout();
        foreach (var n in nodes)
        {
            var item = new MenuFlyoutItem { Text = PluginViewModel.Str(RecOf(n), "label") ?? "", IsEnabled = EnabledOf(n) };
            var nid = n.Id;
            item.Click += (_, _) => _model.Pressed(nid);
            menu.Items.Add(item);
        }
        var split = new SplitButton
        {
            Content = Ui.Icon("GlyphList", "SmallIconSize"),
            Flyout = menu,
            IsEnabled = nodes.Any(EnabledOf),
            MinHeight = 32,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(split, $"{firstLabel}; more in the menu");
        AutomationProperties.SetName(split, firstLabel);
        AutomationProperties.SetAutomationId(split, $"plugin-node-{first.Id}");
        var fid = first.Id;
        split.Click += (_, _) => _model.Pressed(fid);
        return split;
    }

    /// <summary>The toolbar over an editable code editor runs it: its first plain button (PostgreSQL's Run) is the
    /// accent default action, as Ctrl+Enter is. The other text buttons are the default bordered ones, as on the Mac.</summary>
    private static int? PrimaryButtonOf(int id, List<Node> kids, IReadOnlyList<Node> list)
    {
        var bar = list.FirstOrDefault(n => n.Id == id);
        var runsEditor = bar is not null && PluginViewModel.Kids(bar.Parent, list).Any(s =>
            s.Kind == "code-editor" && !(PluginViewModel.Bool(RecOf(s), "read-only") ?? false));
        return runsEditor ? kids.FirstOrDefault(k => k.Kind == "button" && IconOf(k) is null)?.Id : null;
    }

    private void AddRefresh(StackPanel panel, Node n)
    {
        var label = PluginViewModel.Str(RecOf(n), "label") ?? "Refresh";
        var b = new Button
        {
            Content = Ui.Icon("GlyphRefresh", "SmallIconSize"),
            Style = Ui.Style("SubtleButtonStyle"),
            IsEnabled = EnabledOf(n),
            MinWidth = 32, MinHeight = 32,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(b, label);
        AutomationProperties.SetName(b, label);
        AutomationProperties.SetAutomationId(b, "plugin-toolbar-refresh");
        var id = n.Id;
        b.Click += (_, _) => _model.Pressed(id);
        panel.Children.Add(b);
        if (_model.UpdatedAt is { } t)
        {
            var u = Ui.Text("Updated " + t.ToString("t"), "CaptionTextStyle");
            u.Foreground = Ui.Brush(this, "TextFillColorSecondaryBrush");
            u.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(u, "plugin-toolbar-updated");
            panel.Children.Add(u);
        }
    }

    /// <summary>WinUI has no accent SplitButton style: point its own brush keys at the accent fills.</summary>
    private static void Accent(SplitButton b)
    {
        string[] states = ["", "PointerOver", "Pressed"];
        string[] fills = ["AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush"];
        for (var i = 0; i < states.Length; i++)
        {
            b.Resources["SplitButtonBackground" + states[i]] = Application.Current.Resources[fills[i]];
            b.Resources["SplitButtonForeground" + states[i]] = Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"];
            b.Resources["SplitButtonBorderBrush" + states[i]] = Application.Current.Resources["AccentControlElevationBorderBrush"];
        }
    }

    private SplitButton ConnectButton(List<Node> nodes)
    {
        var enabled = nodes.Where(EnabledOf).ToList();
        var first = enabled.FirstOrDefault() ?? nodes[0];
        var firstLabel = PluginViewModel.Str(RecOf(first), "label") ?? "";
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        // White on the accent fill; the disabled text colour when nothing is selected, so the glyph never vanishes.
        var ink = enabled.Count > 0 ? "#FFFFFF" : Ui.Brush(this, "TextFillColorDisabledBrush") is Microsoft.UI.Xaml.Media.SolidColorBrush d ? ConnectionIcon.Hex(d.Color) : "#808080";
        if (ConnectionIcon.Mono(IconOf(first)!, ink, 16, this) is { } img) content.Children.Add(img);
        content.Children.Add(new TextBlock { Text = "Connect", VerticalAlignment = VerticalAlignment.Center });
        var menu = new MenuFlyout();
        var menuInk = Ui.Brush(this, "TextFillColorPrimaryBrush") is Microsoft.UI.Xaml.Media.SolidColorBrush inkBrush ? ConnectionIcon.Hex(inkBrush.Color) : "#808080";
        foreach (var n in nodes)
        {
            var item = new MenuFlyoutItem { Text = PluginViewModel.Str(RecOf(n), "label") ?? "", IsEnabled = EnabledOf(n) };
            if (ConnectionIcon.Mono(IconOf(n)!, menuInk, 16, this)?.Source is { } src) item.Icon = new ImageIcon { Source = src };
            var nid = n.Id;
            item.Click += (_, _) => _model.Pressed(nid);
            menu.Items.Add(item);
        }
        var split = new SplitButton
        {
            Content = content,
            Flyout = menu,
            IsEnabled = enabled.Count > 0,
            MinHeight = 32,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Accent(split);
        ToolTipService.SetToolTip(split, enabled.Count > 0 ? $"Connect with {firstLabel}" : ConnectDisabledHint);
        AutomationProperties.SetName(split, "Connect");
        AutomationProperties.SetAutomationId(split, "plugin-toolbar-connect");
        var fid = first.Id;
        split.Click += (_, _) => _model.Pressed(fid);
        return split;
    }
}
