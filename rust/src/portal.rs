use crate::config::AppConfig;
use crate::logger::log;
use serde_json::Value;
use std::io::Read;
use std::sync::OnceLock;
use std::time::Duration;

pub struct ProbeResult {
    pub ok: bool,
    pub code: u16,
    pub final_host: String,
    pub portal_hijack: bool,
    pub body: String,
}

pub struct LoginResult { pub ok: bool, pub msg: String, pub raw: String }
pub struct LogoutResult { pub ok: bool, pub msg: String, pub raw: String }

#[derive(Clone, Default)]
pub struct PortalContext {
    pub ip: String,
    pub mac: String,
    pub vlan: String,
    pub program_index: String,
    pub page_index: String,
    pub login_method: String,
    pub account_prefix: bool,
    pub register_mode: String,
    pub ac_logout: String,
}

#[derive(Clone)]
pub struct PortalSite { pub portal: String, pub api: String }

// --- agents -----------------------------------------------------------------

fn new_agent(cookies: bool, conn_s: u64) -> ureq::Agent {
    let mut b = ureq::AgentBuilder::new()
        .timeout_connect(Duration::from_secs(conn_s))
        .timeout_read(Duration::from_secs(12))
        .timeout_write(Duration::from_secs(12))
        .redirects(5)
        .user_agent("Mozilla/5.0 (ZzuliAutoLogin)");
    if cookies {
        b = b.cookie_store(cookie_store::CookieStore::default());
    }
    b.build()
}

static BARE_AGENT: OnceLock<ureq::Agent> = OnceLock::new();
static PROBE_AGENT: OnceLock<ureq::Agent> = OnceLock::new();

fn bare_agent() -> &'static ureq::Agent { BARE_AGENT.get_or_init(|| new_agent(true, 6)) }
fn probe_agent() -> &'static ureq::Agent { PROBE_AGENT.get_or_init(|| new_agent(false, 5)) }

fn decode_bytes(b: &[u8]) -> String {
    match std::str::from_utf8(b) {
        Ok(s) => s.to_string(),
        Err(_) => { let (cow, _, _) = encoding_rs::GBK.decode(b); cow.to_string() }
    }
}

fn read_body(resp: ureq::Response, limit: usize) -> String {
    let mut buf = Vec::new();
    let mut r = resp.into_reader();
    let mut chunk = [0u8; 8192];
    loop {
        match r.read(&mut chunk) {
            Ok(0) => break,
            Ok(n) => {
                let take = n.min(limit.saturating_sub(buf.len()));
                buf.extend_from_slice(&chunk[..take]);
                if buf.len() >= limit { break; }
            }
            Err(_) => break,
        }
    }
    decode_bytes(&buf)
}

fn call_get(agent: &ureq::Agent, url: &str, timeout_ms: i32, referer: &str) -> Option<ureq::Response> {
    let mut req = agent.get(url).timeout(Duration::from_millis(timeout_ms.max(500) as u64)).set("Accept", "*/*");
    if !referer.is_empty() { req = req.set("Referer", referer); }
    match req.call() {
        Ok(r) => Some(r),
        Err(ureq::Error::Status(_, r)) => Some(r),
        Err(_) => None,
    }
}

fn get_text_bare(url: &str, timeout_ms: i32, referer: &str) -> String {
    match call_get(bare_agent(), url, timeout_ms, referer) {
        Some(r) => read_body(r, 512 * 1024),
        None => String::new(),
    }
}

// --- helpers ----------------------------------------------------------------

fn is_portal_hijack(host: &str, body: &str, code: u16) -> bool {
    if host.contains("10.168.6.10") || host.contains("10.30.1.19") { return true; }
    if body.is_empty() { return false; }
    let low = body.to_lowercase();
    if low.contains("dr.com") || low.contains("drcom") { return true; }
    if low.contains("wlanuserip") { return true; }
    if code == 302 || code == 301 { return true; }
    false
}

