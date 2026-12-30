//! Pathweft downloads service (`pathweft-downloadd`).
//!
//! Embeds vendored `aria2-rust` (https://github.com/balovess/aria2_rust, commit 2fc9ecef50)
//! as a per-user background process without a console window (docs/DOWNLOADS.md).

#![windows_subsystem = "windows"]

#[cfg(test)]
mod engine_queue_tests;
#[cfg(test)]
mod log_tests;
mod folders;
mod from_pages;
mod links;
mod mega;
mod modules;
mod options;
mod proxy_sync;
mod resolver;
#[cfg(test)]
mod resume_tests;
mod rpc_client;
mod schedule;
mod server;
mod settings;
mod testing;
mod torbox;
mod win;

use aria2::app::App;
use aria2::app::cli::CliArgs;
use modules::byparr::ByparrModule;
use modules::site_auth::SiteAuthModule;
use links::Links;
use modules::{DownloadModule, FailedBaseline, ModuleRunner, OwnedGids};
use rand::Rng;
use resolver::web::{Clients, ProxyConfig};
use rpc_client::RpcClient;
use serde::{Deserialize, Serialize};
use server::ServiceState;
use settings::Settings;
use std::collections::{BTreeMap, HashSet};
use std::net::TcpListener;
use std::path::{Path, PathBuf};
use std::sync::{Arc, RwLock};
use std::time::{Duration, SystemTime, UNIX_EPOCH};
use tokio::sync::watch;

const ENGINE_ID: &str = "aria2-rust 0.3.15 2fc9ecef50";

#[derive(Debug, Clone, Serialize, Deserialize)]
struct RpcInfo {
    port: u16,
    /// Pathweft's own calls (server.rs), with the same secret.
    #[serde(default)]
    resolver: u16,
    secret: String,
    pid: u32,
    engine: String,
    started: String,
}

enum Command {
    Version,
    Run { profile: PathBuf },
    Stop { profile: Option<PathBuf> },
}

fn parse_args() -> Result<Command, String> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if args.iter().any(|a| a == "--version" || a == "-V") {
        return Ok(Command::Version);
    }

    let mut is_stop = false;
    let mut profile: Option<PathBuf> = None;
    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "run" => i += 1,
            "stop" => {
                is_stop = true;
                i += 1;
            }
            "--profile" => {
                if i + 1 >= args.len() {
                    return Err("missing value for --profile".to_string());
                }
                profile = Some(PathBuf::from(&args[i + 1]));
                i += 2;
            }
            other if other.starts_with("--profile=") => {
                let val = &other["--profile=".len()..];
                if val.is_empty() {
                    return Err("empty value for --profile".to_string());
                }
                profile = Some(PathBuf::from(val));
                i += 1;
            }
            other => return Err(format!("unexpected argument: {other}")),
        }
    }

    if is_stop {
        Ok(Command::Stop { profile })
    } else {
        let profile = profile.ok_or_else(|| "missing required --profile <path>".to_string())?;
        Ok(Command::Run { profile })
    }
}

fn pick_free_loopback_port() -> Result<u16, String> {
    let listener = TcpListener::bind("127.0.0.1:0")
        .map_err(|e| format!("failed to bind 127.0.0.1:0: {e}"))?;
    let port = listener
        .local_addr()
        .map_err(|e| format!("failed to read local_addr: {e}"))?
        .port();
    drop(listener);
    Ok(port)
}

fn generate_secret_hex() -> String {
    let mut bytes = [0u8; 32];
    rand::rng().fill_bytes(&mut bytes);
    hex::encode(bytes)
}

fn utc_now_iso8601() -> String {
    let secs = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs();
    let days = (secs / 86_400) as i64;
    let rem = secs % 86_400;
    let hour = rem / 3600;
    let minute = (rem % 3600) / 60;
    let second = rem % 60;

    let z = days + 719_468;
    let era = if z >= 0 { z } else { z - 146_096 } / 146_097;
    let doe = (z - era * 146_097) as u64;
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let y = (yoe as i64) + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    let year = if m <= 2 { y + 1 } else { y };
    format!("{year:04}-{m:02}-{d:02}T{hour:02}:{minute:02}:{second:02}Z")
}

