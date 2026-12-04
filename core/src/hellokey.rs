//! Windows Hello key binding (V13-HELLO-KEY): the key that releases a document for "Unlock with
//! Windows Hello" is sealed under a key derived from a Windows Hello signature, never kept in DPAPI.
//!
//! Hierarchy (design: `docs/evidence/V13-HELLO-KEY.md`):
//! - A Hello credential (`KeyCredentialManager`, RSA-2048 in the Passport KSP, TPM-backed when the
//!   PC has one; every signature needs the user's face, finger or PIN) signs a fixed challenge
//!   `SHA-256(CHALLENGE_LABEL || salt)`. RSA PKCS#1 v1.5 signatures are deterministic, so the same
//!   credential and salt always give the same bytes.
//! - KEK = HKDF-SHA256(ikm = signature, salt = salt, info = KEK_INFO).
//! - `hello-key.json` in the data dir holds `salt` and the random 32-byte Hello wrapping key `W`
//!   sealed under the KEK (XChaCha20-Poly1305, bound to the salt).
//! - Each document with Hello on keeps its document key wrapped by `W` in
//!   `document-keys/<id>.hello` ([`DocumentFile::export_wrapped_key`]).
//!
//! Hello can be on only for a document that has a password, so the password always opens it: a
//! reset Hello, a new PC or a lost TPM key costs the Hello shortcut, never the data.
use std::fs;
use std::path::{Path, PathBuf};

use base64::engine::general_purpose::STANDARD as B64;
use base64::Engine;
use chacha20poly1305::aead::{Aead, KeyInit, Payload};
use chacha20poly1305::{XChaCha20Poly1305, XNonce};
use rand::RngCore;
use serde::{Deserialize, Serialize};
use sha2_010::{Digest, Sha256};
use uuid::Uuid;
use zeroize::Zeroizing;

use crate::docfile::{new_wrapping_key, DocumentFile, DocumentKey};
use crate::error::{CoreError, Result};
use crate::store::{create_private_dir, write_atomic};

pub const SEAL_FILE: &str = "hello-key.json";
const KEYS_DIR: &str = "document-keys";
const VERSION: u32 = 1;
const SALT_LEN: usize = 32;
const NONCE_LEN: usize = 24;
/// The shortest signature accepted: RSA-2048, the size Windows Hello credentials use.
pub const MIN_SIGNATURE_LEN: usize = 256;
/// Upper bound so a bad caller cannot hand in megabytes (RSA-16384 is 2048 bytes).
const MAX_SIGNATURE_LEN: usize = 2048;
const CHALLENGE_LABEL: &[u8] = b"gantry/hello-key/v1/challenge";
const KEK_INFO: &[u8] = b"gantry/hello-key/v1/kek";

#[derive(Serialize, Deserialize)]
struct SealFile {
    v: u32,
    salt: String,
    nonce: String,
    ct: String,
}

/// What the app needs before asking Windows Hello for a signature.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Challenge {
    /// A seal exists for this data dir; sign with the existing credential.
    pub enrolled: bool,
    pub salt: [u8; SALT_LEN],
    /// The bytes to hand to `KeyCredential.RequestSignAsync`.
    pub challenge: [u8; 32],
}

fn seal_path(data_dir: &Path) -> PathBuf {
    data_dir.join(SEAL_FILE)
}

fn blob_path(data_dir: &Path, id: Uuid) -> PathBuf {
    data_dir.join(KEYS_DIR).join(format!("{id}.hello"))
}

pub fn challenge_for(salt: &[u8; SALT_LEN]) -> [u8; 32] {
    let mut h = Sha256::new();
    h.update(CHALLENGE_LABEL);
    h.update(salt);
    h.finalize().into()
}

fn seal_aad(salt: &[u8]) -> Vec<u8> {
    let mut aad = b"gantry/hello-key/v1/seal/".to_vec();
    aad.extend_from_slice(hex::encode(salt).as_bytes());
    aad
}

fn check_signature(sig: &[u8]) -> Result<()> {
    if sig.len() < MIN_SIGNATURE_LEN || sig.len() > MAX_SIGNATURE_LEN {
        return Err(CoreError::Invalid("the Windows Hello signature has an unexpected size".into()));
    }
    Ok(())
}

fn kek(sig: &[u8], salt: &[u8]) -> Result<DocumentKey> {
    check_signature(sig)?;
    let mut out = Zeroizing::new([0u8; 32]);
    hkdf::Hkdf::<Sha256>::new(Some(salt), sig).expand(KEK_INFO, out.as_mut()).map_err(|_| CoreError::Invalid("hkdf".into()))?;
    Ok(out)
}

fn read_seal(data_dir: &Path) -> Result<Option<(SealFile, [u8; SALT_LEN])>> {
    let bytes = match fs::read(seal_path(data_dir)) {
        Ok(b) => b,
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(None),
        Err(e) => return Err(e.into()),
    };
    let f: SealFile = serde_json::from_slice(&bytes).map_err(|_| CoreError::Corrupt("the Windows Hello key file is damaged".into()))?;
    if f.v != VERSION {
        return Err(CoreError::Corrupt("the Windows Hello key file has an unknown version".into()));
    }
    let salt: [u8; SALT_LEN] = B64.decode(&f.salt).ok().and_then(|s| s.try_into().ok()).ok_or_else(|| CoreError::Corrupt("the Windows Hello key file is damaged".into()))?;
    Ok(Some((f, salt)))
}

