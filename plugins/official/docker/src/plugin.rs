//! The plugin component (feature `plugin`): a Docker host dashboard.
//!
//! Every command is one of the manifest's `[[exec]]` templates, run by the core over the entry's
//! SSH login and route (plugin API 1.5); this code never sees the login. Start, stop, restart,
//! remove and the shell show only when the entry's "Allow changes" is on, and the core asks the
//! user to confirm each one in its own words, so the plugin adds no confirmation of its own.

use std::cell::{Cell as Flag, RefCell};
use std::collections::HashMap;
use std::rc::Rc;

use bastion_plugin_sdk::bindings::bastion::plugin::events::RowsAsk;
use bastion_plugin_sdk::bindings::bastion::plugin::ui::{Cell, CodeEditor, Column, MenuItem, Row, Tree, TreeItem};
use bastion_plugin_sdk::exec;
use bastion_plugin_sdk::ui::{self, BannerLevel, Component, Tone, ViewBuilder};
use bastion_plugin_sdk::{host, task, Failure, Input, NodeId, Plugin, Task, View};

use crate::{classify, magnitude, matches, parse_lines, stats_for, subnets, valid_name, Container, DockerError, Image, Network, Stats, Volume};

/// Node ids of the dashboard. 1-13 are those of 0.1 (UI tests find them); the rest were added in
/// 0.2 (the Containers toolbar, selection actions and the detail table).
pub const TOOLBAR: NodeId = 1;
pub const REFRESH: NodeId = 2;
pub const SUMMARY: NodeId = 3;
/// Messages: a busy mark, a banner, or an empty label.
pub const STATUS: NodeId = 4;
pub const TABS: NodeId = 5;
pub const CONTAINERS_TAB: NodeId = 6;
pub const CONTAINERS: NodeId = 7;
pub const IMAGES_TAB: NodeId = 8;
pub const IMAGES: NodeId = 9;
pub const VOLUMES_TAB: NodeId = 10;
pub const VOLUMES: NodeId = 11;
pub const NETWORKS_TAB: NodeId = 12;
pub const NETWORKS: NodeId = 13;
pub const CONTAINER_BAR: NodeId = 14;
pub const FILTER: NodeId = 15;
pub const RUNNING: NodeId = 16;
pub const LOGS: NodeId = 17;
pub const SHELL: NodeId = 18;
pub const START_STOP: NodeId = 19;
pub const RESTART: NodeId = 20;
pub const DETAIL_TITLE: NodeId = 21;
pub const DETAIL: NodeId = 22;
pub const REMOVE: NodeId = 23;

/// The container tree's columns: the first is the item's label (WIT `tree-item.cells` fill the rest).
pub const CONTAINER_COLUMNS: [&str; 7] = ["Name", "State", "Image", "Ports", "Status", "CPU", "Memory"];
pub const IMAGE_COLUMNS: [&str; 4] = ["Repository:Tag", "ID", "Size", "Created"];
pub const VOLUME_COLUMNS: [&str; 3] = ["Name", "Driver", "Mount point"];
pub const NETWORK_COLUMNS: [&str; 4] = ["Name", "Driver", "Scope", "Subnet"];
pub const DETAIL_COLUMNS: [&str; 2] = ["Property", "Value"];
pub const DETAIL_HINT: &str = "Select a container.";

/// The entry field that allows changes (manifest `connection_types.fields`).
pub const ALLOW_CHANGES: &str = "allow-changes";
/// Log lines shown in the Logs dialog.
pub const LOG_LINES: &str = "500";
/// Time limits, ms: reading, and a change (stop waits up to 10 s for the container).
const READ_MS: u32 = 30_000;
const CHANGE_MS: u32 = 60_000;
/// Networks whose subnet is read (`docker network inspect`, one call each); the rest show none.
pub const MAX_INSPECTED_NETWORKS: usize = 50;

fn columns(titles: &[&str], sortable: bool) -> Vec<Column> {
    titles.iter().map(|t| Column { title: (*t).into(), sortable, editable: false }).collect()
}

fn table_of(titles: &[&str], rows: usize, sortable: bool) -> Component {
    let mut t = ui::table(titles);
    if let Component::Table(t) = &mut t {
        t.total_rows = Some(rows as u64);
        for c in &mut t.columns {
            c.sortable = sortable;
        }
    }
    t
}

/// A selection action: an icon button (the label is its tooltip and accessible name), as the redesign asks
/// (DOCKER-REDESIGN): start, stop, restart, logs, shell and remove are drawn as quiet icons.
fn button(label: &str, enabled: bool) -> Component {
    let icon = match label {
        "Start" => "start",
        "Stop" => "stop",
        "Restart" => "restart",
        "Logs" => "logs",
        "Shell" => "shell",
        "Remove" => "remove",
        _ => return ui::button(label),
    };
    ui::icon_button(label, icon, enabled)
}

fn container_tree() -> Component {
    Component::Tree(Tree { columns: columns(&CONTAINER_COLUMNS, true) })
}

