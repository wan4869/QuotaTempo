//! The Win32 window and its notification icon live for the entire session.
//! Only one managed panel host can own the visible UI at any given time.
use super::*;
use std::{
    io::{BufRead, BufReader, Write},
    process::Stdio,
};

pub(super) struct Host {
    pid: u32,
    input: Sender<String>,
    ready: bool,
    starting_quick: bool,
    pending: std::collections::VecDeque<&'static str>,
    quitting: bool,
}
impl Host {
    pub(super) fn opening_quick(&self) -> bool {
        self.starting_quick || self.pending.contains(&"quick")
    }
    pub(super) fn command(&mut self, action: &'static str) {
        self.send(action, action.into());
    }
    fn send(&mut self, action: &'static str, wire: String) {
        if !self.enqueue(action) {
            return;
        }
        unsafe {
            AllowSetForegroundWindow(self.pid);
        }
        let _ = self.input.send(wire);
    }
    fn enqueue(&mut self, action: &'static str) -> bool {
        if self.quitting || matches!(action, "event" | "maintenance" | "register") {
            return false;
        }
        if action == "quick" && self.opening_quick() {
            return false;
        }
        if self.pending.back() == Some(&action) && action != "toggle" {
            return false;
        }
        if action == "exit" {
            self.quitting = true;
        }
        self.pending.push_back(action);
        true
    }
    fn acknowledge(&mut self, ack: Option<&str>) {
        self.ready = true;
        self.starting_quick = false;
        if let Some(action) = ack {
            if self.pending.front().copied() == Some(action) {
                self.pending.pop_front();
            }
        }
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
    fn anchor(&self, h: HWND) -> String {
        let mut rect = RECT::default();
        unsafe {
            GetWindowRect(h, &mut rect);
        }
        let y = rect.top + self.px(self.layout().2 / 2 + if self.tasks.is_empty() { 0 } else { 2 });
        let x = rect.right - self.px(25);
        format!("{x},{y}")
    }
    pub(super) fn expand(&mut self, h: HWND) {
        if self.expanded || self.hidden {
            return;
        }
        let anchor = self.anchor(h);
        if let Some(host) = self.host.as_mut() {
            host.send("quick", format!("quick:{anchor}"));
        } else {
            self.open("quick")
        }
    }
    pub(super) fn launch_requested(&mut self, h: HWND) {
        let Some(mode) = self.mode.take() else { return };
        if let Some(host) = self.host.as_mut() {
            host.command(mode);
            return;
        }
        let Ok(exe) = env::current_exe() else { return };
        let child = Command::new(exe)
            .creation_flags(CREATE_NO_WINDOW)
            .arg("--ui-host")
            .env("QT_PANEL", mode)
            .env("QT_ANCHOR", self.anchor(h))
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
        let (input, commands) = mpsc::channel::<String>();
        // Pass only the three displayed rows over the private pipe. They are
        // for the first frame, never for accounting or receipt detection.
        let preview: Vec<_> = self
            .tasks
            .iter()
            .take(3)
            .map(|t| {
                json!({
                    "Key": t.id, "Title": t.name, "Start": t.start, "Tokens": t.total,
                    "Hit": t.hit(), "Rate": t.rate,
                })
            })
            .collect();
        let snapshot = json!({
            "Observation": self.verified,
            "Count": self.tasks.len(),
            "Tasks": preview,
        });
        let target = h as usize;
        let tx = self.tx.clone();
        self.host = Some(Host {
            pid,
            input,
            ready: false,
            starting_quick: mode == "quick",
            pending: Default::default(),
            quitting: false,
        });
        self.slide = None;
        self.spinning = None;
        if mode != "prepare" {
            self.pressed = 0;
            self.hover = 0;
        }
        self.drag = None;
        unsafe {
            KillTimer(h, 2);
            KillTimer(h, 3);
            AllowSetForegroundWindow(pid);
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
        host.acknowledge(message["Ack"].as_str());
        if message["Refreshing"] == false {
            self.spinning = None;
        }
        let old_hidden = self.hidden;
        let was_expanded = self.expanded;
        self.expanded = message["Expanded"] == true;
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
        self.dark = dark(&self.prefs);
        if was_expanded != self.expanded || old_hidden != self.hidden {
            unsafe { self.sync_widget(h) }
        }
        unsafe { self.icon(h, false) }
    }
    pub(super) fn panel_closed(&mut self, h: HWND, status: Option<i32>) {
        let Some(host) = self.host.take() else { return };
        if host.quitting || status == Some(0) {
            unsafe { PostQuitMessage(0) }
            return;
        }
        let prior_hidden = self.hidden;
        if matches!(status, Some(73 | 74)) {
            self.hidden = status == Some(74);
        }
        self.since = now();
        self.prefs = self.paths.read("settings.json");
        self.dark = dark(&self.prefs);
        self.next = date(&self.quota, "CapturedAt").map_or(0, |at| at + 60000);
        if self.failed || !host.ready {
            self.next = now() + 15000;
        }
        for action in host.pending {
            if action == "toggle" {
                self.hidden = !self.hidden
            } else if action == "refresh" {
                self.next = 0;
            } else if matches!(action, "dashboard" | "settings" | "quick") {
                self.mode = Some(action)
            }
        }
        self.spinning = None;
        let restore = self.expanded || prior_hidden != self.hidden;
        self.expanded = false;
        if restore {
            unsafe { self.sync_widget(h) }
        }
        unsafe { self.icon(h, false) }
        if self.mode.is_none() {
            self.tick(h);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn host() -> Host {
        Host {
            pid: 0,
            input: mpsc::channel().0,
            ready: false,
            starting_quick: true,
            pending: Default::default(),
            quitting: false,
        }
    }

    #[test]
    fn clicks_coalesce_until_the_panel_confirms_opening() {
        let mut host = host();
        assert!(!host.enqueue("quick"));
        host.acknowledge(None);
        assert!(host.enqueue("quick"));
        assert!(!host.enqueue("quick"));
        host.acknowledge(Some("quick"));
        assert!(host.pending.is_empty());
        assert!(host.enqueue("quick"));
    }

    #[test]
    fn unhandled_reopen_survives_status_updates_during_host_shutdown() {
        let mut host = host();
        host.acknowledge(None);
        assert!(host.enqueue("toggle"));
        assert!(host.enqueue("toggle"));
        assert!(host.enqueue("quick"));
        host.acknowledge(Some("toggle"));
        host.acknowledge(Some("toggle"));
        host.acknowledge(None);
        assert_eq!(host.pending, ["quick"]);
    }
}
