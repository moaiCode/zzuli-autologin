use crate::autostart;
use crate::config::{self, mode_label, operator_label, AppConfig, MODE_LABELS, MODE_VALUES, OP_LABELS, OP_SUFFIX};
use crate::daemon::Engine;
use crate::diag::{self, DiagState};
use crate::logger::log;
use crate::netutil;
use crate::notify::{self, UiEvent};
use crate::portal;
use crate::status::{self, AppStatus};
use eframe::egui::{self, Align, Align2, Color32, FontId, Layout, Margin, RichText, Rounding, ScrollArea, Sense, Stroke, Vec2};
use std::sync::mpsc::Receiver;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

// ---------------------------------------------------------------------------
// Palette
// ---------------------------------------------------------------------------

#[derive(Clone, Copy)]
pub struct Palette {
    pub bg: Color32,
    pub sidebar: Color32,
    pub card: Color32,
    pub card2: Color32,
    pub line: Color32,
    pub line_strong: Color32,
    pub text: Color32,
    pub text2: Color32,
    pub muted: Color32,
    pub accent: Color32,
    pub accent_soft: Color32,
    pub ok: Color32,
    pub ok_soft: Color32,
    pub warn: Color32,
    pub warn_soft: Color32,
    pub err: Color32,
    pub err_soft: Color32,
    pub hover: Color32,
}

fn hex(rgb: u32) -> Color32 { Color32::from_rgb(((rgb >> 16) & 0xff) as u8, ((rgb >> 8) & 0xff) as u8, (rgb & 0xff) as u8) }

impl Palette {
    fn light() -> Palette {
        Palette {
            bg: hex(0xF4F6FB), sidebar: hex(0xFFFFFF), card: hex(0xFFFFFF), card2: hex(0xF7F9FD),
            line: hex(0xE6EAF2), line_strong: hex(0xCFD6E4), text: hex(0x16213A), text2: hex(0x475467), muted: hex(0x8A94A6),
            accent: hex(0x2563EB), accent_soft: hex(0xEAF1FE), ok: hex(0x16A34A), ok_soft: hex(0xE9F7EE),
            warn: hex(0xD97706), warn_soft: hex(0xFEF3E2), err: hex(0xDC2626), err_soft: hex(0xFDECEC), hover: hex(0xF1F5FB),
        }
    }
    fn dark() -> Palette {
        Palette {
            bg: hex(0x0E1320), sidebar: hex(0x131A2A), card: hex(0x172032), card2: hex(0x1B2539),
            line: hex(0x26324A), line_strong: hex(0x3A4A66), text: hex(0xE7ECF6), text2: hex(0xB4C0D4), muted: hex(0x7C89A0),
            accent: hex(0x4F8BFF), accent_soft: hex(0x1B2A47), ok: hex(0x3DDC84), ok_soft: hex(0x143323),
            warn: hex(0xF5A524), warn_soft: hex(0x3A2C12), err: hex(0xF87171), err_soft: hex(0x3A1A1A), hover: hex(0x1F2A40),
        }
    }
}

fn system_prefers_dark() -> bool {
    use winreg::enums::HKEY_CURRENT_USER;
    use winreg::RegKey;
    RegKey::predef(HKEY_CURRENT_USER)
        .open_subkey("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize")
        .and_then(|k| k.get_value::<u32, _>("AppsUseLightTheme"))
        .map(|v| v == 0)
        .unwrap_or(false)
}

// ---------------------------------------------------------------------------
// UI helpers
// ---------------------------------------------------------------------------

fn card<R>(ui: &mut egui::Ui, p: &Palette, add: impl FnOnce(&mut egui::Ui) -> R) -> R {
    let resp = egui::Frame::none()
        .fill(p.card)
        .stroke(Stroke::new(1.0, p.line))
        .rounding(Rounding::same(14.0))
        .inner_margin(Margin::same(16.0))
        .show(ui, |ui| {
            ui.set_width(ui.available_width());
            add(ui)
        });
    resp.inner
}

fn subtitle(ui: &mut egui::Ui, p: &Palette, text: &str) {
    ui.label(RichText::new(text).size(12.0).color(p.muted));
}

fn page_header(ui: &mut egui::Ui, p: &Palette, title: &str, sub: &str, right: impl FnOnce(&mut egui::Ui)) {
    ui.horizontal(|ui| {
        ui.vertical(|ui| {
            ui.label(RichText::new(title).size(21.0).strong().color(p.text));
            ui.add_space(2.0);
            subtitle(ui, p, sub);
        });
        ui.with_layout(Layout::right_to_left(Align::Center), |ui| right(ui));
    });
    ui.add_space(14.0);
}

#[derive(Clone, Copy, PartialEq)]
enum BtnKind { Primary, Ghost, Soft, Danger, DangerGhost }

fn button(ui: &mut egui::Ui, p: &Palette, text: &str, kind: BtnKind, enabled: bool) -> egui::Response {
    let (fill, stroke, fg): (Color32, Color32, Color32) = match kind {
        BtnKind::Primary => (if enabled { p.accent } else { p.line_strong }, if enabled { p.accent } else { p.line_strong }, Color32::WHITE),
        BtnKind::Ghost => (p.card, p.line, if enabled { p.text } else { p.muted }),
        BtnKind::Soft => (p.accent_soft, p.accent_soft, p.accent),
        BtnKind::Danger => (p.err_soft, p.err_soft, p.err),
        BtnKind::DangerGhost => (p.card, p.line, p.err),
    };
    let b = egui::Button::new(RichText::new(text).size(13.5).color(fg).strong())
        .fill(fill)
        .stroke(Stroke::new(1.0, stroke))
        .rounding(Rounding::same(9.0))
        .min_size(Vec2::new(0.0, 34.0));
    ui.add_enabled(enabled, b)
}

fn switch(ui: &mut egui::Ui, p: &Palette, on: &mut bool) -> bool {
    let (rect, resp) = ui.allocate_exact_size(Vec2::new(44.0, 24.0), Sense::click());
    let mut changed = false;
    if resp.clicked() { *on = !*on; changed = true; }
    let painter = ui.painter();
    let bg = if *on { p.accent } else { p.line_strong };
    painter.rect_filled(rect, Rounding::same(12.0), bg);
    let cx = if *on { rect.right() - 12.0 } else { rect.left() + 12.0 };
    painter.circle_filled(egui::pos2(cx, rect.center().y), 8.5, Color32::from_white_alpha(250));
    if resp.hovered() { ui.ctx().set_cursor_icon(egui::CursorIcon::PointingHand); }
    changed
}

fn combo(ui: &mut egui::Ui, p: &Palette, id: &str, labels: &[&str], idx: &mut usize, width: f32) -> bool {
    let mut changed = false;
    egui::ComboBox::from_id_salt(id)
        .width(width)
        .selected_text(RichText::new(labels[*idx]).size(13.5).color(p.text))
        .show_ui(ui, |ui| {
            ui.set_min_width(width.max(150.0));
            for (i, l) in labels.iter().enumerate() {
                if ui.selectable_label(*idx == i, RichText::new(*l).size(13.5).color(p.text)).clicked() && *idx != i {
                    *idx = i;
                    changed = true;
                }
            }
        });
    changed
}

fn segmented(ui: &mut egui::Ui, p: &Palette, labels: &[&str], idx: &mut usize) -> bool {
    let mut changed = false;
    egui::Frame::none()
        .fill(p.card2)
        .stroke(Stroke::new(1.0, p.line))
        .rounding(Rounding::same(10.0))
        .inner_margin(Margin::same(3.0))
        .show(ui, |ui| {
            ui.spacing_mut().item_spacing.x = 3.0;
            ui.horizontal(|ui| {
                for (i, l) in labels.iter().enumerate() {
                    let sel = *idx == i;
                    let b = egui::Button::new(RichText::new(*l).size(12.5).strong().color(if sel { p.accent } else { p.text2 }))
                        .fill(if sel { p.accent_soft } else { Color32::TRANSPARENT })
                        .stroke(if sel { Stroke::new(1.0, p.accent) } else { Stroke::NONE })
                        .rounding(Rounding::same(8.0))
                        .min_size(Vec2::new(74.0, 28.0));
                    if ui.add(b).clicked() && *idx != i { *idx = i; changed = true; }
                }
            });
        });
    changed
}

fn toggle_row(ui: &mut egui::Ui, p: &Palette, title: &str, desc: &str, on: &mut bool, enabled: bool) -> bool {
    let mut changed = false;
    ui.horizontal(|ui| {
        ui.vertical(|ui| {
            ui.label(RichText::new(title).size(13.5).strong().color(if enabled { p.text } else { p.muted }));
            if !desc.is_empty() { subtitle(ui, p, desc); }
        });
        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
            if enabled {
                changed = switch(ui, p, on);
            } else {
                let mut off = *on;
                ui.add_enabled(false, egui::Checkbox::without_text(&mut off));
            }
        });
    });
    changed
}

fn divider(ui: &mut egui::Ui, p: &Palette) {
    ui.add_space(6.0);
    let (rect, _) = ui.allocate_exact_size(Vec2::new(ui.available_width(), 1.0), Sense::hover());
    ui.painter().rect_filled(rect, Rounding::ZERO, p.line);
    ui.add_space(6.0);
}

