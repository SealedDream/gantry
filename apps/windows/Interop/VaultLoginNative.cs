using System.Runtime.InteropServices;

namespace Bastion.Shell.Interop;

/// <summary>P/Invoke for core-cabi/src/credtree.rs <c>bastion_library_has_vault_login</c> (ABI 151).</summary>
internal static class VaultLoginNative
{
    [DllImport("bastion_cabi", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int bastion_library_has_vault_login(IntPtr lib, [MarshalAs(UnmanagedType.LPUTF8Str)] string connectionId, out IntPtr err);
}

public sealed partial class LibraryClient
{
    /// <summary>Whether a saved vault login applies to the connection (its own, a folder's main or backup login, or the
    /// type default), read from the library without opening the vault. Without one, an imported host signs in with its
    /// key files and no vault or Windows Hello prompt (owner 2026-11-28).</summary>
    public bool HasVaultLogin(string connectionId) =>
        VaultLoginNative.bastion_library_has_vault_login(NativeHandle, connectionId, out var err) switch
        {
            1 => true,
            0 => false,
            _ => throw new BastionException(TakeError(err, "could not read the saved logins")),
        };
}
