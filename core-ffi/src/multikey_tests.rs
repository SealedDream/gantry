//! Multi-key folders (owner 2026-11-27): after an automatic login is refused, the connect tries
//! the connection's other automatic logins in order (a folder's backup keys), then an imported
//! host's key files. A login the user picked or typed is never swapped. Nothing is dialled here.
use std::sync::Arc;

use super::{SessionManager, SshLogin};
use crate::{CredentialVault, FfiError, Library};

struct Bench {
    dir: tempfile::TempDir,
    lib: Arc<Library>,
    vault: Arc<CredentialVault>,
    manager: Arc<SessionManager>,
}

fn bench() -> Bench {
    let dir = tempfile::tempdir().unwrap();
    let lib = Arc::new(Library::open(dir.path().join("library.json").display().to_string()).unwrap());
    let vault = Arc::new(CredentialVault::open_ephemeral(dir.path().join("c.vault").display().to_string()).unwrap());
    let manager = SessionManager::new(dir.path().join("data").display().to_string()).unwrap();
    manager.set_vault(vault.clone());
    Bench { dir, lib, vault, manager }
}

impl Bench {
    fn password(&self, user: &str) -> String {
        self.vault.save_password(None, format!("{user} login"), None, user.into(), format!("pw-{user}")).unwrap()
    }
}

fn ids(logins: &[SshLogin]) -> Vec<String> {
    logins
        .iter()
        .map(|l| match l {
            SshLogin::Vault { credential_id } => credential_id.clone(),
            SshLogin::KeyFile { path, .. } => path.clone(),
            _ => "other".into(),
        })
        .collect()
}

#[test]
fn a_refused_folder_key_is_followed_by_the_folders_backups_in_order() {
    let b = bench();
    let f = b.lib.add_folder(None, "Lab".into()).unwrap();
    let c = b.lib.add_connection(Some(f.clone()), "web".into(), "ssh".into(), "10.0.0.1".into(), None, None).unwrap();
    let (main, b1, b2) = (b.password("main"), b.password("b1"), b.password("b2"));
    for k in [&main, &b1, &b2] {
        b.vault.add_login(b.lib.clone(), f.clone(), k.clone()).unwrap();
    }
    assert_eq!(b.vault.node_logins(b.lib.clone(), f.clone()).unwrap(), vec![main.clone(), b1.clone(), b2.clone()]);
    let after_main = b.manager.fallback_logins(&b.lib, &c, &SshLogin::Vault { credential_id: main.clone() });
    assert_eq!(ids(&after_main), vec![b1.clone(), b2.clone()]);
    let after_b1 = b.manager.fallback_logins(&b.lib, &c, &SshLogin::Vault { credential_id: b1.clone() });
    assert_eq!(ids(&after_b1), vec![main.clone(), b2.clone()], "whichever was sent first, the rest in order");
    // Reordered: the new order is the try order.
    b.vault.reorder_logins(b.lib.clone(), f.clone(), vec![b2.clone(), main.clone(), b1.clone()]).unwrap();
    assert_eq!(ids(&b.manager.fallback_logins(&b.lib, &c, &SshLogin::Vault { credential_id: b2.clone() })), vec![main, b1]);
}

#[test]
fn a_login_the_user_typed_or_picked_is_never_swapped() {
    let b = bench();
    let f = b.lib.add_folder(None, "Lab".into()).unwrap();
    let c = b.lib.add_connection(Some(f.clone()), "web".into(), "ssh".into(), "10.0.0.1".into(), None, None).unwrap();
    let (main, b1) = (b.password("main"), b.password("b1"));
    b.vault.add_login(b.lib.clone(), f.clone(), main).unwrap();
    b.vault.add_login(b.lib.clone(), f, b1).unwrap();
    // Typed password, agent, and a saved login that is only offered (another folder's) get no fallback.
    let other = b.lib.add_folder(None, "Other".into()).unwrap();
    let elsewhere = b.lib.add_connection(Some(other), "x".into(), "ssh".into(), "10.0.0.1".into(), None, None).unwrap();
    let foreign = b.password("foreign");
    b.vault.add_login(b.lib.clone(), elsewhere, foreign.clone()).unwrap();
    for login in [SshLogin::Password { password: "typed".into() }, SshLogin::Agent, SshLogin::Vault { credential_id: foreign }] {
        assert!(b.manager.fallback_logins(&b.lib, &c, &login).is_empty());
    }
}

