//! GlassWire rule migration (NET-23, docs/NETWORK-MONITOR.md section 3b):
//! Pathweft stages a plan (the GlassWire rules to remove and the Pathweft
//! rules that keep their effective behaviour), then a background job runs one
//! PowerShell script as the service (SYSTEM). The script backs up the whole
//! firewall policy and the removed rules, creates each Pathweft rule only when
//! a removed GlassWire rule has the same program, direction and action and
//! every one of its profiles (so a plan can never open anything new), reads it
//! back, and removes the GlassWire rules only after every create succeeded.
//! Undo recreates the backed-up rules and removes the migration's rules.
//! Repair (NET-61) adds rules a move left out: each one must be covered by a
//! backed-up GlassWire rule with the same program, direction, action and
//! profiles; they get the migration's name prefix, so Undo removes them too.

use crate::protect::{self, Runner};
use rusqlite::Connection;
use serde_json::{json, Value};
use std::path::{Path, PathBuf};
use std::sync::Mutex;

const MAX_CREATES: usize = 5_000;
const MAX_REMOVES: usize = 20_000;
const MAX_REPAIRS: usize = 300;
pub const SCRIPT_NAME: &str = "migrate.ps1";

/// The job script. `-JobPath` names the job JSON in the service's data
/// folder, which only SYSTEM and Administrators can write.
pub const SCRIPT: &str = r##"param([string]$JobPath)
$ErrorActionPreference = 'Stop'
$job = Get-Content -Raw -Encoding UTF8 -LiteralPath $JobPath | ConvertFrom-Json
$res = [ordered]@{ mode = $job.mode; stamp = $job.stamp; ok = $false; error = $null; removed = 0; remaining = 0; restored = 0; created = @(); skipped = @(); failed = @() }
function Save { ConvertTo-Json -InputObject $res -Depth 5 | Set-Content -Encoding UTF8 -LiteralPath $job.result }
function AnyScope($r) {
  ($r.Protocol -eq 256) -and ((-not $r.LocalPorts) -or $r.LocalPorts -eq '*') -and ((-not $r.RemotePorts) -or $r.RemotePorts -eq '*') -and
  ((-not $r.LocalAddresses) -or $r.LocalAddresses -eq '*') -and ((-not $r.RemoteAddresses) -or $r.RemoteAddresses -eq '*') -and (-not $r.serviceName) -and
  ((-not $r.InterfaceTypes) -or $r.InterfaceTypes -eq 'All') -and (-not $r.EdgeTraversal)
}
function Names { $h = @{}; foreach ($r in @((New-Object -ComObject HNetCfg.FwPolicy2).Rules)) { $h[$r.Name] = 1 + [int]$h[$r.Name] }; $h }
try {
  $fw = New-Object -ComObject HNetCfg.FwPolicy2
  if ($job.mode -eq 'apply') {
    & "$env:SystemRoot\System32\netsh.exe" advfirewall export "$($job.wfw)" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "netsh could not export the firewall policy (exit $LASTEXITCODE)" }
    $want = @{}; foreach ($n in @($job.removes)) { $want[$n] = $true }
    $count = Names
    $take = @()
    foreach ($r in @($fw.Rules)) {
      if (-not $want.ContainsKey($r.Name)) { continue }
      $why = $null
      if ($r.Grouping -ne 'GlassWire') { $why = 'not a GlassWire rule' }
      elseif ($count[$r.Name] -ne 1) { $why = 'its name is not unique' }
      elseif (-not $r.ApplicationName) { $why = 'it has no program' }
      elseif (-not (AnyScope $r)) { $why = 'it is limited to ports, addresses, a service or interfaces' }
      if ($why) { $res.skipped += [ordered]@{ name = $r.Name; why = $why } } else { $take += $r }
    }
    $backup = @($take | ForEach-Object { [ordered]@{ Name = $_.Name; Description = $_.Description; ApplicationName = $_.ApplicationName; Grouping = $_.Grouping;
      Direction = $_.Direction; Action = $_.Action; Enabled = $_.Enabled; Profiles = $_.Profiles; InterfaceTypes = $_.InterfaceTypes; EdgeTraversal = $_.EdgeTraversal } })
    ConvertTo-Json -InputObject $backup -Depth 3 | Set-Content -Encoding UTF8 -LiteralPath $job.backup
    $i = 0
    foreach ($c in @($job.creates)) {
      $i++
      $dir = if ($c.dir -eq 'in') { 1 } else { 2 }
      $act = if ($c.action -eq 'allow') { 1 } else { 0 }
      $mask = 0
      foreach ($r in $take) { if ($r.ApplicationName -eq $c.path -and $r.Direction -eq $dir -and $r.Action -eq $act) { $mask = $mask -bor ($r.Profiles -band 7) } }
      if (($mask -band $c.profiles) -ne $c.profiles) { throw "rule $i ($($c.dir) $($c.action)) has no GlassWire rule with the same program, direction, action and profiles among the rules removed" }
    }
    $made = @()
    try {
      $i = 0
      foreach ($c in @($job.creates)) {
        $i++
        $n = "Pathweft Protect m$($job.stamp)-$i $($c.dir)"
        $r = New-Object -ComObject HNetCfg.FWRule
        $r.Name = $n; $r.Description = 'Kept from GlassWire by Pathweft'; $r.ApplicationName = $c.path; $r.Grouping = 'Pathweft Protect'
        $r.Direction = if ($c.dir -eq 'in') { 1 } else { 2 }; $r.Action = if ($c.action -eq 'allow') { 1 } else { 0 }
        $r.Profiles = $c.profiles; $r.Enabled = $true
        $fw.Rules.Add($r)
        $made += [ordered]@{ name = $n; path = $c.path; dir = $c.dir; action = $c.action; profiles = $c.profiles }
        $null = (New-Object -ComObject HNetCfg.FwPolicy2).Rules.Item($n)
      }
    } catch {
      foreach ($m in $made) { try { $fw.Rules.Remove($m.name) } catch {} }
      throw "creating the Pathweft rules failed, nothing was removed: $_"
    }
    $res.created = $made
    foreach ($r in $take) {
      try { $fw.Rules.Remove($r.Name); $res.removed++ } catch { $res.failed += [ordered]@{ name = $r.Name; error = "$_" } }
    }
    $now = Names
    $res.remaining = @($backup | Where-Object { $now.ContainsKey($_.Name) }).Count
    $res.ok = ($res.failed.Count -eq 0 -and $res.remaining -eq 0)
  } elseif ($job.mode -eq 'repair') {
    $parsed = Get-Content -Raw -Encoding UTF8 -LiteralPath $job.backup | ConvertFrom-Json
    $backup = @($parsed | ForEach-Object { $_ })
    $i = 0
    foreach ($c in @($job.creates)) {
      $i++
      $dir = if ($c.dir -eq 'in') { 1 } else { 2 }
      $act = if ($c.action -eq 'allow') { 1 } else { 0 }
      $mask = 0
      foreach ($b in $backup) { if ($b.ApplicationName -eq $c.path -and $b.Direction -eq $dir -and $b.Action -eq $act) { $mask = $mask -bor ($b.Profiles -band 7) } }
      if (($mask -band $c.profiles) -ne $c.profiles) { throw "rule $i ($($c.dir) $($c.action)) has no GlassWire rule with the same program, direction, action and profiles in the backup" }
    }
    $now = Names
    $made = @()
    try {
      $i = 0
      foreach ($c in @($job.creates)) {
        $i++
        $n = "Pathweft Protect m$($job.stamp)-r$($job.repair)-$i $($c.dir)"
        if ($now.ContainsKey($n)) { throw "a rule named $n already exists" }
        $r = New-Object -ComObject HNetCfg.FWRule
        $r.Name = $n; $r.Description = 'Kept from GlassWire by Pathweft'; $r.ApplicationName = $c.path; $r.Grouping = 'Pathweft Protect'
        $r.Direction = if ($c.dir -eq 'in') { 1 } else { 2 }; $r.Action = if ($c.action -eq 'allow') { 1 } else { 0 }
        $r.Profiles = $c.profiles; $r.Enabled = $true
        $fw.Rules.Add($r)
        $made += [ordered]@{ name = $n; path = $c.path; dir = $c.dir; action = $c.action; profiles = $c.profiles }
        $null = (New-Object -ComObject HNetCfg.FwPolicy2).Rules.Item($n)
      }
    } catch {
      foreach ($m in $made) { try { $fw.Rules.Remove($m.name) } catch {} }
      throw "adding the missing rules failed, nothing was added: $_"
    }
    $res.created = $made
    $res.ok = $true
  } else {
    $parsed = Get-Content -Raw -Encoding UTF8 -LiteralPath $job.backup | ConvertFrom-Json
    $backup = @($parsed | ForEach-Object { $_ })
    $now = Names
    foreach ($b in $backup) {
      if ($now.ContainsKey($b.Name)) { continue }
      try {
        $r = New-Object -ComObject HNetCfg.FWRule
        $r.Name = $b.Name; $r.ApplicationName = $b.ApplicationName
        if ($b.Description) { $r.Description = $b.Description }
        if ($b.Grouping) { $r.Grouping = $b.Grouping }
        $r.Direction = $b.Direction; $r.Action = $b.Action; $r.Profiles = $b.Profiles
        if ($b.InterfaceTypes) { $r.InterfaceTypes = $b.InterfaceTypes }
        $r.EdgeTraversal = [bool]$b.EdgeTraversal; $r.Enabled = [bool]$b.Enabled
        $fw.Rules.Add($r); $res.restored++
      } catch { $res.failed += [ordered]@{ name = $b.Name; error = "$_" } }
    }
    $prefix = "Pathweft Protect m$($job.stamp)-"
    foreach ($n in @(@($fw.Rules) | Where-Object { $_.Name.StartsWith($prefix) } | ForEach-Object { $_.Name })) {
      try { $fw.Rules.Remove($n); $res.removed++ } catch { $res.failed += [ordered]@{ name = $n; error = "$_" } }
    }
    $now = Names
    $missing = @($backup | Where-Object { -not $now.ContainsKey($_.Name) }).Count
    $res.remaining = @($now.Keys | Where-Object { $_.StartsWith($prefix) }).Count
    $res.ok = ($res.failed.Count -eq 0 -and $missing -eq 0 -and $res.remaining -eq 0)
    if ($missing) { $res.error = "$missing GlassWire rules are still missing" }
  }
} catch {
  $res.error = "$_"
}
Save
"##;

