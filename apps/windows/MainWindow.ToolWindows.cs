using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace Bastion.Shell;

// The managers the Mac opens in windows of their own (CredentialManager.swift; HostCAManager.swift, "Host Certificate
// Authorities"): Credential Manager and Host CAs. One window each; opening one again brings it forward with a fresh page.
// Dialogs opened from a manager show over that window, as the Settings window's do (MainWindow.Settings.cs).
public sealed partial class MainWindow
{
    internal const string CredentialsWindowId = "credentials";

    /// <summary>Opening sizes in DIPs: the Mac windows' default sizes, rounded.</summary>
    private static readonly Size CredentialsWindowSize = new(820, 600);

    private readonly Dictionary<string, ToolWindow> _toolWindows = [];

    /// <summary>The window the open dialog is on, when it is not the main window (Settings or a manager).</summary>
    private IModalWindow? _modalWindow;

    private bool ToolWindowOpen(string id) => _toolWindows.ContainsKey(id);

    internal FrameworkElement? ToolRootForSnapshot(string id) => _toolWindows.TryGetValue(id, out var w) ? w.Root : null;

    /// <summary>Show (or refresh) a manager's window. A refresh while it is closed does nothing.</summary>
    private void ShowToolWindow(string id, string title, Size openSize, UIElement content, FrameworkElement? actions, bool open = true)
    {
        if (!_toolWindows.TryGetValue(id, out var w))
        {
            if (!open) return;
            w = new ToolWindow(title, id == CredentialsWindowId ? "CredentialManagerWindow" : "HostCasWindow", openSize, RootGrid.RequestedTheme, Modal_KeyDown, () =>
            {
                if (_modal is not null) return false;
                CloseToolWindow(id);
                return true;
            });
            w.SetZoom(ZoomPercent / (double)ActualSizePercent);
            var scale = Math.Max(96u, GetDpiForWindow(Hwnd)) / 96.0;
            w.PlaceOver(new Windows.Graphics.RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height), scale);
            var opened = w;
            w.Closed += (_, _) => { if (_toolWindows.TryGetValue(id, out var cur) && ReferenceEquals(cur, opened)) _toolWindows.Remove(id); };
            _toolWindows[id] = w;
        }
        w.Show(content, actions);
        if (!open) return;
        if (_demo) w.AppWindow.Show(activateWindow: false); // snapshot runs never take the shared desktop's foreground
        else w.Activate();
    }

    internal void CloseToolWindow(string id)
    {
        if (!_toolWindows.Remove(id, out var w)) return;
        w.Close();
    }

    /// <summary>Theme and zoom changes reach every manager window (called with the Settings window's).</summary>
    private void SetToolWindowsTheme(ElementTheme theme)
    {
        foreach (var w in _toolWindows.Values) w.SetTheme(theme);
    }

    private void SetToolWindowsZoom(double zoom)
    {
        foreach (var w in _toolWindows.Values) w.SetZoom(zoom);
    }

    /// <summary>Show a dialog opened from a manager over that manager's window; without it, over the main window.</summary>
    private Task OverToolAsync(string id, Func<Task> show) =>
        _toolWindows.TryGetValue(id, out var w) ? OverWindowAsync(w, show) : show();

    /// <summary>Move the main window's dialog surface onto <paramref name="w"/> while the dialog is up, then back.</summary>
    private async Task OverWindowAsync(IModalWindow w, Func<Task> show)
    {
        if (_modal is not null || _modalWindow is not null) { await show(); return; }
        var index = RootGrid.Children.IndexOf(ModalHost);
        RootGrid.Children.Remove(ModalHost);
        w.HostModal(ModalHost);
        _modalWindow = w;
        try { await show(); }
        finally
        {
            _modalWindow = null;
            w.ReleaseModal(ModalHost);
            RootGrid.Children.Insert(Math.Min(Math.Max(0, index), RootGrid.Children.Count), ModalHost);
        }
    }

    // ---- Host certificate authorities ----

    // Parity row 53: an in-window sheet with the add form inline, as the Mac (HostCAManager.swift), not a window of its own.
    internal void OpenHostCas()
    {
        _pageKind = "hostcas";
        ShowHostCasSheet();
    }
}