pub fn probe(url: &str, timeout_ms: i32) -> ProbeResult {
    let dur = Duration::from_millis(timeout_ms.max(500) as u64);
    let resp = match probe_agent().get(url).timeout(dur).set("Accept", "*/*").call() {
        Ok(r) => r,
        Err(ureq::Error::Status(_, r)) => r,
        Err(_) => return ProbeResult { ok: false, code: 0, final_host: String::new(), portal_hijack: false, body: String::new() },
    };
    let code = resp.status();
    let mut final_host = String::new();
    if let Ok(u) = url::Url::parse(resp.get_url()) {
        if let Some(h) = u.host_str() { final_host = h.to_string(); }
    }
    let body = read_body(resp, 64 * 1024);
    let hijack = is_portal_hijack(&final_host, &body, code);
    ProbeResult { ok: code == 200 && !hijack, code, final_host, portal_hijack: hijack, body }
}

fn is_strict_evidence(url: &str, r: &ProbeResult) -> bool {
    let u = url.to_lowercase();
    let body = &r.body;
    if u.contains("msftconnecttest.com") {
        return body.to_lowercase().contains("microsoft connect test");
    }
    if u.contains("captive.apple.com") {
        return body.to_lowercase().contains("success");
    }
    if u.contains("generate_204") || u.contains("gstatic.com") {
        return r.code == 204 || body.trim().is_empty();
    }
    if u.contains("baidu.com") { return false; }
    true
}

pub fn has_internet(cfg: &AppConfig) -> bool {
    for url in &cfg.probe_urls {
        let r = probe(url, cfg.probe_timeout_ms);
        if r.portal_hijack {
            log(&format!("probe {} -> HTTP {} (portal hijack)", url, r.code));
            return false;
        }
        if r.ok && is_strict_evidence(url, &r) {
            return true;
        }
        log(&format!("probe {} -> HTTP {}", url, r.code));
    }
    false
}

fn parse_json(body: &str) -> Option<Value> {
    if body.is_empty() { return None; }
    let start = body.find('{')?;
    let end = body.rfind('}')?;
    if end <= start { return None; }
    serde_json::from_str::<Value>(&body[start..=end]).ok()
}

fn pick(body: &str, name: &str) -> String {
    // emulate Regex.Match(body, name + \s*=\s*'?"?([^'"\s;]+)
    let mut idx = 0;
    while let Some(pos) = body[idx..].find(name) {
        let mut i = idx + pos + name.len();
        let bytes = body.as_bytes();
        while i < bytes.len() && (bytes[i] as char).is_whitespace() { i += 1; }
        if i >= bytes.len() || bytes[i] != b'=' { idx = i; continue; }
        i += 1;
        while i < bytes.len() && (bytes[i] as char).is_whitespace() { i += 1; }
        if i < bytes.len() && (bytes[i] == b'\'' || bytes[i] == b'"') { i += 1; }
        let start = i;
        while i < bytes.len() {
            let c = bytes[i] as char;
            if c == '\'' || c == '"' || c.is_whitespace() || c == ';' { break; }
            i += 1;
        }
        return body[start..i].trim().to_string();
    }
    String::new()
}

fn str_val(v: &Value, key: &str) -> String {
    match v.get(key) {
        Some(Value::String(s)) => s.clone(),
        Some(Value::Number(n)) => n.to_string(),
        Some(Value::Bool(b)) => if *b { "1".to_string() } else { "0".to_string() },
        Some(Value::Null) | None => String::new(),
        Some(other) => other.to_string(),
    }
}

pub fn site_for(cfg: &AppConfig, wired: bool) -> PortalSite {
    if wired {
        PortalSite {
            portal: if cfg.portal_wired.is_empty() { "http://10.30.1.19".into() } else { cfg.portal_wired.clone() },
            api: if cfg.portal_wired_api.is_empty() { "http://10.30.1.19:801".into() } else { cfg.portal_wired_api.clone() },
        }
    } else {
        PortalSite { portal: cfg.portal.clone(), api: cfg.portal_api.clone() }
    }
}

pub fn portal_status(site: &PortalSite) -> Option<Value> {
    let url = format!("{}/drcom/chkstatus?callback=drstatus&v=12345&lang=zh&jsVersion=4.X", site.portal);
    let body = get_text_bare(&url, 6000, &format!("{}/", site.portal));
    if body.is_empty() {
        log("chkstatus: no response (portal unreachable)");
        return None;
    }
    let st = parse_json(&body);
    if st.is_none() {
        let shown: String = body.chars().take(80).collect();
        log(&format!("chkstatus: unparsable body: {}", shown));
    }
    st
}

