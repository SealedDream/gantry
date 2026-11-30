//! A connection's own (inline) password over the C ABI (ABI 154, parity batch 2 row 11): the New Connection
//! form's optional password, saved encrypted in the credential vault as on the Mac (NewConnectionForm.savePassword).
use std::ffi::c_char;

use zeroize::Zeroizing;

use crate::credentials::BastionCredentials;
use crate::{guarded, handle, optional, required, set_ok, BastionLibrary};

/// Save `password` as connection `connection_id`'s inline password and save the vault. Pair it with
/// [`bastion_library_set_inline_marker`] (`password`) so the library knows the connection has one. 0, or -1 and `*err`.
///
/// # Safety
/// `v` live; strings valid NUL-terminated (`username` may be NULL: none); `err` NULL or writable.
#[no_mangle]
pub unsafe extern "C" fn bastion_credentials_set_inline_password(
    v: *const BastionCredentials, connection_id: *const c_char, username: *const c_char, password: *const c_char,
    err: *mut *mut c_char,
) -> i32 {
    guarded(err, -1, || {
        let id = required(connection_id, "connection_id")?;
        let user = optional(username, "username")?.unwrap_or_default();
        let password = Zeroizing::new(required(password, "password")?);
        let vault: &bastion_ffi::CredentialVault = v.as_ref().map(|v| &*v.0).ok_or_else(|| "credentials handle is NULL".to_string())?;
        vault.set_inline_password(id, user, password.to_string()).map_err(|e| e.to_string())?;
        vault.save().map_err(|e| e.to_string())?;
        set_ok()
    })
}

/// Mark connection `connection_id` as having an inline credential of `kind` (`password` or `ssh-key`); NULL clears it.
/// The caller saves the library. 0, or -1 and `*err`.
///
/// # Safety
/// `lib` live; `connection_id` valid NUL-terminated; `kind` NULL or valid; `err` NULL or writable.
#[no_mangle]
pub unsafe extern "C" fn bastion_library_set_inline_marker(
    lib: *const BastionLibrary, connection_id: *const c_char, kind: *const c_char, err: *mut *mut c_char,
) -> i32 {
    guarded(err, -1, || {
        let id = required(connection_id, "connection_id")?;
        let kind = optional(kind, "kind")?;
        handle(lib)?.set_inline_marker(id, kind).map_err(|e| e.to_string())?;
        set_ok()
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CString;
    use std::ptr::null_mut;
    use std::sync::Arc;

    use bastion_ffi::{CredentialVault, Library};

    #[test]
    fn saves_an_inline_password_and_marks_the_connection() {
        let dir = tempfile::tempdir().unwrap();
        let vault = Arc::new(CredentialVault::open_ephemeral(dir.path().join("c.vault").to_string_lossy().into_owned()).unwrap());
        let lib = Arc::new(Library::open(dir.path().join("lib.json").to_string_lossy().into_owned()).unwrap());
        let conn = lib.add_connection(None, "a".into(), "ssh".into(), "a.lab.invalid".into(), None, None).unwrap();
        let v = BastionCredentials(vault.clone());
        let l = BastionLibrary(lib.clone());
        let id = CString::new(conn.clone()).unwrap();
        let user = CString::new("tester").unwrap();
        let pw = CString::new(uuid::Uuid::new_v4().to_string()).unwrap();
        let kind = CString::new("password").unwrap();
        let mut err = null_mut();
        unsafe {
            assert_eq!(bastion_credentials_set_inline_password(&v, id.as_ptr(), user.as_ptr(), pw.as_ptr(), &mut err), 0);
            assert_eq!(bastion_library_set_inline_marker(&l, id.as_ptr(), kind.as_ptr(), &mut err), 0);
            let empty = CString::new("").unwrap();
            assert_eq!(bastion_credentials_set_inline_password(&v, id.as_ptr(), user.as_ptr(), empty.as_ptr(), &mut err), 0, "empty keeps the saved one");
            let bad = CString::new("token").unwrap();
            assert_eq!(bastion_library_set_inline_marker(&l, id.as_ptr(), bad.as_ptr(), &mut err), -1);
            crate::bastion_string_free(err);
        }
        assert_eq!(vault.prune_inline(vec![]).unwrap(), 1, "the inline secret was stored");
    }
}
