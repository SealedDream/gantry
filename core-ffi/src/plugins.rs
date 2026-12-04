//! PLUG-04b part 2: installed plugins, install from a file, remove, refreshing the catalogue
//! and the update plan, over `bastion_core::plugin`. `data_dir` is the app's data folder.
//!
//! The pinned keys are `bastion_core::plugin::pinned_keys()` (PLUG-12): an Official package
//! installs from a file when its signed `.sig` record lies beside it.
use std::path::PathBuf;

use bastion_core::plugin::{
    catalogue_consent, catalogue_offers, install_file, install_from_catalogue, installed_name, list_installed, load_cached, pinned_keys, plan_updates, refresh, remove, FolderCatalogue, HttpCatalogue, IndexDecision, IndexOutcome, InstallKind,
    PluginError, PluginFolders, RefreshOutcome, TrustState,
};

use crate::{FfiError, FfiResult};

/// `unverified` marks the one refusal the apps answer with a question (install it unverified?);
/// every other plugin error is `plugin`.
fn fail(e: PluginError) -> FfiError {
    let code = match e {
        PluginError::UnverifiedNotAllowed => "unverified",
        PluginError::ConsentNeeded(_) => "consent",
        _ => "plugin",
    };
    FfiError::Failed { message: e.to_string(), code: code.into() }
}

fn now() -> u64 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0)
}

fn folders(data_dir: &str) -> PluginFolders {
    PluginFolders::new(PathBuf::from(data_dir))
}

/// One installed plugin.
#[derive(uniffi::Record, Debug, Clone, PartialEq, Eq)]
pub struct InstalledPluginView {
    pub id: String,
    pub version: String,
    /// `official`, `external` or `unverified`.
    pub tier: String,
    /// The kept previous version, if any (restore).
    pub previous_version: Option<String>,
    /// The manifest's name (V13-PLUGINS-PAGE); `None` when the installed copy does not load.
    pub name: Option<String>,
}

/// The installed plugins, by id.
#[uniffi::export]
pub fn plugins_installed(data_dir: String) -> FfiResult<Vec<InstalledPluginView>> {
    let list = list_installed(&folders(&data_dir)).map_err(fail)?;
    Ok(list
        .into_iter()
        .map(|p| {
            // Stored in installed.json since 1.3; an older entry is read once and filled in.
            let name = installed_name(&folders(&data_dir), &p);
            InstalledPluginView { id: p.id, version: p.current.version, tier: p.current.tier, previous_version: p.previous.map(|v| v.version), name }
        })
        .collect())
}

/// Install a `.bastionplugin` file the user picked, with its release record when a `.sig` lies
/// beside it (`<stem>.sig` or `<id>-<version>.sig`); a record that does not verify refuses the
/// install. Without one the package is Unverified, so it installs only with `allow_unverified` (the setting "Allow unverified plugins").
/// Returns `installed`, `updated`, `restored` or `unchanged`.
#[uniffi::export]
pub fn plugin_install_file(data_dir: String, path: String, allow_unverified: bool) -> FfiResult<String> {
    let result = install_file(&folders(&data_dir), std::path::Path::new(&path), &pinned_keys(), allow_unverified).map_err(fail)?;
    Ok(match result.kind {
        InstallKind::Installed => "installed",
        InstallKind::Updated { .. } => "updated",
        InstallKind::RolledBack { .. } => "restored",
        InstallKind::AlreadyInstalled => "unchanged",
    }
    .into())
}

/// Remove plugin `id`; `delete_data` also deletes its data folder.
#[uniffi::export]
pub fn plugin_remove(data_dir: String, id: String, delete_data: bool) -> FfiResult<()> {
    remove(&folders(&data_dir), &id, delete_data).map(|_| ()).map_err(fail)
}

/// Fetch the catalogue index: the official catalogue, or the mirror folder `mirror` when set.
/// Returns `accepted`, `expired`, `clock-wrong`, `refused: <why>` or `unreachable: <why>`.
/// Nothing is changed unless it is accepted.
#[uniffi::export]
pub fn plugins_refresh(data_dir: String, mirror: Option<String>) -> FfiResult<String> {
    let folders = folders(&data_dir);
    let keys = pinned_keys();
    let outcome = match mirror {
        Some(dir) => refresh(&folders, &keys, &FolderCatalogue(dir.into()), now()),
        None => refresh(&folders, &keys, &HttpCatalogue::official(), now()),
    }
    .map_err(fail)?;
    Ok(match outcome {
        RefreshOutcome::Unreachable(why) => format!("unreachable: {why}"),
        RefreshOutcome::Checked(IndexDecision::Refused(why)) => format!("refused: {why:?}"),
        RefreshOutcome::Checked(IndexDecision::Accepted { clock_looks_wrong: true, .. }) => "clock-wrong".into(),
        RefreshOutcome::Checked(IndexDecision::Accepted { outcome: IndexOutcome::Usable(_), .. }) => "accepted".into(),
        RefreshOutcome::Checked(IndexDecision::Accepted { outcome: IndexOutcome::Expired(_), .. }) => "expired".into(),
        RefreshOutcome::Checked(IndexDecision::Accepted { .. }) => "clock-wrong".into(),
    })
}

/// One update the cached catalogue offers.
#[derive(uniffi::Record, Debug, Clone, PartialEq, Eq)]
pub struct PluginUpdateView {
    pub id: String,
    pub from: String,
    pub to: String,
    pub tier: String,
    /// The update asks for new permissions: ask the user first.
    pub needs_consent: bool,
}

