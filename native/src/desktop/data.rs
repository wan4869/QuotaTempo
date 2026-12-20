use serde_json::{json, Value};
use std::{
    env, fs,
    io::{Read, Seek, SeekFrom, Write},
    path::{Path, PathBuf},
    time::{SystemTime, UNIX_EPOCH},
};
use windows_sys::{
    core::w,
    Win32::{
        Foundation::{FILETIME, SYSTEMTIME},
        System::{Registry::*, Time::*},
    },
};

pub fn now() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_millis() as i64
}
pub fn timestamp(s: &str) -> Option<i64> {
    let num = |a: usize, b: usize| s.get(a..b)?.parse::<u16>().ok();
    if s.as_bytes().get(10) != Some(&b'T') {
        return None;
    }
    let mut sys = SYSTEMTIME {
        wYear: num(0, 4)?,
        wMonth: num(5, 7)?,
        wDay: num(8, 10)?,
        wDayOfWeek: 0,
        wHour: num(11, 13)?,
        wMinute: num(14, 16)?,
        wSecond: num(17, 19)?,
        wMilliseconds: 0,
    };
    let mut tail = s.get(19..)?;
    if let Some(frac) = tail.strip_prefix('.') {
        let digits = frac.bytes().take_while(u8::is_ascii_digit).count();
        let mut sub = 0;
        for (i, c) in frac.bytes().take(digits.min(3)).enumerate() {
            sub += (c - b'0') as u16 * [100, 10, 1][i];
        }
        sys.wMilliseconds = sub;
        tail = &frac[digits..]
    }
    let mut adjustment = 0;
    if tail.starts_with(['+', '-']) {
        let h = tail.get(1..3)?.parse::<i64>().ok()?;
        let m = tail.get(4..6)?.parse::<i64>().ok()?;
        if h > 14 || m > 59 {
            return None;
        }
        adjustment = (h * 60 + m) * 60000 * if tail.starts_with('-') { -1 } else { 1 };
    } else if tail != "Z" && !tail.is_empty() {
        return None;
    }
    let mut ft = FILETIME::default();
    if unsafe { SystemTimeToFileTime(&sys, &mut ft) } == 0 {
        return None;
    }
    Some(
        ((((ft.dwHighDateTime as u64) << 32) | ft.dwLowDateTime as u64) / 10000) as i64
            - 11644473600000
            - adjustment,
    )
}
pub fn iso(ms: i64) -> String {
    let n = ((ms + 11644473600000) as u64) * 10000;
    let ft = FILETIME {
        dwLowDateTime: n as u32,
        dwHighDateTime: (n >> 32) as u32,
    };
    let mut s = SYSTEMTIME::default();
    unsafe {
        FileTimeToSystemTime(&ft, &mut s);
    }
    format!(
        "{:04}-{:02}-{:02}T{:02}:{:02}:{:02}.{:03}Z",
        s.wYear, s.wMonth, s.wDay, s.wHour, s.wMinute, s.wSecond, s.wMilliseconds
    )
}
pub fn dark(settings: &Value) -> bool {
    match settings["TrayAppearance"].as_str() {
        Some("Dark") => true,
        Some("Light") => false,
        _ => unsafe {
            let mut light = 1u32;
            let mut size = 4;
            RegGetValueW(
                HKEY_CURRENT_USER,
                w!("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize"),
                w!("AppsUseLightTheme"),
                RRF_RT_REG_DWORD,
                std::ptr::null_mut(),
                (&mut light as *mut u32).cast(),
                &mut size,
            );
            light == 0
        },
    }
}
#[derive(Clone)]
pub struct Paths {
    pub data: PathBuf,
    pub home: PathBuf,
}
impl Paths {
    pub fn resolve() -> Option<Self> {
        let user = PathBuf::from(env::var_os("USERPROFILE")?);
        let home = env::var("CODEX_HOME")
            .ok()
            .and_then(|s| s.split(',').next().map(|p| PathBuf::from(p.trim())))
            .filter(|p| p.is_absolute())
            .unwrap_or_else(|| user.join(".codex"));
        let configured = unsafe {
            let mut buf = [0u16; 32768];
            let mut size = (buf.len() * 2) as u32;
            let rc = RegGetValueW(
                HKEY_CURRENT_USER,
                w!("Environment"),
                w!("CODEX_GUARDIAN_HOME"),
                RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ,
                std::ptr::null_mut(),
                buf.as_mut_ptr().cast(),
                &mut size,
            );
            if rc == 0 {
                Some(PathBuf::from(String::from_utf16_lossy(
                    &buf[..(size as usize / 2).saturating_sub(1)],
                )))
            } else {
                None
            }
        };
        let data = configured
            .or_else(|| env::var_os("CODEX_GUARDIAN_HOME").map(PathBuf::from))
            .filter(|p| p.is_absolute())
            .unwrap_or_else(|| user.join(".codex-guardian"))
            .join("data");
        Some(Self { home, data })
    }
    pub fn read(&self, name: &str) -> Value {
        fs::read(self.data.join(name))
            .ok()
            .and_then(|s| {
                serde_json::from_slice(s.strip_prefix(b"\xef\xbb\xbf").unwrap_or(&s)).ok()
            })
            .unwrap_or(Value::Null)
    }
    pub fn save_dock(&self, state: &Value) -> std::io::Result<()> {
        use std::os::windows::ffi::OsStrExt;
        use windows_sys::Win32::Storage::FileSystem::{MoveFileExW, MOVEFILE_REPLACE_EXISTING};
        fs::create_dir_all(&self.data)?;
        let path = self.data.join("window-state.json");
        let temp = self.data.join("window-state.json.pending");
        fs::write(&temp, serde_json::to_vec(state)?)?;
        let wide = |p: &Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
        if unsafe {
            MoveFileExW(
                wide(&temp).as_ptr(),
                wide(&path).as_ptr(),
                MOVEFILE_REPLACE_EXISTING,
            )
        } == 0
        {
            return Err(std::io::Error::last_os_error());
        }
        Ok(())
    }
    pub fn last(&self, account: Option<&str>) -> Option<Value> {
        let mut file = fs::File::open(self.data.join("quota-history.jsonl")).ok()?;
        let size = file.metadata().ok()?.len();
        let len = size.min(256 * 1024);
        file.seek(SeekFrom::Start(size - len)).ok()?;
        let mut buf = vec![0; len as usize];
        file.read_exact(&mut buf).ok()?;
        buf.rsplit(|b| *b == b'\n')
            .filter_map(|line| serde_json::from_slice::<Value>(line).ok())
            .find(|v| {
                v["AccountScope"].as_str() == account
                    && account.is_some()
                    && v["CapturedAt"].is_string()
            })
    }
    pub fn append(&self, value: &Value) -> std::io::Result<()> {
        let mut f = fs::OpenOptions::new()
            .create(true)
            .append(true)
            .read(true)
            .open(self.data.join("quota-history.jsonl"))?;
        let mut line = Vec::new();
        if f.metadata()?.len() > 0 {
            f.seek(SeekFrom::End(-1))?;
            let mut end = [0u8];
            f.read_exact(&mut end)?;
            if end[0] != b'\n' {
                line.extend(b"\r\n")
            }
        }
        serde_json::to_writer(&mut line, value)?;
        line.extend(b"\r\n");
        f.write_all(&line)
    }
}
pub fn pct(q: &Value, key: &str) -> Option<i64> {
    q[key].as_i64().filter(|n| (0..=100).contains(n))
}
pub fn date(q: &Value, key: &str) -> Option<i64> {
    timestamp(q[key].as_str()?)
}
pub fn remaining(reset: i64, at: i64) -> String {
    if reset <= at {
        return "等待重置".into();
    }
    let n = (reset - at + 999) / 1000;
    format!(
        "{}天{:02}时{:02}分{:02}秒",
        n / 86400,
        n / 3600 % 24,
        n / 60 % 60,
        n % 60
    )
}
pub fn compact(value: u64, prefs: &Value) -> String {
    let units: &[(u64, usize, &str)] = match prefs["NumberDisplayMode"].as_str() {
        Some("ChineseCompact") => &[(100_000_000, 2, "亿"), (10_000, 1, "万")],
        Some("EnglishCompact") => &[
            (1_000_000_000, 2, "B"),
            (1_000_000, 2, "M"),
            (1_000, 2, "K"),
        ],
        _ => &[],
    };
    for &(scale, places, suffix) in units {
        if value >= scale {
            let n = format!("{:.*}", places, value as f64 / scale as f64);
            return format!("{}{suffix}", n.trim_end_matches('0').trim_end_matches('.'));
        }
    }
    let digits = value.to_string();
    let size = if prefs["NumberGroupingMode"] == "ThreeDigits" {
        3
    } else {
        4
    };
    let mut result = String::new();
    for (index, digit) in digits.chars().enumerate() {
        if index > 0 && (digits.len() - index).is_multiple_of(size) {
            result.push(',')
        }
        result.push(digit)
    }
    result
}
pub fn default_dock() -> Value {
    json!({"Edge":1,"Corner":1,"EdgeOffset":0.0,"IsCollapsed":true,"IsMoveLocked":true})
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn round_trip() {
        assert_eq!(
            timestamp("2026-12-20T08:00:00.1234567+08:00"),
            timestamp("2026-12-20T00:00:00.123Z")
        );
        let t = now();
        assert_eq!(timestamp(&iso(t)), Some(t));
        assert_eq!(remaining(86400101, 100), "1天00时00分01秒");
        assert_eq!(compact(123456789, &Value::Null), "1,2345,6789");
    }
}
