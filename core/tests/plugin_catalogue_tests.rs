//! PLUG-04b part 2: fetching and storing the index from a mirror folder, fail-safe refresh,
//! fetching a package and the update plan.
#[path = "fixtures/plugin/support.rs"]
mod support;

use bastion_core::plugin::{
    catalogue_consent, catalogue_offers, installed_name, fetch_package, install, install_from_catalogue, list_installed, load_installed_with, InstallKind, Tier, load_cached, plan_updates, refresh, CatalogueSource, FolderCatalogue, IndexDecision, IndexOutcome, InstallRequest, PluginError,
    PluginFolders, RefreshOutcome, TrustState, TrustedKeys, INDEX_FILE,
};
use support::*;

const DAY: u64 = 24 * 3600;

struct Setup {
    _dir: tempfile::TempDir,
    folders: PluginFolders,
    mirror: tempfile::TempDir,
    key: ed25519_dalek::SigningKey,
    public: [[u8; 32]; 1],
}

impl Setup {
    fn new() -> Self {
        let dir = tempfile::tempdir().unwrap();
        let folders = PluginFolders::new(dir.path());
        let key = new_key();
        let public = [public(&key)];
        Setup { _dir: dir, folders, mirror: tempfile::tempdir().unwrap(), key, public }
    }
    fn keys(&self) -> TrustedKeys<'_> {
        TrustedKeys { index: &self.public, official: &[] }
    }
    fn source(&self) -> FolderCatalogue {
        FolderCatalogue(self.mirror.path().into())
    }
    /// Publish an index with `versions` of the example plugin, and their packages.
    fn publish(&self, sequence: u64, versions: &[&str]) {
        let mut records = Vec::new();
        for version in versions {
            let package = package_for(EXTERNAL_ID, version);
            std::fs::write(self.mirror.path().join(format!("{EXTERNAL_ID}-{version}.gantryplugin")), &package).unwrap();
            records.push(external_record(&self.key, EXTERNAL_ID, version, &package));
        }
        let index = signed_index(&self.key, &index_value(sequence, NOW - DAY, NOW + 20 * DAY, &records));
        std::fs::write(self.mirror.path().join(INDEX_FILE), index).unwrap();
    }
    fn usable(&self) -> bastion_core::plugin::Index {
        match load_cached(&self.folders, &self.keys(), NOW) {
            Some(IndexOutcome::Usable(index)) => index,
            other => panic!("{other:?}"),
        }
    }
}

#[test]
fn an_unreachable_catalogue_changes_nothing() {
    let s = Setup::new();
    assert!(matches!(refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap(), RefreshOutcome::Unreachable(_)));
    assert!(!s.folders.trust_path().exists());
    s.publish(5, &["1.0.0"]);
    refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap();
    let before = std::fs::read(s.folders.trust_path()).unwrap();
    std::fs::remove_file(s.mirror.path().join(INDEX_FILE)).unwrap();
    assert!(matches!(refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap(), RefreshOutcome::Unreachable(_)));
    assert_eq!(std::fs::read(s.folders.trust_path()).unwrap(), before);
    assert_eq!(s.usable().sequence, 5);
}

#[test]
fn an_accepted_index_is_cached_and_a_rollback_is_not() {
    let s = Setup::new();
    s.publish(5, &["1.0.0"]);
    assert!(matches!(refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap(), RefreshOutcome::Checked(IndexDecision::Accepted { .. })));
    s.publish(4, &["1.0.0", "1.1.0"]);
    assert!(matches!(refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap(), RefreshOutcome::Checked(IndexDecision::Refused(_))));
    assert_eq!(s.usable().sequence, 5);
}

#[test]
fn with_no_pinned_key_nothing_is_accepted() {
    let s = Setup::new();
    s.publish(5, &["1.0.0"]);
    let none = TrustedKeys { index: &[], official: &[] };
    assert!(matches!(refresh(&s.folders, &none, &s.source(), NOW).unwrap(), RefreshOutcome::Checked(IndexDecision::Refused(_))));
    assert!(load_cached(&s.folders, &none, NOW).is_none());
}

