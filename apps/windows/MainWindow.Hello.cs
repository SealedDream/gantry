using Bastion.Shell.Interop;
using Windows.Security.Credentials.UI;

namespace Bastion.Shell;

// Windows Hello (V13-HELLO-KEY, owner 2026-12-03). Hello is always key-bound: Gantry's Hello credential signs a challenge
// and the core derives the key that releases a library from the signature. The old consent-only vault gate
// ("Require Windows Hello to open the vault") is gone; Hello is turned on per library and needs its password.
public sealed partial class MainWindow
{
    /// <summary>The unlock sheet's Hello opened a library since the last lock (kept for the sheet's cancel path).</summary>
    private bool _helloConfirmed;

    /// <summary>
    /// Libraries (document id, or "personal") whose Hello key no longer opens them this launch (Hello reset, other
    /// credential). Their Hello switch reads off, so turning it on binds a new key after the password opened them.
    /// </summary>
    internal static readonly HashSet<string> StaleHello = [];

    private const string HelloResetMessage = "Windows Hello was reset on this PC, so it is off for this library. Type the password, then turn Windows Hello on again.";

    /// <summary>Open the vault for <see cref="Credentials"/>.</summary>
    private CredentialStore OpenVault() =>
        // The vault inside Personal.bastion when Personal is a document (no OS prompt, owner points 14, 20).
        App.Personal is { } doc ? doc.Vault() : CredentialStore.Open(CredentialStore.PathFor(_personal.Path));

    /// <summary>Kept for its callers: there is no consent gate any more, a locked library asks for its own unlock.</summary>
    private static Task<bool> ConfirmVaultOpenAsync() => Task.FromResult(true);

    /// <summary>What one Windows Hello prompt ended with. <c>Canceled</c> is the user's choice and shows no error.</summary>
    private enum HelloOutcome { Verified, Canceled, Unavailable, Failed }

    /// <summary>A Windows Hello prompt is on screen: a second click never stacks another one.</summary>
    private bool _helloAsking;

    /// <summary>One Windows Hello prompt; the outcome comes from the result code, never from message text.</summary>
    private async Task<(HelloOutcome Outcome, string Message)> AskHelloAsync(string prompt)
    {
        if (_helloAsking) return (HelloOutcome.Canceled, "");
        _helloAsking = true;
        try
        {
            TestHooks.TraceHelloPrompt();
            if (TestHooks.HelloMock is { } mock) return MockHello(mock);
            var available = await UserConsentVerifier.CheckAvailabilityAsync();
            TestHooks.TraceHello("hello-available " + available);
            if (available != UserConsentVerifierAvailability.Available)
                return (HelloOutcome.Unavailable, $"Windows Hello is not available ({available}). Set it up in Windows Settings › Accounts › Sign-in options, or turn off \"Require Windows Hello to open the vault\".");
            TestHooks.TraceHello("hello-ask");
            var result = await HelloInterop.RequestForWindowAsync(Hwnd, prompt);
            TestHooks.TraceHello("hello-result " + result);
            return result switch
            {
                UserConsentVerificationResult.Verified => (HelloOutcome.Verified, ""),
                UserConsentVerificationResult.Canceled => (HelloOutcome.Canceled, ""),
                _ => (HelloOutcome.Failed, $"Windows Hello did not confirm you ({result}). It stays locked."),
            };
        }
        catch (Exception ex)
        {
            // Any failure of the WinRT call (COM, access, or a projection/cast error in the AOT build) ends this prompt
            // with a message on the card; a fire-and-forget caller would otherwise lose it and leave the card waiting.
            TestHooks.TraceHello($"hello-result {ex.GetType().Name} 0x{ex.HResult:X8}");
            System.Diagnostics.Debug.WriteLine($"hello ask: {ex}");
            return (HelloOutcome.Failed, "Windows Hello could not be asked.");
        }
        finally { _helloAsking = false; }
    }

    /// <summary>Test builds only (BASTION_UITEST_HELLO). A mocked answer never proves the real Windows Hello prompt.</summary>
    private static (HelloOutcome, string) MockHello(string mock) => mock switch
    {
        "verified" => (HelloOutcome.Verified, ""),
        "canceled" => (HelloOutcome.Canceled, ""),
        "unavailable" => (HelloOutcome.Unavailable, "Windows Hello is not available (mock)."),
        _ => (HelloOutcome.Failed, "Windows Hello did not confirm you (mock). It stays locked."),
    };

