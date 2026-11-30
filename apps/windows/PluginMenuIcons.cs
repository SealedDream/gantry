using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

/// <summary>
/// Design audit U92: a plugin row menu (WIT <c>menu-item</c>: id and title, no icon) gets the app's icons by item id,
/// and a separator where the kind of action changes (connect, save, power, snapshot), as the library's own menus.
/// Mac: PluginMenuIcons.swift (same table).
/// </summary>
internal static class PluginMenuIcons
{
    private static readonly Dictionary<string, string> Icons = new()
    {
        ["open"] = "connect", ["connect-ssh"] = "ssh", ["connect-rdp"] = "rdp", ["connect-vnc"] = "vnc",
        ["save-connection"] = "folder-add",
        ["start"] = "power-start", ["shutdown"] = "power-shutdown", ["reboot"] = "power-reboot", ["stop"] = "power-stop",
        ["reset"] = "power-reset", ["suspend"] = "power-suspend", ["resume"] = "power-resume",
        ["snapshot-take"] = "snapshot", ["snapshot-revert"] = "reconnect", ["snapshot-delete"] = "trash",
    };

    /// <summary>The app icon id for a plugin menu item, or null to show none.</summary>
    internal static string? Icon(string id) => Icons.TryGetValue(id, out var icon) ? icon : id.StartsWith("power-", StringComparison.Ordinal) ? id : null;

    /// <summary>The group a menu item belongs to; a separator goes between groups.</summary>
    internal static string Group(string id) => id switch
    {
        "open" => "connect",
        _ when id.StartsWith("connect-", StringComparison.Ordinal) => "connect",
        _ when id.StartsWith("save-", StringComparison.Ordinal) => "save",
        _ when id.StartsWith("snapshot-", StringComparison.Ordinal) => "snapshot",
        _ when Icon(id)?.StartsWith("power-", StringComparison.Ordinal) == true => "power",
        _ => "other",
    };

    /// <summary>The flyout items for a plugin menu: icons, and separators between groups.</summary>
    internal static List<MenuFlyoutItemBase> Build(IEnumerable<(string Id, string Title)> items, Action<string> choose)
    {
        var list = new List<MenuFlyoutItemBase>();
        string? group = null;
        foreach (var (id, title) in items)
        {
            var g = Group(id);
            if (group is not null && g != group) list.Add(new MenuFlyoutSeparator());
            group = g;
            var mi = new MenuFlyoutItem { Text = title };
            if (Icon(id) is { } icon) mi.Icon = new FontIcon { Glyph = FluentIcons.Action(icon), FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Microsoft.UI.Xaml.Application.Current.Resources["SymbolFontFamily"] };
            var pick = id;
            mi.Click += (_, _) => choose(pick);
            list.Add(mi);
        }
        return list;
    }
}
