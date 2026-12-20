#![windows_subsystem = "windows"]
use std::{env, mem, process::Command, ptr};
use windows_sys::{
    core::w,
    Win32::{
        Foundation::*,
        System::{Diagnostics::ToolHelp::*, Threading::*},
    },
};

struct Handle(HANDLE);
impl Drop for Handle {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}
fn trusted(path: &str) -> bool {
    let normalized = path.replace('/', "\\").to_ascii_lowercase();
    normalized.contains("\\windowsapps\\openai.codex_")
        && normalized.ends_with("\\app\\chatgpt.exe")
}
fn desktop() -> Option<Handle> {
    unsafe {
        let snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if snapshot == INVALID_HANDLE_VALUE {
            return None;
        }
        let snapshot = Handle(snapshot);
        let mut entry: PROCESSENTRY32W = mem::zeroed();
        entry.dwSize = mem::size_of_val(&entry) as u32;
        let mut more = Process32FirstW(snapshot.0, &mut entry);
        while more != 0 {
            if entry.szExeFile[11] == 0
                && entry.szExeFile[..11]
                    .iter()
                    .copied()
                    .zip("ChatGPT.exe".encode_utf16())
                    .all(|(a, b)| a <= 127 && (a as u8).eq_ignore_ascii_case(&(b as u8)))
            {
                let process = OpenProcess(
                    PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
                    0,
                    entry.th32ProcessID,
                );
                if !process.is_null() {
                    let process = Handle(process);
                    let mut buf = [0u16; 4096];
                    let mut n = buf.len() as u32;
                    if QueryFullProcessImageNameW(process.0, 0, buf.as_mut_ptr(), &mut n) != 0
                        && trusted(&String::from_utf16_lossy(&buf[..n as usize]))
                    {
                        return Some(process);
                    }
                }
            }
            more = Process32NextW(snapshot.0, &mut entry);
        }
        None
    }
}
// Several matching processes may overlap. Re-arm only after a scan
// observes a full exit, respecting an explicit user quit.
fn launch(armed: &mut bool, running: bool, guardian: bool) -> bool {
    let start = running && *armed && !guardian;
    *armed = !running;
    start
}
fn main() {
    let Ok(exe) = env::current_exe() else { return };
    let Some(root) = exe.parent() else { return };
    unsafe {
        let mutex = CreateMutexW(ptr::null(), 0, w!("Local\\CodexGuardian.Watcher"));
        if mutex.is_null() {
            return;
        }
        let _mutex = Handle(mutex);
        if GetLastError() == ERROR_ALREADY_EXISTS {
            return;
        }
        let stop = CreateEventW(ptr::null(), 0, 0, w!("Local\\CodexGuardian.Watcher.Stop"));
        if stop.is_null() {
            return;
        }
        let stop = Handle(stop);
        let mut armed = true;
        loop {
            if let Some(proc) = desktop() {
                let running = OpenMutexW(0x00100000, 0, w!("Local\\CodexQuotaDesk.Startup"));
                if launch(&mut armed, true, !running.is_null()) {
                    let _ = Command::new(root.join("CodexQuotaDesk.exe"))
                        .current_dir(root)
                        .spawn();
                } else if !running.is_null() {
                    CloseHandle(running);
                }
                // No polling while the trusted desktop lives. The process handle
                // remains tied to this instance even when Windows recycles its PID.
                if WaitForMultipleObjects(2, [stop.0, proc.0].as_ptr(), 0, INFINITE)
                    != WAIT_OBJECT_0 + 1
                {
                    return;
                }
            } else {
                launch(&mut armed, false, false);
                if WaitForSingleObject(stop.0, 5000) != WAIT_TIMEOUT {
                    return;
                }
            }
        }
    }
}
#[test]
fn trusted_install_only() {
    assert!(trusted(
        "C:/Program Files/WindowsApps/OpenAI.Codex_1/app/ChatGPT.exe"
    ));
    assert!(!trusted("C:/tmp/app/ChatGPT.exe"));
    assert!(!trusted(
        "D:/WindowsApps/OpenAI.Codex_1/app/ChatGPT.exe.bak"
    ));
}

#[test]
fn once_per_desktop_lifetime() {
    let mut armed = true;
    assert!(!launch(&mut armed, false, false));
    assert!(launch(&mut armed, true, false));
    assert!(!launch(&mut armed, true, false));
    assert!(!launch(&mut armed, false, false));
    assert!(launch(&mut armed, true, false));
}
#[test]
fn user_can_exit() {
    let mut armed = true;
    assert!(!launch(&mut armed, true, true));
    assert!(!launch(&mut armed, true, false));
    assert!(trusted(
        "c:/program files/windowsapps/openai.codex_1.0_x64__publisher/app/chatgpt.exe"
    ));
    assert!(!trusted(
        "C:/Program Files/WindowsApps/OpenAI.ChatGPT_1/app/ChatGPT.exe"
    ));
    assert!(!trusted(
        "C:/Program Files/WindowsApps/OpenAI.Codex_1/resources/codex.exe"
    ));
    assert!(!trusted(""));
}