#[test]
fn a_package_larger_than_its_record_is_not_read() {
    let s = Setup::new();
    s.publish(5, &["1.0.0"]);
    refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap();
    let index = s.usable();
    let record = &index.records[0];
    assert_eq!(fetch_package(&s.source(), record).unwrap().len() as u64, record.size);
    let path = s.mirror.path().join(format!("{EXTERNAL_ID}-1.0.0.gantryplugin"));
    let mut bigger = std::fs::read(&path).unwrap();
    bigger.push(0);
    std::fs::write(&path, bigger).unwrap();
    assert!(matches!(s.source().package(record), Err(PluginError::Unreachable(_))));
}

#[test]
fn the_update_plan_offers_the_highest_newer_version() {
    let s = Setup::new();
    s.publish(5, &["1.0.0"]);
    refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap();
    let index = s.usable();
    let package = fetch_package(&s.source(), &index.records[0]).unwrap();
    let trust = TrustState::load(&s.folders.trust_path()).unwrap();
    install(&s.folders, InstallRequest { package: &package, record: Some(&index.records[0]), record_bytes: None, allow_unverified: false }).unwrap();
    let installed = list_installed(&s.folders).unwrap();
    assert!(plan_updates(&installed, &index, &trust, |_| None).is_empty());

    s.publish(6, &["1.0.0", "1.1.0", "1.2.0"]);
    refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap();
    let index = s.usable();
    let trust = TrustState::load(&s.folders.trust_path()).unwrap();
    let same = index.records[0].permissions;
    let plans = plan_updates(&installed, &index, &trust, |_| Some(same));
    assert_eq!(plans.len(), 1);
    assert_eq!(plans[0].record.version.to_string(), "1.2.0");
    assert!(!plans[0].needs_consent);
    assert!(plan_updates(&installed, &index, &trust, |_| None)[0].needs_consent);
}

// ---- catalogue list and install from it (V13-PLUGINS-PAGE) ----

#[test]
fn the_catalogue_offers_the_highest_version_of_each_plugin_once() {
    let s = Setup::new();
    assert!(catalogue_offers(&s.folders, &s.keys(), NOW).is_empty(), "no cached index, nothing offered");
    s.publish(5, &["1.0.0", "1.2.0", "1.1.0"]);
    refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap();
    let offers = catalogue_offers(&s.folders, &s.keys(), NOW);
    assert_eq!(offers.len(), 1);
    assert_eq!(offers[0].version.to_string(), "1.2.0");
    // Records made before names existed fall back to the id in the apps.
    assert_eq!(offers[0].name, None);
}

#[test]
fn an_expired_index_offers_nothing() {
    let s = Setup::new();
    s.publish(5, &["1.0.0"]);
    refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap();
    assert!(catalogue_offers(&s.folders, &s.keys(), NOW + 40 * DAY).is_empty());
}

#[test]
fn install_from_the_catalogue_checks_the_package_and_keeps_the_record() {
    let s = Setup::new();
    s.publish(5, &["1.0.0"]);
    refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap();
    let result = install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).unwrap();
    assert!(matches!(result.kind, InstallKind::Installed));
    assert_eq!(result.tier, Tier::External);
    // The stored record keeps the tier on a later load.
    assert_eq!(load_installed_with(&s.folders, EXTERNAL_ID, &s.keys()).unwrap().1, Tier::External);
    assert!(matches!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).unwrap().kind, InstallKind::AlreadyInstalled));
}

#[test]
fn install_from_the_catalogue_refuses_a_swapped_package_and_an_unknown_id() {
    let s = Setup::new();
    s.publish(5, &["1.0.0"]);
    refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap();
    assert!(matches!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), "com.example.other", None, NOW).unwrap_err(), PluginError::NotInCatalogue(_)));
    // Same size, different bytes: the record's hash refuses it and nothing is installed.
    let path = s.mirror.path().join(format!("{EXTERNAL_ID}-1.0.0.gantryplugin"));
    let mut bytes = std::fs::read(&path).unwrap();
    let last = bytes.len() - 1;
    bytes[last] ^= 1;
    std::fs::write(&path, bytes).unwrap();
    assert!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).is_err());
    assert!(list_installed(&s.folders).unwrap().is_empty());
}

