use crate::config::{self, AppConfig};
use crate::logger::log;
use crate::netutil::{self, NetAdapter};
use crate::notify;
use crate::portal::{self, PortalSite};
use crate::status::{self, AppStatus};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant, SystemTime};

const NIGHT_RETRY_SEC: i32 = 900;
const WIRED_GRACE_MS: u64 = 12000;
const STALE_RETRY_SEC: i32 = 15;
const STALE_LOGOUT_EVERY_SEC: i32 = 60;

pub struct Inner {
    cfg: Arc<Mutex<AppConfig>>,
    life: Mutex<()>,
    worker: Mutex<Option<JoinHandle<()>>>,
    running: AtomicBool,
    gen: AtomicU64,
    wake_flag: Mutex<bool>,
    wake_cv: Condvar,
    manual: AtomicBool,
    reset_night: AtomicBool,
    night_blocked: AtomicBool,
    watchers_started: AtomicBool,
    last_net_wake: Mutex<Option<Instant>>,
}

#[derive(Clone)]
pub struct Engine {
    pub inner: Arc<Inner>,
}

impl Engine {
    pub fn new(cfg: Arc<Mutex<AppConfig>>) -> Engine {
        Engine {
            inner: Arc::new(Inner {
                cfg,
                life: Mutex::new(()),
                worker: Mutex::new(None),
                running: AtomicBool::new(false),
                gen: AtomicU64::new(0),
                wake_flag: Mutex::new(false),
                wake_cv: Condvar::new(),
                manual: AtomicBool::new(false),
                reset_night: AtomicBool::new(false),
                night_blocked: AtomicBool::new(false),
                watchers_started: AtomicBool::new(false),
                last_net_wake: Mutex::new(None),
            }),
        }
    }

    fn cfg(&self) -> AppConfig {
        self.inner.cfg.lock().unwrap_or_else(|e| e.into_inner()).clone()
    }

    fn alive(&self, gen: u64) -> bool {
        self.inner.running.load(Ordering::SeqCst) && self.inner.gen.load(Ordering::SeqCst) == gen
    }

    pub fn is_running(&self) -> bool {
        self.inner.running.load(Ordering::SeqCst)
    }

    pub fn wake(&self) {
        let mut f = self.inner.wake_flag.lock().unwrap_or_else(|e| e.into_inner());
        *f = true;
        self.inner.wake_cv.notify_all();
    }

    pub fn request_login(&self) {
        self.inner.manual.store(true, Ordering::SeqCst);
        self.inner.reset_night.store(true, Ordering::SeqCst);
        self.wake();
    }