/// The challenge to sign. `fresh` (a new Hello credential) gives a new salt even when a seal
/// exists; enrolling with it replaces the seal, and older `.hello` blobs then fall back to the
/// password.
pub fn challenge(data_dir: &Path, fresh: bool) -> Result<Challenge> {
    if !fresh {
        if let Some((_, salt)) = read_seal(data_dir)? {
            return Ok(Challenge { enrolled: true, salt, challenge: challenge_for(&salt) });
        }
    }
    let mut salt = [0u8; SALT_LEN];
    rand::rngs::OsRng.fill_bytes(&mut salt);
    Ok(Challenge { enrolled: false, salt, challenge: challenge_for(&salt) })
}

/// The Hello wrapping key `W` from a signature over the stored challenge. A wrong signature (other
/// credential, reset Hello) is `VaultAuth`; no seal is `NotFound`.
pub fn open_wrapping_key(data_dir: &Path, sig: &[u8]) -> Result<DocumentKey> {
    let (f, salt) = read_seal(data_dir)?.ok_or_else(|| CoreError::NotFound("Windows Hello is not set up for Gantry on this PC".into()))?;
    let k = kek(sig, &salt)?;
    let nonce = hex::decode(&f.nonce).map_err(|_| CoreError::VaultAuth)?;
    let ct = hex::decode(&f.ct).map_err(|_| CoreError::VaultAuth)?;
    if nonce.len() != NONCE_LEN {
        return Err(CoreError::VaultAuth);
    }
    let plain = Zeroizing::new(
        XChaCha20Poly1305::new(k.as_ref().into())
            .decrypt(XNonce::from_slice(&nonce), Payload { msg: &ct, aad: &seal_aad(&salt) })
            .map_err(|_| CoreError::VaultAuth)?,
    );
    let w: [u8; 32] = plain.as_slice().try_into().map_err(|_| CoreError::VaultAuth)?;
    Ok(Zeroizing::new(w))
}

/// Get `W` for enrolling a document: open the existing seal when `salt` is its salt, otherwise
/// write a new seal (new `W`) under `salt` and `sig`.
pub fn enrol(data_dir: &Path, salt: &[u8], sig: &[u8]) -> Result<DocumentKey> {
    let salt: [u8; SALT_LEN] = salt.try_into().map_err(|_| CoreError::Invalid("the Windows Hello salt has the wrong size".into()))?;
    if let Some((_, existing)) = read_seal(data_dir)? {
        if existing == salt {
            return open_wrapping_key(data_dir, sig);
        }
    }
    let k = kek(sig, &salt)?;
    let w = new_wrapping_key();
    let mut nonce = [0u8; NONCE_LEN];
    rand::rngs::OsRng.fill_bytes(&mut nonce);
    let ct = XChaCha20Poly1305::new(k.as_ref().into())
        .encrypt(XNonce::from_slice(&nonce), Payload { msg: w.as_ref(), aad: &seal_aad(&salt) })
        .map_err(|_| CoreError::Invalid("encryption failed".into()))?;
    let f = SealFile { v: VERSION, salt: B64.encode(salt), nonce: hex::encode(nonce), ct: hex::encode(ct) };
    create_private_dir(data_dir)?;
    write_atomic(&seal_path(data_dir), &serde_json::to_vec(&f).map_err(|e| CoreError::Invalid(e.to_string()))?)?;
    Ok(w)
}

/// Keep `doc`'s key wrapped under `W` (the document must be unlocked).
pub fn store_document_key(data_dir: &Path, doc: &DocumentFile, w: &DocumentKey) -> Result<()> {
    let dir = data_dir.join(KEYS_DIR);
    create_private_dir(&dir)?;
    write_atomic(&blob_path(data_dir, doc.id()), doc.export_wrapped_key(w)?.as_bytes())
}

pub fn has_document_key(data_dir: &Path, id: Uuid) -> bool {
    blob_path(data_dir, id).is_file()
}

pub fn forget_document_key(data_dir: &Path, id: Uuid) -> Result<()> {
    match fs::remove_file(blob_path(data_dir, id)) {
        Err(e) if e.kind() != std::io::ErrorKind::NotFound => Err(e.into()),
        _ => Ok(()),
    }
}

/// Check `sig` opens this data dir's seal (an unlocked document still proves the signature).
pub fn verify(data_dir: &Path, sig: &[u8]) -> Result<()> {
    open_wrapping_key(data_dir, sig).map(drop)
}

/// Unlock `doc` with a Hello signature. `NotFound` when this PC keeps no Hello blob for it (the
/// caller may then offer the one-time legacy migration or the password).
pub fn unlock(data_dir: &Path, doc: &mut DocumentFile, sig: &[u8]) -> Result<()> {
    let blob = match fs::read_to_string(blob_path(data_dir, doc.id())) {
        Ok(b) => Zeroizing::new(b),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Err(CoreError::NotFound(format!("no Windows Hello key for {}", doc.id()))),
        Err(e) => return Err(e.into()),
    };
    let w = open_wrapping_key(data_dir, sig)?;
    doc.unlock_with_wrapped_key(&blob, &w)
}

#[cfg(test)]
#[path = "hellokey_tests.rs"]
mod tests;
