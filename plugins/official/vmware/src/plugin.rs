//! The plugin component (feature `plugin`): a vCenter dashboard and a host → VM → snapshot tree.
//!
//! Every request goes through the core's `http.send` with `with-login`: the core adds the
//! entry's login as HTTP Basic (manifest `[http] auth`), so this code never sees it and holds no
//! session token. The entry is read-only unless its "Allow changes (power, snapshots)" field is
//! on; then each power or snapshot action is confirmed first (`ui.confirm`), and forced actions
//! say they are forced. Connecting to a VM asks the app through `open.connection`, which the
//! user confirms in the app's own sheet.

use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;

use bastion_plugin_sdk::bindings::bastion::plugin::events::{ChildrenAsk, RowsAsk};
use bastion_plugin_sdk::bindings::bastion::plugin::ui::{Cell, Column, MenuItem, Row, Tree, TreeItem};
use bastion_plugin_sdk::http::{self as http, Method};
use bastion_plugin_sdk::library;
use bastion_plugin_sdk::open::{self, Protocol};
use bastion_plugin_sdk::ui::{self, Axis, BannerLevel, Component, ConfirmKind, EmptyState, Tone, ViewBuilder};
use bastion_plugin_sdk::{host, log, task, Failure, Input, NodeId, Plugin, Task, View};

use crate::api::{backend, backend_for, calls, check_id, set_backend, Access, Backend, Call, Error, Power};
use crate::model::{Host, PowerState, Vm};
use crate::Response;

/// Node ids of the dashboard, in the order [`dashboard`] adds them.
pub const TOOLBAR: NodeId = 1;
pub const REFRESH: NodeId = 2;
pub const SUMMARY: NodeId = 3;
/// Messages: a busy mark, a banner, or an empty label.
pub const STATUS: NodeId = 4;
/// The row of tiles (API 1.6 `stat`): VMs, vCPU, memory, hosts.
pub const HOSTS: NodeId = 5;
pub const TABLE: NodeId = 6;
/// Design audit U88: the heading of the selected VM's snapshots ("Snapshots of web").
pub const SNAP_TITLE: NodeId = 7;
/// The selected VM's snapshots, with Revert and Delete in their menu. Was the host → VM → snapshot tree, which
/// listed every VM a second time under the table.
pub const TREE: NodeId = 8;
/// The toolbar's actions on the selected VM (design audit U88, as the Proxmox view's connect buttons).
pub const SSH: NodeId = 9;
pub const RDP: NodeId = 10;
pub const VNC: NodeId = 11;
pub const START: NodeId = 12;
pub const SHUTDOWN: NodeId = 13;
pub const REBOOT: NodeId = 14;
pub const SUSPEND: NodeId = 15;
pub const STOP: NodeId = 16;
pub const RESET: NodeId = 17;
pub const SAVE: NodeId = 18;
pub const SNAPSHOT: NodeId = 19;
/// Design audit U88 follow-up: the VM table and the snapshot pane share a resizable split.
pub const SPLIT: NodeId = 30;
/// The snapshot pane: its header bar (title, Revert, Delete) over the snapshot list or "No snapshots".
pub const SNAP_PANE: NodeId = 31;
pub const SNAP_BAR: NodeId = 32;
pub const REVERT: NodeId = 33;
pub const DELETE_SNAP: NodeId = 34;
pub const SNAP_EMPTY: NodeId = 35;

/// vCenter's VM list (REST) has no guest OS, IP or uptime; ESXi's inventory has them (design audit U89). The
/// managed-object id is the row key, not a column.
pub const COLUMNS: [&str; 4] = ["Name", "State", "vCPU", "Memory"];
pub const ESXI_COLUMNS: [&str; 7] = ["Name", "State", "Guest OS", "IP", "Uptime", "vCPU", "Memory"];

/// The VM table's columns for the entry's backend.
pub fn columns() -> &'static [&'static str] {
    if backend() == Backend::Soap { &ESXI_COLUMNS } else { &COLUMNS }
}
pub const TREE_COLUMNS: [&str; 4] = ["Name", "State", "vCPU", "Memory"];

/// The entry field that allows power and snapshot actions (manifest `connection_types.fields`).
pub const ALLOW_CHANGES: &str = "allow-changes";

/// The name of a snapshot taken from the tree.
pub const SNAPSHOT_NAME: &str = "Taken in Gantry";
/// Entry field: take a disk-only snapshot before each connect (API 1.3 plan, section 4). Needs "Allow changes".
pub const SNAPSHOT_BEFORE_CONNECT: &str = "snapshot-before-connect";
/// The name of that snapshot.
pub const CONNECT_SNAPSHOT_NAME: &str = "Taken by Gantry before connect";
/// The tree's node id in the library-sidebar view (its only node, the root).
pub const SIDEBAR_TREE: NodeId = 0;
/// The view name the app opens for the library sidebar (plugin API 1.3).
pub const SIDEBAR: &str = "sidebar";

/// The dashboard, laid out like the Proxmox one: a toolbar with the summary, a message line,
/// four tiles (VMs, vCPU, memory, hosts), the VM table and the host → VM tree.
/// vSphere's REST lists give no live usage, so the tiles show what running VMs are given.
pub fn dashboard(summary: &str, status: Component, hosts: &[Host], vms: &[Vm], rows: usize) -> Vec<ui::Node> {
    dashboard_with(summary, status, hosts, vms, rows, None, false)
}

/// The toolbar's VM actions: (node, menu id, label, icon). The menu id is what the row menu sends.
pub const ACTIONS: [(NodeId, &str, &str, &str); 11] = [
    (SSH, "connect-ssh", "SSH", "ssh"),
    (RDP, "connect-rdp", "RDP", "rdp"),
    (VNC, "connect-vnc", "VNC", "vnc"),
    (START, "start", "Start", "power-start"),
    (SHUTDOWN, "shutdown", "Shut Down Guest", "power-shutdown"),
    (REBOOT, "reboot", "Restart Guest", "power-reboot"),
    (SUSPEND, "suspend", "Suspend", "power-suspend"),
    (STOP, "stop", "Power Off (Forced)", "power-stop"),
    (RESET, "reset", "Reset (Forced)", "power-reset"),
    (SAVE, "save-connection", "Save as Connection…", "folder-add"),
    (SNAPSHOT, "snapshot-take", "Take Snapshot", "snapshot"),
];

/// Whether a toolbar action applies to the selected VM: connect and save when one is selected; power by its state and
/// snapshots only while changes are allowed.
pub fn action_enabled(id: &str, vm: Option<&Vm>, may_change: bool) -> bool {
    let Some(v) = vm else { return false };
    match id {
        "connect-ssh" | "connect-rdp" | "connect-vnc" | "save-connection" => true,
        "snapshot-take" => may_change,
        _ => may_change && power_of(id).is_some_and(|p| power_actions(v.power()).contains(&p)),
    }
}

/// The toolbar's action buttons, the snapshot heading and the snapshot list for this selection (sent again when it
/// changes; the list is sent again so both apps reload it). Revert and Delete are off until a snapshot is selected.
pub fn selection_nodes(vm: Option<&Vm>, may_change: bool) -> Vec<ui::Node> {
    let mut out: Vec<ui::Node> = ACTIONS
        .iter()
        .map(|(id, menu, label, icon)| ui::Node { id: *id, parent: Some(TOOLBAR), component: ui::icon_button(label, icon, action_enabled(menu, vm, may_change)) })
        .collect();
    let title = vm.map_or_else(|| "Snapshots: select a VM".to_string(), |v| format!("Snapshots of {}", if v.name.is_empty() { &v.vm } else { &v.name }));
    out.push(ui::Node { id: SNAP_TITLE, parent: Some(SNAP_BAR), component: ui::label(&title) });
    out.extend(snapshot_buttons(false));
    out.push(ui::Node { id: TREE, parent: Some(SNAP_PANE), component: snapshot_tree() });
    out
}

/// Revert and Delete for the snapshot pane: on only with a selected snapshot and changes allowed.
pub fn snapshot_buttons(on: bool) -> [ui::Node; 2] {
    [
        ui::Node { id: REVERT, parent: Some(SNAP_BAR), component: ui::icon_button("Revert to Snapshot", "snapshot-revert", on) },
        ui::Node { id: DELETE_SNAP, parent: Some(SNAP_BAR), component: ui::icon_button("Delete Snapshot", "trash", on) },
    ]
}

/// What a selection patch removes: the empty state of the previous VM (the list replaces it).
pub const SELECTION_REMOVES: [NodeId; 1] = [SNAP_EMPTY];

/// "No snapshots" in place of the list when the selected VM has none.
pub fn no_snapshots() -> ui::Node {
    ui::Node { id: SNAP_EMPTY, parent: Some(SNAP_PANE), component: Component::EmptyState(EmptyState { title: "No snapshots".into(), text: String::new() }) }
}

fn snapshot_tree() -> Component {
    Component::Tree(Tree { columns: SNAPSHOT_COLUMNS.iter().map(|t| Column { title: (*t).into(), sortable: false, editable: false }).collect() })
}

pub const SNAPSHOT_COLUMNS: [&str; 3] = ["Name", "Created", "Description"];

/// `2026-11-01T10:00:00.123Z` as `2026-11-01 10:00`; "—" when absent or not a time.
pub fn created_text(ts: &str) -> String {
    let ok = ts.len() >= 16 && ts.as_bytes().get(10) == Some(&b'T') && ts[..16].chars().all(|c| c.is_ascii_digit() || "-:T".contains(c));
    if ok { format!("{} {}", &ts[..10], &ts[11..16]) } else { "—".into() }
}