#[derive(Default)]
struct State {
    creates: Vec<Value>,
    removes: Vec<String>,
    job: Option<Job>,
}

#[derive(Clone)]
struct Job {
    mode: &'static str,
    stamp: i64,
    state: &'static str,
    result: Value,
}

static STATE: Mutex<State> = Mutex::new(State { creates: Vec::new(), removes: Vec::new(), job: None });

fn err(e: rusqlite::Error) -> String {
    e.to_string()
}

fn running() -> bool {
    STATE.lock().unwrap().job.as_ref().is_some_and(|j| j.state == "running")
}

/// One staged Pathweft rule: `{path, dir, action, profiles}`.
fn check_create(c: &Value) -> Result<Value, String> {
    let path = c.get("path").and_then(Value::as_str).ok_or("each rule needs a path")?;
    protect::check_path(path)?;
    let dir = c.get("dir").and_then(Value::as_str).filter(|d| *d == "in" || *d == "out").ok_or("dir must be \"in\" or \"out\"")?;
    let action = c.get("action").and_then(Value::as_str).filter(|a| *a == "block" || *a == "allow").ok_or("action must be \"block\" or \"allow\"")?;
    let profiles = c.get("profiles").and_then(Value::as_i64).filter(|p| (1..=7).contains(p)).ok_or("profiles must be 1 to 7")?;
    Ok(json!({"path": path, "dir": dir, "action": action, "profiles": profiles}))
}

