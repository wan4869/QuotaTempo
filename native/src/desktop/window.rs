use super::*;
use paint::Canvas;
use windows_sys::Win32::UI::Controls::*;
thread_local! {static STATE:RefCell<Option<State>>=const{RefCell::new(None)};}
unsafe fn bounds(h: HWND) -> RECT {
    let mut r = RECT::default();
    GetWindowRect(h, &mut r);
    r
}
unsafe fn monitor(h: HWND) -> MONITORINFOEXW {
    let mut m = MONITORINFOEXW::default();
    m.monitorInfo.cbSize = size_of::<MONITORINFOEXW>() as u32;
    GetMonitorInfoW(
        MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST),
        &mut m.monitorInfo,
    );
    m
}
unsafe fn place(h: HWND, p: POINT) {
    SetWindowPos(h, HWND_TOPMOST, p.x, p.y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
}
unsafe fn cursor() -> POINT {
    let mut p = POINT::default();
    GetCursorPos(&mut p);
    p
}
unsafe fn menu(h: HWND, s: &mut State, tray: bool) {
    let m = CreatePopupMenu();
    let add = |menu, id, label: &str| {
        AppendMenuW(menu, MF_STRING, id, wide(label).as_ptr());
    };
    if tray {
        add(
            m,
            1,
            if s.hidden {
                "显示 QuotaTempo"
            } else {
                "隐藏 QuotaTempo"
            },
        );
        add(m, 2, "打开额度与用量");
        add(m, 3, "设置");
        AppendMenuW(m, MF_SEPARATOR, 0, null());
        add(m, 4, "退出");
    } else {
        let sub = CreatePopupMenu();
        for (n, label) in ["左上角", "右上角", "左下角", "右下角"]
            .into_iter()
            .enumerate()
        {
            let checked = s.edge() == (n % 2) as i32 && s.offset() == (n / 2) as f64;
            AppendMenuW(
                sub,
                MF_STRING | if checked { MF_CHECKED } else { 0 },
                10 + n,
                wide(label).as_ptr(),
            );
        }
        AppendMenuW(
            m,
            MF_POPUP,
            sub as usize,
            w!("快捷吸附（也可拖动到任意边缘）"),
        );
        AppendMenuW(m, MF_SEPARATOR, 0, null());
        add(m, 1, "隐藏小窗（从边缘把手恢复）");
    }
    let p = cursor();
    SetForegroundWindow(h);
    let id = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, p.x, p.y, 0, h, null());
    DestroyMenu(m);
    PostMessageW(h, WM_NULL, 0, 0);
    match id {
        1 => s.toggle(h),
        2 => s.open("dashboard"),
        3 => s.open("settings"),
        4 => s.exit(),
        10..=13 => {
            s.dock["Edge"] = json!(id % 2);
            s.dock["EdgeOffset"] = json!((id - 10) / 2);
            s.position(h, true);
        }
        _ => {}
    }
}
impl State {
    pub(super) unsafe fn position(&mut self, h: HWND, save: bool) {
        let m = monitor(h);
        let a = m.monitorInfo.rcWork;
        let (w, ht, _) = self.layout();
        let pad = if self.hidden { 0 } else { self.px(12) };
        let dx = (a.right - a.left - self.px(w) - pad * 2).max(0);
        let dy = (a.bottom - a.top - self.px(ht) - pad * 2).max(0);
        let edge = self.edge();
        let t = self.offset();
        let x = a.left
            + pad
            + match edge {
                0 => 0,
                1 => dx,
                _ => (dx as f64 * t).round() as i32,
            };
        let y = a.top
            + pad
            + match edge {
                2 => 0,
                3 => dy,
                _ => (dy as f64 * t).round() as i32,
            };
        let to = POINT { x, y };
        if save {
            let name = String::from_utf16_lossy(&m.szDevice)
                .trim_end_matches('\0')
                .to_owned();
            self.dock["Monitor"] = json!(name);
            self.dock["Left"] = json!(x as f64 / self.dpi);
            self.dock["Top"] = json!(y as f64 / self.dpi);
            self.dock["Corner"] = json!(
                (if x > a.left + dx / 2 { 1 } else { 0 })
                    + (if y > a.top + dy / 2 { 2 } else { 0 })
            );
            self.dock["IsCollapsed"] = json!(true);
            self.dock["IsMoveLocked"] = json!(true);
            let _ = self.paths.save_dock(&self.dock);
            if self.prefs["ReduceMotion"] != true {
                let r = bounds(h);
                self.slide = Some((
                    POINT {
                        x: r.left,
                        y: r.top,
                    },
                    to,
                    now(),
                ));
                SetTimer(h, 2, 15, None);
                return;
            }
        }
        self.slide = None;
        place(h, to);
    }
    unsafe fn dock(&mut self, h: HWND, travel: f64) {
        let a = monitor(h).monitorInfo.rcWork;
        let r = bounds(h);
        let distances = [
            r.left - a.left,
            a.right - r.right,
            r.top - a.top,
            a.bottom - r.bottom,
        ]
        .map(i32::abs);
        let mut edge = self.edge() as usize;
        if travel > 135. * self.dpi || distances[edge] >= self.px(120) {
            edge = (0..4).min_by_key(|i| distances[*i]).unwrap()
        }
        let pad = self.px(12);
        let (offset, range) = if edge < 2 {
            (
                r.top - a.top - pad,
                a.bottom - a.top - (r.bottom - r.top) - 2 * pad,
            )
        } else {
            (
                r.left - a.left - pad,
                a.right - a.left - (r.right - r.left) - 2 * pad,
            )
        };
        self.dock["Edge"] = json!(edge);
        self.dock["EdgeOffset"] = json!((offset as f64 / range.max(1) as f64).clamp(0., 1.));
        self.position(h, true)
    }
    unsafe fn toggle(&mut self, h: HWND) {
        if self.host.is_some() {
            self.open("toggle");
            return;
        }
        self.hidden = !self.hidden;
        self.sync_widget(h);
    }
    pub(super) unsafe fn sync_widget(&mut self, h: HWND) {
        self.hover = 0;
        self.near_controls = false;
        if self.hidden {
            self.warm = None;
        }
        self.pressed = 0;
        self.slide = None;
        self.drag = None;
        if GetCapture() == h {
            ReleaseCapture();
        }
        if self.expanded {
            ShowWindow(h, SW_HIDE);
            SetWindowTextW(h, w!("QuotaTempo.Tray"));
            return;
        }
        self.dpi = GetDpiForWindow(h).max(96) as f64 / 96.;
        SetWindowTextW(
            h,
            if self.hidden {
                w!("QuotaTempo · 边缘把手")
            } else {
                w!("QuotaTempo · 悬浮窗")
            },
        );
        self.position(h, false);
        Canvas::show(h, self, null_mut());
        if IsWindowVisible(h) == 0 {
            ShowWindow(h, SW_SHOWNOACTIVATE);
        }
    }
    pub(super) unsafe fn icon(&mut self, h: HWND, remove: bool) {
        let mut info = NOTIFYICONDATAW {
            cbSize: size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: h,
            uID: 1,
            guidItem: windows_sys::core::GUID::from_u128(0x63eb8990_bf6b_4a73_b01f_1674f050aaff),
            uFlags: NIF_GUID | NIF_MESSAGE | NIF_TIP,
            uCallbackMessage: TRAY,
            ..Default::default()
        };
        if remove {
            Shell_NotifyIconW(NIM_DELETE, &info);
            DestroyIcon(self.tray);
            return;
        }
        let at = now();
        let mut choices = vec![];
        let is_pro = quota::pro(&self.quota);
        for b in self.quota["Buckets"].as_array().into_iter().flatten() {
            for w in b["Windows"].as_array().into_iter().flatten() {
                if let (Some(reset), Some(n), Some(min)) = (
                    date(w, "ResetsAt"),
                    pct(w, "RemainingPercent"),
                    w["WindowMinutes"].as_i64(),
                ) {
                    if reset <= at || min <= 0 || is_pro && min == 300 {
                        continue;
                    }
                    let selected = self.prefs["TrayQuota"]
                        == format!("{}:{min}", b["Id"].as_str().unwrap_or_default());
                    choices.push((
                        !selected,
                        n,
                        reset,
                        min,
                        b["Name"].as_str().unwrap_or_default(),
                    ))
                }
            }
        }
        let (n, time, label) = if let Some((_, n, reset, min, name)) = choices.into_iter().min() {
            let name = match min {
                300 => "5小时",
                10080 => "周额度",
                _ => name,
            };
            (
                Some(n),
                ((reset - at) / min / 600).clamp(0, 100),
                format!("QuotaTempo {n}% · {name}\n{}", remaining(reset, at)),
            )
        } else {
            (None, 0, "QuotaTempo · 暂无额度\n点击查看详情".into())
        };
        let stale = self.stale();
        let label = if stale {
            label + " · 数据待更新"
        } else {
            label
        };
        for (slot, c) in info.szTip.iter_mut().take(127).zip(label.encode_utf16()) {
            *slot = c
        }
        let style = self.prefs["TrayIconStyle"].as_str().unwrap_or("Ring");
        let c = if stale {
            0x808080
        } else if n.is_some_and(|v| v <= self.prefs["LowQuotaThreshold"].as_i64().unwrap_or(30)) {
            0xd04242
        } else if n.is_some_and(|v| v < time) {
            0xd18f22
        } else {
            0x16967b
        };
        let key = format!("{style}{n:?}{time}{c}");
        let changed = key != self.icon_key;
        if self.icon_registered && !changed && self.tray_tip == label {
            return;
        }
        if key != self.icon_key {
            let icon = Canvas::icon(style, n, time, c, stale);
            if !icon.is_null() {
                if !self.tray.is_null() {
                    DestroyIcon(self.tray);
                }
                self.tray = icon;
                self.icon_key = key;
            }
        }
        if self.tray.is_null() {
            return;
        }
        info.hIcon = self.tray;
        if !self.icon_registered || changed {
            info.uFlags |= NIF_ICON;
        }
        // Explorer can restart or discard an entry. Never re-add on a missed
        // modification without first trying to update the existing identity.
        let op = if self.icon_registered {
            NIM_MODIFY
        } else {
            NIM_ADD
        };
        self.icon_registered = Shell_NotifyIconW(op, &info) != 0;
        if !self.icon_registered {
            info.uFlags |= NIF_ICON;
            self.icon_registered =
                Shell_NotifyIconW(if op == NIM_ADD { NIM_MODIFY } else { NIM_ADD }, &info) != 0;
        }
        self.tray_tip = label;
    }
    fn hit(&self, x: i32, y: i32) -> i32 {
        if self.hidden {
            return 4;
        }
        let (w, _, head) = self.layout();
        if (y - head / 2 - if self.tasks.is_empty() { 0 } else { 2 }).abs() <= 15 {
            for (id, dx) in [89, 58, 25].into_iter().enumerate() {
                if (w - x - dx).abs() <= 14 {
                    return id as i32 + 1;
                }
            }
        }
        if y >= head + 8 {
            let i = (y - head - 8) / 50 + self.scroll as i32;
            if i < self.tasks.len() as i32 {
                return 10 + i;
            }
        }
        0
    }
    unsafe fn hint(&mut self, h: HWND, id: i32, x: i32, y: i32) {
        let label = match id {
            1 => "刷新额度".into(),
            2 => "隐藏浮窗".into(),
            3 => "展开速览".into(),
            4 => "恢复 QuotaTempo".into(),
            n if n >= 10 => {
                let t = &self.tasks[(n - 10) as usize];
                if (y - self.layout().2 - 8) % 50 < 20 {
                    format!("{}\n双击在 Codex 中打开此任务", t.name)
                } else if x > 248 {
                    format!(
                        "输入 {} · 命中 {}",
                        compact(t.input, &self.prefs),
                        compact(t.cached, &self.prefs)
                    )
                } else if x > 150 {
                    format!(
                        "{}\n主任务已记录输出 Token ÷ 有效时长，扣除已记录工具等待。",
                        t.model
                    )
                } else {
                    "双击在 Codex 中打开此任务".into()
                }
            }
            _ if y > 32 => date(&self.quota, "WeeklyResetsAt")
                .map(|t| iso(t + 28800000)[..19].replace('T', " "))
                .unwrap_or_else(|| "接口未提供周额度".into()),
            _ if self.stale() => "无法读取最新额度，保留上次记录。".into(),
            _ if self.tasks.is_empty() => "空闲".into(),
            _ => format!("{} 个任务正在运行，详情见下方", self.tasks.len()),
        };
        if self.last_tip == label {
            return;
        }
        let mut ti = TTTOOLINFOW {
            cbSize: size_of::<TTTOOLINFOW>() as u32,
            hwnd: h,
            uId: 1,
            uFlags: TTF_SUBCLASS,
            ..Default::default()
        };
        GetClientRect(h, &mut ti.rect);
        SendMessageW(self.tooltip, TTM_DELTOOLW, 0, &ti as *const _ as isize);
        self.tip = wide(&label);
        self.last_tip = label;
        ti.lpszText = self.tip.as_mut_ptr();
        SendMessageW(self.tooltip, TTM_ADDTOOLW, 0, &ti as *const _ as isize);
    }
}
unsafe extern "system" fn wnd(h: HWND, msg: u32, wp: usize, lp: isize) -> isize {
    STATE.with(|slot| {
        let Ok(mut state) = slot.try_borrow_mut() else {
            return DefWindowProcW(h, msg, wp, lp);
        };
        let Some(s) = state.as_mut() else {
            return DefWindowProcW(h, msg, wp, lp);
        };
        let x = (lp as i16 as f64 / s.dpi) as i32;
        let y = ((lp >> 16) as i16 as f64 / s.dpi) as i32;
        match msg {
            WM_TIMER if wp == 4 => {
                // Warm at most once per approach, including the space just
                // outside the widget. Never poll logs or create a second tray.
                if s.host.is_none() && !s.hidden && !s.expanded && s.drag.is_none() {
                    let p = cursor();
                    let r = bounds(h);
                    let margin = s.px(if s.near_controls { 158 } else { 96 });
                    let near = p.x >= r.left - margin && p.x <= r.right + margin
                        && p.y >= r.top - margin && p.y <= r.top + s.px(s.layout().2) + margin;
                    if near && !s.near_controls && s.warm.is_none() {
                        s.warm = Some(s.start_runtime(h));
                        SetTimer(h, 5, 6000, None);
                    }
                    s.near_controls = near;
                }
            }
            WM_TIMER if wp == 5 => {
                KillTimer(h, 5);
                s.warm = None;
            }
            WM_TIMER if wp == 2 => {
                if let Some((start, end, ms)) = s.slide {
                    let t = ((now() - ms) as f64 / 115.).clamp(0., 1.);
                    let d = 1. - (1. - t).powf(2.2);
                    place(
                        h,
                        POINT {
                            x: start.x + ((end.x - start.x) as f64 * d).round() as i32,
                            y: start.y + ((end.y - start.y) as f64 * d).round() as i32,
                        },
                    );
                    if t >= 1. {
                        s.slide = None
                    }
                }
                if s.slide.is_none() {
                    KillTimer(h, 2);
                }
            }
            WM_TIMER if wp == 3 => {
                if !s.hidden && !s.expanded {
                    Canvas::show(h, s, null_mut())
                }
                if s.spinning.is_none()
                    && now() - s.roll_start >= 900
                    && s.previous_week.is_none_or(|(_, t)| now() - t >= 900)
                {
                    KillTimer(h, 3);
                    s.previous_week = None;
                    s.previous_tasks.clear();
                }
            }
            WM_TIMER | UPDATE => {
                let before = s.layout();
                if msg == WM_TIMER {
                    s.tick(h)
                } else {
                    s.update(h);
                    if now() - s.roll_start < 900
                        || s.previous_week.is_some_and(|(_, t)| now() - t < 900)
                    {
                        SetTimer(h, 3, 25, None);
                    }
                }
                if !s.expanded && before != s.layout() && s.drag.is_none() {
                    s.position(h, false)
                }
                if !s.hidden && !s.expanded && msg == UPDATE {
                    Canvas::show(h, s, null_mut())
                }
                if msg == WM_TIMER || before != s.layout() {
                    s.icon(h, false)
                }
            }
            WM_SETTINGCHANGE | WM_DISPLAYCHANGE | WM_DPICHANGED if s.expanded => {}
            WM_SETTINGCHANGE | WM_DISPLAYCHANGE | WM_DPICHANGED => {
                s.dark = dark(&s.prefs);
                s.dpi = GetDpiForWindow(h).max(96) as f64 / 96.;
                s.position(h, false);
                Canvas::show(h, s, null_mut())
            }
            WM_PRINT | WM_PRINTCLIENT => Canvas::show(h, s, wp as HDC),
            WM_PAINT => {
                ValidateRect(h, null());
            }
            WM_LBUTTONDOWN | WM_LBUTTONUP | WM_LBUTTONDBLCLK | WM_MOUSEMOVE | WM_RBUTTONUP
            | WM_MOUSEWHEEL
                if s.expanded => {}
            WM_LBUTTONDOWN | WM_LBUTTONDBLCLK => {
                let id = s.hit(x, y);
                if msg == WM_LBUTTONDBLCLK && id >= 10 {
                    let target = &s.tasks[(id - 10) as usize].id;
                    if target.bytes().all(|b| b.is_ascii_hexdigit() || b == b'-') {
                        ShellExecuteW(
                            h,
                            w!("open"),
                            wide(&format!("codex://threads/{target}")).as_ptr(),
                            null(),
                            null(),
                            SW_SHOWNORMAL,
                        );
                    }
                } else {
                    s.pressed = id;
                    s.slide = None;
                    SetCapture(h);
                    // Start the UI runtime on a deliberate press. Only the
                    // matching release may actually open the panel.
                    if id == 3 {
                        Canvas::show(h, s, null_mut());
                        if GetCapture() == h && s.host.is_none() {
                            if s.warm.is_none() {
                                s.warm = Some(s.start_runtime(h));
                            }
                            SetTimer(h, 5, 6000, None);
                        }
                    }
                    if id == 0 || id >= 10 {
                        s.drag = Some((cursor(), bounds(h)))
                    }
                }
            }
            WM_MOUSEMOVE => {
                if let Some((pt, r)) = s.drag {
                    let p = cursor();
                    let (dx, dy) = (p.x - pt.x, p.y - pt.y);
                    if dx.abs() + dy.abs() > 3 {
                        place(
                            h,
                            POINT {
                                x: r.left + dx,
                                y: r.top + dy,
                            },
                        );
                    }
                } else {
                    let hit = s.hit(x, y);
                    s.hint(h, hit, x, y);
                    if !s.hidden && s.host.is_none() && s.warm.is_none()
                        && y <= s.layout().2 && !s.near_controls
                    {
                        s.near_controls = true;
                        s.warm = Some(s.start_runtime(h));
                        SetTimer(h, 5, 6000, None);
                    }
                    if hit != s.hover {
                        s.hover = hit;
                        Canvas::show(h, s, null_mut());
                        TrackMouseEvent(&mut TRACKMOUSEEVENT {
                            cbSize: size_of::<TRACKMOUSEEVENT>() as u32,
                            dwFlags: TME_LEAVE,
                            hwndTrack: h,
                            dwHoverTime: 0,
                        });
                    }
                    if hit > 0 {
                        SetCursor(LoadCursorW(null_mut(), IDC_HAND));
                    }
                }
            }
            675 => {
                s.hover = 0;
                Canvas::show(h, s, null_mut());
            }
            WM_CAPTURECHANGED => {
                if s.drag.take().is_some() {
                    s.position(h, false)
                }
                if std::mem::take(&mut s.pressed) == 3 {
                    Canvas::show(h, s, null_mut());
                }
            }
            WM_LBUTTONUP => {
                let pressed = s.pressed;
                s.pressed = 0;
                ReleaseCapture();
                if let Some((pt, _)) = s.drag.take() {
                    let p = cursor();
                    let travel = ((p.x - pt.x) as f64).hypot((p.y - pt.y) as f64);
                    if travel > 3. {
                        s.dock(h, travel)
                    }
                } else if s.hit(x, y) == pressed {
                    match pressed {
                        1 => {
                            s.manual_refresh(h);
                            Canvas::show(h, s, null_mut())
                        }
                        2 | 4 => s.toggle(h),
                        3 => s.expand(h),
                        _ => {}
                    }
                }
                if pressed == 3 {
                    Canvas::show(h, s, null_mut());
                }
            }
            WM_MOUSEWHEEL => {
                if (wp >> 16) as i16 > 0 {
                    s.scroll = s.scroll.saturating_sub(1)
                } else {
                    s.scroll = (s.scroll + 1).min(s.tasks.len().saturating_sub(3))
                }
                Canvas::show(h, s, null_mut())
            }
            WM_RBUTTONUP => menu(h, s, false),
            TRAY => match lp as u32 {
                WM_LBUTTONUP => s.toggle(h),
                WM_RBUTTONUP => menu(h, s, true),
                _ => {}
            },
            WM_CLOSE => s.exit(),
            n if n != 0 && n == s.restart => {
                s.icon_registered = false;
                s.icon(h, false)
            }
            _ => return DefWindowProcW(h, msg, wp, lp),
        }
        0
    })
}
pub unsafe fn run(mut s: State) -> Option<State> {
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    let module = GetModuleHandleW(null());
    let class = w!("QuotaTempo.Widget");
    let wc = WNDCLASSW {
        style: CS_DBLCLKS,
        lpfnWndProc: Some(wnd),
        hInstance: module,
        lpszClassName: class,
        hCursor: LoadCursorW(null_mut(), IDC_ARROW),
        ..Default::default()
    };
    RegisterClassW(&wc);
    let h = CreateWindowExW(
        WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
        class,
        if s.hidden {
            w!("QuotaTempo · 边缘把手")
        } else {
            w!("QuotaTempo · 悬浮窗")
        },
        WS_POPUP,
        s.dock["Left"].as_f64().unwrap_or(0.) as i32,
        s.dock["Top"].as_f64().unwrap_or(0.) as i32,
        1,
        1,
        null_mut(),
        null_mut(),
        module,
        null(),
    );
    if h.is_null() {
        return None;
    }
    if let Some(device) = s.dock["Monitor"].as_str() {
        unsafe extern "system" fn locate(
            display: HMONITOR,
            _: HDC,
            _: *mut RECT,
            ctx: isize,
        ) -> i32 {
            let (device, h) = &*(ctx as *const (&str, HWND));
            let mut info = MONITORINFOEXW::default();
            info.monitorInfo.cbSize = size_of::<MONITORINFOEXW>() as u32;
            if GetMonitorInfoW(display, &mut info.monitorInfo) != 0
                && String::from_utf16_lossy(&info.szDevice).trim_end_matches('\0') == *device
            {
                let work = info.monitorInfo.rcWork;
                place(
                    *h,
                    POINT {
                        x: work.left + 16,
                        y: work.top + 16,
                    },
                );
                return 0;
            }
            1
        }
        let ctx = (device, h);
        EnumDisplayMonitors(null_mut(), null(), Some(locate), &ctx as *const _ as isize);
    }
    s.dpi = GetDpiForWindow(h).max(96) as f64 / 96.;
    // Load tooltip controls on the native-only path.
    InitCommonControlsEx(&INITCOMMONCONTROLSEX {
        dwSize: size_of::<INITCOMMONCONTROLSEX>() as u32,
        dwICC: ICC_WIN95_CLASSES,
    });
    s.tooltip = CreateWindowExW(
        WS_EX_TOPMOST,
        TOOLTIPS_CLASSW,
        null(),
        WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX,
        0,
        0,
        0,
        0,
        h,
        null_mut(),
        module,
        null(),
    );
    SendMessageW(s.tooltip, TTM_SETMAXTIPWIDTH, 0, s.px(330) as isize);
    s.position(h, false);
    Canvas::show(h, &s, null_mut());
    ShowWindow(h, SW_SHOWNOACTIVATE);
    s.icon(h, false);
    if s.mode.is_none() {
        s.tick(h);
    }
    s.launch_requested(h);
    STATE.with(|slot| *slot.borrow_mut() = Some(s));
    SetTimer(h, 1, 1000, None);
    SetTimer(h, 4, 100, None);
    let mut msg = MSG::default();
    while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
        STATE.with(|slot| {
            if let Some(state) = slot.borrow_mut().as_mut() {
                state.launch_requested(h);
            }
        });
    }
    let mut s = STATE.with(|slot| slot.take())?;
    s.icon(h, true);
    DestroyWindow(h);
    UnregisterClassW(class, module);
    Some(s)
}
