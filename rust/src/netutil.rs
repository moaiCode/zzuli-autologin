use encoding_rs::GBK;
use std::net::{Ipv4Addr, ToSocketAddrs};
use std::os::windows::process::CommandExt;
use std::process::Command;
use std::time::Duration;
use windows::Win32::NetworkManagement::IpHelper::{
    GetAdaptersAddresses, GAA_FLAG_INCLUDE_GATEWAYS, IP_ADAPTER_ADDRESSES_LH,
};
use windows::Win32::Networking::WinSock::{AF_INET, SOCKADDR_IN};

pub const CREATE_NO_WINDOW: u32 = 0x0800_0000;
const IF_TYPE_ETHERNET_CSMACD: u32 = 6;
const IF_TYPE_IEEE80211: u32 = 71;
const IF_OPER_STATUS_UP: i32 = 1;

#[derive(Clone, Debug, Default)]
pub struct NetAdapter {
    pub name: String,
    pub description: String,
    pub wireless: bool,
    pub up: bool,
    pub ipv4: String,
    pub gateway: String,
    pub mac: String,
}

fn wstr(p: windows::core::PWSTR) -> String {
    if p.is_null() { return String::new(); }
    unsafe { p.to_string().unwrap_or_default() }
}

fn is_excluded(desc: &str) -> bool {
    let d = desc.to_ascii_lowercase();
    ["bluetooth", "wi-fi direct", "hyper-v", "default switch", "virtual", "vpn", "pseudo", "loopback", "teredo", "isatap", "wan miniport", "npcap"]
        .iter().any(|k| d.contains(k))
}

fn sockaddr_to_ipv4(addr: &windows::Win32::Networking::WinSock::SOCKET_ADDRESS) -> Option<Ipv4Addr> {
    if addr.lpSockaddr.is_null() { return None; }
    unsafe {
        let sa = &*(addr.lpSockaddr as *const SOCKADDR_IN);
        if sa.sin_family.0 as i32 != AF_INET.0 as i32 { return None; }
        let s = sa.sin_addr.S_un.S_addr;
        Some(Ipv4Addr::new((s & 0xff) as u8, ((s >> 8) & 0xff) as u8, ((s >> 16) & 0xff) as u8, ((s >> 24) & 0xff) as u8))
    }
}

pub fn list_adapters() -> Vec<NetAdapter> {
    let mut out = Vec::new();
    let mut size: u32 = 16 * 1024;
    let mut buf: Vec<u8> = vec![0; size as usize];
    for _ in 0..3 {
        let ret = unsafe {
            GetAdaptersAddresses(
                AF_INET.0 as u32,
                GAA_FLAG_INCLUDE_GATEWAYS,
                None,
                Some(buf.as_mut_ptr() as *mut IP_ADAPTER_ADDRESSES_LH),
                &mut size,
            )
        };
        if ret == 111 { // ERROR_BUFFER_OVERFLOW
            buf = vec![0; size as usize];
            continue;
        }
        if ret != 0 { return out; }
        break;
    }
    unsafe {
        let mut cur = buf.as_ptr() as *const IP_ADAPTER_ADDRESSES_LH;
        while !cur.is_null() {
            let a = &*cur;
            let desc = wstr(a.Description);
            let name = wstr(a.FriendlyName);
            if !is_excluded(&desc) && a.IfType != 24 {
                let wireless = a.IfType == IF_TYPE_IEEE80211
                    || { let d = desc.to_ascii_lowercase(); d.contains("wi-fi") || d.contains("wireless") || d.contains("wlan") || d.contains("802.11") };
                let up = a.OperStatus.0 == IF_OPER_STATUS_UP || (a.OperStatus.0 as i32) == IF_OPER_STATUS_UP;
                let mut ipv4 = String::new();
                let mut u = a.FirstUnicastAddress;
                while !u.is_null() {
                    if let Some(ip) = sockaddr_to_ipv4(&(*u).Address) {
                        let s = ip.to_string();
                        if !ip.is_link_local() && !s.is_empty() && ipv4.is_empty() { ipv4 = s; }
                    }
                    u = (*u).Next;
                }
                let mut gateway = String::new();
                let mut g = a.FirstGatewayAddress;
                while !g.is_null() {
                    if let Some(ip) = sockaddr_to_ipv4(&(*g).Address) { gateway = ip.to_string(); break; }
                    g = (*g).Next;
                }
                let mac = if a.PhysicalAddressLength > 0 {
                    (0..(a.PhysicalAddressLength as usize).min(8)).map(|i| format!("{:02X}", a.PhysicalAddress[i])).collect::<Vec<_>>().join("")
                } else { String::new() };
                out.push(NetAdapter {
                    name, description: desc, wireless, up,
                    ipv4: if up { ipv4 } else { String::new() },
                    gateway: if up { gateway } else { String::new() },
                    mac,
                });
            }
            cur = a.Next;
        }
    }
    out
}

