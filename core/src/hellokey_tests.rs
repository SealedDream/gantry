//! Unit tests for the Hello key binding. A fixed byte string stands in for the RSA signature:
//! these prove the key hierarchy and file handling, never Windows Hello itself.
use super::*;

fn sig(fill: u8) -> Vec<u8> {
    vec![fill; MIN_SIGNATURE_LEN]
}

fn protected_doc(dir: &Path) -> DocumentFile {
    let mut doc = DocumentFile::new("Work").unwrap();
    doc.set_password(Some("correct horse battery")).unwrap();
    doc.save_as(&dir.join("Work.bastion")).unwrap();
    doc
}

fn reopen(dir: &Path) -> DocumentFile {
    let doc = DocumentFile::open(&dir.join("Work.bastion")).unwrap();
    assert!(doc.is_locked());
    doc
}

#[test]
fn challenge_is_stable_once_enrolled_and_new_when_fresh() {
    let t = tempfile::tempdir().unwrap();
    let first = challenge(t.path(), false).unwrap();
    assert!(!first.enrolled);
    assert_eq!(first.challenge, challenge_for(&first.salt));
    enrol(t.path(), &first.salt, &sig(7)).unwrap();
    let again = challenge(t.path(), false).unwrap();
    assert!(again.enrolled);
    assert_eq!(again.salt, first.salt);
    let fresh = challenge(t.path(), true).unwrap();
    assert!(!fresh.enrolled);
    assert_ne!(fresh.salt, first.salt);
}

#[test]
fn enrolled_document_unlocks_with_the_same_signature_only() {
    let t = tempfile::tempdir().unwrap();
    let doc = protected_doc(t.path());
    let c = challenge(t.path(), false).unwrap();
    let w = enrol(t.path(), &c.salt, &sig(7)).unwrap();
    store_document_key(t.path(), &doc, &w).unwrap();
    assert!(has_document_key(t.path(), doc.id()));

    let mut other = reopen(t.path());
    assert!(matches!(unlock(t.path(), &mut other, &sig(8)), Err(CoreError::VaultAuth)));
    assert!(other.is_locked());
    unlock(t.path(), &mut other, &sig(7)).unwrap();
    assert!(!other.is_locked());
}

#[test]
fn seal_and_blobs_never_hold_the_document_key_or_signature() {
    let t = tempfile::tempdir().unwrap();
    let doc = protected_doc(t.path());
    let c = challenge(t.path(), false).unwrap();
    let w = enrol(t.path(), &c.salt, &sig(7)).unwrap();
    store_document_key(t.path(), &doc, &w).unwrap();
    let key_hex = hex::encode(doc.key().unwrap().as_ref());
    let seal = fs::read_to_string(t.path().join(SEAL_FILE)).unwrap();
    let blob = fs::read_to_string(t.path().join("document-keys").join(format!("{}.hello", doc.id()))).unwrap();
    for text in [&seal, &blob] {
        assert!(!text.contains(&key_hex));
        assert!(!text.contains(&hex::encode(w.as_ref())));
        assert!(!text.contains(&hex::encode(sig(7))));
    }
}

#[test]
fn a_second_document_reuses_the_seal() {
    let t = tempfile::tempdir().unwrap();
    let c = challenge(t.path(), false).unwrap();
    let w1 = enrol(t.path(), &c.salt, &sig(7)).unwrap();
    let w2 = enrol(t.path(), &c.salt, &sig(7)).unwrap();
    assert_eq!(w1.as_ref(), w2.as_ref());
    assert!(matches!(enrol(t.path(), &c.salt, &sig(9)), Err(CoreError::VaultAuth)));
}

#[test]
fn re_enrolling_with_a_new_credential_leaves_the_password_path() {
    let t = tempfile::tempdir().unwrap();
    let doc = protected_doc(t.path());
    let c = challenge(t.path(), false).unwrap();
    let w = enrol(t.path(), &c.salt, &sig(7)).unwrap();
    store_document_key(t.path(), &doc, &w).unwrap();
    // Hello was reset: a new credential and salt replace the seal.
    let fresh = challenge(t.path(), true).unwrap();
    enrol(t.path(), &fresh.salt, &sig(3)).unwrap();
    let mut locked = reopen(t.path());
    assert!(matches!(unlock(t.path(), &mut locked, &sig(3)), Err(CoreError::VaultAuth)));
    assert!(matches!(unlock(t.path(), &mut locked, &sig(7)), Err(CoreError::VaultAuth)));
    locked.unlock("correct horse battery").unwrap();
}

