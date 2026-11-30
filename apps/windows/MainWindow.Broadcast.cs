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
/// Broadcast Input, as the Mac (TerminalTools.swift BroadcastView, parity row 48): a sheet picks terminal sessions across
/// tabs, then asks before starting. While it is on, what is typed or pasted in any pane of a chosen tab goes to every
/// other pane of every chosen tab (a split tab takes part with all its panes). The core (C ABI 53) decides who receives it
/// (disconnected panes are skipped) and when to ask first (a multi-line paste to several panes); it refuses NUL, over
/// 64 KiB and a paste holding the bracketed-paste end sequence. Each chosen tab's title shows "(Broadcast)".
/// </summary>
public sealed partial class MainWindow
{
    private const string BroadcastStatus = "Broadcast";

    private IEnumerable<WorkspaceTab> BroadcastTabs => _tabs.Where(t => t.Broadcast);

    private IEnumerable<TerminalView> BroadcastMembers => BroadcastTabs.SelectMany(t => t.AllPanes);

    private IEnumerable<BroadcastTarget> BroadcastTargets(TerminalView from) =>
        BroadcastTabs.SelectMany(t => t.AllPanes.Select(p => (Tab: t, Pane: p))).Where(x => !ReferenceEquals(x.Pane, from))
            .Select(x => new BroadcastTarget(x.Pane.PaneId.ToString(), x.Tab.Title, !x.Pane.Session.IsDisposed && x.Pane.Session.IsAlive, Sensitive: false));

    private bool IsBroadcasting(TerminalView view) => BroadcastTabs.Any(t => t.AllPanes.Contains(view));

    private bool BroadcastAcked
    {
        get => BroadcastTabs.Any(t => t.BroadcastAcked);
        set { foreach (var t in BroadcastTabs) t.BroadcastAcked = value; }
    }

    private IEnumerable<TerminalView> Receivers(BroadcastReview review)
    {
        var ids = review.SendTo.ToHashSet();
        return BroadcastMembers.Where(p => ids.Contains(p.PaneId.ToString()) && !p.Session.IsDisposed);
    }

    /// <summary>Keys the user typed in <paramref name="from"/>: mirrored to the other members while broadcasting.</summary>
    private void OnPaneKeys(TerminalView from, string keys)
    {
        if (!IsBroadcasting(from)) return;
        BroadcastReview review;
        try { review = Broadcast.Review(paste: false, keys, BroadcastTargets(from), BroadcastAcked); }
        catch (BastionException) { return; } // refused input (NUL) is not mirrored
        foreach (var pane in Receivers(review))
        {
            try { pane.Session.Write(keys); } catch (BastionException) { /* that program exited */ }
        }
    }

    /// <summary>A paste in <paramref name="from"/>: sent to the other members after the core's review (and the user's yes when it asks).</summary>
    private async Task OnPanePasted(TerminalView from, string text)
    {
        if (!IsBroadcasting(from)) return;
        BroadcastReview review;
        try { review = Broadcast.Review(paste: true, text, BroadcastTargets(from), BroadcastAcked); }
        catch (BastionException ex) { await ShowModal("Not sent to the other sessions", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); return; }
        if (review.SendTo.Count == 0) return;
        if (review.NeedsConfirm && !await ConfirmClose($"Paste this text into {review.SendTo.Count} other session{(review.SendTo.Count == 1 ? "" : "s")} too?", "Paste to All"))
            return;
        foreach (var pane in Receivers(review))
        {
            try { pane.Session.Paste(text); } catch (BastionException) { /* that program exited */ }
        }
    }

    private void SetBroadcast(WorkspaceTab tab, bool on)
    {
        tab.Broadcast = on;
        if (!on) tab.BroadcastAcked = false;
        SetTabStatus(tab, on ? BroadcastStatus : null);
    }

    private void StopBroadcast()
    {
        foreach (var t in BroadcastTabs.ToList()) SetBroadcast(t, false);
    }

    /// <summary>Broadcast Input… in a terminal tab's menu: the sheet.</summary>
    private void AddBroadcastItem(MenuFlyout menu, WorkspaceTab tab)
    {
        if (tab.View is null) return;
        var item = new MenuFlyoutItem { Text = "Broadcast Input…" };
        item.Click += (_, _) => _ = BroadcastSheetAsync();
        menu.Items.Add(item);
    }

    /// <summary>The Mac's Broadcast Input sheet: a checkbox per open terminal session, Cancel / Start…, Stop Broadcast while on.</summary>
    internal async Task BroadcastSheetAsync()
    {
        if (_modal is not null) return;
        var candidates = _tabs.Where(t => t.View is { } v && !v.Session.IsDisposed && v.Session.IsAlive).ToList();
        var active = candidates.Any(t => t.Broadcast);
        var hint = Ui.Text("Everything typed in one of these sessions is typed in all of them.", "CaptionSecondaryTextStyle");
        hint.TextWrapping = TextWrapping.Wrap;
        var body = new StackPanel { Spacing = Ui.Double("Space8"), Children = { hint } };
        var boxes = new List<(CheckBox Box, WorkspaceTab Tab)>();
        var panes = candidates.Sum(t => t.AllPanes.Count());
        if (panes < 2) body.Children.Add(Ui.Text("Open at least two terminal sessions first.", "BodySecondaryTextStyle"));
        else
        {
            foreach (var t in candidates)
            {
                var count = t.AllPanes.Count();
                var box = new CheckBox { Content = count > 1 ? $"{t.Title} ({count} panes)" : t.Title, IsChecked = !active || t.Broadcast };
                AutomationProperties.SetName(box, t.Title);
                boxes.Add((box, t));
                body.Children.Add(box);
            }
        }
        int Chosen() => boxes.Where(b => b.Box.IsChecked == true).Sum(b => b.Tab.AllPanes.Count());
        var stop = new Button { Content = "Stop Broadcast", Visibility = active ? Visibility.Visible : Visibility.Collapsed };
        stop.Click += (_, _) => { StopBroadcast(); CloseModal(false); };
        bool Validate() => Chosen() >= 2;
        if (!await ShowModal("Broadcast Input", body, primary: "Start…", cancel: "Cancel", validate: Validate, wide: false, extra: stop)) return;
        var chosen = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Tab).ToList();
        var ask = Ui.Text(string.Join(", ", chosen.Select(t => t.Title)) + ". Commands you type will run on every one of these hosts.", "BodyTextStyle");
        ask.TextWrapping = TextWrapping.Wrap;
        if (!await ShowModal($"Broadcast to {Plural(Chosen(), "session")}?", ask, primary: "Start Broadcast", cancel: "Cancel")) return;
        StopBroadcast();
        foreach (var t in chosen) SetBroadcast(t, true);
    }
}
