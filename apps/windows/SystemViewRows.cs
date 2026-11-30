using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

// UI-7: the rows of the Services, Processes and Event Log tables. Plain properties for the data templates' {Binding}s
// (AOT: GeneratedBindableCustomProperty). Brushes come from the theme tokens of the page they are drawn in, so the
// page rebuilds its rows when the theme changes.

/// <summary>Colour tokens for the status marks, resolved for one page's theme.</summary>
internal sealed record SysViewBrushes(Brush Good, Brush Warn, Brush Bad, Brush Quiet)
{
    public static SysViewBrushes For(FrameworkElement scope) => new(
        Ui.Brush(scope, "StatusConnectedBrush"), Ui.Brush(scope, "StatusConnectingBrush"),
        Ui.Brush(scope, "StatusFailedBrush"), Ui.Brush(scope, "TextTertiaryBrush"));
}

[WinRT.GeneratedBindableCustomProperty]
public sealed partial class SysServiceRow
{
    internal SysServiceRow(SysServiceDto s, SysViewBrushes b)
    {
        Dto = s;
        Name = s.Name;
        DisplayName = s.Description;
        Status = s.State.Length > 0 ? char.ToUpperInvariant(s.State[0]) + s.State[1..] : "";
        // Windows: Automatic/Manual/Disabled; Linux has no start type in the row, the sub-state stands in (as the Mac).
        StartType = s.StartType.Length > 0 ? s.StartType : s.Sub;
        (Load, Sub) = (s.Load ?? "", s.Sub);
        var st = s.State.ToLowerInvariant();
        StatusBrush = st is "running" or "active" ? b.Good : st is "failed" ? b.Bad : st is "starting" or "stopping" or "activating" or "deactivating" or "reloading" ? b.Warn : b.Quiet;
    }
    internal SysServiceDto Dto { get; }
    public string Name { get; }
    public string DisplayName { get; }
    public string Status { get; }
    public string StartType { get; }
    public string Load { get; }
    public string Sub { get; }
    public Brush StatusBrush { get; }
    public string AutomationName => Load.Length > 0 ? $"{Name}, {DisplayName}, {Load}, {Status}, {Sub}" : $"{Name}, {DisplayName}, {Status}, {StartType}";
}

[WinRT.GeneratedBindableCustomProperty]
public sealed partial class SysProcessRow
{
    internal SysProcessRow(SysProcessDto p)
    {
        Dto = p;
        Name = p.Name;
        Pid = p.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // Linux: a share of one CPU; Windows: CPU time used so far, read as a duration (U85), not raw seconds.
        Cpu = p.CpuPercent is { } pc ? $"{pc:0.0} %" : p.CpuSeconds is { } cs ? CpuTime(cs) : "–";
        Memory = FormatBytes(p.MemBytes);
        User = p.User;
    }
    internal SysProcessDto Dto { get; }
    public string Name { get; }
    public string Pid { get; }
    public string Cpu { get; }
    public string Memory { get; }
    public string User { get; }
    public string AutomationName => $"{Name}, PID {Pid}, CPU {Cpu}, {Memory}, {User}";
    internal double CpuSort => Dto.CpuPercent ?? Dto.CpuSeconds ?? -1;

    internal static string CpuTime(double seconds) => seconds switch
    {
        < 60 => $"{seconds:0.0} s",
        < 3600 => $"{(int)(seconds / 60)} min {(int)(seconds % 60)} s",
        _ => $"{(int)(seconds / 3600)} h {(int)(seconds % 3600 / 60)} min",
    };

    internal static string FormatBytes(ulong n) => n switch
    {
        >= 1UL << 30 => $"{n / (double)(1UL << 30):0.0} GB",
        >= 1UL << 20 => $"{n / (double)(1UL << 20):0.0} MB",
        >= 1UL << 10 => $"{n / 1024.0:0} KB",
        _ => $"{n} B",
    };
}

[WinRT.GeneratedBindableCustomProperty]
public sealed partial class SysEventRow
{
    internal SysEventRow(SysEventDto e, SysViewBrushes b)
    {
        Dto = e;
        // ISO UTC from the core, shown in local time to the second (the full value is in the detail pane).
        Time = DateTimeOffset.TryParse(e.Time, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
            ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture) : e.Time;
        var lv = e.Level.ToLowerInvariant();
        (Level, Glyph, LevelBrush) = lv switch
        {
            "error" or "err" or "critical" or "crit" or "alert" or "emerg" => (Cap(e.Level), "", b.Bad),
            "warning" or "warn" => (Cap(e.Level), "", b.Warn),
            _ => (Cap(e.Level), "", b.Quiet),
        };
        Source = e.Source;
        EventId = e.EventId;
        // One line in the table; the whole text is in the detail pane.
        var m = e.Message.Trim();
        var nl = m.IndexOfAny(['\r', '\n']);
        Message = nl < 0 ? m : m[..nl].TrimEnd() + " …";
    }
    internal SysEventDto Dto { get; }
    public string Time { get; }
    public string Level { get; }
    public string Glyph { get; }
    public Brush LevelBrush { get; }
    public string Source { get; }
    public string EventId { get; }
    public string Message { get; }
    public string AutomationName => $"{Time}, {Level}, {Source}{(EventId.Length > 0 ? ", ID " + EventId : "")}, {Message}";
    internal string SearchText => $"{Dto.Time} {Dto.Level} {Dto.Source} {Dto.EventId} {Dto.Message}";

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