#[test]
fn missing_seal_or_blob_is_not_found_and_forget_removes_the_blob() {
    let t = tempfile::tempdir().unwrap();
    let doc = protected_doc(t.path());
    let mut locked = reopen(t.path());
    assert!(matches!(unlock(t.path(), &mut locked, &sig(7)), Err(CoreError::NotFound(_))));
    assert!(matches!(open_wrapping_key(t.path(), &sig(7)), Err(CoreError::NotFound(_))));
    let c = challenge(t.path(), false).unwrap();
    let w = enrol(t.path(), &c.salt, &sig(7)).unwrap();
    store_document_key(t.path(), &doc, &w).unwrap();
    forget_document_key(t.path(), doc.id()).unwrap();
    forget_document_key(t.path(), doc.id()).unwrap();
    assert!(!has_document_key(t.path(), doc.id()));
    assert!(matches!(unlock(t.path(), &mut locked, &sig(7)), Err(CoreError::NotFound(_))));
}

#[test]
fn short_or_huge_signatures_and_bad_salts_are_refused() {
    let t = tempfile::tempdir().unwrap();
    let c = challenge(t.path(), false).unwrap();
    assert!(enrol(t.path(), &c.salt, &[7u8; MIN_SIGNATURE_LEN - 1]).is_err());
    assert!(enrol(t.path(), &c.salt, &vec![7u8; 4096]).is_err());
    assert!(enrol(t.path(), &c.salt[..16], &sig(7)).is_err());
    assert!(!t.path().join(SEAL_FILE).exists());
}

#[test]
fn edited_or_damaged_seal_is_refused() {
    let t = tempfile::tempdir().unwrap();
    let c = challenge(t.path(), false).unwrap();
    enrol(t.path(), &c.salt, &sig(7)).unwrap();
    let path = t.path().join(SEAL_FILE);
    let mut f: serde_json::Value = serde_json::from_slice(&fs::read(&path).unwrap()).unwrap();
    let mut other = [0u8; SALT_LEN];
    other[0] = 1;
    f["salt"] = B64.encode(other).into();
    fs::write(&path, serde_json::to_vec(&f).unwrap()).unwrap();
    assert!(matches!(open_wrapping_key(t.path(), &sig(7)), Err(CoreError::VaultAuth)));
    fs::write(&path, b"not json").unwrap();
    assert!(matches!(open_wrapping_key(t.path(), &sig(7)), Err(CoreError::Corrupt(_))));
}

#[test]
fn the_hello_bound_flag_survives_save_reopen_and_a_password_change() {
    let t = tempfile::tempdir().unwrap();
    let mut doc = protected_doc(t.path());
    assert!(!doc.hello_key());
    doc.set_hello_key().unwrap();
    doc.save().unwrap();
    let mut again = reopen(t.path());
    assert!(again.hello_key(), "the flag is kept while locked");
    again.unlock("correct horse battery").unwrap();
    again.set_password(Some("another long password")).unwrap();
    again.save().unwrap();
    assert!(reopen(t.path()).hello_key(), "a password change keeps the flag");
}

#[test]
fn an_unprotected_document_cannot_be_flagged_and_old_files_read_as_unbound() {
    let mut plain = DocumentFile::new("Plain").unwrap();
    assert!(plain.set_hello_key().is_err());
    let t = tempfile::tempdir().unwrap();
    let doc = protected_doc(t.path());
    let raw = fs::read_to_string(t.path().join("Work.bastion")).unwrap();
    assert!(!raw.contains("hello_key"), "unset flag is not written, so older apps read the same file");
    assert!(!doc.hello_key());
}

#[test]
fn verify_accepts_only_the_enrolled_signature() {
    let t = tempfile::tempdir().unwrap();
    let c = challenge(t.path(), false).unwrap();
    enrol(t.path(), &c.salt, &sig(7)).unwrap();
    verify(t.path(), &sig(7)).unwrap();
    assert!(matches!(verify(t.path(), &sig(8)), Err(CoreError::VaultAuth)));
}
