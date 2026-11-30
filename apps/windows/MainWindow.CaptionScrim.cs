using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;

namespace Bastion.Shell;

// The system draws the caption buttons (minimise, maximise, close) above the window's content, so the dialog scrim
// cannot cover them; they stayed at full brightness beside a dimmed window (Folder Logins, q-w3). While a dialog is
// open their background takes the scrim laid over it, and gets its own colour back when the dialog closes.
public sealed partial class MainWindow
{
    private Windows.UI.Color? _captionUndimmed;

    private void DimCaptionButtons(bool on)
    {
        try
        {
            if (IsGated || !AppWindowTitleBar.IsCustomizationSupported()) return;
            var bar = AppWindow.TitleBar;
            if (on)
            {
                if (_captionUndimmed is not null || Ui.Brush(RootGrid, "ScrimBrush") is not SolidColorBrush scrim) return;
                var under = bar.ButtonBackgroundColor ?? bar.BackgroundColor ?? Microsoft.UI.Colors.Transparent;
                _captionUndimmed = under;
                bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Over(scrim.Color, under);
            }
            else if (_captionUndimmed is { } was)
            {
                bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = was;
                _captionUndimmed = null;
            }
        }
        catch
        {
            // Title bar colours are cosmetic; a failure leaves the buttons as they were.
        }
    }

    /// <summary><paramref name="top"/> (with its alpha) laid over an opaque <paramref name="under"/>.</summary>
    private static Windows.UI.Color Over(Windows.UI.Color top, Windows.UI.Color under)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte u) => (byte)Math.Round(t * a + u * (1 - a));
        return Windows.UI.Color.FromArgb(255, Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }
}