fn styled_input(ui: &mut egui::Ui, p: &Palette, text: &mut String, hint: &str, password: bool) -> bool {
    let resp = egui::Frame::none()
        .fill(p.card2)
        .stroke(Stroke::new(1.0, p.line))
        .rounding(Rounding::same(9.0))
        .inner_margin(Margin::symmetric(10.0, 8.0))
        .show(ui, |ui| {
            ui.add(
                egui::TextEdit::singleline(text)
                    .frame(false)
                    .password(password)
                    .hint_text(RichText::new(hint).size(13.0).color(p.muted))
                    .font(FontId::proportional(14.0))
                    .text_color(p.text)
                    .desired_width(f32::INFINITY),
            )
        });
    resp.inner.changed()
}

fn field_label(ui: &mut egui::Ui, p: &Palette, text: &str) {
    ui.label(RichText::new(text).size(12.5).strong().color(p.text2));
    ui.add_space(4.0);
}

fn note_bar(ui: &mut egui::Ui, p: &Palette, text: &str, tone: u8) {
    // tone: 0 info, 1 ok, 2 warn
    let (fg, bg) = match tone {
        1 => (p.ok, p.ok_soft),
        2 => (p.warn, p.warn_soft),
        _ => (p.accent, p.accent_soft),
    };
    egui::Frame::none()
        .fill(bg)
        .rounding(Rounding::same(9.0))
        .inner_margin(Margin::symmetric(10.0, 8.0))
        .show(ui, |ui| {
            ui.set_width(ui.available_width());
            ui.label(RichText::new(text).size(11.5).color(fg));
        });
}

fn dot(ui: &mut egui::Ui, color: Color32, size: f32) {
    let (rect, _) = ui.allocate_exact_size(Vec2::new(size, size), Sense::hover());
    ui.painter().circle_filled(rect.center(), size / 2.0, color);
}

fn chip(ui: &mut egui::Ui, p: &Palette, label: &str, value: &str) {
    let vw = value.chars().count() as f32 * 7.8;
    let lw = label.chars().count() as f32 * 10.5;
    let w = vw.max(lw).max(54.0) + 28.0;
    let (rect, _) = ui.allocate_exact_size(Vec2::new(w, 46.0), Sense::hover());
    let painter = ui.painter();
    painter.rect_filled(rect, Rounding::same(10.0), p.card);
    painter.text(egui::pos2(rect.left() + 13.0, rect.top() + 8.0), Align2::LEFT_TOP, label, FontId::proportional(10.5), p.muted);
    painter.text(egui::pos2(rect.left() + 13.0, rect.top() + 23.0), Align2::LEFT_TOP, value, FontId::proportional(14.0), p.text);
}

fn draw_state_glyph(painter: &egui::Painter, center: egui::Pos2, state: &str) {
    let white = Color32::WHITE;
    match state {
        "online" => {
            let pts = vec![
                egui::pos2(center.x - 11.0, center.y + 1.0),
                egui::pos2(center.x - 3.0, center.y + 9.0),
                egui::pos2(center.x + 12.0, center.y - 8.0),
            ];
            painter.add(egui::Shape::line(pts, Stroke::new(4.0, white)));
        }
        "busy" => {
            for dx in [-11.0f32, 0.0, 11.0] { painter.circle_filled(egui::pos2(center.x + dx, center.y), 3.2, white); }
        }
        "offline" => {
            painter.add(egui::Shape::line(vec![egui::pos2(center.x, center.y - 11.0), egui::pos2(center.x, center.y + 2.0)], Stroke::new(4.0, white)));
            painter.circle_filled(egui::pos2(center.x, center.y + 10.0), 2.6, white);
        }
        _ => {
            painter.add(egui::Shape::line(vec![egui::pos2(center.x - 10.0, center.y), egui::pos2(center.x + 10.0, center.y)], Stroke::new(4.0, white)));
        }
    }
}

fn mask_user(u: &str) -> String {
    let chars: Vec<char> = u.chars().collect();
    if chars.len() <= 6 { return u.to_string(); }
    let head: String = chars[..4].iter().collect();
    let tail: String = chars[chars.len() - 2..].iter().collect();
    format!("{}****{}", head, tail)
}

fn state_color(p: &Palette, state: &str) -> Color32 {
    match state {
        "online" => p.ok,
        "busy" => p.warn,
        "offline" => p.err,
        _ => p.muted,
    }
}

fn state_text(state: &str) -> &'static str {
    match state {
        "online" => "已认证在线",
        "busy" => "正在连接…",
        "offline" => "未连接 · 自动重试中",
        "stopped" => "服务已停止",
        _ => "等待检测",
    }
}

// ---------------------------------------------------------------------------
// Background states
// ---------------------------------------------------------------------------

#[derive(Default)]
struct WizState {
    busy: bool,
    msg: String,
    sub: String,
    err: String,
    done: Option<(bool, bool)>, // (wireless, night)
}

#[derive(Default)]
struct PingState {
    busy: bool,
    phase: String,
    gw: String,
    portal: String,
    web: String,
    tone_gw: u8,
    tone_portal: u8,
    tone_web: u8, // 0 none, 1 ok, 2 warn
}

// ---------------------------------------------------------------------------
// App
// ---------------------------------------------------------------------------

pub struct App {
    cfg: Arc<Mutex<AppConfig>>,
    engine: Engine,
    screen_wizard: bool,
    nav: &'static str,
    last_nav: &'static str,
    tray_rx: Receiver<UiEvent>,
    last_tray_state: String,
    allow_close: bool,
    quitting: bool,
    // wizard
    w_user: String,
    w_pass: String,
    w_show_pass: bool,
    w_mode_idx: usize,
    w_suffix_idx: usize,
    w_keep: bool,
    wiz: Arc<Mutex<WizState>>,
    // account drafts
    a_user: String,
    a_pass: String,
    a_show_pass: bool,
    a_mode_idx: usize,
    a_suffix_idx: usize,
    // ping & diag
    ping: Arc<Mutex<PingState>>,
    diag: Arc<Mutex<DiagState>>,
    // theme cache
    dark_cache: (bool, Instant),
    preview_sent_at: Option<Instant>,
}

impl App {
    pub fn new(cfg: Arc<Mutex<AppConfig>>, engine: Engine, tray_rx: Receiver<UiEvent>) -> App {
        let c = cfg.lock().unwrap_or_else(|e| e.into_inner()).clone();
        let mode_idx = MODE_VALUES.iter().position(|m| *m == c.net_mode).unwrap_or(0);
        let suffix_idx = OP_SUFFIX.iter().position(|m| *m == c.account_suffix).unwrap_or(0);
        App {
            screen_wizard: !c.has_account(),
            nav: "overview",
            last_nav: "",
            cfg,
            engine,
            tray_rx,
            last_tray_state: String::new(),
            allow_close: false,
            quitting: false,
            w_user: c.username.clone(),
            w_pass: c.password.clone(),
            w_show_pass: false,
            w_mode_idx: mode_idx,
            w_suffix_idx: suffix_idx,
            w_keep: c.keep_alive,
            wiz: Arc::new(Mutex::new(WizState::default())),
            a_user: c.username.clone(),
            a_pass: c.password.clone(),
            a_show_pass: false,
            a_mode_idx: mode_idx,
            a_suffix_idx: suffix_idx,
            ping: Arc::new(Mutex::new(PingState::default())),
            diag: Arc::new(Mutex::new(DiagState::default())),
            dark_cache: (false, Instant::now() - Duration::from_secs(30)),
            preview_sent_at: None,
        }
    }

    fn cfg_now(&self) -> AppConfig {
        self.cfg.lock().unwrap_or_else(|e| e.into_inner()).clone()
    }

    fn update_cfg(&self, f: impl FnOnce(&mut AppConfig)) {
        let mut c = self.cfg.lock().unwrap_or_else(|e| e.into_inner());
        f(&mut c);
        c.save();
    }

    fn resolved_dark(&mut self, c: &AppConfig) -> bool {
        match c.theme.as_str() {
            "dark" => true,
            "light" => false,
            _ => {
                let (val, t) = self.dark_cache;
                if t.elapsed().as_secs() < 5 { val } else {
                    let v = system_prefers_dark();
                    self.dark_cache = (v, Instant::now());
                    v
                }
            }
        }
    }

    fn toast(&self, title: &str, body: &str) {
        let key = format!("app-toast-{}-{}", title, chrono::Local::now().timestamp_millis());
        notify::balloon(title, body, &key, 1, true, false);
    }

    fn refresh_account_drafts(&mut self) {
        let c = self.cfg_now();
        self.a_user = c.username.clone();
        self.a_pass = c.password.clone();
        self.a_mode_idx = MODE_VALUES.iter().position(|m| *m == c.net_mode).unwrap_or(0);
        self.a_suffix_idx = OP_SUFFIX.iter().position(|m| *m == c.account_suffix).unwrap_or(0);
    }

    // ---- wizard ------------------------------------------------------------

