//! Where the apps keep their per-user data, shared by the CLI so it never keeps a second copy of
//! the rules. Native Mac: `~/Library/Application Support/Gantry`; Native Windows:
//! `%APPDATA%\Gantry`. Both apps copy the old `Bastion` folder into `Gantry` on first launch and
//! then read only `Gantry`, so the old name is not a fallback here.
//!
//! MSIX: a packaged Gantry writes `%APPDATA%` to
//! `%LOCALAPPDATA%\Packages\<family>\LocalCache\Roaming`. A process inside the package (the
//! `bastion` execution alias) sees that through the normal `%APPDATA%` path; a process outside
//! it does not, so [`data_dir_candidates`] also lists the packaged copy.
use std::path::{Path, PathBuf};

/// The data folder name of the Native apps.
pub const NATIVE_DIR: &str = "Gantry";
/// The data folder name of the paused Tauri app.
pub const TAURI_DIR: &str = "Bastion Tauri";

/// The environment the paths come from; a struct so tests never read the real one.
#[derive(Debug, Clone, Default)]
pub struct Env {
    pub home: Option<PathBuf>,
    pub appdata: Option<PathBuf>,
    pub local_appdata: Option<PathBuf>,
    pub xdg_data_home: Option<PathBuf>,
}

impl Env {
    pub fn current() -> Self {
        let var = |k: &str| std::env::var_os(k).filter(|v| !v.is_empty()).map(PathBuf::from);
        Env { home: var("HOME"), appdata: var("APPDATA"), local_appdata: var("LOCALAPPDATA"), xdg_data_home: var("XDG_DATA_HOME") }
    }
}

/// The per-user base folder the apps put their data folder in.
pub fn base_dir(env: &Env) -> Option<PathBuf> {
    if cfg!(target_os = "macos") {
        env.home.as_ref().map(|h| h.join("Library/Application Support"))
    } else if cfg!(windows) {
        env.appdata.clone()
    } else {
        env.xdg_data_home.clone().or_else(|| env.home.as_ref().map(|h| h.join(".local/share")))
    }
}

/// The Native app's data folder (`<base>/Gantry`).
pub fn native_data_dir(env: &Env) -> Option<PathBuf> {
    base_dir(env).map(|b| b.join(NATIVE_DIR))
}

/// MSIX copies of the Native data folder: `<LOCALAPPDATA>/Packages/*Gantry*/LocalCache/Roaming/Gantry`
/// that exist, sorted for a stable order.
pub fn msix_data_dirs(local_appdata: &Path) -> Vec<PathBuf> {
    let Ok(entries) = std::fs::read_dir(local_appdata.join("Packages")) else { return Vec::new() };
    let mut dirs: Vec<PathBuf> = entries
        .flatten()
        .filter(|e| e.file_name().to_string_lossy().to_ascii_lowercase().contains("gantry"))
        .map(|e| e.path().join("LocalCache").join("Roaming").join(NATIVE_DIR))
        .filter(|d| d.is_dir())
        .collect();
    dirs.sort();
    dirs
}

/// The folder name the app itself sees for `dir`. A packaged app sees its
/// `Packages\<family>\LocalCache\Roaming\Gantry` as `%APPDATA%\Gantry`, and its IPC pipe name is
/// derived from that path, so a CLI outside the package must use it for the endpoint (files such
/// as the token are still read from `dir`). Any other folder is returned unchanged.
pub fn app_view_of(dir: &Path, env: &Env) -> PathBuf {
    let is_msix = env.local_appdata.as_ref().is_some_and(|local| {
        dir.strip_prefix(local.join("Packages")).is_ok_and(|rest| {
            let parts: Vec<_> = rest.components().map(|c| c.as_os_str().to_string_lossy().to_ascii_lowercase()).collect();
            parts.len() == 4 && parts[1] == "localcache" && parts[2] == "roaming" && parts[3] == NATIVE_DIR.to_ascii_lowercase()
        })
    });
    match (is_msix, &env.appdata) {
        (true, Some(appdata)) => appdata.join(NATIVE_DIR),
        _ => dir.to_path_buf(),
    }
}

