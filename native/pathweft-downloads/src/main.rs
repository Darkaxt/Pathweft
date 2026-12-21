//! Pathweft downloads service (`pathweft-downloadd`).
//!
//! Embeds vendored `aria2-rust` (https://github.com/balovess/aria2_rust, commit 2fc9ecef50)
//! as a per-user background process without a console window (docs/DOWNLOADS.md).

#![windows_subsystem = "windows"]

mod modules;
mod rpc_client;
mod settings;
mod win;

use aria2::app::App;
use aria2::app::cli::CliArgs;
use modules::byparr::ByparrModule;
use modules::{DownloadModule, ModuleRunner};
use rand::Rng;
use rpc_client::RpcClient;
use serde::{Deserialize, Serialize};
use settings::Settings;
use std::net::TcpListener;
use std::path::{Path, PathBuf};
use std::sync::{Arc, RwLock};
use std::time::{Duration, SystemTime, UNIX_EPOCH};
use tokio::sync::watch;

const ENGINE_ID: &str = "aria2-rust 0.3.15 2fc9ecef50";

#[derive(Debug, Clone, Serialize, Deserialize)]
struct RpcInfo {
    port: u16,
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
    let tmp = path.with_extension("json.tmp");
    let data = serde_json::to_vec_pretty(info)
        .map_err(|e| format!("failed to serialize rpc.json: {e}"))?;
    win::write_file_with_owner_system_acl(&tmp, &data)?;
    if path.exists() {
        let _ = std::fs::remove_file(path);
    }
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

/// Reconcile `settings.json` against the last successfully applied settings every 2 s (#228, #244).
fn spawn_settings_reconciler(
    rpc: RpcClient,
    shared_settings: Arc<RwLock<Settings>>,
    settings_path: PathBuf,
    initial_applied: Settings,
    mut shutdown_rx: watch::Receiver<bool>,
) -> tokio::task::JoinHandle<()> {
    tokio::spawn(async move {
        let mut last_applied = initial_applied;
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
                    let current = Settings::load_or_default(&settings_path);
                    if current == last_applied {
                        continue;
                    }
                    let _ = std::fs::create_dir_all(&current.dir);
                    if let Ok(mut guard) = shared_settings.write() {
                        *guard = current.clone();
                    }
                    let opts = current.to_global_options();
                    match rpc.change_global_option(&opts).await {
                        Ok(_) => last_applied = current,
                        Err(e) => tracing::warn!("settings apply failed: {e}"),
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
    shutdown_rx: watch::Receiver<bool>,
) -> tokio::task::JoinHandle<()> {
    let mut mods: Vec<Box<dyn DownloadModule>> = Vec::new();
    if let Ok(byparr) = ByparrModule::new() {
        mods.push(Box::new(byparr));
    }
    let runner = ModuleRunner::new(downloads_dir, mods);
    tokio::spawn(async move {
        runner.run(rpc, shared_settings, shutdown_rx).await;
    })
}

async fn run_service(profile: PathBuf) -> i32 {
    let downloads_dir = profile.join("downloads");
    if !is_downloads_enabled(&downloads_dir) {
        return 0;
    }
    let logs_dir = downloads_dir.join("logs");
    if let Err(e) = std::fs::create_dir_all(&logs_dir) {
        eprintln!("failed to create {}: {e}", logs_dir.display());
        return 1;
    }

    let mutex_name = win::derive_mutex_name(&profile);
    let _mutex_guard = match win::acquire_single_instance_mutex(&mutex_name) {
        Ok(Some(guard)) => guard,
        Ok(None) => {
            eprintln!("pathweft-downloadd is already running for this profile");
            return 2;
        }
        Err(e) => {
            eprintln!("failed to acquire single-instance mutex: {e}");
            return 1;
        }
    };

    let port = match pick_free_loopback_port() {
        Ok(p) => p,
        Err(e) => {
            eprintln!("{e}");
            return 1;
        }
    };
    let secret = generate_secret_hex();
    let settings_path = downloads_dir.join("settings.json");
    let rpc_json_path = downloads_dir.join("rpc.json");

    let initial_settings = Settings::load_or_default(&settings_path);
    let _ = std::fs::create_dir_all(&initial_settings.dir);

    let argv = initial_settings.build_aria2_argv(port, &secret, &downloads_dir);
    let cli = match CliArgs::try_parse_from(argv) {
        Ok(c) => c,
        Err(e) => {
            eprintln!("failed to parse internal aria2 arguments: {e}");
            return 1;
        }
    };

    let rpc = match RpcClient::new(port, &secret) {
        Ok(c) => c,
        Err(e) => {
            eprintln!("{e}");
            return 1;
        }
    };

    let stop_event = match win::StopEvent::create(std::process::id()) {
        Ok(ev) => Arc::new(ev),
        Err(e) => {
            eprintln!("failed to create stop event: {e}");
            return 1;
        }
    };

    let shared_settings = Arc::new(RwLock::new(initial_settings.clone()));
    let (shutdown_tx, shutdown_rx) = watch::channel(false);
    let engine_handle = tokio::spawn(async move { App::new().run(cli).await });

    if !wait_for_rpc_ready(&rpc, &engine_handle).await {
        let _ = shutdown_tx.send(true);
        stop_event.signal();
        engine_handle.abort();
        let code = engine_handle.await.unwrap_or(1);
        return if code == 0 { 1 } else { code };
    }

    let rpc_info = RpcInfo {
        port,
        secret,
        pid: std::process::id(),
        engine: ENGINE_ID.to_string(),
        started: utc_now_iso8601(),
    };
    if let Err(e) = write_rpc_json_secure(&rpc_json_path, &rpc_info) {
        eprintln!("{e}");
        let _ = rpc.shutdown().await;
        let _ = engine_handle.await;
        return 1;
    }

    let rt_handle = tokio::runtime::Handle::current();
    let session_end_guard = {
        let rpc = rpc.clone();
        win::spawn_session_end_listener(move || {
            let rpc = rpc.clone();
            let _ = rt_handle.block_on(async move {
                let _ = tokio::time::timeout(Duration::from_secs(3), rpc.save_session()).await;
                let _ = tokio::time::timeout(Duration::from_secs(3), rpc.shutdown()).await;
            });
        })
        .ok()
    };

    let watcher_handle = spawn_settings_reconciler(
        rpc.clone(),
        Arc::clone(&shared_settings),
        settings_path,
        initial_settings,
        shutdown_rx.clone(),
    );
    let module_handle = spawn_module_runner(
        &downloads_dir,
        rpc.clone(),
        Arc::clone(&shared_settings),
        shutdown_rx.clone(),
    );
    let stop_event_handle = {
        let stop_event = Arc::clone(&stop_event);
        let rpc = rpc.clone();
        let shutdown_rx = shutdown_rx.clone();
        tokio::spawn(async move {
            let _ = tokio::task::spawn_blocking(move || stop_event.wait_forever()).await;
            if !*shutdown_rx.borrow() {
                let _ = rpc.shutdown().await;
            }
        })
    };

    let exit_code = engine_handle.await.unwrap_or(1);
    let _ = shutdown_tx.send(true);
    stop_event.signal();
    if let Some(guard) = session_end_guard {
        guard.close();
    }
    let _ = watcher_handle.await;
    let _ = module_handle.await;
    let _ = stop_event_handle.await;
    let _ = std::fs::remove_file(&rpc_json_path);
    exit_code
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
        Err(_) => return 3,
    };
    let info: RpcInfo = match serde_json::from_str(&raw) {
        Ok(i) => i,
        Err(_) => return 1,
    };

    if !win::is_pid_running(info.pid) {
        let _ = std::fs::remove_file(&rpc_json_path);
        return 3;
    }

    let rpc = match RpcClient::new(info.port, &info.secret) {
        Ok(c) => c,
        Err(_) => return 1,
    };

    if rpc.shutdown().await.is_err() {
        if !win::is_pid_running(info.pid) {
            let _ = std::fs::remove_file(&rpc_json_path);
            return 0;
        }
        return 1;
    }

    if !win::wait_for_pid_exit(info.pid, 15_000) {
        let _ = rpc.force_shutdown().await;
        let _ = win::wait_for_pid_exit(info.pid, 3_000);
    }

    if win::is_pid_running(info.pid) {
        return 1;
    }
    let _ = std::fs::remove_file(&rpc_json_path);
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
                .worker_threads(2)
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

    std::process::exit(exit_code);
}
