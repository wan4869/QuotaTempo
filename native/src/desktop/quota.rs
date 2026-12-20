//! One bounded stdio transaction per observation. Never read the login files.
use super::data::*;
use serde_json::{json, Value};
use std::{
    env, fs,
    io::{BufRead, BufReader, Read, Write},
    os::windows::process::CommandExt,
    process::{Command, Stdio},
    sync::mpsc,
    thread,
    time::Duration,
};
use windows_sys::Win32::System::Threading::CREATE_NO_WINDOW;

pub enum Readout {
    Fresh(Value),
    Unavailable(Option<String>),
    Register,
}
fn server() -> Option<std::path::PathBuf> {
    let dir = fs::canonicalize(
        std::path::PathBuf::from(env::var_os("LOCALAPPDATA")?).join("OpenAI/Codex/bin"),
    )
    .ok()?;
    fs::read_dir(&dir)
        .ok()?
        .flatten()
        .filter_map(|d| d.path().join("codex.exe").canonicalize().ok())
        .filter(|p| p.starts_with(&dir) && p.file_name().is_some_and(|s| s == "codex.exe"))
        .max_by_key(|p| p.metadata().ok()?.modified().ok())
}
fn exchange(mut input: impl Write, output: impl Read) -> Option<(Value, Value)> {
    let mut lines = BufReader::new(output.take(4 * 1024 * 1024)).lines();
    let mut call = move |msg: Value| -> Option<Value> {
        let id = &msg["id"];
        writeln!(&mut input, "{msg}").ok()?;
        input.flush().ok()?;
        if id.is_null() {
            return Some(Value::Null);
        }
        for line in lines.by_ref() {
            let mut response: Value = serde_json::from_str(&line.ok()?).ok()?;
            if response["id"] == *id {
                return Some(response["result"].take());
            }
        }
        None
    };
    call(
        json!({"id":1,"method":"initialize","params":{"clientInfo":{"name":"codex-quota-desk","version":"1.0.0"},"capabilities":{"experimentalApi":true}}}),
    )?;
    call(json!({"method":"initialized"}))?;
    let account = call(json!({"id":2,"method":"account/read","params":{"refreshToken":false}}))?;
    let limits =
        call(json!({"id":3,"method":"account/rateLimits/read","params":null})).unwrap_or_default();
    Some((account, limits))
}
fn request() -> Option<(Value, Value)> {
    let exe = server()?;
    let mut child = Command::new(&exe)
        .current_dir(exe.parent()?)
        .args(["app-server", "--stdio"])
        .creation_flags(CREATE_NO_WINDOW)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .ok()?;
    let stdin = child.stdin.take()?;
    let stdout = child.stdout.take()?;
    let (tx, rx) = mpsc::channel();
    thread::spawn(move || {
        let _ = tx.send(exchange(stdin, stdout));
    });
    let result = rx.recv_timeout(Duration::from_secs(10)).ok().flatten();
    for _ in 0..10 {
        if let Ok(Some(_)) = child.try_wait() {
            return result;
        }
        thread::sleep(Duration::from_millis(20))
    }
    let _ = child.kill();
    let _ = child.wait();
    result
}
pub fn read(paths: &Paths) -> Readout {
    let Some((account, limits)) = request() else {
        return Readout::Unavailable(None);
    };
    let a = &account["account"];
    let Some(kind) = a["type"].as_str() else {
        return Readout::Unavailable(Some("signed-out".into()));
    };
    let key = if let Some(email) = a["email"].as_str() {
        format!("{kind}:{}", email.trim().to_lowercase())
    } else {
        kind.into()
    };
    let profiles = paths.read("account-profiles.json");
    let Some(scope) = profiles[&key].as_str() else {
        return Readout::Register;
    };
    match snapshot(scope, &limits, now()) {
        Some(q) => Readout::Fresh(q),
        None => Readout::Unavailable(Some(scope.into())),
    }
}
fn bucket(key: &str, b: &Value, at: &str) -> Option<Value> {
    let id = b["limitId"]
        .as_str()
        .filter(|s| !s.is_empty())
        .unwrap_or(key);
    let name = b["limitName"]
        .as_str()
        .filter(|s| !s.is_empty())
        .unwrap_or(if id == "codex" { "Codex 主额度" } else { id });
    let windows:Vec<_>=["primary","secondary"].iter().filter_map(|k|{
        let w=&b[*k];let used=w["usedPercent"].as_f64().filter(|n|(0.0..=100.0).contains(n))?.round() as i64;let mins=w["windowDurationMins"].as_i64()?;
        let reset=w["resetsAt"].as_i64()?;
        if !(0..=253402300799).contains(&reset)||mins<=0{return None}
        Some(json!({"UsedPercent":used,"RemainingPercent":100-used,"WindowMinutes":mins,"ResetsAt":iso(reset*1000)}))
    }).collect();
    if windows.is_empty() {
        return None;
    }
    let credit = &b["credits"];
    let balance = credit["balance"]
        .as_f64()
        .or_else(|| credit["balance"].as_str()?.parse().ok());
    let credits=credit.is_object().then(||json!({"Balance":balance,"HasCredits":credit["hasCredits"]==true,"Unlimited":credit["unlimited"]==true}));
    Some(
        json!({"Id":id,"Name":name,"PlanType":b["planType"],"Windows":windows,"ObservedAt":at,"Credits":credits}),
    )
}
fn snapshot(scope: &str, limits: &Value, ms: i64) -> Option<Value> {
    let at = iso(ms);
    let buckets: Vec<_> = if let Some(by_id) = limits["rateLimitsByLimitId"].as_object() {
        by_id
            .iter()
            .filter_map(|(k, b)| bucket(k, b, &at))
            .collect()
    } else {
        bucket("codex", &limits["rateLimits"], &at)
            .into_iter()
            .collect()
    };
    let main = buckets
        .iter()
        .find(|b| b["Id"] == "codex")
        .or_else(|| buckets.first())?;
    let window = |n: i64| {
        main["Windows"]
            .as_array()
            .unwrap()
            .iter()
            .find(|w| w["WindowMinutes"] == n)
            .unwrap_or(&Value::Null)
    };
    let week = window(10080);
    let five = window(300);
    Some(
        json!({"AccountScope":scope,"CapturedAt":at,"Source":"Codex app-server rate limits","Buckets":buckets,
        "WeeklyCapturedAt":week.is_object().then_some(&at),"WeeklyRemainingPercent":week["RemainingPercent"],"WeeklyResetsAt":week["ResetsAt"],
        "FiveHourCapturedAt":five.is_object().then_some(&at),"FiveHourRemainingPercent":five["RemainingPercent"],"FiveHourResetsAt":five["ResetsAt"],
        "ResetCreditsAvailable":limits["rateLimitResetCredits"]["availableCount"],"ExtraCredits":main["Credits"],"ExtraCreditsObservedAt":main["Credits"].is_object().then_some(&at)}),
    )
}
pub fn changed(old: &Value, new: &Value) -> bool {
    if date(new, "CapturedAt").unwrap_or_default() - date(old, "CapturedAt").unwrap_or_default()
        >= 900000
    {
        return true;
    }
    let same = |k: &str| old[k] == new[k];
    if !same("AccountScope") || !same("ResetCreditsAvailable") {
        return true;
    }
    let values = |q: &Value| {
        q["Buckets"]
            .as_array()
            .into_iter()
            .flatten()
            .map(|b| json!([b["Id"], b["Windows"], b["PlanType"], b["Credits"]]))
            .collect::<Vec<_>>()
    };
    values(old) != values(new)
}
pub fn pro(q: &Value) -> bool {
    let b = q["Buckets"]
        .as_array()
        .and_then(|a| a.iter().find(|b| b["Id"] == "codex"))
        .unwrap_or(&q["Buckets"][0]);
    matches!(b["PlanType"].as_str(), Some("pro" | "prolite"))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn scoped() {
        let limits = json!({"rateLimits":{"planType":"prolite","primary":{"usedPercent":18,"windowDurationMins":10080,"resetsAt":1893456000},"credits":{"balance":"3.5"}}});
        let a = snapshot("a", &limits, 1000).unwrap();
        assert!(pro(&a));
        assert_eq!(a["WeeklyRemainingPercent"], 82);
        assert_eq!(a["ExtraCredits"]["Balance"], 3.5);
        assert!(!changed(&a, &snapshot("a", &limits, 5000).unwrap()));
        assert!(changed(&a, &snapshot("b", &limits, 5000).unwrap()));
        assert!(changed(&a, &snapshot("a", &limits, 901000).unwrap()));
        assert!(snapshot("b", &Value::Null, 1000).is_none());
    }
}
