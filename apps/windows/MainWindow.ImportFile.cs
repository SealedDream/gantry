using System.Runtime.InteropServices;
using System.Text.Json;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell.Interop
{
/// <summary>What <c>bastion_library_import_file_json</c> added: the new folder, the detected format, and what it left out.</summary>
public sealed record ImportFileDto(string Folder, string Format, int Connections, List<string> Skipped);

internal static class ImportFileNative
{
    [DllImport("bastion_cabi", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr bastion_library_import_file_json(IntPtr lib, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr err);
}
}

namespace Bastion.Shell
{

// File › Import Connections: CSV, .rdp, PuTTY sessions (.reg), Royal TS (.json), RDCMan (.rdg) and mRemoteNG (.xml), parsed by the core. Each
// file lands in its own new folder, so an import never mixes into existing folders; passwords are never read.
public sealed partial class MainWindow
{
    private static readonly string[] ImportFileTypes = [".csv", ".rdp", ".reg", ".json", ".rdg", ".xml"];

    private void ImportFile_Click(object sender, RoutedEventArgs e) => _ = ImportConnectionsAsync();

    internal async Task ImportConnectionsAsync()
    {
        if (_modal is not null) return;
        if (TestHooks.ImportPath is { } scripted) { await ImportConnectionsFromAsync(scripted); return; }
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var t in ImportFileTypes) picker.FileTypeFilter.Add(t);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (await picker.PickSingleFileAsync() is not { } file) return;
        await ImportConnectionsFromAsync(file.Path);
    }

    /// <summary>Import one file, save, select the new folder and say what came in and what was left out.</summary>
    internal async Task<ImportFileDto?> ImportConnectionsFromAsync(string path)
    {
        ImportFileDto result;
        try
        {
            result = _library.ImportFile(path);
        }
        catch (BastionException ex)
        {
            await ShowModal("Could not import " + Path.GetFileName(path), CodedErrorText("APP", ex.Message), primary: "OK", cancel: null);
            return null;
        }
        ReloadThenSave(result.Folder);
        var summary = $"{result.Connections} {(result.Connections == 1 ? "connection" : "connections")} imported from {result.Format}.";
        Announce(summary);
        await ShowModal("Import finished", ImportSummaryBody(summary, result.Skipped), primary: "OK", cancel: null);
        return result;
    }

    /// <summary>
    /// Design audit U52: the summary line, then what was left out grouped by reason (each "name: reason" from the
    /// core), names one per line, in a scroll area so a long list keeps OK on screen.
    /// </summary>
    private static StackPanel ImportSummaryBody(string summary, IReadOnlyList<string> skipped)
    {
        var text = Ui.Text(summary, "BodyTextStyle");
        text.TextWrapping = TextWrapping.Wrap;
        var panel = new StackPanel { Spacing = Ui.Double("Space8"), Children = { text } };
        if (skipped.Count == 0) return panel;
        panel.Children.Add(Ui.Text($"Left out ({skipped.Count})", "BodyStrongTextStyle"));
        var groups = new StackPanel { Spacing = Ui.Double("Space12") };
        foreach (var g in skipped.Select(SplitSkipped).GroupBy(x => x.Reason))
        {
            var reason = Ui.Text(g.Key, "CaptionSecondaryTextStyle");
            reason.TextWrapping = TextWrapping.Wrap;
            var names = Ui.Text(string.Join("\n", g.Select(x => x.Name)), "BodyTextStyle");
            names.TextWrapping = TextWrapping.Wrap;
            names.IsTextSelectionEnabled = true;
            groups.Children.Add(new StackPanel { Spacing = Ui.Double("Space4"), Children = { reason, names } });
        }
        var scroll = new ScrollViewer { Content = groups, MaxHeight = Ui.Double("DialogWidth") / 2, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(scroll, "Left out: " + string.Join("; ", skipped));
        panel.Children.Add(scroll);
        return panel;
    }

    /// <summary>"dc01: password not imported" → (dc01, password not imported); a line with no reason keeps it whole.</summary>
    private static (string Name, string Reason) SplitSkipped(string line)
    {
        var at = line.IndexOf(": ", StringComparison.Ordinal);
        return at > 0 ? (line[..at], line[(at + 2)..]) : (line, "Other");
    }
}
}