/// The dashboard: a toolbar with Refresh and the summary, a message line, and a tab each for
/// containers (a toolbar, the container table with its menu, the selected container's details),
/// images, volumes and networks.
pub fn dashboard(summary: &str, status: Component, counts: [usize; 3]) -> Vec<ui::Node> {
    let mut b = ViewBuilder::new(ui::stack());
    let root = b.root();
    assert_eq!(b.add(root, Component::Toolbar), TOOLBAR);
    assert_eq!(b.add(TOOLBAR, ui::icon_button("Refresh", "refresh", true)), REFRESH);
    assert_eq!(b.add(TOOLBAR, ui::label(summary)), SUMMARY);
    assert_eq!(b.add(root, status), STATUS);
    assert_eq!(b.add(root, Component::Tabs), TABS);
    assert_eq!(b.add(TABS, Component::Tab("Containers".into())), CONTAINERS_TAB);
    assert_eq!(b.add(CONTAINERS_TAB, container_tree()), CONTAINERS);
    assert_eq!(b.add(TABS, Component::Tab("Images".into())), IMAGES_TAB);
    assert_eq!(b.add(IMAGES_TAB, table_of(&IMAGE_COLUMNS, counts[0], true)), IMAGES);
    assert_eq!(b.add(TABS, Component::Tab("Volumes".into())), VOLUMES_TAB);
    assert_eq!(b.add(VOLUMES_TAB, table_of(&VOLUME_COLUMNS, counts[1], true)), VOLUMES);
    assert_eq!(b.add(TABS, Component::Tab("Networks".into())), NETWORKS_TAB);
    assert_eq!(b.add(NETWORKS_TAB, table_of(&NETWORK_COLUMNS, counts[2], true)), NETWORKS);
    assert_eq!(b.add(CONTAINERS_TAB, Component::Toolbar), CONTAINER_BAR);
    assert_eq!(b.add(CONTAINER_BAR, ui::text_field("Filter", "")), FILTER);
    assert_eq!(b.add(CONTAINER_BAR, Component::Toggle(ui::ToggleField { label: "Running only".into(), value: false })), RUNNING);
    assert_eq!(b.add(CONTAINER_BAR, button("Logs", false)), LOGS);
    assert_eq!(b.add(CONTAINER_BAR, button("Shell", false)), SHELL);
    assert_eq!(b.add(CONTAINER_BAR, button("Start", false)), START_STOP);
    assert_eq!(b.add(CONTAINER_BAR, button("Restart", false)), RESTART);
    assert_eq!(b.add(CONTAINERS_TAB, ui::label(DETAIL_HINT)), DETAIL_TITLE);
    assert_eq!(b.add(CONTAINERS_TAB, table_of(&DETAIL_COLUMNS, 0, false)), DETAIL);
    assert_eq!(b.add(CONTAINER_BAR, button("Remove", false)), REMOVE);
    let mut nodes = b.finish();
    // A tab's children draw in list order: the Containers toolbar (added after the 0.1 ids so those
    // stay) goes above the table.
    if let (Some(tree), Some(bar)) = (nodes.iter().position(|n| n.id == CONTAINERS), nodes.iter().position(|n| n.id == CONTAINER_BAR)) {
        let node = nodes.remove(bar);
        nodes.insert(tree, node);
    }
    // Remove (added after the 0.2 ids) sits last in the bar, after Restart, so its node follows Restart's.
    if let (Some(restart), Some(remove)) = (nodes.iter().position(|n| n.id == RESTART), nodes.iter().position(|n| n.id == REMOVE)) {
        let node = nodes.remove(remove);
        let at = if remove < restart { restart } else { restart + 1 };
        nodes.insert(at, node);
    }
    nodes
}

fn item(id: &str, title: &str) -> MenuItem {
    MenuItem { id: id.into(), title: title.into() }
}

/// A container's menu: Logs always; the rest only when changes are allowed.
pub fn container_menu(c: &Container, may_change: bool) -> Vec<MenuItem> {
    let mut m = vec![item("logs", "Logs")];
    if may_change {
        if c.running() {
            m.push(item("shell", "Open Shell"));
            m.push(item("stop", "Stop"));
            m.push(item("restart", "Restart"));
        } else {
            m.push(item("start", "Start"));
            m.push(item("remove", "Remove"));
        }
    }
    m
}

/// A container state's dot: running green, paused or restarting amber, dead red, stopped dimmed.
pub fn tone(state: &str) -> Tone {
    match state {
        "running" => Tone::Good,
        "paused" | "restarting" => Tone::Warning,
        "dead" => Tone::Critical,
        "exited" => Tone::Off,
        _ => Tone::Neutral,
    }
}

fn memory_cell(s: Option<&Stats>) -> Cell {
    match s {
        Some(s) => match s.mem_perc.trim().trim_end_matches('%').trim().parse::<f32>() {
            Ok(p) => ui::meter_cell((p / 100.0).clamp(0.0, 1.0), &s.mem_usage),
            Err(_) => Cell::Text(s.mem_usage.clone()),
        },
        None => Cell::Text(String::new()),
    }
}

/// One tree item per container, keyed by its full id.
pub fn container_items(cs: &[Container], stats: &[Stats], may_change: bool) -> Vec<TreeItem> {
    cs.iter()
        .filter(|c| valid_name(&c.id))
        .map(|c| {
            let s = stats_for(stats, &c.id);
            TreeItem {
                key: c.id.clone(),
                label: if c.name().is_empty() { c.short_id().into() } else { c.name().into() },
                icon: None,
                has_children: false,
                cells: vec![
                    ui::status_cell(tone(&c.state), &c.state),
                    Cell::Text(c.image.clone()),
                    Cell::Text(c.ports.clone()),
                    Cell::Text(c.status.clone()),
                    Cell::Text(s.map(|s| s.cpu.clone()).unwrap_or_default()),
                    memory_cell(s),
                ],
                menu: container_menu(c, may_change),
            }
        })
        .collect()
}

/// A cell's text, for sorting.
pub fn cell_text(c: &Cell) -> String {
    match c {
        Cell::Null => String::new(),
        Cell::Text(t) => t.clone(),
        Cell::Number(n) => n.to_string(),
        Cell::Boolean(b) => b.to_string(),
        Cell::Status(s) => s.text.clone(),
        Cell::Meter(m) => m.text.clone(),
    }
}

/// Orders two texts: as amounts when both have one ("192MB", "0.12%"), else by text, any case.
pub fn compare(a: &str, b: &str) -> std::cmp::Ordering {
    let (x, y) = (magnitude(a), magnitude(b));
    if x >= 0.0 && y >= 0.0 {
        x.partial_cmp(&y).unwrap_or(std::cmp::Ordering::Equal)
    } else {
        a.to_lowercase().cmp(&b.to_lowercase())
    }
}

/// Sorts tree items by a column: 0 is the label, then the cells.
pub fn sort_items(items: &mut [TreeItem], column: u32, ascending: bool) {
    let key = |i: &TreeItem| if column == 0 { i.label.clone() } else { i.cells.get(column as usize - 1).map(cell_text).unwrap_or_default() };
    items.sort_by(|a, b| {
        let o = compare(&key(a), &key(b));
        if ascending { o } else { o.reverse() }
    });
}

pub fn sort_rows(rows: &mut [Row], column: u32, ascending: bool) {
    let key = |r: &Row| r.cells.get(column as usize).map(cell_text).unwrap_or_default();
    rows.sort_by(|a, b| {
        let o = compare(&key(a), &key(b));
        if ascending { o } else { o.reverse() }
    });
}

pub fn image_rows(is: &[Image]) -> Vec<Row> {
    is.iter().map(|i| Row { key: i.id.clone(), cells: vec![Cell::Text(i.reference()), Cell::Text(i.short_id().into()), Cell::Text(i.size.clone()), Cell::Text(i.created.clone())] }).collect()
}