/// Check `<profile>\downloads\enabled.txt`: must exist and contain `"1"` (#219).
fn is_downloads_enabled(downloads_dir: &Path) -> bool {
    let path = downloads_dir.join("enabled.txt");
    std::fs::read_to_string(path)
        .map(|s| s.trim() == "1")
        .unwrap_or(false)
}

/// Create temp file with owner+SYSTEM-only ACL at creation time, write, then rename (#221).
fn write_rpc_json_secure(path: &Path, info: &RpcInfo) -> Result<(), String> {
    // A new temp name each time (CREATE_NEW refuses an existing file); std::fs::rename
    // replaces rpc.json atomically (MoveFileExW with MOVEFILE_REPLACE_EXISTING) and the
    // moved file keeps the restricted descriptor it was created with.
    let tmp = path.with_extension(format!("json.{}.{}.tmp", info.pid, &generate_secret_hex()[..8]));
    let data = serde_json::to_vec_pretty(info)
        .map_err(|e| format!("failed to serialize rpc.json: {e}"))?;
    win::write_file_with_owner_system_acl(&tmp, &data)?;
    if let Err(e) = std::fs::rename(&tmp, path) {
        let _ = std::fs::remove_file(&tmp);
        return Err(format!("failed to rename rpc.json: {e}"));
    }
    Ok(())
}

async fn wait_for_rpc_ready(rpc: &RpcClient, engine_handle: &tokio::task::JoinHandle<i32>) -> bool {
    for _ in 0..100 {
        if engine_handle.is_finished() {
            return false;
        }
        if rpc.get_version().await.is_ok() {
            return true;
        }
        tokio::time::sleep(Duration::from_millis(100)).await;
    }
    false
}

/// The failures present now go into Byparr's baseline; false when they cannot be read (#229).
/// Byparr starts Off for the modules and turns On only after this succeeds, at start or at a
/// later reconciler tick.
async fn take_failed_baseline(rpc: &RpcClient, failed_baseline: &FailedBaseline) -> bool {
    match modules::snapshot_failed(rpc).await {
        Ok(gids) => {
            if let Ok(mut b) = failed_baseline.lock() {
                b.extend(gids);
            }
            true
        }
        Err(e) => {
            tracing::warn!("Byparr stays Off for now: failed downloads not readable: {e}");
            false
        }
    }
}

/// Every 2 s (#228, #219, #244): Downloads turned off stops the service gracefully; the
/// modules always see the current settings (their state does not wait for the engine); the
/// engine options are applied until the engine accepts them (a failed apply is retried at the
/// next tick, compared with what the engine last accepted, not with the file's last state).
/// Byparr turned On (#229): the failures present now go into the baseline BEFORE the On setting
/// is published to the modules; if they cannot be read, Byparr stays Off for the modules until a
/// later tick reads them (the other settings still apply). Startup follows the same rule.
fn read_proxy_password(settings: &Settings) -> Option<String> {
    if !settings.proxy.enabled || settings.proxy.address.trim().is_empty() {
        return None;
    }
    let target = testing::OVERRIDES.proxy_credential()?;
    win::read_credential(&target)
}

fn proxy_config_from(settings: &Settings, password: Option<String>) -> Option<ProxyConfig> {
    if !settings.proxy.enabled {
        return None;
    }
    Some(ProxyConfig {
        enabled: true,
        address: settings.proxy.address.trim().to_string(),
        user: settings.proxy.user.trim().to_string(),
        password,
        bypass: settings.proxy.bypass.clone(),
    })
}

/// Which rule the engine starts downloads by (DL-48). Asked at every look, not only when the choice changes: a number chosen while the
/// one before it had not arrived counts instead of it, and by speed the engine's number never admits anything.
fn follow_choice(permits: &aria2_core::request::request_group_man::StartPermits, s: &Settings) {
    if s.concurrent_below_kbps > 0 {
        permits.enable();
    } else if permits.is_enabled() {
        permits.end_at(s.max_concurrent.max(1));
    }
}