    fn ensure_watchers(&self) {
        if self.inner.watchers_started.swap(true, Ordering::SeqCst) { return; }
        // config.json hot reload watcher (poll mtime/content every 500ms)
        let inner = self.inner.clone();
        thread::spawn(move || {
            let mut last_raw = String::new();
            loop {
                thread::sleep(Duration::from_millis(500));
                let raw = std::fs::read_to_string(config::config_path()).unwrap_or_default();
                if raw == last_raw { continue; }
                last_raw = raw.clone();
                if raw.is_empty() || !raw.contains("\"portal\"") { continue; }
                let fresh = match serde_json::from_str::<AppConfig>(&raw) {
                    Ok(mut c) => { c.apply_defaults(); c },
                    Err(_) => continue,
                };
                let engine = Engine { inner: inner.clone() };
                let (changed, was_keep, now_keep, running) = {
                    let mut cfg = inner.cfg.lock().unwrap_or_else(|e| e.into_inner());
                    if *cfg == fresh { continue; }
                    let was_keep = cfg.keep_alive;
                    let now_keep = fresh.keep_alive;
                    *cfg = fresh;
                    (true, was_keep, now_keep, inner.running.load(Ordering::SeqCst))
                };
                if !changed { continue; }
                if was_keep && !now_keep {
                    if running {
                        log("config.json changed on disk: keepAlive turned off, stopping daemon");
                        engine.stop();
                    }
                    crate::autostart::remove_watchdog_task();
                    continue;
                }
                if !running {
                    log("config.json changed on disk, reloaded (daemon stopped, no re-check)");
                    continue;
                }
                inner.night_blocked.store(false, Ordering::SeqCst);
                inner.reset_night.store(true, Ordering::SeqCst);
                log("config.json changed on disk, reloaded without restart; re-check now");
                engine.wake();
            }
        });
        // network-change + resume watcher (poll adapter state every 2s)
        let inner = self.inner.clone();
        thread::spawn(move || {
            let mut last_sig = String::new();
            let mut last_wall = SystemTime::now();
            loop {
                thread::sleep(Duration::from_millis(2000));
                let now_wall = SystemTime::now();
                let gap = now_wall.duration_since(last_wall).map(|d| d.as_secs()).unwrap_or(0);
                last_wall = now_wall;
                let engine = Engine { inner: inner.clone() };
                if gap > 30 {
                    // System resumed from sleep/hibernate
                    if inner.running.load(Ordering::SeqCst) {
                        inner.reset_night.store(true, Ordering::SeqCst);
                        log("system resumed from sleep, re-check now");
                        engine.wake();
                    }
                    continue;
                }
                let list = netutil::list_adapters();
                let sig = list.iter().map(|a| format!("{}|{}|{}|{}", a.name, a.up, a.ipv4, a.gateway)).collect::<Vec<_>>().join(";");
                if sig == last_sig { continue; }
                let old = std::mem::replace(&mut last_sig, sig);
                if old.is_empty() { continue; }
                if inner.night_blocked.load(Ordering::SeqCst) { continue; }
                {
                    let mut last = inner.last_net_wake.lock().unwrap_or_else(|e| e.into_inner());
                    if let Some(t) = *last {
                        if t.elapsed().as_secs() < 5 { continue; }
                    }
                    *last = Some(Instant::now());
                }
                if inner.running.load(Ordering::SeqCst) {
                    log("network change (address changed), re-check now");
                    engine.wake();
                }
            }
        });
    }

    fn spawn_worker(&self, my_gen: u64) {
        let inner = self.inner.clone();
        let h = thread::spawn(move || {
            let engine = Engine { inner };
            worker_loop(&engine, my_gen);
        });
        *self.inner.worker.lock().unwrap_or_else(|e| e.into_inner()) = Some(h);
    }

    pub fn start(&self) {
        let _g = self.inner.life.lock().unwrap_or_else(|e| e.into_inner());
        if self.inner.running.load(Ordering::SeqCst) { return; }
        self.inner.running.store(true, Ordering::SeqCst);
        let my_gen = self.inner.gen.fetch_add(1, Ordering::SeqCst) + 1;
        self.ensure_watchers();
        let old = self.inner.worker.lock().unwrap_or_else(|e| e.into_inner()).take();
        match old {
            None => self.spawn_worker(my_gen),
            Some(h) if h.is_finished() => { drop(h); self.spawn_worker(my_gen); }
            Some(h) => {
                let inner = self.inner.clone();
                thread::spawn(move || {
                    let _ = h.join();
                    let _g = inner.life.lock().unwrap_or_else(|e| e.into_inner());
                    if inner.running.load(Ordering::SeqCst) && inner.gen.load(Ordering::SeqCst) == my_gen {
                        let mut w = inner.worker.lock().unwrap_or_else(|e| e.into_inner());
                        if w.is_none() {
                            let inner2 = inner.clone();
                            let h2 = thread::spawn(move || {
                                let engine = Engine { inner: inner2 };
                                worker_loop(&engine, my_gen);
                            });
                            *w = Some(h2);
                        }
                    }
                });
            }
        }
    }

