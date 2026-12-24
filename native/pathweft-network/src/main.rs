//! pathweft-netd: Pathweft's network monitor service (docs/NETWORK-MONITOR.md).
//!
//! ```text
//! pathweft-netd service                          run under the service control manager
//! pathweft-netd console --data-dir PATH [--pipe NAME] [--exit-after SECONDS]
//!                                                collect in a terminal (elevated)
//! pathweft-netd install [--allow SID]...         register in place and start (elevated)
//! pathweft-netd stop                             stop and wait for exit (elevated)
//! pathweft-netd uninstall [--purge]              stop and remove (elevated)
//! pathweft-netd query [--pipe NAME] JSON         send one request, print the answer
//! pathweft-netd protect-reset                    remove every Pathweft Protect firewall rule (elevated)
//! pathweft-netd probe [--seconds S] [--spawn N]  ETW diagnosis (elevated): the service session
//!                                                and a network-only one, N known processes
//! ```

#[cfg(not(windows))]
fn main() {
    eprintln!("pathweft-netd runs on Windows only");
    std::process::exit(1);
}

#[cfg(windows)]
mod api;
#[cfg(windows)]
mod alerts;
#[cfg(windows)]
mod changes;
#[cfg(windows)]
mod clear;
#[cfg(windows)]
mod events;
#[cfg(windows)]
mod filter;
#[cfg(windows)]
mod modes;
#[cfg(windows)]
mod ops;
#[cfg(windows)]
mod options;
#[cfg(windows)]
mod suspicious;
#[cfg(windows)]
mod system;
#[cfg(windows)]
mod wall;
#[cfg(windows)]
mod watch;
#[cfg(windows)]
mod collector;
#[cfg(windows)]
mod config;
#[cfg(windows)]
mod etw;
#[cfg(windows)]
mod ffi;
#[cfg(windows)]
mod folders;
#[cfg(windows)]
mod identity;
#[cfg(windows)]
mod ifaces;
#[cfg(windows)]
mod install;
#[cfg(windows)]
mod log;
#[cfg(windows)]
mod lru;

/// NET-75: test builds count the heap bytes each thread holds, to measure cache entries.
#[cfg(all(windows, test))]
mod soak;
#[cfg(all(windows, test))]
mod heap_count {
    use std::alloc::{GlobalAlloc, Layout, System};
    use std::cell::Cell;
    use std::sync::atomic::{AtomicIsize, Ordering};

    /// Live heap bytes of the whole test process.
    static TOTAL: AtomicIsize = AtomicIsize::new(0);

    thread_local! {
        static NET: Cell<isize> = const { Cell::new(0) };
    }

    pub struct Counting;

    unsafe impl GlobalAlloc for Counting {
        unsafe fn alloc(&self, l: Layout) -> *mut u8 {
            let _ = NET.try_with(|n| n.set(n.get() + l.size() as isize));
            TOTAL.fetch_add(l.size() as isize, Ordering::Relaxed);
            unsafe { System.alloc(l) }
        }
        unsafe fn dealloc(&self, p: *mut u8, l: Layout) {
            let _ = NET.try_with(|n| n.set(n.get() - l.size() as isize));
            TOTAL.fetch_sub(l.size() as isize, Ordering::Relaxed);
            unsafe { System.dealloc(p, l) }
        }
        unsafe fn realloc(&self, p: *mut u8, l: Layout, size: usize) -> *mut u8 {
            let _ = NET.try_with(|n| n.set(n.get() + size as isize - l.size() as isize));
            TOTAL.fetch_add(size as isize - l.size() as isize, Ordering::Relaxed);
            unsafe { System.realloc(p, l, size) }
        }
    }

    #[global_allocator]
    static A: Counting = Counting;

    /// Live heap bytes across all threads.
    pub fn total() -> isize {
        TOTAL.load(Ordering::Relaxed)
    }

