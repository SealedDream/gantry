using System;
using System.IO;
using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

// 1.1: recovery when this device has no key for the Personal library (LibraryRecovery.cs). One line says why, then:
// open another file, start a new empty library (the old file is renamed aside, never deleted), or quit.
public sealed partial class MainWindow
{
    private FrameworkElement LibraryRecoveryPanel(App app)
    {
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed };
        var openOther = RecoveryButton("Open Another File…", "RecoveryOpenOther", "AccentButtonStyle");
        var startNew = RecoveryButton("Start New Library", "RecoveryStartNew", null);
        var quit = RecoveryButton("Quit", "RecoveryQuit", null);
        ToolTipService.SetToolTip(startNew, $"Your current file is kept, renamed, in {Path.GetDirectoryName(PersonalDocument.ChosenPath)}.");

        void Fail(string what, Exception ex)
        {
            status.Text = what + ": " + ex.Message;
            status.Visibility = Visibility.Visible;
            AppLog.Error($"Library recovery: {what}: {ex}");
        }
        openOther.Click += async (_, _) =>
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                picker.FileTypeFilter.Add(".gantry");
                picker.FileTypeFilter.Add(".bastion"); // files made before the rename
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                if (await picker.PickSingleFileAsync() is { } file) app.Reopen(file.Path);
            }
            catch (Exception ex) { Fail("Could not open that file", ex); }
        };
        startNew.Click += (_, _) =>
        {
            try
            {
                var aside = LibraryRecovery.MoveAside(PersonalDocument.ChosenPath);
                AppLog.Info($"Library recovery: old Personal kept at {aside ?? "(none)"}");
                app.Reopen(null);
            }
            catch (Exception ex) { Fail("Could not start a new library", ex); }
        };
        quit.Click += (_, _) => app.Exit();

        var panel = new StackPanel { Spacing = Ui.Double("Space12"), Margin = new Thickness(24), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock
        {
            Text = "Gantry can't open your library: this computer has no key for it.",
            Style = Ui.Style("BodyStrongTextStyle"),
            TextWrapping = TextWrapping.Wrap,
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8") };
        row.Children.Add(openOther);
        row.Children.Add(startNew);
        row.Children.Add(quit);
        panel.Children.Add(row);
        panel.Children.Add(status);
        return panel;
    }

    private static Button RecoveryButton(string text, string id, string? style)
    {
        var b = new Button { Content = text };
        if (style is not null) b.Style = Ui.Style(style);
        AutomationProperties.SetAutomationId(b, id);
        return b;
    }
}