    pub fn stop(&self) {
        let _g = self.inner.life.lock().unwrap_or_else(|e| e.into_inner());
        let was_running = self.inner.running.load(Ordering::SeqCst) || self.inner.worker.lock().unwrap_or_else(|e| e.into_inner()).is_some();
        self.inner.running.store(false, Ordering::SeqCst);
        self.inner.gen.fetch_add(1, Ordering::SeqCst);
        self.wake();
        // Detach the old worker handle: it exits on its own thanks to generation checks
        // (all status/notification writes from a stale worker are suppressed).
        let old = self.inner.worker.lock().unwrap_or_else(|e| e.into_inner()).take();
        if let Some(h) = old {
            if !h.is_finished() { log("daemon: worker still finishing a blocked call, it will exit without re-looping"); }
        }
        let cur = status::peek();
        if was_running || cur.state != "stopped" {
            set_status_now("stopped", "守护已停止（未开启“始终保持网络连接”）", "", "");
        }
    }
}

fn set_status_now(state: &str, detail: &str, ip: &str, link: &str) {
    let cur = status::peek();
    let mut s = AppStatus {
        state: state.into(),
        detail: detail.into(),
        ip: ip.into(),
        link: link.into(),
        updated_at: chrono::Local::now().format("%Y/%m/%d %H:%M:%S").to_string(),
        heartbeat: status::now_epoch(),
        pid: std::process::id(),
        started_at: if cur.started_at.is_empty() { chrono::Local::now().format("%Y/%m/%d %H:%M:%S").to_string() } else { cur.started_at.clone() },
    };
    if s.started_at.is_empty() { s.started_at = chrono::Local::now().format("%Y/%m/%d %H:%M:%S").to_string(); }
    if cur.state == s.state && cur.detail == s.detail && cur.ip == s.ip && cur.link == s.link && cur.started_at == s.started_at {
        // still refresh heartbeat/time
    }
    status::publish(&s);
}

struct St {
    gen: u64,
    last_link_log_key: String,
    last_dual_note_key: String,
    last_ssid_ok: Option<Instant>,
    last_online: bool,
    has_last_online: bool,
    offline_streak: i32,
    last_notify_kind: String,
    cur_link: String,
    last_wifi_hint: Option<Instant>,
    last_wired_online: Option<Instant>,
    last_wired_ip: String,
    last_wired_name: String,
    last_wired_mac: String,
    stale_session: bool,
    stale_since: Option<Instant>,
    last_stale_logout: Option<Instant>,
    adapter_ready: bool,
    night_blocked: bool,
}

impl St {
    fn new(gen: u64) -> St {
        St {
            gen,
            last_link_log_key: String::new(),
            last_dual_note_key: String::new(),
            last_ssid_ok: None,
            last_online: false,
            has_last_online: false,
            offline_streak: 0,
            last_notify_kind: String::new(),
            cur_link: String::new(),
            last_wifi_hint: None,
            last_wired_online: None,
            last_wired_ip: String::new(),
            last_wired_name: String::new(),
            last_wired_mac: String::new(),
            stale_session: false,
            stale_since: None,
            last_stale_logout: None,
            adapter_ready: false,
            night_blocked: false,
        }
    }

    fn set_status(&self, e: &Engine, state: &str, detail: &str, ip: &str) {
        if !e.alive(self.gen) { return; }
        set_status_now(state, detail, ip, &self.cur_link);
    }

    fn notify_edge(&mut self, e: &Engine, cfg: &AppConfig, kind: &str, title: &str, body: &str) {
        if !e.alive(self.gen) { return; }
        if kind == self.last_notify_kind { return; }
        self.last_notify_kind = kind.to_string();
        if !cfg.notify_enabled || !cfg.notify_kind_enabled(kind) { return; }
        notify::balloon(title, body, kind, cfg.notify_cooldown_sec, true, cfg.notify_sound);
    }

    fn backoff(&self, cfg: &AppConfig) -> i32 {
        let arr = &cfg.reconnect_backoff_sec;
        let idx = ((self.offline_streak - 1).max(0) as usize).min(arr.len().saturating_sub(1));
        arr.get(idx).copied().unwrap_or(15)
    }