/// [`dashboard`] with the selected VM: its actions enabled in the toolbar and its snapshots below the table.
pub fn dashboard_with(summary: &str, status: Component, hosts: &[Host], vms: &[Vm], rows: usize, selected: Option<&Vm>, may_change: bool) -> Vec<ui::Node> {
    let mut b = ViewBuilder::new(ui::stack());
    let root = b.root();
    assert_eq!(b.add(root, Component::Toolbar), TOOLBAR);
    assert_eq!(b.add(TOOLBAR, ui::icon_button("Refresh", "refresh", true)), REFRESH);
    assert_eq!(b.add(TOOLBAR, ui::label(summary)), SUMMARY);
    assert_eq!(b.add(root, status), STATUS);
    assert_eq!(b.add(root, ui::row()), HOSTS);
    let mut table = ui::table(columns());
    if let Component::Table(t) = &mut table {
        t.total_rows = Some(rows as u64);
    }
    assert_eq!(b.add(root, table), TABLE);
    let sel = selection_nodes(selected, may_change);
    // Placeholders keep the ids in order; the real split and pane are put in place below (ids 7 and 8 stay as before).
    assert_eq!(b.add(root, ui::label("")), SNAP_TITLE);
    assert_eq!(b.add(root, snapshot_tree()), TREE);
    for n in sel.iter().filter(|n| n.parent == Some(TOOLBAR)) {
        assert_eq!(b.add(TOOLBAR, n.component.clone()), n.id);
    }
    if !hosts.is_empty() || !vms.is_empty() {
        for tile in tiles(hosts, vms) {
            b.add(HOSTS, tile);
        }
    }
    snapshot_pane(b.finish(), &sel)
}

/// Moves the table into a vertical split with the snapshot pane under it: header bar (title, Revert, Delete) and the
/// snapshot list. Node order is parent before child, as the core checks.
fn snapshot_pane(nodes: Vec<ui::Node>, sel: &[ui::Node]) -> Vec<ui::Node> {
    let mut out = Vec::with_capacity(nodes.len() + 6);
    for mut n in nodes {
        match n.id {
            SNAP_TITLE | TREE => continue,
            TABLE => {
                out.push(ui::Node { id: SPLIT, parent: Some(0), component: Component::Split(Axis::Vertical) });
                n.parent = Some(SPLIT);
                out.push(n);
                out.push(ui::Node { id: SNAP_PANE, parent: Some(SPLIT), component: ui::stack() });
                out.push(ui::Node { id: SNAP_BAR, parent: Some(SNAP_PANE), component: Component::Toolbar });
                out.extend(sel.iter().filter(|s| s.parent == Some(SNAP_BAR) || s.parent == Some(SNAP_PANE)).cloned());
            }
            _ => out.push(n),
        }
    }
    out
}

/// The four tiles. Values stay under 32 characters.
pub fn tiles(hosts: &[Host], vms: &[Vm]) -> [Component; 4] {
    let on: Vec<&Vm> = vms.iter().filter(|v| v.power() == PowerState::Running).collect();
    let cpus_on: u64 = on.iter().filter_map(|v| v.cpu_count).sum();
    let cpus_all: u64 = vms.iter().filter_map(|v| v.cpu_count).sum();
    let mem_on: u64 = on.iter().filter_map(|v| v.memory_mib).sum();
    let mem_all: u64 = vms.iter().filter_map(|v| v.memory_mib).sum();
    let connected = hosts.iter().filter(|h| h.connection_state == "CONNECTED").count();
    let gib = |m: u64| m as f64 / 1024.0;
    [
        ui::stat("VMs", &format!("{} / {}", on.len(), vms.len()), &format!("{} off", vms.len() - on.len()), None),
        ui::stat("vCPU", &format!("{cpus_on} on"), &format!("{cpus_all} configured"), None),
        ui::stat("Memory", &format!("{:.1} GiB on", gib(mem_on)), &format!("{:.1} GiB configured", gib(mem_all)), None),
        ui::stat("Hosts", &format!("{connected} / {} connected", hosts.len()), &host_names(hosts), None),
    ]
}

/// The host names for the Hosts tile, cut to fit one line.
fn host_names(hosts: &[Host]) -> String {
    let all = hosts.iter().map(|h| if h.name.is_empty() { h.host.as_str() } else { h.name.as_str() }).collect::<Vec<_>>().join(", ");
    if all.chars().count() <= 40 { all } else { format!("{}…", all.chars().take(39).collect::<String>()) }
}

/// A host's state in the vSphere Client's words.
pub fn host_state(h: &Host) -> &'static str {
    match (h.connection_state.as_str(), h.power_state.as_deref()) {
        ("CONNECTED", Some("STANDBY")) => "Standby",
        ("CONNECTED", Some("POWERED_OFF")) => "Powered off",
        ("CONNECTED", _) => "Connected",
        ("DISCONNECTED", _) => "Disconnected",
        ("NOT_RESPONDING", _) => "Not responding",
        _ => "Unknown",
    }
}

/// The message line when the server lists no VMs (design audit U78).
pub fn empty_vms() -> Component {
    Component::EmptyState(EmptyState { title: "No virtual machines".into(), text: format!("This {} lists no VMs.", server_name()) })
}

/// Uptime as the Proxmox view writes it: days and hours, or hours and minutes; "—" for none.
pub fn uptime(secs: u64) -> String {
    let (d, h, m) = (secs / 86_400, secs / 3_600 % 24, secs / 60 % 60);
    match (secs, d) {
        (0, _) => "—".into(),
        (_, 0) => format!("{h} h {m} m"),
        _ => format!("{d} d {h} h"),
    }
}

/// An unknown value in the table.
fn none() -> Cell {
    Cell::Text("—".into())
}

fn memory(mib: Option<u64>) -> String {
    mib.map_or(String::new(), |m| format!("{:.1} GiB", m as f64 / 1024.0))
}

fn state_text(v: &Vm) -> &'static str {
    match v.power() {
        PowerState::Running => "Powered on",
        PowerState::Stopped => "Powered off",
        PowerState::Suspended => "Suspended",
        PowerState::Unknown => "Unknown",
    }
}

/// The state dot's tone: powered off dims the row.
fn tone(v: &Vm) -> Tone {
    match v.power() {
        PowerState::Running => Tone::Good,
        PowerState::Suspended => Tone::Warning,
        PowerState::Stopped => Tone::Off,
        PowerState::Unknown => Tone::Neutral,
    }
}

fn cpus(v: &Vm) -> Cell {
    v.cpu_count.map_or(Cell::Text(String::new()), |n| Cell::Number(n as f64))
}

/// One table row per VM, by name.
pub fn rows(vms: &[Vm]) -> Vec<Row> {
    let mut list: Vec<&Vm> = vms.iter().collect();
    list.sort_by(|a, b| a.name.to_lowercase().cmp(&b.name.to_lowercase()));
    list.into_iter()
        .map(|v| Row {
            key: v.vm.clone(),
            cells: if backend() == Backend::Soap {
                vec![
                    ui::status_cell(tone(v), &v.name),
                    Cell::Text(state_text(v).into()),
                    v.guest_os.clone().map_or_else(none, Cell::Text),
                    v.ip.map_or_else(none, |ip| Cell::Text(ip.to_string())),
                    v.uptime_secs.filter(|_| v.power() == PowerState::Running).map_or_else(none, |s| Cell::Text(uptime(s))),
                    cpus(v),
                    Cell::Text(memory(v.memory_mib)),
                ]
            } else {
                vec![ui::status_cell(tone(v), &v.name), Cell::Text(state_text(v).into()), cpus(v), Cell::Text(memory(v.memory_mib))]
            },
        })
        .collect()
}

fn item(id: &str, title: &str) -> MenuItem {
    MenuItem { id: id.into(), title: title.into() }
}

/// The power actions a VM in this state can take.
pub fn power_actions(state: PowerState) -> &'static [Power] {
    match state {
        PowerState::Stopped | PowerState::Suspended => &[Power::Start],
        PowerState::Running => &[Power::Shutdown, Power::Reboot, Power::Suspend, Power::Stop, Power::Reset],
        PowerState::Unknown => &[],
    }
}

fn power_id(p: Power) -> &'static str {
    match p {
        Power::Start => "start",
        Power::Shutdown => "shutdown",
        Power::Reboot => "reboot",
        Power::Stop => "stop",
        Power::Reset => "reset",
        Power::Suspend => "suspend",
    }
}

fn power_of(id: &str) -> Option<Power> {
    [Power::Start, Power::Shutdown, Power::Reboot, Power::Stop, Power::Reset, Power::Suspend].into_iter().find(|p| power_id(*p) == id)
}

fn power_title(p: Power) -> &'static str {
    match p {
        Power::Start => "Start",
        Power::Shutdown => "Shut Down Guest",
        Power::Reboot => "Restart Guest",
        Power::Stop => "Power Off (Forced)",
        Power::Reset => "Reset (Forced)",
        Power::Suspend => "Suspend",
    }
}

/// The text of a power confirmation. Forced actions say so.
pub fn power_prompt(p: Power, name: &str) -> String {
    match p {
        Power::Start => format!("Start {name}?"),
        Power::Shutdown => format!("Shut down {name}? VMware Tools asks the guest to shut down."),
        Power::Reboot => format!("Restart {name}? VMware Tools asks the guest to restart."),
        Power::Stop => format!("Power off {name}? This is forced, like pulling the plug: unsaved work in the guest is lost."),
        Power::Reset => format!("Reset {name}? This is forced, like pressing reset: unsaved work in the guest is lost."),
        Power::Suspend => format!("Suspend {name}?"),
    }
}

