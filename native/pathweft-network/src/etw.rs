//! The real-time ETW session and its consumer thread (NET-02 rules): Kernel-
//! Network events 10/11/26/27/42/43/58/59 (bytes) and 14/30 (retransmits,
//! counted only) through an event-ID filter that keeps 18/34 out;
//! Kernel-Process 1/2; DNS-Client 3008/3018/3020.

use crate::collector::{Collector, MATCH_CLIENT_PID, MATCH_SAME_PID};
use crate::ffi::*;
use crate::log::{info, warning};
use crate::net;
use crate::timeutil;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};

pub const KERNEL_NETWORK: GUID = GUID::new(0x7DD4_2A49, 0x5329, 0x4832, [0x8D, 0xFD, 0x43, 0xD9, 0x79, 0x15, 0x3A, 0x88]);
/// Classic kernel process events (SystemTraceProvider, EVENT_TRACE_FLAG_PROCESS).
/// Microsoft-Windows-Kernel-Process is not used: on the owner's PC it delivered
/// start/stop events for 12 of 100 spawned processes, these for 100 of 100.
pub const PROCESS_CLASSIC: GUID = GUID::new(0x3D6F_A8D0, 0xFE05, 0x11D0, [0x9D, 0xDA, 0x00, 0xC0, 0x4F, 0xD7, 0xBA, 0x7C]);
/// Classic kernel image load events (EVENT_TRACE_FLAG_IMAGE_LOAD): the
/// executable's full path, which the process events do not carry.
pub const IMAGE_CLASSIC: GUID = GUID::new(0x2CB1_5D1D, 0x5FC1, 0x11D2, [0xAB, 0xE1, 0x00, 0xA0, 0xC9, 0x11, 0xF5, 0x18]);
pub const DNS_CLIENT: GUID = GUID::new(0x1C95_126E, 0x7EEA, 0x49A9, [0xA3, 0xFE, 0xA3, 0x78, 0xB0, 0x3D, 0xDB, 0x4D]);

const NAME_ROOM: usize = 1024;

/// EVENT_TRACE_PROPERTIES followed by room for the logger name.
struct Props {
    buf: Vec<u64>,
}

impl Props {
    fn new(name: &str) -> Props {
        let header = std::mem::size_of::<EVENT_TRACE_PROPERTIES>();
        let total = header + NAME_ROOM * 2;
        let mut p = Props { buf: vec![0u64; total.div_ceil(8)] };
        let props = p.get();
        props.BufferSizeW = total as u32;
        props.Flags = WNODE_FLAG_TRACED_GUID;
        props.ClientContext = 2; // system time stamps
        props.LoggerNameOffset = header as u32;
        let w = wide(name);
        let dst = unsafe { std::slice::from_raw_parts_mut((p.buf.as_mut_ptr() as *mut u8).add(header) as *mut u16, NAME_ROOM) };
        dst[..w.len().min(NAME_ROOM)].copy_from_slice(&w[..w.len().min(NAME_ROOM)]);
        p
    }
    fn get(&mut self) -> &mut EVENT_TRACE_PROPERTIES {
        unsafe { &mut *(self.buf.as_mut_ptr() as *mut EVENT_TRACE_PROPERTIES) }
    }
}

/// Lost-event counters of a running session.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, serde::Serialize)]
pub struct Losses {
    pub events_lost: u32,
    pub realtime_buffers_lost: u32,
    pub log_buffers_lost: u32,
    /// Buffer pool as ETW reports it (the minimum is raised to two per CPU).
    pub buffers: u32,
    pub free_buffers: u32,
    pub maximum_buffers: u32,
    pub buffers_written: u32,
}

pub fn query(name: &str) -> Option<Losses> {
    let mut p = Props::new(name);
    let rc = unsafe { ControlTraceW(0, wide(name).as_ptr(), p.get(), EVENT_TRACE_CONTROL_QUERY) };
    let props = p.get();
    (rc == ERROR_SUCCESS).then_some(Losses {
        events_lost: props.EventsLost,
        realtime_buffers_lost: props.RealTimeBuffersLost,
        log_buffers_lost: props.LogBuffersLost,
        buffers: props.NumberOfBuffers,
        free_buffers: props.FreeBuffers,
        maximum_buffers: props.MaximumBuffers,
        buffers_written: props.BuffersWritten,
    })
}

