namespace Bastion.Shell;

/// <summary>
/// WIN-SPEED-CTRLF: when a change of the search box needs a new filter pass. Esc (and the other places that clear the
/// search) set the text and run their pass at once; the box's TextChanged arrives after that and used to start the
/// debounce again, so a second pass ran over the same query 120 ms later. That pass changed nothing on screen, so its
/// first-frame trace waited for the next frame anything drew (the next Ctrl+F, about half a second later), and every
/// clear of the box cost a filter pass, a rebind and a credentials refresh for nothing.
/// </summary>
internal static class SearchQuery
{
    /// <summary>The query the filter uses for <paramref name="text"/>: trimmed, never null.</summary>
    public static string Normalize(string? text) => (text ?? "").Trim();

    /// <summary>True when the box's <paramref name="text"/> asks for other rows than the pass already shown for
    /// <paramref name="applied"/>: typing, deleting or pasting. False after a clear that already ran its pass, or a
    /// change of blanks only.</summary>
    public static bool NeedsPass(string? text, string applied) => Normalize(text) != applied;
}