/// Every folder an app may be using, most likely first: Native, the MSIX copies (Windows only),
/// then Tauri. Callers pick the one whose app is running or that has data, else the first.
pub fn data_dir_candidates(env: &Env) -> Vec<PathBuf> {
    let Some(base) = base_dir(env) else { return Vec::new() };
    let mut out = vec![base.join(NATIVE_DIR)];
    if cfg!(windows) {
        if let Some(local) = &env.local_appdata {
            out.extend(msix_data_dirs(local));
        }
    }
    out.push(base.join(TAURI_DIR));
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    fn env(root: &Path) -> Env {
        Env {
            home: Some(root.join("home")),
            appdata: Some(root.join("Roaming")),
            local_appdata: Some(root.join("Local")),
            xdg_data_home: Some(root.join("xdg")),
        }
    }

    #[test]
    fn native_folder_is_gantry_not_bastion() {
        let t = tempfile::tempdir().unwrap();
        let d = native_data_dir(&env(t.path())).unwrap();
        assert_eq!(d.file_name().unwrap(), "Gantry");
        #[cfg(target_os = "macos")]
        assert_eq!(d, t.path().join("home/Library/Application Support/Gantry"));
        #[cfg(windows)]
        assert_eq!(d, t.path().join("Roaming").join("Gantry"));
    }

    #[test]
    fn candidates_start_with_native_and_end_with_tauri() {
        let t = tempfile::tempdir().unwrap();
        let c = data_dir_candidates(&env(t.path()));
        assert_eq!(c.first(), native_data_dir(&env(t.path())).as_ref());
        assert_eq!(c.last().unwrap().file_name().unwrap(), "Bastion Tauri");
        assert!(c.iter().all(|d| d.file_name().unwrap() != "Bastion"));
    }

    #[test]
    fn no_base_gives_no_candidates() {
        assert!(data_dir_candidates(&Env::default()).is_empty());
    }

    #[test]
    fn msix_dirs_found_only_for_gantry_packages_that_have_data() {
        let t = tempfile::tempdir().unwrap();
        let pk = t.path().join("Packages");
        let gantry = pk.join("Gantry.Gantry_abc123").join("LocalCache/Roaming/Gantry");
        std::fs::create_dir_all(&gantry).unwrap();
        std::fs::create_dir_all(pk.join("Other.App_x/LocalCache/Roaming/Gantry")).unwrap();
        std::fs::create_dir_all(pk.join("Gantry.Empty_y/LocalCache")).unwrap();
        assert_eq!(msix_data_dirs(t.path()), vec![gantry]);
        assert!(msix_data_dirs(&t.path().join("missing")).is_empty());
    }

    #[test]
    fn msix_copy_maps_to_the_path_the_packaged_app_sees() {
        let t = tempfile::tempdir().unwrap();
        let e = env(t.path());
        let copy = t.path().join("Local/Packages/Gantry.Test_x/LocalCache/Roaming/Gantry");
        assert_eq!(app_view_of(&copy, &e), t.path().join("Roaming").join("Gantry"));
        let plain = t.path().join("Roaming/Gantry");
        assert_eq!(app_view_of(&plain, &e), plain);
        let other = t.path().join("Local/Packages/Gantry.Test_x/LocalCache/Roaming/Bastion Tauri");
        assert_eq!(app_view_of(&other, &e), other);
    }

    #[test]
    fn virtual_and_real_msix_paths_give_the_same_pipe_name() {
        let t = tempfile::tempdir().unwrap();
        let e = env(t.path());
        let virt = t.path().join("Roaming").join("Gantry");
        let real = t.path().join("Local/Packages/Gantry.Test_x/LocalCache/Roaming/Gantry");
        assert_eq!(crate::ipc::pipe_hash(&virt, &e), crate::ipc::pipe_hash(&real, &e));
        // A different library (tests) still gets its own pipe.
        assert_ne!(crate::ipc::pipe_hash(&virt, &e), crate::ipc::pipe_hash(&t.path().join("lib"), &e));
    }

    #[cfg(windows)]
    #[test]
    fn windows_candidates_include_msix_copy() {
        let t = tempfile::tempdir().unwrap();
        let m = t.path().join("Local/Packages/Gantry_p/LocalCache/Roaming/Gantry");
        std::fs::create_dir_all(&m).unwrap();
        assert_eq!(data_dir_candidates(&env(t.path()))[1], m);
    }
}
