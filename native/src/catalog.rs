//! Read-only local thread index. The version is scoped to a single connection.
//! No statement or read transaction is kept alive between monitor ticks.
use std::{
    ffi::{c_char, c_void, CStr, CString},
    ptr,
    sync::Mutex,
    time::{Duration, Instant},
};
pub(crate) type Db = *mut c_void;
#[link(name = "winsqlite3")]
extern "C" {
    fn sqlite3_open_v2(path: *const c_char, db: *mut Db, flags: i32, vfs: *const c_char) -> i32;
    fn sqlite3_close(db: Db) -> i32;
    fn sqlite3_prepare_v2(
        db: Db,
        sql: *const c_char,
        n: i32,
        query: *mut Db,
        end: *mut *const c_char,
    ) -> i32;
    pub(crate) fn sqlite3_step(q: Db) -> i32;
    fn sqlite3_finalize(q: Db) -> i32;
    fn sqlite3_column_int64(q: Db, col: i32) -> i64;
    pub(crate) fn sqlite3_column_text(q: Db, col: i32) -> *const c_char;
}
pub(crate) const ROW: i32 = 100;
pub(crate) const DONE: i32 = 101;
pub(crate) struct Query(pub(crate) Db);
impl Drop for Query {
    fn drop(&mut self) {
        unsafe {
            sqlite3_finalize(self.0);
        }
    }
}
pub(crate) struct Catalog {
    db: Db,
    path: CString,
    opened: Instant,
    version: Option<i64>,
    last: Vec<u8>,
}
// Only accessed under INDEX, with SQLite FULLMUTEX and private page cache.
unsafe impl Send for Catalog {}
impl Drop for Catalog {
    fn drop(&mut self) {
        unsafe {
            sqlite3_close(self.db);
        }
    }
}
static INDEX: Mutex<Option<Catalog>> = Mutex::new(None);
impl Catalog {
    pub(crate) fn open(path: &CStr) -> Option<Self> {
        let mut db = ptr::null_mut();
        // READONLY | FULLMUTEX | PRIVATECACHE
        let rc =
            unsafe { sqlite3_open_v2(path.as_ptr(), &mut db, 1 | 0x10000 | 0x40000, ptr::null()) };
        if db.is_null() {
            return None;
        }
        let value = Self {
            db,
            path: path.to_owned(),
            opened: Instant::now(),
            version: None,
            last: vec![],
        };
        (rc == 0).then_some(value)
    }
    pub(crate) fn prepare(&self, sql: &CStr) -> Option<Query> {
        let mut q = ptr::null_mut();
        if unsafe { sqlite3_prepare_v2(self.db, sql.as_ptr(), -1, &mut q, ptr::null_mut()) } != 0
            || q.is_null()
        {
            return None;
        }
        Some(Query(q))
    }
    fn version(&self) -> Option<i64> {
        let q = self.prepare(c"PRAGMA data_version")?;
        if unsafe { sqlite3_step(q.0) } != ROW {
            return None;
        }
        Some(unsafe { sqlite3_column_int64(q.0, 0) })
    }
    fn query(&self) -> Option<Vec<u8>> {
        let q=self.prepare(c"SELECT t.id, COALESCE(NULLIF(t.name, ''), NULLIF(t.title, '')), t.updated_at, t.source, t.archived, t.project_id, p.name, t.cwd, COALESCE(t.recency_at, t.updated_at), t.is_pinned, t.thread_source, t.rollout_path, t.name FROM threads t LEFT JOIN projects p ON p.id=t.project_id")?;
        let mut bytes = Vec::with_capacity(self.last.len());
        loop {
            match unsafe { sqlite3_step(q.0) } {
                DONE => return Some(bytes),
                ROW => {
                    for col in 0..13 {
                        if matches!(col, 2 | 4 | 8 | 9) {
                            bytes.extend(unsafe { sqlite3_column_int64(q.0, col) }.to_le_bytes());
                        } else {
                            let text = unsafe { sqlite3_column_text(q.0, col) };
                            if text.is_null() {
                                bytes.extend((-1i32).to_le_bytes());
                                continue;
                            }
                            let value = unsafe { CStr::from_ptr(text) }.to_bytes();
                            bytes.extend((value.len() as i32).to_le_bytes());
                            bytes.extend(value);
                        }
                    }
                }
                _ => return None,
            }
        }
    }
}
fn read(path: &CStr, has_cache: bool) -> Option<Option<Vec<u8>>> {
    let mut index = INDEX.lock().ok()?;
    if index
        .as_ref()
        .is_none_or(|c| c.path.as_c_str() != path || c.opened.elapsed() > Duration::from_secs(60))
    {
        *index = Catalog::open(path);
    }
    let catalog = index.as_mut()?;
    let version = catalog.version()?;
    if has_cache && catalog.version == Some(version) {
        return Some(None);
    }
    let bytes = catalog.query()?;
    let unchanged = has_cache && catalog.version.is_some() && bytes == catalog.last;
    catalog.version = Some(version);
    if unchanged {
        return Some(None);
    }
    catalog.last.clone_from(&bytes);
    Some(Some(bytes))
}
// SAFETY: caller passes a NUL-terminated UTF-8 path and valid output slots.
// 0 = retry through compatibility reader, 1 = unchanged, 2 = owned byte slice.
#[no_mangle]
unsafe extern "C" fn quota_threads(
    path: *const c_char,
    cached: i32,
    out: *mut *mut u8,
    size: *mut usize,
) -> i32 {
    if path.is_null() || out.is_null() || size.is_null() {
        return 0;
    }
    match std::panic::catch_unwind(|| read(CStr::from_ptr(path), cached != 0)) {
        Ok(Some(Some(bytes))) => {
            *size = bytes.len();
            *out = Box::into_raw(bytes.into_boxed_slice()).cast();
            2
        }
        Ok(Some(None)) => 1,
        _ => 0,
    }
}
#[no_mangle]
extern "C" fn quota_close_threads() {
    if let Ok(mut db) = INDEX.lock() {
        *db = None;
    }
}
