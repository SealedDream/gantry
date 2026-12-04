using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;

namespace Bastion.Shell.Interop;

/// <summary>
/// V13-HELLO-KEY: Gantry's Windows Hello credential (<see cref="KeyCredentialManager"/>, an RSA-2048 key in the
/// Microsoft Passport KSP, TPM-backed where the PC has a TPM). Every signature needs face, fingerprint or PIN.
/// The core derives the key that releases a document from the signature, so a Hello prompt the user did not pass
/// releases nothing (a consent-only prompt was rejected). Signatures are deterministic (PKCS#1 v1.5).
/// </summary>
internal static class HelloKey
{
    /// <summary>One credential per Windows user; Windows stores it per app identity and user.</summary>
    public static string CredentialName => TestHooks.HelloKeyName ?? "Gantry library key";

    public enum Outcome { Signed, Canceled, NotFound, Unavailable, Failed }

    public static async Task<bool> IsSupportedAsync()
    {
        try { return await KeyCredentialManager.IsSupportedAsync(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"hello key supported: 0x{ex.HResult:X8}"); return false; }
    }

    /// <summary>Sign with the existing credential. <c>NotFound</c>: Hello was reset or the credential deleted.</summary>
    public static async Task<(Outcome, byte[]?)> SignAsync(byte[] challenge)
    {
        var open = await KeyCredentialManager.OpenAsync(CredentialName);
        if (open.Status != KeyCredentialStatus.Success) return (Map(open.Status), null);
        return await SignWith(open.Credential, challenge);
    }

    /// <summary>Create a new credential (replacing any old one), then sign. Shows the Hello prompt.</summary>
    public static async Task<(Outcome, byte[]?)> CreateAndSignAsync(byte[] challenge)
    {
        var made = await WithForeground(KeyCredentialManager.RequestCreateAsync(CredentialName, KeyCredentialCreationOption.ReplaceExisting).AsTask());
        if (made.Status != KeyCredentialStatus.Success) return (Map(made.Status), null);
        return await SignWith(made.Credential, challenge);
    }

    private static async Task<(Outcome, byte[]?)> SignWith(KeyCredential credential, byte[] challenge)
    {
        var signed = await WithForeground(credential.RequestSignAsync(CryptographicBuffer.CreateFromByteArray(challenge)).AsTask());
        if (signed.Status != KeyCredentialStatus.Success) return (Map(signed.Status), null);
        CryptographicBuffer.CopyToByteArray(signed.Result, out var sig);
        return (Outcome.Signed, sig);
    }

    private static Outcome Map(KeyCredentialStatus s) => s switch
    {
        KeyCredentialStatus.UserCanceled => Outcome.Canceled,
        KeyCredentialStatus.NotFound => Outcome.NotFound,
        KeyCredentialStatus.SecurityDeviceLocked => Outcome.Failed,
        KeyCredentialStatus.UserPrefersPassword => Outcome.Canceled,
        _ => Outcome.Failed,
    };

    /// <summary>
    /// KeyCredentialManager has no window-owner API for desktop apps, so its dialog can open behind Gantry. While the
    /// operation runs, bring the system's Hello dialog ("Credential Dialog Xaml Host") to the front once it exists.
    /// </summary>
    private static async Task<T> WithForeground<T>(Task<T> op)
    {
        for (var i = 0; i < 30 && !op.IsCompleted; i++)
        {
            var dialog = FindWindow("Credential Dialog Xaml Host", null);
            if (dialog != IntPtr.Zero) { SetForegroundWindow(dialog); break; }
            await Task.WhenAny(op, Task.Delay(100));
        }
        return await op;
    }

    /// <summary>Overwrite a signature once it has been handed to the core.</summary>
    public static void Wipe(byte[]? bytes)
    {
        if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