/// A VM's context menu: connect always (`open`, the double-click, picks RDP for Windows guests and SSH
/// otherwise); power and snapshots only when changes are allowed.
pub fn vm_menu(v: &Vm, may_change: bool) -> Vec<MenuItem> {
    let mut m = vec![item("open", "Connect"), item("connect-ssh", "Connect by SSH"), item("connect-rdp", "Connect by RDP"), item("connect-vnc", "Connect by VNC"), item("save-connection", "Save as Connection…")];
    if may_change {
        m.extend(power_actions(v.power()).iter().map(|p| item(power_id(*p), power_title(*p))));
        m.push(item("snapshot-take", "Take Snapshot"));
    }
    m
}

/// VMware Tools' guest family (`WINDOWS`, `LINUX`, …) as a library OS hint.
pub fn os_hint(family: Option<&str>) -> Option<&'static str> {
    match family?.to_ascii_uppercase().as_str() {
        "WINDOWS" => Some("windows"),
        "LINUX" => Some("linux"),
        "" => None,
        _ => Some("other"),
    }
}

/// What a VM is proposed as: RDP for Windows, SSH otherwise; the user can change it.
pub fn proposal(name: &str, host: Option<std::net::IpAddr>, family: Option<&str>) -> library::Proposal {
    let os = os_hint(family);
    let protocol = if os == Some("windows") { library::Protocol::Rdp } else { library::Protocol::Ssh };
    let label: String = name.trim().chars().take(128).collect();
    library::Proposal { label: label.trim().to_string(), host: host.map(|ip| ip.to_string()), protocol, os_hint: os.map(str::to_string) }
}

/// The status line after the sheet.
pub fn saved_text(n: u32) -> String {
    match n {
        0 => "No connection saved.".into(),
        1 => "Saved 1 connection.".into(),
        n => format!("Saved {n} connections."),
    }
}

/// A tree item per VM; it expands to its snapshots.
pub fn vm_items(vms: &[Vm], may_change: bool) -> Vec<TreeItem> {
    vms.iter()
        .map(|v| TreeItem {
            key: v.vm.clone(),
            label: if v.name.is_empty() { v.vm.clone() } else { v.name.clone() },
            icon: None,
            has_children: true,
            cells: vec![Cell::Text(state_text(v).into()), cpus(v), Cell::Text(memory(v.memory_mib))],
            menu: vm_menu(v, may_change),
        })
        .collect()
}

/// The key of a snapshot item: `vm-42/snapshot-7`.
fn snapshot_key(vm: &str, snapshot: &str) -> String {
    format!("{vm}/{snapshot}")
}

/// Splits and checks a snapshot key.
pub fn parse_snapshot_key(key: &str) -> Option<(&str, &str)> {
    let (vm, snap) = key.split_once('/')?;
    Some((check_id(vm, "vm").ok()?, check_id(snap, "snapshot").ok()?))
}

/// Runs one call through the core's `http.send`, with the entry's login.
pub async fn run<R>(c: Call<R>, access: Access) -> Result<R, Error> {
    c.check(access)?;
    let method = match c.request.method {
        crate::Method::Get => Method::Get,
        crate::Method::Post => Method::Post,
        crate::Method::Delete => Method::Delete,
    };
    let mut req = http::request(method, &c.request.target);
    let soap = c.request.target == crate::soap::SDK;
    req.headers.push(("Accept".into(), if soap { "text/xml" } else { "application/json" }.into()));
    if !c.request.body.is_empty() {
        req.headers.push(("Content-Type".into(), if soap { "text/xml; charset=utf-8" } else { "application/json" }.into()));
        if soap {
            req.headers.push(("SOAPAction".into(), "\"urn:vim25/8.0.0.0\"".into()));
        }
        req.body = c.request.body.clone();
    }
    req.with_login = true;
    req.timeout_ms = Some(20_000);
    let resp = http::send(&req).await.map_err(|f| Error::Transport(describe(&f)))?;
    c.finish(Response { status: resp.status, body: resp.body })
}

pub fn describe(failure: &Failure) -> String {
    match failure {
        Failure::Denied(why) | Failure::Invalid(why) | Failure::Io(why) => why.clone(),
        Failure::TimedOut => "The server did not answer in time.".into(),
        Failure::Cancelled => "Cancelled.".into(),
    }
}

/// What the user sees when a call fails, in plain words.
pub fn message(e: &Error) -> String {
    match e {
        Error::Status(401, _) => format!("{} refused the login. Check the entry's user and password.", server_name()),
        Error::Status(403, _) => "The account may not do this. Reading needs the Read-only role; power and snapshots need a role that allows them.".into(),
        Error::Status(404, _) if backend() == Backend::Rest => "No vCenter REST API here. For a standalone ESXi host, use the VMware ESXi entry type.".into(),
        Error::Status(code, text) if text.is_empty() => format!("The server answered {code}."),
        Error::Status(code, text) => format!("The server answered {code}: {text}"),
        Error::Parse(_) => format!("The server's answer was not what {} sends.", server_name()),
        Error::Transport(why) | Error::Refused(why) => why.clone(),
    }
}

/// "vCenter" or "ESXi", for the user's words.
pub fn server_name() -> &'static str {
    match backend() {
        Backend::Rest => "vCenter",
        Backend::Soap => "ESXi",
    }
}

/// The entry field the core adds with the entry's connection type (`:type`, design D).
pub const TYPE_FIELD: &str = ":type";

/// The backend for a view: the view name when it is a connection type, else the entry's type.
pub fn backend_of_view(name: &str) -> Backend {
    if name != SIDEBAR {
        return backend_for(name);
    }
    let ty = host::entry().and_then(|e| e.fields.into_iter().find(|(k, _)| k == TYPE_FIELD).map(|(_, v)| v)).unwrap_or_default();
    backend_for(&ty)
}

/// Whether the entry allows power and snapshot changes. Off unless the field says `true`.
fn field_on(key: &str) -> bool {
    host::entry().is_some_and(|e| e.fields.iter().any(|(k, v)| k == key && v == "true"))
}

pub fn may_change() -> bool {
    field_on(ALLOW_CHANGES)
}

/// A snapshot before each connect: both entry toggles on.
pub fn snapshot_before_connect() -> bool {
    may_change() && field_on(SNAPSHOT_BEFORE_CONNECT)
}

/// The library-sidebar view: one tree, nothing else (the core refuses more).
pub fn sidebar_view() -> Vec<ui::Node> {
    let tree = Component::Tree(Tree { columns: vec![] });
    ViewBuilder::new(tree).finish()
}

fn access() -> Access {
    if may_change() {
        Access::MayChange
    } else {
        Access::ReadOnly
    }
}

#[derive(Default)]
pub struct Vmware {
    /// This helper serves the library-sidebar tree: no prompts there, so no changes are offered.
    sidebar: std::cell::Cell<bool>,
    rows: RefCell<Vec<Row>>,
    /// The VM selected in the dashboard table (design audit U88): the toolbar acts on it, the snapshot tree lists it.
    selected: RefCell<Option<String>>,
    /// The snapshot selected in the snapshot pane (its tree key): Revert and Delete act on it.
    selected_snapshot: RefCell<Option<String>>,
    /// The VMs the tree last listed, by id: their name and state for menus and prompts.
    vms: RefCell<HashMap<String, Vm>>,
}

fn show(view: View, status: Component) {
    let _ = view.patch(vec![ui::Node { id: STATUS, parent: Some(0), component: status }], vec![]);
}

impl Vmware {
    async fn refresh(self: Rc<Self>, view: View) {
        show(view, Component::Progress(None));
        let result = async {
            let hosts = run(calls::hosts(), Access::ReadOnly).await?;
            let vms = run(calls::vms(), Access::ReadOnly).await?;
            Ok::<_, Error>((hosts, vms))
        }
        .await;
        let (summary, status, hosts, vms, rows) = match result {
            Ok((mut hosts, vms)) => {
                let rows = rows(&vms);
                self.remember(&vms);
                let on = vms.iter().filter(|v| v.power() == PowerState::Running).count();
                hosts.sort_by(|a, b| a.name.cmp(&b.name));
                // Design audit U78: say so when the server has no VMs, instead of an empty table.
                let status = if vms.is_empty() { empty_vms() } else { ui::label("") };
                (format!("{} · {on} of {} VMs on", server_name(), rows.len()), status, hosts, vms, rows)
            }
            Err(e) => {
                log::warn("refresh failed");
                (String::new(), ui::banner(BannerLevel::Error, &message(&e)), Vec::new(), Vec::new(), Vec::new())
            }
        };
        let count = rows.len();
        *self.rows.borrow_mut() = rows;
        // The table is sent again, so the app drops its selection: the plugin's goes too.
        *self.selected.borrow_mut() = None;
        if let Err(e) = view.set(dashboard(&summary, status, &hosts, &vms, count)) {
            log::error(&format!("view refused: {e:?}"));
        }
    }

    fn selected_vm(&self) -> Option<Vm> {
        let key = self.selected.borrow().clone()?;
        self.vms.borrow().get(&key).cloned()
    }

    fn remember(&self, vms: &[Vm]) {
        let mut map = self.vms.borrow_mut();
        for v in vms {
            map.insert(v.vm.clone(), v.clone());
        }
    }

