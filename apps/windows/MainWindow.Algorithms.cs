using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

/// <summary>
/// SSH algorithms (C ABI 33). When a connect fails with no algorithm in common, say what the server offers and, when
/// the only way in is a weak algorithm Bastion implements, offer "Allow for this host". Policy
/// (<c>forbidWeakSshAlgorithms</c>) is still checked by the core on the retry.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>True when the user allowed the weak algorithms and the connect should be retried.</summary>
    private async Task<bool> OfferWeakAlgorithms(LibraryClient library, string connectionId, string name, SshConnectResult result)
    {
        var outcome = NoCommonAlgorithmDto.Parse(result.Fingerprint);
        var message = result.Error ?? "The server and Gantry have no algorithm in common.";
        var body = AlgorithmFailureBody(message, outcome);
        if (outcome is null || outcome.WeakAllowable.Count == 0)
        {
            await ShowModal("Could not connect to " + name, body, primary: "OK", cancel: null);
            return false;
        }
        if (!await ShowModal("Allow a weak algorithm?", body, primary: "Allow for this host", cancel: "Cancel", caption: name, focusCancel: true))
            return false;
        try
        {
            library.AllowWeakAlgorithms(connectionId, outcome);
            // The core edits the document in memory only; save it so the host stays allowed after a restart.
            SaveLibrary(library);
            return true;
        }
        catch (BastionException ex)
        {
            await ShowModal("Could not allow these algorithms", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null);
            return false;
        }
    }

    private static StackPanel AlgorithmFailureBody(string message, NoCommonAlgorithmDto? outcome)
    {
        // Design audit U17: the panel follows the dialog's width; each algorithm is one line, weak ones marked.
        var panel = new StackPanel { Spacing = Ui.Double("Space8") };
        // The core's message repeats the lists below in prose (owner rule: no doubled messages), so with a parsed
        // outcome the sheet shows one line and the lists; the raw message only when there is nothing to list.
        if (outcome is null) { panel.Children.Add(ErrorText(message)); return panel; }
        panel.Children.Add(ErrorText($"No algorithm in common with the server for {KindLabel(outcome.Kind)}."));
        var weak = outcome.WeakAllowable.ToHashSet(StringComparer.Ordinal);
        panel.Children.Add(Labelled($"The server offers ({KindLabel(outcome.Kind)})", outcome.ServerOffers, weak));
        if (outcome.WeakAllowable.Count > 0)
        {
            panel.Children.Add(Labelled("Allowing turns on", outcome.WeakAllowable, weak));
            var warn = Ui.Text("These are weak. Allow them only for a host you cannot upgrade; the setting is saved on this connection under Properties › Advanced › Algorithms.", "CaptionSecondaryTextStyle");
            warn.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(warn);
        }
        return panel;
    }

    /// <summary>A caption, then one algorithm per line (mono), "weak" beside the weak ones; long lists scroll.</summary>
    private static StackPanel Labelled(string label, IReadOnlyList<string> names, IReadOnlySet<string> weak)
    {
        var mono = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas");
        var rows = new Grid { ColumnSpacing = Ui.Double("Space12") };
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < names.Count; i++)
        {
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = Ui.Text(names[i], "BodyTextStyle");
            name.FontFamily = mono;
            name.IsTextSelectionEnabled = true;
            Grid.SetRow(name, i);
            rows.Children.Add(name);
            if (!weak.Contains(names[i])) continue;
            var mark = Ui.Text("weak", "CaptionSecondaryTextStyle");
            mark.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(mark, i);
            Grid.SetColumn(mark, 1);
            rows.Children.Add(mark);
        }
        var list = new ScrollViewer { Content = rows, MaxHeight = Ui.Double("DialogWidth") / 2, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, label + ": " + string.Join(", ", names));
        return new StackPanel { Spacing = Ui.Double("Space4"), Children = { Ui.Text(label, "CaptionSecondaryTextStyle"), list } };
    }

    internal static string KindLabel(string kind) => kind switch
    {
        "kex" => "key exchange",
        "cipher" => "ciphers",
        "mac" => "MACs",
        "hostKey" or "host_key" => "host keys",
        _ => kind,
    };
}