pub fn wired_up(adapters: &[NetAdapter]) -> Option<NetAdapter> {
    adapters.iter().find(|a| !a.wireless && a.up && !a.ipv4.is_empty()).cloned()
}

pub fn wifi_up(adapters: &[NetAdapter]) -> Option<NetAdapter> {
    adapters.iter().find(|a| a.wireless && a.up && !a.ipv4.is_empty()).cloned()
}

pub fn pick_adapter(mode: &str) -> Option<NetAdapter> {
    let list = list_adapters();
    match mode {
        "wired" => wired_up(&list),
        "wireless" => wifi_up(&list),
        _ => wired_up(&list).or_else(|| wifi_up(&list)),
    }
}

pub fn find_adapter_by_ip(ip: &str) -> Option<NetAdapter> {
    list_adapters().into_iter().find(|a| a.up && a.ipv4 == ip)
}

pub fn decode_console(bytes: &[u8]) -> String {
    if let Ok(s) = String::from_utf8(bytes.to_vec()) { return s; }
    let (cow, _, _) = GBK.decode(bytes);
    cow.to_string()
}

pub fn run_cmd(cmd: &str, args: &[&str]) -> String {
    match Command::new(cmd).args(args).creation_flags(CREATE_NO_WINDOW).output() {
        Ok(o) => {
            let mut s = decode_console(&o.stdout);
            s.push_str(&decode_console(&o.stderr));
            s
        }
        Err(_) => String::new(),
    }
}

pub fn get_wifi_ssid() -> String {
    let out = run_cmd("netsh", &["wlan", "show", "interfaces"]);
    for line in out.lines() {
        let t = line.trim();
        if t.starts_with("SSID") && !t.starts_with("BSSID") {
            if let Some(i) = t.find(':') {
                let v = t[i + 1..].trim();
                if !v.is_empty() { return v.to_string(); }
            }
        }
    }
    String::new()
}

pub fn get_active_alias(wired: bool) -> String {
    let list = list_adapters();
    let pick = if wired { wired_up(&list) } else { wifi_up(&list).or_else(|| wired_up(&list)) };
    match pick {
        Some(a) if !a.name.is_empty() => a.name,
        _ => String::new(),
    }
}

pub fn get_mac(alias: &str) -> String {
    if alias.is_empty() { return String::new(); }
    let out = run_cmd("netsh", &["interface", "ipv4", "show", "addresses", "name=", alias]);
    for line in out.lines() {
        let t = line.trim();
        if t.to_ascii_lowercase().starts_with("physical address") || t.starts_with("物理地址") {
            if let Some(i) = t.find(':') {
                let v = t[i + 1..].trim().replace('-', "").replace(' ', "");
                if v.len() >= 12 { return v.to_ascii_uppercase(); }
            }
        }
    }
    String::new()
}

pub fn get_gateway(alias: &str) -> String {
    if alias.is_empty() { return String::new(); }
    let out = run_cmd("netsh", &["interface", "ipv4", "show", "addresses", "name=", alias]);
    for line in out.lines() {
        let t = line.trim();
        let low = t.to_ascii_lowercase();
        if low.starts_with("default gateway") || t.starts_with("默认网关") {
            if let Some(i) = t.find(':') {
                let v = t[i + 1..].trim().split_whitespace().next().unwrap_or("").to_string();
                if !v.is_empty() { return v; }
            }
        }
    }
    String::new()
}

pub fn dns_lookup(host: &str, port: u16, timeout_ms: u64) -> Option<Duration> {
    let h = host.to_string();
    let (tx, rx) = std::sync::mpsc::channel();
    std::thread::spawn(move || {
        let t0 = std::time::Instant::now();
        let ok = (h.as_str(), port).to_socket_addrs().map(|mut it| it.next().is_some()).unwrap_or(false);
        let _ = tx.send(if ok { Some(t0.elapsed()) } else { None });
    });
    rx.recv_timeout(Duration::from_millis(timeout_ms)).ok().flatten()
}