pub fn volume_rows(vs: &[Volume]) -> Vec<Row> {
    vs.iter().map(|v| Row { key: v.name.clone(), cells: vec![Cell::Text(v.name.clone()), Cell::Text(v.driver.clone()), Cell::Text(v.mountpoint.clone())] }).collect()
}

/// `subnet` holds each network's subnets by id (missing: none read).
pub fn network_rows(ns: &[Network], subnet: &HashMap<String, String>) -> Vec<Row> {
    ns.iter()
        .map(|n| Row {
            key: n.id.clone(),
            cells: vec![Cell::Text(n.name.clone()), Cell::Text(n.driver.clone()), Cell::Text(n.scope.clone()), Cell::Text(subnet.get(&n.id).cloned().unwrap_or_default())],
        })
        .collect()
}

/// The selected container's details, one property a row.
pub fn detail_rows(c: &Container, s: Option<&Stats>) -> Vec<Row> {
    let mut props = vec![
        ("Name", c.name().to_string()),
        ("ID", c.short_id().to_string()),
        ("Image", c.image.clone()),
        ("Command", c.command.trim_matches('"').to_string()),
        ("State", c.state.clone()),
        ("Status", c.status.clone()),
        ("Created", c.created_at.clone()),
        ("Ports", c.ports.clone()),
        ("Networks", c.networks.clone()),
        ("Mounts", c.mounts.clone()),
        ("Size", c.size.clone()),
    ];
    if let Some(s) = s {
        props.push(("CPU", s.cpu.clone()));
        props.push(("Memory", format!("{} ({})", s.mem_usage, s.mem_perc)));
    }
    props
        .into_iter()
        .filter(|(_, v)| !v.trim().is_empty())
        .enumerate()
        .map(|(i, (k, v))| Row { key: i.to_string(), cells: vec![Cell::Text(k.into()), Cell::Text(v)] })
        .collect()
}

/// The summary in the toolbar.
pub fn summary(version: &str, cs: &[Container]) -> String {
    let running = cs.iter().filter(|c| c.running()).count();
    let v = version.trim().trim_matches('"');
    if v.is_empty() {
        format!("{running} of {} containers running", cs.len())
    } else {
        format!("Docker {v} · {running} of {} containers running", cs.len())
    }
}

fn may_change() -> bool {
    host::entry().is_some_and(|e| e.fields.iter().any(|(k, v)| k == ALLOW_CHANGES && v == "true"))
}

/// What a failed call says.
#[derive(Debug, Clone)]
pub enum Error {
    Docker(DockerError),
    /// The core or the app refused or could not run the command (no login, host key, policy,
    /// time out, the user declined a change).
    Core(Failure),
}

pub fn message(e: &Error) -> String {
    match e {
        Error::Docker(d) => d.message(),
        Error::Core(Failure::Denied(t)) => format!("Not run: {t}"),
        Error::Core(Failure::TimedOut) => "Docker did not answer in time.".into(),
        Error::Core(Failure::Io(t)) => format!("The SSH connection failed: {t}"),
        Error::Core(f) => format!("{f:?}"),
    }
}

/// Runs a template; a non-zero exit becomes a [`DockerError`].
pub async fn run(template: &str, args: &[(&str, &str)], ms: u32) -> Result<String, Error> {
    let out = exec::run(template, args, ms).await.map_err(Error::Core)?;
    let stderr = String::from_utf8_lossy(&out.stderr);
    if out.exit != Some(0) {
        return Err(Error::Docker(classify(out.exit, &stderr)));
    }
    Ok(String::from_utf8_lossy(&out.stdout).into_owned())
}

#[derive(Default)]
pub struct Docker {
    containers: RefCell<Vec<Container>>,
    stats: RefCell<Vec<Stats>>,
    images: RefCell<Vec<Row>>,
    volumes: RefCell<Vec<Row>>,
    networks: RefCell<Vec<Row>>,
    filter: RefCell<String>,
    running_only: Flag<bool>,
    /// The container table's sort, and each table's: (column, ascending).
    sorts: RefCell<HashMap<NodeId, (u32, bool)>>,
    selected: RefCell<Option<String>>,
    /// The next container ask answers from what was read last (a sort or filter changed, not Docker).
    local: Flag<bool>,
}

fn show(view: View, status: Component) {
    let _ = view.patch(vec![ui::Node { id: STATUS, parent: Some(0), component: status }], vec![]);
}

fn patch(view: View, id: NodeId, parent: NodeId, component: Component) {
    let _ = view.patch(vec![ui::Node { id, parent: Some(parent), component }], vec![]);
}

impl Docker {
    fn shown_items(&self) -> Vec<TreeItem> {
        let filter = self.filter.borrow().clone();
        let running_only = self.running_only.get();
        let shown: Vec<Container> = self.containers.borrow().iter().filter(|c| matches(c, &filter, running_only)).cloned().collect();
        let mut items = container_items(&shown, &self.stats.borrow(), may_change());
        if let Some((col, asc)) = self.sorts.borrow().get(&CONTAINERS).copied() {
            sort_items(&mut items, col, asc);
        }
        items
    }

    /// Re-sends the container table so both apps ask for its items again; they come from the last read.
    fn reload_containers(&self, view: View) {
        self.local.set(true);
        patch(view, CONTAINERS, CONTAINERS_TAB, container_tree());
    }

    /// The toolbar actions and the detail pane for the selection (none, or gone after a refresh).
    fn show_selection(&self, view: View) {
        let chosen = self.selected.borrow().clone().and_then(|id| self.containers.borrow().iter().find(|c| c.id == id).cloned());
        let change = may_change();
        let running = chosen.as_ref().is_some_and(Container::running);
        let some = chosen.is_some();
        patch(view, LOGS, CONTAINER_BAR, button("Logs", some));
        patch(view, SHELL, CONTAINER_BAR, button("Shell", some && change && running));
        patch(view, START_STOP, CONTAINER_BAR, button(if running { "Stop" } else { "Start" }, some && change));
        patch(view, RESTART, CONTAINER_BAR, button("Restart", some && change && running));
        // As the menu: Remove only for a stopped container; the core asks to confirm it.
        patch(view, REMOVE, CONTAINER_BAR, button("Remove", some && change && !running));
        let title = chosen.as_ref().map_or(DETAIL_HINT.to_string(), |c| c.name().chars().take(ui::MAX_LABEL).collect());
        patch(view, DETAIL_TITLE, CONTAINERS_TAB, ui::label(&title));
        let rows = chosen.as_ref().map_or(0, |c| detail_rows(c, stats_for(&self.stats.borrow(), &c.id)).len());
        patch(view, DETAIL, CONTAINERS_TAB, table_of(&DETAIL_COLUMNS, rows, false));
    }