fn spawn_settings_reconciler(
    rpc: RpcClient,
    shared_settings: Arc<RwLock<Settings>>,
    shared_clients: Arc<RwLock<Clients>>,
    shared_state: Arc<RwLock<ServiceState>>,
    failed_baseline: FailedBaseline,
    permits: Arc<aria2_core::request::request_group_man::StartPermits>,
    downloads_dir: PathBuf,
    initial_applied: Settings,
    initial_sched: schedule::ScheduleState,
    initial_proxy_pw: Option<String>,
    mut shutdown_rx: watch::Receiver<bool>,
) -> tokio::task::JoinHandle<()> {
    let settings_path = downloads_dir.join("settings.json");
    tokio::spawn(async move {
        let startup_engine: BTreeMap<String, String> = initial_applied.engine.clone();
        // Monotonically growing set of all engine keys seen since start (so removed options keep their restart state).
        let mut seen_engine_keys: HashSet<String> = initial_applied.engine.keys().cloned().collect();
        let mut byparr_on = initial_applied.byparr.enabled;
        let mut last_proxy_cfg = proxy_config_from(&initial_applied, initial_proxy_pw.clone());
        let (mut engine_applied, _) = initial_applied.to_global_options(
            initial_proxy_pw.as_deref(),
            &initial_sched,
            &startup_engine,
            &seen_engine_keys,
        );
        let mut proxy = proxy_sync::ProxySync::new(&downloads_dir, &engine_applied);
        let mut usable = (initial_applied, BTreeMap::new());
        let mut interval = tokio::time::interval(Duration::from_secs(2));
        interval.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
        loop {
            tokio::select! {
                _ = shutdown_rx.changed() => {
                    if *shutdown_rx.borrow() {
                        break;
                    }
                }
                _ = interval.tick() => {
                    if !is_downloads_enabled(&downloads_dir) {
                        tracing::info!("Downloads turned off: shutting down");
                        let _ = rpc.save_session().await;
                        let _ = rpc.shutdown().await;
                        continue;
                    }
                    // What was in force stays while the file cannot be used.
                    let problem = match Settings::load(&settings_path) {
                        Ok(read) => { usable = read; None }
                        Err(e) => Some(e),
                    };
                    let (current, mut refused) = usable.clone();
                    if let Some(e) = problem {
                        refused.insert("settings".to_string(), e);
                    }
                    let sched = schedule::evaluate(&current.schedule, win::local_time());
                    let proxy_pw = read_proxy_password(&current);
                    let proxy_cfg = proxy_config_from(&current, proxy_pw.clone());
                    if proxy_cfg != last_proxy_cfg {
                        match Clients::new_with_proxy(testing::OVERRIDES.routes.clone(), proxy_cfg.clone()) {
                            Ok(new_clients) => {
                                if let Ok(mut guard) = shared_clients.write() {
                                    *guard = new_clients;
                                }
                                last_proxy_cfg = proxy_cfg;
                            }
                            Err(e) => tracing::warn!("proxy client rebuild failed: {e}"),
                        }
                    }

                    let mut effective = current.clone();
                    if current.byparr.enabled
                        && !byparr_on
                        && !take_failed_baseline(&rpc, &failed_baseline).await
                    {
                        effective.byparr.enabled = false;
                    }
                    byparr_on = effective.byparr.enabled;
                    // Before the settings are published or sent, so that the old number never admits anything.
                    follow_choice(&permits, &current);
                    if let Ok(mut guard) = shared_settings.write() {
                        if *guard != effective {
                            *guard = effective;
                        }
                    }

                    seen_engine_keys.extend(current.engine.keys().cloned());
                    let (opts, restart) = current.to_global_options(
                        proxy_pw.as_deref(),
                        &sched,
                        &startup_engine,
                        &seen_engine_keys,
                    );
                    if let Ok(mut st) = shared_state.write() {
                        st.restart = restart;
                        st.refused = refused;
                        st.schedule_on = sched.on;
                        st.schedule_until = sched.until.clone();
                        st.proxy_warning = current.proxy_engine_warning();
                    }
                    if opts == engine_applied {
                        if let Err(e) = proxy.follow(&rpc, &opts).await {
                            tracing::warn!("the changed proxy did not reach every download, retried in 2 s: {}", aria2_core::session::session_entry::text_for_log(&e));
                        }
                        continue;
                    }
                    let _ = std::fs::create_dir_all(&current.dir);
                    match rpc.change_global_option(&opts).await {
                        Ok(_) => {
                            engine_applied = opts;
                            interval.reset_immediately(); // the proxy's second half follows at once
                        }
                        Err(e) => {
                            // The engine may have taken it anyway: forget what it last accepted,
                            // so the next tick applies the current options again (#228).
                            engine_applied.clear();
                            tracing::warn!("settings apply failed, retried in 2 s: {}", aria2_core::session::session_entry::text_for_log(&e));
                        }
                    }
                }
            }
        }
    })
}