/// Stops a session by name. True if one was running.
pub fn stop_named(name: &str) -> bool {
    let mut p = Props::new(name);
    unsafe { ControlTraceW(0, wide(name).as_ptr(), p.get(), EVENT_TRACE_CONTROL_STOP) == ERROR_SUCCESS }
}

/// EVENT_FILTER_EVENT_ID with FilterIn = TRUE.
fn id_filter(ids: &[u16]) -> Vec<u8> {
    let mut v = vec![1u8, 0];
    v.extend_from_slice(&(ids.len() as u16).to_le_bytes());
    for id in ids {
        v.extend_from_slice(&id.to_le_bytes());
    }
    v
}

/// Session buffer settings (the probe compares variants).
#[derive(Clone, Copy, Debug, serde::Serialize)]
pub struct Tuning {
    pub buffer_kb: u32,
    pub flush_s: u32,
    pub no_per_cpu: bool,
    /// System logger mode with the kernel's classic process and image events.
    pub system_process: bool,
}

impl Default for Tuning {
    fn default() -> Tuning {
        Tuning { buffer_kb: 64, flush_s: 1, no_per_cpu: false, system_process: true }
    }
}

/// One provider enabled in a session; empty `ids` means no event-ID filter.
#[derive(Clone)]
pub struct Enable {
    pub provider: GUID,
    pub keywords: u64,
    pub ids: Vec<u16>,
}

pub fn network_enable() -> Enable {
    Enable { provider: KERNEL_NETWORK, keywords: 0x30, ids: net::COUNTED_IDS.iter().chain(net::RETRANSMIT_IDS.iter()).copied().collect() }
}

pub fn dns_enable() -> Enable {
    Enable { provider: DNS_CLIENT, keywords: u64::MAX, ids: vec![3008, 3018, 3020] }
}

/// The manifest providers the service collects from; process and image
/// events come from the session's kernel flags (`Tuning::system_process`).
pub fn service_set() -> Vec<Enable> {
    vec![network_enable(), dns_enable()]
}

fn enable(handle: TRACEHANDLE, e: &Enable) -> Result<(), String> {
    let (provider, keywords) = (&e.provider, e.keywords);
    let filter = id_filter(&e.ids);
    let mut desc = EVENT_FILTER_DESCRIPTOR { Ptr: filter.as_ptr() as u64, Size: filter.len() as u32, Type: EVENT_FILTER_TYPE_EVENT_ID };
    let (descs, count) = if e.ids.is_empty() { (std::ptr::null_mut(), 0) } else { (&mut desc as *mut _, 1) };
    let params = ENABLE_TRACE_PARAMETERS { Version: ENABLE_TRACE_PARAMETERS_VERSION_2, EnableProperty: 0, ControlFlags: 0, SourceId: GUID::default(), EnableFilterDesc: descs, FilterDescCount: count };
    let rc = unsafe { EnableTraceEx2(handle, provider, EVENT_CONTROL_CODE_ENABLE_PROVIDER, TRACE_LEVEL_VERBOSE, keywords, 0, 0, &params) };
    if rc != ERROR_SUCCESS {
        return Err(format!("EnableTraceEx2 {provider:08X?} failed: error {rc}"));
    }
    Ok(())
}

/// Property names, kept as UTF-16 for TDH.
struct Names {
    process_key: Vec<u16>,
    process_name: Vec<u16>,
    file_name: Vec<u16>,
    query_name: Vec<u16>,
    query_results: Vec<u16>,
    query_status: Vec<u16>,
    query_type: Vec<u16>,
    client_pid: Vec<u16>,
    classic_pid: Vec<u16>,
}

impl Names {
    fn new() -> Names {
        Names {
            process_key: wide("UniqueProcessKey"),
            process_name: wide("ImageFileName"),
            file_name: wide("FileName"),
            query_name: wide("QueryName"),
            query_results: wide("QueryResults"),
            query_status: wide("QueryStatus"),
            query_type: wide("QueryType"),
            client_pid: wide("ClientPID"),
            classic_pid: wide("ProcessId"),
        }
    }
}