    async fn read_subnets(ns: &[Network]) -> HashMap<String, String> {
        let mut out = HashMap::new();
        for n in ns.iter().filter(|n| valid_name(&n.id)).take(MAX_INSPECTED_NETWORKS) {
            // A network the inspect cannot read shows no subnet; the list itself stays.
            if let Ok(text) = run("network-inspect", &[("id", &n.id)], READ_MS).await {
                out.insert(n.id.clone(), subnets(&text));
            }
        }
        out
    }

    async fn refresh(self: Rc<Self>, view: View) {
        show(view, Component::Progress(None));
        let result: Result<(String, usize), Error> = async {
            let version = run("version", &[], READ_MS).await?;
            let ps = parse_lines::<Container>(&run("ps", &[], READ_MS).await?);
            // Stats only cover running containers; a failure here leaves the columns empty.
            let stats = match run("stats", &[], READ_MS).await {
                Ok(t) => parse_lines::<Stats>(&t).items,
                Err(_) => Vec::new(),
            };
            let images = parse_lines::<Image>(&run("images", &[], READ_MS).await?);
            let volumes = parse_lines::<Volume>(&run("volumes", &[], READ_MS).await?);
            let networks = parse_lines::<Network>(&run("networks", &[], READ_MS).await?);
            let subnet = Self::read_subnets(&networks.items).await;
            let skipped = ps.skipped + images.skipped + volumes.skipped + networks.skipped;
            let text = summary(&version, &ps.items);
            *self.containers.borrow_mut() = ps.items;
            *self.stats.borrow_mut() = stats;
            *self.images.borrow_mut() = image_rows(&images.items);
            *self.volumes.borrow_mut() = volume_rows(&volumes.items);
            *self.networks.borrow_mut() = network_rows(&networks.items, &subnet);
            let counts = [self.images.borrow().len(), self.volumes.borrow().len(), self.networks.borrow().len()];
            let status = if skipped > 0 { ui::label(&format!("{skipped} lines of Docker's output could not be read.")) } else { ui::label("") };
            // The tree then asks for its items (`children`), the tables for their rows (`rows`).
            let mut nodes = dashboard(&text, status, counts);
            // The filter and Running only keep what the user set.
            for n in &mut nodes {
                match (n.id, &mut n.component) {
                    (FILTER, Component::TextField(f)) => f.value = self.filter.borrow().clone(),
                    (RUNNING, Component::Toggle(t)) => t.value = self.running_only.get(),
                    _ => {}
                }
            }
            let tree = nodes.iter().find(|n| n.id == CONTAINERS).cloned();
            let _ = view.set(nodes);
            // Sent again as a patch, the tree is reloaded by both apps (as PostgreSQL's Refresh does): a
            // whole new view keeps the answer to an ask made while "Loading" showed (docker02).
            if let Some(tree) = tree {
                let _ = view.patch(vec![tree], vec![]);
            }
            self.show_selection(view);
            Ok((text, skipped))
        }
        .await;
        if let Err(e) = result {
            let _ = view.set(dashboard("Not connected", ui::banner(BannerLevel::Error, &message(&e)), [0, 0, 0]));
        }
    }

    fn name_of(&self, id: &str) -> String {
        self.containers.borrow().iter().find(|c| c.id == id).map(|c| c.name().to_string()).unwrap_or_else(|| id[..id.len().min(12)].into())
    }

    async fn logs(self: Rc<Self>, view: View, id: String) {
        let name = self.name_of(&id);
        match exec::run("logs", &[("lines", LOG_LINES), ("id", &id)], READ_MS).await {
            Ok(out) if out.exit == Some(0) => {
                // `docker logs` writes the container's stderr to stderr: show both, in order of stream.
                let mut text = String::from_utf8_lossy(&out.stdout).into_owned();
                text.push_str(&String::from_utf8_lossy(&out.stderr));
                if out.truncated {
                    text.push_str("\n[cut at 4 MiB]");
                }
                let mut b = ViewBuilder::new(ui::stack());
                let root = b.root();
                // The line count is the dialog's subtitle (both apps draw a label before a read-only editor in the
                // header), not a line of the log.
                b.add(root, ui::label(&format!("Last {LOG_LINES} lines")));
                b.add(root, Component::CodeEditor(CodeEditor { language: "text".into(), text, read_only: true }));
                let title: String = format!("Logs: {name}").chars().take(ui::MAX_LABEL).collect();
                if view.open_dialog(&title, b.finish()).is_err() {
                    show(view, ui::banner(BannerLevel::Error, "The logs could not be shown."));
                }
            }
            Ok(out) => show(view, ui::banner(BannerLevel::Error, &DockerError::message(&classify(out.exit, &String::from_utf8_lossy(&out.stderr))))),
            Err(f) => show(view, ui::banner(BannerLevel::Error, &message(&Error::Core(f)))),
        }
    }

    async fn menu(self: Rc<Self>, view: View, id: String, action: String) {
        if !valid_name(&id) {
            return;
        }
        let name = self.name_of(&id);
        match action.as_str() {
            "logs" => return self.logs(view, id).await,
            "shell" => {
                match exec::terminal("shell", &[("id", &id)], &format!("{name} shell")).await {
                    Ok(true) | Ok(false) => {}
                    Err(f) => show(view, ui::banner(BannerLevel::Error, &message(&Error::Core(f)))),
                }
                return;
            }
            "start" | "stop" | "restart" | "remove" => {}
            _ => return,
        }
        show(view, Component::Progress(None));
        match run(&action, &[("id", &id)], CHANGE_MS).await {
            Ok(_) => {
                self.clone().refresh(view).await;
                show(view, ui::label(&format!("{name}: {action} done.")));
            }
            Err(e) => show(view, ui::banner(BannerLevel::Error, &message(&e))),
        }
    }

    /// A toolbar action on the selected container: the same as its menu item.
    fn act(self: Rc<Self>, view: View, node: NodeId) -> Task {
        let Some(id) = self.selected.borrow().clone() else { return bastion_plugin_sdk::done() };
        let running = self.containers.borrow().iter().any(|c| c.id == id && c.running());
        let action = match node {
            LOGS => "logs",
            SHELL => "shell",
            START_STOP if running => "stop",
            START_STOP => "start",
            RESTART => "restart",
            REMOVE if !running => "remove",
            _ => return bastion_plugin_sdk::done(),
        };
        if action != "logs" && !may_change() {
            return bastion_plugin_sdk::done();
        }
        task(self.menu(view, id, action.into()))
    }
}