    /// The VM's name for a prompt: from the last listing, else asked of vCenter, else its id.
    async fn name_of(&self, vm: &str) -> String {
        let known = self.vms.borrow().get(vm).map(|v| v.name.clone()).filter(|n| !n.is_empty());
        if let Some(n) = known {
            return n;
        }
        match calls::name(vm) {
            Ok(c) => run(c, Access::ReadOnly).await.ok().filter(|n| !n.is_empty()).unwrap_or_else(|| vm.to_string()),
            Err(_) => vm.to_string(),
        }
    }

    async fn children_of(self: Rc<Self>, parent: Option<String>) -> Result<Vec<TreeItem>, Error> {
        let Some(parent) = parent else {
            let hosts = run(calls::hosts(), Access::ReadOnly).await?;
            return Ok(hosts
                .into_iter()
                .map(|h| TreeItem {
                    label: if h.name.is_empty() { h.host.clone() } else { h.name.clone() },
                    key: h.host,
                    icon: None,
                    has_children: true,
                    cells: vec![Cell::Text(h.connection_state.to_lowercase()), Cell::Null, Cell::Null],
                    menu: vec![],
                })
                .collect());
        };
        if parent.starts_with("host-") {
            let vms = run(calls::vms_on(&parent)?, Access::ReadOnly).await?;
            self.remember(&vms);
            return Ok(vm_items(&vms, may_change() && !self.sidebar.get()));
        }
        let snaps = match run(calls::snapshots(&parent)?, Access::ReadOnly).await {
            Err(Error::Status(404, _)) if backend() == Backend::Rest => return Err(Error::Refused("Snapshots in the REST API need vCenter 9.0 or later.".into())),
            other => other?,
        };
        let menu = if may_change() && !self.sidebar.get() { vec![item("snapshot-revert", "Revert to Snapshot"), item("snapshot-delete", "Delete Snapshot")] } else { vec![] };
        Ok(snaps
            .into_iter()
            .map(|s| TreeItem {
                key: snapshot_key(&parent, &s.snapshot),
                label: if s.name.is_empty() { s.snapshot.clone() } else { s.name },
                icon: None,
                has_children: false,
                cells: vec![Cell::Text(created_text(&s.created)), Cell::Text(if s.description.is_empty() { "—".into() } else { s.description })],
                menu: menu.clone(),
            })
            .collect())
    }

    /// The double-click protocol: RDP for a Windows guest (VMware Tools' family), SSH otherwise.
    async fn default_protocol(&self, vm: &str) -> Protocol {
        let windows = match calls::identity(vm) {
            Ok(c) => run(c, Access::ReadOnly).await.ok().and_then(|i| i.family).is_some_and(|f| f.eq_ignore_ascii_case("WINDOWS")),
            Err(_) => false,
        };
        if windows { Protocol::Rdp } else { Protocol::Ssh }
    }

    /// Connects to a VM: the address from VMware Tools, then the app's own confirm sheet.
    /// `None` when the user cancelled the app's sheet: nothing happened, so no status line (design audit U91).
    async fn connect(self: Rc<Self>, view: View, vm: String, protocol: Protocol) -> Result<Option<String>, Error> {
        let name = self.name_of(&vm).await;
        let Some(ip) = run(calls::address(&vm)?, Access::ReadOnly).await? else {
            return Err(Error::Refused(format!("VMware Tools reports no address for {name}.")));
        };
        let _ = view;
        // The entry's two toggles are the consent; the core's open sheet that follows confirms the connect.
        if snapshot_before_connect() {
            run(calls::take_snapshot(&vm, CONNECT_SNAPSHOT_NAME)?, Access::MayChange).await?;
        }
        let opened = open::connection(&open::request(protocol, &ip.to_string(), &name)).await.map_err(|f| Error::Transport(describe(&f)))?;
        Ok(opened.then(|| format!("Opened {name} at {ip}.")))
    }

    /// Save as Connection (`library.propose`, API 1.6): the VM's name, its VMware Tools address
    /// when it reports one, and the OS family from VMware Tools. Only reads go to the server;
    /// the user picks folder, protocol, host and credential in the app's sheet.
    async fn save_connection(&self, vm: &str) -> Result<Option<String>, Error> {
        let name = self.name_of(vm).await;
        let host = match calls::address(vm) {
            Ok(c) => run(c, Access::ReadOnly).await.ok().flatten(),
            Err(_) => None,
        };
        let family = match calls::identity(vm) {
            Ok(c) => run(c, Access::ReadOnly).await.ok().and_then(|i| i.family),
            Err(_) => None,
        };
        let p = proposal(&name, host, family.as_deref());
        match library::propose(&[p]).await {
            Ok(n) => Ok(Some(saved_text(n))),
            Err(Failure::Cancelled) => Ok(None),
            Err(f) => Err(Error::Transport(describe(&f))),
        }
    }

    /// A change: confirmed first, then sent; `None` when the user said no.
    async fn change(&self, prompt: String, c: Call<()>, done: String) -> Result<Option<String>, Error> {
        c.check(access())?;
        if !ui::confirm(ConfirmKind::Other, &prompt).await.map_err(|f| Error::Transport(describe(&f)))? {
            return Ok(None);
        }
        run(c, access()).await?;
        Ok(Some(done))
    }

    async fn menu(self: Rc<Self>, view: View, key: String, id: String) {
        let outcome: Result<Option<String>, Error> = async {
            let protocol = match id.as_str() {
                "connect-ssh" => Some(Protocol::Ssh),
                "connect-rdp" => Some(Protocol::Rdp),
                "connect-vnc" => Some(Protocol::Vnc),
                _ => None,
            };
            let protocol = match (protocol, id.as_str()) {
                (None, "open") => Some(self.default_protocol(&key).await),
                (p, _) => p,
            };
            if let Some(p) = protocol {
                return self.clone().connect(view, key, p).await;
            }
            if let Some(p) = power_of(&id) {
                let name = self.name_of(&key).await;
                return self.change(power_prompt(p, &name), calls::power(&key, p)?, format!("{}: sent to {name}.", power_title(p))).await;
            }
            match id.as_str() {
                "save-connection" => self.save_connection(&key).await,
                "snapshot-take" => {
                    let name = self.name_of(&key).await;
                    self.change(format!("Take a snapshot of {name}? Disks only, without memory."), calls::take_snapshot(&key, SNAPSHOT_NAME)?, format!("Snapshot taken of {name}.")).await
                }
                "snapshot-revert" | "snapshot-delete" => {
                    let (vm, snap) = parse_snapshot_key(&key).ok_or_else(|| Error::Refused("not a snapshot".into()))?;
                    let name = self.name_of(vm).await;
                    if id == "snapshot-revert" {
                        self.change(format!("Revert {name} to snapshot {snap}? Changes since the snapshot are lost."), calls::revert_snapshot(vm, snap)?, format!("{name} reverted.")).await
                    } else {
                        self.change(format!("Delete snapshot {snap} of {name}? This cannot be undone."), calls::delete_snapshot(vm, snap)?, "Snapshot deleted.".into()).await
                    }
                }
                _ => Ok(None),
            }
        }
        .await;
        match outcome {
            _ if self.sidebar.get() => {} // the sidebar has no status line; the core's sheet is the feedback
            Ok(Some(text)) if id.starts_with("connect-") || id == "open" || id == "save-connection" => show(view, ui::label(&text)),
            Ok(Some(text)) => {
                self.clone().refresh(view).await;
                show(view, ui::label(&text));
            }
            Ok(None) => {}
            Err(e) => show(view, ui::banner(BannerLevel::Error, &message(&e))),
        }
    }
}

impl Plugin for Vmware {
    fn start() -> Self {
        Vmware::default()
    }

    fn open_view(self: Rc<Self>, view: View, name: String) -> Task {
        set_backend(backend_of_view(&name));
        if name == SIDEBAR {
            self.sidebar.set(true);
            if let Err(e) = view.set(sidebar_view()) {
                log::error(&format!("sidebar refused: {e:?}"));
            }
            return bastion_plugin_sdk::done();
        }
        task(async move {
            let _ = view.set(dashboard("Loading", Component::Progress(None), &[], &[], 0));
            self.refresh(view).await;
        })
    }

    fn command(self: Rc<Self>, id: String, view: Option<View>) -> Task {
        match (id.as_str(), view) {
            ("refresh" | "refresh-esxi", Some(view)) => task(self.refresh(view)),
            _ => bastion_plugin_sdk::done(),
        }
    }

    fn input(self: Rc<Self>, view: View, node: NodeId, input: Input) -> Task {
        match (node, input) {
            (REFRESH, Input::Pressed) => task(self.refresh(view)),
            (SIDEBAR_TREE, Input::Menu((key, id))) if self.sidebar.get() => task(self.menu(view, key, id)),
            (TREE, Input::Menu((key, id))) => task(self.menu(view, key, id)),
            (TREE, Input::Selected(keys)) => {
                let key = keys.into_iter().next();
                let on = key.is_some() && may_change() && !self.sidebar.get();
                *self.selected_snapshot.borrow_mut() = key;
                if let Err(e) = view.patch(snapshot_buttons(on).to_vec(), vec![]) {
                    log::error(&format!("view refused: {e:?}"));
                }
                bastion_plugin_sdk::done()
            }
            (REVERT | DELETE_SNAP, Input::Pressed) => {
                let Some(key) = self.selected_snapshot.borrow().clone() else { return bastion_plugin_sdk::done() };
                let id = if node == REVERT { "snapshot-revert" } else { "snapshot-delete" };
                task(self.menu(view, key, id.into()))
            }
            (TABLE, Input::Selected(keys)) => {
                *self.selected.borrow_mut() = keys.into_iter().next();
                *self.selected_snapshot.borrow_mut() = None;
                if let Err(e) = view.patch(selection_nodes(self.selected_vm().as_ref(), may_change()), SELECTION_REMOVES.to_vec()) {
                    log::error(&format!("view refused: {e:?}"));
                }
                bastion_plugin_sdk::done()
            }
            (n, Input::Pressed) if ACTIONS.iter().any(|(id, ..)| *id == n) => {
                let Some(vm) = self.selected.borrow().clone() else { return bastion_plugin_sdk::done() };
                let id = ACTIONS.iter().find(|(i, ..)| *i == n).map(|(_, m, ..)| (*m).to_string()).unwrap_or_default();
                task(self.menu(view, vm, id))
            }
            _ => bastion_plugin_sdk::done(),
        }
    }

