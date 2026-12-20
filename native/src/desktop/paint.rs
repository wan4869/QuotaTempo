use super::*;
use std::mem::size_of;
pub(super) struct Canvas {
    pub dc: HDC,
    bmp: HBITMAP,
    old: HGDIOBJ,
    bits: *mut u32,
    width: i32,
    height: i32,
    scale: f64,
}
impl Drop for Canvas {
    fn drop(&mut self) {
        unsafe {
            SelectObject(self.dc, self.old);
            DeleteObject(self.bmp);
            DeleteDC(self.dc);
        }
    }
}
fn color(c: u32) -> u32 {
    (c & 0xff00) | ((c >> 16) & 255) | ((c & 255) << 16)
}
impl Canvas {
    pub unsafe fn new(width: i32, height: i32, scale: f64) -> Option<Self> {
        let info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: width,
                biHeight: -height,
                biPlanes: 1,
                biBitCount: 32,
                ..Default::default()
            },
            ..Default::default()
        };
        let mut bits = null_mut();
        let dc = CreateCompatibleDC(null_mut());
        if dc.is_null() {
            return None;
        }
        let bmp = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &mut bits, null_mut(), 0);
        if bmp.is_null() {
            DeleteDC(dc);
            return None;
        }
        let old = SelectObject(dc, bmp);
        SetBkMode(dc, TRANSPARENT as i32);
        Some(Self {
            dc,
            bmp,
            old,
            bits: bits.cast(),
            width,
            height,
            scale,
        })
    }
    fn px(&self, n: i32) -> i32 {
        (n as f64 * self.scale).round() as i32
    }
    unsafe fn rect(&self, x: i32, y: i32, width: i32, height: i32, c: u32) {
        let brush = CreateSolidBrush(color(c));
        FillRect(
            self.dc,
            &RECT {
                left: self.px(x),
                top: self.px(y),
                right: self.px(x + width),
                bottom: self.px(y + height),
            },
            brush,
        );
        DeleteObject(brush);
    }
    #[allow(clippy::too_many_arguments)]
    unsafe fn text(
        &self,
        s: &str,
        x: i32,
        y: i32,
        width: i32,
        size: i32,
        bold: bool,
        right: bool,
        c: u32,
    ) -> i32 {
        let mut rect = RECT {
            left: self.px(x),
            top: self.px(y),
            right: self.px(x + width),
            bottom: self.px(y + size + 5),
        };
        let f = CreateFontW(
            -self.px(size),
            0,
            0,
            0,
            if bold {
                if size > 16 {
                    700
                } else if s.is_ascii() {
                    400
                } else {
                    600
                }
            } else {
                400
            },
            0,
            0,
            0,
            DEFAULT_CHARSET as u32,
            0,
            0,
            ANTIALIASED_QUALITY as u32,
            0,
            if s.is_ascii() {
                if bold && size <= 16 {
                    w!("Segoe UI Semibold")
                } else {
                    w!("Segoe UI")
                }
            } else {
                w!("Microsoft YaHei UI")
            },
        );
        let old = SelectObject(self.dc, f);
        SetTextColor(self.dc, color(c));
        let text = wide(s);
        let mut extent = SIZE::default();
        GetTextExtentPoint32W(self.dc, text.as_ptr(), text.len() as i32 - 1, &mut extent);
        // Improve contrast on small, grayscale Segoe UI digits at 96 DPI.
        let passes = if bold && s.is_ascii() && size <= 13 && self.scale <= 1.25 {
            2
        } else {
            1
        };
        for _ in 0..passes {
            DrawTextW(
                self.dc,
                text.as_ptr(),
                -1,
                &mut rect,
                DT_SINGLELINE
                    | DT_NOPREFIX
                    | DT_END_ELLIPSIS
                    | DT_VCENTER
                    | if right { DT_RIGHT } else { 0 },
            );
        }
        SelectObject(self.dc, old);
        DeleteObject(f);
        (extent.cx as f64 / self.scale).round() as i32
    }
    unsafe fn pixel(&self, x: i32, y: i32, c: u32, alpha: f64) {
        if x < 0 || x >= self.width || y < 0 || y >= self.height {
            return;
        }
        let dst = self.bits.add((y * self.width + x) as usize);
        let a = (alpha.clamp(0., 1.) * 256.) as u32;
        let blend = |shift: u32| {
            ((((c >> shift) & 255) * a + ((*dst >> shift) & 255) * (256 - a)) >> 8) << shift
        };
        *dst = blend(0) | blend(8) | blend(16);
    }
    unsafe fn action(&self, x: i32, y: i32, index: i32, fg: u32, bg: Option<u32>, angle: f64) {
        let d = self.scale;
        let (sin, cos) = angle.sin_cos();
        let line = |x: f64, y: f64, ax: f64, ay: f64, bx: f64, by: f64| {
            let (dx, dy) = (bx - ax, by - ay);
            let t = (((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy)).clamp(0., 1.);
            (x - ax - dx * t).hypot(y - ay - dy * t)
        };
        for j in self.px(y - 14)..self.px(y + 14) {
            for i in self.px(x - 14)..self.px(x + 14) {
                let u = (i as f64 + 0.5) / d - x as f64;
                let v = (j as f64 + 0.5) / d - y as f64;
                if let Some(c) = bg {
                    self.pixel(i, j, c, (13. - u.hypot(v)) * d + 0.5)
                }
                let (distance, half) = match index {
                    1 => {
                        let (u, v) = (u * cos + v * sin, v * cos - u * sin);
                        let (u, v) = if v < 0. { (-u, -v) } else { (u, v) };
                        let arc = if u < 0. || v > 2. {
                            (u.hypot(v - 1.) - 6.).abs()
                        } else {
                            10.
                        };
                        (
                            arc.min(line(u, v, -6., 0., -6., 3.8))
                                .min(line(u, v, -6., 0., -2.4, 0.)),
                            0.6,
                        )
                    }
                    2 => (line(u, v, -5., 0., 5., 0.), 0.65),
                    _ => (line(u.abs(), v, 0., 2.3, 5., -2.7), 0.85),
                };
                self.pixel(i, j, fg, (half - distance) * d + 0.5)
            }
        }
    }
    unsafe fn finish(&self, border: u32) {
        GdiFlush();
        let r = 13. * self.scale;
        for y in 0..self.height {
            for x in 0..self.width {
                let p = self.bits.add((y * self.width + x) as usize);
                let dx = r - x.min(self.width - 1 - x) as f64 - 0.5;
                let dy = r - y.min(self.height - 1 - y) as f64 - 0.5;
                if dx < 0. && dy < 0. {
                    *p |= 0xff000000;
                    continue;
                }
                let depth = r - dx.max(0.).hypot(dy.max(0.));
                self.pixel(x, y, border, self.scale + 0.5 - depth);
                let alpha = ((depth + 0.5).clamp(0., 1.) * 255.) as u32;
                let premul = |shift: u32| (((*p >> shift) & 255) * alpha / 255) << shift;
                *p = (alpha << 24) | premul(16) | premul(8) | premul(0);
            }
        }
    }
    unsafe fn widget(&self, s: &State) {
        let (w, h, header) = s.layout();
        let at = now();
        let pick = |a, b| if s.dark { b } else { a };
        let ink = pick(0x202733, 0xf5f5f5);
        let muted = pick(0x5b6c78, 0xaebec9);
        let gray = 0x878e97;
        let accent = pick(0x415ee7, 0x9cb5ff);
        if s.hidden {
            let edge = s.edge();
            let grip = if s.hover != 0 { 0xbb } else { 0x48 };
            for y in 0..self.height {
                for x in 0..self.width {
                    let (x1, y1) = (x as f64 / self.scale, y as f64 / self.scale);
                    let inside = match edge {
                        0 => x1 < 3.,
                        1 => x1 >= 11.,
                        2 => y1 < 3.,
                        _ => y1 >= 11.,
                    } && (11.0..41.0).contains(&x1.max(y1));
                    let a = if inside { grip } else { 1 };
                    *self.bits.add((y * self.width + x) as usize) =
                        (a << 24) | ((a / 2) * 0x010101);
                }
            }
            return;
        }
        self.rect(0, 0, w, h, pick(0xffffff, 0x242830));
        let q = &s.quota;
        let idle = s.tasks.is_empty();
        let dy = if idle { -4 } else { 0 };
        let weekly = pct(q, "WeeklyRemainingPercent");
        let credit = q["ExtraCredits"]["Balance"]
            .as_f64()
            .filter(|v| *v > 0. && weekly == Some(0));
        let mut label = credit
            .map(|n| {
                format!("{n:.2}")
                    .trim_end_matches('0')
                    .trim_end_matches('.')
                    .to_owned()
            })
            .unwrap_or_else(|| percent(weekly));
        if let (Some(week), Some((from, start))) = (weekly, s.previous_week) {
            if at - start < 900 && credit.is_none() {
                label = format!("{:.1}%", interpolate(from as f64, week as f64, at - start))
            }
        }
        let stale = s.stale();
        let c = if credit.is_some() {
            0x16967b
        } else if stale {
            gray
        } else if weekly.is_some_and(|n| n <= 10) {
            0xd04242
        } else {
            ink
        };
        let size = if label.len() > 8 { 18 } else { 21 };
        let x = 21 + self.text(&label, 13, 9 + dy, 110, size, true, false, c);
        let (status, col) = if stale {
            ("离线", gray)
        } else if idle {
            ("空闲", ink)
        } else {
            ("工作中", pick(0x2e8b57, 0x00fa9a))
        };
        let x = if credit.is_some() {
            x + 6
                + self.text(
                    if idle { "积分" } else { "积分余额" },
                    x,
                    14 + dy,
                    50,
                    11,
                    false,
                    false,
                    muted,
                )
        } else {
            x
        };
        let x = x + 8 + self.text(status, x, 14 + dy, 42, 11, false, false, col);
        if at < s.drop_until {
            self.text(
                &s.drop_text,
                x,
                14 + dy,
                (w - x - 104).max(1),
                11,
                true,
                false,
                0xff8c00,
            );
        }
        let reset = date(q, "WeeklyResetsAt")
            .map(|r| format!("{}后重置", remaining(r, at)))
            .unwrap_or_else(|| "等待 Codex 额度数据".into());
        self.text(
            &reset,
            13,
            if idle { 30 } else { 40 },
            w - 114,
            11,
            false,
            false,
            muted,
        );
        if !quota::pro(q) {
            let y = header - 23;
            let n = pct(q, "FiveHourRemainingPercent");
            self.text("5 小时剩余", 13, y, 65, 11, false, false, muted);
            self.text(
                &percent(n),
                77,
                y - 2,
                70,
                14,
                true,
                false,
                if stale {
                    gray
                } else {
                    match n {
                        Some(0..=10) => 0xd04242,
                        Some(11..=30) => 0xb47e18,
                        _ => ink,
                    }
                },
            );
        }
        for (i, offset) in [89, 58, 25].into_iter().enumerate() {
            let id = (i + 1) as i32;
            let hot = s.hover == id;
            let bg = if hot {
                Some(pick(0xdce5ff, 0x444d60))
            } else if id == 3 {
                Some(pick(0xedf1f9, 0x303833))
            } else {
                None
            };
            GdiFlush();
            self.action(
                w - offset,
                header / 2 + if idle { 0 } else { 2 },
                id,
                if hot {
                    accent
                } else if id == 1 && s.busy {
                    gray
                } else {
                    ink
                },
                bg,
                s.spinning.map_or(0., |start| {
                    (at - start) as f64 * std::f64::consts::TAU / 850.
                }),
            );
        }
        if !idle {
            self.rect(0, header + 1, w, 1, pick(0xe2e7ef, 0x394354))
        }
        for (i, t) in s.tasks.iter().skip(s.scroll).take(3).enumerate() {
            let y = header + 8 + i as i32 * 50;
            let amount = if t.total > 0 {
                format!("{} Token", compact(s.rolling(t, at), &s.prefs))
            } else {
                "等待记录".into()
            };
            let hit = t
                .hit()
                .map(|n| format!("{n:.0}%"))
                .unwrap_or_else(|| "—".into());
            let rate = t
                .rate
                .map(|n| format!("{n:.1}"))
                .unwrap_or_else(|| "—".into());
            self.text(&t.name, 13, y, w - 92, 12, true, false, pick(0x202124, ink));
            self.text(&t.elapsed(at), w - 80, y, 67, 12, true, true, muted);
            let used = {
                let col = pick(0x414b5e, 0xdae1d6);
                let suffix = self.text(
                    &format!("· 缓存 {hit}"),
                    w - 120,
                    y + 20,
                    107,
                    13,
                    false,
                    true,
                    col,
                );
                let n = self.text(
                    &format!("{rate} /s"),
                    w - 180,
                    y + 20,
                    162 - suffix,
                    13,
                    true,
                    true,
                    col,
                );
                suffix + 5 + n
            };
            self.text(&amount, 13, y + 21, w - 33 - used, 12, true, false, accent);
            self.rect(13, y + 43, w - 26, 3, 0xedefe8);
            self.rect(
                13,
                y + 43,
                ((w - 26) as f64 * t.hit().unwrap_or(0.) / 100.).round() as i32,
                3,
                0x8293b7,
            );
        }
        if s.tasks.len() > 3 {
            self.rect(
                w - 7,
                header + 8 + 150 * s.scroll as i32 / s.tasks.len() as i32,
                3,
                (450 / s.tasks.len() as i32).max(5),
                0xaebec9,
            )
        }
        self.finish(pick(0xc5cdd8, 0x566172))
    }
    pub unsafe fn show(hwnd: HWND, s: &State, dest: HDC) {
        let (w, h, _) = s.layout();
        let size = SIZE {
            cx: s.px(w),
            cy: s.px(h),
        };
        let Some(surface) = Self::new(size.cx, size.cy, s.dpi) else {
            return;
        };
        surface.widget(s);
        if !dest.is_null() {
            BitBlt(dest, 0, 0, size.cx, size.cy, surface.dc, 0, 0, SRCCOPY);
            return;
        }
        let blend = BLENDFUNCTION {
            BlendOp: AC_SRC_OVER as u8,
            BlendFlags: 0,
            SourceConstantAlpha: 255,
            AlphaFormat: AC_SRC_ALPHA as u8,
        };
        UpdateLayeredWindow(
            hwnd,
            null_mut(),
            null(),
            &size,
            surface.dc,
            &POINT::default(),
            0,
            &blend,
            ULW_ALPHA,
        );
    }
    pub unsafe fn icon(style: &str, quota: Option<i64>, time: i64, c: u32, stale: bool) -> HICON {
        let Some(pic) = Self::new(32, 32, 1.) else {
            return null_mut();
        };
        pic.rect(0, 0, 32, 32, 0);
        GdiFlush();
        if style == "Percent" {
            let label = quota.map(|n| n.to_string()).unwrap_or_else(|| "?".into());
            let sz = if label.len() == 3 { 13 } else { 16 };
            pic.text(
                &label,
                16 - label.len() as i32 * sz / 3,
                5,
                30,
                sz,
                true,
                false,
                c,
            );
            GdiFlush();
        }
        for j in 0i32..32 {
            for i in 0..32 {
                let x = i as f64 - 15.5;
                let y = j as f64 - 15.5;
                let d = x.hypot(y);
                for (radius, n, bar) in [(13., quota.unwrap_or(0), 11), (6., time, 22)] {
                    let (dist, value) = match style {
                        "Percent" => continue,
                        "Bars" if (4..=28).contains(&i) => {
                            ((j - bar).abs() as f64, 100. * (i - 4) as f64 / 24.)
                        }
                        "Bars" => continue,
                        _ => (
                            (d - radius).abs(),
                            x.atan2(-y).rem_euclid(std::f64::consts::TAU) * 100.
                                / std::f64::consts::TAU,
                        ),
                    };
                    pic.pixel(i, j, if value < n as f64 { c } else { 0x7d8c96 }, 2. - dist)
                }
                if stale && (x - 11.).hypot(y - 11.) <= 4. {
                    pic.pixel(i, j, 0xff8c00, 1.)
                }
                let p = pic.bits.add((j * 32 + i) as usize);
                if *p != 0 {
                    *p |= 0xff000000
                }
            }
        }
        let mask = CreateBitmap(32, 32, 1, 1, [0u8; 128].as_ptr().cast());
        let icon = CreateIconIndirect(&ICONINFO {
            fIcon: 1,
            hbmColor: pic.bmp,
            hbmMask: mask,
            ..Default::default()
        });
        DeleteObject(mask);
        icon
    }
}