impl Plugin for Docker {
    fn start() -> Self {
        Docker::default()
    }

    fn open_view(self: Rc<Self>, view: View, _name: String) -> Task {
        task(async move {
            let _ = view.set(dashboard("Loading", Component::Progress(None), [0, 0, 0]));
            self.refresh(view).await;
        })
    }

    fn command(self: Rc<Self>, id: String, view: Option<View>) -> Task {
        match (id.as_str(), view) {
            ("refresh", Some(view)) => task(self.refresh(view)),
            _ => bastion_plugin_sdk::done(),
        }
    }

    fn input(self: Rc<Self>, view: View, node: NodeId, input: Input) -> Task {
        match (node, input) {
            (REFRESH, Input::Pressed) => task(self.refresh(view)),
            (CONTAINERS, Input::Menu((key, id))) => task(self.menu(view, key, id)),
            (CONTAINERS, Input::Selected(keys)) => {
                *self.selected.borrow_mut() = keys.into_iter().next().filter(|k| valid_name(k));
                self.show_selection(view);
                bastion_plugin_sdk::done()
            }
            (CONTAINERS, Input::Sorted((col, asc))) => {
                self.sorts.borrow_mut().insert(CONTAINERS, (col, asc));
                self.reload_containers(view);
                bastion_plugin_sdk::done()
            }
            (IMAGES | VOLUMES | NETWORKS, Input::Sorted((col, asc))) => {
                self.sorts.borrow_mut().insert(node, (col, asc));
                let (titles, rows, tab) = match node {
                    IMAGES => (&IMAGE_COLUMNS[..], self.images.borrow().len(), IMAGES_TAB),
                    VOLUMES => (&VOLUME_COLUMNS[..], self.volumes.borrow().len(), VOLUMES_TAB),
                    _ => (&NETWORK_COLUMNS[..], self.networks.borrow().len(), NETWORKS_TAB),
                };
                // Sent again, the table is asked for its rows from the first, now in this order.
                patch(view, node, tab, table_of(titles, rows, true));
                bastion_plugin_sdk::done()
            }
            (FILTER, Input::Text(t)) => {
                *self.filter.borrow_mut() = t.chars().take(ui::MAX_LABEL * 4).collect();
                self.reload_containers(view);
                bastion_plugin_sdk::done()
            }
            (RUNNING, Input::Toggled(on)) => {
                self.running_only.set(on);
                // Echoed, so a redraw shows what is applied (as PostgreSQL's Allow changes).
                patch(view, RUNNING, CONTAINER_BAR, Component::Toggle(ui::ToggleField { label: "Running only".into(), value: on }));
                self.reload_containers(view);
                bastion_plugin_sdk::done()
            }
            (LOGS | SHELL | START_STOP | RESTART | REMOVE, Input::Pressed) => self.act(view, node),
            _ => bastion_plugin_sdk::done(),
        }
    }

    fn rows(self: Rc<Self>, ask: RowsAsk) -> Task {
        let mut all = match ask.node {
            IMAGES => self.images.borrow().clone(),
            VOLUMES => self.volumes.borrow().clone(),
            NETWORKS => self.networks.borrow().clone(),
            DETAIL => {
                let id = self.selected.borrow().clone();
                let cs = self.containers.borrow();
                id.and_then(|id| cs.iter().find(|c| c.id == id).map(|c| detail_rows(c, stats_for(&self.stats.borrow(), &c.id)))).unwrap_or_default()
            }
            _ => Vec::new(),
        };
        if let Some((col, asc)) = self.sorts.borrow().get(&ask.node).copied() {
            sort_rows(&mut all, col, asc);
        }
        let start = (ask.offset as usize).min(all.len());
        let end = start.saturating_add(ask.count as usize).min(all.len()).min(start + ui::MAX_ROWS);
        let _ = ui::provide_rows(ask.ask, &all[start..end], Some(all.len() as u64));
        bastion_plugin_sdk::done()
    }

    /// The container list, read when the app asks for it (as the Proxmox plugin does): an app may
    /// ask once, while "Loading" shows, and not again after the dashboard is set, so the answer
    /// never comes from a cache that may still be empty. After a sort or filter change it is
    /// answered from the last read.
    fn children(self: Rc<Self>, ask: bastion_plugin_sdk::bindings::bastion::plugin::events::ChildrenAsk) -> Task {
        if ask.parent.is_some() {
            let _ = ui::provide_children(ask.ask, &[]);
            return bastion_plugin_sdk::done();
        }
        if self.local.replace(false) {
            let _ = ui::provide_children(ask.ask, &self.shown_items());
            return bastion_plugin_sdk::done();
        }
        task(async move {
            match run("ps", &[], READ_MS).await {
                Ok(text) => {
                    let stats = match run("stats", &[], READ_MS).await {
                        Ok(t) => parse_lines::<Stats>(&t).items,
                        Err(_) => Vec::new(),
                    };
                    *self.containers.borrow_mut() = parse_lines::<Container>(&text).items;
                    *self.stats.borrow_mut() = stats;
                    let _ = ui::provide_children(ask.ask, &self.shown_items());
                }
                Err(e) => ui::refuse(ask.ask, &message(&e)),
            }
        })
    }
}

#[cfg(target_arch = "wasm32")]
bastion_plugin_sdk::export_plugin!(Docker);

#[cfg(test)]
mod tests {
    use super::*;
    use bastion_plugin_sdk::bindings::bastion::plugin::events::{ChildrenAsk, Event, OpenView, ReplyValue, UiEvent};
    use bastion_plugin_sdk::bindings::bastion::plugin::types::{Entry, ExecOutput};
    use bastion_plugin_sdk::testing::{reply, run_plugin, Call as CoreCall, FakeCore};

    const PS: &str = include_str!("../tests/fixtures/ps.jsonl");
    const STATS: &str = include_str!("../tests/fixtures/stats.jsonl");
    const IMAGES: &str = include_str!("../tests/fixtures/images.jsonl");
    const VOLUMES: &str = include_str!("../tests/fixtures/volumes.jsonl");
    const NETWORKS: &str = include_str!("../tests/fixtures/networks.jsonl");
    const DB: &str = "a0b1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d7e8f9a0b1";
    const WEB: &str = "3f1c9a2b7d8e4f60a1b2c3d4e5f60718293a4b5c6d7e8f9012345678abcdef01";