    fn rows(self: Rc<Self>, ask: RowsAsk) -> Task {
        let all = self.rows.borrow();
        let start = (ask.offset as usize).min(all.len());
        let end = start.saturating_add(ask.count as usize).min(all.len()).min(start + ui::MAX_ROWS);
        let _ = ui::provide_rows(ask.ask, &all[start..end], Some(all.len() as u64));
        bastion_plugin_sdk::done()
    }

    fn children(self: Rc<Self>, ask: ChildrenAsk) -> Task {
        task(async move {
            // Design audit U88: the dashboard's tree lists the selected VM's snapshots, nothing when none is selected.
            let pane_root = !self.sidebar.get() && ask.node == TREE && ask.parent.is_none();
            let parent = if !self.sidebar.get() && ask.node == TREE && ask.parent.is_none() {
                match self.selected.borrow().clone() {
                    Some(vm) => Some(vm),
                    None => {
                        let _ = ui::provide_children(ask.ask, &[]);
                        return;
                    }
                }
            } else {
                ask.parent
            };
            match self.children_of(parent).await {
                Ok(items) => {
                    let _ = ui::provide_children(ask.ask, &items);
                    // "No snapshots" in place of an empty list (the next selection sends the list again).
                    if pane_root && items.is_empty() {
                        let _ = View(ask.view).patch(vec![no_snapshots()], vec![TREE]);
                    }
                }
                Err(e) => ui::refuse(ask.ask, &message(&e)),
            }
        })
    }
}

#[cfg(target_arch = "wasm32")]
bastion_plugin_sdk::export_plugin!(Vmware);

#[cfg(test)]
mod tests {
    use super::*;
    use bastion_plugin_sdk::bindings::bastion::plugin::events::{ChildrenAsk, Event, OpenView, ReplyValue, UiEvent};
    use bastion_plugin_sdk::bindings::bastion::plugin::types::HttpResponse;
    use bastion_plugin_sdk::testing::{reply, run_plugin, Call as CoreCall, FakeCore};

