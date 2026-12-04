using System;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Bastion.Shell.Interop;

/// <summary>What the Windows Hello credential signs (V13-HELLO-KEY). Salt and challenge are base64.
/// <c>DocumentKey</c> false with <c>Info.Biometric</c> means a pre-1.3 DPAPI key that migrates on the next Hello unlock.</summary>
public sealed record HelloChallengeDto(bool Enrolled, string Salt, string Challenge, bool DocumentKey, bool Bound = false);

/// <summary>P/Invoke for the key-bound Windows Hello exports in core-cabi/src/documents.rs (ABI 156).</summary>
internal static class DocumentHelloNative
{
    private const string Lib = "bastion_cabi";

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr bastion_document_hello_challenge_json(IntPtr d, int fresh, out IntPtr err);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int bastion_document_hello_enable(IntPtr d, byte[] salt, nuint saltLen, byte[] sig, nuint sigLen, out IntPtr err);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int bastion_document_unlock_hello(IntPtr d, byte[] sig, nuint sigLen, out IntPtr err);
}

public sealed partial class DocumentClient
{
    private static readonly JsonSerializerOptions HelloJson = new() { TypeInfoResolver = AotJson.Resolver, PropertyNameCaseInsensitive = true };

    /// <summary>The challenge to sign; <paramref name="fresh"/> for a newly created Hello credential.</summary>
    public HelloChallengeDto HelloChallenge(bool fresh) =>
        JsonSerializer.Deserialize(LibraryClient.TakeString(DocumentHelloNative.bastion_document_hello_challenge_json(Live, fresh ? 1 : 0, out var err), err), HelloJson.Info<HelloChallengeDto>())
        ?? throw new BastionException("Windows Hello challenge is missing");

    /// <summary>Bind Hello unlock to <paramref name="signature"/>. The caller zeroes the signature afterwards.</summary>
    public void EnableHelloKey(byte[] salt, byte[] signature) =>
        Ok(DocumentHelloNative.bastion_document_hello_enable(Live, salt, (nuint)salt.Length, signature, (nuint)signature.Length, out var err), err, "could not turn on Windows Hello");

    /// <summary>Unlock with a Hello signature. The caller zeroes the signature afterwards.</summary>
    public void UnlockWithHelloKey(byte[] signature) =>
        Ok(DocumentHelloNative.bastion_document_unlock_hello(Live, signature, (nuint)signature.Length, out var err), err, "Windows Hello unlock failed");
}