    fn start_wizard_login(&mut self) {
        {
            let mut g = self.wiz.lock().unwrap_or_else(|e| e.into_inner());
            if g.busy { return; }
            *g = WizState { busy: true, msg: "正在检测网络链路…".into(), sub: "检查网线、WiFi 与网卡状态".into(), ..Default::default() };
        }
        let user = self.w_user.trim().to_string();
        let pass = self.w_pass.clone();
        let mode = MODE_VALUES[self.w_mode_idx].to_string();
        let suffix = OP_SUFFIX[self.w_suffix_idx].to_string();
        let keep = self.w_keep;
        let base = self.cfg_now();
        let wiz = self.wiz.clone();
        std::thread::spawn(move || {
            let set_phase = |msg: &str, sub: &str| {
                let mut g = wiz.lock().unwrap_or_else(|e| e.into_inner());
                g.msg = msg.to_string();
                g.sub = sub.to_string();
            };
            let fail = |msg: String| {
                let mut g = wiz.lock().unwrap_or_else(|e| e.into_inner());
                g.busy = false; g.err = msg; g.msg.clear(); g.sub.clear();
            };
            std::thread::sleep(Duration::from_millis(500));
            let ad = match mode.as_str() {
                "wireless" => netutil::pick_adapter("wireless"),
                "wired" => netutil::pick_adapter("wired"),
                _ => netutil::pick_adapter("auto"),
            };
            let ad = match ad {
                Some(a) => a,
                None => {
                    if mode == "wired" { fail("未检测到有线网卡，请检查网线或改用「自动 / 无线 WiFi」".into()); }
                    else if mode == "wireless" { fail("未检测到无线网卡，请改用有线或「自动」".into()); }
                    else { fail("未检测到可用网卡，请检查网络连接后重试".into()); }
                    return;
                }
            };
            if ad.ipv4.is_empty() {
                if mode == "wired" { fail("网线未连接或尚未获取到 IP，请插好网线稍候重试".into()); }
                else if mode == "wireless" { fail(format!("WiFi 未连接（{}），请先手动连接后重试", base.ssid)); }
                else { fail("未检测到可用网络（网线 / WiFi 均未就绪），请检查后重试".into()); }
                return;
            }
            let wireless = ad.wireless;
            if mode == "wired" && wireless { fail("未检测到已连接的网线，请插入网线或改用其他接入方式".into()); return; }
            let wired = !wireless;
            if wireless {
                set_phase("正在认证无线门户 10.168.6.10…", &format!("账号将拼接运营商后缀：{}", operator_label(&suffix)));
            } else {
                set_phase("正在认证有线门户 10.30.1.19…", "有线认证直接使用学号，无需运营商");
            }
            let mut trial = base.clone();
            trial.username = user;
            trial.password = pass;
            trial.account_suffix = suffix;
            trial.net_mode = mode;
            trial.keep_alive = keep;
            let site = portal::site_for(&trial, wired);
            let mac = netutil::get_mac(&ad.name);
            let r = portal::login(&trial, &site, &ad.ipv4, &mac, wired);
            if !r.ok {
                if r.msg.contains("本时段禁止上网") {
                    let mut g = wiz.lock().unwrap_or_else(|e| e.into_inner());
                    g.done = Some((wireless, true));
                    return;
                }
                fail(format!("认证失败：{}", if r.msg.is_empty() { "请检查学号、密码与接入方式".to_string() } else { r.msg }));
                return;
            }
            set_phase("认证已提交，正在验证能否真正上网…", "稍等几秒，确认门户已放行外网访问");
            std::thread::sleep(Duration::from_millis(3000));
            let mut online = portal::has_internet(&trial);
            if !online {
                std::thread::sleep(Duration::from_millis(2500));
                online = portal::has_internet(&trial);
            }
            if !online {
                fail(if wireless { "门户提示认证成功，但网络仍无法访问：请检查运营商是否选对".into() } else { "门户提示认证成功，但网络仍无法访问，请稍后重试".into() });
                return;
            }
            let mut g = wiz.lock().unwrap_or_else(|e| e.into_inner());
            g.done = Some((wireless, false));
        });
    }

    fn finish_wizard(&mut self, wireless: bool, night: bool) {
        let user = self.w_user.trim().to_string();
        let pass = self.w_pass.clone();
        let mode = MODE_VALUES[self.w_mode_idx].to_string();
        let suffix = OP_SUFFIX[self.w_suffix_idx].to_string();
        let keep = self.w_keep;
        self.update_cfg(|c| {
            c.username = user;
            c.password = pass;
            c.account_suffix = suffix;
            c.net_mode = mode;
            c.keep_alive = keep;
        });
        let c = self.cfg_now();
        if c.auto_start { autostart::register(c.keep_alive); } else { autostart::unregister(); }
        if c.keep_alive {
            self.engine.start();
            self.engine.request_login();
        } else {
            self.engine.stop();
        }
        self.refresh_account_drafts();
        self.screen_wizard = false;
        self.nav = "overview";
        log(&format!("wizard login ok; link={} mode={}", if wireless { "wifi" } else { "wired" }, c.net_mode));
        if night {
            self.toast("校园网当前时段禁止上网", "设置已保存，守护进程会在允许上网后自动认证");
        } else {
            self.toast("校园网已登录", if wireless { "WiFi 认证成功，网络已连接" } else { "有线认证成功，网络已连接" });
        }
    }

    // ---- ping --------------------------------------------------------------

    fn start_ping(&mut self) {
        {
            let mut g = self.ping.lock().unwrap_or_else(|e| e.into_inner());
            if g.busy { return; }
            *g = PingState { busy: true, phase: "正在测试网关…".into(), ..Default::default() };
        }
        let cfg = self.cfg_now();
        let st = status::peek();
        let ping = self.ping.clone();
        std::thread::spawn(move || {
            let wired = if st.link == "wired" { true } else if st.link == "wifi" { false } else { cfg.net_mode != "wireless" };
            let adapter = netutil::pick_adapter(if wired { "wired" } else { "wireless" });
            let gw = adapter.as_ref().map(|a| if a.gateway.is_empty() { netutil::get_gateway(&a.name) } else { a.gateway.clone() }).unwrap_or_default();
            let gw_ms = if gw.is_empty() { -1 } else { diag::ping_ms(&gw, 1500) };
            {
                let mut g = ping.lock().unwrap_or_else(|e| e.into_inner());
                g.gw = if gw.is_empty() { "未获取到网关".into() } else if gw_ms >= 0 { format!("{} ms", gw_ms) } else { "超时".into() };
                g.tone_gw = if gw_ms >= 0 { 1 } else { 2 };
                g.phase = "正在测试认证门户…".into();
            }
            let site = portal::site_for(&cfg, wired);
            let host = url::Url::parse(&site.portal).ok().and_then(|u| u.host_str().map(|s| s.to_string())).unwrap_or_default();
            let mut p_ms = diag::ping_ms(&host, 1500);
            if p_ms < 0 {
                let t0 = Instant::now();
                let pb = portal::probe(&site.portal, 3000);
                if !pb.final_host.is_empty() || pb.code > 0 { p_ms = t0.elapsed().as_millis() as i32; }
            }
            {
                let mut g = ping.lock().unwrap_or_else(|e| e.into_inner());
                g.portal = if p_ms >= 0 { format!("{} ms", p_ms) } else { "不可达".into() };
                g.tone_portal = if p_ms >= 0 { 1 } else { 2 };
                g.phase = "正在测试外网连通性…".into();
            }
            let t0 = Instant::now();
            let p = portal::probe("http://www.msftconnecttest.com/connecttest.txt", 4000);
            let mut ok = p.ok && !p.portal_hijack;
            let mut ms = t0.elapsed().as_millis() as i32;
            if !ok {
                let t1 = Instant::now();
                let p2 = portal::probe("http://www.baidu.com", 4000);
                if p2.ok && !p2.portal_hijack { ok = true; ms = t1.elapsed().as_millis() as i32; }
            }
            let mut g = ping.lock().unwrap_or_else(|e| e.into_inner());
            g.web = if ok { format!("{} ms", ms) } else { "不可达".into() };
            g.tone_web = if ok { 1 } else { 2 };
            g.phase.clear();
            g.busy = false;
        });
    }

    // ---- diagnostics -------------------------------------------------------

    fn start_diag(&mut self) {
        let st = status::peek();
        let cfg = self.cfg_now();
        let wired = if st.link == "wired" { true } else if st.link == "wifi" { false } else { cfg.net_mode != "wireless" };
        let alias = netutil::get_active_alias(wired);
        diag::start(cfg, wired, alias, self.diag.clone());
    }

    // ---- tray / quit -------------------------------------------------------

    fn open_log() {
        let path = config::log_path();
        if !path.exists() { let _ = std::fs::write(&path, b""); }
        let _ = std::process::Command::new("notepad.exe").arg(path.to_string_lossy().to_string()).spawn();
    }

    fn quit_app(&mut self, ctx: &egui::Context) {
        if self.quitting { return; }
        self.quitting = true;
        self.allow_close = true;
        log("user quit: stopping daemon, removing watchdog, exiting");
        autostart::remove_watchdog_task();
        self.engine.stop();
        notify::quit();
        ctx.send_viewport_cmd(egui::ViewportCommand::Close);
    }

