use crate::config::{log_path, app_dir};
use std::fs::{self, OpenOptions};
use std::io::Write;
use std::sync::Mutex;

static LOG_LOCK: Mutex<()> = Mutex::new(());

pub fn log(msg: &str) {
    let _g = LOG_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let _ = fs::create_dir_all(app_dir());
    let path = log_path();
    let line = format!("[{}] {}\r\n", chrono::Local::now().format("%Y/%m/%d %H:%M:%S"), msg);
    if let Ok(meta) = fs::metadata(&path) {
        if meta.len() > 200 * 1024 {
            if let Ok(old) = fs::read_to_string(&path) {
                let keep = 50 * 1024;
                let mut start = old.len().saturating_sub(keep);
                while start < old.len() && !old.is_char_boundary(start) { start += 1; }
                let _ = fs::write(&path, &old[start..]);
            }
        }
    }
    if let Ok(mut f) = OpenOptions::new().create(true).append(true).open(&path) {
        let _ = f.write_all(line.as_bytes());
    }
}