//! Streaming reader for the current turn. Do not retain prompt or tool output.
use super::data::*;
use serde_json::Value;
use std::{
    collections::HashMap,
    fs::{self, File},
    io::{self, BufRead, BufReader, Read, Seek, SeekFrom},
    path::{Path, PathBuf},
};
#[path = "index.rs"]
mod index;
#[derive(Clone, Debug, Default)]
pub struct Task {
    pub id: String,
    pub name: String,
    pub start: i64,
    pub total: u64,
    pub input: u64,
    pub cached: u64,
    pub rate: Option<f64>,
    pub model: String,
}
impl Task {
    pub fn elapsed(&self, ms: i64) -> String {
        let sec = (ms - self.start).max(0) / 1000;
        let mut text = format!("{:02}:{:02}", sec / 60 % 60, sec % 60);
        if sec >= 3600 {
            text = format!("{}:{text}", sec / 3600)
        }
        text
    }
    pub fn hit(&self) -> Option<f64> {
        (self.input > 0).then(|| (100. * self.cached as f64 / self.input as f64).min(100.))
    }
}
#[derive(Default)]
struct Turn {
    task: Task,
    turn: String,
    root: String,
    end: i64,
    last: i64,
    wait: i64,
    waiting: HashMap<String, i64>,
    native: bool,
    output: u64,
    last_sum: u64,
    waiting_since: i64,
    requested: String,
    mismatch: i64,
}
impl Turn {
    fn event(&mut self, line: &[u8]) {
        let Ok(v) = serde_json::from_slice::<Value>(line) else {
            return;
        };
        let Some(t) = date(&v, "timestamp") else {
            return;
        };
        let p = &v["payload"];
        let kind = p["type"].as_str().or(v["type"].as_str()).unwrap_or("");
        if matches!(
            kind,
            "task_started"
                | "item_completed"
                | "token_count"
                | "token_usage_record"
                | "function_call"
                | "custom_tool_call"
                | "function_call_output"
                | "custom_tool_call_output"
        ) {
            self.last = t;
        }
        if v["type"] == "turn_context" {
            self.requested = p["model"].as_str().unwrap_or_default().into();
        }
        let response = if p["response"].is_object() {
            &p["response"]
        } else {
            p
        };
        if response["object"] == "response"
            || v["type"] == "response.completed"
            || v["type"] == "response.created"
        {
            if let Some(model) = response["model"].as_str() {
                if !matches!(
                    self.requested.as_str(),
                    "" | "auto" | "unknown" | "codex-auto" | "codex-auto-review"
                ) && model != "codex-auto-review"
                    && !model.starts_with(&self.requested)
                {
                    self.mismatch = t;
                }
            }
        }
        match kind {
            "task_started" => {
                *self = Self::default();
                self.last = t;
                self.task.start = date(p, "started_at").unwrap_or(t);
                self.turn = p["turn_id"].as_str().unwrap_or("").into();
                self.root = p["root_turn_id"].as_str().unwrap_or("").into();
            }
            "task_complete" | "turn_aborted" | "task_failed" => self.end = t,
            "function_call" | "custom_tool_call" => {
                if let Some(id) = p["call_id"].as_str() {
                    if self.waiting.is_empty() {
                        self.waiting_since = t
                    }
                    self.waiting.insert(id.into(), t);
                }
            }
            "function_call_output" | "custom_tool_call_output" => {
                if self
                    .waiting
                    .remove(p["call_id"].as_str().unwrap_or(""))
                    .is_some()
                    && self.waiting.is_empty()
                {
                    self.wait += (t - self.waiting_since).max(0)
                }
            }
            "token_usage_record" | "token_count" if self.task.start > 0 => {
                let u = if kind == "token_usage_record" {
                    if !self.turn.is_empty()
                        && p["turn_id"].is_string()
                        && p["turn_id"] != self.turn
                    {
                        return;
                    }
                    self.task.model = p["model"].as_str().unwrap_or("").into();
                    if !self.native || p["turn_token_usage"].is_object() {
                        self.task.total = 0;
                        self.task.input = 0;
                        self.task.cached = 0;
                        self.output = 0;
                    }
                    self.native = true;
                    if p["turn_token_usage"].is_object() {
                        &p["turn_token_usage"]
                    } else {
                        &p["usage"]
                    }
                } else {
                    if self.native {
                        return;
                    }
                    let info = &p["info"];
                    let sum = info["total_token_usage"]["total_tokens"]
                        .as_u64()
                        .unwrap_or(0);
                    if sum > 0 && sum == self.last_sum {
                        return;
                    }
                    self.last_sum = sum;
                    &info["last_token_usage"]
                };
                let Some(total) = u["total_tokens"].as_u64() else {
                    return;
                };
                self.task.total += total;
                self.task.input += u["input_tokens"].as_u64().unwrap_or(0);
                self.task.cached += u["cached_input_tokens"].as_u64().unwrap_or(0);
                self.output += u["output_tokens"].as_u64().unwrap_or(0);
                let duration = t - self.task.start - self.wait;
                self.task.rate = (duration > 0
                    && self.output > 0
                    && self.task.input + self.output == self.task.total)
                    .then(|| self.output as f64 * 1000. / duration as f64);
            }
            _ => {}
        }
    }
}
// Search backwards in fixed-size pages. The marker must be part of an
// event envelope so a quoted JSON example in a user message is harmless.
fn start_offset(file: &mut File, mut end: u64) -> io::Result<u64> {
    let mut page = vec![0u8; 65536 + 512];
    let mut extra = 0;
    while end > 0 {
        let n = end.min(65536) as usize;
        end -= n as u64;
        file.seek(SeekFrom::Start(end))?;
        file.read_exact(&mut page[..n])?;
        let part = &page[..n + extra];
        let mut offset = part.len() + 1;
        for line in part.rsplit(|b| *b == 10) {
            offset -= line.len() + 1;
            if offset >= n || line.len() < 60 || !line.starts_with(b"{") {
                continue;
            }
            let prefix = String::from_utf8_lossy(&line[..line.len().min(256)]);
            if prefix.contains("\"event_msg\"") && prefix.contains("\"task_started\"") {
                return Ok(end + offset as u64);
            }
        }
        extra = n.min(512);
        page.copy_within(..extra, 65536);
    }
    Ok(0)
}
#[derive(Default)]
struct Tail {
    offset: u64,
    turn: Turn,
}
impl Tail {
    fn poll(&mut self, path: &Path, since: i64) -> io::Result<bool> {
        let mut file = File::open(path)?;
        let len = file.metadata()?.len();
        if self.offset == len && len > 0 {
            return Ok(false);
        }
        if len == 0 {
            *self = Self::default();
            return Ok(false);
        }
        if self.offset == 0 || self.offset > len {
            self.offset = start_offset(&mut file, len)?;
            self.turn = Turn::default();
        }
        file.seek(SeekFrom::Start(self.offset))?;
        let mut input = BufReader::with_capacity(32768, file.take(len - self.offset));
        let mut line = Vec::new();
        let mut finished = false;
        loop {
            line.clear();
            let mut size = 0;
            loop {
                let bytes = input.fill_buf()?;
                if bytes.is_empty() {
                    return Ok(finished);
                }
                let newline = bytes.iter().position(|c| *c == 10);
                let n = newline.map_or(bytes.len(), |i| i + 1);
                if size + n <= 65536 {
                    line.extend_from_slice(&bytes[..n])
                }
                input.consume(n);
                size += n;
                if newline.is_some() {
                    break;
                }
            }
            self.offset += size as u64;
            if size > 65536 {
                continue;
            }
            let old = self.turn.end;
            let mismatch = self.turn.mismatch;
            self.turn.event(&line);
            finished |= self.turn.end > old && self.turn.end >= since
                || self.turn.mismatch > mismatch && self.turn.mismatch >= since;
        }
    }
}
#[derive(Default)]
pub struct Reader {
    tails: HashMap<PathBuf, Tail>,
}
impl Reader {
    pub fn poll(&mut self, paths: &Paths, since: i64) -> Option<(Vec<Task>, bool)> {
        let db = fs::read_dir(&paths.home)
            .ok()?
            .flatten()
            .filter_map(|d| {
                let name = d.file_name().into_string().ok()?;
                let n = name
                    .strip_prefix("state_")?
                    .strip_suffix(".sqlite")?
                    .parse::<u32>()
                    .ok()?;
                Some((n, d.path()))
            })
            .max_by_key(|item| item.0)?
            .1;
        let recent = index::recent(&db)?;
        let mut active = vec![];
        let mut children = vec![];
        let mut finished = false;
        self.tails
            .retain(|path, _| recent.iter().any(|r| &r.2 == path));
        for (id, title, path, child) in recent {
            let tail = self.tails.entry(path.clone()).or_default();
            let Ok(done) = tail.poll(&path, since) else {
                continue;
            };
            let t = &tail.turn;
            if t.task.start == 0 {
                continue;
            }
            if child {
                children.push((t.root.clone(), t.task.clone()));
                continue;
            }
            finished |= done;
            if t.end == 0 && t.last >= now() - 300000 {
                let mut task = t.task.clone();
                task.id = id;
                task.name = title;
                active.push((t.turn.clone(), task))
            }
        }
        for (root, child) in children {
            if root.is_empty() {
                continue;
            }
            if let Some((_, t)) = active.iter_mut().find(|(id, _)| *id == root) {
                t.total += child.total;
                t.cached += child.cached;
                t.input += child.input;
            }
        }
        active.sort_by_key(|(_, t)| t.start);
        Some((active.into_iter().map(|(_, t)| t).collect(), finished))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn concurrent_tool_wait_is_a_union() {
        let mut t = Turn::default();
        for (sec, kind, call) in [
            (0, "task_started", ""),
            (1, "function_call", "a"),
            (3, "function_call", "b"),
            (5, "function_call_output", "a"),
            (7, "function_call_output", "b"),
        ] {
            let item = serde_json::json!({"timestamp":iso(1000+sec*1000),"payload":{"type":kind,"call_id":call}});
            t.event(item.to_string().as_bytes());
        }
        assert_eq!(t.wait, 6000);
    }
    #[test]
    fn partial_record_and_large_tool_output() {
        let path =
            std::env::temp_dir().join(format!("quota-tempo-tail-{}-{}", std::process::id(), now()));
        let mut tail = Tail::default();
        use std::io::Write;
        let mut f = File::create_new(&path).unwrap();
        writeln!(f,r#"{{"timestamp":"2025-01-01T00:00:00Z","type":"event_msg","payload":{{"type":"task_started","turn_id":"a"}}}}"#).unwrap();
        writeln!(f, "{}", "x".repeat(200000)).unwrap();
        write!(f,r#"{{"timestamp":"2025-01-01T00:00:10Z","type":"event_msg","payload":{{"type":"task_complete"}}"#).unwrap();
        assert!(!tail.poll(&path, 0).unwrap());
        assert_eq!(tail.turn.turn, "a");
        writeln!(f, "}}").unwrap();
        assert!(tail.poll(&path, 0).unwrap());
        assert!(!tail.poll(&path, 0).unwrap());
        drop(f);
        fs::remove_file(path).unwrap();
    }
    #[test]
    fn turn_isolation() {
        let mut t = Turn::default();
        let start=br#"{"type":"event_msg","timestamp":"2025-01-01T00:00:00Z","payload":{"type":"task_started","turn_id":"a"}}"#;
        t.event(start);
        let count=br#"{"type":"token_usage_record","timestamp":"2025-01-01T00:00:10Z","payload":{"turn_id":"a","turn_token_usage":{"total_tokens":80,"input_tokens":60,"cached_input_tokens":30,"output_tokens":20}}}"#;
        t.event(count);
        t.event(count);
        assert_eq!(t.task.total, 80);
        assert_eq!(t.task.hit(), Some(50.0));
        assert_eq!(t.task.rate, Some(2.0));
        t.event(start);
        assert_eq!(t.task.total, 0);
    }
}
