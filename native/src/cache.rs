//! v10 session cache decoder. All references are local to one decompressed file.
//! Unsupported shapes return a miss to the compatibility reader. No disk writes.
use flate2::read::GzDecoder;
use serde::Deserialize;
use serde_json::value::RawValue;
use std::{borrow::Cow, collections::HashMap, io::Read, slice};

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct File<'a> {
    codex_home: String,
    #[serde(borrow)]
    data: Data<'a>,
}
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Data<'a> {
    length: i64,
    modified: &'a RawValue,
    since: &'a RawValue,
    #[serde(borrow)]
    rows: Vec<Row<'a>>,
    id: String,
    running: bool,
    activity_at: &'a RawValue,
    sessions: &'a RawValue,
    quotas: &'a RawValue,
    context: Option<&'a RawValue>,
    selection: Option<&'a RawValue>,
}
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Row<'a> {
    timestamp: &'a RawValue,
    #[serde(borrow)]
    session_id: Cow<'a, str>,
    #[serde(borrow)]
    task_label: Cow<'a, str>,
    #[serde(borrow)]
    model: Cow<'a, str>,
    #[serde(borrow)]
    effort: Cow<'a, str>,
    #[serde(borrow)]
    response_id: Cow<'a, str>,
    usage: Usage,
    turn_id: Option<String>,
    record_ordinal: Option<i64>,
    input_context_tokens: Option<i64>,
    model_context_window: Option<i64>,
    root_turn_id: Option<String>,
    service_tier: Option<String>,
    requested_model: Option<String>,
    returned_model: Option<String>,
}
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Usage {
    input_tokens: i64,
    cached_input_tokens: i64,
    cache_write_input_tokens: i64,
    output_tokens: i64,
    reasoning_output_tokens: i64,
    total_tokens: i64,
}
#[derive(Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Window<'a> {
    used_percent: i32,
    window_minutes: i32,
    resets_at: &'a str,
}
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Bucket<'a> {
    #[serde(borrow)]
    id: Cow<'a, str>,
    #[serde(borrow)]
    name: Cow<'a, str>,
    windows: [Window<'a>; 1],
    plan_type: Option<String>,
    observed_at: &'a str,
}
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Quota<'a> {
    captured_at: &'a str,
    #[serde(borrow)]
    source: Cow<'a, str>,
    weekly: Window<'a>,
    freshness: i32,
    plan_type: Option<String>,
    weekly_captured_at: &'a str,
    #[serde(borrow)]
    buckets: [Bucket<'a>; 1],
    reset_credits: [(); 0],
    refresh_failed: bool,
}

