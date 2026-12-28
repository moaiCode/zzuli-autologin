use serde::{Deserialize, Serialize};
use std::fs;
use std::path::PathBuf;

pub fn app_dir() -> PathBuf {
    let base = std::env::var("APPDATA").unwrap_or_else(|_| ".".to_string());
    PathBuf::from(base).join("ZzuliAutoLogin")
}
pub fn config_path() -> PathBuf { app_dir().join("config.json") }
pub fn log_path() -> PathBuf { app_dir().join("auto-login.log") }
pub fn status_path() -> PathBuf { app_dir().join("status.json") }

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct AppConfig {
    pub ssid: String,
    pub portal: String,
    pub portal_api: String,
    pub portal_wired: String,
    pub portal_wired_api: String,
    pub username: String,
    pub password: String,
    pub account_suffix: String,
    pub net_mode: String,
    pub auto_start: bool,
    pub notify_enabled: bool,
    pub keep_alive: bool,
    pub theme: String,
    pub notify_online: bool,
    pub notify_offline: bool,
    pub notify_fail: bool,
    pub notify_night: bool,
    pub notify_wifi: bool,
    pub notify_sound: bool,
    pub check_interval_sec: i32,
    pub wifi_retry_interval_sec: i32,
    pub probe_timeout_ms: i32,
    pub login_retry: i32,
    pub login_retry_delay_ms: i32,
    pub notify_cooldown_sec: i32,
    pub reconnect_backoff_sec: Vec<i32>,
    pub probe_urls: Vec<String>,
}

impl Default for AppConfig {
    fn default() -> Self {
        AppConfig {
            ssid: "zzuli-student".into(),
            portal: "http://10.168.6.10".into(),
            portal_api: "http://10.168.6.10:801".into(),
            portal_wired: "http://10.30.1.19".into(),
            portal_wired_api: "http://10.30.1.19:801".into(),
            username: String::new(),
            password: String::new(),
            account_suffix: "@zzulis".into(),
            net_mode: "auto".into(),
            auto_start: true,
            notify_enabled: true,
            keep_alive: true,
            theme: "system".into(),
            notify_online: true,
            notify_offline: true,
            notify_fail: true,
            notify_night: true,
            notify_wifi: true,
            notify_sound: false,
            check_interval_sec: 60,
            wifi_retry_interval_sec: 15,
            probe_timeout_ms: 6000,
            login_retry: 3,
            login_retry_delay_ms: 4000,
            notify_cooldown_sec: 120,
            reconnect_backoff_sec: vec![15, 30, 60, 120, 300],
            probe_urls: vec![
                "http://www.msftconnecttest.com/connecttest.txt".into(),
                "http://www.baidu.com".into(),
                "http://1.1.1.1".into(),
            ],
        }
    }
}

impl AppConfig {
    pub fn load() -> AppConfig {
        if let Ok(s) = fs::read_to_string(config_path()) {
            if let Ok(mut c) = serde_json::from_str::<AppConfig>(&s) {
                c.apply_defaults();
                return c;
            }
        }
        AppConfig::default()
    }

    // Strict load for hot reload: never fall back to defaults on a half-written file.
    pub fn load_strict() -> Option<AppConfig> {
        let s = fs::read_to_string(config_path()).ok()?;
        if s.is_empty() || !s.contains("\"portal\"") { return None; }
        serde_json::from_str::<AppConfig>(&s).ok().map(|mut c| { c.apply_defaults(); c })
    }

    pub fn save(&self) {
        let _ = fs::create_dir_all(app_dir());
        if let Ok(json) = serde_json::to_string(self) {
            let _ = fs::write(config_path(), json);
        }
    }

    pub fn apply_defaults(&mut self) {
        if self.probe_urls.is_empty() { self.probe_urls = AppConfig::default().probe_urls; }
        if self.reconnect_backoff_sec.is_empty() { self.reconnect_backoff_sec = vec![15, 30, 60, 120, 300]; }
        if self.net_mode != "wired" && self.net_mode != "wireless" { self.net_mode = "auto".into(); }
        if self.theme != "light" && self.theme != "dark" && self.theme != "system" { self.theme = "system".into(); }
        self.check_interval_sec = self.check_interval_sec.clamp(10, 3600);
        self.wifi_retry_interval_sec = self.wifi_retry_interval_sec.max(3);
        self.login_retry = self.login_retry.clamp(1, 10);
        self.notify_cooldown_sec = self.notify_cooldown_sec.clamp(0, 86400);
        if self.ssid.is_empty() { self.ssid = "zzuli-student".into(); }
        if self.portal.is_empty() { self.portal = "http://10.168.6.10".into(); }
        if self.portal_api.is_empty() { self.portal_api = "http://10.168.6.10:801".into(); }
        if self.portal_wired.is_empty() { self.portal_wired = "http://10.30.1.19".into(); }
        if self.portal_wired_api.is_empty() { self.portal_wired_api = "http://10.30.1.19:801".into(); }
        if self.account_suffix.is_empty() { self.account_suffix = "@zzulis".into(); }
        if self.account_suffix == "@dx" { self.account_suffix = "@telecom".into(); }
        if self.account_suffix == "@lt" { self.account_suffix = "@unicom".into(); }
        match self.account_suffix.as_str() {
            "@zzulis" | "@cmcc" | "@unicom" | "@telecom" | "@other" => {}
            _ => self.account_suffix = "@zzulis".into(),
        }
    }

    pub fn has_account(&self) -> bool {
        !self.username.is_empty() && !self.password.is_empty()
    }

    pub fn notify_kind_enabled(&self, kind: &str) -> bool {
        match kind {
            "online" => self.notify_online,
            "offline" => self.notify_offline,
            "login-fail" | "online-elsewhere" => self.notify_fail,
            "night-ban" => self.notify_night,
            "wifi-connected" => self.notify_wifi,
            _ => true,
        }
    }
}

pub fn operator_label(suffix: &str) -> &'static str {
    match suffix {
        "@cmcc" => "中国移动",
        "@unicom" => "中国联通",
        "@telecom" => "中国电信",
        "@other" => "校园单宽",
        _ => "校园网",
    }
}

pub const OP_LABELS: [&str; 5] = ["校园网", "中国移动", "中国联通", "中国电信", "校园单宽"];
pub const OP_SUFFIX: [&str; 5] = ["@zzulis", "@cmcc", "@unicom", "@telecom", "@other"];

pub const MODE_LABELS: [&str; 3] = ["自动（优先有线 · 推荐）", "有线（网线）", "无线 WiFi（zzuli-student）"];
pub const MODE_VALUES: [&str; 3] = ["auto", "wired", "wireless"];

pub fn mode_label(m: &str) -> &'static str {
    match m {
        "wired" => "有线",
        "wireless" => "无线 WiFi",
        _ => "自动（优先有线）",
    }
}