    fn out(exit: i32, stdout: &str, stderr: &str) -> Result<ReplyValue, Failure> {
        Ok(ReplyValue::Exec(ExecOutput { exit: Some(exit), stdout: stdout.as_bytes().to_vec(), stderr: stderr.as_bytes().to_vec(), truncated: false }))
    }

    fn host(id: u32, call: &CoreCall) -> Vec<Event> {
        let CoreCall::ExecRun(t, _, _) = call else { return vec![] };
        let text = match t.as_str() {
            "version" => "\"27.3.1\"\n",
            "ps" => PS,
            "stats" => STATS,
            "images" => IMAGES,
            "volumes" => VOLUMES,
            "networks" => NETWORKS,
            "logs" => "2026-11-23T10:00:00Z started\n",
            "network-inspect" => r#"{"Name":"bridge","IPAM":{"Config":[{"Subnet":"172.17.0.0/16"}]}}"#,
            _ => "",
        };
        vec![reply(id, out(0, text, ""))]
    }

    fn open() -> Event {
        Event::OpenView(OpenView { view: 1, name: "host".into() })
    }

    fn entry(allow: bool) -> Option<Entry> {
        Some(Entry { id: "e1".into(), name: "docker1".into(), host: "docker1.lab".into(), port: 22, fields: vec![(ALLOW_CHANGES.into(), allow.to_string())] })
    }

    fn templates(core: &FakeCore) -> Vec<String> {
        core.plain_calls().into_iter().filter_map(|c| if let CoreCall::ExecRun(t, _, _) = c { Some(t.clone()) } else { None }).collect()
    }

    fn last_view(core: &FakeCore) -> Vec<ui::Node> {
        core.plain_calls().into_iter().rev().find_map(|c| if let CoreCall::SetView(_, n) = c { Some(n.clone()) } else { None }).unwrap()
    }

    #[test]
    fn the_dashboard_passes_the_checks() {
        assert_eq!(ui::check(&dashboard("Loading", Component::Progress(None), [0, 0, 0])), Ok(()));
        assert_eq!(ui::check(&dashboard("x", ui::banner(BannerLevel::Error, &"x".repeat(500)), [10_000, 5, 5])), Ok(()));
    }

    #[test]
    fn opening_reads_everything_through_declared_commands_only() {
        let mut core = FakeCore::new().respond(host).with(open());
        core.entry = entry(false);
        let core = run_plugin::<Docker>(core);
        assert_eq!(templates(&core), ["version", "ps", "stats", "images", "volumes", "networks", "network-inspect", "network-inspect"]);
        let view = last_view(&core);
        let summary = view.iter().find(|n| n.id == SUMMARY).unwrap();
        assert!(matches!(&summary.component, Component::Label(t) if t == "Docker 27.3.1 · 1 of 2 containers running"), "{:?}", summary.component);
    }

    #[test]
    fn container_items_carry_stats_and_menus_follow_allow_changes() {
        let cs = parse_lines::<Container>(PS).items;
        let st = parse_lines::<Stats>(STATS).items;
        let ro = container_items(&cs, &st, false);
        assert_eq!(ro[0].label, "web");
        assert!(matches!(&ro[0].cells[4], Cell::Text(t) if t == "0.12%"));
        assert!(matches!(&ro[0].cells[0], Cell::Status(s) if s.tone == Tone::Good && s.text == "running"));
        assert!(matches!(&ro[1].cells[0], Cell::Status(s) if s.tone == Tone::Off));
        assert_eq!(ro[0].cells.len(), CONTAINER_COLUMNS.len() - 1, "the first column is the label");
        assert_eq!(ro[0].menu.iter().map(|m| m.id.as_str()).collect::<Vec<_>>(), ["logs"]);
        let rw = container_items(&cs, &st, true);
        assert_eq!(rw[0].menu.iter().map(|m| m.id.as_str()).collect::<Vec<_>>(), ["logs", "shell", "stop", "restart"]);
        assert_eq!(rw[1].menu.iter().map(|m| m.id.as_str()).collect::<Vec<_>>(), ["logs", "start", "remove"]);
    }

    #[test]
    fn a_stop_runs_the_template_with_the_container_id_then_refreshes() {
        let mut core = FakeCore::new()
            .respond(host)
            .with(open())
            .with(Event::Ui(UiEvent { view: 1, node: CONTAINERS, input: Input::Menu((WEB.into(), "stop".into())) }));
        core.entry = entry(true);
        let core = run_plugin::<Docker>(core);
        let stop = core.plain_calls().into_iter().find_map(|c| match c {
            CoreCall::ExecRun(t, a, _) if t == "stop" => Some(a.clone()),
            _ => None,
        });
        assert_eq!(stop, Some(vec![("id".to_string(), WEB.to_string())]));
        assert!(!core.plain_calls().iter().any(|c| matches!(c, CoreCall::Confirm(..))), "the core confirms a change, not the plugin");
        assert_eq!(templates(&core).iter().filter(|t| *t == "ps").count(), 2, "refreshed after the change");
    }

    #[test]
    fn a_bad_key_never_reaches_a_command() {
        let mut core = FakeCore::new()
            .respond(host)
            .with(Event::Ui(UiEvent { view: 1, node: CONTAINERS, input: Input::Menu(("-v".into(), "remove".into())) }));
        core.entry = entry(true);
        assert!(templates(&run_plugin::<Docker>(core)).is_empty());
    }

    #[test]
    fn logs_open_in_a_read_only_dialog_and_the_shell_in_a_terminal() {
        let mut core = FakeCore::new()
            .respond(|id, c| match c {
                CoreCall::ExecTerminal(..) => vec![reply(id, Ok(ReplyValue::Connection(true)))],
                _ => host(id, c),
            })
            .with(open())
            .with(Event::Ui(UiEvent { view: 1, node: CONTAINERS, input: Input::Menu((WEB.into(), "logs".into())) }))
            .with(Event::Ui(UiEvent { view: 1, node: CONTAINERS, input: Input::Menu((WEB.into(), "shell".into())) }));
        core.entry = entry(true);
        let core = run_plugin::<Docker>(core);
        let dialog = core.plain_calls().into_iter().find_map(|c| if let CoreCall::OpenDialog(_, t, n) = c { Some((t.clone(), n.clone())) } else { None }).unwrap();
        assert!(dialog.0.starts_with("Logs: "));
        assert!(dialog.1.iter().any(|n| matches!(&n.component, Component::CodeEditor(e) if e.read_only && e.text.contains("started"))));
        // The line count is the subtitle label before the editor, not a line of the log text.
        assert!(matches!(&dialog.1[1].component, Component::Label(t) if t == "Last 500 lines"), "{:?}", dialog.1[1].component);
        assert!(dialog.1.iter().all(|n| !matches!(&n.component, Component::CodeEditor(e) if e.text.starts_with("Last "))));
        assert!(core.plain_calls().iter().any(|c| matches!(c, CoreCall::ExecTerminal(t, a, _) if t == "shell" && a[0].1 == WEB)));
    }

