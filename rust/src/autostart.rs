use crate::netutil::CREATE_NO_WINDOW;
use std::os::windows::process::CommandExt;
use std::process::Command;
use winreg::enums::{HKEY_CURRENT_USER, KEY_READ, KEY_WRITE};
use winreg::RegKey;

const RUN_KEY: &str = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
const VALUE_NAME: &str = "ZzuliAutoLogin";
const TASK_NAME: &str = "ZzuliAutoLoginWatchdog";

pub fn current_exe() -> String {
    std::env::current_exe().map(|p| p.to_string_lossy().to_string()).unwrap_or_default()
}

pub fn is_registered() -> bool {
    RegKey::predef(HKEY_CURRENT_USER)
        .open_subkey_with_flags(RUN_KEY, KEY_READ)
        .and_then(|k| k.get_value::<String, _>(VALUE_NAME))
        .is_ok()
}

pub fn register(with_watchdog: bool) {
    if let Ok(k) = RegKey::predef(HKEY_CURRENT_USER).open_subkey_with_flags(RUN_KEY, KEY_WRITE) {
        let _ = k.set_value(VALUE_NAME, &format!("\"{}\"", current_exe()));
    }
    if with_watchdog { ensure_watchdog_task(); } else { remove_watchdog_task(); }
}

pub fn unregister() {
    if let Ok(k) = RegKey::predef(HKEY_CURRENT_USER).open_subkey_with_flags(RUN_KEY, KEY_WRITE) {
        let _ = k.delete_value(VALUE_NAME);
    }
    remove_watchdog_task();
}

pub fn ensure_watchdog_task() {
    let exe = current_exe();
    if exe.is_empty() { return; }
    let args = format!("/Create /F /SC MINUTE /MO 3 /TN \"{}\" /TR \"\\\"{}\\\" --watchdog\"", TASK_NAME, exe);
    run_schtasks(&args);
}

pub fn remove_watchdog_task() {
    let args = format!("/Delete /F /TN \"{}\"", TASK_NAME);
    run_schtasks(&args);
}

fn run_schtasks(args: &str) {
    let _ = Command::new("schtasks")
        .raw_arg(args)
        .creation_flags(CREATE_NO_WINDOW)
        .spawn()
        .and_then(|mut c| c.wait());
}

pub fn task_exists() -> bool {
    let out = crate::netutil::run_cmd("schtasks", &["/Query", "/TN", TASK_NAME]);
    !out.trim().is_empty() && out.contains(TASK_NAME)
}