use crate::config::{app_dir, status_path};
use serde::{Deserialize, Serialize};
use std::fs;
use std::sync::{Mutex, OnceLock};
use std::time::{SystemTime, UNIX_EPOCH};

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct AppStatus {
    pub state: String,
    pub detail: String,
    pub ip: String,
    pub link: String,
    pub updated_at: String,
    pub heartbeat: i64,
    pub pid: u32,
    pub started_at: String,
}

impl Default for AppStatus {
    fn default() -> Self {
        AppStatus {
            state: "unknown".into(),
            detail: String::new(),
            ip: String::new(),
            link: String::new(),
            updated_at: String::new(),
            heartbeat: 0,
            pid: 0,
            started_at: String::new(),
        }
    }
}

impl AppStatus {
    pub fn load_from_disk() -> AppStatus {
        if let Ok(s) = fs::read_to_string(status_path()) {
            if let Ok(v) = serde_json::from_str::<AppStatus>(&s) {
                return v;
            }
        }
        AppStatus::default()
    }
}

struct Store {
    latest: AppStatus,
    loaded: bool,
}

static STORE: OnceLock<Mutex<Store>> = OnceLock::new();

fn store() -> &'static Mutex<Store> {
    STORE.get_or_init(|| Mutex::new(Store { latest: AppStatus::default(), loaded: false }))
}

fn write_file(s: &AppStatus) {
    let _ = fs::create_dir_all(app_dir());
    if let Ok(json) = serde_json::to_string(s) {
        let _ = fs::write(status_path(), json);
    }
}

pub fn publish(s: &AppStatus) {
    let mut g = store().lock().unwrap_or_else(|e| e.into_inner());
    g.latest = s.clone();
    g.loaded = true;
    write_file(&g.latest);
}

pub fn peek() -> AppStatus {
    let mut g = store().lock().unwrap_or_else(|e| e.into_inner());
    if !g.loaded {
        g.latest = AppStatus::load_from_disk();
        g.loaded = true;
    }
    g.latest.clone()
}

pub fn now_epoch() -> i64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0)
}

pub fn beat(now: i64, pid: u32) {
    let mut g = store().lock().unwrap_or_else(|e| e.into_inner());
    if !g.loaded {
        g.latest = AppStatus::load_from_disk();
        g.loaded = true;
    }
    if g.latest.heartbeat == now { return; }
    g.latest.heartbeat = now;
    if g.latest.pid == 0 { g.latest.pid = pid; }
    if g.latest.started_at.is_empty() {
        g.latest.started_at = chrono::Local::now().format("%Y/%m/%d %H:%M:%S").to_string();
    }
    write_file(&g.latest);
}