    fn handle_tray(&mut self, ctx: &egui::Context) {
        while let Ok(ev) = self.tray_rx.try_recv() {
            match ev {
                UiEvent::Show => {
                    ctx.send_viewport_cmd(egui::ViewportCommand::Visible(true));
                    ctx.send_viewport_cmd(egui::ViewportCommand::Minimized(false));
                    ctx.send_viewport_cmd(egui::ViewportCommand::Focus);
                }
                UiEvent::ReLogin => {
                    if self.cfg_now().has_account() {
                        self.engine.request_login();
                        self.toast("已请求立即重新登录", "守护进程将马上重新检测网络");
                    }
                }
                UiEvent::OpenLog => App::open_log(),
                UiEvent::Quit => self.quit_app(ctx),
            }
        }
    }

    // ---- sidebar -----------------------------------------------------------

    fn sidebar(&mut self, ui: &mut egui::Ui, p: &Palette, st: &AppStatus) {
        let c = self.cfg_now();
        ui.add_space(18.0);
        ui.horizontal(|ui| {
            ui.add_space(4.0);
            let (rect, _) = ui.allocate_exact_size(Vec2::new(36.0, 36.0), Sense::hover());
            ui.painter().circle_filled(rect.center(), 18.0, p.accent);
            ui.painter().text(rect.center(), Align2::CENTER_CENTER, "豫", FontId::proportional(18.0), Color32::WHITE);
            ui.add_space(6.0);
            ui.vertical(|ui| {
                ui.add_space(1.0);
                ui.label(RichText::new("豫见校园网").size(15.0).strong().color(p.text));
                ui.label(RichText::new("Zzuli Auto Login").size(10.0).color(p.muted));
            });
        });
        ui.add_space(20.0);

        let items: [(&'static str, &'static str, &'static str); 5] = [
            ("overview", "概览", "🏠"),
            ("account", "账号与网络", "👤"),
            ("notify", "通知", "🔔"),
            ("diag", "网络诊断", "📶"),
            ("advanced", "高级设置", "⚙"),
        ];
        ui.spacing_mut().item_spacing.y = 4.0;
        for (key, label, icon) in items {
            let selected = self.nav == key;
            let (rect, resp) = ui.allocate_exact_size(Vec2::new(ui.available_width() - 20.0, 40.0), Sense::click());
            let resp = resp.on_hover_cursor(egui::CursorIcon::PointingHand);
            if resp.clicked() { self.nav = key; }
            let painter = ui.painter();
            if selected {
                painter.rect_filled(rect, Rounding::same(10.0), p.accent_soft);
                let bar = egui::Rect::from_min_size(egui::pos2(rect.left() + 2.0, rect.top() + 10.0), Vec2::new(3.0, 20.0));
                painter.rect_filled(bar, Rounding::same(2.0), p.accent);
            } else if resp.hovered() {
                painter.rect_filled(rect, Rounding::same(10.0), p.hover);
            }
            let fg = if selected { p.accent } else { p.text2 };
            painter.text(egui::pos2(rect.left() + 18.0, rect.center().y), Align2::LEFT_CENTER, icon, FontId::proportional(14.0), fg);
            painter.text(egui::pos2(rect.left() + 42.0, rect.center().y), Align2::LEFT_CENTER, label, FontId::proportional(13.5), fg);
        }

        // bottom status mini card
        ui.with_layout(Layout::bottom_up(Align::Min), |ui| {
            ui.add_space(14.0);
            ui.horizontal(|ui| { ui.add_space(6.0); ui.label(RichText::new("v3.0 · Rust 版").size(10.5).color(p.muted)); });
            ui.add_space(8.0);
            card(ui, p, |ui| {
                ui.set_min_width(ui.available_width());
                ui.horizontal(|ui| {
                    dot(ui, state_color(p, &st.state), 9.0);
                    ui.label(RichText::new(state_text(&st.state)).size(12.5).strong().color(state_color(p, &st.state)));
                });
                ui.add_space(4.0);
                let op = if st.link == "wired" { "有线认证 · 无需运营商".to_string() } else if c.account_suffix.is_empty() { "".into() } else { operator_label(&c.account_suffix).to_string() };
                ui.label(RichText::new(format!("{} · {}", mask_user(&c.username), op)).size(11.0).color(p.muted));
            });
        });
    }

    // ---- pages -------------------------------------------------------------

    fn page_overview(&mut self, ui: &mut egui::Ui, p: &Palette, st: &AppStatus) {
        let c = self.cfg_now();
        let mut relogin = false;
        page_header(ui, p, "概览", "当前网络状态与快捷操作", |ui| {
            if button(ui, p, "立即重新登录", BtnKind::Primary, self.engine.is_running()).clicked() { relogin = true; }
        });
        if relogin {
            self.engine.request_login();
            self.toast("已请求立即重新登录", "守护进程将马上重新检测网络");
        }

        let sc = state_color(p, &st.state);
        let soft = match st.state.as_str() { "online" => p.ok_soft, "busy" => p.warn_soft, "offline" => p.err_soft, _ => p.card2 };
        egui::Frame::none().fill(soft).stroke(Stroke::new(1.0, sc.linear_multiply(0.35))).rounding(Rounding::same(16.0)).inner_margin(Margin::same(20.0)).show(ui, |ui| {
            ui.set_width(ui.available_width());
            ui.horizontal(|ui| {
                let (rect, _) = ui.allocate_exact_size(Vec2::new(54.0, 54.0), Sense::hover());
                ui.painter().circle_filled(rect.center(), 27.0, sc);
                draw_state_glyph(ui.painter(), rect.center(), &st.state);
                ui.add_space(8.0);
                ui.vertical(|ui| {
                    ui.label(RichText::new(state_text(&st.state)).size(19.0).strong().color(p.text));
                    ui.add_space(2.0);
                    let detail = if st.detail.is_empty() { "等待守护进程上报状态".to_string() } else { st.detail.clone() };
                    ui.label(RichText::new(detail).size(13.0).color(p.text2));
                    ui.add_space(4.0);
                    ui.label(RichText::new(format!("最近检测：{} · 在线巡检每 {} 秒", if st.updated_at.is_empty() { "—".to_string() } else { st.updated_at.clone() }, c.check_interval_sec)).size(11.5).color(p.muted));
                });
                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                    if !st.ip.is_empty() { chip(ui, p, "本机 IP", &st.ip); }
                    let link_txt = if st.link == "wired" { "有线".to_string() } else if st.link == "wifi" { "WiFi".to_string() } else { "未接入".to_string() };
                    chip(ui, p, "接入方式", &link_txt);
                });
            });
        });
        ui.add_space(12.0);

