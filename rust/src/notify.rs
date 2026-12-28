use std::collections::VecDeque;
use std::sync::atomic::{AtomicIsize, Ordering};
use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Mutex, OnceLock};
use std::time::Instant;
use windows::core::{w, PCWSTR};
use windows::Win32::Foundation::{HINSTANCE, HWND, LPARAM, LRESULT, POINT, WPARAM};
use windows::Win32::Graphics::Gdi::{
    CreateBitmap, CreateDIBSection, DeleteObject, BITMAPINFO, BITMAPINFOHEADER, BI_RGB, DIB_RGB_COLORS,
    HGDIOBJ,
};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::Shell::{
    Shell_NotifyIconW, NIF_ICON, NIF_INFO, NIF_MESSAGE, NIF_TIP, NIIF_INFO, NIM_ADD, NIM_DELETE,
    NIM_MODIFY, NIN_BALLOONUSERCLICK, NOTIFYICONDATAW,
};
use windows::Win32::UI::WindowsAndMessaging::{
    AppendMenuW, CreateIconIndirect, CreatePopupMenu, CreateWindowExW, DefWindowProcW, DestroyWindow,
    DispatchMessageW, GetCursorPos, GetMessageW, LoadCursorW, PostMessageW, PostQuitMessage,
    RegisterClassW, SetForegroundWindow, TrackPopupMenu, TranslateMessage, HICON, ICONINFO, MENU_ITEM_FLAGS,
    MF_STRING, MSG, TPM_RETURNCMD, TPM_RIGHTBUTTON, WINDOW_EX_STYLE, WINDOW_STYLE, WM_APP,
    WM_LBUTTONDBLCLK, WM_NULL, WM_RBUTTONUP, WNDCLASSW,
};

#[derive(Debug, Clone)]
pub enum UiEvent { Show, ReLogin, OpenLog, Quit }

enum TrayCmd {
    State(String),
    Balloon { title: String, body: String, sound: bool },
    Quit,
}

static QUEUE: Mutex<VecDeque<TrayCmd>> = Mutex::new(VecDeque::new());
static TRAY_HWND: AtomicIsize = AtomicIsize::new(0);
static UI_TX: OnceLock<Sender<UiEvent>> = OnceLock::new();
static WAKE_CTX: OnceLock<egui::Context> = OnceLock::new();
static DEDUPE: Mutex<(String, Option<Instant>)> = Mutex::new((String::new(), None));
static LAST_STATE: Mutex<String> = Mutex::new(String::new());
static ICON_HANDLES: [AtomicIsize; 4] = [AtomicIsize::new(0), AtomicIsize::new(0), AtomicIsize::new(0), AtomicIsize::new(0)];

const WM_TRAY_CALLBACK: u32 = WM_APP + 1;
const WM_TRAY_PUMP: u32 = WM_APP + 2;
const WM_TRAY_QUIT: u32 = WM_APP + 3;

const ICON32: &[u8] = include_bytes!(concat!(env!("CARGO_MANIFEST_DIR"), "/assets/icon32.rgba"));

pub fn set_wake_ctx(ctx: egui::Context) {
    let _ = WAKE_CTX.set(ctx);
}

fn wake_ui() {
    if let Some(c) = WAKE_CTX.get() { c.request_repaint(); }
}