fn spawn_module_runner(
    downloads_dir: &Path,
    rpc: RpcClient,
    shared_settings: Arc<RwLock<Settings>>,
    failed_baseline: FailedBaseline,
    owned: OwnedGids,
    shutdown_rx: watch::Receiver<bool>,
) -> tokio::task::JoinHandle<()> {
    let mut mods: Vec<Box<dyn DownloadModule>> = Vec::new();
    if let Ok(byparr) = ByparrModule::new() {
        mods.push(Box::new(byparr));
    }
    mods.push(Box::new(SiteAuthModule::new()));
    let runner = ModuleRunner::new(downloads_dir, mods);
    tokio::spawn(async move {
        runner.run(rpc, shared_settings, failed_baseline, owned, shutdown_rx).await;
    })
}

/// The guard that makes this the profile's one instance, or the exit code.
fn only_instance(profile: &Path) -> Result<win::MutexGuard, i32> {
    match win::acquire_single_instance_mutex(&win::derive_mutex_name(profile)) {
        Ok(Some(guard)) => Ok(guard),
        Ok(None) => {
            eprintln!("pathweft-downloadd is already running for this profile");
            Err(2)
        }
        Err(e) => {
            eprintln!("failed to acquire single-instance mutex: {e}");
            Err(1)
        }
    }
}

/// The installer's stop event (docs/DOWNLOADS.md, `stop` without a profile) shuts the engine down.
fn spawn_stop_listener(stop_event: Arc<win::StopEvent>, rpc: RpcClient, shutdown_rx: watch::Receiver<bool>) -> tokio::task::JoinHandle<()> {
    tokio::spawn(async move {
        let _ = tokio::task::spawn_blocking(move || stop_event.wait_forever()).await;
        if !*shutdown_rx.borrow() {
            let _ = rpc.shutdown().await;
        }
    })
}

/// Pathweft's own part beside the engine: resolved links, the calls on the second port (its number is returned) and Click'n'Load.
async fn start_links(
    rpc: &RpcClient,
    clients: Arc<RwLock<Clients>>,
    settings: &Arc<RwLock<Settings>>,
    state: Arc<RwLock<ServiceState>>,
    permits: Arc<aria2_core::request::request_group_man::StartPermits>,
    downloads_dir: &Path,
    profile: &Path,
    secret: &str,
    owned: &OwnedGids,
    shutdown_rx: &watch::Receiver<bool>,
) -> Result<(u16, Vec<tokio::task::JoinHandle<()>>), String> {
    resolver::ext::init(downloads_dir);
    let links = Links::new(rpc.clone(), clients, Arc::clone(settings), permits, downloads_dir, Arc::clone(owned))?;
    links.serve_modules();
    // Before the first round closes a move and the modules read their notes.
    modules::drop_answered(downloads_dir, &links.moved_on(modules::open_sign_ins(downloads_dir)).await);
    let event = win::derive_grab_event_name(profile);
    let _ = links.ask_event.set(event.clone());
    let api = server::Api::new(secret, Arc::clone(&links), state, event);
    let (port, server) = server::serve(Arc::clone(&api), shutdown_rx.clone()).await?;
    let click = tokio::spawn(server::click_n_load_port(api, Arc::clone(settings), shutdown_rx.clone()));
    let daily = spawn_daily_host_updater(Arc::clone(&links), Arc::clone(settings), shutdown_rx.clone());
    Ok((port, vec![tokio::spawn(links.run(shutdown_rx.clone())), click, server, daily]))
}

