#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod app;
mod autostart;
mod config;
mod daemon;
mod diag;
mod logger;
mod netutil;
mod notify;
mod portal;
mod status;

use crate::config::AppConfig;
use crate::daemon::Engine;
use crate::logger::log;
use std::sync::{Arc, Mutex};
use std::time::Duration;
use windows::core::w;
use windows::Win32::System::Threading::{CreateMutexW, OpenMutexW};
use windows::Win32::Foundation::GetLastError;

const MUTEX_NAME: &str = "ZzuliAutoLogin-SingleInstance";

fn mutex_exists() -> bool {
    unsafe { OpenMutexW(windows::Win32::System::Threading::SYNCHRONIZATION_ACCESS_RIGHTS(0x0010_0000), false, w!("ZzuliAutoLogin-SingleInstance")).is_ok() }
}

fn run_watchdog() {
    let exe = autostart::current_exe();
    if exe.is_empty() { return; }
    if mutex_exists() {
        let st = status::AppStatus::load_from_disk();
        let now = status::now_epoch();
        if st.heartbeat > 0 && now - st.heartbeat > 900 {
            log(&format!("[watchdog] main process heartbeat stale ({}s), killing pid {}", now - st.heartbeat, st.pid));
            let mut killed = false;
            if st.pid > 0 && st.pid != std::process::id() {
                let _ = netutil::run_cmd("taskkill", &["/F", "/PID", &st.pid.to_string()]);
                killed = true;
            }
            if !killed {
                let out = netutil::run_cmd("tasklist", &["/FI", "IMAGENAME eq ZzuliAutoLogin.exe", "/FO", "CSV", "/NH"]);
                let me = std::process::id();
                for line in out.lines() {
                    let cols: Vec<&str> = line.split(',').map(|s| s.trim().trim_matches('"')).collect();
                    if cols.len() >= 2 {
                        if let Ok(pid) = cols[1].parse::<u32>() {
                            if pid != me {
                                let _ = netutil::run_cmd("taskkill", &["/F", "/PID", &pid.to_string()]);
                            }
                        }
                    }
                }
            }
            std::thread::sleep(Duration::from_millis(1200));
        } else {
            return; // main process is alive and healthy
        }
    }
    let _ = std::process::Command::new(&exe).spawn();
}

fn main() -> Result<(), eframe::Error> {
    let args: Vec<String> = std::env::args().collect();
    if args.iter().any(|a| a == "--watchdog") {
        run_watchdog();
        return Ok(());
    }

    // single instance guard (kept alive for the whole process lifetime)
    let guard = unsafe { CreateMutexW(None, false, w!("ZzuliAutoLogin-SingleInstance")) };
    let err = unsafe { GetLastError() };
    if err.0 == 183 || err == windows::Win32::Foundation::ERROR_ALREADY_EXISTS {
        // 已有实例在运行（可能隐藏到了托盘）：尝试把主窗口显示出来
        unsafe {
            if let Ok(h) = windows::Win32::UI::WindowsAndMessaging::FindWindowW(None, w!("豫见校园网 · Zzuli Auto Login")) {
                let _ = windows::Win32::UI::WindowsAndMessaging::ShowWindow(h, windows::Win32::UI::WindowsAndMessaging::SW_SHOW);
                let _ = windows::Win32::UI::WindowsAndMessaging::ShowWindow(h, windows::Win32::UI::WindowsAndMessaging::SW_RESTORE);
                let _ = windows::Win32::UI::WindowsAndMessaging::SetForegroundWindow(h);
            }
        }
        return Ok(());
    }
    if let Ok(h) = guard {
        std::mem::forget(h);
    }

    let cfg = AppConfig::load();
    let cfg = Arc::new(Mutex::new(cfg));
    let engine = Engine::new(cfg.clone());
    let tray_rx = notify::start_tray();

    {
        let c = cfg.lock().unwrap_or_else(|e| e.into_inner()).clone();
        if c.auto_start { autostart::register(c.keep_alive); } else { autostart::remove_watchdog_task(); }
        if c.keep_alive && c.has_account() {
            engine.start();
            engine.request_login();
        } else if !c.keep_alive {
            engine.stop();
        }
        log(&format!("app started (rust {}), pid={}, mode={}, keepAlive={}, autoStart={}",
            env!("CARGO_PKG_VERSION"), std::process::id(), c.net_mode, c.keep_alive, c.auto_start));
    }

    let icon = egui::IconData {
        rgba: include_bytes!(concat!(env!("CARGO_MANIFEST_DIR"), "/assets/icon64.rgba")).to_vec(),
        width: 64,
        height: 64,
    };
    let viewport = egui::ViewportBuilder::default()
        .with_title("豫见校园网 · Zzuli Auto Login")
        .with_inner_size([1120.0, 730.0])
        .with_min_inner_size([980.0, 660.0])
        .with_icon(Arc::new(icon));
    let options = eframe::NativeOptions { viewport, ..Default::default() };

    let cfg2 = cfg.clone();
    let engine2 = engine.clone();
    eframe::run_native(
        "Zzuli Auto Login",
        options,
        Box::new(move |cc| {
            app::App::setup_fonts(&cc.egui_ctx);
            let app = app::App::new(cfg2.clone(), engine2.clone(), tray_rx);
            notify::set_wake_ctx(cc.egui_ctx.clone());
            Ok(Box::new(app))
        }),
    )
}