fn make_icon(size: u32, rgba: &[u8], overlay: Option<[u8; 3]>) -> HICON {
    let n = (size * size) as usize;
    if rgba.len() < n * 4 { return HICON::default(); }
    let mut bgra = vec![0u8; n * 4];
    for i in 0..n {
        let r = rgba[i * 4] as u32;
        let g = rgba[i * 4 + 1] as u32;
        let b = rgba[i * 4 + 2] as u32;
        let a = rgba[i * 4 + 3] as u32;
        bgra[i * 4] = ((b * a) / 255) as u8;
        bgra[i * 4 + 1] = ((g * a) / 255) as u8;
        bgra[i * 4 + 2] = ((r * a) / 255) as u8;
        bgra[i * 4 + 3] = a as u8;
    }
    if let Some(col) = overlay {
        let cx = size as f32 * 0.74;
        let cy = size as f32 * 0.74;
        let rad = size as f32 * 0.24;
        let rr = (rad + 1.5).min(size as f32 * 0.3);
        for y in 0..size {
            for x in 0..size {
                let dx = x as f32 - cx;
                let dy = y as f32 - cy;
                let d = (dx * dx + dy * dy).sqrt();
                if d <= rr {
                    let idx = ((y * size + x) * 4) as usize;
                    if d <= rad {
                        bgra[idx] = col[2];
                        bgra[idx + 1] = col[1];
                        bgra[idx + 2] = col[0];
                        bgra[idx + 3] = 255;
                    } else {
                        bgra[idx] = 0; bgra[idx + 1] = 0; bgra[idx + 2] = 0; bgra[idx + 3] = 255;
                    }
                }
            }
        }
    }
    unsafe {
        let mut bmi = BITMAPINFO::default();
        bmi.bmiHeader = BITMAPINFOHEADER {
            biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
            biWidth: size as i32,
            biHeight: -(size as i32),
            biPlanes: 1,
            biBitCount: 32,
            biCompression: BI_RGB.0,
            ..Default::default()
        };
        let mut bits: *mut std::ffi::c_void = std::ptr::null_mut();
        let hbmp = match CreateDIBSection(None, &bmi, DIB_RGB_COLORS, &mut bits, None, 0) {
            Ok(h) => h,
            Err(_) => return HICON::default(),
        };
        if !bits.is_null() {
            std::ptr::copy_nonoverlapping(bgra.as_ptr(), bits as *mut u8, bgra.len());
        }
        let mask = CreateBitmap(size as i32, size as i32, 1, 1, None);
        let ii = ICONINFO {
            fIcon: windows::Win32::Foundation::BOOL(1),
            xHotspot: 0,
            yHotspot: 0,
            hbmMask: mask,
            hbmColor: hbmp,
        };
        let hicon = CreateIconIndirect(&ii).unwrap_or_default();
        let _ = DeleteObject(HGDIOBJ(hbmp.0));
        let _ = DeleteObject(HGDIOBJ(mask.0));
        hicon
    }
}

fn ensure_icons() {
    if ICON_HANDLES[0].load(Ordering::SeqCst) != 0 { return; }
    let base = make_icon(32, ICON32, None);
    let online = make_icon(32, ICON32, Some([0x22, 0xC5, 0x5E]));
    let busy = make_icon(32, ICON32, Some([0xF5, 0x9E, 0x0B]));
    let offline = make_icon(32, ICON32, Some([0xEF, 0x44, 0x44]));
    for (i, h) in [base, online, busy, offline].iter().enumerate() {
        ICON_HANDLES[i].store(h.0 as isize, Ordering::SeqCst);
    }
}

fn icon_for(state: &str) -> HICON {
    ensure_icons();
    let idx = match state {
        "online" => 1,
        "busy" => 2,
        "offline" => 3,
        _ => 0,
    };
    HICON(ICON_HANDLES[idx].load(Ordering::SeqCst) as *mut std::ffi::c_void)
}

fn tip_for(state: &str) -> String {
    match state {
        "online" => "豫见校园网 · 已认证在线".to_string(),
        "busy" => "豫见校园网 · 正在认证…".to_string(),
        "offline" => "豫见校园网 · 未连接".to_string(),
        "stopped" => "豫见校园网 · 服务已停止".to_string(),
        _ => "豫见校园网".to_string(),
    }
}

fn write_wide(dst: &mut [u16], s: &str) {
    for v in dst.iter_mut() { *v = 0; }
    let units: Vec<u16> = s.encode_utf16().collect();
    let n = units.len().min(dst.len().saturating_sub(1));
    dst[..n].copy_from_slice(&units[..n]);
}

fn base_nid(hwnd: HWND) -> NOTIFYICONDATAW {
    let mut nid = NOTIFYICONDATAW::default();
    nid.cbSize = std::mem::size_of::<NOTIFYICONDATAW>() as u32;
    nid.hWnd = hwnd;
    nid.uID = 1;
    nid
}