/// HOST-03: when `hosts.dailyUpdate` is on, check for updated host scripts once every 24 hours.
fn spawn_daily_host_updater(
    links: Arc<Links>,
    settings: Arc<RwLock<Settings>>,
    mut shutdown_rx: watch::Receiver<bool>,
) -> tokio::task::JoinHandle<()> {
    tokio::spawn(async move {
        let mut interval = tokio::time::interval(Duration::from_secs(24 * 3600));
        interval.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
        // First tick fires immediately; wait a minute after startup before checking.
        interval.tick().await;
        tokio::select! {
            _ = tokio::time::sleep(Duration::from_secs(60)) => {}
            _ = shutdown_rx.changed() => if *shutdown_rx.borrow() { return },
        }
        loop {
            let enabled = settings.read().is_ok_and(|s| s.hosts.daily_update);
            if enabled {
                let web = links.web();
                let base = resolver::ext::update::HOSTS_UPDATE_BASE;
                match resolver::ext::update::update_hosts(&web, links.data_dir(), base).await {
                    Ok(s) if s.updated > 0 => {
                        resolver::ext::registry().reload();
                        tracing::info!("updated {} host script(s)", s.updated);
                    }
                    Ok(_) => {}
                    Err(e) => tracing::warn!("daily host update failed: {e}"),
                }
            }
            tokio::select! {
                _ = interval.tick() => {}
                _ = shutdown_rx.changed() => if *shutdown_rx.borrow() { return },
            }
        }
    })
}

/// The engine's start arguments. An engine option must never keep the service from starting (DL-19): when the engine does not take
/// them, it starts without the options from the settings, and they are named as refused.
fn engine_arguments(
    settings: &mut Settings,
    refused: &mut BTreeMap<String, String>,
    port: u16,
    secret: &str,
    downloads_dir: &Path,
    proxy_password: Option<&str>,
    sched: &schedule::ScheduleState,
) -> Option<CliArgs> {
    let first = match CliArgs::try_parse_from(settings.build_aria2_argv(port, secret, downloads_dir, proxy_password, sched, true)) {
        Ok(c) => return Some(c),
        Err(e) => e,
    };
    let reason = first.to_string().lines().next().unwrap_or("Refused by the engine").trim().to_string();
    for k in settings.engine.keys() {
        tracing::warn!("ignoring engine option '{k}' after CLI parse failure");
        refused.insert(k.clone(), reason.clone());
    }
    settings.engine.clear();
    CliArgs::try_parse_from(settings.build_aria2_argv(port, secret, downloads_dir, proxy_password, sched, false))
        .map_err(|e| eprintln!("failed to parse internal aria2 arguments: {e}"))
        .ok()
}

/// The value, or None with its error in the service's error output.
fn or_said<T, E: std::fmt::Display>(outcome: Result<T, E>) -> Option<T> {
    outcome.map_err(|e| eprintln!("{e}")).ok()
}

/// Starts the engine. By speed (DL-48) its permits are on from the first moment, so the number never admits anything.
fn start_engine(cli: CliArgs, by_speed: bool, downloads_dir: &Path) -> Result<(Arc<aria2_core::request::request_group_man::StartPermits>, tokio::task::JoinHandle<i32>), String> {
    links::filter_session(downloads_dir)?;
    links::lend_keys(downloads_dir);
    let unchosen = links::waiting_for_choice(downloads_dir)?;
    let mut app = App::new();
    app.wait_for_choice(unchosen);
    let permits = app.start_permits();
    if by_speed {
        permits.enable();
    }
    Ok((permits, tokio::spawn(async move { app.run(cli).await })))
}

