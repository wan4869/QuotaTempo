//! The Win32 window and its notification icon live for the entire session.
//! Only one managed panel host can own the visible UI at any given time.
use super::*;
use std::{
    io::{BufRead, BufReader, Write},
    process::Stdio,
};

// A short hover may prepare the hidden controls. Only a real command
// supplies the live snapshot and starts monitoring.
pub(super) struct Launch {
    snapshot: Value,
    commands: Receiver<String>,
}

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
        if self.pid != 0 {
            unsafe {
                AllowSetForegroundWindow(self.pid);
            }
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
            "Mode": mode, "Anchor": self.anchor(h), "Fresh": !self.stale(),
            "Hidden": self.hidden, "Muted": self.muted, "Low": self.low, "Since": self.since,
            "Observation": self.verified,
            // A disk-only observation may paint the first frame. It never
            // establishes the automation baseline or suppresses a live probe.
            "Preview": if self.verified.is_null() { &self.quota } else { &Value::Null },
            "Count": self.tasks.len(),
            "Tasks": preview,
        });
        self.host = Some(Host {
            pid: 0,
            input,
            ready: false,
            starting_quick: mode == "quick",
            pending: Default::default(),
            quitting: false,
        });
        self.slide = None;
        self.spinning = None;
        self.pressed = 0;
        self.hover = 0;
        self.near_controls = false;
        self.drag = None;
        unsafe {
            KillTimer(h, 2);
            KillTimer(h, 3);
            KillTimer(h, 5);
        }
        let sender = self.warm.take().unwrap_or_else(|| self.start_runtime(h));
        if sender.send(Launch { snapshot, commands }).is_err() {
            self.launch_failed(h);
        }
    }
    pub(super) fn launch_failed(&mut self, h: HWND) {
        let quitting = self.host.take().is_some_and(|host| host.quitting);
        self.next = now() + 60000;
        unsafe {
            if quitting {
                PostQuitMessage(0);
                return;
            }
            paint::Canvas::show(h, self, null_mut());
            MessageBoxW(
                h,
                w!("无法打开面板，请检查安装目录中的程序文件。"),
                w!("QuotaTempo"),
                MB_ICONERROR,
            );
        }
    }
    pub(super) fn start_runtime(&self, h: HWND) -> Sender<Launch> {
        let (sender, rx) = mpsc::channel::<Launch>();
        let since = self.since;
        let target = h as usize;
        let tx = self.tx.clone();
        // Never call CreateProcess from the window thread. Even the mouse-up
        // and capture-change messages must be handled while Windows starts it.
        thread::spawn(move || {
            let child = env::current_exe().and_then(|exe| {
                Command::new(exe)
                    .creation_flags(CREATE_NO_WINDOW)
                    .arg("--ui-host")
                    .env("QT_PANEL", "standby")
                    .env("QT_SINCE", since.to_string())
                    .env_remove("QT_EXIT")
                    .stdin(Stdio::piped())
                    .stdout(Stdio::piped())
                    .spawn()
            });
            let Ok(Launch { snapshot, commands }) = rx.recv() else {
                // Expired hover or widget exit: close stdin so startup exits
                // without showing a window or starting monitoring.
                if let Ok(mut child) = child {
                    let _ = child.wait();
                }
                return;
            };
            let post = |event| {
                if tx.send(event).is_ok() {
                    unsafe {
                        PostMessageW(target as HWND, UPDATE, 0, 0);
                    }
                }
            };
            let Ok(mut child) = child else {
                post(Event::LaunchFailed);
                return;
            };
            let mut stdin = child.stdin.take().expect("piped stdin");
            let stdout = child.stdout.take().expect("piped stdout");
            unsafe {
                AllowSetForegroundWindow(child.id());
            }
            post(Event::Started(child.id()));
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
        sender
    }
    pub(super) fn started(&mut self, pid: u32) {
        if let Some(host) = self.host.as_mut() {
            host.pid = pid;
        }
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
    fn release_before_process_start_queues_one_open_with_its_anchor() {
        let (input, commands) = mpsc::channel();
        let mut host = Host {
            input,
            starting_quick: false,
            ..host()
        };
        host.send("quick", "quick:310,42".into());
        host.send("quick", "quick:310,42".into());
        host.acknowledge(None); // An unsolicited state update is not a quick acknowledgement.
        assert!(host.opening_quick());
        assert_eq!(commands.try_recv().unwrap(), "quick:310,42");
        assert!(commands.try_recv().is_err());
        host.acknowledge(Some("quick"));
        assert!(!host.opening_quick());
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
