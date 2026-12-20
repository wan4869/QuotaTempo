#![windows_subsystem = "windows"]

mod desktop;
use std::{env, ffi::OsStr, os::windows::ffi::OsStrExt, ptr};
use windows_sys::{
    core::w,
    Win32::{
        Foundation::{CloseHandle, GetLastError, ERROR_ALREADY_EXISTS},
        System::{
            LibraryLoader::{
                GetProcAddress, LoadLibraryExW, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR,
                LOAD_LIBRARY_SEARCH_SYSTEM32,
            },
            Threading::CreateMutexW,
        },
        UI::WindowsAndMessaging::{MessageBoxW, MB_ICONERROR},
    },
};

fn wide(s: &OsStr) -> Vec<u16> {
    s.encode_wide().chain([0]).collect()
}

// Load the bundled WPF application in-process. Never search PATH or the working
// directory for a runtime. hostfxr owns the managed STA until the UI exits.
fn run() -> Option<i32> {
    let exe = env::current_exe().ok()?;
    let root = exe.parent()?;
    let library = wide(root.join("hostfxr.dll").as_os_str());
    let dll = wide(root.join("CodexQuotaDesk.dll").as_os_str());
    let argv: Vec<_> = env::args_os().map(|s| wide(&s)).collect();
    let pointers: Vec<_> = argv.iter().map(|s| s.as_ptr()).collect();
    let base = wide(root.as_os_str());
    let host = wide(exe.as_os_str());
    type Start =
        unsafe extern "C" fn(i32, *const *const u16, *const u16, *const u16, *const u16) -> i32;
    unsafe {
        let module = LoadLibraryExW(
            library.as_ptr(),
            ptr::null_mut(),
            LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32,
        );
        if module.is_null() {
            return None;
        }
        let start: Start = std::mem::transmute(GetProcAddress(
            module,
            c"hostfxr_main_startupinfo".as_ptr().cast(),
        )?);
        Some(start(
            pointers.len() as i32,
            pointers.as_ptr(),
            host.as_ptr(),
            base.as_ptr(),
            dll.as_ptr(),
        ))
    }
}
fn main() {
    unsafe {
        if env::args_os().any(|a| a == "--ui-host") {
            let code = run().unwrap_or(-1);
            let result = env::var("QT_EXIT")
                .ok()
                .and_then(|s| s.parse().ok())
                .unwrap_or(code);
            std::process::exit(result)
        }
        // Hold the gate throughout runtime initialization as well as shutdown.
        let gate = CreateMutexW(ptr::null(), 0, w!("Local\\CodexQuotaDesk.Startup"));
        if !gate.is_null() && GetLastError() == ERROR_ALREADY_EXISTS {
            CloseHandle(gate);
            return;
        }
        let status = desktop::run().or_else(run).unwrap_or(-1);
        if !gate.is_null() {
            CloseHandle(gate);
        }
        if status != 0 {
            MessageBoxW(
                ptr::null_mut(),
                w!("无法启动 QuotaTempo，请通过 Update-App.ps1 修复程序文件。"),
                w!("QuotaTempo"),
                MB_ICONERROR,
            );
            std::process::exit(status)
        }
    }
}