/// What the callback reaches through `UserContext`.
pub struct Consumer {
    pub collector: Arc<Mutex<Collector>>,
    /// Set when an event had no local address; the writer refreshes adapters.
    pub refresh_adapters: AtomicBool,
    pub events: AtomicU64,
    /// Time spent inside the callback, total and the longest single call.
    pub busy_ns: AtomicU64,
    pub max_ns: AtomicU64,
    /// Provider and event id/opcode of the longest call (`slowest_event`).
    pub max_event: AtomicU64,
    /// Longest delay between an event's timestamp and its delivery.
    pub lag_max_ms: AtomicU64,
    /// NET-75: events stamped before this FILETIME (a resume, the current hour's start) do not count toward the lag.
    pub lag_from: std::sync::atomic::AtomicI64,
    /// Kernel-Process (event id, pid) in arrival order; the probe only.
    pub record: Option<Mutex<Vec<(u16, u32)>>>,
    names: Names,
}

impl Consumer {
    pub fn new(collector: Arc<Mutex<Collector>>) -> Consumer {
        Consumer {
            collector,
            refresh_adapters: AtomicBool::new(false),
            events: AtomicU64::new(0),
            busy_ns: AtomicU64::new(0),
            max_ns: AtomicU64::new(0),
            max_event: AtomicU64::new(0),
            lag_max_ms: AtomicU64::new(0),
            lag_from: std::sync::atomic::AtomicI64::new(0),
            record: None,
            names: Names::new(),
        }
    }

    pub fn recording(collector: Arc<Mutex<Collector>>) -> Consumer {
        Consumer { record: Some(Mutex::new(Vec::new())), ..Consumer::new(collector) }
    }
}

unsafe fn prop(rec: *const EVENT_RECORD, name: &[u16]) -> Option<Vec<u8>> {
    let d = PROPERTY_DATA_DESCRIPTOR { PropertyName: name.as_ptr() as u64, ArrayIndex: u32::MAX, Reserved: 0 };
    let mut size = 0u32;
    if TdhGetPropertySize(rec, 0, std::ptr::null(), 1, &d, &mut size) != ERROR_SUCCESS || size == 0 {
        return None;
    }
    let mut buf = vec![0u8; size as usize];
    (TdhGetProperty(rec, 0, std::ptr::null(), 1, &d, size, buf.as_mut_ptr()) == ERROR_SUCCESS).then_some(buf)
}

unsafe fn prop_u32(rec: *const EVENT_RECORD, name: &[u16]) -> Option<u32> {
    let b = prop(rec, name)?;
    Some(u32::from_le_bytes(b.get(..4)?.try_into().ok()?))
}

unsafe fn prop_u64(rec: *const EVENT_RECORD, name: &[u16]) -> Option<u64> {
    let b = prop(rec, name)?;
    match b.len() {
        4 => Some(u32::from_le_bytes(b[..4].try_into().ok()?) as u64),
        n if n >= 8 => Some(u64::from_le_bytes(b[..8].try_into().ok()?)),
        _ => None,
    }
}

/// Decodes a string property: UTF-16 (`win:UnicodeString`) or ANSI
/// (`win:AnsiString`, the stop event's ImageName), told apart by the zero
/// high byte of the first UTF-16 code unit.
fn decode_string(b: &[u8]) -> String {
    if b.len() >= 2 && b[1] == 0 && b[0] != 0 {
        let units: Vec<u16> = b.chunks_exact(2).map(|c| u16::from_le_bytes([c[0], c[1]])).collect();
        from_wide(&units)
    } else {
        let end = b.iter().position(|&c| c == 0).unwrap_or(b.len());
        String::from_utf8_lossy(&b[..end]).into_owned()
    }
}

unsafe fn prop_string(rec: *const EVENT_RECORD, name: &[u16]) -> Option<String> {
    prop(rec, name).map(|b| decode_string(&b))
}