    #[test]
    fn a_permission_error_says_what_to_do_with_its_code() {
        let mut core = FakeCore::new()
            .respond(|id, c| match c {
                CoreCall::ExecRun(t, _, _) if t == "version" => vec![reply(id, out(1, "", "permission denied while trying to connect to the Docker daemon socket at unix:///var/run/docker.sock"))],
                _ => host(id, c),
            })
            .with(open());
        core.entry = entry(false);
        let view = last_view(&run_plugin::<Docker>(core));
        let status = view.iter().find(|n| n.id == STATUS).unwrap();
        assert!(matches!(&status.component, Component::Banner(b) if b.text.contains("docker group") && b.text.contains("GT-PLUG-004")), "{:?}", status.component);
    }

    #[test]
    fn the_tree_asks_for_containers_and_tables_for_rows() {
        // The app asks for the tree's items once the dashboard is set: after the last command.
        let mut core = FakeCore::new()
            .respond(|id, c| {
                let mut events = host(id, c);
                if matches!(c, CoreCall::ExecRun(t, _, _) if t == "networks") {
                    events.push(Event::Children(ChildrenAsk { ask: 9, view: 1, node: CONTAINERS, parent: None }));
                }
                events
            })
            .with(open());
        core.entry = entry(false);
        let core = run_plugin::<Docker>(core);
        let items = core.plain_calls().into_iter().find_map(|c| if let CoreCall::ProvideChildren(9, i) = c { Some(i.clone()) } else { None }).unwrap();
        assert_eq!(items.len(), 2);
    }

    #[test]
    fn each_load_patches_the_container_tree_so_the_apps_reload_it() {
        let mut core = FakeCore::new().respond(host).with(open());
        core.entry = entry(false);
        let core = run_plugin::<Docker>(core);
        let patched = core.plain_calls().into_iter().any(|c| matches!(c, CoreCall::PatchView(_, up, _) if up.iter().any(|n| n.id == CONTAINERS && matches!(n.component, Component::Tree(_)))));
        assert!(patched, "the tree is re-sent after the dashboard");
    }

    #[test]
    fn an_ask_before_the_dashboard_is_set_still_gets_the_containers() {
        // Windows asks once, while "Loading" shows, before the first command has answered.
        let mut core = FakeCore::new().respond(host).with(open()).with(Event::Children(ChildrenAsk { ask: 8, view: 1, node: CONTAINERS, parent: None }));
        core.entry = entry(false);
        let core = run_plugin::<Docker>(core);
        let items = core.plain_calls().into_iter().find_map(|c| if let CoreCall::ProvideChildren(8, i) = c { Some(i.clone()) } else { None }).unwrap();
        assert_eq!(items.len(), 2);
        assert_eq!(items[0].label, "web");
    }

    /// The fake host, then `events` once the dashboard is loaded (after the last network's inspect).
    fn loaded_then(events: Vec<Event>) -> impl FnMut(u32, &CoreCall) -> Vec<Event> {
        let mut pending = Some(events);
        move |id, c| {
            let mut out = host(id, c);
            if matches!(c, CoreCall::ExecRun(t, a, _) if t == "network-inspect" && a.iter().any(|(_, v)| v.starts_with("0a1b2c"))) {
                out.extend(pending.take().unwrap_or_default());
            }
            out
        }
    }

    fn ui_event(node: NodeId, input: Input) -> Event {
        Event::Ui(UiEvent { view: 1, node, input })
    }

    fn patched(core: &FakeCore, id: NodeId) -> Option<Component> {
        core.plain_calls().into_iter().rev().find_map(|c| match c {
            CoreCall::PatchView(_, up, _) => up.iter().find(|n| n.id == id).map(|n| n.component.clone()),
            _ => None,
        })
    }

    fn children_answers(core: &FakeCore) -> Vec<Vec<TreeItem>> {
        core.plain_calls().into_iter().filter_map(|c| if let CoreCall::ProvideChildren(_, i) = c { Some(i.clone()) } else { None }).collect()
    }

    #[test]
    fn the_containers_toolbar_draws_above_the_table_and_the_old_ids_stay() {
        let nodes = dashboard("x", ui::label(""), [0, 0, 0]);
        let order: Vec<NodeId> = nodes.iter().filter(|n| n.parent == Some(CONTAINERS_TAB)).map(|n| n.id).collect();
        assert_eq!(order, [CONTAINER_BAR, CONTAINERS, DETAIL_TITLE, DETAIL]);
        assert!(nodes.iter().any(|n| n.id == super::NETWORKS && n.parent == Some(NETWORKS_TAB)));
        let Component::Tree(t) = &nodes.iter().find(|n| n.id == CONTAINERS).unwrap().component else { panic!() };
        assert!(t.columns.iter().all(|c| c.sortable) && t.columns[0].title == "Name");
    }

    #[test]
    fn networks_show_their_subnet_from_the_read_only_inspect() {
        let mut core = FakeCore::new().respond(loaded_then(vec![Event::Rows(RowsAsk { ask: 5, view: 1, node: super::NETWORKS, offset: 0, count: 50 })])).with(open());
        core.entry = entry(false);
        let core = run_plugin::<Docker>(core);
        let rows = core.plain_calls().into_iter().find_map(|c| if let CoreCall::ProvideRows(5, r, _) = c { Some(r.clone()) } else { None }).unwrap();
        assert!(matches!(&rows[0].cells[3], Cell::Text(t) if t == "172.17.0.0/16"), "{:?}", rows[0].cells);
        let inspect = core.plain_calls().into_iter().find_map(|c| match c {
            CoreCall::ExecRun(t, a, _) if t == "network-inspect" => Some(a.clone()),
            _ => None,
        });
        assert_eq!(inspect.unwrap()[0].0, "id");
    }

