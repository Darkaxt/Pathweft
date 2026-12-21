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
            "run" => {
                i += 1;
            }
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
            other => {
                return Err(format!("unexpected argument: {other}"));
            }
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

/// Format current UTC time as ISO-8601 (`YYYY-MM-DDTHH:MM:SSZ`) without extra crates.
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

    // Howard Hinnant's civil_from_days algorithm (public domain).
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

fn file_mtime(path: &Path) -> Option<SystemTime> {
    std::fs::metadata(path).ok()?.modified().ok()
}

fn write_rpc_json_secure(path: &Path, info: &RpcInfo) -> Result<(), String> {
    let tmp = path.with_extension("json.tmp");
    let data = serde_json::to_vec_pretty(info)
        .map_err(|e| format!("failed to serialize rpc.json: {e}"))?;
    std::fs::write(&tmp, &data)
        .map_err(|e| format!("failed to write {}: {e}", tmp.display()))?;
    win::apply_owner_system_acl(&tmp)?;
    if path.exists() {
        let _ = std::fs::remove_file(path);
    }
    std::fs::rename(&tmp, path)
        .map_err(|e| format!("failed to rename rpc.json: {e}"))?;
    win::apply_owner_system_acl(path)?;
    Ok(())
}

async fn run_service(profile: PathBuf) -> i32 {
    let downloads_dir = profile.join("downloads");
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
    // DL-09: create download folder if missing, but do not fail startup if unwritable.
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

    let shared_settings = Arc::new(RwLock::new(initial_settings));
    let (shutdown_tx, shutdown_rx) = watch::channel(false);

    let engine_handle = tokio::spawn(async move { App::new().run(cli).await });

    // Poll aria2.getVersion up to 10 s until the RPC listener is ready.
    let mut ready = false;
    for _ in 0..100 {
        if engine_handle.is_finished() {
            break;
        }
        if rpc.get_version().await.is_ok() {
            ready = true;
            break;
        }
        tokio::time::sleep(Duration::from_millis(100)).await;
    }

    if !ready {
        let _ = shutdown_tx.send(true);
        stop_event.signal();
        engine_handle.abort();
        let code = engine_handle.await.unwrap_or(1);
        return if code == 0 { 1 } else { code };
    }

    let rpc_info = RpcInfo {
        port,
        secret: secret.clone(),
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

    // Settings watcher task (every 2 s).
    let watcher_handle = {
        let rpc = rpc.clone();
        let shared_settings = Arc::clone(&shared_settings);
        let settings_path = settings_path.clone();
        let mut shutdown_rx = shutdown_rx.clone();
        tokio::spawn(async move {
            let mut last_mtime = file_mtime(&settings_path);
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
                        let current_mtime = file_mtime(&settings_path);
                        if current_mtime != last_mtime {
                            last_mtime = current_mtime;
                            let updated = Settings::load_or_default(&settings_path);
                            let _ = std::fs::create_dir_all(&updated.dir);
                            let opts = updated.to_global_options();
                            if let Ok(mut guard) = shared_settings.write() {
                                *guard = updated;
                            }
                            let _ = rpc.change_global_option(&opts).await;
                        }
                    }
                }
            }
        })
    };

    // Module runner task (Byparr, etc.).
    let module_handle = {
        let mut mods: Vec<Box<dyn DownloadModule>> = Vec::new();
        if let Ok(byparr) = ByparrModule::new() {
            mods.push(Box::new(byparr));
        }
        let runner = ModuleRunner::new(&downloads_dir, mods);
        let rpc = rpc.clone();
        let shared_settings = Arc::clone(&shared_settings);
        let shutdown_rx = shutdown_rx.clone();
        tokio::spawn(async move {
            runner.run(rpc, shared_settings, shutdown_rx).await;
        })
    };

    // Stop-event watcher task (for `pathweft-downloadd.exe stop` without --profile).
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
        Err(_) => {
            let _ = std::fs::remove_file(&rpc_json_path);
            return 3;
        }
    };

    let rpc = match RpcClient::new(info.port, &info.secret) {
        Ok(c) => c,
        Err(_) => return 1,
    };

    if rpc.shutdown().await.is_err() {
        // Stale rpc.json or already stopped.
        let _ = std::fs::remove_file(&rpc_json_path);
        return 3;
    }

    if !win::wait_for_pid_exit(info.pid, 15_000) {
        let _ = rpc.force_shutdown().await;
        let _ = win::wait_for_pid_exit(info.pid, 3_000);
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