        // link cards
        let list = netutil::list_adapters();
        let wired_ad = netutil::wired_up(&list);
        let wifi_ad = netutil::wifi_up(&list);
        ui.columns(2, |cols| {
            for (i, (title, icon, ad)) in [("有线网络", "🔌", &wired_ad), ("无线 WiFi", "📶", &wifi_ad)].iter().enumerate() {
                let ui = &mut cols[i];
                card(ui, p, |ui| {
                    ui.set_min_height(64.0);
                    ui.horizontal(|ui| {
                        let up = ad.is_some();
                        dot(ui, if up { p.ok } else { p.muted }, 9.0);
                        ui.label(RichText::new(format!("{} {}", icon, title)).size(13.5).strong().color(p.text));
                        let active = (i == 0 && st.link == "wired") || (i == 1 && st.link == "wifi");
                        if active {
                            egui::Frame::none().fill(p.accent_soft).rounding(Rounding::same(6.0)).inner_margin(Margin::symmetric(7.0, 2.0)).show(ui, |ui| {
                                ui.label(RichText::new("当前使用").size(10.5).strong().color(p.accent));
                            });
                        }
                        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                            let txt = match ad {
                                Some(a) => a.ipv4.clone(),
                                None => "未连接".to_string(),
                            };
                            ui.label(RichText::new(txt).size(12.0).color(if ad.is_some() { p.text2 } else { p.muted }));
                        });
                    });
                    ui.add_space(4.0);
                    let sub = match ad {
                        Some(a) => format!("{} · {}", a.name, a.description),
                        None => if i == 0 { "未检测到已连接的有线网卡".to_string() } else { format!("未连接到 {}", c.ssid) },
                    };
                    ui.label(RichText::new(sub).size(11.5).color(p.muted));
                });
            }
        });
        ui.add_space(12.0);

        // 4 stats
        let pg = self.ping.lock().unwrap_or_else(|e| e.into_inner());
        let ping_busy = pg.busy;
        let ping_rows: Vec<(String, String, u8)> = vec![
            ("网关".to_string(), if pg.gw.is_empty() { "—".into() } else { pg.gw.clone() }, pg.tone_gw),
            ("门户".to_string(), if pg.portal.is_empty() { "—".into() } else { pg.portal.clone() }, pg.tone_portal),
            ("外网".to_string(), if pg.web.is_empty() { "—".into() } else { pg.web.clone() }, pg.tone_web),
        ];
        let ping_phase = pg.phase.clone();
        drop(pg);
        let mut start_ping = false;
        ui.columns(4, |cols| {
            // account
            card(&mut cols[0], p, |ui| {
                ui.set_min_height(86.0);
                ui.label(RichText::new("当前账号").size(11.5).color(p.muted));
                ui.add_space(2.0);
                ui.label(RichText::new(mask_user(&c.username)).size(16.0).strong().color(p.text));
                ui.label(RichText::new(if st.link == "wired" { "有线认证 · 无运营商".to_string() } else { operator_label(&c.account_suffix).to_string() }).size(11.0).color(p.muted));
            });
            // mode
            card(&mut cols[1], p, |ui| {
                ui.set_min_height(86.0);
                ui.label(RichText::new("接入方式").size(11.5).color(p.muted));
                ui.add_space(2.0);
                ui.label(RichText::new(mode_label(&c.net_mode)).size(15.0).strong().color(p.text));
                ui.label(RichText::new("自动模式始终优先有线").size(11.0).color(p.muted));
            });
            // ping
            card(&mut cols[2], p, |ui| {
                ui.set_min_height(86.0);
                ui.horizontal(|ui| {
                    ui.label(RichText::new("网络延迟").size(11.5).color(p.muted));
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if ping_busy {
                            ui.add(egui::Spinner::new().size(11.0).color(p.accent));
                        } else if button(ui, p, "开始测试", BtnKind::Soft, true).clicked() {
                            start_ping = true;
                        }
                    });
                });
                ui.add_space(2.0);
                if ping_busy {
                    let dots = ".".repeat(((ui.input(|i| i.time) * 3.0) as usize) % 4);
                    ui.label(RichText::new(format!("{}{}", if ping_phase.is_empty() { "测试中" } else { &ping_phase }, dots)).size(12.0).color(p.accent));
                } else {
                    ui.horizontal(|ui| {
                        for (name, val, tone) in &ping_rows {
                            let col = match tone { 1 => p.ok, 2 => p.warn, _ => p.muted };
                            ui.vertical(|ui| {
                                ui.spacing_mut().item_spacing.y = 0.0;
                                ui.label(RichText::new(name).size(9.5).color(p.muted));
                                ui.label(RichText::new(val).size(11.5).strong().color(col));
                            });
                        }
                    });
                }
            });
            // keepalive
            card(&mut cols[3], p, |ui| {
                ui.set_min_height(86.0);
                ui.label(RichText::new("始终连接").size(11.5).color(p.muted));
                ui.add_space(2.0);
                let on = c.keep_alive;
                ui.label(RichText::new(if on { "已开启" } else { "已关闭" }).size(16.0).strong().color(if on { p.ok } else { p.muted }));
                ui.label(RichText::new(if on { "守护进程运行中" } else { "退出即停止所有服务" }).size(11.0).color(p.muted));
            });
        });
        if start_ping { self.start_ping(); }
        ui.add_space(12.0);

        // account card
        card(ui, p, |ui| {
            ui.horizontal(|ui| {
                ui.label(RichText::new("账号与认证信息").size(14.5).strong().color(p.text));
                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                    if button(ui, p, "编辑", BtnKind::Ghost, true).clicked() { self.nav = "account"; }
                });
            });
            ui.add_space(8.0);
            ui.columns(4, |cols| {
                let cells = [
                    ("学号 / 工号", mask_user(&c.username)),
                    ("密码", "••••••••".to_string()),
                    ("运营商", if c.net_mode == "wired" { "有线无需选择".to_string() } else { operator_label(&c.account_suffix).to_string() }),
                    ("认证门户", if st.link == "wired" { "10.30.1.19".to_string() } else if st.link == "wifi" { "10.168.6.10".to_string() } else { "—".to_string() }),
                ];
                for (i, (k, v)) in cells.iter().enumerate() {
                    let ui = &mut cols[i];
                    ui.label(RichText::new(*k).size(11.0).color(p.muted));
                    ui.label(RichText::new(v.clone()).size(13.0).strong().color(p.text));
                }
            });
            ui.add_space(10.0);
            divider(ui, p);
            let up = if c.net_mode == "wired" { "仅使用有线（网线）认证".to_string() }
                else if c.net_mode == "wireless" { format!("仅使用 WiFi（{}）认证；登录时拼接运营商后缀", c.ssid) }
                else { format!("自动：优先有线认证；拔掉网线后自动切换到 WiFi（{}）", c.ssid) };
            ui.label(RichText::new(format!("当前模式：{} · {}", mode_label(&c.net_mode), up)).size(12.0).color(p.text2));
        });
    }

    fn page_account(&mut self, ui: &mut egui::Ui, p: &Palette) {
        let c = self.cfg_now();
        page_header(ui, p, "账号与网络", "校园网账号、接入方式与后台守护", |_ui| {});
        card(ui, p, |ui| {
            ui.label(RichText::new("校园网账号").size(14.5).strong().color(p.text));
            ui.add_space(10.0);
            ui.columns(2, |cols| {
                let ui0 = &mut cols[0];
                field_label(ui0, p, "学号 / 工号");
                styled_input(ui0, p, &mut self.a_user, "请输入学号或工号", false);
                ui0.add_space(10.0);
                field_label(ui0, p, "密码");
                styled_input(ui0, p, &mut self.a_pass, "请输入校园网密码", !self.a_show_pass);
                ui0.add_space(6.0);
                toggle_row(ui0, p, "显示密码", "", &mut self.a_show_pass, true);

                let ui1 = &mut cols[1];
                field_label(ui1, p, "接入方式");
                let w = ui1.available_width().min(260.0);
                combo(ui1, p, "a_mode", &MODE_LABELS, &mut self.a_mode_idx, w);
                ui1.add_space(10.0);
                let wired_only = MODE_VALUES[self.a_mode_idx] == "wired";
                if !wired_only {
                    field_label(ui1, p, "运营商（无线认证需要）");
                    combo(ui1, p, "a_op", &OP_LABELS, &mut self.a_suffix_idx, w);
                } else {
                    note_bar(ui1, p, "有线认证直接使用学号，不需要选择运营商。", 0);
                }
            });
            ui.add_space(12.0);
            note_bar(ui, p, "自动模式优先使用有线（更稳定）；有线断开时会自动切换到 WiFi。切换链路时只认证一条，避免同账号互相挤下线。", 0);
            ui.add_space(12.0);
            ui.horizontal(|ui| {
                let mut save = button(ui, p, "保存并重新认证", BtnKind::Primary, true).clicked();
                let can = !self.a_user.trim().is_empty() && !self.a_pass.is_empty();
                if save && can {
                    let new_user = self.a_user.trim().to_string();
                    let new_pass = self.a_pass.clone();
                    let new_mode = MODE_VALUES[self.a_mode_idx].to_string();
                    let new_suffix = OP_SUFFIX[self.a_suffix_idx].to_string();
                    self.update_cfg(|c| {
                        c.username = new_user;
                        c.password = new_pass;
                        c.net_mode = new_mode;
                        c.account_suffix = new_suffix;
                    });
                    if self.engine.is_running() { self.engine.request_login(); }
                    self.toast("账号设置已保存", "已应用新的账号 / 接入方式设置");
                    save = false; let _ = save;
                } else if save {
                    self.toast("请先填写学号与密码", "学号或密码为空，未保存");
                }
                if button(ui, p, "立即重新登录", BtnKind::Ghost, self.engine.is_running()).clicked() {
                    self.engine.request_login();
                    self.toast("已请求立即重新登录", "守护进程将马上重新检测网络");
                }
            });
        });
        ui.add_space(12.0);

        card(ui, p, |ui| {
            ui.label(RichText::new("运行方式").size(14.5).strong().color(p.text));
            ui.add_space(10.0);
            let mut auto_start = c.auto_start;
            let mut keep = c.keep_alive;
            if toggle_row(ui, p, "开机自动启动", "登录 Windows 后自动运行（写入当前用户启动项）", &mut auto_start, true) {
                self.update_cfg(|c| c.auto_start = auto_start);
                if auto_start { autostart::register(keep); } else { autostart::unregister(); }
                self.toast(if auto_start { "已开启开机自启" } else { "已关闭开机自启" }, "");
            }
            divider(ui, p);
            if toggle_row(ui, p, "始终保持网络连接", "开启：守护进程持续检测并自动重连；关闭：立即停止守护，退出软件时所有服务一并退出", &mut keep, true) {
                self.update_cfg(|c| c.keep_alive = keep);
                if auto_start { autostart::register(keep); }
                if keep {
                    self.engine.start();
                    self.engine.request_login();
                    self.toast("始终保持网络连接：已开启", "守护进程已启动，将继续自动保持网络连接");
                } else {
                    self.engine.stop();
                    self.toast("始终保持网络连接：已关闭", "守护进程已停止；重新打开软件或再次开启开关后才会运行");
                }
            }
            ui.add_space(8.0);
            let wd = if c.auto_start && c.keep_alive { if autostart::task_exists() { "环境看门狗：已注册（每 3 分钟检查一次）" } else { "环境看门狗：未注册" } } else { "环境看门狗：未启用" };
            subtitle(ui, p, wd);
        });
    }

    fn page_notify(&mut self, ui: &mut egui::Ui, p: &Palette) {
        let c = self.cfg_now();
        page_header(ui, p, "通知", "状态变化时通过右下角系统通知提醒，相同状态不会重复打扰", |_ui| {});
        card(ui, p, |ui| {
            let mut enabled = c.notify_enabled;
            if toggle_row(ui, p, "开启桌面通知", "关闭后除预览外不再弹出任何系统通知", &mut enabled, true) {
                self.update_cfg(|c| c.notify_enabled = enabled);
            }
            ui.add_space(8.0);
            divider(ui, p);
            let mut kinds: Vec<(&str, &str, &str, bool)> = vec![
                ("notify_online", "上线通知", "恢复联网或登录成功后提醒", c.notify_online),
                ("notify_offline", "掉线通知", "检测到掉线 / 被挤下线时提醒", c.notify_offline),
                ("notify_fail", "认证失败通知", "多次认证失败或账号在其他终端在线", c.notify_fail),
                ("notify_night", "夜间断网通知", "门户提示当前时段禁止上网", c.notify_night),
                ("notify_wifi", "WiFi 连接通知", "成功连接目标 WiFi 时提醒", c.notify_wifi),
                ("notify_sound", "提示音", "弹出通知时播放系统提示音", c.notify_sound),
            ];
            let mut changed: Vec<(&str, bool)> = Vec::new();
            for (key, title, desc, val) in kinds.iter_mut() {
                let mut v = *val;
                let is_sound = *key == "notify_sound";
                let en = enabled || is_sound;
                if toggle_row(ui, p, title, desc, &mut v, en) { changed.push((key, v)); }
                ui.add_space(2.0);
            }
            for (key, v) in changed {
                self.update_cfg(|c| match key {
                    "notify_online" => c.notify_online = v,
                    "notify_offline" => c.notify_offline = v,
                    "notify_fail" => c.notify_fail = v,
                    "notify_night" => c.notify_night = v,
                    "notify_wifi" => c.notify_wifi = v,
                    "notify_sound" => c.notify_sound = v,
                    _ => {}
                });
            }
            divider(ui, p);
            ui.horizontal(|ui| {
                ui.vertical(|ui| {
                    ui.label(RichText::new("通知冷却时间（秒）").size(13.5).strong().color(p.text));
                    subtitle(ui, p, "同类通知在冷却时间内只提醒一次（0–86400）");
                });
                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                    let mut buf = c.notify_cooldown_sec.to_string();
                    ui.allocate_ui_with_layout(Vec2::new(96.0, 0.0), Layout::top_down(Align::Min), |ui| {
                        if styled_input(ui, p, &mut buf, "", false) {
                            if let Ok(v) = buf.trim().parse::<i32>() { let v = v.clamp(0, 86400); self.update_cfg(|c| c.notify_cooldown_sec = v); }
                        }
                    });
                });
            });
        });
        ui.add_space(12.0);
        card(ui, p, |ui| {
            ui.label(RichText::new("通知预览").size(14.5).strong().color(p.text));
            ui.add_space(4.0);
            subtitle(ui, p, "右下角横幅只展示标题与内容，点击通知可打开主界面。");
            ui.add_space(10.0);
            egui::Frame::none().fill(p.card2).stroke(Stroke::new(1.0, p.line)).rounding(Rounding::same(10.0)).inner_margin(Margin::same(12.0)).show(ui, |ui| {
                ui.set_width(ui.available_width());
                ui.horizontal(|ui| {
                    let (rect, _) = ui.allocate_exact_size(Vec2::new(32.0, 32.0), Sense::hover());
                    ui.painter().circle_filled(rect.center(), 16.0, p.accent);
                    ui.painter().text(rect.center(), Align2::CENTER_CENTER, "豫", FontId::proportional(15.0), Color32::WHITE);
                    ui.add_space(4.0);
                    ui.vertical(|ui| {
                        ui.label(RichText::new("校园网通知").size(13.0).strong().color(p.text));
                        ui.label(RichText::new("这是一条预览通知：右下角横幅应正常弹出").size(12.0).color(p.text2));
                    });
                });
            });
            ui.add_space(10.0);
            ui.horizontal(|ui| {
                if button(ui, p, "发送预览通知", BtnKind::Primary, true).clicked() {
                    let key = format!("preview-{}", chrono::Local::now().timestamp_millis());
                    notify::balloon("校园网通知", "这是一条预览通知：右下角横幅应正常弹出", &key, 1, true, c.notify_sound);
                    self.preview_sent_at = Some(Instant::now());
                }
                if let Some(t) = self.preview_sent_at {
                    if t.elapsed().as_secs() < 5 {
                        subtitle(ui, p, "已发送预览通知，请查看屏幕右下角");
                    }
                }
            });
            if !c.notify_enabled {
                ui.add_space(6.0);
                note_bar(ui, p, "桌面通知总开关当前处于关闭状态；预览通知仍会强制发送一次。", 2);
            }
        });
    }

    fn page_diag(&mut self, ui: &mut egui::Ui, p: &Palette, st: &AppStatus) {
        let ds = self.diag.lock().unwrap_or_else(|e| e.into_inner()).clone();
        let now = ui.input(|i| i.time);
        page_header(ui, p, "网络诊断", "逐项实测：网关 / 门户 / 会话 / DNS / 外网连通 / 丢包抖动 / 上下行测速", |ui| {
            if button(ui, p, if ds.running { "测试中…" } else { "开始测试" }, BtnKind::Primary, !ds.running).clicked() {
                self.start_diag();
            }
        });
        card(ui, p, |ui| {
            let link_txt = if st.link == "wired" { "有线" } else if st.link == "wifi" { "WiFi" } else { "—" };
            let verdict = if ds.rows.is_empty() { "未测试".to_string() } else if ds.running { format!("测试中 {}%", ds.pct) } else { ds.summary.clone() };
            let cells = [
                ("当前链路", link_txt.to_string()),
                ("本机 IP", if st.ip.is_empty() { "—".into() } else { st.ip.clone() }),
                ("认证门户", if st.link == "wired" { "10.30.1.19".into() } else if st.link == "wifi" { "10.168.6.10".into() } else { "—".into() }),
                ("测试结论", verdict),
            ];
            ui.columns(4, |cols| {
                for (i, (k, v)) in cells.iter().enumerate() {
                    cols[i].label(RichText::new(*k).size(11.0).color(p.muted));
                    cols[i].label(RichText::new(v).size(14.0).strong().color(p.text));
                }
            });
            ui.add_space(10.0);
            divider(ui, p);
            if ds.rows.is_empty() {
                ui.label(RichText::new("点击右上角「开始测试」，将对当前网络做一次完整体检（约 10–20 秒）。").size(12.5).color(p.muted));
                return;
            }
            for (i, r) in ds.rows.iter().enumerate() {
                ui.horizontal(|ui| {
                    let (dot_col, state_col) = match r.state {
                        0 => (p.line_strong, p.muted),
                        1 => (p.accent, p.accent),
                        _ => {
                            let bad = r.result.contains("不可") || r.result.contains("超时") || r.result.contains("失败") || r.result.contains("未认证");
                            if r.info { (p.muted, p.muted) } else if bad { (p.warn, p.warn) } else { (p.ok, p.ok) }
                        }
                    };
                    ui.vertical(|ui| {
                        ui.add_space(8.0);
                        dot(ui, dot_col, 8.0);
                    });
                    ui.add_space(4.0);
                    ui.vertical(|ui| {
                        ui.label(RichText::new(&r.name).size(13.5).strong().color(p.text));
                        ui.label(RichText::new(&r.desc).size(11.5).color(p.muted));
                    });
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if r.state == 2 {
                            ui.label(RichText::new(&r.result).size(13.0).strong().color(state_col));
                        } else if r.state == 1 {
                            ui.add(egui::Spinner::new().size(14.0).color(p.accent));
                            let dots = ".".repeat(((now * 4.0) as usize) % 4);
                            ui.label(RichText::new(format!("测试中{}", dots)).size(13.0).strong().color(state_col));
                        } else {
                            ui.label(RichText::new("等待").size(12.5).color(p.muted));
                        }
                    });
                });
                ui.add_space(6.0);
                if i + 1 < ds.rows.len() { divider(ui, p); }
            }
            ui.add_space(10.0);
            // progress bar with moving highlight
            let (rect, _) = ui.allocate_exact_size(Vec2::new(ui.available_width(), 8.0), Sense::hover());
            let painter = ui.painter();
            painter.rect_filled(rect, Rounding::same(4.0), p.card2);
            let full = rect.width();
            if ds.running {
                if ds.pct > 0 {
                    let fw = full * (ds.pct.clamp(0, 100) as f32) / 100.0;
                    if fw > 4.0 {
                        painter.rect_filled(egui::Rect::from_min_size(rect.min, Vec2::new(fw, rect.height())), Rounding::same(4.0), p.accent.gamma_multiply(0.35));
                    }
                }
                let seg = (full * 0.18).max(70.0);
                let t = ((now * 2.5) % 1.0) as f32;
                let sx = rect.left() + (full - seg) * t;
                painter.rect_filled(egui::Rect::from_min_size(egui::pos2(sx, rect.top()), Vec2::new(seg, rect.height())), Rounding::same(4.0), p.accent);
            } else if ds.pct > 0 {
                let fw = full * (ds.pct.clamp(0, 100) as f32) / 100.0;
                if fw > 4.0 { painter.rect_filled(egui::Rect::from_min_size(rect.min, Vec2::new(fw, rect.height())), Rounding::same(4.0), p.accent); }
            }
            ui.add_space(6.0);
            if ds.running {
                let dots = ".".repeat(((now * 4.0) as usize) % 4);
                ui.label(RichText::new(format!("正在测试 {}%{} 共 8 项，预计 10–20 秒", ds.pct, dots)).size(12.0).color(p.accent));
            } else {
                ui.label(RichText::new(format!("测试结果：{}", ds.summary)).size(12.0).color(p.muted));
            }
        });
    }

    fn page_advanced(&mut self, ui: &mut egui::Ui, p: &Palette) {
        let c = self.cfg_now();
        page_header(ui, p, "高级设置", "外观主题、巡检间隔、重试参数、日志与配置目录，以及退出并停止服务", |_ui| {});
        card(ui, p, |ui| {
            ui.horizontal(|ui| {
                ui.vertical(|ui| {
                    ui.label(RichText::new("外观主题").size(14.0).strong().color(p.text));
                    subtitle(ui, p, "切换浅色 / 深色 / 跟随系统，立即生效并记住");
                });
                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                    let mut idx = match c.theme.as_str() { "light" => 0, "dark" => 1, _ => 2 };
                    if segmented(ui, p, &["浅色", "深色", "跟随系统"], &mut idx) {
                        let theme = ["light", "dark", "system"][idx];
                        self.update_cfg(|c| c.theme = theme.to_string());
                    }
                });
            });
        });
        ui.add_space(12.0);
        card(ui, p, |ui| {
            ui.label(RichText::new("巡检与重试参数").size(14.0).strong().color(p.text));
            ui.add_space(8.0);
            let params: [(&str, &str, i32, i32, i32); 3] = [
                ("在线巡检间隔（秒）", "正常在线时每隔多久检测一次网络（10–3600）", c.check_interval_sec, 10, 3600),
                ("WiFi 重连间隔（秒）", "未连接 WiFi 时尝试连接 / 重试的间隔（5–600）", c.wifi_retry_interval_sec, 5, 600),
                ("每轮认证重试次数", "单轮认证失败后的重试次数（1–10）", c.login_retry, 1, 10),
            ];
            for (i, (name, desc, val, min, max)) in params.iter().enumerate() {
                ui.horizontal(|ui| {
                    ui.vertical(|ui| {
                        ui.label(RichText::new(*name).size(13.5).strong().color(p.text));
                        subtitle(ui, p, desc);
                    });
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        let mut buf = val.to_string();
                        ui.allocate_ui_with_layout(Vec2::new(100.0, 0.0), Layout::top_down(Align::Min), |ui| {
                            if styled_input(ui, p, &mut buf, "", false) {
                                let filtered: String = buf.chars().filter(|ch| ch.is_ascii_digit()).collect();
                                if let Ok(v) = filtered.parse::<i32>() {
                                    let v = v.clamp(*min, *max);
                                    self.update_cfg(|c| match i { 0 => c.check_interval_sec = v, 1 => c.wifi_retry_interval_sec = v, _ => c.login_retry = v });
                                }
                            }
                        });
                    });
                });
                ui.add_space(6.0);
            }
            divider(ui, p);
            ui.horizontal(|ui| {
                if button(ui, p, "查看运行日志", BtnKind::Ghost, true).clicked() { App::open_log(); }
                if button(ui, p, "打开配置目录", BtnKind::Ghost, true).clicked() {
                    let dir = config::app_dir();
                    let _ = std::fs::create_dir_all(&dir);
                    let _ = std::process::Command::new("explorer.exe").arg(dir.to_string_lossy().to_string()).spawn();
                }
                if button(ui, p, "退出并停止所有服务", BtnKind::DangerGhost, true).clicked() {
                    self.quit_app(ui.ctx());
                }
            });
            ui.add_space(8.0);
            subtitle(ui, p, "配置文件与日志位于 %APPDATA%\\ZzuliAutoLogin，不包含任何第三方信息。");
        });
    }

    // ---- wizard view -------------------------------------------------------

    fn paint_gradient(painter: &egui::Painter, rect: egui::Rect, top: Color32, bottom: Color32) {
        let mut mesh = egui::Mesh::default();
        let uv = egui::epaint::WHITE_UV;
        mesh.vertices.push(egui::epaint::Vertex { pos: rect.left_top(), uv, color: top });
        mesh.vertices.push(egui::epaint::Vertex { pos: rect.right_top(), uv, color: top });
        mesh.vertices.push(egui::epaint::Vertex { pos: rect.right_bottom(), uv, color: bottom });
        mesh.vertices.push(egui::epaint::Vertex { pos: rect.left_bottom(), uv, color: bottom });
        mesh.indices.extend_from_slice(&[0, 1, 2, 0, 2, 3]);
        painter.add(egui::Shape::mesh(mesh));
    }

    fn wizard_view(&mut self, ctx: &egui::Context, p: &Palette) {
        let c = self.cfg_now();
        let wiz = self.wiz.lock().unwrap_or_else(|e| e.into_inner());
        let busy = wiz.busy;
        let msg = wiz.msg.clone();
        let sub = wiz.sub.clone();
        let err = wiz.err.clone();
        let done = wiz.done;
        drop(wiz);
        if let Some((wireless, night)) = done {
            {
                let mut g = self.wiz.lock().unwrap_or_else(|e| e.into_inner());
                *g = WizState::default();
            }
            self.finish_wizard(wireless, night);
            return;
        }

        let wired_up = netutil::wired_up(&netutil::list_adapters()).is_some();
        let mode = MODE_VALUES[self.w_mode_idx];
        let (hint, tone): (String, u8) = if mode == "wired" {
            if wired_up { ("已检测到已连接的有线网络，将直接认证 10.30.1.19（无需选择运营商）。".to_string(), 1) }
            else { ("未检测到已连接的网线：请插入网线，或改用「自动 / 无线 WiFi」。".to_string(), 2) }
        } else if mode == "wireless" {
            (format!("用 WiFi「{}」认证 10.168.6.10；未连接时自动连接该 WiFi。", c.ssid), 0)
        } else if wired_up {
            ("自动：检测到网线，将优先走有线认证（10.30.1.19）。".to_string(), 1)
        } else {
            (format!("自动：当前没有可用有线，将使用 WiFi「{}」认证（10.168.6.10）。", c.ssid), 0)
        };

        egui::CentralPanel::default().frame(egui::Frame::none().fill(p.bg)).show(ctx, |ui| {
            let full = ui.available_rect_before_wrap();
            ui.allocate_ui_with_layout(Vec2::new(full.width(), full.height()), Layout::left_to_right(Align::Min), |ui| {
                // ---- brand panel ----
                let left_w = (full.width() * 0.42).clamp(300.0, 460.0);
                ui.allocate_ui_with_layout(Vec2::new(left_w, full.height()), Layout::top_down(Align::Min), |ui| {
                    let (rect, _) = ui.allocate_exact_size(ui.available_size(), Sense::hover());
                    let painter = ui.painter();
                    Self::paint_gradient(painter, rect, hex(0x1E4FD8), hex(0x0F8FB8));
                    // decorative circles
                    painter.circle_filled(egui::pos2(rect.right() - 40.0, rect.top() + 80.0), 130.0, Color32::from_white_alpha(14));
                    painter.circle_filled(egui::pos2(rect.left() + 30.0, rect.bottom() - 60.0), 170.0, Color32::from_white_alpha(12));
                    let x0 = rect.left() + 52.0;
                    let mut y = rect.top() + 96.0;
                    painter.circle_filled(egui::pos2(x0 + 26.0, y), 26.0, Color32::from_white_alpha(235));
                    painter.text(egui::pos2(x0 + 26.0, y), Align2::CENTER_CENTER, "豫", FontId::proportional(26.0), hex(0x1E4FD8));
                    y += 74.0;
                    painter.text(egui::pos2(x0, y), Align2::LEFT_TOP, "豫见校园网", FontId::proportional(34.0), Color32::WHITE);
                    y += 54.0;
                    painter.text(egui::pos2(x0, y), Align2::LEFT_TOP, "郑州轻工业大学 · 校园网自动登录与守护", FontId::proportional(15.0), Color32::from_white_alpha(220));
                    y += 56.0;
                    for line in ["自动识别有线 / 无线，断线自动重连", "夜间断网时段结束后自动恢复认证", "开机自启 · 后台守护 · 状态变化才通知", "有线优先，更稳定；拔掉网线自动切 WiFi"] {
                        painter.circle_filled(egui::pos2(x0 + 5.0, y + 10.0), 3.0, Color32::from_white_alpha(220));
                        painter.text(egui::pos2(x0 + 20.0, y), Align2::LEFT_TOP, line, FontId::proportional(13.5), Color32::from_white_alpha(230));
                        y += 32.0;
                    }
                    painter.text(egui::pos2(x0, rect.bottom() - 42.0), Align2::LEFT_TOP, "Zzuli Auto Login · Rust", FontId::proportional(11.5), Color32::from_white_alpha(160));
                });

                // ---- form panel ----
                ui.allocate_ui_with_layout(Vec2::new((full.width() - left_w).max(360.0), full.height()), Layout::top_down(Align::Center), |ui| {
                    ui.add_space((full.height() * 0.10).max(24.0));
                    ui.allocate_ui_with_layout(Vec2::new(388.0, 0.0), Layout::top_down(Align::Min), |ui| {
                        ui.label(RichText::new("欢迎使用").size(25.0).strong().color(p.text));
                        ui.add_space(6.0);
                        ui.label(RichText::new("首次使用请填写校园网账号，自动识别接入方式并完成认证").size(12.5).color(p.muted));
                        ui.add_space(18.0);

                        card(ui, p, |ui| {
                            field_label(ui, p, "学号 / 工号");
                            styled_input(ui, p, &mut self.w_user, "请输入学号或工号", false);
                            ui.add_space(10.0);
                            field_label(ui, p, "密码");
                            styled_input(ui, p, &mut self.w_pass, "请输入校园网密码", !self.w_show_pass);
                            ui.add_space(2.0);
                            toggle_row(ui, p, "显示密码", "", &mut self.w_show_pass, true);
                            ui.add_space(8.0);
                            field_label(ui, p, "接入方式");
                            let w = ui.available_width();
                            combo(ui, p, "w_mode", &MODE_LABELS, &mut self.w_mode_idx, w);
                            if mode != "wired" {
                                ui.add_space(10.0);
                                field_label(ui, p, "运营商（无线认证需要）");
                                combo(ui, p, "w_op", &OP_LABELS, &mut self.w_suffix_idx, w);
                            } else {
                                ui.add_space(10.0);
                                subtitle(ui, p, "有线认证直接使用学号，无需运营商");
                            }
                            ui.add_space(10.0);
                            note_bar(ui, p, &hint, tone);
                            ui.add_space(10.0);
                            toggle_row(ui, p, "始终保持网络连接", "开启：后台守护并自动重连；关闭：仅完成本次认证，退出软件时停止所有服务", &mut self.w_keep, true);
                        });
                        ui.add_space(12.0);
                        if !err.is_empty() {
                            note_bar(ui, p, &err, 2);
                            ui.add_space(10.0);
                        }
                        if busy {
                            ui.horizontal(|ui| {
                                ui.add(egui::Spinner::new().size(16.0).color(p.accent));
                                ui.label(RichText::new(if msg.is_empty() { "正在处理…" } else { &msg }).size(13.5).strong().color(p.accent));
                            });
                            if !sub.is_empty() { ui.add_space(2.0); subtitle(ui, p, &sub); }
                        } else {
                            let can = !self.w_user.trim().is_empty() && !self.w_pass.is_empty();
                            let resp = ui.add_enabled(can,
                                egui::Button::new(RichText::new("登录并开始守护").size(14.5).strong().color(Color32::WHITE))
                                    .fill(if can { p.accent } else { p.line_strong })
                                    .stroke(Stroke::NONE)
                                    .rounding(Rounding::same(10.0))
                                    .min_size(Vec2::new(ui.available_width(), 42.0)));
                            if resp.clicked() { self.start_wizard_login(); }
                            if !can { ui.add_space(4.0); subtitle(ui, p, "请填写学号与密码后继续"); }
                        }
                        ui.add_space(12.0);
                        ui.label(RichText::new("账号与密码只保存在本机 %APPDATA%\\ZzuliAutoLogin，不会上传到任何第三方。").size(11.0).color(p.muted));
                    });
                });
            });
        });
    }

    // ---- main view ---------------------------------------------------------

    fn main_view(&mut self, ctx: &egui::Context, p: &Palette, st: &AppStatus) {
        egui::SidePanel::left("sidebar").exact_width(212.0).resizable(false).frame(egui::Frame::none().fill(p.sidebar)).show(ctx, |ui| {
            egui::Frame::none().inner_margin(Margin::symmetric(12.0, 0.0)).show(ui, |ui| {
                self.sidebar(ui, p, st);
            });
        });
        egui::CentralPanel::default().frame(egui::Frame::none().fill(p.bg)).show(ctx, |ui| {
            ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
                egui::Frame::none().inner_margin(Margin { left: 24.0, right: 24.0, top: 20.0, bottom: 24.0 }).show(ui, |ui| {
                    ui.set_width(ui.available_width());
                    match self.nav {
                        "overview" => self.page_overview(ui, p, st),
                        "account" => self.page_account(ui, p),
                        "notify" => self.page_notify(ui, p),
                        "diag" => self.page_diag(ui, p, st),
                        _ => self.page_advanced(ui, p),
                    }
                });
            });
        });
    }
}