    #[test]
    fn filter_running_only_and_sort_answer_from_the_last_read_without_new_commands() {
        let mut core = FakeCore::new().respond(loaded_then(vec![ui_event(CONTAINERS, Input::Sorted((0, false))), Event::Children(ChildrenAsk { ask: 20, view: 1, node: CONTAINERS, parent: None }), ui_event(RUNNING, Input::Toggled(true)), Event::Children(ChildrenAsk { ask: 21, view: 1, node: CONTAINERS, parent: None }), ui_event(RUNNING, Input::Toggled(false)), ui_event(FILTER, Input::Text("POSTGRES".into())), Event::Children(ChildrenAsk { ask: 22, view: 1, node: CONTAINERS, parent: None })])).with(open());
        core.entry = entry(false);
        let core = run_plugin::<Docker>(core);
        let by_ask = |ask: u32| core.plain_calls().into_iter().find_map(|c| if let CoreCall::ProvideChildren(a, i) = c { (*a == ask).then(|| i.iter().map(|i| i.label.clone()).collect::<Vec<_>>()) } else { None }).unwrap();
        assert_eq!(by_ask(20), ["web", "db"], "Name, descending");
        assert_eq!(by_ask(21), ["web"], "running only");
        assert_eq!(by_ask(22), ["db"], "the filter, any case");
        assert_eq!(templates(&core).iter().filter(|t| *t == "ps").count(), 1, "no new docker ps for a sort or filter");
        assert!(matches!(patched(&core, RUNNING), Some(Component::Toggle(t)) if !t.value), "Running only is echoed");
        assert!(!children_answers(&core).is_empty());
    }

    #[test]
    fn a_selection_enables_its_actions_and_shows_details() {
        let mut core = FakeCore::new().respond(loaded_then(vec![ui_event(CONTAINERS, Input::Selected(vec![WEB.into()])), Event::Rows(RowsAsk { ask: 30, view: 1, node: DETAIL, offset: 0, count: 50 })])).with(open());
        core.entry = entry(true);
        let core = run_plugin::<Docker>(core);
        assert!(matches!(patched(&core, START_STOP), Some(Component::Button(b)) if b.label == "Stop" && b.enabled));
        assert!(matches!(patched(&core, SHELL), Some(Component::Button(b)) if b.enabled));
        assert!(matches!(patched(&core, DETAIL_TITLE), Some(Component::Label(t)) if t == "web"));
        let rows = core.plain_calls().into_iter().find_map(|c| if let CoreCall::ProvideRows(30, r, _) = c { Some(r.clone()) } else { None }).unwrap();
        let names: Vec<String> = rows.iter().map(|r| cell_text(&r.cells[0])).collect();
        assert!(names.contains(&"Command".to_string()) && names.contains(&"Created".to_string()) && names.contains(&"CPU".to_string()), "{names:?}");
    }

    #[test]
    fn toolbar_actions_follow_allow_changes_and_run_on_the_selection() {
        // Changes off: Stop is disabled and pressing it runs nothing; Logs still works.
        let mut core = FakeCore::new().respond(loaded_then(vec![ui_event(CONTAINERS, Input::Selected(vec![WEB.into()])), ui_event(START_STOP, Input::Pressed), ui_event(LOGS, Input::Pressed)])).with(open());
        core.entry = entry(false);
        let core = run_plugin::<Docker>(core);
        assert!(matches!(patched(&core, START_STOP), Some(Component::Button(b)) if !b.enabled));
        assert!(!templates(&core).iter().any(|t| t == "stop"));
        assert!(templates(&core).iter().any(|t| t == "logs"));
        // Changes on: Stop runs `stop` on the selected container.
        let mut core = FakeCore::new().respond(loaded_then(vec![ui_event(CONTAINERS, Input::Selected(vec![WEB.into()])), ui_event(START_STOP, Input::Pressed)])).with(open());
        core.entry = entry(true);
        let core = run_plugin::<Docker>(core);
        let stop = core.plain_calls().into_iter().find_map(|c| match c {
            CoreCall::ExecRun(t, a, _) if t == "stop" => Some(a.clone()),
            _ => None,
        });
        assert_eq!(stop, Some(vec![("id".to_string(), WEB.to_string())]));
    }

    #[test]
    fn the_toolbar_is_icons_and_remove_is_for_a_stopped_container() {
        let nodes = dashboard("", ui::label(""), [0, 0, 0]);
        let bar: Vec<_> = nodes.iter().filter(|n| n.parent == Some(CONTAINER_BAR)).map(|n| n.id).collect();
        assert_eq!(bar, [FILTER, RUNNING, LOGS, SHELL, START_STOP, RESTART, REMOVE], "Remove last, after Restart");
        for id in [LOGS, SHELL, START_STOP, RESTART, REMOVE] {
            let n = nodes.iter().find(|n| n.id == id).unwrap();
            assert!(matches!(&n.component, Component::Button(b) if b.icon.is_some()), "{id} is an icon button");
        }
        // A running container: Remove is off and pressing it runs nothing.
        let mut core = FakeCore::new().respond(loaded_then(vec![ui_event(CONTAINERS, Input::Selected(vec![WEB.into()])), ui_event(REMOVE, Input::Pressed)])).with(open());
        core.entry = entry(true);
        let core = run_plugin::<Docker>(core);
        assert!(matches!(patched(&core, REMOVE), Some(Component::Button(b)) if !b.enabled));
        assert!(!templates(&core).iter().any(|t| t == "remove"));
        // A stopped one: Remove runs `remove` on it (the core confirms it).
        let mut core = FakeCore::new().respond(loaded_then(vec![ui_event(CONTAINERS, Input::Selected(vec![DB.into()])), ui_event(REMOVE, Input::Pressed)])).with(open());
        core.entry = entry(true);
        let core = run_plugin::<Docker>(core);
        assert!(matches!(patched(&core, REMOVE), Some(Component::Button(b)) if b.enabled && b.icon.as_deref() == Some("remove")));
        assert!(templates(&core).iter().any(|t| t == "remove"));
    }

    #[test]
    fn tables_sort_by_amount_or_text() {
        let mut rows = image_rows(&parse_lines::<Image>(IMAGES).items);
        sort_rows(&mut rows, 2, false);
        let sizes: Vec<f64> = rows.iter().map(|r| magnitude(&cell_text(&r.cells[2]))).collect();
        assert!(sizes.windows(2).all(|w| w[0] >= w[1]), "{sizes:?}");
        assert_eq!(compare("b", "A"), std::cmp::Ordering::Greater);
    }
}