/// The updates the cached, usable index offers. Empty when there is no usable index.
#[uniffi::export]
pub fn plugins_updates(data_dir: String) -> FfiResult<Vec<PluginUpdateView>> {
    let folders = folders(&data_dir);
    let keys = pinned_keys();
    let Some(IndexOutcome::Usable(index)) = load_cached(&folders, &keys, now()) else { return Ok(Vec::new()) };
    let trust = TrustState::load(&folders.trust_path()).map_err(fail)?;
    let installed = list_installed(&folders).map_err(fail)?;
    let permissions_of = |p: &bastion_core::plugin::Installed| bastion_core::plugin::load_installed(&folders, &p.id).ok().map(|(package, _)| package.manifest.permissions);
    Ok(plan_updates(&installed, &index, &trust, permissions_of)
        .into_iter()
        .map(|u| PluginUpdateView { id: u.id, from: u.from, to: u.record.version.to_string(), tier: format!("{:?}", u.record.tier).to_lowercase(), needs_consent: u.needs_consent })
        .collect())
}

/// One plugin the catalogue offers (V13-PLUGINS-PAGE). `name` and `description` come only from
/// the signed release record; records made before them have neither, and the apps show the id.
#[derive(uniffi::Record, Debug, Clone, PartialEq, Eq)]
pub struct CatalogueEntryView {
    pub id: String,
    pub name: Option<String>,
    pub description: Option<String>,
    pub version: String,
    /// `official` or `external`.
    pub tier: String,
    /// The installed version, if any.
    pub installed_version: Option<String>,
    /// Installing asks the user first (review H1): a first install, or an update that adds permissions.
    pub needs_consent: bool,
    /// What to list in that question: every permission for a first install, the added ones for an update.
    pub consent_permissions: Vec<String>,
    /// Pass back to [`plugin_install_catalogue`] after the user says yes to this question.
    pub consent_token: String,
}

/// What the cached, usable index offers: the highest version of each plugin this app runs.
/// Empty when there is no usable index (refresh first).
#[uniffi::export]
pub fn plugins_catalogue(data_dir: String) -> FfiResult<Vec<CatalogueEntryView>> {
    let folders = folders(&data_dir);
    let installed = list_installed(&folders).map_err(fail)?;
    let keys = pinned_keys();
    Ok(catalogue_offers(&folders, &keys, now())
        .into_iter()
        .map(|r| {
            let consent = catalogue_consent(&folders, &keys, &r);
            CatalogueEntryView {
            needs_consent: consent.needed,
            consent_permissions: consent.permissions.into_iter().map(String::from).collect(),
            consent_token: consent.token,
            installed_version: installed.iter().find(|p| p.id == r.id).map(|p| p.current.version.clone()),
            tier: format!("{:?}", r.tier).to_lowercase(),
            version: r.version.to_string(),
            id: r.id,
            name: r.name,
            description: r.description,
        }})
        .collect())
}

/// Install (or update to) the catalogue's version of `id`, fetched from the official catalogue or
/// the mirror folder `mirror`. `consent_token`: the entry's `consent_token` after the user said yes
/// to its question; an entry with `needs_consent` fails with code `consent` without it, or when
/// the offer changed since (a refresh). The managed policy applies (a broken policy refuses).
/// Returns `installed`, `updated`, `restored` or `unchanged`.
#[uniffi::export]
pub fn plugin_install_catalogue(data_dir: String, id: String, mirror: Option<String>, consent_token: Option<String>) -> FfiResult<String> {
    let folders = folders(&data_dir);
    let keys = pinned_keys();
    // Fail closed: an unreadable policy counts as plugins off (as the broker's view does).
    let policy = crate::policy::effective().unwrap_or_else(|_| bastion_core::policy::Policy { plugins_disabled: true, ..Default::default() });
    let consent = consent_token.as_deref();
    let result = match mirror {
        Some(dir) => install_from_catalogue(&folders, &keys, &policy, &FolderCatalogue(dir.into()), &id, consent, now()),
        None => install_from_catalogue(&folders, &keys, &policy, &HttpCatalogue::official(), &id, consent, now()),
    }
    .map_err(fail)?;
    Ok(match result.kind {
        InstallKind::Installed => "installed",
        InstallKind::Updated { .. } => "updated",
        InstallKind::RolledBack { .. } => "restored",
        InstallKind::AlreadyInstalled => "unchanged",
    }
    .into())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_empty_folder_lists_nothing_and_offers_no_update() {
        let dir = tempfile::tempdir().unwrap();
        let d = dir.path().display().to_string();
        assert!(plugins_installed(d.clone()).unwrap().is_empty());
        assert!(plugins_updates(d.clone()).unwrap().is_empty());
        // No mirror index: unreachable, and nothing is written.
        let mirror = tempfile::tempdir().unwrap();
        assert!(plugins_refresh(d.clone(), Some(mirror.path().display().to_string())).unwrap().starts_with("unreachable"));
        assert!(plugin_remove(d.clone(), "com.example.none".into(), false).is_err());
        assert!(plugin_install_file(d, dir.path().join("missing.bastionplugin").display().to_string(), true).is_err());
    }

    #[test]
    fn an_unverified_refusal_has_its_own_code() {
        assert_eq!(fail(PluginError::UnverifiedNotAllowed).code(), "unverified");
        assert_eq!(fail(PluginError::RecordTooLarge).code(), "plugin");
    }
}
