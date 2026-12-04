namespace Bastion.Shell;

/// <summary>
/// V13-B1: whether a dialog opening now continues one that just closed (the connect sheet, then the host-key prompt a
/// moment later). Such a dialog skips the entrance motion, so the change reads as one dialog, not a new one jumping in.
/// </summary>
internal static class ModalChain
{
    /// <summary>The longest gap, in milliseconds, between a dialog closing and the next opening that still counts as one.</summary>
    internal const long WindowMs = 400;

    /// <param name="closedAt">Tick count (ms) when the last dialog closed; 0 when none has.</param>
    /// <param name="now">Tick count (ms) now.</param>
    internal static bool Follows(long closedAt, long now) => closedAt > 0 && now >= closedAt && now - closedAt <= WindowMs;
}