fn first_state(refused: BTreeMap<String, String>, sched: &schedule::ScheduleState, s: &Settings) -> ServiceState {
    ServiceState { restart: Vec::new(), refused, schedule_on: sched.on, schedule_until: sched.until.clone(), proxy_warning: s.proxy_engine_warning() }
}

async fn run_service(profile: PathBuf) -> i32 {
    let downloads_dir = profile.join("downloads");
    if !is_downloads_enabled(&downloads_dir) {
        return 0;
    }
    let logs_dir = downloads_dir.join("logs");
    let created = std::fs::create_dir_all(&logs_dir).map_err(|e| format!("failed to create {}: {e}", logs_dir.display()));
    if or_said(created).is_none() {
        return 1;
    }

    let _mutex_guard = match only_instance(&profile) {
        Ok(guard) => guard,
        Err(code) => return code,
    };

    let Some(port) = or_said(pick_free_loopback_port()) else { return 1 };
    let secret = generate_secret_hex();
    let settings_path = downloads_dir.join("settings.json");
    let rpc_json_path = downloads_dir.join("rpc.json");

    let (mut initial_settings, mut initial_refused) = Settings::load(&settings_path)
        .unwrap_or_else(|e| (Settings::closed(), BTreeMap::from([("settings".to_string(), e)])));
    let _ = std::fs::create_dir_all(&initial_settings.dir);
    let initial_sched = schedule::evaluate(&initial_settings.schedule, win::local_time());
    let initial_proxy_pw = read_proxy_password(&initial_settings);
    let clients = Clients::new_with_proxy(testing::OVERRIDES.routes.clone(), proxy_config_from(&initial_settings, initial_proxy_pw.clone()));
    let Some(clients) = or_said(clients) else { return 1 };
    let initial_clients = Arc::new(RwLock::new(clients));

    let Some(cli) = engine_arguments(&mut initial_settings, &mut initial_refused, port, &secret, &downloads_dir, initial_proxy_pw.as_deref(), &initial_sched) else { return 1 };

    let shared_state = Arc::new(RwLock::new(first_state(initial_refused, &initial_sched, &initial_settings)));

    let Some(rpc) = or_said(RpcClient::new(port, &secret)) else { return 1 };

    let Some(stop_event) = or_said(win::StopEvent::create(std::process::id()).map_err(|e| format!("failed to create stop event: {e}"))) else { return 1 };
    let stop_event = Arc::new(stop_event);

    let mut startup_settings = initial_settings.clone();
    startup_settings.byparr.enabled = false;
    let shared_settings = Arc::new(RwLock::new(startup_settings.clone()));
    let (shutdown_tx, shutdown_rx) = watch::channel(false);
    let Some((permits, engine_handle)) = or_said(start_engine(cli, initial_settings.concurrent_below_kbps > 0, &downloads_dir)) else { return 1 };

    if !wait_for_rpc_ready(&rpc, &engine_handle).await {
        let _ = shutdown_tx.send(true);
        stop_event.signal();
        engine_handle.abort();
        return engine_handle.await.unwrap_or(1).max(1);
    }

    let failed_baseline: FailedBaseline = Arc::default();
    if initial_settings.byparr.enabled && take_failed_baseline(&rpc, &failed_baseline).await {
        startup_settings.byparr.enabled = true;
        if let Ok(mut guard) = shared_settings.write() {
            guard.byparr.enabled = true;
        }
    }

    // The state of links.rs is read before Byparr's first look, so it leaves those downloads alone.
    let owned = OwnedGids::default();
    let (resolver, own_tasks) = match start_links(
        &rpc,
        Arc::clone(&initial_clients),
        &shared_settings,
        Arc::clone(&shared_state),
        Arc::clone(&permits),
        &downloads_dir,
        &profile,
        &secret,
        &owned,
        &shutdown_rx,
    )
    .await
    {
        Ok(s) => s,
        Err(e) => {
            eprintln!("{e}");
            let _ = rpc.shutdown().await;
            let _ = engine_handle.await;
            return 1;
        }
    };

    let rpc_info = RpcInfo {
        port,
        resolver,
        secret,
        pid: std::process::id(),
        engine: ENGINE_ID.to_string(),
        started: utc_now_iso8601(),
    };
    if or_said(write_rpc_json_secure(&rpc_json_path, &rpc_info)).is_none() {
        let _ = rpc.shutdown().await;
        let _ = engine_handle.await;
        return 1;
    }
    if !is_downloads_enabled(&downloads_dir) {
        // Turned off while starting (a `stop` then found no rpc.json): do not run on.
        let _ = rpc.shutdown().await;
        let _ = engine_handle.await;
        remove_rpc_json_if_ours(&rpc_json_path, std::process::id());
        return 0;
    }

    let session_end_guard = spawn_sign_out_listener(&rpc);

    let watcher_handle = spawn_settings_reconciler(
        rpc.clone(),
        Arc::clone(&shared_settings),
        initial_clients,
        shared_state,
        Arc::clone(&failed_baseline),
        permits,
        downloads_dir.clone(),
        startup_settings,
        initial_sched,
        initial_proxy_pw,
        shutdown_rx.clone(),
    );
    let module_handle = spawn_module_runner(
        &downloads_dir,
        rpc.clone(),
        Arc::clone(&shared_settings),
        failed_baseline,
        owned,
        shutdown_rx.clone(),
    );
    let stop_event_handle = spawn_stop_listener(Arc::clone(&stop_event), rpc.clone(), shutdown_rx.clone());

    let exit_code = engine_handle.await.unwrap_or(1);
    let _ = shutdown_tx.send(true);
    stop_event.signal();
    if let Some(guard) = session_end_guard {
        guard.close();
    }
    let _ = watcher_handle.await;
    let _ = module_handle.await;
    for task in own_tasks {
        let _ = task.await;
    }
    let _ = stop_event_handle.await;
    remove_rpc_json_if_ours(&rpc_json_path, std::process::id());
    exit_code
}