    fn stale_wait_sec(&self) -> i32 {
        let mins = self.stale_since.map(|t| t.elapsed().as_secs() as f64 / 60.0).unwrap_or(0.0);
        if mins < 2.0 { STALE_RETRY_SEC } else if mins < 10.0 { 30 } else { 60 }
    }
}

fn beat() {
    status::beat(status::now_epoch(), std::process::id());
}

fn sleep_engine(e: &Engine, gen: u64, ms: u64) {
    let mut left = ms;
    while e.alive(gen) && left > 0 {
        let step = left.min(500);
        {
            let mut f = e.inner.wake_flag.lock().unwrap_or_else(|err| err.into_inner());
            if *f { *f = false; break; }
            let (g, _res) = e.inner.wake_cv.wait_timeout(f, Duration::from_millis(step)).unwrap_or_else(|err| err.into_inner());
            f = g;
            if *f { *f = false; break; }
        }
        left -= step;
        beat();
    }
}

fn worker_loop(e: &Engine, my_gen: u64) {
    let cfg0 = e.cfg();
    log(&format!("===== daemon started (mode={}, pid={}, gen={}) =====", cfg0.net_mode, std::process::id(), my_gen));
    let mut st = St::new(my_gen);
    st.set_status(e, "busy", "守护进程已启动", "");
    beat();
    while e.alive(my_gen) {
        if e.inner.reset_night.swap(false, Ordering::SeqCst) {
            st.night_blocked = false;
            st.offline_streak = 0;
            e.inner.night_blocked.store(false, Ordering::SeqCst);
        }
        if e.inner.manual.load(Ordering::SeqCst) {
            st.last_stale_logout = None;
        }
        let cfg = e.cfg();
        let res = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| { st.cycle(e, &cfg, my_gen); }));
        if res.is_err() { log("cycle exception: panic in cycle"); }
        if !e.alive(my_gen) { break; }
        let wait_sec = if st.night_blocked { NIGHT_RETRY_SEC }
            else if !st.adapter_ready { cfg.wifi_retry_interval_sec }
            else if st.stale_session { st.stale_wait_sec() }
            else if st.offline_streak > 0 { st.backoff(&cfg) }
            else { cfg.check_interval_sec };
        let wait_sec = wait_sec.max(3);
        sleep_engine(e, my_gen, (wait_sec as u64) * 1000);
    }
    log(&format!("===== daemon stopped (gen={}) =====", my_gen));
}

fn wait_wired_grace(e: &Engine, st: &mut St, wifi_fallback: &NetAdapter) -> Option<NetAdapter> {
    let recently_online = st.last_wired_online.map(|t| t.elapsed().as_secs() < 180).unwrap_or(false);
    let mut wired_negotiating = false;
    for a in netutil::list_adapters() {
        if !a.wireless && a.up && !st.last_wired_name.is_empty() && a.name.eq_ignore_ascii_case(&st.last_wired_name) {
            wired_negotiating = true;
            break;
        }
    }
    if !recently_online && !wired_negotiating { return None; }
    log(&format!("wired link down/negotiating (wasOnlineRecently={}), wait up to {}s before using WiFi", recently_online, WIRED_GRACE_MS / 1000));
    st.cur_link = "wired".into();
    st.set_status(e, "busy", "等待有线网络恢复…", "");
    let mut waited: u64 = 0;
    while e.alive(st.gen) && waited < WIRED_GRACE_MS {
        let step = 1000u64.min(WIRED_GRACE_MS - waited);
        thread::sleep(Duration::from_millis(step));
        waited += step;
        beat();
        if !e.alive(st.gen) { return None; }
        if let Some(w) = netutil::pick_adapter("auto") {
            if !w.wireless {
                log(&format!("wired link is back after {}s, stay on wired", waited / 1000));
                return Some(w);
            }
        }
    }
    if !e.alive(st.gen) { return None; }
    log(&format!("wired still unavailable after {}s, falling back to {}", WIRED_GRACE_MS / 1000, wifi_fallback.name));
    netutil::pick_adapter("auto").filter(|a| !a.wireless)
}

