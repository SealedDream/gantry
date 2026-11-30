using Bastion.Shell.Interop;

namespace Bastion.Shell;

/// <summary>
/// CRED-PICK: the rows of a credential picker that match what the user typed. Row 0 ("Inherit" / "None") always stays,
/// and so does the current choice, so the selection never vanishes from the list. A credential matches when its name or
/// username contains the text (case-insensitive). Same rules as Native Mac's <c>CredentialPickerGroup.filtered</c>.
/// </summary>
internal static class CredentialFilter
{
    /// <summary>Indexes into <paramref name="ids"/> to show, in order.</summary>
    public static List<int> Rows(IReadOnlyList<string?> ids, IReadOnlyList<string> labels, IReadOnlyList<CredentialDto> credentials, string? query, string? keep)
    {
        var q = query?.Trim() ?? "";
        var rows = new List<int>();
        for (var i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            if (i == 0 || q.Length == 0 || id == keep) { rows.Add(i); continue; }
            var c = credentials.FirstOrDefault(x => x.Id == id);
            if (Has(labels[i], q) || (c is not null && Has(c.Username, q))) rows.Add(i);
        }
        return rows;
    }

    /// <summary>The shown row Enter picks: the first credential after row 0 that is not the current choice, else the
    /// current choice; null when only row 0 is shown.</summary>
    public static int? FirstMatch(IReadOnlyList<string?> ids, IReadOnlyList<int> shown, string? keep)
    {
        int? fallback = null;
        for (var row = 1; row < shown.Count; row++)
        {
            if (ids[shown[row]] != keep) return row;
            fallback ??= row;
        }
        return fallback;
    }

    private static bool Has(string text, string q) => text.Contains(q, StringComparison.CurrentCultureIgnoreCase);
}