// ---- consent (V13-PLUGINS-PAGE review H1, re-review M-A) ----

fn open_policy() -> bastion_core::policy::Policy {
    bastion_core::policy::Policy::default()
}

/// The user's "yes" to the question the page shows now for the example plugin.
fn yes(s: &Setup) -> Option<String> {
    let offer = catalogue_offers(&s.folders, &s.keys(), NOW).into_iter().find(|o| o.id == EXTERNAL_ID)?;
    Some(catalogue_consent(&s.folders, &s.keys(), &offer).token)
}

/// Publish versions of the example plugin; `open` adds `files = "open"` to that version.
fn publish_with(s: &Setup, sequence: u64, versions: &[(&str, bool)]) {
    let mut records = Vec::new();
    for (version, open) in versions {
        let mut text = manifest(EXTERNAL_ID, version);
        if *open {
            text = text.replace(r#"files = ["save"]"#, r#"files = ["save", "open"]"#);
        }
        let package = zip(&entries_for(&text));
        std::fs::write(s.mirror.path().join(format!("{EXTERNAL_ID}-{version}.gantryplugin")), &package).unwrap();
        let mut value = record_value(EXTERNAL_ID, version, "external", &package);
        if *open {
            value["permissions"]["files"] = serde_json::json!(["save", "open"]);
        }
        records.push(envelope(&to_bytes(&value), &[sig(&s.key, bastion_core::plugin::Purpose::ReleaseRecord)]));
    }
    std::fs::write(s.mirror.path().join(INDEX_FILE), signed_index(&s.key, &index_value(sequence, NOW - DAY, NOW + 20 * DAY, &records))).unwrap();
    refresh(&s.folders, &s.keys(), &s.source(), NOW).unwrap();
}

#[test]
fn a_first_install_from_the_catalogue_needs_consent_and_lists_every_permission() {
    let s = Setup::new();
    publish_with(&s, 5, &[("1.0.0", false)]);
    let offer = catalogue_offers(&s.folders, &s.keys(), NOW).remove(0);
    let consent = catalogue_consent(&s.folders, &s.keys(), &offer);
    assert!(consent.needed);
    assert!(consent.permissions.contains(&"Connect to the entry's host") && consent.permissions.contains(&"Save files you pick"));
    assert!(matches!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, None, NOW).unwrap_err(), PluginError::ConsentNeeded(_)));
    assert!(list_installed(&s.folders).unwrap().is_empty(), "nothing installed without consent");
    assert!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).is_ok());
}

#[test]
fn an_update_that_adds_permissions_is_refused_without_consent_and_allowed_with_it() {
    let s = Setup::new();
    publish_with(&s, 5, &[("1.0.0", false)]);
    install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).unwrap();
    publish_with(&s, 6, &[("1.0.0", false), ("1.1.0", true)]);
    let offer = catalogue_offers(&s.folders, &s.keys(), NOW).remove(0);
    let consent = catalogue_consent(&s.folders, &s.keys(), &offer);
    assert!(consent.needed);
    assert_eq!(consent.permissions, vec!["Open files you pick"], "only the added permission is listed");
    assert!(matches!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, None, NOW).unwrap_err(), PluginError::ConsentNeeded(_)));
    assert_eq!(list_installed(&s.folders).unwrap()[0].current.version, "1.0.0", "the refused update changed nothing");
    assert!(matches!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).unwrap().kind, InstallKind::Updated { .. }));
    assert_eq!(list_installed(&s.folders).unwrap()[0].current.version, "1.1.0");
}