fn log_dual_link_note(st: &mut St, active_wired: bool, active: &NetAdapter) {
    for a in netutil::list_adapters() {
        if !a.up || a.ipv4.is_empty() { continue; }
        if a.wireless != active_wired { continue; }
        let key = format!("{}|{}|{}|{}", if active_wired { "w" } else { "l" }, a.name, a.ipv4, active.name);
        if key == st.last_dual_note_key { continue; }
        st.last_dual_note_key = key;
        if active_wired {
            log(&format!("note: WiFi also up ({} {}), ignored while wired is active (avoids dual-login kick)", a.name, a.ipv4));
        } else {
            log(&format!("note: wired also up ({} {}), but wireless-only mode is selected; unplug the cable or use auto if auth fails", a.name, a.ipv4));
        }
    }
}

fn run_netsh_timeout(args: &str) -> String {
    let args = args.to_string();
    let (tx, rx) = std::sync::mpsc::channel();
    thread::spawn(move || {
        let parts: Vec<&str> = args.split_whitespace().collect();
        let out = netutil::run_cmd("netsh", &parts);
        let _ = tx.send(out);
    });
    rx.recv_timeout(Duration::from_secs(10)).unwrap_or_default()
}

fn get_mac(alias: &str) -> String {
    for a in netutil::list_adapters() {
        if a.name.eq_ignore_ascii_case(alias) {
            if a.mac.len() == 12 { return a.mac; }
        }
    }
    netutil::get_mac(alias)
}

impl St {
    fn ensure_wireless(&mut self, e: &Engine, cfg: &AppConfig, adapter: &NetAdapter, ip: &mut String, mac: &mut String) -> bool {
        let has_ip = !ip.is_empty();
        if has_ip && self.last_ssid_ok.map(|t| t.elapsed().as_secs() < 120).unwrap_or(false) { return true; }
        let ssid = netutil::get_wifi_ssid();
        if has_ip && (ssid.is_empty() || ssid == cfg.ssid) { self.last_ssid_ok = Some(Instant::now()); return true; }
        if !ssid.is_empty() && ssid == cfg.ssid { self.last_ssid_ok = Some(Instant::now()); return true; }
        self.last_ssid_ok = None;

        log(&format!("wireless not on {} (current={}), trying saved profile", cfg.ssid, if ssid.is_empty() { "none".to_string() } else { ssid }));
        let conn_out = run_netsh_timeout(&format!("wlan connect name={} ssid={}", cfg.ssid, cfg.ssid));
        if !conn_out.is_empty() && self.last_wifi_hint.map(|t| t.elapsed().as_secs() > 300).unwrap_or(true) {
            self.last_wifi_hint = Some(Instant::now());
            let one = conn_out.replace('\r', " ").replace('\n', " ");
            let one: String = one.trim().chars().take(160).collect();
            log(&format!("wlan connect note: {}", one));
        }
        thread::sleep(Duration::from_millis(4000));
        if !e.alive(self.gen) { return false; }
        if let Some(wl) = netutil::pick_adapter("wireless") {
            let ip2 = wl.ipv4.clone();
            let mac2 = get_mac(&wl.name);
            let ssid2 = netutil::get_wifi_ssid();
            let on_target = ssid2.is_empty() || ssid2 == cfg.ssid;
            if !ip2.is_empty() && on_target {
                *ip = ip2.clone();
                *mac = mac2;
                log(&format!("wifi connected, IP={}", ip));
                self.notify_edge(e, cfg, "wifi-connected", "WiFi 已连接", &format!("{}（IP {}）", cfg.ssid, ip));
                return true;
            }
            if !ip2.is_empty() && !on_target {
                log(&format!("wireless attached to other network ({}), waiting for {}", ssid2, cfg.ssid));
            }
        }
        let _ = adapter;
        false
    }