pub fn is_session_online(site: &PortalSite) -> bool {
    let st = match portal_status(site) { Some(v) => v, None => return false };
    let rs = str_val(&st, "result");
    if rs.is_empty() {
        log("chkstatus: result field missing");
        return false;
    }
    let online = rs == "1" || rs == "ok";
    log(&format!("chkstatus [{}] result={} -> {}", site.portal, rs, if online { "session online" } else { "not authenticated" }));
    online
}

pub fn enc_by_ip(s: &str, ip: &str) -> String {
    let mut key: u32 = 0;
    for c in ip.encode_utf16() { key ^= c as u32; }
    let mut out = String::new();
    for u in s.encode_utf16() {
        out.push_str(&format!("{:02x}", (u as u32) ^ key));
    }
    out
}

fn q(v: &str) -> String {
    // HttpUtility.UrlEncode-compatible for ASCII/UTF-8 input
    let mut out = String::new();
    for &b in v.as_bytes() {
        match b {
            b'A'..=b'Z' | b'a'..=b'z' | b'0'..=b'9' | b'-' | b'_' | b'.' | b'*' => out.push(b as char),
            b' ' => out.push('+'),
            _ => out.push_str(&format!("%{:02X}", b)),
        }
    }
    out
}

fn build_query(enc: &[(&str, String)], plain: &[(&str, String)], ip: &str) -> String {
    let mut parts: Vec<String> = Vec::new();
    for (k, v) in enc { parts.push(format!("{}={}", q(k), q(&enc_by_ip(v, ip)))); }
    for (k, v) in plain { parts.push(format!("{}={}", q(k), q(v))); }
    parts.join("&")
}

pub fn load_context(cfg: &AppConfig, site: &PortalSite, local_ip: &str, local_mac: &str, _wired: bool) -> PortalContext {
    let mut ctx = PortalContext { ip: local_ip.to_string(), mac: local_mac.to_string(), vlan: "0".into(), login_method: "20".into(), register_mode: "1".into(), ac_logout: "0".into(), ..Default::default() };
    let home = get_text_bare(&format!("{}/", site.portal), 6000, &format!("{}/", site.portal));
    if !home.is_empty() {
        let vlan = pick(&home, "vlanid");
        if !vlan.is_empty() { ctx.vlan = vlan; }
        let ip = pick(&home, "v46ip");
        if !ip.is_empty() { ctx.ip = ip; }
    }
    log(&format!("warmup home: vlan={} ip={}", ctx.vlan, ctx.ip));

    let enc: Vec<(&str, String)> = vec![
        ("wlan_vlan_id", ctx.vlan.clone()),
        ("wlan_user_ip", ctx.ip.clone()),
        ("wlan_user_ipv6", String::new()),
        ("wlan_user_ssid", cfg.ssid.clone()),
        ("wlan_user_areaid", String::new()),
        ("wlan_ac_ip", String::new()),
        ("wlan_ac_name", String::new()),
        ("wlan_ap_mac", String::new()),
        ("gw_id", "000000000000".into()),
        ("jsVersion", "4.2.2".into()),
    ];
    let plain: Vec<(&str, String)> = vec![
        ("wlan_user_mac", "000000000000".into()),
        ("callback", "drcfg".into()),
        ("encrypt", "1".into()),
    ];
    let url = format!("{}/eportal/portal/page/loadConfig?{}", site.api, build_query(&enc, &plain, &ctx.ip));
    let j = parse_json(&get_text_bare(&url, 8000, &format!("{}/", site.portal)));
    if let Some(j) = j {
        if let Some(data) = j.get("data") {
            ctx.program_index = str_val(data, "program_index");
            ctx.page_index = str_val(data, "page_index");
            let lm = str_val(data, "login_method");
            if !lm.is_empty() { ctx.login_method = lm; }
            ctx.account_prefix = str_val(data, "account_prefix") == "1";
            let rm = str_val(data, "register_mode");
            if !rm.is_empty() { ctx.register_mode = rm; }
            let al = str_val(data, "ac_logout");
            if !al.is_empty() { ctx.ac_logout = al; }
        }
    } else {
        log("loadConfig no context");
    }
    ctx
}