unsafe extern "system" fn on_event(rec: *mut EVENT_RECORD) {
    let r = &*rec;
    if r.UserContext.is_null() {
        return;
    }
    let c = &*(r.UserContext as *const Consumer);
    c.events.fetch_add(1, Ordering::Relaxed);
    let began = std::time::Instant::now();
    if r.EventHeader.TimeStamp >= c.lag_from.load(Ordering::Relaxed) {
        let lag_ms = (timeutil::now_filetime() - r.EventHeader.TimeStamp).max(0) as u64 / 10_000;
        c.lag_max_ms.fetch_max(lag_ms, Ordering::Relaxed);
    }
    handle(c, rec);
    let ns = began.elapsed().as_nanos() as u64;
    c.busy_ns.fetch_add(ns, Ordering::Relaxed);
    if c.max_ns.fetch_max(ns, Ordering::Relaxed) < ns {
        let h = &r.EventHeader;
        let provider = match h.ProviderId {
            p if p == KERNEL_NETWORK => 1,
            p if p == DNS_CLIENT => 2,
            p if p == PROCESS_CLASSIC => 3,
            p if p == IMAGE_CLASSIC => 4,
            _ => 0,
        };
        let code = if provider >= 3 { h.EventDescriptor.Opcode as u64 } else { h.EventDescriptor.Id as u64 };
        c.max_event.store(provider << 16 | code, Ordering::Relaxed);
    }
}

/// Names the event kind stored in `Consumer::max_event`.
pub fn slowest_event(v: u64) -> Option<String> {
    let kind = match v >> 16 {
        1 => "kernel-network id",
        2 => "dns-client id",
        3 => "process opcode",
        4 => "image opcode",
        _ => return None,
    };
    Some(format!("{kind} {}", v & 0xFFFF))
}

unsafe fn handle(c: &Consumer, rec: *const EVENT_RECORD) {
    let r = &*rec;
    let h = &r.EventHeader;
    let id = h.EventDescriptor.Id;
    let t = timeutil::filetime_to_unix(h.TimeStamp);
    if h.ProviderId == KERNEL_NETWORK {
        let data = if r.UserData.is_null() { &[][..] } else { std::slice::from_raw_parts(r.UserData as *const u8, r.UserDataLength as usize) };
        let mut col = c.collector.lock().unwrap();
        col.stats.events += 1;
        if net::RETRANSMIT_IDS.contains(&id) {
            col.stats.retransmit_events += 1;
        } else if let Some(ev) = net::parse(id, data) {
            if col.network(t, &ev) {
                c.refresh_adapters.store(true, Ordering::Relaxed);
            }
        } else {
            col.stats.parse_errors += 1;
        }
    } else if h.ProviderId == PROCESS_CLASSIC {
        // Opcode 1 start, 2 end, 3 running at session start (4 at its end).
        let op = h.EventDescriptor.Opcode;
        if !(1..=3).contains(&op) {
            return;
        }
        let n = &c.names;
        let Some(pid) = prop_u32(rec, &n.classic_pid) else { return };
        let key = prop_u64(rec, &n.process_key).unwrap_or(0);
        let name = prop_string(rec, &n.process_name).unwrap_or_default();
        if let Some(r) = &c.record {
            if op != 3 {
                r.lock().unwrap().push((op as u16, pid));
            }
        }
        let mut col = c.collector.lock().unwrap();
        col.stats.events += 1;
        match op {
            1 => col.process_start_at(pid, key, &name, h.TimeStamp),
            2 => col.process_stop(pid, key, &name, t),
            _ => col.process_running(pid, key, &name),
        }
    } else if h.ProviderId == IMAGE_CLASSIC {
        // Opcode 10 load; the rundown of images loaded before the session
        // (3) is not needed (the process rundown at start has the paths).
        if h.EventDescriptor.Opcode != 10 {
            return;
        }
        let n = &c.names;
        let Some(pid) = prop_u32(rec, &n.classic_pid) else { return };
        if !c.collector.lock().unwrap().wants_image(pid) {
            return;
        }
        let Some(file) = prop_string(rec, &n.file_name) else { return };
        if !file.to_ascii_lowercase().ends_with(".exe") {
            return;
        }
        let mut col = c.collector.lock().unwrap();
        col.stats.events += 1;
        if col.image_exe(pid, &file) {
            if let Some(r) = &c.record {
                r.lock().unwrap().push((10, pid));
            }
        }
    } else if h.ProviderId == DNS_CLIENT {
        let n = &c.names;
        if id == 3008 {
            let status = prop_u32(rec, &n.query_status);
            if status == Some(87) {
                return;
            }
            let Some(name) = prop_string(rec, &n.query_name) else { return };
            let results = prop_string(rec, &n.query_results);
            let ips = net::parse_query_results(results.as_deref().unwrap_or_default());
            let qtype = prop_u32(rec, &n.query_type);
            let mut col = c.collector.lock().unwrap();
            if let (Some(qtype), Some(status)) = (qtype, status) {
                col.record_lookup(h.ProcessId, &name, qtype, status, &ips, t, h.TimeStamp);
            } else {
                col.stats.lookups_dropped += 1;
            }
            // Preserve the connection-naming path: only successful answers (or
            // a missing status, as before) with a result property reach it.
            if status.is_none_or(|s| s == 0) && results.is_some() {
                col.stats.events += 1;
                col.dns_answer(h.ProcessId, &name, &ips, t, MATCH_SAME_PID);
            }
            return;
        }
        let (who, method) = match id {
            3018 | 3020 => (prop_u32(rec, &n.client_pid), MATCH_CLIENT_PID),
            _ => (None, 0),
        };
        let Some(pid) = who else { return };
        let (Some(name), Some(results)) = (prop_string(rec, &n.query_name), prop_string(rec, &n.query_results)) else { return };
        let ips = net::parse_query_results(&results);
        let mut col = c.collector.lock().unwrap();
        col.stats.events += 1;
        col.dns_answer(pid, &name, &ips, t, method);
    }
}