impl eframe::App for App {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        self.handle_tray(ctx);

        // close behaviour
        if ctx.input(|i| i.viewport().close_requested()) && !self.allow_close {
            let c = self.cfg_now();
            if c.has_account() && c.keep_alive && !self.quitting {
                ctx.send_viewport_cmd(egui::ViewportCommand::CancelClose);
                ctx.send_viewport_cmd(egui::ViewportCommand::Visible(false));
            } else {
                self.quitting = true;
                self.allow_close = true;
                log("app close: stopping daemon, removing watchdog, exiting");
                autostart::remove_watchdog_task();
                self.engine.stop();
                notify::quit();
            }
        }

        let c = self.cfg_now();
        let dark = self.resolved_dark(&c);
        let p = if dark { Palette::dark() } else { Palette::light() };

        // apply egui visuals/style each frame (cheap)
        ctx.set_visuals(if dark { egui::Visuals::dark() } else { egui::Visuals::light() });
        ctx.style_mut(|s| {
            s.spacing.item_spacing = Vec2::new(8.0, 8.0);
            s.spacing.button_padding = Vec2::new(14.0, 7.0);
            s.spacing.window_margin = Margin::same(0.0);
            s.visuals.panel_fill = p.bg;
            s.visuals.override_text_color = Some(p.text);
            s.visuals.widgets.inactive.bg_fill = p.card2;
            s.visuals.widgets.inactive.weak_bg_fill = p.card2;
            s.visuals.widgets.inactive.bg_stroke = Stroke::new(1.0, p.line);
            s.visuals.widgets.hovered.bg_fill = p.hover;
            s.visuals.widgets.hovered.weak_bg_fill = p.hover;
            s.visuals.widgets.hovered.bg_stroke = Stroke::new(1.0, p.accent);
            s.visuals.widgets.active.bg_fill = p.accent_soft;
            s.visuals.widgets.active.bg_stroke = Stroke::new(1.0, p.accent);
            s.visuals.selection.bg_fill = p.accent_soft;
            s.visuals.selection.stroke = Stroke::new(1.0, p.accent);
            s.visuals.extreme_bg_color = p.card2;
            s.visuals.window_fill = p.card;
            s.visuals.window_stroke = Stroke::new(1.0, p.line);
        });