pub fn login(cfg: &AppConfig, site: &PortalSite, local_ip: &str, local_mac: &str, wired: bool) -> LoginResult {
    if local_ip.is_empty() { return LoginResult { ok: false, msg: "no local IP".into(), raw: String::new() }; }
    get_text_bare(&format!("{}/", site.portal), 6000, &format!("{}/", site.portal));
    let ctx = load_context(cfg, site, local_ip, local_mac, wired);
    log(&format!("portal ctx [{}]: program={} page={} method={} prefix={} ip={} mac={}", site.portal, ctx.program_index, ctx.page_index, ctx.login_method, ctx.account_prefix, ctx.ip, ctx.mac));

    let suffix = if wired { String::new() } else if cfg.account_suffix.is_empty() { "@zzulis".into() } else { cfg.account_suffix.clone() };
    let mut account = format!("{}{}", cfg.username, suffix);
    if ctx.account_prefix { account = format!(",0,{}", account); }
    log(&format!("login account: prefix={} user=***{} ({})", if ctx.account_prefix { ",0," } else { "" }, suffix, if wired { "wired, no operator".to_string() } else { format!("wireless, suffix={}", suffix) }));

    let ip_used = if ctx.ip.is_empty() { local_ip.to_string() } else { ctx.ip.clone() };
    let enc: Vec<(&str, String)> = vec![
        ("user_account", account),
        ("user_password", cfg.password.clone()),
        ("wlan_user_ip", ip_used.clone()),
        ("wlan_user_ipv6", String::new()),
        ("wlan_vlan_id", if ctx.vlan.is_empty() { "0".into() } else { ctx.vlan.clone() }),
        ("wlan_ac_ip", String::new()),
        ("wlan_ac_name", String::new()),
        ("authex_enable", String::new()),
        ("jsVersion", "4.2.2".into()),
        ("captcha", String::new()),
        ("lang", "zh-cn".into()),
        ("program_index", ctx.program_index.clone()),
        ("page_index", ctx.page_index.clone()),
    ];
    let mut plain: Vec<(&str, String)> = Vec::new();
    if wired {
        plain.push(("login_method", "20".into()));
        plain.push(("terminal_type", "20".into()));
        plain.push(("wlan_user_mac", "212121212121212121212121".into()));
    } else {
        let lm = if ctx.login_method.is_empty() { "1".into() } else { ctx.login_method.clone() };
        let mut mac = local_mac.replace(':', "").replace('-', "").to_uppercase();
        if mac.len() != 12 { mac = "000000000000".into(); }
        plain.push(("login_method", lm));
        plain.push(("terminal_type", "1".into()));
        plain.push(("wlan_user_mac", mac));
    }
    plain.push(("callback", "cb".into()));
    plain.push(("encrypt", "1".into()));
    let mac_tail: String = plain.iter().find(|(k, _)| *k == "wlan_user_mac").map(|(_, v)| v[v.len().saturating_sub(6)..].to_string()).unwrap_or_default();
    let lm_log = plain.iter().find(|(k, _)| *k == "login_method").map(|(_, v)| v.clone()).unwrap_or_default();
    log(&format!("login params: method={} terminal_type={} vlan={} macTail={}", lm_log, if wired { "20" } else { "1" }, if ctx.vlan.is_empty() { "0" } else { &ctx.vlan }, mac_tail));

    let url = format!("{}/eportal/portal/login?{}", site.api, build_query(&enc, &plain, &ctx.ip));
    log(&format!("login request: {}/eportal/portal/login", site.api));
    let body = get_text_bare(&url, 10000, &format!("{}/", site.portal));
    let j = parse_json(&body);
    let mut ok = false;
    let mut msg = String::new();
    if let Some(j) = &j {
        let rs = str_val(j, "result");
        ok = rs == "1" || rs == "ok";
        msg = str_val(j, "msg");
    }
    let body_short: String = body.chars().take(120).collect();
    log(&format!("login attempt: {} {}", if body.is_empty() { "request failed" } else { "HTTP ok" }, if !msg.is_empty() { msg.clone() } else { body_short.clone() }));
    let raw: String = body.chars().take(300).collect();
    if ok { return LoginResult { ok: true, msg: String::new(), raw }; }
    LoginResult { ok: false, msg: if !msg.is_empty() { msg } else { "portal rejected".into() }, raw }
}

