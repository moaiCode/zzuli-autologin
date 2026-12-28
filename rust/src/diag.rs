use crate::config::AppConfig;
use crate::netutil;
use crate::portal;
use std::io::Read;
use std::net::ToSocketAddrs;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

#[derive(Clone, Default)]
pub struct DiagRow {
    pub name: String,
    pub desc: String,
    pub state: u8, // 0 waiting, 1 running, 2 done
    pub result: String,
    pub info: bool,
}

#[derive(Clone, Default)]
pub struct DiagState {
    pub rows: Vec<DiagRow>,
    pub running: bool,
    pub pct: i32,
    pub summary: String,
}

pub fn create_rows(wired: bool) -> Vec<DiagRow> {
    let mk = |n: &str, d: String| DiagRow { name: n.into(), desc: d, ..Default::default() };
    vec![
        mk("本机网关", "内网链路是否畅通（Ping 默认网关）".into()),
        mk("认证门户连通", format!("门户服务器响应延迟（{}）", if wired { "10.30.1.19" } else { "10.168.6.10" })),
        mk("门户会话状态", "门户侧的会话查询结果；部分无线门户登录后不回报，以外网连通为准".into()),
        mk("DNS 解析", "解析 www.baidu.com 的耗时".into()),
        mk("外网连通性", "检查能否真正访问互联网（排除门户劫持）".into()),
        mk("丢包与抖动", "向 223.5.5.5 发送 10 个探测包".into()),
        mk("下载速度", "从测速源下载约 3 MB 估算带宽".into()),
        mk("上传速度", "向测速源上传 1 MB 估算带宽".into()),
    ]
}

fn mark(st: &Arc<Mutex<DiagState>>, i: usize, state: u8, result: Option<String>, pct: Option<i32>) {
    let mut g = st.lock().unwrap_or_else(|e| e.into_inner());
    if let Some(r) = g.rows.get_mut(i) { r.state = state; if let Some(t) = result { r.result = t; } }
    if let Some(p) = pct { g.pct = p; }
}

pub fn ping_ms(host: &str, timeout_ms: u32) -> i32 {
    if host.is_empty() { return -1; }
    let out = netutil::run_cmd("ping", &["-n", "1", "-w", &timeout_ms.to_string(), host]);
    let mut ms: i32 = -1;
    for line in out.lines() {
        let low = line.to_lowercase();
        if !low.contains("ttl=") { continue; }
        // find time=<n>ms / 时间=<n>ms / time<1ms
        let bytes = line.as_bytes();
        let lower: Vec<u8> = bytes.iter().map(|b| b.to_ascii_lowercase()).collect();
        let mut pos = None;
        for needle in ["时间", "time"] {
            let nb = needle.as_bytes();
            if let Some(p) = lower.windows(nb.len()).position(|w| w == nb) { pos = Some(p); break; }
        }
        let start = match pos { Some(p) => p, None => continue };
        let mut i = start;
        while i < bytes.len() && (bytes[i] == b'=' || bytes[i] == b'<' || bytes[i] == b' ' || bytes[i] == b':') { i += 1; }
        // skip multi-byte chars until '=' '<' or digit
        while i < bytes.len() && !(bytes[i] as char).is_ascii_digit() && bytes[i] != b'=' && bytes[i] != b'<' { i += 1; }
        while i < bytes.len() && !(bytes[i] as char).is_ascii_digit() { i += 1; }
        let dstart = i;
        while i < bytes.len() && (bytes[i] as char).is_ascii_digit() { i += 1; }
        if i > dstart {
            if let Ok(v) = line[dstart..i].trim().parse::<i32>() { ms = v; }
            if line[..dstart].contains('<') { ms = 0; }
            if ms >= 0 { return ms; }
        }
    }
    ms
}

