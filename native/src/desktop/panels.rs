//! The Win32 window and its notification icon live for the entire session.
//! Only one managed panel host can own the visible UI at any given time.
use super::*;
use std::{
    io::{BufRead, BufReader, Write},
    process::Stdio,
};

pub(super) struct Host {
    pid: u32,
    input: Sender<&'static str>,
    ready: bool,
    pending: std::collections::VecDeque<&'static str>,
    quitting: bool,
}
impl Host {
    pub(super) fn command(&mut self, action: &'static str) {
        if self.quitting || matches!(action, "event" | "maintenance" | "register") {
            return;
        }
        if self.pending.back() == Some(&action) && action != "toggle" {
            return;
        }
        if action == "exit" {
            self.quitting = true;
        }
        unsafe {
            AllowSetForegroundWindow(self.pid);
        }
        self.pending.push_back(action);
        let _ = self.input.send(action);
    }
}

impl State {
    pub(super) fn exit(&mut self) {
        if let Some(host) = self.host.as_mut() {
            host.command("exit")
        } else {
            unsafe { PostQuitMessage(0) }
        }
    }
    pub(super) fn launch_requested(&mut self, h: HWND) {
        let Some(mode) = self.mode.take() else { return };
        if let Some(host) = self.host.as_mut() {
            host.command(mode);
            return;
        }
        let Ok(exe) = env::current_exe() else { return };
        let mut rect = RECT::default();
        unsafe {
            GetWindowRect(h, &mut rect);
        }
        let y = rect.top + self.px(self.layout().2 / 2 + if self.tasks.is_empty() { 0 } else { 2 });
        let x = rect.right - self.px(25);
        let child = Command::new(exe)
            .creation_flags(CREATE_NO_WINDOW)
            .arg("--ui-host")
            .env("QT_PANEL", mode)
            .env("QT_ANCHOR", format!("{x},{y}"))
            .env("QT_FRESH", if self.stale() { "0" } else { "1" })
            .env("QT_SINCE", self.since.to_string())
            .env("QT_HIDDEN", if self.hidden { "1" } else { "0" })
            .env("QT_MUTED", if self.muted { "1" } else { "0" })
            .env("QT_LOW", if self.low { "1" } else { "0" })
            .env_remove("QT_EXIT")
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .spawn();
        let Ok(mut child) = child else {
            self.next = now() + 60000;
            unsafe {
                MessageBoxW(
                    h,
                    w!("无法打开面板，请检查安装目录中的程序文件。"),
                    w!("QuotaTempo"),
                    MB_ICONERROR,
                );
            }
            return;
        };
        let mut stdin = child.stdin.take().expect("piped stdin");
        let stdout = child.stdout.take().expect("piped stdout");
        let pid = child.id();
        let (input, commands) = mpsc::channel::<&'static str>();
        let snapshot = self.verified.to_string();
        let target = h as usize;
        let tx = self.tx.clone();
        self.host = Some(Host {
            pid,
            input,
            ready: false,
            pending: Default::default(),
            quitting: false,
        });
        self.slide = None;
        self.spinning = None;
        self.pressed = 0;
        self.hover = 0;
        self.drag = None;
        unsafe {
            KillTimer(h, 2);
            KillTimer(h, 3);
            AllowSetForegroundWindow(pid);
            SetWindowTextW(h, w!("QuotaTempo.Tray"));
        }
        // Keep pipe I/O off the message loop, including during slow WPF startup.
        thread::spawn(move || {
            if writeln!(stdin, "{snapshot}").is_err() {
                return;
            }
            for action in commands {
                if writeln!(stdin, "{action}").is_err() {
                    break;
                }
            }
        });
        thread::spawn(move || {
            let post = |event| {
                if tx.send(event).is_ok() {
                    unsafe {
                        PostMessageW(target as HWND, UPDATE, 0, 0);
                    }
                }
            };
            for line in BufReader::new(stdout).lines().map_while(Result::ok) {
                if let Ok(message) = serde_json::from_str::<Value>(&line) {
                    if message["Panel"] == true {
                        post(Event::Panel(message))
                    }
                }
            }
            post(Event::Closed(
                child.wait().ok().and_then(|status| status.code()),
            ))
        });
    }
    pub(super) fn panel_message(&mut self, h: HWND, mut message: Value) {
        let Some(host) = self.host.as_mut() else {
            return;
        };
        if !host.ready {
            host.ready = true;
            unsafe {
                ShowWindow(h, SW_HIDE);
            }
        }
        if message["Ack"].is_string() {
            host.pending.pop_front();
        }
        self.hidden = message["Hidden"] == true;
        self.low = message["Low"] == true;
        self.muted = message["Muted"] == true;
        if message["Previous"].is_object() {
            self.verified = message["Previous"].take();
        }
        if message["Snapshot"].is_object() {
            self.quota = message["Snapshot"].take();
            self.failed = message["Failed"] == true;
        } else if message["Failed"] == true {
            self.failed = true;
            self.quota = Value::Null;
        }
        if let Some(prefs) = message["Display"].as_object() {
            for (k, v) in prefs {
                self.prefs[k] = v.clone()
            }
        }
        unsafe { self.icon(h, false) }
    }
    pub(super) fn panel_closed(&mut self, h: HWND, status: Option<i32>) {
        let Some(host) = self.host.take() else { return };
        if host.quitting || status == Some(0) {
            unsafe { PostQuitMessage(0) }
            return;
        }
        if matches!(status, Some(73 | 74)) {
            self.hidden = status == Some(74);
        }
        self.since = now();
        self.prefs = self.paths.read("settings.json");
        self.dark = dark(&self.prefs);
        let dock = self.paths.read("window-state.json");
        if dock.is_object() {
            self.dock = dock
        }
        self.next = date(&self.quota, "CapturedAt").map_or(0, |at| at + 60000);
        if self.failed || !host.ready {
            self.next = now() + 15000;
        }
        for action in host.pending {
            if action == "toggle" {
                self.hidden = !self.hidden
            } else if matches!(action, "dashboard" | "settings" | "quick") {
                self.mode = Some(action)
            }
        }
        unsafe {
            SetWindowTextW(
                h,
                if self.hidden {
                    w!("QuotaTempo · 边缘把手")
                } else {
                    w!("QuotaTempo · 悬浮窗")
                },
            );
            self.dpi = GetDpiForWindow(h).max(96) as f64 / 96.;
            self.position(h, false);
            paint::Canvas::show(h, self, null_mut());
            ShowWindow(h, SW_SHOWNOACTIVATE);
            self.icon(h, false);
        }
        if self.mode.is_none() {
            self.tick(h);
        }
    }
}