    /// Heap bytes this thread allocated and has not freed.
    pub fn held() -> isize {
        NET.with(|n| n.get())
    }
}
#[cfg(windows)]
mod migrate;
#[cfg(windows)]
mod net;
#[cfg(windows)]
mod pipe;
#[cfg(windows)]
mod procs;
#[cfg(windows)]
mod protect;
#[cfg(windows)]
mod service;
#[cfg(windows)]
mod store;
#[cfg(windows)]
mod timeutil;

#[cfg(windows)]
fn value(args: &[String], flag: &str) -> Option<String> {
    args.iter().position(|a| a == flag).and_then(|i| args.get(i + 1)).cloned()
}

#[cfg(windows)]
fn values(args: &[String], flag: &str) -> Vec<String> {
    args.windows(2).filter(|w| w[0] == flag).map(|w| w[1].clone()).collect()
}

#[cfg(windows)]
fn pipe_name(p: String) -> String {
    if p.starts_with(r"\\") {
        p
    } else {
        format!(r"\\.\pipe\{p}")
    }
}

#[cfg(windows)]
fn console(args: &[String]) -> Result<(), String> {
    log::init(None, true);
    let data_dir = value(args, "--data-dir").ok_or("console needs --data-dir PATH (the service's own folder is not used)")?;
    let opts = service::Options {
        data_dir: data_dir.into(),
        pipe: pipe_name(value(args, "--pipe").unwrap_or_else(|| "Pathweft.Network.Console.v1".into())),
        session: "Pathweft-Network-Console".into(),
    };
    // The console's pipe answers its own user too.
    let cfg_path = config::config_path(&opts.data_dir);
    std::fs::create_dir_all(&opts.data_dir).map_err(|e| format!("{}: {e}", opts.data_dir.display()))?;
    let mut cfg = config::Config::load(&cfg_path)?;
    if let Some(me) = ffi::current_user_sid() {
        if !cfg.allowed_users.iter().any(|u| u.eq_ignore_ascii_case(&me)) {
            cfg.allowed_users.push(me);
            cfg.save(&cfg_path)?;
        }
    }
    let exit_after = value(args, "--exit-after").and_then(|s| s.parse::<u64>().ok());
    let svc = service::run(opts)?;
    match exit_after {
        Some(s) => std::thread::sleep(std::time::Duration::from_secs(s)),
        None => loop {
            std::thread::sleep(std::time::Duration::from_secs(3600));
        },
    }
    service::shutdown(&svc);
    Ok(())
}