/// A running session with its consumer thread.
pub struct Session {
    pub name: String,
    handle: TRACEHANDLE,
    trace: Arc<Mutex<Option<TRACEHANDLE>>>,
    thread: Option<std::thread::JoinHandle<()>>,
    consumer: Arc<Consumer>,
    pub replaced_stale: bool,
}

impl Session {
    /// Starts the session (replacing a stale one of the same name, left by a
    /// crash) and the consumer thread.
    pub fn start(name: &str, consumer: Arc<Consumer>) -> Result<Session, String> {
        Session::start_with(name, consumer, &service_set(), Tuning::default())
    }

    /// Starts a session with the given providers (the probe compares sets).
    pub fn start_with(name: &str, consumer: Arc<Consumer>, enables: &[Enable], tuning: Tuning) -> Result<Session, String> {
        let replaced_stale = stop_named(name);
        if replaced_stale {
            warning!("stopped a stale ETW session {name}");
        }
        let mut p = Props::new(name);
        {
            let props = p.get();
            props.LogFileMode = EVENT_TRACE_REAL_TIME_MODE
                | if tuning.no_per_cpu { EVENT_TRACE_NO_PER_PROCESSOR_BUFFERING } else { 0 }
                | if tuning.system_process { EVENT_TRACE_SYSTEM_LOGGER_MODE } else { 0 };
            if tuning.system_process {
                props.EnableFlags = EVENT_TRACE_FLAG_PROCESS | EVENT_TRACE_FLAG_IMAGE_LOAD;
            }
            props.BufferSize = tuning.buffer_kb;
            // ETW keeps one buffer per CPU in use and raises the minimum to two
            // per CPU; the maximum needs room above that or events are lost
            // (64 on a 32-CPU host lost events continuously).
            let cpus = std::thread::available_parallelism().map_or(8, |n| n.get()) as u32;
            props.MinimumBuffers = 2 * cpus;
            props.MaximumBuffers = 4 * cpus + 64;
            props.FlushTimer = tuning.flush_s;
        }
        let mut handle: TRACEHANDLE = 0;
        let rc = unsafe { StartTraceW(&mut handle, wide(name).as_ptr(), p.get()) };
        if rc != ERROR_SUCCESS {
            return Err(format!("StartTrace {name} failed: error {rc}{}", if rc == ERROR_ACCESS_DENIED { " (needs administrator or SYSTEM)" } else { "" }));
        }
        let enabled = enables.iter().try_for_each(|e| enable(handle, e));
        if let Err(e) = enabled {
            stop_named(name);
            return Err(e);
        }
        let trace = Arc::new(Mutex::new(None));
        let (tx, rx) = std::sync::mpsc::channel::<Result<(), String>>();
        let thread = {
            let consumer = consumer.clone();
            let trace = trace.clone();
            let name = name.to_string();
            std::thread::Builder::new()
                .name("etw".into())
                .spawn(move || {
                    let mut logger = wide(&name);
                    let mut lf: EVENT_TRACE_LOGFILEW = unsafe { std::mem::zeroed() };
                    lf.LoggerName = logger.as_mut_ptr();
                    lf.ProcessTraceMode = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD;
                    lf.EventRecordCallback = Some(on_event);
                    lf.Context = Arc::as_ptr(&consumer) as *mut std::ffi::c_void;
                    let h = unsafe { OpenTraceW(&mut lf) };
                    if h == INVALID_PROCESSTRACE_HANDLE {
                        let _ = tx.send(Err(format!("OpenTrace {name} failed: error {}", last_error())));
                        return;
                    }
                    *trace.lock().unwrap() = Some(h);
                    let _ = tx.send(Ok(()));
                    let rc = unsafe { ProcessTrace(&h, 1, std::ptr::null(), std::ptr::null()) };
                    info!("ETW consumer ended (ProcessTrace returned {rc})");
                    // `consumer` stays alive until here, so the callback's context is valid.
                    drop(consumer);
                })
                .map_err(|e| e.to_string())?
        };
        match rx.recv() {
            Ok(Ok(())) => {}
            Ok(Err(e)) => {
                stop_named(name);
                let _ = thread.join();
                return Err(e);
            }
            Err(_) => {
                stop_named(name);
                return Err("the ETW consumer thread ended before opening the session".into());
            }
        }
        info!("ETW session {name} running");
        Ok(Session { name: name.into(), handle, trace, thread: Some(thread), consumer, replaced_stale })
    }

