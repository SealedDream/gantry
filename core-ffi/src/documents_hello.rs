//! Windows Hello key-bound unlock for documents (V13-HELLO-KEY, see `bastion_core::hellokey`).
//! Native Windows only: the app asks its Hello credential to sign [`HelloChallenge::challenge`]
//! and hands the signature here; the document key is released only by that signature.
use bastion_core::audit::{Category, Outcome};
use bastion_core::hellokey;

use super::{failed, os_key_delete, BastionDocument};
use crate::FfiResult;

/// What to sign. `document_key`: this PC keeps a Hello-bound key for this document; false with
/// `info.biometric` means a pre-1.3 DPAPI key that migrates on the next Hello unlock.
pub struct HelloChallenge {
    /// The document was bound to Windows Hello (on any PC): never offer the legacy DPAPI path (review M3).
    pub bound: bool,
    pub enrolled: bool,
    pub salt: Vec<u8>,
    pub challenge: Vec<u8>,
    pub document_key: bool,
}

pub(crate) fn allowed() -> bastion_core::Result<()> {
    crate::policy::effective_for_documents().and_then(|p| bastion_core::docunlock::check_biometric_allowed(&p))
}

/// The challenge for a document `id` kept by `data_dir` (documents and Personal share it).
pub(crate) fn challenge(data_dir: &std::path::Path, id: uuid::Uuid, bound: bool, fresh: bool) -> FfiResult<HelloChallenge> {
    let c = hellokey::challenge(data_dir, fresh)?;
    Ok(HelloChallenge { bound, enrolled: c.enrolled, salt: c.salt.to_vec(), challenge: c.challenge.to_vec(), document_key: hellokey::has_document_key(data_dir, id) })
}

impl BastionDocument {
    pub fn hello_challenge(&self, fresh: bool) -> FfiResult<HelloChallenge> {
        let (id, bound) = {
            let f = self.file();
            (f.id(), f.hello_key())
        };
        challenge(&self.data_dir, id, bound, fresh)
    }

    /// Turn on (or refresh) Hello unlock: needs an unlocked, protected document and a signature
    /// over the challenge for `salt`. Removes any older DPAPI copy of the key.
    pub fn hello_enable(&self, salt: &[u8], sig: &[u8]) -> FfiResult<()> {
        allowed()?;
        let id = {
            let f = self.file();
            if !f.is_protected() {
                return Err(failed("set a document password before turning on Windows Hello"));
            }
            f.id()
        };
        let r = self.bind_hello(id, salt, sig);
        self.record(Category::CredentialAccess, "document.hello-key-on", if r.is_ok() { Outcome::Success } else { Outcome::Failure });
        r
    }

    fn bind_hello(&self, id: uuid::Uuid, salt: &[u8], sig: &[u8]) -> FfiResult<()> {
        let w = hellokey::enrol(&self.data_dir, salt, sig)?;
        hellokey::store_document_key(&self.data_dir, &self.file(), &w)?;
        // Review M2: the pre-1.3 DPAPI copy must go, or it stays a consent-only way in. Only "not there" is fine.
        match os_key_delete(id) {
            Ok(()) | Err(bastion_core::CoreError::NotFound(_)) => {}
            Err(e) => {
                let _ = hellokey::forget_document_key(&self.data_dir, id);
                return Err(failed(format!("the old Windows Hello key could not be removed, so Windows Hello stays off: {e}")));
            }
        }
        let mut f = self.file();
        f.set_biometric(true)?;
        f.set_hello_key()?;
        Ok(())
    }

    /// Unlock with a Hello signature. NotFound when no Hello-bound key is kept here.
    pub fn unlock_hello(&self, sig: &[u8]) -> FfiResult<()> {
        let r = allowed().and_then(|()| {
            let mut f = self.file();
            if !f.is_locked() {
                return hellokey::verify(&self.data_dir, sig);
            }
            hellokey::unlock(&self.data_dir, &mut f, sig)
        });
        self.after_unlock("windows-hello-key", r)
    }

    /// Forget this document's Hello-bound key (Hello off, password removed).
    pub(crate) fn forget_hello_key(&self, id: uuid::Uuid) {
        if let Err(e) = hellokey::forget_document_key(&self.data_dir, id) {
            eprintln!("hello key: could not remove: {e}");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sig(fill: u8) -> Vec<u8> {
        vec![fill; hellokey::MIN_SIGNATURE_LEN]
    }

    #[test]
    fn enable_then_unlock_then_disable() {
        let t = tempfile::tempdir().unwrap();
        let dir = t.path().display().to_string();
        let path = t.path().join("W.bastion").display().to_string();
        let d = BastionDocument::create("W".into(), dir.clone()).unwrap();
        let c = d.hello_challenge(false).unwrap();
        assert!(d.hello_enable(&c.salt, &sig(5)).is_err(), "needs a password first");
        d.set_password(Some("correct horse battery".into())).unwrap();
        d.save_as(path).unwrap();
        d.hello_enable(&c.salt, &sig(5)).unwrap();
        assert!(d.info().biometric);
        let after = d.hello_challenge(false).unwrap();
        assert!(after.document_key && after.bound, "bound: never the legacy path again");
        assert!(d.unlock_hello(&sig(6)).is_err(), "an unlocked document still checks the signature");
        d.unlock_hello(&sig(5)).unwrap();
        d.save().unwrap();
        assert!(d.lock().unwrap());
        assert!(d.unlock_hello(&sig(6)).is_err());
        assert!(d.info().locked);
        d.unlock_hello(&sig(5)).unwrap();
        assert!(!d.info().locked);
        d.set_biometric(false).unwrap();
        assert!(!d.hello_challenge(false).unwrap().document_key);
    }

    /// Review M2/M3 on Windows (DPAPI): Hello can only be turned on with a key, and a bound document never opens
    /// through the DPAPI path. Runs on the Windows builder (cargo test there); the Mac has no DPAPI.
    #[cfg(windows)]
    #[test]
    fn windows_refuses_the_dpapi_paths_once_bound() {
        let t = tempfile::tempdir().unwrap();
        let d = BastionDocument::create("W".into(), t.path().display().to_string()).unwrap();
        d.set_password(Some("correct horse battery".into())).unwrap();
        d.save_as(t.path().join("W.bastion").display().to_string()).unwrap();
        assert!(d.set_biometric(true).is_err(), "no new DPAPI keys on Windows");
        let c = d.hello_challenge(false).unwrap();
        d.hello_enable(&c.salt, &sig(5)).unwrap();
        d.save().unwrap();
        assert!(d.lock().unwrap());
        assert!(d.unlock_biometric().is_err(), "no DPAPI unlock once bound");
        assert!(d.info().locked);
    }
}