/// Sign-out (#223): a query saves the session and keeps running (it may be cancelled); the
/// confirmed end saves and shuts down.
fn spawn_sign_out_listener(rpc: &RpcClient) -> Option<win::SessionEndGuard> {
    let rt_handle = tokio::runtime::Handle::current();
    let (rpc_q, rpc_e) = (rpc.clone(), rpc.clone());
    let (rt_q, rt_e) = (rt_handle.clone(), rt_handle);
    match win::spawn_session_end_listener(
        move || {
            let rpc = rpc_q.clone();
            rt_q.block_on(async move {
                let _ = tokio::time::timeout(Duration::from_secs(3), rpc.save_session()).await;
            });
        },
        move || {
            let rpc = rpc_e.clone();
            rt_e.block_on(async move {
                let _ = tokio::time::timeout(Duration::from_secs(3), rpc.save_session()).await;
                let _ = tokio::time::timeout(Duration::from_secs(2), rpc.shutdown()).await;
            });
        },
    ) {
        Ok(guard) => Some(guard),
        Err(e) => {
            tracing::warn!("sign-out listener unavailable, relying on periodic saves: {e}");
            None
        }
    }
}

/// Remove rpc.json only while it still describes `pid` (a newer instance may have replaced it).
fn remove_rpc_json_if_ours(path: &Path, pid: u32) {
    let ours = std::fs::read_to_string(path)
        .ok()
        .and_then(|raw| serde_json::from_str::<RpcInfo>(&raw).ok())
        .is_some_and(|info| info.pid == pid);
    if ours {
        let _ = std::fs::remove_file(path);
    }
}