    fn cycle(&mut self, e: &Engine, cfg: &AppConfig, my_gen: u64) {
        let forced_login = e.inner.manual.swap(false, Ordering::SeqCst);
        self.gen = my_gen;
        if !e.alive(my_gen) { return; }
        if !cfg.has_account() {
            self.adapter_ready = false;
            self.set_status(e, "offline", "未填写账号密码，仅检测网络", "");
            log("account not configured, skip auth");
            return;
        }
        let mut adapter = match netutil::pick_adapter(&cfg.net_mode) {
            Some(a) => a,
            None => {
                self.adapter_ready = false;
                self.set_status(e, "busy", "未检测到可用网卡", "");
                log(&format!("no matching adapter for mode={}", cfg.net_mode));
                return;
            }
        };

        if cfg.net_mode == "auto" && adapter.wireless {
            let wifi_fallback = adapter.clone();
            let wired_back = wait_wired_grace(e, self, &wifi_fallback);
            if !e.alive(my_gen) { return; }
            if let Some(w) = wired_back { adapter = w; }
        }

        let mut ip = adapter.ipv4.clone();
        let mut mac = get_mac(&adapter.name);
        if mac.len() != 12 { mac = "000000000000".into(); }
        self.cur_link = if adapter.wireless { "wifi".into() } else { "wired".into() };
        if !adapter.wireless {
            self.last_wired_ip = ip.clone();
            self.last_wired_name = adapter.name.clone();
            self.last_wired_mac = mac.clone();
        }

        if adapter.wireless {
            if !self.ensure_wireless(e, cfg, &adapter, &mut ip, &mut mac) {
                self.adapter_ready = false;
                self.set_status(e, "busy", &format!("正在连接 WiFi：{}", cfg.ssid), &ip);
                return;
            }
            if !e.alive(my_gen) { return; }
        } else if ip.is_empty() {
            self.adapter_ready = false;
            self.set_status(e, "busy", "等待有线网络获取 IP", "");
            return;
        }

        self.adapter_ready = true;
        let wired = !adapter.wireless;
        let site: PortalSite = portal::site_for(cfg, wired);
        let link_label = if wired { "有线" } else { "WiFi" };
        let link_key = format!("{}|{}|{}|{}|{}", if wired { "wired" } else { "wifi" }, adapter.name, ip, site.portal, cfg.net_mode);
        if link_key != self.last_link_log_key {
            self.last_link_log_key = link_key;
            log(&format!("using portal {} ({})", site.portal, if wired { "wired" } else { "wireless" }));
            log(&format!("link: {} [{}] ip={} mode={}", link_label, adapter.name, ip, cfg.net_mode));
        }
        log_dual_link_note(self, wired, &adapter);

        let session_online = portal::is_session_online(&site);
        if !e.alive(my_gen) { return; }
        let reachable = portal::has_internet(cfg);
        if !e.alive(my_gen) { return; }
        let truly_online = reachable;
        if session_online && !reachable {
            log("pseudo-online: chkstatus result=1 but probes still hijacked -> treat as offline");
        }
        if session_online && wired { self.last_wired_online = Some(Instant::now()); }

        if truly_online {
            self.offline_streak = 0;
            self.night_blocked = false;
            e.inner.night_blocked.store(false, Ordering::SeqCst);
            self.stale_session = false;
            self.stale_since = None;
            if wired { self.last_wired_online = Some(Instant::now()); }
            let detail = format!("{}{}", if wired { "有线已联网" } else { "WiFi 已联网" }, if ip.is_empty() { String::new() } else { format!("，IP {}", ip) });
            self.set_status(e, "online", &detail, &ip);
            log(&format!("internet reachable (session={}), no auth needed", session_online));
            if self.has_last_online && !self.last_online {
                self.notify_edge(e, cfg, "online", "校园网已恢复", "网络重新连接成功");
            }
            self.last_notify_kind = "online".into();
            self.last_online = true;
            self.has_last_online = true;
            return;
        }

        if forced_login { log("manual login requested"); }
        log(&format!("session not authenticated (reachable={}), start auth", reachable));

        self.offline_streak += 1;
        let wait_sec = self.backoff(cfg);
        if self.has_last_online && self.last_online {
            self.notify_edge(e, cfg, "offline", "校园网掉线/被挤下线", "检测到未认证，正在自动重新认证");
        } else if !self.has_last_online {
            self.notify_edge(e, cfg, "offline", "校园网未认证", "网络不可用，正在尝试自动登录");
        }
        self.last_online = false;
        self.has_last_online = true;
        log(&format!("offline streak={}, retry in {}s", self.offline_streak, wait_sec));

        self.stale_session = false;
        self.set_status(e, "busy", &format!("{} 正在重新认证", link_label), &ip);
        self.login_with_retry(e, cfg, &site, &ip, &mac, wired, my_gen);
    }