#[test]
fn an_update_with_the_same_permissions_needs_no_consent() {
    let s = Setup::new();
    publish_with(&s, 5, &[("1.0.0", false)]);
    install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).unwrap();
    publish_with(&s, 6, &[("1.0.0", false), ("1.2.0", false)]);
    let offer = catalogue_offers(&s.folders, &s.keys(), NOW).remove(0);
    assert!(!catalogue_consent(&s.folders, &s.keys(), &offer).needed);
    assert!(matches!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, None, NOW).unwrap().kind, InstallKind::Updated { .. }));
}

// ---- installed name kept in installed.json (review L2) ----

#[test]
fn the_installed_name_is_stored_at_install_and_filled_in_for_old_entries() {
    let s = Setup::new();
    publish_with(&s, 5, &[("1.0.0", false)]);
    install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).unwrap();
    let p = list_installed(&s.folders).unwrap().remove(0);
    assert_eq!(p.current.name.as_deref(), Some("PostgreSQL"));
    // An entry written before 1.3 has no name: the first lookup reads the package once and writes it back.
    let file = s.folders.plugins_dir().join(EXTERNAL_ID).join("installed.json");
    let mut json: serde_json::Value = serde_json::from_slice(&std::fs::read(&file).unwrap()).unwrap();
    json["current"].as_object_mut().unwrap().remove("name");
    std::fs::write(&file, serde_json::to_vec(&json).unwrap()).unwrap();
    let old = list_installed(&s.folders).unwrap().remove(0);
    assert_eq!(old.current.name, None);
    assert_eq!(installed_name(&s.folders, &old).as_deref(), Some("PostgreSQL"));
    assert_eq!(list_installed(&s.folders).unwrap()[0].current.name.as_deref(), Some("PostgreSQL"), "migrated");
    // A control character in a hand-edited name makes the file count as changed.
    json["current"]["name"] = "Postgre\u{202E}SQL".into();
    std::fs::write(&file, serde_json::to_vec(&json).unwrap()).unwrap();
    assert!(list_installed(&s.folders).is_err());
}

#[test]
fn a_yes_to_one_offer_does_not_cover_a_wider_one_after_a_refresh() {
    // Re-review M-A: the user agreed to 1.0's permissions; the catalogue refreshed to 1.1, which
    // adds one, before the install ran. The old answer no longer matches, so nothing is installed.
    let s = Setup::new();
    publish_with(&s, 5, &[("1.0.0", false)]);
    let agreed = yes(&s).unwrap();
    publish_with(&s, 6, &[("1.0.0", false), ("1.1.0", true)]);
    assert!(matches!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, Some(&agreed), NOW).unwrap_err(), PluginError::ConsentNeeded(_)));
    assert!(list_installed(&s.folders).unwrap().is_empty());
    // A made-up answer is refused too; the answer to the question as it is now is accepted.
    assert!(matches!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, Some("00"), NOW).unwrap_err(), PluginError::ConsentNeeded(_)));
    assert!(install_from_catalogue(&s.folders, &s.keys(), &open_policy(), &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).is_ok());
}

#[test]
fn the_policy_applies_to_installs_from_the_catalogue() {
    // Re-review L-1: plugins off, not on the list, or External under "Official only".
    let s = Setup::new();
    publish_with(&s, 5, &[("1.0.0", false)]);
    let refused = |policy: bastion_core::policy::Policy| matches!(install_from_catalogue(&s.folders, &s.keys(), &policy, &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW), Err(PluginError::PolicyForbids(_)));
    assert!(refused(bastion_core::policy::Policy { plugins_disabled: true, ..open_policy() }));
    assert!(refused(bastion_core::policy::Policy { plugins_official_only: true, ..open_policy() }));
    assert!(refused(bastion_core::policy::Policy { plugins_allowed_ids: Some(["com.example.other".to_string()].into_iter().collect()), ..open_policy() }));
    assert!(list_installed(&s.folders).unwrap().is_empty());
    let listed = bastion_core::policy::Policy { plugins_allowed_ids: Some([EXTERNAL_ID.to_string()].into_iter().collect()), ..open_policy() };
    assert!(install_from_catalogue(&s.folders, &s.keys(), &listed, &s.source(), EXTERNAL_ID, yes(&s).as_deref(), NOW).is_ok());
}