fn apply_state(hwnd: HWND, state: &str, first: bool) {
    let mut last = LAST_STATE.lock().unwrap_or_else(|e| e.into_inner());
    if !first && *last == state { return; }
    *last = state.to_string();
    drop(last);
    let mut nid = base_nid(hwnd);
    nid.uFlags = if first { NIF_ICON | NIF_TIP | NIF_MESSAGE } else { NIF_ICON | NIF_TIP };
    nid.uCallbackMessage = WM_TRAY_CALLBACK;
    nid.hIcon = icon_for(state);
    write_wide(&mut nid.szTip, &tip_for(state));
    unsafe {
        if first { Shell_NotifyIconW(NIM_ADD, &nid); } else { Shell_NotifyIconW(NIM_MODIFY, &nid); }
    }
}

fn show_balloon(hwnd: HWND, title: &str, body: &str, sound: bool) {
    let mut nid = base_nid(hwnd);
    nid.uFlags = NIF_INFO;
    write_wide(&mut nid.szInfoTitle, title);
    write_wide(&mut nid.szInfo, body);
    nid.dwInfoFlags = NIIF_INFO;
    nid.Anonymous.uTimeout = 6000;
    unsafe {
        Shell_NotifyIconW(NIM_MODIFY, &nid);
        if sound { let _ = windows::Win32::System::Diagnostics::Debug::MessageBeep(windows::Win32::UI::WindowsAndMessaging::MESSAGEBOX_STYLE(0x40)); }
    }
}

fn show_menu(hwnd: HWND) {
    unsafe {
        let Ok(menu) = CreatePopupMenu() else { return };
        let _ = AppendMenuW(menu, MF_STRING, 1, w!("打开主界面"));
        let _ = AppendMenuW(menu, MF_STRING, 2, w!("立即重新登录"));
        let _ = AppendMenuW(menu, MF_STRING, 3, w!("查看运行日志"));
        let _ = AppendMenuW(menu, MF_STRING, 4, w!("退出"));
        let mut pt = POINT::default();
        let _ = GetCursorPos(&mut pt);
        let _ = SetForegroundWindow(hwnd);
        let _ = PostMessageW(hwnd, WM_NULL, WPARAM(0), LPARAM(0));
        let ret = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.x, pt.y, 0, hwnd, None);
        let _ = windows::Win32::UI::WindowsAndMessaging::DestroyMenu(menu);
        let id = ret.0 as u32;
        let ev = match id {
            1 => Some(UiEvent::Show),
            2 => Some(UiEvent::ReLogin),
            3 => Some(UiEvent::OpenLog),
            4 => Some(UiEvent::Quit),
            _ => None,
        };
        if let Some(ev) = ev {
            if let Some(tx) = UI_TX.get() { let _ = tx.send(ev); }
            wake_ui();
        }
    }
}

fn pump(hwnd: HWND) {
    let mut items: Vec<TrayCmd> = Vec::new();
    {
        let mut q = QUEUE.lock().unwrap_or_else(|e| e.into_inner());
        while let Some(c) = q.pop_front() { items.push(c); }
    }
    let mut first_state: Option<String> = None;
    if LAST_STATE.lock().map(|s| s.is_empty()).unwrap_or(true) {
        first_state = Some(crate::status::peek().state);
    }
    if let Some(st) = first_state { apply_state(hwnd, &st, true); }
    for c in items {
        match c {
            TrayCmd::State(s) => apply_state(hwnd, &s, false),
            TrayCmd::Balloon { title, body, sound } => show_balloon(hwnd, &title, &body, sound),
            TrayCmd::Quit => unsafe {
                let mut nid = base_nid(hwnd);
                let _ = Shell_NotifyIconW(NIM_DELETE, &nid);
                let _ = PostQuitMessage(0);
            },
        }
    }
}