    /// <summary>
    /// The unlock sheet's Windows Hello (V13-HELLO-KEY): Gantry's Hello credential signs the core's challenge and the
    /// core derives the key that releases the document from that signature; a prompt alone releases nothing. A pre-1.3
    /// DPAPI key opens once through the old prompt and is re-bound to the Hello key at once (one-time migration).
    /// Returns null when unlocked; "" when cancelled (no error); otherwise the reason to show on the sheet.
    /// </summary>
    private async Task<string?> UnlockDocumentWithHelloAsync(DocumentClient doc)
    {
        if (_helloAsking) return "";
        HelloChallengeDto challenge;
        try { challenge = doc.HelloChallenge(false); }
        catch (BastionException ex) { return ex.Message + " Type the password instead."; }
        // Review M3: once bound to Hello, a missing .hello file never falls back to the consent-only DPAPI prompt.
        if (!challenge.DocumentKey && challenge.Bound) { StaleHello.Add(doc.Info.Id); return HelloResetMessage; }
        if (!challenge.DocumentKey) return await MigrateLegacyHelloAsync(doc);
        var (outcome, sig) = await SignHelloAsync(Convert.FromBase64String(challenge.Challenge), create: false);
        try
        {
            if (outcome == HelloKey.Outcome.Canceled) return "";
            if (outcome == HelloKey.Outcome.NotFound) { StaleHello.Add(doc.Info.Id); return HelloResetMessage; }
            if (outcome != HelloKey.Outcome.Signed || sig is null) return "Windows Hello did not confirm you. Type the password instead.";
            if (!doc.Info.Locked) { _helloConfirmed = true; return null; }
            try { doc.UnlockWithHelloKey(sig); }
            catch (BastionException)
            {
                TestHooks.TraceHello("hello-unlock failed");
                StaleHello.Add(doc.Info.Id);
                return HelloResetMessage;
            }
        }
        finally { HelloKey.Wipe(sig); }
        TestHooks.TraceHello("hello-unlock ok");
        _helloConfirmed = true;
        return null;
    }

    /// <summary>Pre-1.3 document: DPAPI key behind a consent prompt. Open it this once, then bind it to the Hello key.</summary>
    private async Task<string?> MigrateLegacyHelloAsync(DocumentClient doc)
    {
        if (!doc.Info.Biometric) return "Windows Hello is not on for this library. Type the password.";
        var (outcome, message) = await AskHelloAsync($"Gantry wants to unlock {doc.Info.Name}.");
        if (outcome == HelloOutcome.Canceled) return "";
        if (outcome != HelloOutcome.Verified) return message + " Type the password instead.";
        if (doc.Info.Locked)
        {
            try { doc.UnlockWithHello(); }
            catch (BastionException ex) { return ex.Message + " Type the password instead."; }
        }
        _helloConfirmed = true;
        TestHooks.TraceHello("hello-unlock legacy");
        var why = await EnableHelloKeyAsync(doc);
        if (why is { Length: > 0 }) Announce("Opened. " + why);
        return null;
    }

    /// <summary>
    /// Bind Windows Hello to this unlocked, protected document: sign with the existing credential, or create one when
    /// there is none (or Hello was reset). Returns null when on, "" when cancelled, otherwise why not.
    /// </summary>
    private Task<string?> EnableHelloKeyAsync(DocumentClient doc) =>
        EnableHelloKeyAsync(doc.Info.Id, doc.HelloChallenge, doc.EnableHelloKey, save: () => { if (doc.Info.Path is not null) doc.Save(); });

    /// <summary>The enrol flow for a document or Personal: <paramref name="challengeFor"/>(fresh), then <paramref name="enable"/>(salt, sig).</summary>
    private async Task<string?> EnableHelloKeyAsync(string id, Func<bool, HelloChallengeDto> challengeFor, Action<byte[], byte[]> enable, Action? save)
    {
        if (_helloAsking) return "";
        try
        {
            var challenge = challengeFor(false);
            var (outcome, sig) = challenge.Enrolled ? await SignHelloAsync(Convert.FromBase64String(challenge.Challenge), create: false) : (HelloKey.Outcome.NotFound, null);
            if (outcome == HelloKey.Outcome.NotFound)
            {
                challenge = challengeFor(true);
                (outcome, sig) = await SignHelloAsync(Convert.FromBase64String(challenge.Challenge), create: true);
            }
            try
            {
                if (outcome == HelloKey.Outcome.Canceled) return "";
                if (outcome == HelloKey.Outcome.Unavailable) return "Windows Hello is not set up. Set it up in Windows Settings › Accounts › Sign-in options.";
                if (outcome != HelloKey.Outcome.Signed || sig is null) return "Windows Hello did not confirm you, so it stays off.";
                enable(Convert.FromBase64String(challenge.Salt), sig);
                save?.Invoke();
                StaleHello.Remove(id);
                TestHooks.TraceHello("hello-key on");
                return null;
            }
            finally { HelloKey.Wipe(sig); }
        }
        catch (BastionException ex) { return ex.Message; }
    }