/// `protect_migrate_stage {reset?, creates, removes}`: adds one chunk.
pub fn stage(req: &Value) -> Result<Value, String> {
    let mut st = STATE.lock().unwrap();
    if st.job.as_ref().is_some_and(|j| j.state == "running") {
        return Err("a migration is running".into());
    }
    let creates: Vec<Value> = req.get("creates").and_then(Value::as_array).map(|a| a.iter().map(check_create).collect::<Result<_, _>>()).transpose()?.unwrap_or_default();
    let removes: Vec<String> = req
        .get("removes")
        .and_then(Value::as_array)
        .map(|a| {
            a.iter()
                .map(|n| match n.as_str() {
                    Some(s) if !s.trim().is_empty() && s.len() < 1024 && !s.chars().any(char::is_control) => Ok(s.to_string()),
                    _ => Err("each removed rule must be a rule name".to_string()),
                })
                .collect::<Result<_, _>>()
        })
        .transpose()?
        .unwrap_or_default();
    if req.get("reset").and_then(Value::as_bool).unwrap_or(false) {
        st.creates.clear();
        st.removes.clear();
    }
    if st.creates.len() + creates.len() > MAX_CREATES || st.removes.len() + removes.len() > MAX_REMOVES {
        return Err("the plan is too large".into());
    }
    st.creates.extend(creates);
    st.removes.extend(removes);
    Ok(json!({"creates": st.creates.len(), "removes": st.removes.len()}))
}

fn job_files(data: &Path, stamp: i64) -> (PathBuf, PathBuf, PathBuf, PathBuf) {
    let f = |ext: &str| data.join(format!("migration-{stamp}.{ext}"));
    (f("job.json"), f("result.json"), f("backup.json"), f("wfw"))
}

/// The job and result files of one run: a repair keeps its own, so the move's result stays.
fn run_files(data: &Path, stamp: i64, mode: &str) -> (PathBuf, PathBuf) {
    let (job, result, ..) = job_files(data, stamp);
    if mode == "repair" {
        (data.join(format!("migration-{stamp}.repair-job.json")), data.join(format!("migration-{stamp}.repair-result.json")))
    } else {
        (job, result)
    }
}

fn launch(data: &Path, store: &Path, runner: &dyn Runner, mode: &'static str, stamp: i64, job: Value) -> Result<Value, String> {
    let (job_path, result) = run_files(data, stamp, mode);
    let _ = std::fs::remove_file(&result);
    std::fs::write(data.join(SCRIPT_NAME), SCRIPT).map_err(|e| format!("{SCRIPT_NAME}: {e}"))?;
    std::fs::write(&job_path, serde_json::to_vec(&job).map_err(|e| e.to_string())?).map_err(|e| format!("{}: {e}", job_path.display()))?;
    STATE.lock().unwrap().job = Some(Job { mode, stamp, state: "running", result: Value::Null });
    let (data, store) = (data.to_path_buf(), store.to_path_buf());
    if runner.background() {
        std::thread::Builder::new()
            .name("migration".into())
            .spawn(move || run_job(&data, &store, &protect::SystemRunner, mode, stamp))
            .map_err(|e| e.to_string())?;
    } else {
        run_job(&data, &store, runner, mode, stamp);
    }
    Ok(json!({"started": true, "mode": mode, "stamp": stamp}))
}