unsafe extern "system" fn wndproc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match msg {
        WM_TRAY_CALLBACK => {
            let ev = lparam.0 as u32;
            if ev == WM_LBUTTONDBLCLK || ev == NIN_BALLOONUSERCLICK {
                if let Some(tx) = UI_TX.get() { let _ = tx.send(UiEvent::Show); }
                wake_ui();
            } else if ev == WM_RBUTTONUP {
                show_menu(hwnd);
            }
            LRESULT(0)
        }
        WM_TRAY_PUMP => { pump(hwnd); LRESULT(0) }
        WM_TRAY_QUIT => {
            let mut nid = base_nid(hwnd);
            let _ = Shell_NotifyIconW(NIM_DELETE, &nid);
            let _ = DestroyWindow(hwnd);
            LRESULT(0)
        }
        windows::Win32::UI::WindowsAndMessaging::WM_DESTROY => {
            PostQuitMessage(0);
            LRESULT(0)
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

pub fn start_tray() -> Receiver<UiEvent> {
    let (tx, rx) = mpsc::channel::<UiEvent>();
    let _ = UI_TX.set(tx);
    std::thread::spawn(|| unsafe {
        let hinst: HINSTANCE = GetModuleHandleW(None).unwrap_or_default().into();
        let wc = WNDCLASSW {
            style: Default::default(),
            lpfnWndProc: Some(wndproc),
            cbClsExtra: 0,
            cbWndExtra: 0,
            hInstance: hinst,
            hIcon: HICON::default(),
            hCursor: LoadCursorW(None, windows::Win32::UI::WindowsAndMessaging::IDC_ARROW).unwrap_or_default(),
            hbrBackground: Default::default(),
            lpszMenuName: PCWSTR::null(),
            lpszClassName: w!("ZzuliTrayWnd"),
        };
        RegisterClassW(&wc);
        let hwnd = match CreateWindowExW(
            WINDOW_EX_STYLE(0), w!("ZzuliTrayWnd"), w!("ZzuliTray"), WINDOW_STYLE(0),
            0, 0, 0, 0, None, None, hinst, None,
        ) {
            Ok(h) => h,
            Err(_) => return,
        };
        TRAY_HWND.store(hwnd.0 as isize, Ordering::SeqCst);
        // First paint: use current status
        apply_state(hwnd, &crate::status::peek().state, true);
        let mut msg = MSG::default();
        while GetMessageW(&mut msg, None, 0, 0).as_bool() {
            let _ = TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    });
    rx
}

fn send_cmd(cmd: TrayCmd) {
    {
        let mut q = QUEUE.lock().unwrap_or_else(|e| e.into_inner());
        q.push_back(cmd);
    }
    let h = TRAY_HWND.load(Ordering::SeqCst);
    if h != 0 {
        unsafe { let _ = PostMessageW(HWND(h as *mut std::ffi::c_void), WM_TRAY_PUMP, WPARAM(0), LPARAM(0)); }
    }
}

pub fn update_icon(state: &str) {
    let h = TRAY_HWND.load(Ordering::SeqCst);
    if h != 0 { send_cmd(TrayCmd::State(state.to_string())); }
}

pub fn balloon(title: &str, body: &str, key: &str, cooldown_sec: i32, enabled: bool, sound: bool) -> bool {
    if !enabled { return false; }
    {
        let mut d = DEDUPE.lock().unwrap_or_else(|e| e.into_inner());
        if d.0 == key {
            if let Some(t) = d.1 {
                if cooldown_sec > 0 && t.elapsed().as_secs() < cooldown_sec as u64 { return false; }
            }
        }
        d.0 = key.to_string();
        d.1 = Some(Instant::now());
    }
    send_cmd(TrayCmd::Balloon { title: title.to_string(), body: body.to_string(), sound });
    true
}

pub fn quit() {
    let h = TRAY_HWND.load(Ordering::SeqCst);
    if h != 0 {
        unsafe { let _ = PostMessageW(HWND(h as *mut std::ffi::c_void), WM_TRAY_QUIT, WPARAM(0), LPARAM(0)); }
    }
}