    pub fn losses(&self) -> Option<Losses> {
        query(&self.name)
    }

    pub fn consumer(&self) -> &Arc<Consumer> {
        &self.consumer
    }

    /// True while the consumer thread runs.
    pub fn alive(&self) -> bool {
        self.thread.as_ref().is_some_and(|t| !t.is_finished())
    }

    pub fn stop(&mut self) {
        let mut p = Props::new(&self.name);
        unsafe {
            ControlTraceW(self.handle, std::ptr::null(), p.get(), EVENT_TRACE_CONTROL_STOP);
        }
        if let Some(h) = self.trace.lock().unwrap().take() {
            unsafe {
                CloseTrace(h);
            }
        }
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
        info!("ETW session {} stopped", self.name);
    }
}

impl Drop for Session {
    fn drop(&mut self) {
        if self.thread.is_some() {
            self.stop();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn event_id_filter_layout() {
        assert_eq!(id_filter(&[10, 3008]), vec![1, 0, 2, 0, 10, 0, 0xC0, 0x0B]);
    }

    #[test]
    fn strings_decode_as_utf16_or_ansi() {
        let w: Vec<u8> = "curl.exe\0".encode_utf16().flat_map(|u| u.to_le_bytes()).collect();
        assert_eq!(decode_string(&w), "curl.exe");
        assert_eq!(decode_string(b"curl.exe\0"), "curl.exe");
        assert_eq!(decode_string(b""), "");
    }

    #[test]
    fn props_carry_the_logger_name() {
        let mut p = Props::new("Pathweft-Network");
        let off = p.get().LoggerNameOffset as usize;
        let name = unsafe { std::slice::from_raw_parts((p.buf.as_ptr() as *const u8).add(off) as *const u16, 16) };
        assert_eq!(String::from_utf16_lossy(name), "Pathweft-Network");
        assert_eq!(off, 120);
    }
}