// Negative indices introduce new UTF-8 strings, zero means null. Response IDs
// are unique in a session, so they bypass the table.
#[derive(Default)]
struct Pack<'a> {
    bytes: Vec<u8>,
    symbols: HashMap<&'a str, i32>,
}
impl<'a> Pack<'a> {
    fn int(&mut self, n: i32) {
        self.bytes.extend(n.to_le_bytes())
    }
    fn long(&mut self, n: i64) {
        self.bytes.extend(n.to_le_bytes())
    }
    fn text(&mut self, s: &str) {
        self.int(s.len() as i32);
        self.bytes.extend(s.as_bytes())
    }
    fn symbol(&mut self, s: Option<&'a str>) {
        let Some(s) = s else {
            self.int(0);
            return;
        };
        if let Some(&i) = self.symbols.get(s) {
            self.int(i)
        } else {
            let i = self.symbols.len() as i32 + 1;
            self.symbols.insert(s, i);
            self.int(-i);
            self.text(s)
        }
    }
    fn row(&mut self, r: &'a Row) {
        self.text(r.timestamp.get());
        for s in [&*r.session_id, &*r.task_label, &*r.model, &*r.effort] {
            self.symbol(Some(s))
        }
        self.text(&r.response_id);
        let u = &r.usage;
        for n in [
            u.input_tokens,
            u.cached_input_tokens,
            u.cache_write_input_tokens,
            u.output_tokens,
            u.reasoning_output_tokens,
            u.total_tokens,
        ] {
            self.long(n)
        }
        for n in [
            r.record_ordinal,
            r.input_context_tokens,
            r.model_context_window,
        ] {
            self.bytes.push(n.is_some() as u8);
            if let Some(n) = n {
                self.long(n)
            }
        }
        for s in [
            &r.turn_id,
            &r.root_turn_id,
            &r.service_tier,
            &r.requested_model,
            &r.returned_model,
        ] {
            self.symbol(s.as_deref())
        }
    }
    fn weekly(&mut self, q: &'a Quota) -> Option<()> {
        let b = &q.buckets[0];
        if b.windows[0] != q.weekly
            || q.weekly_captured_at != q.captured_at
            || b.observed_at != q.captured_at
            || q.refresh_failed
            || !q.reset_credits.is_empty()
        {
            return None;
        }
        for date in [q.captured_at, q.weekly.resets_at] {
            self.int(date.len() as i32 + 2);
            self.bytes.push(b'"');
            self.bytes.extend(date.as_bytes());
            self.bytes.push(b'"');
        }
        self.int(q.weekly.used_percent);
        self.int(q.weekly.window_minutes);
        self.int(q.freshness);
        for s in [
            Some(&*q.source),
            q.plan_type.as_deref(),
            Some(&*b.id),
            Some(&*b.name),
            b.plan_type.as_deref(),
        ] {
            self.symbol(s)
        }
        Some(())
    }
}
fn decode(input: &[u8], include_quota: bool) -> Option<Vec<u8>> {
    let mut json = Vec::new();
    // Very large or unusual files go through the streaming compatibility path.
    const LIMIT: u64 = 64 * 1024 * 1024;
    GzDecoder::new(input)
        .take(LIMIT)
        .read_to_end(&mut json)
        .ok()?;
    if json.len() == LIMIT as usize {
        return None;
    }
    let file: File = serde_json::from_slice(&json).ok()?;
    let d = file.data;
    let quotas: Vec<Quota> = if include_quota {
        serde_json::from_str(d.quotas.get()).ok()?
    } else {
        vec![]
    };
    let mut out = Pack::default();
    out.int(1);
    out.text(&file.codex_home);
    out.long(d.length);
    out.text(d.modified.get());
    out.text(d.since.get());
    out.text(&d.id);
    out.int(d.running as i32);
    out.text(d.activity_at.get());
    out.text(d.sessions.get());
    for v in [d.context, d.selection] {
        out.text(v.map_or("null", RawValue::get))
    }
    out.int(d.rows.len() as i32);
    for r in &d.rows {
        out.row(r)
    }
    out.int(quotas.len() as i32);
    for q in &quotas {
        out.weekly(q)?
    }
    Some(out.bytes)
}

// SAFETY: callers pin a read-only input slice for this call, provide writable
// length storage, and release the returned slice exactly once with quota_free.
#[no_mangle]
unsafe extern "C" fn quota_decode(
    src: *const u8,
    len: usize,
    include: i32,
    size: *mut usize,
) -> *mut u8 {
    if src.is_null() || size.is_null() {
        return std::ptr::null_mut();
    }
    let input = slice::from_raw_parts(src, len);
    match std::panic::catch_unwind(|| decode(input, include != 0)) {
        Ok(Some(bytes)) => {
            *size = bytes.len();
            Box::into_raw(bytes.into_boxed_slice()).cast()
        }
        _ => std::ptr::null_mut(),
    }
}
#[no_mangle]
unsafe extern "C" fn quota_free(ptr: *mut u8, size: usize) {
    if !ptr.is_null() {
        drop(Box::from_raw(std::ptr::slice_from_raw_parts_mut(ptr, size)))
    }
}
#[test]
fn rejects_invalid_gzip() {
    assert!(decode(&[0, 1, 2, 3], true).is_none())
}