#[test]
fn the_retry_stops_at_the_first_success_and_on_any_failure_but_a_refused_sign_in() {
    let b = bench();
    let f = b.lib.add_folder(None, "Lab".into()).unwrap();
    let c = b.lib.add_connection(Some(f.clone()), "web".into(), "ssh".into(), "10.0.0.1".into(), None, None).unwrap();
    let keys: Vec<String> = ["k1", "k2", "k3"].iter().map(|u| b.password(u)).collect();
    for k in &keys {
        b.vault.add_login(b.lib.clone(), f.clone(), k.clone()).unwrap();
    }
    let first = SshLogin::Vault { credential_id: keys[0].clone() };
    // k1 refused, k2 works: k3 is never tried; the user name follows each credential.
    let mut tried = Vec::new();
    let got = b.manager.with_fallback(&b.lib, &c, "k1".into(), first.clone(), |user, login| {
        tried.push((user, ids(&[login])[0].clone()));
        if tried.len() == 1 { Err(FfiError::AuthFailed) } else { Ok(tried.len()) }
    });
    assert_eq!(got.unwrap(), 2);
    assert_eq!(tried, vec![("k1".into(), keys[0].clone()), (String::new(), keys[1].clone())]);
    // An unknown host key stops at once (no other key is sent to an unverified server).
    let mut n = 0;
    let got = b.manager.with_fallback(&b.lib, &c, String::new(), first.clone(), |_, _| -> Result<(), FfiError> {
        n += 1;
        Err(FfiError::HostKeyUnknown { fingerprint: "SHA256:x".into() })
    });
    assert!(matches!(got, Err(FfiError::HostKeyUnknown { .. })) && n == 1);
    // Every key refused: the last refusal is returned (the app then shows the sheet), each tried once.
    let mut n = 0;
    let got = b.manager.with_fallback(&b.lib, &c, "typed-user".into(), first, |user, _| -> Result<(), FfiError> {
        n += 1;
        assert_eq!(user, "typed-user", "a user name the user typed is kept");
        Err(FfiError::AuthFailed)
    });
    assert!(matches!(got, Err(FfiError::AuthFailed)) && n == 3);
}

#[test]
fn an_imported_host_tries_its_key_files_in_order_after_the_folder_keys() {
    let b = bench();
    let ssh = b.dir.path().join("ssh");
    std::fs::create_dir_all(&ssh).unwrap();
    let (k1, k2) = (ssh.join("id_one"), ssh.join("id_two"));
    std::fs::write(&k1, "k").unwrap();
    std::fs::write(&k2, "k").unwrap();
    std::fs::write(
        ssh.join("config"),
        format!("Host imp\n  HostName 10.0.0.9\n  IdentityFile {}\n  IdentityFile {}/missing\n  IdentityFile {}\n", k1.display(), ssh.display(), k2.display()),
    )
    .unwrap();
    let ids_all = crate::scan_ssh_config(ssh.display().to_string()).hosts.into_iter().map(|h| h.identity).collect::<Vec<_>>();
    assert_eq!(b.lib.import_ssh_hosts(ssh.display().to_string(), ids_all).unwrap(), 1);
    let (conn, folder) = {
        let tree = b.lib.tree();
        let f = tree.folders.iter().find(|n| n.name == "config").expect("the import folder").clone();
        let c = f.connections.first().expect("the imported host").clone();
        (c.id, f.id)
    };
    let files = vec![k1.display().to_string(), k2.display().to_string()];
    assert_eq!(b.manager.identity_files(b.lib.clone(), conn.clone()).unwrap(), files, "only existing files, in order");
    // No saved login: the app connects with the first file; the core tries the second after it.
    let after = b.manager.fallback_logins(&b.lib, &conn, &SshLogin::KeyFile { path: files[0].clone(), passphrase: None });
    assert_eq!(ids(&after), vec![files[1].clone()]);
    // A key on the folder: its keys first, then the files.
    let main = b.password("main");
    b.vault.add_login(b.lib.clone(), folder, main.clone()).unwrap();
    assert_eq!(ids(&b.manager.fallback_logins(&b.lib, &conn, &SshLogin::Vault { credential_id: main })), files);
    // A key file with a typed passphrase is the user's own choice: no fallback.
    assert!(b.manager.fallback_logins(&b.lib, &conn, &SshLogin::KeyFile { path: files[0].clone(), passphrase: Some("p".into()) }).is_empty());
}
