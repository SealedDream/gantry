using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

/// <summary>
/// More → Host status: a dashboard of the connections that opted in (Properties › Show on host status, inherited from
/// folders). The core checker (C ABI 68) only runs while this dialog is open; it opens no socket or timer otherwise.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly (string Label, uint Secs)[] HostStatusIntervals = [("30 seconds", 30), ("1 minute", 60), ("5 minutes", 300), ("15 minutes", 900)];
    private static readonly TimeSpan HostStatusRedraw = TimeSpan.FromSeconds(1);

    private void HostStatus_Click(object sender, RoutedEventArgs e) => _ = HostStatusAsync();

    internal async Task HostStatusAsync()
    {
        if (_modal is not null) return;
        using var dash = new HostStatusDashboard(HostStatusIntervals[1].Secs);
        int count;
        try { count = dash.Load(_library); }
        catch (BastionException ex)
        {
            await ShowModal("Could not open host status", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null);
            return;
        }

        // As the Mac sheet (HostStatusPanel.swift, parity row 32): the list or the empty state, then a bar with
        // "Check every [1 minute]" and Check Now on the left; Done closes.
        var body = new StackPanel { Spacing = Ui.Double("Space8"), MinWidth = 420 };
        var interval = new ComboBox { ItemsSource = HostStatusIntervals.Select(i => i.Label).ToList(), SelectedIndex = 1, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(interval, "Check interval");
        interval.SelectionChanged += (_, _) => { if (interval.SelectedIndex >= 0) dash.SetInterval(HostStatusIntervals[interval.SelectedIndex].Secs); };
        var checkNow = new Button { Content = "Check Now", IsEnabled = count > 0 };
        AutomationProperties.SetName(checkNow, "Check now");
        checkNow.Click += (_, _) => dash.CheckNow();
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"),
            Children = { new TextBlock { Text = "Check every", VerticalAlignment = VerticalAlignment.Center }, interval, checkNow },
        };
        if (count == 0)
        {
            var empty = new StackPanel { Spacing = Ui.Double("Space8"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, Ui.Double("Space24"), 0, Ui.Double("Space24")) };
            var icon = Ui.Icon("GlyphConnect", "EmptyStateIconSize");
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Children.Add(icon);
            var head = Ui.Text("No hosts to check", "BodyStrongTextStyle");
            head.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Children.Add(head);
            var line = Ui.Text("Turn on General › Show on host status for a connection or folder.", "BodySecondaryTextStyle");
            line.TextWrapping = TextWrapping.Wrap;
            line.TextAlignment = TextAlignment.Center;
            empty.Children.Add(line);
            body.Children.Add(empty);
            body.Children.Add(bar);
            await ShowModal("Host Status", body, primary: "Done", cancel: null, wide: true);
            return;
        }

        var list = new ListView { SelectionMode = ListViewSelectionMode.None, MaxHeight = 360 };
        AutomationProperties.SetName(list, "Host status list");
        var summary = new TextBlock { Style = Ui.Style("CaptionSecondaryTextStyle") };
        AutomationProperties.SetAutomationId(summary, "HostStatusSummary");
        body.Children.Add(list);
        body.Children.Add(summary);
        body.Children.Add(bar);

        void Redraw()
        {
            IReadOnlyList<HostStatusDto> rows;
            try { rows = dash.Snapshot(); }
            catch (BastionException ex) { summary.Text = Capitalised(ex.Message); AutomationProperties.SetName(summary, summary.Text); return; }
            var lines = rows.OrderBy(r => StateOrder(r.State)).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).Select(HostStatusLine).ToList();
            if (!lines.SequenceEqual(list.Items.Cast<string>())) list.ItemsSource = lines;
            summary.Text = $"{rows.Count(r => r.State == "up")} up, {rows.Count(r => r.State == "down")} down, {rows.Count(r => r.State is "unknown" or "skipped")} not checked";
            AutomationProperties.SetName(summary, summary.Text);
        }

        var timer = new DispatcherTimer { Interval = HostStatusRedraw };
        timer.Tick += (_, _) => Redraw();
        dash.SetVisible(true);
        Redraw();
        timer.Start();
        try { await ShowModal("Host Status", body, primary: "Done", cancel: null, wide: true); }
        finally
        {
            timer.Stop();
            dash.SetVisible(false);
        }
    }

    /// <summary>Down first so a failing host is never below the fold.</summary>
    private static int StateOrder(string state) => state switch { "down" => 0, "up" => 1, "unknown" => 2, _ => 3 };

    internal static string HostStatusLine(HostStatusDto r)
    {
        var state = r.State switch
        {
            "up" => r.LatencyMs is { } ms ? $"Up, {ms} ms" : "Up",
            "down" => string.IsNullOrWhiteSpace(r.Error) ? "Down" : $"Down: {r.Error}",
            "skipped" => "Not checked (behind a jump host or gateway)",
            _ => "Checking…",
        };
        var since = r.ChangedAt is { } t && r.State is "up" or "down" ? $" since {DateTimeOffset.FromUnixTimeSeconds(t).ToLocalTime():HH:mm}" : "";
        return $"{r.Name} · {state}{since}";
    }
}