/// Runs real-time sessions side by side (provider sets and buffer variants),
/// starts `spawn` short processes, and prints per session the losses, the
/// delivery lag, and how many of the spawned processes' start and stop events
/// arrived. One JSON line each.
#[cfg(windows)]
fn probe(args: &[String]) -> Result<(), String> {
    use etw::{Consumer, Session, Tuning};
    use std::collections::HashMap;
    use std::sync::atomic::Ordering;
    use std::sync::{Arc, Mutex};
    use std::time::{Duration, Instant};
    log::init(None, true);
    let seconds = value(args, "--seconds").and_then(|s| s.parse::<u64>().ok()).unwrap_or(40).max(10);
    let spawn = value(args, "--spawn").and_then(|s| s.parse::<u32>().ok()).unwrap_or(100);
    let base = Tuning::default();
    // The service's own session (network, DNS, kernel process and image
    // events) beside a network-only session without kernel flags.
    let sets = vec![
        ("Pathweft-Probe-Service", etw::service_set(), base),
        ("Pathweft-Probe-Network", vec![etw::network_enable()], Tuning { system_process: false, ..base }),
    ];
    let mut running = Vec::new();
    for (name, set, tuning) in &sets {
        let collector = Arc::new(Mutex::new(collector::Collector::new(Box::new(procs::WinEnv::new()))));
        let consumer = Arc::new(Consumer::recording(collector));
        let session = Session::start_with(name, consumer, set, *tuning)?;
        running.push((*name, *tuning, session));
    }
    let began = Instant::now();
    let cmd = std::path::Path::new(&std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".into())).join(r"System32\cmd.exe");
    let pace = Duration::from_millis(seconds * 500 / u64::from(spawn.max(1)));
    let mut spawned: HashMap<u32, u32> = HashMap::new();
    for _ in 0..spawn {
        if let Ok(mut child) = std::process::Command::new(&cmd).args(["/c", "exit"]).spawn() {
            *spawned.entry(child.id()).or_default() += 1;
            let _ = child.wait();
        }
        std::thread::sleep(pace);
    }
    std::thread::sleep(Duration::from_secs(seconds).saturating_sub(began.elapsed()));
    let total: u32 = spawned.values().sum();
    println!("{}", serde_json::json!({"spawned": total, "distinct_pids": spawned.len(), "seconds": seconds}));
    for (name, tuning, mut session) in running {
        let losses = session.losses();
        session.stop();
        let c = session.consumer();
        let rec = c.record.as_ref().map(|r| r.lock().unwrap().clone()).unwrap_or_default();
        let mut seen: HashMap<(u16, u32), u32> = HashMap::new();
        for (id, pid) in &rec {
            *seen.entry((*id, *pid)).or_default() += 1;
        }
        let matched = |id: u16| spawned.iter().map(|(pid, n)| (*n).min(seen.get(&(id, *pid)).copied().unwrap_or(0))).sum::<u32>();
        println!(
            "{}",
            serde_json::json!({"session": name, "tuning": tuning, "losses": losses, "callbacks": c.events.load(Ordering::Relaxed),
                "delivery_lag_max_ms": c.lag_max_ms.load(Ordering::Relaxed),
                "process_events": {"starts": rec.iter().filter(|e| e.0 == 1).count(), "stops": rec.iter().filter(|e| e.0 == 2).count()},
                "spawned_seen": {"starts": matched(1), "stops": matched(2), "exe_paths": matched(10)}})
        );
    }
    Ok(())
}

#[cfg(windows)]
fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let cmd = args.first().map(String::as_str).unwrap_or("");
    let rest = &args[args.len().min(1)..];
    let result: Result<i32, String> = match cmd {
        "service" => service::dispatch().map(|_| 0),
        "console" => console(rest).map(|_| 0),
        "install" => install::install(&values(rest, "--allow")).map(|_| 0),
        "uninstall" => install::uninstall(rest.iter().any(|a| a == "--purge")).map(|_| 0),
        "stop" => install::stop_service().map(|_| 0),
        "probe" => probe(rest).map(|_| 0),
        "protect-reset" => {
            let summary = protect::reset_installed();
            println!("{summary}");
            Ok(if summary["failed"].as_array().is_some_and(|f| f.is_empty()) && summary["table_error"].is_null() { 0 } else { 2 })
        }
        "query" => {
            let pipe = value(rest, "--pipe").map(pipe_name).unwrap_or_else(|| pipe::PIPE_NAME.into());
            match rest.iter().rev().find(|a| a.trim_start().starts_with('{')) {
                Some(json) => pipe::request(&pipe, json).map(|answer| {
                    println!("{answer}");
                    if answer.contains("\"ok\":true") { 0 } else { 2 }
                }),
                None => Err("query needs a JSON request, e.g. {\"op\":\"health\"}".into()),
            }
        }
        _ => {
            eprintln!("usage: pathweft-netd service | console --data-dir PATH [--pipe NAME] [--exit-after S] | install [--allow SID] | stop | uninstall [--purge] | query [--pipe NAME] JSON | protect-reset");
            Ok(1)
        }
    };
    match result {
        Ok(code) => std::process::exit(code),
        Err(e) => {
            eprintln!("error: {e}");
            std::process::exit(1);
        }
    }
}
