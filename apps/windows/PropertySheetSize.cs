namespace Bastion.Shell;

/// <summary>
/// How big the Properties sheet is (WIN-PROPS-REDESIGN, owner 2026-11-28). It follows the room the window gives it, in
/// the window's logical units, so the app zoom and the display scale are already in the numbers: about three quarters of
/// the window, never smaller than what keeps every control usable at 150 % on a 1366×768 screen, never giant on a 4K or
/// ultrawide one, and never larger than the room itself (minus the dialog margin). Pure, so the unit test can check it.
/// </summary>
internal static class PropertySheetSize
{
    /// <summary>Share of the room's width and height the sheet takes before the clamps.</summary>
    public const double WidthShare = 0.78;
    public const double HeightShare = 0.82;

    /// <summary>Usable at 150 % on 1366×768 (about 910×470 logical once the title bar is off).</summary>
    public const double MinWidth = 640;
    public const double MinHeight = 420;

    /// <summary>Two comfortable columns and no more: past this the rows only get emptier.</summary>
    public const double MaxWidth = 1120;
    public const double MaxHeight = 820;

    /// <summary>Below this sheet width the two columns become one.</summary>
    public const double TwoColumnMinWidth = 860;

    /// <summary>The dialog's outer margin on each side (DialogOuterMargin).</summary>
    public const double Margin = 16;

    /// <summary>The sheet's width and height for a room of <paramref name="roomWidth"/>×<paramref name="roomHeight"/>.
    /// A room smaller than the minimum wins over the minimum: the sheet never spills out of the window.</summary>
    /// <paramref name="topMargin"/> is the card's top margin: at least <see cref="Margin"/>, more where the caption band
    /// needs it (MainWindow.ClearOfCaption); the bottom margin is <see cref="Margin"/>.
    public static (double Width, double Height) For(double roomWidth, double roomHeight, double topMargin = Margin)
    {
        var w = Fit(roomWidth * WidthShare, MinWidth, MaxWidth, roomWidth - 2 * Margin);
        var h = Fit(roomHeight * HeightShare, MinHeight, MaxHeight, roomHeight - Math.Max(Margin, topMargin) - Margin);
        return (w, h);
    }

    /// <summary>One or two field columns for a sheet this wide.</summary>
    public static int Columns(double sheetWidth) => sheetWidth >= TwoColumnMinWidth ? 2 : 1;

    private static double Fit(double wanted, double min, double max, double room)
    {
        var v = Math.Clamp(wanted, min, max);
        return room > 0 ? Math.Min(v, room) : v;
    }
}
