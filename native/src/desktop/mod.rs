#[path = "../catalog.rs"]
mod catalog;
mod data;
mod paint;
mod panels;
mod quota;
mod tasks;
mod window;

use data::*;
use serde_json::{json, Value};
use std::{
    cell::RefCell,
    env,
    mem::size_of,
    os::windows::process::CommandExt,
    process::Command,
    ptr::{null, null_mut},
    sync::mpsc::{self, Receiver, Sender},
    thread,
};
use windows_sys::{
    core::w,
    Win32::{
        Foundation::*,
        Graphics::Gdi::*,
        System::{LibraryLoader::GetModuleHandleW, Threading::CREATE_NO_WINDOW},
        UI::{HiDpi::*, Input::KeyboardAndMouse::*, Shell::*, WindowsAndMessaging::*},
    },
};
const TRAY: u32 = WM_APP + 11;
const UPDATE: u32 = WM_APP + 12;
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
fn percent(n: Option<i64>) -> String {
    n.map(|n| format!("{n}%")).unwrap_or_else(|| "—".into())
}
fn interpolate(from: f64, to: f64, elapsed: i64) -> f64 {
    to + (from - to) * (1. - (elapsed as f64 / 900.).clamp(0., 1.)).powi(3)
}
enum Event {
    Started(u32),
    LaunchFailed,
    Panel(Value),
    Closed(Option<i32>),
    Quota(quota::Readout),
    Tasks(Option<(Vec<tasks::Task>, bool)>),
}
struct State {
    paths: Paths,
    prefs: Value,
    dock: Value,
    quota: Value,
    verified: Value,
    tasks: Vec<tasks::Task>,
    scroll: usize,
    dark: bool,
    hidden: bool,
    dpi: f64,
    hover: i32,
    drag: Option<(POINT, RECT)>,
    pressed: i32,
    slide: Option<(POINT, POINT, i64)>,
    spinning: Option<i64>,
    busy: bool,
    reading: bool,
    failed: bool,
    next: i64,
    since: i64,
    rx: Receiver<Event>,
    tx: Sender<Event>,
    reader: Sender<(usize, i64)>,
    host: Option<panels::Host>,
    near_controls: bool,
    warm: Option<Sender<panels::Launch>>,
    expanded: bool,
    icon_registered: bool,
    tray_tip: String,
    mode: Option<&'static str>,
    tray: HICON,
    icon_key: String,
    restart: u32,
    drop_text: String,
    drop_until: i64,
    tooltip: HWND,
    tip: Vec<u16>,
    last_tip: String,
    low: bool,
    muted: bool,
    previous_week: Option<(i64, i64)>,
    roll_start: i64,
    previous_tasks: Vec<tasks::Task>,
}
impl State {
    fn new(paths: Paths, hidden: bool, previous: Value, low: bool, muted: bool) -> Self {
        let prefs = paths.read("settings.json");
        let mut dock = paths.read("window-state.json");
        if !dock.is_object() {
            dock = default_dock()
        }
        let profiles = paths.read("account-profiles.json");
        let scope = profiles
            .as_object()
            .filter(|m| m.len() == 1)
            .and_then(|m| m.values().next()?.as_str());
        let resumed = previous["Buckets"].is_array()
            && date(&previous, "CapturedAt").is_some_and(|at| (0..60000).contains(&(now() - at)));
        let quota = if resumed {
            previous.clone()
        } else {
            paths.last(scope).unwrap_or_default()
        };
        let next = if resumed {
            date(&previous, "CapturedAt").unwrap() + 60000
        } else {
            0
        };
        let (tx, rx) = mpsc::channel();
        let (reader, work) = mpsc::channel::<(usize, i64)>();
        let home = paths.clone();
        let notify = tx.clone();
        thread::spawn(move || {
            let mut index = tasks::Reader::default();
            for (hwnd, since) in work {
                let observation = index.poll(&home, since);
                if notify.send(Event::Tasks(observation)).is_err() {
                    break;
                }
                unsafe {
                    PostMessageW(hwnd as HWND, UPDATE, 0, 0);
                }
            }
        });
        Self {
            dark: dark(&prefs),
            prefs,
            dock,
            quota,
            verified: previous,
            paths,
            hidden,
            rx,
            tx,
            reader,
            tasks: vec![],
            scroll: 0,
            dpi: 1.,
            hover: 0,
            pressed: 0,
            drag: None,
            slide: None,
            spinning: None,
            busy: false,
            reading: false,
            failed: !resumed,
            next,
            since: now(),
            host: None,
            near_controls: false,
            warm: None,
            expanded: false,
            icon_registered: false,
            tray_tip: String::new(),
            mode: None,
            tray: null_mut(),
            icon_key: String::new(),
            restart: unsafe { RegisterWindowMessageW(w!("TaskbarCreated")) },
            drop_text: String::new(),
            drop_until: 0,
            tooltip: null_mut(),
            tip: vec![],
            last_tip: String::new(),
            low,
            muted,
            previous_week: None,
            roll_start: 0,
            previous_tasks: vec![],
        }
    }
    fn px(&self, n: i32) -> i32 {
        (n as f64 * self.dpi).round() as i32
    }
    fn edge(&self) -> i32 {
        self.dock["Edge"].as_i64().unwrap_or(1).clamp(0, 3) as i32
    }
    fn offset(&self) -> f64 {
        self.dock["EdgeOffset"].as_f64().unwrap_or(0.).clamp(0., 1.)
    }
    fn layout(&self) -> (i32, i32, i32) {
        if self.hidden {
            return if self.edge() < 2 {
                (14, 52, 0)
            } else {
                (52, 14, 0)
            };
        }
        let extra = if quota::pro(&self.quota) { 0 } else { 20 };
        if self.tasks.is_empty() {
            return (264, 52 + extra, 52 + extra);
        }
        (
            336,
            74 + extra + 50 * self.tasks.len().min(3) as i32,
            60 + extra,
        )
    }
    fn rolling(&self, task: &tasks::Task, at: i64) -> u64 {
        if at - self.roll_start >= 900 {
            return task.total;
        }
        self.previous_tasks
            .iter()
            .find(|old| old.start == task.start && old.id == task.id && old.total > 0)
            .map_or(task.total, |old| {
                interpolate(old.total as f64, task.total as f64, at - self.roll_start).round()
                    as u64
            })
    }
    fn stale(&self) -> bool {
        self.failed || date(&self.quota, "CapturedAt").is_none_or(|t| now() - t > 300000)
    }
    fn open(&mut self, mode: &'static str) {
        if let Some(host) = self.host.as_mut() {
            host.command(mode);
        } else if self.mode.is_none() {
            self.mode = Some(mode);
        }
    }
    fn manual_refresh(&mut self, h: HWND) {
        if self.prefs["ReduceMotion"] != true {
            self.spinning = Some(now());
            unsafe {
                SetTimer(h, 3, 25, None);
            }
        }
        if self.host.is_some() {
            self.open("refresh")
        } else {
            self.refresh(h)
        }
    }
    fn refresh(&mut self, h: HWND) {
        if self.busy {
            return;
        }
        self.busy = true;
        let tx = self.tx.clone();
        let paths = self.paths.clone();
        let target = h as usize;
        thread::spawn(move || {
            let read = quota::read(&paths);
            if tx.send(Event::Quota(read)).is_ok() {
                unsafe {
                    PostMessageW(target as HWND, UPDATE, 0, 0);
                }
            }
        });
    }
    fn tick(&mut self, h: HWND) {
        if !self.reading {
            self.reading = self.reader.send((h as usize, self.since)).is_ok()
        }
        // The resident owns the rows and their hit targets even while the
        // panel process is handling quota reads, receipts or settings.
        if self.host.is_some() {
            return;
        }
        if now() >= self.next {
            self.refresh(h)
        }
        let rules = &self.prefs["AutoPause"];
        if rules["Enabled"] == true
            && date(rules, "ScheduledAt").is_some_and(|t| {
                t <= now() && Some(t) != date(&self.prefs, "AutoPauseCompletedSchedule")
            })
        {
            self.open("event")
        }
    }
    fn observed(&mut self, q: Value) {
        let same = self.verified["AccountScope"] == q["AccountScope"];
        if !same {
            self.low = false
        }
        let before = pct(&self.verified, "WeeklyRemainingPercent");
        let after = pct(&q, "WeeklyRemainingPercent");
        let rule = &self.prefs["AutoPause"];
        if let Some(n) = after {
            let threshold = rule["RemainingPercent"].as_i64();
            if threshold.is_none_or(|v| v < n) {
                self.low = false
            }
            let refill =
                same && rule["OnRefill"] == true && n == 100 && before.is_some_and(|b| b < 100);
            if rule["Enabled"] == true
                && (refill || (!self.low && threshold.is_some_and(|v| v >= n)))
            {
                // Revalidate in the same decision service used by the dashboard.
                self.open("event");
                return;
            }
            if same
                && before.is_some_and(|b| b != n)
                && self.prefs["ReduceMotion"] != true
                && date(&q, "WeeklyResetsAt") == date(&self.verified, "WeeklyResetsAt")
            {
                self.previous_week = before.map(|v| (v, now()));
            }
            if same
                && before.is_some_and(|b| b > n)
                && date(&q, "WeeklyResetsAt") == date(&self.verified, "WeeklyResetsAt")
            {
                self.drop_text = format!("↓{}%", before.unwrap() - n);
                self.drop_until = now() + 6000;
            }
        }
        let last = self
            .paths
            .last(q["AccountScope"].as_str())
            .unwrap_or_default();
        if quota::changed(&last, &q) {
            if self
                .paths
                .data
                .join("quota-history.jsonl")
                .metadata()
                .is_ok_and(|m| m.len() >= 16 * 1024 * 1024)
            {
                self.open("maintenance");
                return;
            }
            let _ = self.paths.append(&q);
        }
        self.verified = q.clone();
        self.quota = q;
        self.failed = false;
    }
    fn update(&mut self, h: HWND) {
        while let Ok(event) = self.rx.try_recv() {
            match event {
                Event::Started(pid) => self.started(pid),
                Event::LaunchFailed => self.launch_failed(h),
                Event::Panel(message) => self.panel_message(h, message),
                Event::Closed(code) => self.panel_closed(h, code),
                Event::Quota(_) if self.host.is_some() => self.busy = false,
                Event::Tasks(observation) => {
                    self.reading = false;
                    let Some((items, done)) = observation else {
                        self.tasks.retain(|task| now() - task.start < 300000);
                        continue;
                    };
                    if !self.expanded
                        && !self.hidden
                        && self.prefs["ReduceMotion"] != true
                        && items.iter().any(|item| {
                            self.tasks.iter().any(|t| {
                                t.start == item.start
                                    && t.id == item.id
                                    && t.total > 0
                                    && t.total != item.total
                            })
                        })
                    {
                        self.previous_tasks = std::mem::take(&mut self.tasks);
                        self.roll_start = now();
                    }
                    self.tasks = items;
                    self.scroll = self.scroll.min(self.tasks.len().saturating_sub(3));
                    if done
                        && self.host.is_none()
                        && !self.muted
                        && self.prefs["ReceiptEnabled"] != false
                        && (!self.hidden
                            || self.prefs["ReceiptHideWithWidget"] == false
                            || self.prefs["ReceiptSeconds"] == 0)
                    {
                        self.open("event")
                    }
                    if self.tasks.is_empty() {
                        self.muted = false
                    }
                }
                Event::Quota(result) => {
                    self.spinning = None;
                    self.busy = false;
                    self.next = now() + 60000;
                    match result {
                        quota::Readout::Fresh(q) => self.observed(q),
                        quota::Readout::Register => self.open("register"),
                        quota::Readout::Unavailable(scope) => {
                            if let Some(scope) = scope {
                                if self.quota["AccountScope"] != scope {
                                    self.quota = self.paths.last(Some(&scope)).unwrap_or_default();
                                    self.verified = Value::Null;
                                }
                            }
                            self.failed = true;
                            self.next = now() + 15000;
                        }
                    }
                }
            }
        }
    }
}
pub fn run() -> Option<i32> {
    let paths = Paths::resolve()?;
    let exe = env::current_exe().ok()?;
    let settings = paths.read("settings.json");
    if settings["FollowCodex"] == true && settings["StartWithWindows"] != true {
        let _ = Command::new(exe.with_file_name("CodexGuardian.Watcher.exe"))
            .creation_flags(CREATE_NO_WINDOW)
            .spawn();
    }
    let mut first = env::args_os().find_map(|s| match s.to_str()? {
        "--dashboard" => Some("dashboard"),
        "--settings" => Some("settings"),
        "--quick" => Some("quick"),
        _ => None,
    });
    let mut state = State::new(paths, false, Value::Null, false, false);
    state.mode = first.take();
    unsafe {
        window::run(state)?;
    }
    Some(0)
}