async fn stop_service(profile: Option<PathBuf>) -> i32 {
    let Some(profile) = profile else {
        return match win::stop_matching_instances(15_000) {
            Ok(()) => 0,
            Err(e) => {
                eprintln!("{e}");
                1
            }
        };
    };

    let rpc_json_path = profile.join("downloads").join("rpc.json");
    let raw = match std::fs::read_to_string(&rpc_json_path) {
        Ok(s) => s,
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => return 3,
        Err(e) => {
            eprintln!("cannot read {}: {e}", rpc_json_path.display());
            return 1;
        }
    };
    let info: RpcInfo = match serde_json::from_str(&raw) {
        Ok(i) => i,
        Err(_) => return 1,
    };

    if win::pid_state(info.pid) == win::PidState::Gone {
        remove_rpc_json_if_ours(&rpc_json_path, info.pid);
        return 3;
    }

    let rpc = match RpcClient::new(info.port, &info.secret) {
        Ok(c) => c,
        Err(_) => return 1,
    };

    // One 15 s deadline for the whole stop: graceful shutdown first, then forced.
    let deadline = std::time::Instant::now() + Duration::from_secs(15);
    let left = |reserve: u64| {
        deadline
            .saturating_duration_since(std::time::Instant::now())
            .saturating_sub(Duration::from_secs(reserve))
    };
    let graceful = matches!(
        tokio::time::timeout(left(3), rpc.shutdown()).await,
        Ok(Ok(_))
    );
    let grace_end = if graceful {
        deadline - Duration::from_secs(3)
    } else {
        std::time::Instant::now()
    };
    let mut gone = tokio::task::spawn_blocking({
        let pid = info.pid;
        move || win::wait_until_gone(pid, grace_end)
    })
    .await
    .unwrap_or(false);
    if !gone {
        let _ = tokio::time::timeout(left(1), rpc.force_shutdown()).await;
        gone = tokio::task::spawn_blocking({
            let pid = info.pid;
            move || win::wait_until_gone(pid, deadline)
        })
        .await
        .unwrap_or(false);
    }
    if !gone {
        eprintln!("the downloads service (pid {}) did not exit", info.pid);
        return 1;
    }
    remove_rpc_json_if_ours(&rpc_json_path, info.pid);
    0
}

fn main() {
    let _ = rustls::crypto::ring::default_provider().install_default();

    let cmd = match parse_args() {
        Ok(c) => c,
        Err(e) => {
            eprintln!("{e}");
            std::process::exit(1);
        }
    };

    if matches!(cmd, Command::Version) {
        println!(
            "pathweft-downloadd {} ({ENGINE_ID})",
            env!("CARGO_PKG_VERSION")
        );
        return;
    }

    let exit_code = std::thread::Builder::new()
        .name("pathweft-downloadd-main".into())
        .stack_size(8 * 1024 * 1024)
        .spawn(move || {
            let rt = tokio::runtime::Builder::new_multi_thread()
                .worker_threads(4) // some file work runs on them: a drive that is slow for a moment must not hold them all
                .enable_all()
                .build()
                .expect("failed to create Tokio runtime");
            rt.block_on(async move {
                match cmd {
                    Command::Run { profile } => run_service(profile).await,
                    Command::Stop { profile } => stop_service(profile).await,
                    Command::Version => 0,
                }
            })
        })
        .expect("failed to spawn main thread")
        .join()
        .unwrap_or(1);

    aria2_core::log::close();
    std::process::exit(exit_code);
}

#[cfg(test)]
mod choice_tests {
    use super::*;

    /// #474: 5 was in force, 2 never arrived, then 3 was chosen.
    #[test]
    fn a_number_chosen_before_the_last_one_arrived_is_the_one_waited_for() {
        let permits = aria2_core::request::request_group_man::StartPermits::new();
        let chosen = |kbps, number| Settings { concurrent_below_kbps: kbps, max_concurrent: number, ..Settings::default() };
        follow_choice(&permits, &chosen(500, 5));
        follow_choice(&permits, &chosen(0, 2));
        assert!(!permits.settle(5) && permits.is_enabled());
        follow_choice(&permits, &chosen(0, 3));
        assert!(permits.settle(3) && !permits.is_enabled());
        follow_choice(&permits, &chosen(0, 3));
        assert!(!permits.is_enabled());
    }
}
