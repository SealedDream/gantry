using System.Runtime.InteropServices;

namespace Bastion.Shell.Interop;

/// <summary>P/Invoke for a connection's own password (core-cabi/src/inline.rs, ABI 154): the New Connection password.</summary>
internal static class InlineNative
{
    private const string Lib = "bastion_cabi";

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int bastion_credentials_set_inline_password(IntPtr v, [MarshalAs(UnmanagedType.LPUTF8Str)] string connectionId,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? username, [MarshalAs(UnmanagedType.LPUTF8Str)] string password, out IntPtr err);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int bastion_library_set_inline_marker(IntPtr lib, [MarshalAs(UnmanagedType.LPUTF8Str)] string connectionId,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? kind, out IntPtr err);
}

public sealed partial class CredentialStore
{
    /// <summary>Save <paramref name="password"/> as the connection's own password and save the vault.</summary>
    public void SetInlinePassword(string connectionId, string? username, string password)
    {
        if (InlineNative.bastion_credentials_set_inline_password(H, connectionId, username, password, out var err) != 0)
            throw new BastionException(Take(err) ?? "could not save the password");
    }
}

public sealed partial class LibraryClient
{
    /// <summary>Mark the connection as having its own credential (<c>password</c> or <c>ssh-key</c>; null clears it).</summary>
    public void SetInlineMarker(string connectionId, string? kind)
    {
        if (InlineNative.bastion_library_set_inline_marker(Handle, connectionId, kind, out var err) != 0)
            throw new BastionException(TakeError(err, "could not mark the connection"));
    }
}