        let st = status::peek();
        if self.last_tray_state != st.state {
            self.last_tray_state = st.state.clone();
            notify::update_icon(&st.state);
        }

        if self.screen_wizard {
            self.wizard_view(ctx, &p);
            let busy = self.wiz.lock().map(|g| g.busy).unwrap_or(false);
            ctx.request_repaint_after(Duration::from_millis(if busy { 100 } else { 350 }));
            return;
        }

        if self.last_nav != self.nav {
            if self.nav == "account" { self.refresh_account_drafts(); }
            self.last_nav = self.nav;
        }

        // Painter shortcuts on ctx for placeholder text? (not needed)
        self.main_view(ctx, &p, &st);

        let diag_running = self.diag.lock().map(|g| g.running).unwrap_or(false);
        let ping_busy = self.ping.lock().map(|g| g.busy).unwrap_or(false);
        let step = if diag_running || ping_busy { 100 } else { 400 };
        ctx.request_repaint_after(Duration::from_millis(step));
    }
}

impl App {
    pub fn setup_fonts(ctx: &egui::Context) {
        let mut fonts = egui::FontDefinitions::default();
        let candidates = ["C:\\Windows\\Fonts\\msyh.ttc", "C:\\Windows\\Fonts\\msyh.ttf", "C:\\Windows\\Fonts\\simhei.ttf"];
        for path in candidates {
            if let Ok(data) = std::fs::read(path) {
                fonts.font_data.insert("zz_ui".to_owned(), egui::FontData::from_owned(data));
                if let Some(fam) = fonts.families.get_mut(&egui::FontFamily::Proportional) { fam.insert(0, "zz_ui".to_owned()); }
                if let Some(fam) = fonts.families.get_mut(&egui::FontFamily::Monospace) { fam.insert(0, "zz_ui".to_owned()); }
                break;
            }
        }
        ctx.set_fonts(fonts);
    }
}