pub fn logout(cfg: &AppConfig, site: &PortalSite, local_ip: &str, local_mac: &str, wired: bool, target_ip: &str) -> LogoutResult {
    if local_ip.is_empty() && target_ip.is_empty() { return LogoutResult { ok: false, msg: "no local IP".into(), raw: String::new() }; }
    let home = get_text_bare(&format!("{}/", site.portal), 6000, &format!("{}/", site.portal));
    let lpath = pick(&home, "authlogoutpath");
    if !lpath.is_empty() {
        let mut lport = pick(&home, "authlogoutport");
        if lport.is_empty() { lport = "801".into(); }
        let lparam = pick(&home, "authlogoutparam");
        let mut host = site.portal.clone();
        if let Some(i) = host.find("://") { host = host[i + 3..].to_string(); }
        if let Some(i) = host.find('/') { host.truncate(i); }
        let sep = if lpath.contains('?') { "&" } else { "?" };
        let url = format!("http://{}:{}{}{}{}", host, lport, lpath, if lparam.is_empty() { "" } else { sep }, lparam);
        log(&format!("logout request: {} (source ip={}, wired={})", url, local_ip, wired));
        let body = get_text_bare(&url, 8000, &format!("{}/", site.portal));
        let one = body.replace('\r', " ").replace('\n', " ").trim().to_string();
        let shown: String = one.chars().take(120).collect();
        let low = one.to_lowercase();
        let ok = low.contains("logout succeed") || low.contains("logout success") || one.contains("注销成功");
        log(&format!("logout result: {} {}", if ok { "accepted" } else { "rejected" }, if shown.is_empty() { "no response" } else { &shown }));
        if ok { return LogoutResult { ok: true, msg: "Logout succeed".into(), raw: shown }; }
    }

    let mut ctx = load_context(cfg, site, local_ip, local_mac, wired);
    if !target_ip.is_empty() { ctx.ip = target_ip.to_string(); }
    let mut mac = local_mac.replace(':', "").replace('-', "").to_uppercase();
    if mac.len() != 12 { mac = "000000000000".into(); }
    let enc: Vec<(&str, String)> = vec![
        ("login_method", if ctx.login_method.is_empty() { if wired { "20".into() } else { "1".into() } } else { ctx.login_method.clone() }),
        ("user_account", "drcom".into()),
        ("user_password", "123".into()),
        ("ac_logout", if ctx.ac_logout.is_empty() { "0".into() } else { ctx.ac_logout.clone() }),
        ("register_mode", if ctx.register_mode.is_empty() { "1".into() } else { ctx.register_mode.clone() }),
        ("wlan_user_ip", ctx.ip.clone()),
        ("wlan_user_ipv6", String::new()),
        ("wlan_vlan_id", if ctx.vlan.is_empty() { "0".into() } else { ctx.vlan.clone() }),
        ("wlan_user_mac", if wired { "212121212121212121212121".into() } else { mac }),
        ("wlan_ac_ip", String::new()),
        ("wlan_ac_name", String::new()),
        ("program_index", ctx.program_index.clone()),
        ("page_index", ctx.page_index.clone()),
        ("jsVersion", "4.2.2".into()),
    ];
    let plain: Vec<(&str, String)> = vec![("callback", "drout".into()), ("encrypt", "1".into())];
    let api_url = format!("{}/eportal/portal/logout?{}", site.api, build_query(&enc, &plain, &ctx.ip));
    log(&format!("logout request: {}/eportal/portal/logout (target ip={}, wired={})", site.api, ctx.ip, wired));
    let api_body = get_text_bare(&api_url, 8000, &format!("{}/", site.portal));
    let j = parse_json(&api_body);
    let mut ok2 = false;
    let mut msg = String::new();
    if let Some(j) = &j {
        let rs = str_val(j, "result");
        ok2 = rs == "1" || rs == "ok";
        msg = str_val(j, "msg");
    }
    let short: String = api_body.chars().take(120).collect();
    log(&format!("logout result (eportal api): {} {}", if ok2 { "accepted" } else { "rejected" }, if !msg.is_empty() { msg.clone() } else if short.is_empty() { "no response".into() } else { short }));
    LogoutResult { ok: ok2, msg: if !msg.is_empty() { msg } else { "portal rejected".into() }, raw: api_body.chars().take(200).collect() }
}