    const VMS: &str = r#"[
      {"vm":"vm-42","name":"web","power_state":"POWERED_ON","cpu_count":2,"memory_size_MiB":2048},
      {"vm":"vm-43","name":"dns","power_state":"POWERED_OFF","cpu_count":1,"memory_size_MiB":512}
    ]"#;

    fn ok(body: &str) -> Result<ReplyValue, Failure> {
        Ok(ReplyValue::Http(HttpResponse { status: 200, headers: vec![], body: body.as_bytes().to_vec() }))
    }

    fn status(id: u32, code: u16, body: &[u8]) -> Vec<Event> {
        vec![reply(id, Ok(ReplyValue::Http(HttpResponse { status: code, headers: vec![], body: body.to_vec() })))]
    }

    fn server(id: u32, call: &CoreCall) -> Vec<Event> {
        match call {
            CoreCall::HttpSend(r) if r.target == "/api/vcenter/host" => vec![reply(id, ok(r#"[{"host":"host-21","name":"esx1","connection_state":"CONNECTED"}]"#))],
            CoreCall::HttpSend(r) if r.target == "/api/vcenter/vm" => vec![reply(id, ok(VMS))],
            CoreCall::HttpSend(_) => status(id, 404, b""),
            _ => vec![],
        }
    }

    fn last_view(core: &FakeCore) -> Vec<ui::Node> {
        core.plain_calls().into_iter().rev().find_map(|c| match c {
            CoreCall::SetView(_, nodes) => Some(nodes.clone()),
            _ => None,
        }).expect("a view")
    }

    fn open() -> Event {
        Event::OpenView(OpenView { view: 1, name: "vcenter".into() })
    }

    #[test]
    fn the_dashboard_passes_the_checks() {
        assert_eq!(ui::check(&dashboard("Loading", Component::Progress(None), &[], &[], 0)), Ok(()));
        assert_eq!(ui::check(&dashboard("Not loaded", ui::banner(BannerLevel::Error, &"x".repeat(500)), &[], &[], 10_000)), Ok(()));
        let many: Vec<Host> = (0..40)
            .map(|i| Host { host: format!("host-{i}"), name: "e".repeat(80), connection_state: "CONNECTED".into(), power_state: None })
            .collect();
        let view = dashboard("vCenter · 0 of 0 VMs on", ui::label(""), &many, &[], 0);
        assert_eq!(ui::check(&view), Ok(()));
        assert_eq!(view.iter().filter(|n| n.parent == Some(HOSTS)).count(), 4, "VMs, vCPU, memory, hosts");
    }

    #[test]
    fn opening_reads_the_vms_through_the_core_with_the_login() {
        let core = run_plugin::<Vmware>(FakeCore::new().respond(server).with(open()));
        let sent: Vec<_> = core.plain_calls().into_iter().filter_map(|c| match c {
            CoreCall::HttpSend(r) => Some(r.clone()),
            _ => None,
        }).collect();
        assert_eq!(sent.iter().map(|r| r.target.as_str()).collect::<Vec<_>>(), vec!["/api/vcenter/host", "/api/vcenter/vm"]);
        for r in &sent {
            assert_eq!(r.method, Method::Get);
            assert!(r.with_login, "the core adds the login");
            assert!(r.body.is_empty());
            assert!(r.headers.iter().all(|(n, _)| !n.eq_ignore_ascii_case("authorization") && !n.eq_ignore_ascii_case("vmware-api-session-id")), "the plugin never sets a credential");
        }
        let view = last_view(&core);
        assert!(matches!(&view.iter().find(|n| n.id == SUMMARY).unwrap().component, Component::Label(t) if t == "vCenter · 1 of 2 VMs on"), "{:?}", view.iter().find(|n| n.id == SUMMARY).unwrap());
        let tile: Vec<_> = view.iter().filter(|n| n.parent == Some(HOSTS)).map(|n| &n.component).collect();
        assert!(matches!(tile[0], Component::Stat(t) if t.title == "VMs" && t.value == "1 / 2"), "{:?}", tile[0]);
        assert!(matches!(tile[3], Component::Stat(t) if t.value == "1 / 1 connected" && t.detail == "esx1"), "{:?}", tile[3]);
        assert!(matches!(&view.iter().find(|n| n.id == TABLE).unwrap().component, Component::Table(t) if t.total_rows == Some(2)));
    }

    #[test]
    fn uptime_reads_like_the_proxmox_view() {
        assert_eq!(uptime(0), "—");
        assert_eq!(uptime(93_720), "1 d 2 h");
        assert_eq!(uptime(4_500), "1 h 15 m");
    }

    #[test]
    fn rows_show_state_cpus_and_memory() {
        let vms: Vec<Vm> = serde_json::from_str(VMS).unwrap();
        let r = rows(&vms);
        assert_eq!(r.len(), 2);
        // Sorted by name: dns before web.
        assert_eq!(r[0].key, "vm-43");
        assert_eq!(r[1].key, "vm-42");
        assert!(matches!(&r[1].cells[0], Cell::Status(s) if s.tone == Tone::Good), "name first, with a state dot");
        assert!(matches!(&r[0].cells[0], Cell::Status(s) if s.tone == Tone::Off), "powered off dims the row");
        assert!(matches!(&r[1].cells[1], Cell::Text(t) if t == "Powered on"), "power state in words");
        assert!(matches!(&r[0].cells[1], Cell::Text(t) if t == "Powered off"));
        assert!(matches!(&r[1].cells[2], Cell::Number(n) if *n == 2.0));
        assert!(matches!(&r[1].cells[3], Cell::Text(t) if t == "2.0 GiB"));
        assert_eq!(r[1].cells.len(), COLUMNS.len());
    }

    #[test]
    fn a_refused_login_shows_a_banner_in_plain_words() {
        let core = run_plugin::<Vmware>(
            FakeCore::new()
                .respond(|id, c| match c {
                    CoreCall::HttpSend(_) => status(id, 401, br#"{"error_type":"UNAUTHENTICATED","messages":[]}"#),
                    _ => vec![],
                })
                .with(open()),
        );
        let view = last_view(&core);
        assert!(matches!(&view.iter().find(|n| n.id == STATUS).unwrap().component, Component::Banner(b) if b.text.contains("refused the login")));
        // An ESXi host without the REST API answers 404.
        let core = run_plugin::<Vmware>(FakeCore::new().respond(|id, c| match c {
            CoreCall::HttpSend(_) => status(id, 404, b""),
            _ => vec![],
        }).with(open()));
        let view = last_view(&core);
        assert!(matches!(&view.iter().find(|n| n.id == STATUS).unwrap().component, Component::Banner(b) if b.text.contains("ESXi")));
        // A login the core cannot give is passed on as the core's words.
        let core = run_plugin::<Vmware>(
            FakeCore::new()
                .respond(|id, c| match c {
                    CoreCall::HttpSend(_) => vec![reply(id, Err(Failure::Denied("the entry's login is not available".into())))],
                    _ => vec![],
                })
                .with(open())
                .with(Event::Ui(UiEvent { view: 1, node: REFRESH, input: Input::Pressed })),
        );
        let view = last_view(&core);
        assert!(matches!(&view.iter().find(|n| n.id == STATUS).unwrap().component, Component::Banner(b) if b.text.contains("not available")));
    }

    #[test]
    fn changes_never_leave_a_read_only_plugin() {
        let c = calls::power("vm-42", crate::api::Power::Start).unwrap();
        // Refused before `http.send`: the future is ready at once, with no core to call.
        assert!(matches!(block(run(c, Access::ReadOnly)), Err(Error::Refused(_))));
    }

    fn entry(allow: bool) -> bastion_plugin_sdk::Entry {
        bastion_plugin_sdk::Entry {
            id: "e1".into(),
            name: "vc".into(),
            host: "vc.lab".into(),
            port: 443,
            fields: vec![(ALLOW_CHANGES.into(), allow.to_string())],
        }
    }

    fn tree_server(id: u32, call: &CoreCall) -> Vec<Event> {
        match call {
            CoreCall::HttpSend(r) if r.target == "/api/vcenter/vm?hosts=host-21" => vec![reply(id, ok(VMS))],
            CoreCall::HttpSend(r) if r.target == "/api/vcenter/vm/vm-43/snapshots" => vec![reply(id, ok("[]"))],
            CoreCall::HttpSend(r) if r.target == "/api/vcenter/vm/vm-42/snapshots" => vec![reply(id, ok(r#"[{"snapshot":"snapshot-7","name":"before patch"}]"#))],
            CoreCall::HttpSend(r) if r.target == "/api/vcenter/vm/vm-42/guest/networking/interfaces" => {
                vec![reply(id, ok(r#"[{"ip":{"ip_addresses":[{"ip_address":"fe80::1"},{"ip_address":"10.0.0.5","state":"PREFERRED"}]}}]"#))]
            }
            CoreCall::HttpSend(r) if r.target == "/api/vcenter/vm/vm-42" => vec![reply(id, ok(r#"{"name":"web","power_state":"POWERED_ON"}"#))],
            CoreCall::HttpSend(r) if r.method != Method::Get => status(id, 204, b""),
            CoreCall::Confirm(..) => vec![reply(id, Ok(ReplyValue::Confirmed(true)))],
            CoreCall::OpenConnection(_) => vec![reply(id, Ok(ReplyValue::Connection(true)))],
            _ => server(id, call),
        }
    }

    fn children(core: &FakeCore) -> Vec<(u32, Vec<TreeItem>)> {
        core.plain_calls().into_iter().filter_map(|c| match c {
            CoreCall::ProvideChildren(a, items) => Some((*a, items.clone())),
            _ => None,
        }).collect()
    }

    fn sent(core: &FakeCore) -> Vec<(Method, String)> {
        core.plain_calls().into_iter().filter_map(|c| match c {
            CoreCall::HttpSend(r) => Some((r.method, r.target.clone())),
            _ => None,
        }).collect()
    }

    fn menu(key: &str, id: &str) -> Event {
        Event::Ui(UiEvent { view: 1, node: TREE, input: Input::Menu((key.into(), id.into())) })
    }

    #[test]
    fn the_tree_lists_hosts_vms_and_snapshots() {
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(false));
        let core = run_plugin::<Vmware>(core
            // Hosts and VMs are browsed in the library sidebar's tree; the dashboard's tree lists snapshots only.
            .with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: SIDEBAR_TREE, parent: None }))
            .with(Event::Children(ChildrenAsk { ask: 2, view: 1, node: SIDEBAR_TREE, parent: Some("host-21".into()) }))
            .with(Event::Children(ChildrenAsk { ask: 3, view: 1, node: TREE, parent: Some("vm-42".into()) })));
        let c = children(&core);
        assert_eq!(c[0].1.iter().map(|i| i.key.as_str()).collect::<Vec<_>>(), vec!["host-21"]);
        assert_eq!(c[1].1.iter().map(|i| i.key.as_str()).collect::<Vec<_>>(), vec!["vm-42", "vm-43"]);
        // Read-only: connect only, no power or snapshot items.
        let ids: Vec<_> = c[1].1[0].menu.iter().map(|m| m.id.as_str()).collect();
        assert_eq!(ids, vec!["open", "connect-ssh", "connect-rdp", "connect-vnc", "save-connection"]);
        assert_eq!(c[2].1[0].key, "vm-42/snapshot-7");
        assert!(c[2].1[0].menu.is_empty());
    }

    #[test]
    fn allowed_changes_add_power_by_state_and_forced_ones_say_so() {
        let vms: Vec<Vm> = serde_json::from_str(VMS).unwrap();
        let on: Vec<_> = vm_menu(&vms[0], true).into_iter().map(|m| m.id).collect();
        assert!(on.contains(&"stop".to_string()) && on.contains(&"shutdown".to_string()) && !on.contains(&"start".to_string()));
        let off: Vec<_> = vm_menu(&vms[1], true).into_iter().map(|m| m.id).collect();
        assert!(off.contains(&"start".to_string()) && !off.contains(&"stop".to_string()));
        assert!(power_prompt(Power::Stop, "web").contains("forced"));
        assert!(power_prompt(Power::Reset, "web").contains("forced"));
        assert!(!power_prompt(Power::Shutdown, "web").contains("forced"));
    }

    fn select(key: &str) -> Event {
        Event::Ui(UiEvent { view: 1, node: TABLE, input: Input::Selected(vec![key.into()]) })
    }

    fn press(node: NodeId) -> Event {
        Event::Ui(UiEvent { view: 1, node, input: Input::Pressed })
    }

    #[test]
    fn the_toolbar_and_snapshots_follow_the_selected_vm() {
        let vms: Vec<Vm> = serde_json::from_str(VMS).unwrap();
        // Nothing selected: every action is off and the heading asks for a VM.
        let none = selection_nodes(None, true);
        assert!(none.iter().filter(|n| n.parent == Some(TOOLBAR)).all(|n| matches!(&n.component, Component::Button(b) if !b.enabled)));
        assert!(matches!(&none.iter().find(|n| n.id == SNAP_TITLE).unwrap().component, Component::Label(t) if t == "Snapshots: select a VM"));
        // A running VM with changes allowed: connect, its power actions and snapshot on; Start off.
        let on = selection_nodes(Some(&vms[0]), true);
        let enabled = |id: NodeId| matches!(&on.iter().find(|n| n.id == id).unwrap().component, Component::Button(b) if b.enabled);
        assert!(enabled(SSH) && enabled(STOP) && enabled(SNAPSHOT) && enabled(SAVE) && !enabled(START));
        assert!(matches!(&on.iter().find(|n| n.id == SNAP_TITLE).unwrap().component, Component::Label(t) if t == "Snapshots of web"));
        // Read-only: connect and save only.
        let ro = selection_nodes(Some(&vms[0]), false);
        assert!(ro.iter().all(|n| match (&n.component, n.id) { (Component::Button(b), SSH | RDP | VNC | SAVE) => b.enabled, (Component::Button(b), _) => !b.enabled, _ => true }));
        assert_eq!(ui::check(&dashboard_with("x", ui::label(""), &[], &vms, 2, Some(&vms[0]), true)), Ok(()));
    }

    #[test]
    fn the_dashboard_tree_lists_the_selected_vms_snapshots() {
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(true));
        let core = run_plugin::<Vmware>(core
            .with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: TREE, parent: None }))
            .with(select("vm-42"))
            .with(Event::Children(ChildrenAsk { ask: 2, view: 1, node: TREE, parent: None })));
        let c = children(&core);
        assert!(c[0].1.is_empty(), "no VM selected, no snapshots");
        assert_eq!(c[1].1.iter().map(|i| i.key.as_str()).collect::<Vec<_>>(), vec!["vm-42/snapshot-7"]);
        assert_eq!(c[1].1[0].menu.iter().map(|m| m.id.as_str()).collect::<Vec<_>>(), vec!["snapshot-revert", "snapshot-delete"]);
    }

    #[test]
    fn the_snapshot_pane_sits_under_the_table_in_a_split() {
        let vms: Vec<Vm> = serde_json::from_str(VMS).unwrap();
        let view = dashboard_with("x", ui::label(""), &[], &vms, 2, Some(&vms[0]), true);
        assert_eq!(ui::check(&view), Ok(()));
        let parent = |id: NodeId| view.iter().find(|n| n.id == id).unwrap().parent;
        assert!(matches!(view.iter().find(|n| n.id == SPLIT).unwrap().component, Component::Split(Axis::Vertical)));
        assert_eq!((parent(TABLE), parent(SNAP_PANE)), (Some(SPLIT), Some(SPLIT)));
        assert_eq!((parent(SNAP_BAR), parent(TREE)), (Some(SNAP_PANE), Some(SNAP_PANE)));
        assert_eq!((parent(SNAP_TITLE), parent(REVERT), parent(DELETE_SNAP)), (Some(SNAP_BAR), Some(SNAP_BAR), Some(SNAP_BAR)));
        assert!(matches!(&view.iter().find(|n| n.id == TREE).unwrap().component, Component::Tree(t) if t.columns.iter().map(|c| c.title.as_str()).eq(["Name", "Created", "Description"])));
        assert_eq!((created_text("2026-11-01T10:00:00.5Z"), created_text("")), ("2026-11-01 10:00".to_string(), "—".to_string()));
    }

    #[test]
    fn a_selected_snapshot_turns_on_revert_and_an_empty_vm_shows_no_snapshots() {
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(true));
        let core = run_plugin::<Vmware>(core
            .with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: SIDEBAR_TREE, parent: Some("host-21".into()) }))
            .with(select("vm-42"))
            .with(Event::Ui(UiEvent { view: 1, node: TREE, input: Input::Selected(vec!["vm-42/snapshot-7".into()]) }))
            .with(press(REVERT))
            .with(select("vm-43"))
            .with(Event::Children(ChildrenAsk { ask: 2, view: 1, node: TREE, parent: None })));
        let patches: Vec<(Vec<ui::Node>, Vec<u32>)> = core.plain_calls().into_iter().filter_map(|c| match c {
            CoreCall::PatchView(_, up, rm) => Some((up.clone(), rm.clone())),
            _ => None,
        }).collect();
        let on = |id: NodeId| patches.iter().flat_map(|(u, _)| u.iter()).filter(|n| n.id == id).map(|n| matches!(&n.component, Component::Button(b) if b.enabled)).collect::<Vec<_>>();
        assert_eq!(on(REVERT), vec![false, true, false], "off on a VM selection, on with a snapshot, off on the next VM");
        assert!(patches.iter().any(|(u, rm)| u.iter().any(|n| n.id == SNAP_EMPTY) && rm.contains(&TREE)), "vm-43 has none");
        assert!(patches.iter().any(|(_, rm)| rm.contains(&SNAP_EMPTY)), "a selection removes the empty state");
        let confirms = core.plain_calls().into_iter().filter(|c| matches!(c, CoreCall::Confirm(..))).count();
        assert_eq!(confirms, 1, "Revert asks first");
        assert!(sent(&core).iter().any(|(m, t)| *m == Method::Post && t.contains("snapshot-7")), "{:?}", sent(&core));
    }

    #[test]
    fn a_toolbar_power_button_acts_on_the_selection_after_its_confirmation() {
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(true));
        let core = run_plugin::<Vmware>(core
            .with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: SIDEBAR_TREE, parent: Some("host-21".into()) }))
            .with(select("vm-42"))
            .with(press(SUSPEND)));
        let confirms: Vec<_> = core.plain_calls().into_iter().filter_map(|c| match c {
            CoreCall::Confirm(_, t) => Some(t.clone()),
            _ => None,
        }).collect();
        assert_eq!(confirms, vec!["Suspend web?".to_string()]);
        assert!(sent(&core).contains(&(Method::Post, "/api/vcenter/vm/vm-42/power?action=suspend".into())));
    }

    #[test]
    fn a_toolbar_button_with_nothing_selected_does_nothing() {
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(true));
        let core = run_plugin::<Vmware>(core.with(press(STOP)));
        assert!(sent(&core).iter().all(|(m, _)| *m != Method::Post));
    }

    #[test]
    fn a_power_action_is_confirmed_then_sent() {
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(true));
        let core = run_plugin::<Vmware>(core.with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: TREE, parent: Some("host-21".into()) })).with(menu("vm-42", "stop")));
        let confirms: Vec<_> = core.plain_calls().into_iter().filter_map(|c| match c {
            CoreCall::Confirm(_, t) => Some(t.clone()),
            _ => None,
        }).collect();
        assert_eq!(confirms.len(), 1);
        assert!(confirms[0].contains("web") && confirms[0].contains("forced"), "{confirms:?}");
        assert!(sent(&core).contains(&(Method::Post, "/api/vcenter/vm/vm-42/power?action=stop".into())));
    }

    #[test]
    fn a_declined_confirm_sends_nothing() {
        let mut core = FakeCore::new().respond(|id, c| match c {
            CoreCall::Confirm(..) => vec![reply(id, Ok(ReplyValue::Confirmed(false)))],
            _ => tree_server(id, c),
        });
        core.entry = Some(entry(true));
        let core = run_plugin::<Vmware>(core.with(menu("vm-42", "snapshot-take")).with(menu("vm-42/snapshot-7", "snapshot-delete")));
        assert!(sent(&core).iter().all(|(m, _)| *m == Method::Get), "{:?}", sent(&core));
    }

    #[test]
    fn a_read_only_entry_refuses_changes_without_asking() {
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(false));
        let core = run_plugin::<Vmware>(core.with(open()).with(menu("vm-42", "start")).with(menu("vm-42/snapshot-7", "snapshot-revert")));
        assert!(core.plain_calls().iter().all(|c| !matches!(c, CoreCall::Confirm(..))));
        assert!(sent(&core).iter().all(|(m, _)| *m == Method::Get));
    }

    #[test]
    fn snapshot_changes_send_the_right_requests() {
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(true));
        let core = run_plugin::<Vmware>(core.with(menu("vm-42", "snapshot-take")).with(menu("vm-42/snapshot-7", "snapshot-revert")).with(menu("vm-42/snapshot-7", "snapshot-delete")).with(menu("vm-42/../x", "snapshot-delete")));
        let changes: Vec<_> = sent(&core).into_iter().filter(|(m, _)| *m != Method::Get).collect();
        assert_eq!(changes, vec![
            (Method::Post, "/api/vcenter/vm/vm-42/snapshots".into()),
            (Method::Post, "/api/vcenter/vm/vm-42/snapshots/snapshot-7?action=revert".into()),
            (Method::Delete, "/api/vcenter/vm/vm-42/snapshots/snapshot-7".into()),
        ]);
    }

    #[test]
    fn connect_asks_the_app_with_the_tools_address() {
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(false));
        let core = run_plugin::<Vmware>(core.with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: TREE, parent: Some("host-21".into()) })).with(menu("vm-42", "connect-rdp")));
        let opens: Vec<_> = core.plain_calls().into_iter().filter_map(|c| match c {
            CoreCall::OpenConnection(r) => Some(r.clone()),
            _ => None,
        }).collect();
        assert_eq!(opens.len(), 1);
        assert_eq!(opens[0].host, "10.0.0.5");
        assert_eq!(opens[0].label, "web");
        assert!(matches!(opens[0].protocol, Protocol::Rdp));
        assert!(opens[0].via_entry_route);
    }

    #[test]
    fn save_as_connection_proposes_the_vm_with_tools_address_and_family() {
        let mut core = FakeCore::new().respond(move |id, c| match c {
            CoreCall::LibraryPropose(p) => vec![reply(id, Ok(ReplyValue::Created(p.len() as u32)))],
            _ => identity_server("WINDOWS")(id, c),
        });
        core.entry = Some(entry(false));
        let core = run_plugin::<Vmware>(core.with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: TREE, parent: Some("host-21".into()) })).with(menu("vm-42", "save-connection")));
        let proposals: Vec<_> = core.plain_calls().into_iter().filter_map(|c| match c {
            CoreCall::LibraryPropose(p) => Some(p.clone()),
            _ => None,
        }).collect();
        assert_eq!(proposals.len(), 1);
        let p = &proposals[0][0];
        assert_eq!(p.host.as_deref(), Some("10.0.0.5"));
        assert_eq!(p.os_hint.as_deref(), Some("windows"));
        assert!(matches!(p.protocol, library::Protocol::Rdp));
        assert!(sent(&core).iter().all(|(m, _)| *m == Method::Get), "only reads reach the server");
    }

    #[test]
    fn families_map_to_hints_and_every_vm_menu_offers_save() {
        assert_eq!(os_hint(Some("WINDOWS")), Some("windows"));
        assert_eq!(os_hint(Some("linux")), Some("linux"));
        assert_eq!(os_hint(Some("SOLARIS")), Some("other"));
        assert_eq!(os_hint(None), None);
        assert_eq!(proposal("  db  ", None, None).label, "db");
        assert_eq!(saved_text(2), "Saved 2 connections.");
    }

    #[test]
    fn snapshots_on_an_old_vcenter_are_refused_in_plain_words() {
        let core = run_plugin::<Vmware>(FakeCore::new().respond(server)
            .with(Event::Children(ChildrenAsk { ask: 9, view: 1, node: TREE, parent: Some("vm-42".into()) })));
        assert!(core.plain_calls().iter().any(|c| matches!(c, CoreCall::Refuse(9, t) if t.contains("9.0"))), "{:?}", core.plain_calls());
    }

    /// The refusal happens before any await, so polling once is enough.
    fn block<F: std::future::Future>(f: F) -> F::Output {
        let mut f = Box::pin(f);
        let waker = std::task::Waker::noop();
        match f.as_mut().poll(&mut std::task::Context::from_waker(waker)) {
            std::task::Poll::Ready(v) => v,
            std::task::Poll::Pending => panic!("it waited"),
        }
    }

    fn entry_with(allow: bool, snapshot: bool) -> bastion_plugin_sdk::Entry {
        let mut e = entry(allow);
        e.fields.push((SNAPSHOT_BEFORE_CONNECT.into(), snapshot.to_string()));
        e
    }

    fn identity_server(family: &'static str) -> impl Fn(u32, &CoreCall) -> Vec<Event> {
        move |id, call| match call {
            CoreCall::HttpSend(r) if r.target == "/api/vcenter/vm/vm-42/guest/identity" => vec![reply(id, ok(&format!(r#"{{"family":"{family}"}}"#)))],
            _ => tree_server(id, call),
        }
    }

    fn opened(core: &FakeCore) -> Vec<(Protocol, String)> {
        core.plain_calls().into_iter().filter_map(|c| match c {
            CoreCall::OpenConnection(r) => Some((r.protocol, r.host.clone())),
            _ => None,
        }).collect()
    }

    #[test]
    fn the_sidebar_view_is_one_tree_and_offers_no_changes() {
        assert_eq!(ui::check(&sidebar_view()), Ok(()));
        assert_eq!(sidebar_view().len(), 1);
        let mut core = FakeCore::new().respond(tree_server);
        core.entry = Some(entry(true));
        let core = run_plugin::<Vmware>(core
            .with(Event::OpenView(OpenView { view: 1, name: SIDEBAR.into() }))
            .with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: SIDEBAR_TREE, parent: Some("host-21".into()) })));
        let view = last_view(&core);
        assert_eq!(view.len(), 1);
        assert!(matches!(view[0].component, Component::Tree(_)) && view[0].parent.is_none());
        assert!(sent(&core).iter().all(|(m, _)| *m == Method::Get), "opening the sidebar loads no dashboard and changes nothing");
        let ids: Vec<_> = children(&core)[0].1[0].menu.iter().map(|m| m.id.clone()).collect();
        assert_eq!(ids, vec!["open", "connect-ssh", "connect-rdp", "connect-vnc", "save-connection"], "no power or snapshots in the sidebar, even with changes allowed");
    }

    #[test]
    fn double_click_connects_by_rdp_to_windows_and_ssh_to_others() {
        for (family, want) in [("WINDOWS", Protocol::Rdp), ("LINUX", Protocol::Ssh)] {
            let mut core = FakeCore::new().respond(identity_server(family));
            core.entry = Some(entry(false));
            let core = run_plugin::<Vmware>(core.with(Event::OpenView(OpenView { view: 1, name: SIDEBAR.into() })).with(Event::Ui(UiEvent { view: 1, node: SIDEBAR_TREE, input: Input::Menu(("vm-42".into(), "open".into())) })));
            assert_eq!(opened(&core), vec![(want, "10.0.0.5".to_string())], "{family}");
        }
    }

    #[test]
    fn snapshot_before_connect_needs_both_toggles_and_comes_first() {
        let mut core = FakeCore::new().respond(identity_server("LINUX"));
        core.entry = Some(entry_with(true, true));
        let core = run_plugin::<Vmware>(core.with(menu("vm-42", "connect-ssh")));
        let calls = core.plain_calls();
        let snap = calls.iter().position(|c| matches!(c, CoreCall::HttpSend(r) if r.method == Method::Post && r.target == "/api/vcenter/vm/vm-42/snapshots")).expect("a snapshot");
        let open = calls.iter().position(|c| matches!(c, CoreCall::OpenConnection(_))).expect("then the connect");
        assert!(snap < open);
        assert!(!calls.iter().any(|c| matches!(c, CoreCall::Confirm(..))), "the entry toggles are the consent; the core's sheet confirms the connect");
        for (allow, snapshot) in [(false, true), (true, false)] {
            let mut core = FakeCore::new().respond(identity_server("LINUX"));
            core.entry = Some(entry_with(allow, snapshot));
            let core = run_plugin::<Vmware>(core.with(menu("vm-42", "connect-ssh")));
            assert!(sent(&core).iter().all(|(m, _)| *m == Method::Get), "no snapshot with allow={allow} snapshot={snapshot}");
            assert_eq!(opened(&core).len(), 1);
        }
    }

    // ---- standalone ESXi (VMW-ESXI): the same tree and menus over SOAP, against the mock host ----

    use crate::test_esxi as esxi;

    use std::cell::RefCell as Shared;

    /// Plays the core for an ESXi entry: every request must be a SOAP POST to /sdk/ with the
    /// login asked for; the core's session login is simulated once.
    fn esxi_core(host: Rc<Shared<esxi::Esxi>>, entry: bastion_plugin_sdk::Entry) -> FakeCore {
        let mut core = FakeCore::new().respond(move |id, call| match call {
            CoreCall::HttpSend(r) => {
                assert_eq!((r.method, r.target.as_str()), (Method::Post, "/sdk/"), "SOAP only");
                assert!(r.with_login, "the core adds the session");
                assert!(r.headers.iter().all(|(n, _)| !n.eq_ignore_ascii_case("authorization") && !n.eq_ignore_ascii_case("cookie")));
                let body = String::from_utf8(r.body.clone()).unwrap();
                assert!(!body.contains("Login"), "the plugin never logs in");
                let mut h = host.borrow_mut();
                if h.session.is_none() {
                    let login = format!("<Login><userName>{}</userName><password>{}</password></Login>", esxi::USER, esxi::PASSWORD);
                    h.answer(&login, None);
                }
                let session = h.session.clone();
                let (code, out, _) = h.answer(&body, session.as_deref());
                status(id, code, out.as_bytes())
            }
            CoreCall::Confirm(..) => vec![reply(id, Ok(ReplyValue::Confirmed(true)))],
            CoreCall::OpenConnection(_) => vec![reply(id, Ok(ReplyValue::Connection(true)))],
            _ => vec![],
        });
        core.entry = Some(entry);
        core
    }

    fn esxi_entry(allow: bool) -> bastion_plugin_sdk::Entry {
        bastion_plugin_sdk::Entry { id: "e2".into(), name: "esxi".into(), host: "esxi.lab".into(), port: 443, fields: vec![(ALLOW_CHANGES.into(), allow.to_string()), (TYPE_FIELD.into(), "esxi".into())] }
    }

    #[test]
    fn an_esxi_tab_reads_the_host_over_soap() {
        let host = Rc::new(Shared::new(esxi::Esxi::default()));
        let core = run_plugin::<Vmware>(esxi_core(host.clone(), esxi_entry(false)).with(Event::OpenView(OpenView { view: 1, name: "esxi".into() })));
        let view = last_view(&core);
        assert!(matches!(&view.iter().find(|n| n.id == SUMMARY).unwrap().component, Component::Label(t) if t == "ESXi · 2 of 3 VMs on"), "{:?}", view.iter().find(|n| n.id == SUMMARY).unwrap());
        assert!(matches!(&view.iter().find(|n| n.id == TABLE).unwrap().component, Component::Table(t) if t.total_rows == Some(3)));
        assert_eq!(host.borrow().logins, 1);
    }

    #[test]
    fn the_esxi_sidebar_lists_host_and_vms_and_double_click_connects() {
        let host = Rc::new(Shared::new(esxi::Esxi::default()));
        let core = run_plugin::<Vmware>(esxi_core(host.clone(), esxi_entry(true))
            .with(Event::OpenView(OpenView { view: 1, name: SIDEBAR.into() }))
            .with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: SIDEBAR_TREE, parent: None }))
            .with(Event::Children(ChildrenAsk { ask: 2, view: 1, node: SIDEBAR_TREE, parent: Some("host-ha-host".into()) }))
            .with(Event::Ui(UiEvent { view: 1, node: SIDEBAR_TREE, input: Input::Menu(("vm-2".into(), "open".into())) }))
            .with(Event::Ui(UiEvent { view: 1, node: SIDEBAR_TREE, input: Input::Menu(("vm-1".into(), "open".into())) })));
        let c = children(&core);
        assert_eq!((c[0].1[0].key.as_str(), c[0].1[0].label.as_str()), ("host-ha-host", "esxi-mock.lab.example"));
        assert_eq!(c[1].1.iter().map(|i| i.label.as_str()).collect::<Vec<_>>(), vec!["web01", "dc01", "build"], "the host's order, as for vCenter");
        let ids: Vec<_> = c[1].1[0].menu.iter().map(|m| m.id.as_str()).collect();
        assert_eq!(ids, vec!["open", "connect-ssh", "connect-rdp", "connect-vnc", "save-connection"], "the sidebar offers no changes");
        assert_eq!(opened(&core), vec![(Protocol::Rdp, "192.0.2.12".to_string()), (Protocol::Ssh, "192.0.2.11".to_string())], "RDP to the Windows guest, SSH to Linux");
        assert!(host.borrow().calls.iter().all(|m| m.starts_with("RetrievePropertiesEx")), "{:?}", host.borrow().calls);
    }

    #[test]
    fn esxi_power_and_snapshots_need_allow_changes_and_a_confirm() {
        let host = Rc::new(Shared::new(esxi::Esxi::default()));
        let esxi_menu = |key: &str, id: &str| Event::Ui(UiEvent { view: 1, node: TREE, input: Input::Menu((key.into(), id.into())) });
        let core = run_plugin::<Vmware>(esxi_core(host.clone(), esxi_entry(false)).with(Event::OpenView(OpenView { view: 1, name: "esxi".into() })).with(esxi_menu("vm-1", "stop")));
        assert!(core.plain_calls().iter().all(|c| !matches!(c, CoreCall::Confirm(..))), "read-only: refused without asking");
        assert!(host.borrow().calls.iter().all(|m| m.starts_with("RetrievePropertiesEx")));
        let host = Rc::new(Shared::new(esxi::Esxi::default()));
        let core = run_plugin::<Vmware>(esxi_core(host.clone(), esxi_entry(true))
            .with(Event::OpenView(OpenView { view: 1, name: "esxi".into() }))
            .with(Event::Children(ChildrenAsk { ask: 1, view: 1, node: TREE, parent: Some("host-ha-host".into()) }))
            .with(esxi_menu("vm-1", "stop"))
            .with(esxi_menu("vm-1", "snapshot-take")));
        let confirms = core.plain_calls().iter().filter(|c| matches!(c, CoreCall::Confirm(..))).count();
        assert_eq!(confirms, 2);
        let calls = host.borrow().calls.clone();
        assert!(calls.contains(&"PowerOffVM_Task 1".to_string()), "{calls:?}");
        assert!(calls.iter().any(|m| m.starts_with("CreateSnapshot_Task 1 ")), "{calls:?}");
        assert_eq!(host.borrow().vms["1"].power, "poweredOff");
    }

}