    fn login_with_retry(&mut self, e: &Engine, cfg: &AppConfig, site: &PortalSite, ip: &str, mac: &str, wired: bool, my_gen: u64) {
        let mut already_online = false;
        let mut i = 1;
        while i <= cfg.login_retry {
            if !e.alive(my_gen) { return; }
            log(&format!("auth attempt {}/{}", i, cfg.login_retry));
            let r = portal::login(cfg, site, ip, mac, wired);
            if !e.alive(my_gen) { return; }
            if r.ok {
                log(&format!("auth response accepted: {}", r.raw));
                thread::sleep(Duration::from_millis(3000));
                if !e.alive(my_gen) { return; }
                let mut online_now = portal::has_internet(cfg);
                if !online_now {
                    thread::sleep(Duration::from_millis(2500));
                    if !e.alive(my_gen) { return; }
                    online_now = portal::has_internet(cfg);
                }
                if online_now {
                    if !e.alive(my_gen) { return; }
                    self.stale_session = false;
                    self.stale_since = None;
                    if wired { self.last_wired_online = Some(Instant::now()); }
                    let detail = format!("{}{}", if wired { "有线已联网" } else { "WiFi 已联网" }, if ip.is_empty() { String::new() } else { format!("，IP {}", ip) });
                    self.set_status(e, "online", &detail, ip);
                    self.notify_edge(e, cfg, "online", "校园网已登录", "门户认证成功，网络已连接");
                    self.offline_streak = 0;
                    self.night_blocked = false;
                    e.inner.night_blocked.store(false, Ordering::SeqCst);
                    self.last_online = true;
                    self.has_last_online = true;
                    return;
                }
                log("portal accepted the login but probes are still hijacked (pseudo-online), retry");
            } else {
                let msg = r.msg.clone();
                log(&format!("auth failed: {}", msg));
                if msg.contains("本时段禁止上网") {
                    self.night_blocked = true;
                    e.inner.night_blocked.store(true, Ordering::SeqCst);
                    break;
                }
                if msg.trim() == "512" {
                    already_online = true;
                    break;
                }
            }
            if i < cfg.login_retry {
                let delay = cfg.login_retry_delay_ms.max(200) as u64;
                let mut left = delay;
                while left > 0 && e.alive(my_gen) {
                    let s = left.min(500);
                    thread::sleep(Duration::from_millis(s));
                    left -= s;
                }
            }
            i += 1;
        }
        if !e.alive(my_gen) { return; }
        if self.night_blocked {
            let mins = NIGHT_RETRY_SEC / 60;
            log(&format!("auth blocked by portal: campus network closed for this period; retry every {} min", mins));
            self.set_status(e, "offline", &format!("{}当前时段禁止上网，{} 分钟后自动重试", if wired { "有线" } else { "WiFi " }, mins), ip);
            self.notify_edge(e, cfg, "night-ban", "校园网当前时段禁止上网", &format!("已进入校园网断网时段，将每 {} 分钟自动重试", mins));
            return;
        }
        if already_online {
            self.handle_already_online(e, cfg, site, ip, mac, wired, my_gen);
            return;
        }
        self.set_status(e, "offline", &format!("{}认证失败或未真正联网，将按退避策略重试", if wired { "有线" } else { "WiFi " }), ip);
        self.notify_edge(e, cfg, "login-fail", "校园网认证失败",
            if wired { "多次尝试均未成功，请检查账号密码或门户状态" } else { "多次尝试均未成功，请检查账号密码、运营商选择或门户状态" });
    }