    /// <summary>
    /// Review M1: "Reset Windows Hello Key" revokes the current key (a signature may have leaked). A new credential and
    /// salt make a new seal; every open, unlocked library with Hello on is wrapped again under it. Locked ones keep
    /// their old wrap, which no longer opens: they take the password once, then Hello can be turned on again.
    /// </summary>
    private async Task ResetHelloKeyAsync()
    {
        var bound = _documents.Where(d => !d.Info.Locked && d.Info.Protected && SafeChallenge(d.HelloChallenge)?.DocumentKey == true).ToList();
        var personal = App.Personal is { } p && !p.Info().Locked && SafeChallenge(p.HelloChallenge)?.DocumentKey == true ? p : null;
        if (bound.Count == 0 && personal is null) { Announce("No open library uses Windows Hello"); return; }
        if (!await ShowModal("Reset Windows Hello key", Ui.Text("Gantry makes a new Windows Hello key and binds the open libraries to it. Locked libraries need their password once.", "BodyTextStyle"), primary: "Reset", cancel: "Cancel")) return;
        Func<bool, HelloChallengeDto> first = personal is not null ? personal.HelloChallenge : bound[0].HelloChallenge;
        var challenge = first(true);
        var (outcome, sig) = await SignHelloAsync(Convert.FromBase64String(challenge.Challenge), create: true);
        try
        {
            if (outcome != HelloKey.Outcome.Signed || sig is null) { Announce(outcome == HelloKey.Outcome.Canceled ? "Windows Hello key not reset" : "Windows Hello did not confirm you; the key was not reset"); return; }
            var salt = Convert.FromBase64String(challenge.Salt);
            var failed = 0;
            foreach (var doc in bound)
            {
                try { doc.EnableHelloKey(salt, sig); if (doc.Info.Path is not null) doc.Save(); StaleHello.Remove(doc.Info.Id); }
                catch (BastionException ex) { failed++; AppLog.Error($"hello reset {doc.Info.Name}: {ex.Message}"); }
            }
            if (personal is not null)
            {
                try { personal.EnableHelloKey(salt, sig); StaleHello.Remove(PersonalHelloId); }
                catch (BastionException ex) { failed++; AppLog.Error($"hello reset Personal: {ex.Message}"); }
            }
            TestHooks.TraceHello("hello-key reset");
            Announce(failed == 0 ? "Windows Hello key reset" : $"Windows Hello key reset; {failed} libraries need Windows Hello turned on again");
        }
        finally { HelloKey.Wipe(sig); }
    }

    private static HelloChallengeDto? SafeChallenge(Func<bool, HelloChallengeDto> get)
    {
        try { return get(false); }
        catch (BastionException) { return null; }
    }

    /// <summary>One Hello signature (one prompt). Test builds may mock it; a mocked signature never proves Windows Hello.</summary>
    private async Task<(HelloKey.Outcome, byte[]?)> SignHelloAsync(byte[] challenge, bool create)
    {
        if (_helloAsking) return (HelloKey.Outcome.Canceled, null);
        _helloAsking = true;
        try
        {
            TestHooks.TraceHelloPrompt();
            if (TestHooks.HelloMock is { } mock) return MockSignature(mock);
            if (!await HelloKey.IsSupportedAsync()) return (HelloKey.Outcome.Unavailable, null);
            TestHooks.TraceHello(create ? "hello-key create" : "hello-key sign");
            var r = create ? await HelloKey.CreateAndSignAsync(challenge) : await HelloKey.SignAsync(challenge);
            TestHooks.TraceHello("hello-key result " + r.Item1);
            return r;
        }
        catch (Exception ex)
        {
            TestHooks.TraceHello($"hello-key result {ex.GetType().Name} 0x{ex.HResult:X8}");
            System.Diagnostics.Debug.WriteLine($"hello key: {ex}");
            return (HelloKey.Outcome.Failed, null);
        }
        finally { _helloAsking = false; }
    }

    /// <summary>"reset-once": the first signature finds no credential (Hello was reset), later ones sign (test builds only).</summary>
    private static int _mockSignatures;

    private static (HelloKey.Outcome, byte[]?) MockSignature(string mock) => mock switch
    {
        "verified" => (HelloKey.Outcome.Signed, Enumerable.Repeat((byte)0x5A, 256).ToArray()),
        "reset-once" => _mockSignatures++ == 0 ? (HelloKey.Outcome.NotFound, null) : (HelloKey.Outcome.Signed, Enumerable.Repeat((byte)0x5A, 256).ToArray()),
        "canceled" => (HelloKey.Outcome.Canceled, null),
        "unavailable" => (HelloKey.Outcome.Unavailable, null),
        _ => (HelloKey.Outcome.Failed, null),
    };
}