fn script_args(data: &Path, stamp: i64, mode: &str) -> String {
    let (job, _) = run_files(data, stamp, mode);
    format!(r#"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{}" -JobPath "{}""#, data.join(SCRIPT_NAME).display(), job.display())
}

/// Runs the script and records its result; the job state ends done or failed.
fn run_job(data: &Path, store: &Path, runner: &dyn Runner, mode: &'static str, stamp: i64) {
    let outcome = runner.run(protect::POWERSHELL, &script_args(data, stamp, mode)).and_then(|code| {
        let r = finish(data, store, mode, stamp, crate::timeutil::now_unix());
        if code != 0 && r.is_ok() {
            crate::log::warning!("migration script exit {code}");
        }
        r
    });
    let (state, result) = match outcome {
        Ok(r) => (if r["ok"] == true { "done" } else { "failed" }, r),
        Err(e) => ("failed", json!({"ok": false, "error": e})),
    };
    let mut st = STATE.lock().unwrap();
    st.job = Some(Job { mode, stamp, state, result });
    if mode == "apply" && state == "done" {
        st.creates.clear();
        st.removes.clear();
    }
}

fn read_json(path: &Path) -> Result<Value, String> {
    let text = std::fs::read_to_string(path).map_err(|e| format!("{}: {e}", path.display()))?;
    serde_json::from_str(text.trim_start_matches('\u{feff}')).map_err(|e| format!("{}: {e}", path.display()))
}

/// Reads the script's result and records it in the store: the created rules
/// (origin `migration:<stamp>`) and the migration itself, the undo, or the repair's rules.
pub fn finish(data: &Path, store: &Path, mode: &str, stamp: i64, now: i64) -> Result<Value, String> {
    let (_, result) = run_files(data, stamp, mode);
    let r = read_json(&result)?;
    let conn = crate::store::open_write(store)?;
    let origin = format!("migration:{stamp}");
    let record = |created: &[Value]| -> Result<(), String> {
        for c in created {
            conn.execute(
                "INSERT OR REPLACE INTO rules(rule, path, dir, action, profiles, origin, created) VALUES(?1, ?2, ?3, ?4, ?5, ?6, ?7)",
                rusqlite::params![c["name"].as_str(), c["path"].as_str(), c["dir"].as_str(), c["action"].as_str(), c["profiles"].as_i64(), origin, now],
            )
            .map_err(err)?;
        }
        Ok(())
    };
    if mode == "repair" {
        let created = r["created"].as_array().cloned().unwrap_or_default();
        record(&created)?;
        conn.execute("UPDATE migrations SET created=created+?1 WHERE stamp=?2", rusqlite::params![created.len() as i64, stamp]).map_err(err)?;
    } else if mode == "apply" {
        let created = r["created"].as_array().cloned().unwrap_or_default();
        let removed = r["removed"].as_i64().unwrap_or(0);
        if !created.is_empty() || removed > 0 {
            record(&created)?;
            conn.execute(
                "INSERT OR REPLACE INTO migrations(stamp, at, removed, created, undone) VALUES(?1, ?2, ?3, ?4, 0)",
                rusqlite::params![stamp, now, removed, created.len() as i64],
            )
            .map_err(err)?;
        }
    } else if r["ok"] == true {
        conn.execute("DELETE FROM rules WHERE origin=?1", [&origin]).map_err(err)?;
        conn.execute("UPDATE migrations SET undone=1 WHERE stamp=?1", [stamp]).map_err(err)?;
    }
    Ok(r)
}

/// `protect_migrate_start`: runs the staged plan.
pub fn start(conn: &Connection, data: &Path, store: &Path, runner: &dyn Runner, now: i64) -> Result<Value, String> {
    if running() {
        return Err("a migration is running".into());
    }
    if !protect::protect_on(conn) {
        return Err("turn Protect on before moving GlassWire's rules, so the kept blocks are active".into());
    }
    let (creates, removes) = {
        let st = STATE.lock().unwrap();
        (st.creates.clone(), st.removes.clone())
    };
    if removes.is_empty() {
        return Err("no plan is staged".into());
    }
    let mut stamp = now;
    while job_files(data, stamp).0.exists() || conn.query_row("SELECT 1 FROM migrations WHERE stamp=?1", [stamp], |_| Ok(())).is_ok() {
        stamp += 1;
    }
    let (_, result, backup, wfw) = job_files(data, stamp);
    let job = json!({"mode": "apply", "stamp": stamp, "creates": creates, "removes": removes,
        "result": result.display().to_string(), "backup": backup.display().to_string(), "wfw": wfw.display().to_string()});
    launch(data, store, runner, "apply", stamp, job)
}

/// `protect_migrate_undo {stamp}`.
pub fn undo(conn: &Connection, data: &Path, store: &Path, runner: &dyn Runner, req: &Value) -> Result<Value, String> {
    if running() {
        return Err("a migration is running".into());
    }
    let stamp = req.get("stamp").and_then(Value::as_i64).ok_or("stamp is required")?;
    let undone: i64 = conn.query_row("SELECT undone FROM migrations WHERE stamp=?1", [stamp], |r| r.get(0)).map_err(|_| format!("no migration {stamp}"))?;
    if undone != 0 {
        return Err(format!("migration {stamp} was already undone"));
    }
    let (_, result, backup, _) = job_files(data, stamp);
    if !backup.exists() {
        return Err(format!("the backup of migration {stamp} is missing"));
    }
    let job = json!({"mode": "undo", "stamp": stamp, "result": result.display().to_string(), "backup": backup.display().to_string()});
    launch(data, store, runner, "undo", stamp, job)
}

/// A migration that is recorded, not undone and has its backup.
fn live_migration(conn: &Connection, data: &Path, req: &Value) -> Result<(i64, PathBuf), String> {
    let stamp = req.get("stamp").and_then(Value::as_i64).ok_or("stamp is required")?;
    let undone: i64 = conn.query_row("SELECT undone FROM migrations WHERE stamp=?1", [stamp], |r| r.get(0)).map_err(|_| format!("no migration {stamp}"))?;
    if undone != 0 {
        return Err(format!("migration {stamp} was undone"));
    }
    let backup = job_files(data, stamp).2;
    if !backup.exists() {
        return Err(format!("the backup of migration {stamp} is missing"));
    }
    Ok((stamp, backup))
}

/// `protect_migrate_backup {stamp}` (NET-61, read-only): the GlassWire rules the
/// move removed, and every rule it or a repair created (also ones removed since,
/// so a kept rule the owner deleted is not offered again).
pub fn backup(conn: &Connection, data: &Path, req: &Value) -> Result<Value, String> {
    let (stamp, path) = live_migration(conn, data, req)?;
    let items: Vec<Value> = match read_json(&path)? {
        Value::Array(a) => a,
        Value::Null => Vec::new(),
        one => vec![one],
    };
    let rules: Vec<Value> = items
        .iter()
        .map(|b| {
            json!({"name": b["Name"].as_str().unwrap_or(""), "program": b["ApplicationName"].as_str().unwrap_or(""),
                "dir": if b["Direction"].as_i64() == Some(1) { "in" } else { "out" },
                "action": if b["Action"].as_i64() == Some(1) { "allow" } else { "block" },
                "profiles": b["Profiles"].as_i64().unwrap_or(0) & 7, "enabled": b["Enabled"].as_bool().unwrap_or(true)})
        })
        .collect();
    let mut created: Vec<Value> = Vec::new();
    let mut add = |c: &Value| {
        let v = json!({"path": c["path"], "dir": c["dir"], "action": c["action"], "profiles": c["profiles"]});
        if !created.contains(&v) {
            created.push(v);
        }
    };
    if let Ok(r) = read_json(&run_files(data, stamp, "apply").1) {
        r["created"].as_array().into_iter().flatten().for_each(&mut add);
    }
    let mut q = conn.prepare("SELECT path, dir, action, profiles FROM rules WHERE origin=?1").map_err(err)?;
    let stored: Vec<Value> = q
        .query_map([format!("migration:{stamp}")], |r| Ok(json!({"path": r.get::<_, String>(0)?, "dir": r.get::<_, String>(1)?, "action": r.get::<_, String>(2)?, "profiles": r.get::<_, i64>(3)?})))
        .map_err(err)?
        .collect::<Result<_, _>>()
        .map_err(err)?;
    stored.iter().for_each(&mut add);
    Ok(json!({"stamp": stamp, "rules": rules, "created": created}))
}

/// `protect_migrate_repair {stamp, creates}` (NET-61): adds the rules a move left out.
pub fn repair(conn: &Connection, data: &Path, store: &Path, runner: &dyn Runner, req: &Value, now: i64) -> Result<Value, String> {
    if running() {
        return Err("a migration is running".into());
    }
    let (stamp, backup) = live_migration(conn, data, req)?;
    let creates: Vec<Value> = req.get("creates").and_then(Value::as_array).ok_or("creates is required")?.iter().map(check_create).collect::<Result<_, _>>()?;
    if creates.is_empty() || creates.len() > MAX_REPAIRS {
        return Err(format!("a repair adds 1 to {MAX_REPAIRS} rules"));
    }
    if !protect::protect_on(conn) {
        return Err("turn Protect on before adding the missing rules, so they are active".into());
    }
    let (_, result) = run_files(data, stamp, "repair");
    let job = json!({"mode": "repair", "stamp": stamp, "repair": now, "creates": creates,
        "result": result.display().to_string(), "backup": backup.display().to_string()});
    launch(data, store, runner, "repair", stamp, job)
}

/// `protect_migrate_status`: the job, the staged plan and the migrations.
pub fn status(conn: &Connection, data: &Path) -> Result<Value, String> {
    let (job, creates, removes) = {
        let st = STATE.lock().unwrap();
        (st.job.clone(), st.creates.len(), st.removes.len())
    };
    let mut q = conn.prepare("SELECT stamp, at, removed, created, undone FROM migrations ORDER BY stamp DESC").map_err(err)?;
    let migrations: Vec<Value> = q
        .query_map([], |r| Ok((r.get::<_, i64>(0)?, r.get::<_, i64>(1)?, r.get::<_, i64>(2)?, r.get::<_, i64>(3)?, r.get::<_, i64>(4)?)))
        .map_err(err)?
        .collect::<Result<Vec<_>, _>>()
        .map_err(err)?
        .into_iter()
        .map(|(stamp, at, removed, created, undone)| {
            let undo = undone == 0 && job_files(data, stamp).2.exists();
            json!({"stamp": stamp, "at": crate::timeutil::rfc3339(at), "removed": removed, "created": created, "undone": undone != 0, "undo_available": undo})
        })
        .collect();
    let job = match job {
        Some(j) => json!({"mode": j.mode, "stamp": j.stamp, "state": j.state, "result": j.result}),
        None => json!({"state": "idle"}),
    };
    Ok(json!({"job": job, "staged": {"creates": creates, "removes": removes}, "migrations": migrations}))
}

#[cfg(test)]
pub mod tests {
    use super::*;
    use crate::protect::tests::Fake;
    use crate::store::Store;

    /// The job state is process-wide; migration tests take turns.
    pub static LOCK: Mutex<()> = Mutex::new(());

    pub fn setup(name: &str) -> (Store, PathBuf, PathBuf) {
        let dir = std::env::temp_dir().join(format!("pathweft-network-migrate-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let store = dir.join("network.db");
        (Store::open(&store).unwrap(), dir, store)
    }

    pub fn reset_state() {
        *STATE.lock().unwrap() = State::default();
    }

    #[test]
    fn stage_validates_and_accumulates_chunks() {
        let _g = LOCK.lock().unwrap_or_else(|e| e.into_inner());
        reset_state();
        let c = json!({"path": r"C:\Tools\curl.exe", "dir": "in", "action": "allow", "profiles": 6});
        assert_eq!(stage(&json!({"reset": true, "creates": [c], "removes": ["GlassWire.in.app_1"]})).unwrap()["creates"], 1);
        let r = stage(&json!({"removes": ["GlassWire.out.app_2", "GlassWire.out.app_3"]})).unwrap();
        assert_eq!(r, json!({"creates": 1, "removes": 3}));
        for bad in [
            json!({"creates": [{"path": r"C:\a.exe", "dir": "both", "action": "allow", "profiles": 1}]}),
            json!({"creates": [{"path": r"C:\a.exe", "dir": "in", "action": "permit", "profiles": 1}]}),
            json!({"creates": [{"path": r"C:\a.exe", "dir": "in", "action": "block", "profiles": 8}]}),
            json!({"creates": [{"path": "C:\\a\".exe", "dir": "in", "action": "block", "profiles": 1}]}),
            json!({"removes": [""]}),
            json!({"removes": [7]}),
        ] {
            assert!(stage(&bad).is_err(), "{bad}");
        }
        assert_eq!(stage(&json!({"reset": true})).unwrap(), json!({"creates": 0, "removes": 0}));
    }

    #[test]
    fn start_writes_the_job_runs_the_script_and_imports_the_result() {
        let _g = LOCK.lock().unwrap_or_else(|e| e.into_inner());
        reset_state();
        let (s, dir, store) = setup("start");
        let f = Fake::default();
        assert!(start(&s.conn, &dir, &store, &f, 1000).unwrap_err().contains("no plan"));
        s.conn.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('protect_on', '0')", []).unwrap();
        stage(&json!({"reset": true, "creates": [{"path": r"C:\Tools\curl.exe", "dir": "in", "action": "allow", "profiles": 6}], "removes": ["GlassWire.in.app_1"]})).unwrap();
        assert!(start(&s.conn, &dir, &store, &f, 1000).unwrap_err().contains("turn Protect on"));
        s.conn.execute("DELETE FROM meta WHERE key='protect_on'", []).unwrap();
        let r = start(&s.conn, &dir, &store, &f, 1000).unwrap();
        assert_eq!(r["stamp"], 1000);
        assert_eq!(*f.calls.borrow(), vec![format!("{} {}", protect::POWERSHELL, script_args(&dir, 1000, "apply"))]);
        assert!(script_args(&dir, 1000, "apply").starts_with("-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \""));
        assert_eq!(std::fs::read_to_string(dir.join(SCRIPT_NAME)).unwrap(), SCRIPT);
        let job = read_json(&dir.join("migration-1000.job.json")).unwrap();
        assert_eq!(job["mode"], "apply");
        assert_eq!(job["removes"], json!(["GlassWire.in.app_1"]));
        assert_eq!(job["creates"][0]["action"], "allow");
        // The fake runner wrote no result: the job failed and nothing is recorded.
        let st = status(&s.conn, &dir).unwrap();
        assert_eq!(st["job"]["state"], "failed");
        assert_eq!(st["migrations"].as_array().unwrap().len(), 0);
        assert_eq!(st["staged"]["removes"], 1);
        // A result (with the BOM Windows PowerShell writes) is imported.
        let result = "\u{feff}{\"mode\":\"apply\",\"stamp\":1000,\"ok\":true,\"removed\":1,\"remaining\":0,\"created\":[{\"name\":\"Pathweft Protect m1000-1 in\",\"path\":\"C:\\\\Tools\\\\curl.exe\",\"dir\":\"in\",\"action\":\"allow\",\"profiles\":6}],\"skipped\":[],\"failed\":[]}";
        std::fs::write(dir.join("migration-1000.result.json"), result).unwrap();
        std::fs::write(dir.join("migration-1000.backup.json"), "[]").unwrap();
        let r = finish(&dir, &store, "apply", 1000, 1001).unwrap();
        assert_eq!(r["ok"], true);
        let (rule, action, origin): (String, String, String) = s.conn.query_row("SELECT rule, action, origin FROM rules", [], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?))).unwrap();
        assert_eq!((rule.as_str(), action.as_str(), origin.as_str()), ("Pathweft Protect m1000-1 in", "allow", "migration:1000"));
        let st = status(&s.conn, &dir).unwrap();
        assert_eq!(st["migrations"][0]["undo_available"], true);
        assert_eq!(st["migrations"][0]["created"], 1);
        // A second start in the same second gets the next stamp.
        f.calls.borrow_mut().clear();
        assert_eq!(start(&s.conn, &dir, &store, &f, 1000).unwrap()["stamp"], 1001);
    }

    #[test]
    fn undo_runs_the_script_and_forgets_the_migration_rules() {
        let _g = LOCK.lock().unwrap_or_else(|e| e.into_inner());
        reset_state();
        let (s, dir, store) = setup("undo");
        let f = Fake::default();
        assert!(undo(&s.conn, &dir, &store, &f, &json!({"stamp": 5})).unwrap_err().contains("no migration"));
        s.conn.execute("INSERT INTO migrations(stamp, at, removed, created, undone) VALUES(5, 5, 3, 1, 0)", []).unwrap();
        s.conn.execute("INSERT INTO rules(rule, path, dir, action, profiles, origin, created) VALUES('Pathweft Protect m5-1 in', 'C:\\a.exe', 'in', 'block', 7, 'migration:5', 5)", []).unwrap();
        assert!(undo(&s.conn, &dir, &store, &f, &json!({"stamp": 5})).unwrap_err().contains("backup"));
        std::fs::write(dir.join("migration-5.backup.json"), "[]").unwrap();
        undo(&s.conn, &dir, &store, &f, &json!({"stamp": 5})).unwrap();
        assert_eq!(read_json(&dir.join("migration-5.job.json")).unwrap()["mode"], "undo");
        std::fs::write(dir.join("migration-5.result.json"), r#"{"mode":"undo","stamp":5,"ok":true,"restored":3,"removed":1}"#).unwrap();
        finish(&dir, &store, "undo", 5, 6).unwrap();
        let n: i64 = s.conn.query_row("SELECT COUNT(*) FROM rules", [], |r| r.get(0)).unwrap();
        assert_eq!(n, 0);
        let st = status(&s.conn, &dir).unwrap();
        assert_eq!(st["migrations"][0]["undone"], true);
        assert_eq!(st["migrations"][0]["undo_available"], false);
        assert!(undo(&s.conn, &dir, &store, &f, &json!({"stamp": 5})).unwrap_err().contains("already undone"));
    }

    #[test]
    fn the_script_validates_every_create_before_removing_anything() {
        // The validation runs before the first rule is added, and removal only after every create.
        let validate = SCRIPT.find("has no GlassWire rule with the same program").unwrap();
        let add = SCRIPT.find("$fw.Rules.Add($r)\n        $made").unwrap();
        let remove = SCRIPT.find("try { $fw.Rules.Remove($r.Name); $res.removed++ }").unwrap();
        assert!(validate < add && add < remove);
        assert!(SCRIPT.contains("advfirewall export"));
        assert!(SCRIPT.contains("$r.Grouping -ne 'GlassWire'"));
        assert!(SCRIPT.contains("Pathweft Protect m$($job.stamp)-$i $($c.dir)"));
    }

    #[test]
    fn backup_lists_the_removed_rules_and_every_created_rule() {
        let _g = LOCK.lock().unwrap_or_else(|e| e.into_inner());
        reset_state();
        let (s, dir, _) = setup("backup");
        assert!(backup(&s.conn, &dir, &json!({"stamp": 7})).unwrap_err().contains("no migration"));
        s.conn.execute("INSERT INTO migrations(stamp, at, removed, created, undone) VALUES(7, 7, 2, 1, 0)", []).unwrap();
        assert!(backup(&s.conn, &dir, &json!({"stamp": 7})).unwrap_err().contains("backup"));
        let rules = "\u{feff}[{\"Name\":\"GlassWire.in.app_1\",\"ApplicationName\":\"C:\\\\Users\\\\other\\\\java.exe\",\"Grouping\":\"GlassWire\",\"Direction\":1,\"Action\":0,\"Enabled\":true,\"Profiles\":2147483647},\
            {\"Name\":\"GlassWire.out.app_2\",\"ApplicationName\":\"C:\\\\Tools\\\\a.exe\",\"Grouping\":\"GlassWire\",\"Direction\":2,\"Action\":1,\"Enabled\":false,\"Profiles\":6}]";
        std::fs::write(dir.join("migration-7.backup.json"), rules).unwrap();
        // The move created one rule that the owner later removed (not in the store), a repair added another.
        std::fs::write(dir.join("migration-7.result.json"), r#"{"created":[{"name":"Pathweft Protect m7-1 out","path":"C:\\Tools\\a.exe","dir":"out","action":"allow","profiles":6}]}"#).unwrap();
        s.conn.execute("INSERT INTO rules(rule, path, dir, action, profiles, origin, created) VALUES('Pathweft Protect m7-r9-1 in', 'C:\\Users\\other\\java.exe', 'in', 'block', 7, 'migration:7', 9)", []).unwrap();
        let r = backup(&s.conn, &dir, &json!({"stamp": 7})).unwrap();
        assert_eq!(r["rules"][0], json!({"name": "GlassWire.in.app_1", "program": "C:\\Users\\other\\java.exe", "dir": "in", "action": "block", "profiles": 7, "enabled": true}));
        assert_eq!(r["rules"][1]["action"], "allow");
        assert_eq!(r["rules"][1]["enabled"], false);
        assert_eq!(r["created"].as_array().unwrap().len(), 2, "{r}");
        s.conn.execute("UPDATE migrations SET undone=1 WHERE stamp=7", []).unwrap();
        assert!(backup(&s.conn, &dir, &json!({"stamp": 7})).unwrap_err().contains("undone"));
    }

    #[test]
    fn repair_runs_the_script_and_records_the_added_rules_with_the_migration() {
        let _g = LOCK.lock().unwrap_or_else(|e| e.into_inner());
        reset_state();
        let (s, dir, store) = setup("repair");
        let f = Fake::default();
        s.conn.execute("INSERT INTO migrations(stamp, at, removed, created, undone) VALUES(8, 8, 3, 1, 0)", []).unwrap();
        std::fs::write(dir.join("migration-8.backup.json"), "[]").unwrap();
        std::fs::write(dir.join("migration-8.result.json"), r#"{"ok":true,"created":[]}"#).unwrap();
        let c = json!({"path": r"C:\Users\other\java.exe", "dir": "in", "action": "block", "profiles": 7});
        assert!(repair(&s.conn, &dir, &store, &f, &json!({"stamp": 8, "creates": []}), 100).is_err());
        assert!(repair(&s.conn, &dir, &store, &f, &json!({"stamp": 8, "creates": [{"path": r"C:\a.exe", "dir": "in", "action": "block", "profiles": 9}]}), 100).is_err());
        let r = repair(&s.conn, &dir, &store, &f, &json!({"stamp": 8, "creates": [c]}), 100).unwrap();
        assert_eq!(r["mode"], "repair");
        assert_eq!(*f.calls.borrow(), vec![format!("{} {}", protect::POWERSHELL, script_args(&dir, 8, "repair"))]);
        assert!(script_args(&dir, 8, "repair").contains("migration-8.repair-job.json"));
        let job = read_json(&dir.join("migration-8.repair-job.json")).unwrap();
        assert_eq!((job["mode"].as_str(), job["repair"].as_i64(), job["creates"][0]["profiles"].as_i64()), (Some("repair"), Some(100), Some(7)));
        std::fs::write(dir.join("migration-8.repair-result.json"), r#"{"mode":"repair","stamp":8,"ok":true,"created":[{"name":"Pathweft Protect m8-r100-1 in","path":"C:\\Users\\other\\java.exe","dir":"in","action":"block","profiles":7}]}"#).unwrap();
        finish(&dir, &store, "repair", 8, 101).unwrap();
        let (rule, origin): (String, String) = s.conn.query_row("SELECT rule, origin FROM rules", [], |r| Ok((r.get(0)?, r.get(1)?))).unwrap();
        assert_eq!((rule.as_str(), origin.as_str()), ("Pathweft Protect m8-r100-1 in", "migration:8"));
        let created: i64 = s.conn.query_row("SELECT created FROM migrations WHERE stamp=8", [], |r| r.get(0)).unwrap();
        assert_eq!(created, 2);
        // The move's own result is untouched.
        assert_eq!(read_json(&dir.join("migration-8.result.json")).unwrap()["created"], json!([]));
    }

    #[test]
    fn the_repair_script_checks_the_backup_before_adding_and_keeps_the_undo_prefix() {
        let start = SCRIPT.find("$job.mode -eq 'repair'").unwrap();
        let check = SCRIPT[start..].find("in the backup\"").unwrap();
        let add = SCRIPT[start..].find("$fw.Rules.Add($r)").unwrap();
        assert!(check < add);
        assert!(SCRIPT.contains("Pathweft Protect m$($job.stamp)-r$($job.repair)-$i $($c.dir)"));
        assert!(SCRIPT.contains("$prefix = \"Pathweft Protect m$($job.stamp)-\""));
    }
}