    fn handle_already_online(&mut self, e: &Engine, cfg: &AppConfig, site: &PortalSite, ip: &str, mac: &str, wired: bool, my_gen: u64) {
        if !e.alive(my_gen) { return; }
        self.stale_session = true;
        if self.stale_since.is_none() { self.stale_since = Some(Instant::now()); }
        log("auth reply 512: account is still online elsewhere (other link or terminal), stop login retries");

        let should_try_logout = self.last_stale_logout.map(|t| t.elapsed().as_secs() >= STALE_LOGOUT_EVERY_SEC as u64).unwrap_or(true);
        if should_try_logout {
            self.last_stale_logout = Some(Instant::now());
            let mut cleared = false;
            let lr = portal::logout(cfg, site, ip, mac, wired, ip);
            if lr.ok { cleared = true; }
            if !cleared && !wired && cfg.net_mode == "auto" && !self.last_wired_ip.is_empty()
                && self.last_wired_online.map(|t| t.elapsed().as_secs() < 600).unwrap_or(false) {
                let wired_site = portal::site_for(cfg, true);
                let lw = portal::logout(cfg, &wired_site, ip, mac, false, &self.last_wired_ip);
                if lw.ok { cleared = true; }
            }
            if !e.alive(my_gen) { return; }
            if cleared {
                log("stale session cleared by logout, retry login once");
                let r = portal::login(cfg, site, ip, mac, wired);
                if !e.alive(my_gen) { return; }
                if r.ok {
                    thread::sleep(Duration::from_millis(3000));
                    if !e.alive(my_gen) { return; }
                    let mut online_now = portal::has_internet(cfg);
                    if !online_now {
                        thread::sleep(Duration::from_millis(2500));
                        if !e.alive(my_gen) { return; }
                        online_now = portal::has_internet(cfg);
                    }
                    if online_now {
                        if !e.alive(my_gen) { return; }
                        log("login succeeded after clearing the stale session");
                        self.stale_session = false;
                        self.stale_since = None;
                        self.offline_streak = 0;
                        self.night_blocked = false;
                        e.inner.night_blocked.store(false, Ordering::SeqCst);
                        self.last_online = true;
                        self.has_last_online = true;
                        if wired { self.last_wired_online = Some(Instant::now()); }
                        let detail = format!("{}{}", if wired { "有线已联网" } else { "WiFi 已联网" }, if ip.is_empty() { String::new() } else { format!("，IP {}", ip) });
                        self.set_status(e, "online", &detail, ip);
                        self.notify_edge(e, cfg, "online", "校园网已登录", "已清除旧会话，门户认证成功，网络已连接");
                        return;
                    }
                    log("portal accepted the login after logout but probes are still hijacked");
                } else {
                    log(&format!("login after logout was still rejected: {}", if r.msg.is_empty() { "portal rejected" } else { &r.msg }));
                }
            }
        }
        if !e.alive(my_gen) { return; }
        self.offline_streak = 1;
        let where_ = if wired { "账号仍在线于其他终端，等待会话释放后自动重试" } else { "账号仍在线于有线端或其他终端，等待释放后自动登录" };
        log(&format!("waiting for the stale session to be released, probe every {}s", self.stale_wait_sec()));
        self.set_status(e, "offline", where_, ip);
        self.notify_edge(e, cfg, "online-elsewhere", "校园网账号在其他终端仍在线",
            if wired { "账号还在别处在线，已暂停重复认证，会话释放后会自动登录" } else { "有线端或手机可能仍占着账号，已暂停重复认证，会话释放后会自动接管 WiFi" });
    }
}