fn http_ms(url: &str, timeout_ms: u64) -> i32 {
    let agent = ureq::AgentBuilder::new().timeout_connect(Duration::from_millis(timeout_ms)).timeout_read(Duration::from_millis(timeout_ms)).timeout(Duration::from_millis(timeout_ms)).redirects(0).build();
    let t0 = Instant::now();
    match agent.get(url).call() {
        Ok(_) => t0.elapsed().as_millis() as i32,
        Err(ureq::Error::Status(_, _)) => t0.elapsed().as_millis() as i32,
        Err(_) => -1,
    }
}

fn host_of(url: &str) -> String {
    url::Url::parse(url).ok().and_then(|u| u.host_str().map(|s| s.to_string())).unwrap_or_else(|| url.to_string())
}

fn tls_connector() -> std::sync::Arc<ureq::native_tls::TlsConnector> {
    std::sync::Arc::new(ureq::native_tls::TlsConnector::new().expect("native tls"))
}

fn download_test() -> String {
    let urls = ["https://speed.cloudflare.com/__down?bytes=3145728", "http://speedtest.tele2.net/10MB.zip"];
    for url in urls {
        let agent = ureq::AgentBuilder::new().tls_connector(tls_connector()).timeout_connect(Duration::from_secs(8)).timeout_read(Duration::from_secs(10)).timeout(Duration::from_secs(15)).user_agent("ZzuliAutoLogin/2.1").build();
        let resp = match agent.get(url).call() { Ok(r) => r, Err(e) => { crate::logger::log(&format!("diag download {} failed: {}", url, e)); continue } };
        let t0 = Instant::now();
        let mut total: u64 = 0;
        let mut buf = [0u8; 32768];
        let mut r = resp.into_reader();
        loop {
            match r.read(&mut buf) {
                Ok(0) => break,
                Ok(n) => {
                    total += n as u64;
                    if t0.elapsed().as_millis() > 9000 { break; }
                }
                Err(_) => break,
            }
        }
        if total < 100 * 1024 { crate::logger::log(&format!("diag download {} too small: {} bytes", url, total)); continue; }
        let sec = (t0.elapsed().as_millis() as f64 / 1000.0).max(0.05);
        let mbps = total as f64 * 8.0 / 1_000_000.0 / sec;
        return format!("{:.1} Mbps · 约 {:.1} MB/s", mbps, mbps / 8.0);
    }
    "不可用（测速源无法访问）".into()
}

fn upload_test() -> String {
    let data = vec![0u8; 1024 * 1024];
    let agent = ureq::AgentBuilder::new().tls_connector(tls_connector()).timeout_connect(Duration::from_secs(12)).timeout_read(Duration::from_secs(12)).timeout_write(Duration::from_secs(12)).timeout(Duration::from_secs(12)).user_agent("ZzuliAutoLogin/2.1").build();
    let t0 = Instant::now();
    let r = agent.post("https://speed.cloudflare.com/__up").set("Content-Type", "application/octet-stream").send_bytes(&data);
    match r {
        Ok(_) => {
            let sec = (t0.elapsed().as_millis() as f64 / 1000.0).max(0.05);
            let mbps = data.len() as f64 * 8.0 / 1_000_000.0 / sec;
            format!("{:.1} Mbps · 约 {:.1} MB/s", mbps, mbps / 8.0)
        }
        Err(e) => { crate::logger::log(&format!("diag upload failed: {}", e)); "不可用（测速源无法访问）".into() }
    }
}

