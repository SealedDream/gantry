namespace Bastion.Shell;

/// <summary>
/// Design audit U90: a plugin confirmation of kind <c>other</c> that opens with a short question ("Suspend web?") uses
/// that question as its title and its verb as the button, instead of "Confirm" / "Confirm". No WinUI here, so the unit
/// test runs anywhere. Mac: PluginViewModel.Confirm (same rules).
/// </summary>
internal static class ConfirmWording
{
    /// <summary>Longest question used as a title; a longer one stays in the body under "Confirm".</summary>
    internal const int MaxTitle = 80;
    /// <summary>Longest verb used on the button.</summary>
    internal const int MaxVerb = 24;
    private static readonly string[] Particles = ["down", "off", "on", "up", "out", "back"];

    /// <summary>The opening question including its "?", or null when the text does not open with a short one.</summary>
    internal static string? Question(string text)
    {
        var t = text.TrimStart();
        var end = t.IndexOf('?');
        if (end <= 0 || end + 1 > MaxTitle || t[..end].Contains('\n') || t[..end].Contains(". ")) return null;
        return t[..(end + 1)];
    }

    /// <summary>The question's verb in title case: its first word, with a following particle ("Shut Down", "Power Off").</summary>
    internal static string? Verb(string text)
    {
        if (Question(text) is not { } q) return null;
        var words = q.TrimEnd('?').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        var verb = Title(words[0]);
        if (words.Length > 2 && Particles.Contains(words[1].ToLowerInvariant())) verb += " " + Title(words[1]);
        return verb.Length <= MaxVerb ? verb : null;
    }

    private static string Title(string w) => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..];
}
