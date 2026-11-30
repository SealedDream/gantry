use super::*;

const ED: &str = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIEbeFt874e3jJnBQMw3xiL9ZNXikbqmDuelmXtujLqeP";
const OTHER: &str = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIEso2/tqRpxYieGezG+Y7izWyzO79clwuqiJVIz+pPrc";

fn key(s: &str) -> PublicKey {
    PublicKey::from_openssh(s).unwrap()
}

#[test]
fn a_bracketed_port_line_is_known() {
    assert_eq!(lookup(&format!("[10.0.0.1]:2222 {ED}\n"), "10.0.0.1", 2222, &key(ED)), Lookup::Known);
}

#[test]
fn unreadable_lines_are_skipped_not_fatal() {
    // A marker line, a line whose key field is the type (an extra field), a bad base64 blob, a short
    // line and double spaces: OpenSSH skips what it cannot read and still finds the good line.
    let text = format!(
        "@cert-authority [10.0.0.1]:2222 {OTHER}\n[10.0.0.1]:2222 x ssh-ed25519 AAAA\n[10.0.0.1]:2222 ssh-ed25519 !!!notbase64\n[10.0.0.1]:2222\n[10.0.0.1]:2222  {ED}\n"
    );
    assert_eq!(lookup(&text, "10.0.0.1", 2222, &key(ED)), Lookup::Known);
}

#[test]
fn another_key_of_the_same_type_is_a_change_with_its_line() {
    let text = format!("# c\n[10.0.0.1]:2222 {OTHER}\n");
    assert_eq!(lookup(&text, "10.0.0.1", 2222, &key(ED)), Lookup::Changed(2));
}

#[test]
fn port_22_uses_the_plain_name_and_other_hosts_are_unknown() {
    assert_eq!(lookup(&format!("10.0.0.1,web {ED}\n"), "web", 22, &key(ED)), Lookup::Known);
    assert_eq!(lookup(&format!("10.0.0.2 {ED}\n"), "10.0.0.1", 22, &key(ED)), Lookup::Unknown);
}

#[test]
fn a_hashed_name_matches() {
    // `ssh-keygen -H` form for "10.0.0.1": |1|base64(salt)|base64(HMAC-SHA1(salt, name)).
    let salt = [7u8; 20];
    let mut mac = Hmac::<Sha1>::new_from_slice(&salt).unwrap();
    mac.update(b"10.0.0.1");
    let b64 = base64::engine::general_purpose::STANDARD;
    let line = format!("|1|{}|{} {ED}\n", b64.encode(salt), b64.encode(mac.finalize().into_bytes()));
    assert_eq!(lookup(&line, "10.0.0.1", 22, &key(ED)), Lookup::Known);
}

#[test]
fn a_missing_file_knows_nothing() {
    let p = std::env::temp_dir().join("bastion-no-such-known-hosts");
    assert_eq!(lookup_path(&p, "h", 22, &key(ED)).unwrap(), Lookup::Unknown);
}