pub fn start(cfg: AppConfig, wired: bool, alias: String, st: Arc<Mutex<DiagState>>) {
    {
        let mut g = st.lock().unwrap_or_else(|e| e.into_inner());
        if g.running { return; }
        g.rows = create_rows(wired);
        g.running = true;
        g.pct = 0;
        g.summary = "测试中".into();
    }
    std::thread::spawn(move || {
        let site = portal::site_for(&cfg, wired);
        let gw = if alias.is_empty() { String::new() } else { netutil::get_gateway(&alias) };

        // 0 gateway
        mark(&st, 0, 1, None, None);
        let gw_ms = if gw.is_empty() { -1 } else { ping_ms(&gw, 1500) };
        if gw.is_empty() { mark(&st, 0, 2, Some("未获取到默认网关".into()), Some(12)); }
        else if gw_ms >= 0 { mark(&st, 0, 2, Some(format!("{} · {} ms", gw, gw_ms)), Some(12)); }
        else { mark(&st, 0, 2, Some(format!("{} · 超时", gw)), Some(12)); }

        // 1 portal
        mark(&st, 1, 1, None, None);
        let portal_host = host_of(&site.portal);
        let mut p_ms = ping_ms(&portal_host, 1500);
        if p_ms < 0 { p_ms = http_ms(&site.portal, 3000); }
        if p_ms >= 0 { mark(&st, 1, 2, Some(format!("{} · {} ms", portal_host, p_ms)), Some(24)); }
        else { mark(&st, 1, 2, Some(format!("{} · 不可达", portal_host)), Some(24)); }

        // 2 portal session (conclusion finalized after external connectivity)
        mark(&st, 2, 1, None, None);
        let sess = portal::is_session_online(&site);
        mark(&st, 2, 2, None, Some(36));

        // 3 DNS
        mark(&st, 3, 1, None, None);
        let mut dns_txt = "解析失败".to_string();
        let t0 = Instant::now();
        if let Ok(mut it) = ("www.baidu.com", 80u16).to_socket_addrs() {
            if let Some(addr) = it.next() {
                dns_txt = format!("{} · {} ms", addr.ip(), t0.elapsed().as_millis());
            }
        }
        mark(&st, 3, 2, Some(dns_txt), Some(48));

        // 4 external connectivity
        mark(&st, 4, 1, None, None);
        let mut ext_ok = false;
        let mut ext_ms: i32 = -1;
        let t0 = Instant::now();
        let p1 = portal::probe("http://www.baidu.com", 4000);
        if p1.ok && !p1.portal_hijack { ext_ok = true; ext_ms = t0.elapsed().as_millis() as i32; }
        if !ext_ok {
            let t1 = Instant::now();
            let p2 = portal::probe("http://www.msftconnecttest.com/connecttest.txt", 4000);
            if p2.ok && !p2.portal_hijack { ext_ok = true; ext_ms = t1.elapsed().as_millis() as i32; }
        }
        let ext_txt = if ext_ok { format!("可达 · {} ms", ext_ms) } else { "不可达（可能被门户劫持）".into() };
        mark(&st, 4, 2, Some(ext_txt), None);
        {
            let mut g = st.lock().unwrap_or_else(|e| e.into_inner());
            if sess { g.rows[2].result = "已在线（result=1）".into(); }
            else if ext_ok { g.rows[2].info = true; g.rows[2].result = "未回报（result=0）".into(); }
            else { g.rows[2].result = "未认证（result=0）".into(); }
            g.pct = 60;
        }

        // 5 loss / jitter
        mark(&st, 5, 1, None, None);
        let sent = 10; let mut recv = 0; let mut jitter = 0f64; let mut last: i32 = -1;
        for _ in 0..sent {
            let ms = ping_ms("223.5.5.5", 1000);
            if ms >= 0 {
                recv += 1;
                if last >= 0 { jitter += (ms - last).abs() as f64; }
                last = ms;
            }
        }
        let loss = (((sent - recv) as f64) * 100.0 / sent as f64).round() as i32;
        if recv > 1 { jitter /= (recv - 1) as f64; }
        mark(&st, 5, 2, Some(format!("{}% 丢包 · 抖动 {} ms", loss, jitter.round() as i32)), Some(72));

        // 6 download
        mark(&st, 6, 1, None, None);
        let dl = download_test();
        mark(&st, 6, 2, Some(dl), Some(88));

        // 7 upload
        mark(&st, 7, 1, None, None);
        let ul = upload_test();
        mark(&st, 7, 2, Some(ul), Some(100));

        let mut g = st.lock().unwrap_or_else(|e| e.into_inner());
        g.running = false;
        g.summary = if ext_ok { "外网可达 · 网络正常".into() } else { "外网不可达 · 请检查认证".into() };
    });
}