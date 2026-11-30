//! Host-key lookup in a known_hosts file, as OpenSSH reads it: a line that cannot be read (a
//! marker line, a stray field, a key that is not base64) is skipped, not fatal. russh's own
//! lookup stopped the whole connect on such a line ("Base64 decoding error"), which a shared or
//! hand-edited file can hold. Markers (`@cert-authority`, `@revoked`) are read by `hostcert`.
use std::path::Path;

use base64::Engine;
use hmac::{Hmac, Mac};
use russh::keys::PublicKey;
use sha1::Sha1;

/// What the file says about `key` for the host.
#[derive(Debug, PartialEq, Eq)]
pub enum Lookup {
    /// A line for the host holds this key.
    Known,
    /// Lines for the host hold another key of the same type: the first such line (1-based).
    Changed(usize),
    /// Nothing for this host and key type.
    Unknown,
}

/// How OpenSSH names the host: `host` on port 22, else `[host]:port`.
fn host_port(host: &str, port: u16) -> String {
    if port == 22 { host.to_string() } else { format!("[{host}]:{port}") }
}

fn hashed_match(name: &str, entry: &str) -> bool {
    let mut parts = entry.split('|').skip(2);
    let b64 = base64::engine::general_purpose::STANDARD;
    let (Some(Ok(salt)), Some(Ok(hash))) = (parts.next().map(|p| b64.decode(p)), parts.next().map(|p| b64.decode(p))) else { return false };
    let Ok(mac) = Hmac::<Sha1>::new_from_slice(&salt) else { return false };
    mac.chain_update(name.as_bytes()).verify_slice(&hash).is_ok()
}

fn host_matches(name: &str, patterns: &str) -> bool {
    patterns.split(',').any(|p| if p.starts_with("|1|") { hashed_match(name, p) } else { p == name })
}

/// Look `key` up for `host`:`port` in the text of a known_hosts file.
pub fn lookup(text: &str, host: &str, port: u16, key: &PublicKey) -> Lookup {
    let name = host_port(host, port);
    let mut changed = None;
    for (i, line) in text.lines().enumerate() {
        let line = line.trim();
        if line.is_empty() || line.starts_with('#') || line.starts_with('@') {
            continue;
        }
        let mut f = line.split_whitespace();
        let (Some(hosts), Some(kind), Some(blob)) = (f.next(), f.next(), f.next()) else { continue };
        if !host_matches(&name, hosts) {
            continue;
        }
        let Ok(recorded) = PublicKey::from_openssh(&format!("{kind} {blob}")) else { continue };
        if recorded.algorithm() != key.algorithm() {
            continue;
        }
        if recorded.key_data() == key.key_data() {
            return Lookup::Known;
        }
        changed.get_or_insert(i + 1);
    }
    changed.map_or(Lookup::Unknown, Lookup::Changed)
}

/// [`lookup`] on a file; a missing file knows nothing.
pub fn lookup_path(path: &Path, host: &str, port: u16, key: &PublicKey) -> std::io::Result<Lookup> {
    match std::fs::read_to_string(path) {
        Ok(text) => Ok(lookup(&text, host, port, key)),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(Lookup::Unknown),
        Err(e) => Err(e),
    }
}

#[cfg(test)]
#[path = "knownhosts_tests.rs"]
mod tests;
