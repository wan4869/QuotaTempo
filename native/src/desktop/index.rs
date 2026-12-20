use super::super::catalog::*;
use std::{
    ffi::{CStr, CString},
    path::{Path, PathBuf},
};
pub(super) fn recent(path: &Path) -> Option<Vec<(String, String, PathBuf, bool)>> {
    let path = CString::new(path.to_str()?).ok()?;
    let db = Catalog::open(&path)?;
    let q=db.prepare(c"SELECT id,substr(COALESCE(NULLIF(name,''),title),1,256),rollout_path,source,cwd,name FROM threads WHERE archived=0 AND updated_at >= strftime('%s','now')-900 ORDER BY updated_at DESC")?;
    let mut rows = vec![];
    loop {
        match unsafe { sqlite3_step(q.0) } {
            DONE => return Some(rows),
            ROW => {
                let field = |col| unsafe {
                    let s = sqlite3_column_text(q.0, col);
                    if s.is_null() {
                        String::new()
                    } else {
                        CStr::from_ptr(s).to_string_lossy().into_owned()
                    }
                };
                let title = field(1);
                let mut label = title
                    .trim()
                    .split(['\r', '\n', '\u{85}', '\u{2028}', '\u{2029}'])
                    .next()
                    .unwrap_or("")
                    .trim_end();
                if let Some(rest) = label.strip_prefix("# ") {
                    label = rest.trim_start()
                }
                let mut label = label.chars().take(100).collect::<String>();
                if field(5).trim().is_empty()
                    && (label.starts_with("Files mentioned by the user:")
                        || label.starts_with("Files pasted by the user:"))
                {
                    let dir = field(4);
                    label = dir.strip_prefix(r"\\?\").unwrap_or(&dir).to_owned();
                }
                if label.is_empty() {
                    label = "未命名对话".into()
                }
                rows.push((
                    field(0),
                    label,
                    PathBuf::from(field(2)),
                    field(3).starts_with("{\"subagent\""),
                ))
            }
            _ => return None,
        }
    }
}
