//! The Win32 declarations the network service uses, declared directly (as in
//! pathweft-index) to keep the dependency set small and the layouts reviewable.
//! Struct sizes that matter are asserted at compile time for x64.
#![allow(non_snake_case, non_camel_case_types, clippy::upper_case_acronyms, dead_code)]

use std::ffi::c_void;
use std::io;

pub type HANDLE = *mut c_void;
pub type BOOL = i32;
pub const INVALID_HANDLE_VALUE: HANDLE = -1isize as HANDLE;

#[repr(C)]
#[derive(Clone, Copy, Default, PartialEq, Eq, Debug)]
pub struct GUID {
    pub data1: u32,
    pub data2: u16,
    pub data3: u16,
    pub data4: [u8; 8],
}

impl GUID {
    pub const fn new(data1: u32, data2: u16, data3: u16, data4: [u8; 8]) -> GUID {
        GUID { data1, data2, data3, data4 }
    }
}

// ------------------------------------------------------------------ errors

pub const ERROR_SUCCESS: u32 = 0;
pub const ERROR_ACCESS_DENIED: u32 = 5;
pub const ERROR_INVALID_HANDLE: u32 = 6;
pub const ERROR_HANDLE_EOF: u32 = 38;
pub const ERROR_INVALID_PARAMETER: u32 = 87;
pub const ERROR_BROKEN_PIPE: u32 = 109;
pub const ERROR_INSUFFICIENT_BUFFER: u32 = 122;
pub const ERROR_ALREADY_EXISTS: u32 = 183;
pub const ERROR_MORE_DATA: u32 = 234;
pub const ERROR_PIPE_CONNECTED: u32 = 535;
pub const ERROR_SERVICE_ALREADY_RUNNING: u32 = 1056;
pub const ERROR_SERVICE_NOT_ACTIVE: u32 = 1062;
pub const ERROR_CANCELLED: u32 = 1223;
pub const ERROR_WMI_INSTANCE_NOT_FOUND: u32 = 4201;
pub const ERROR_BUFFER_OVERFLOW: u32 = 111;
pub const ERROR_PIPE_BUSY: u32 = 231;

// ------------------------------------------------------------------ files, pipes, processes

pub const GENERIC_READ: u32 = 0x8000_0000;
pub const GENERIC_WRITE: u32 = 0x4000_0000;
pub const FILE_SHARE_READ: u32 = 1;
pub const FILE_SHARE_WRITE: u32 = 2;
pub const FILE_SHARE_DELETE: u32 = 4;
pub const OPEN_EXISTING: u32 = 3;
pub const FILE_FLAG_FIRST_PIPE_INSTANCE: u32 = 0x0008_0000;
pub const SECURITY_SQOS_PRESENT: u32 = 0x0010_0000;
pub const SECURITY_IDENTIFICATION: u32 = 1 << 16;
pub const PIPE_ACCESS_DUPLEX: u32 = 3;
pub const PIPE_TYPE_BYTE: u32 = 0;
pub const PIPE_READMODE_BYTE: u32 = 0;
pub const PIPE_WAIT: u32 = 0;
pub const PIPE_REJECT_REMOTE_CLIENTS: u32 = 8;
pub const PIPE_UNLIMITED_INSTANCES: u32 = 255;
pub const PROCESS_QUERY_LIMITED_INFORMATION: u32 = 0x1000;
pub const SYNCHRONIZE: u32 = 0x0010_0000;
pub const WAIT_OBJECT_0: u32 = 0;
pub const TH32CS_SNAPPROCESS: u32 = 2;
pub const TOKEN_QUERY: u32 = 0x0008;
pub const TOKEN_ADJUST_PRIVILEGES: u32 = 0x0020;
pub const TOKEN_USER_CLASS: u32 = 1;
pub const SE_PRIVILEGE_ENABLED: u32 = 2;
pub const SDDL_REVISION_1: u32 = 1;

#[repr(C)]
pub struct SECURITY_ATTRIBUTES {
    pub nLength: u32,
    pub lpSecurityDescriptor: *mut c_void,
    pub bInheritHandle: BOOL,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct FILETIME {
    pub low: u32,
    pub high: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct SYSTEMTIME {
    pub year: u16,
    pub month: u16,
    pub day_of_week: u16,
    pub day: u16,
    pub hour: u16,
    pub minute: u16,
    pub second: u16,
    pub milliseconds: u16,
}

#[repr(C)]
pub struct PROCESSENTRY32W {
    pub dwSize: u32,
    pub cntUsage: u32,
    pub th32ProcessID: u32,
    pub th32DefaultHeapID: usize,
    pub th32ModuleID: u32,
    pub cntThreads: u32,
    pub th32ParentProcessID: u32,
    pub pcPriClassBase: i32,
    pub dwFlags: u32,
    pub szExeFile: [u16; 260],
}

#[repr(C)]
#[derive(Default)]
pub struct PROCESS_MEMORY_COUNTERS_EX {
    pub cb: u32,
    pub PageFaultCount: u32,
    pub PeakWorkingSetSize: usize,
    pub WorkingSetSize: usize,
    pub QuotaPeakPagedPoolUsage: usize,
    pub QuotaPagedPoolUsage: usize,
    pub QuotaPeakNonPagedPoolUsage: usize,
    pub QuotaNonPagedPoolUsage: usize,
    pub PagefileUsage: usize,
    pub PeakPagefileUsage: usize,
    pub PrivateUsage: usize,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct LUID {
    pub LowPart: u32,
    pub HighPart: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct LUID_AND_ATTRIBUTES {
    pub Luid: LUID,
    pub Attributes: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct TOKEN_PRIVILEGES {
    pub PrivilegeCount: u32,
    pub Privileges: [LUID_AND_ATTRIBUTES; 1],
}

#[link(name = "kernel32")]
extern "system" {
    pub fn CreateFileW(name: *const u16, access: u32, share: u32, sa: *const SECURITY_ATTRIBUTES, disposition: u32, flags: u32, template: HANDLE) -> HANDLE;
    pub fn CloseHandle(h: HANDLE) -> BOOL;
    pub fn ReadFile(h: HANDLE, buf: *mut u8, len: u32, read: *mut u32, ov: *mut c_void) -> BOOL;
    pub fn WriteFile(h: HANDLE, buf: *const u8, len: u32, written: *mut u32, ov: *mut c_void) -> BOOL;
    pub fn FlushFileBuffers(h: HANDLE) -> BOOL;
    pub fn GetLastError() -> u32;
    pub fn GetCurrentProcess() -> HANDLE;
    pub fn GetCurrentProcessId() -> u32;
    pub fn K32GetProcessMemoryInfo(process: HANDLE, counters: *mut PROCESS_MEMORY_COUNTERS_EX, cb: u32) -> BOOL;
    pub fn GetProcessTimes(process: HANDLE, creation: *mut FILETIME, exit: *mut FILETIME, kernel: *mut FILETIME, user: *mut FILETIME) -> BOOL;
    pub fn CreateNamedPipeW(name: *const u16, open_mode: u32, pipe_mode: u32, max_instances: u32, out_size: u32, in_size: u32, timeout: u32, sa: *const SECURITY_ATTRIBUTES) -> HANDLE;
    pub fn ConnectNamedPipe(h: HANDLE, ov: *mut c_void) -> BOOL;
    pub fn DisconnectNamedPipe(h: HANDLE) -> BOOL;
    pub fn WaitNamedPipeW(name: *const u16, timeout: u32) -> BOOL;
    pub fn GetNamedPipeClientProcessId(pipe: HANDLE, pid: *mut u32) -> BOOL;
    pub fn LocalFree(mem: *mut c_void) -> *mut c_void;
    pub fn CreateDirectoryW(path: *const u16, sa: *const SECURITY_ATTRIBUTES) -> BOOL;
    pub fn WaitForSingleObject(h: HANDLE, ms: u32) -> u32;
    pub fn OpenProcess(access: u32, inherit: BOOL, pid: u32) -> HANDLE;
    pub fn QueryFullProcessImageNameW(process: HANDLE, flags: u32, name: *mut u16, size: *mut u32) -> BOOL;
    pub fn QueryDosDeviceW(device: *const u16, target: *mut u16, max: u32) -> u32;
    pub fn CreateToolhelp32Snapshot(flags: u32, pid: u32) -> HANDLE;
    pub fn Process32FirstW(snapshot: HANDLE, entry: *mut PROCESSENTRY32W) -> BOOL;
    pub fn Process32NextW(snapshot: HANDLE, entry: *mut PROCESSENTRY32W) -> BOOL;
    pub fn GetTickCount64() -> u64;
    pub fn QueryUnbiasedInterruptTime(time: *mut u64) -> BOOL;
    pub fn GetSystemTimeAsFileTime(ft: *mut FILETIME);
    pub fn FileTimeToSystemTime(ft: *const FILETIME, st: *mut SYSTEMTIME) -> BOOL;
    pub fn SystemTimeToTzSpecificLocalTime(tz: *const c_void, utc: *const SYSTEMTIME, local: *mut SYSTEMTIME) -> BOOL;
}

#[link(name = "advapi32")]
extern "system" {
    pub fn OpenProcessToken(process: HANDLE, access: u32, token: *mut HANDLE) -> BOOL;
    pub fn GetTokenInformation(token: HANDLE, class: u32, info: *mut c_void, len: u32, returned: *mut u32) -> BOOL;
    pub fn ConvertSidToStringSidW(sid: *mut c_void, out: *mut *mut u16) -> BOOL;
    pub fn ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl: *const u16, revision: u32, sd: *mut *mut c_void, size: *mut u32) -> BOOL;
    pub fn LookupPrivilegeValueW(system: *const u16, name: *const u16, luid: *mut LUID) -> BOOL;
    pub fn AdjustTokenPrivileges(token: HANDLE, disable_all: BOOL, new: *const TOKEN_PRIVILEGES, len: u32, previous: *mut TOKEN_PRIVILEGES, returned: *mut u32) -> BOOL;
    pub fn GetNamedPipeClientProcessId(pipe: HANDLE, pid: *mut u32) -> BOOL;
}

// ------------------------------------------------------------------ service control manager

pub const SC_MANAGER_ALL_ACCESS: u32 = 0x000F_003F;
pub const SC_MANAGER_CONNECT: u32 = 1;
pub const SC_MANAGER_ENUMERATE_SERVICE: u32 = 4;
pub const SERVICE_ALL_ACCESS: u32 = 0x000F_01FF;
pub const SERVICE_WIN32_OWN_PROCESS: u32 = 0x10;
pub const SERVICE_WIN32: u32 = 0x30;
pub const SERVICE_ACTIVE: u32 = 1;
pub const SC_ENUM_PROCESS_INFO: u32 = 0;
pub const SERVICE_AUTO_START: u32 = 2;
pub const SERVICE_ERROR_NORMAL: u32 = 1;
pub const SERVICE_NO_CHANGE: u32 = 0xFFFF_FFFF;
pub const SERVICE_CONTROL_STOP: u32 = 1;
pub const SERVICE_CONTROL_INTERROGATE: u32 = 4;
pub const SERVICE_CONTROL_SHUTDOWN: u32 = 5;
pub const SERVICE_CONTROL_POWEREVENT: u32 = 13;
pub const SERVICE_ACCEPT_STOP: u32 = 1;
pub const SERVICE_ACCEPT_SHUTDOWN: u32 = 4;
pub const SERVICE_ACCEPT_POWEREVENT: u32 = 0x40;
pub const PBT_APMSUSPEND: u32 = 4;
pub const PBT_APMRESUMEAUTOMATIC: u32 = 0x12;
pub const SERVICE_STOPPED: u32 = 1;
pub const SERVICE_START_PENDING: u32 = 2;
pub const SERVICE_STOP_PENDING: u32 = 3;
pub const SERVICE_RUNNING: u32 = 4;
pub const SERVICE_CONFIG_DESCRIPTION: u32 = 1;
pub const SERVICE_CONFIG_FAILURE_ACTIONS: u32 = 2;
pub const SC_ACTION_RESTART: u32 = 1;
pub const SC_STATUS_PROCESS_INFO: u32 = 0;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct SERVICE_STATUS {
    pub dwServiceType: u32,
    pub dwCurrentState: u32,
    pub dwControlsAccepted: u32,
    pub dwWin32ExitCode: u32,
    pub dwServiceSpecificExitCode: u32,
    pub dwCheckPoint: u32,
    pub dwWaitHint: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct SERVICE_STATUS_PROCESS {
    pub dwServiceType: u32,
    pub dwCurrentState: u32,
    pub dwControlsAccepted: u32,
    pub dwWin32ExitCode: u32,
    pub dwServiceSpecificExitCode: u32,
    pub dwCheckPoint: u32,
    pub dwWaitHint: u32,
    pub dwProcessId: u32,
    pub dwServiceFlags: u32,
}

#[repr(C)]
pub struct ENUM_SERVICE_STATUS_PROCESSW {
    pub lpServiceName: *mut u16,
    pub lpDisplayName: *mut u16,
    pub ServiceStatusProcess: SERVICE_STATUS_PROCESS,
}

pub type ServiceMain = unsafe extern "system" fn(argc: u32, argv: *mut *mut u16);
pub type HandlerEx = unsafe extern "system" fn(control: u32, event: u32, data: *mut c_void, context: *mut c_void) -> u32;

#[repr(C)]
pub struct SERVICE_TABLE_ENTRYW {
    pub lpServiceName: *mut u16,
    pub lpServiceProc: Option<ServiceMain>,
}

#[repr(C)]
pub struct SERVICE_DESCRIPTIONW {
    pub lpDescription: *mut u16,
}

#[repr(C)]
pub struct SC_ACTION {
    pub Type: u32,
    pub Delay: u32,
}

#[repr(C)]
pub struct SERVICE_FAILURE_ACTIONSW {
    pub dwResetPeriod: u32,
    pub lpRebootMsg: *mut u16,
    pub lpCommand: *mut u16,
    pub cActions: u32,
    pub lpsaActions: *mut SC_ACTION,
}

#[link(name = "advapi32")]
extern "system" {
    pub fn OpenSCManagerW(machine: *const u16, database: *const u16, access: u32) -> HANDLE;
    pub fn CreateServiceW(scm: HANDLE, name: *const u16, display: *const u16, access: u32, service_type: u32, start: u32, error: u32, binary: *const u16, group: *const u16, tag: *mut u32, dependencies: *const u16, account: *const u16, password: *const u16) -> HANDLE;
    pub fn OpenServiceW(scm: HANDLE, name: *const u16, access: u32) -> HANDLE;
    pub fn StartServiceW(service: HANDLE, argc: u32, argv: *const *const u16) -> BOOL;
    pub fn ControlService(service: HANDLE, control: u32, status: *mut SERVICE_STATUS) -> BOOL;
    pub fn QueryServiceStatus(service: HANDLE, status: *mut SERVICE_STATUS) -> BOOL;
    pub fn QueryServiceStatusEx(service: HANDLE, level: u32, buffer: *mut u8, size: u32, needed: *mut u32) -> BOOL;
    pub fn DeleteService(service: HANDLE) -> BOOL;
    pub fn CloseServiceHandle(h: HANDLE) -> BOOL;
    pub fn ChangeServiceConfig2W(service: HANDLE, level: u32, info: *mut c_void) -> BOOL;
    pub fn ChangeServiceConfigW(service: HANDLE, service_type: u32, start: u32, error: u32, binary: *const u16, group: *const u16, tag: *mut u32, dependencies: *const u16, account: *const u16, password: *const u16, display: *const u16) -> BOOL;
    pub fn StartServiceCtrlDispatcherW(table: *const SERVICE_TABLE_ENTRYW) -> BOOL;
    pub fn RegisterServiceCtrlHandlerExW(name: *const u16, handler: HandlerEx, context: *mut c_void) -> HANDLE;
    pub fn SetServiceStatus(handle: HANDLE, status: *const SERVICE_STATUS) -> BOOL;
    pub fn EnumServicesStatusExW(scm: HANDLE, level: u32, service_type: u32, state: u32, buffer: *mut u8, size: u32, needed: *mut u32, returned: *mut u32, resume: *mut u32, group: *const u16) -> BOOL;
}

// ------------------------------------------------------------------ ETW

pub type TRACEHANDLE = u64;
pub const INVALID_PROCESSTRACE_HANDLE: TRACEHANDLE = u64::MAX;
pub const WNODE_FLAG_TRACED_GUID: u32 = 0x0002_0000;
pub const EVENT_TRACE_REAL_TIME_MODE: u32 = 0x0000_0100;
pub const EVENT_TRACE_NO_PER_PROCESSOR_BUFFERING: u32 = 0x1000_0000;
pub const EVENT_TRACE_SYSTEM_LOGGER_MODE: u32 = 0x0200_0000;
pub const EVENT_TRACE_FLAG_PROCESS: u32 = 0x0000_0001;
pub const EVENT_TRACE_FLAG_IMAGE_LOAD: u32 = 0x0000_0004;
pub const EVENT_TRACE_CONTROL_QUERY: u32 = 0;
pub const EVENT_TRACE_CONTROL_STOP: u32 = 1;
pub const EVENT_CONTROL_CODE_ENABLE_PROVIDER: u32 = 1;
pub const PROCESS_TRACE_MODE_REAL_TIME: u32 = 0x0000_0100;
pub const PROCESS_TRACE_MODE_EVENT_RECORD: u32 = 0x1000_0000;
pub const ENABLE_TRACE_PARAMETERS_VERSION_2: u32 = 2;
pub const EVENT_FILTER_TYPE_EVENT_ID: u32 = 0x8000_0200;
pub const TRACE_LEVEL_VERBOSE: u8 = 5;
pub const EVENT_HEADER_FLAG_32_BIT_HEADER: u16 = 0x0020;

/// EVENT_TRACE_PROPERTIES; the logger name follows it in the same buffer.
#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct EVENT_TRACE_PROPERTIES {
    // WNODE_HEADER
    pub BufferSizeW: u32,
    pub ProviderId: u32,
    pub HistoricalContext: u64,
    pub TimeStamp: i64,
    pub Guid: GUID,
    pub ClientContext: u32,
    pub Flags: u32,
    // EVENT_TRACE_PROPERTIES
    pub BufferSize: u32,
    pub MinimumBuffers: u32,
    pub MaximumBuffers: u32,
    pub MaximumFileSize: u32,
    pub LogFileMode: u32,
    pub FlushTimer: u32,
    pub EnableFlags: u32,
    pub AgeLimit: i32,
    pub NumberOfBuffers: u32,
    pub FreeBuffers: u32,
    pub EventsLost: u32,
    pub BuffersWritten: u32,
    pub LogBuffersLost: u32,
    pub RealTimeBuffersLost: u32,
    pub LoggerThreadId: usize,
    pub LogFileNameOffset: u32,
    pub LoggerNameOffset: u32,
}

#[repr(C)]
pub struct EVENT_FILTER_DESCRIPTOR {
    pub Ptr: u64,
    pub Size: u32,
    pub Type: u32,
}

#[repr(C)]
pub struct ENABLE_TRACE_PARAMETERS {
    pub Version: u32,
    pub EnableProperty: u32,
    pub ControlFlags: u32,
    pub SourceId: GUID,
    pub EnableFilterDesc: *mut EVENT_FILTER_DESCRIPTOR,
    pub FilterDescCount: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct EVENT_DESCRIPTOR {
    pub Id: u16,
    pub Version: u8,
    pub Channel: u8,
    pub Level: u8,
    pub Opcode: u8,
    pub Task: u16,
    pub Keyword: u64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct EVENT_HEADER {
    pub Size: u16,
    pub HeaderType: u16,
    pub Flags: u16,
    pub EventProperty: u16,
    pub ThreadId: u32,
    pub ProcessId: u32,
    /// FILETIME (100 ns since 1601, UTC) for a real-time consumer without
    /// PROCESS_TRACE_MODE_RAW_TIMESTAMP.
    pub TimeStamp: i64,
    pub ProviderId: GUID,
    pub EventDescriptor: EVENT_DESCRIPTOR,
    pub ProcessorTime: u64,
    pub ActivityId: GUID,
}

#[repr(C)]
pub struct EVENT_RECORD {
    pub EventHeader: EVENT_HEADER,
    pub BufferContext: u32,
    pub ExtendedDataCount: u16,
    pub UserDataLength: u16,
    pub ExtendedData: *mut c_void,
    pub UserData: *mut c_void,
    pub UserContext: *mut c_void,
}

pub type EventRecordCallback = unsafe extern "system" fn(record: *mut EVENT_RECORD);
pub type BufferCallback = unsafe extern "system" fn(logfile: *mut EVENT_TRACE_LOGFILEW) -> u32;

/// EVENT_TRACE_LOGFILEW. `CurrentEvent` (EVENT_TRACE) and `LogfileHeader`
/// (TRACE_LOGFILE_HEADER) are output-only and kept opaque.
#[repr(C)]
pub struct EVENT_TRACE_LOGFILEW {
    pub LogFileName: *mut u16,
    pub LoggerName: *mut u16,
    pub CurrentTime: i64,
    pub BuffersRead: u32,
    pub ProcessTraceMode: u32,
    pub CurrentEvent: [u8; 88],
    pub LogfileHeader: [u64; 35],
    pub BufferCallback: Option<BufferCallback>,
    pub BufferSize: u32,
    pub Filled: u32,
    pub EventsLost: u32,
    pub EventRecordCallback: Option<EventRecordCallback>,
    pub IsKernelTrace: u32,
    pub Context: *mut c_void,
}

#[cfg(target_pointer_width = "64")]
const _: () = {
    assert!(std::mem::size_of::<EVENT_TRACE_PROPERTIES>() == 120);
    assert!(std::mem::size_of::<EVENT_HEADER>() == 80);
    assert!(std::mem::size_of::<EVENT_RECORD>() == 112);
    assert!(std::mem::size_of::<EVENT_TRACE_LOGFILEW>() == 448);
    assert!(std::mem::size_of::<ENABLE_TRACE_PARAMETERS>() == 48);
};

#[repr(C)]
pub struct PROPERTY_DATA_DESCRIPTOR {
    pub PropertyName: u64,
    pub ArrayIndex: u32,
    pub Reserved: u32,
}

#[link(name = "advapi32")]
extern "system" {
    pub fn StartTraceW(handle: *mut TRACEHANDLE, name: *const u16, props: *mut EVENT_TRACE_PROPERTIES) -> u32;
    pub fn ControlTraceW(handle: TRACEHANDLE, name: *const u16, props: *mut EVENT_TRACE_PROPERTIES, control: u32) -> u32;
    pub fn EnableTraceEx2(handle: TRACEHANDLE, provider: *const GUID, control: u32, level: u8, any: u64, all: u64, timeout: u32, params: *const ENABLE_TRACE_PARAMETERS) -> u32;
    pub fn OpenTraceW(logfile: *mut EVENT_TRACE_LOGFILEW) -> TRACEHANDLE;
    pub fn ProcessTrace(handles: *const TRACEHANDLE, count: u32, start: *const FILETIME, end: *const FILETIME) -> u32;
    pub fn CloseTrace(handle: TRACEHANDLE) -> u32;
}

#[link(name = "tdh")]
extern "system" {
    pub fn TdhGetPropertySize(event: *const EVENT_RECORD, context_count: u32, context: *const c_void, count: u32, data: *const PROPERTY_DATA_DESCRIPTOR, size: *mut u32) -> u32;
    pub fn TdhGetProperty(event: *const EVENT_RECORD, context_count: u32, context: *const c_void, count: u32, data: *const PROPERTY_DATA_DESCRIPTOR, size: u32, buffer: *mut u8) -> u32;
}

// ------------------------------------------------------------------ IP Helper

pub const AF_UNSPEC: u32 = 0;
pub const AF_INET: u16 = 2;
pub const AF_INET6: u16 = 23;
pub const GAA_FLAG_SKIP_ANYCAST: u32 = 0x2;
pub const GAA_FLAG_SKIP_MULTICAST: u32 = 0x4;
pub const GAA_FLAG_SKIP_DNS_SERVER: u32 = 0x8;
pub const GAA_FLAG_INCLUDE_ALL_INTERFACES: u32 = 0x100;
pub const IF_TYPE_SOFTWARE_LOOPBACK: u32 = 24;

#[repr(C)]
pub struct SOCKET_ADDRESS {
    pub lpSockaddr: *mut u8,
    pub iSockaddrLength: i32,
}

/// The leading fields of IP_ADAPTER_UNICAST_ADDRESS_LH that are read.
#[repr(C)]
pub struct IP_ADAPTER_UNICAST_ADDRESS {
    pub Length: u32,
    pub Flags: u32,
    pub Next: *mut IP_ADAPTER_UNICAST_ADDRESS,
    pub Address: SOCKET_ADDRESS,
}

/// The leading fields of IP_ADAPTER_ADDRESSES_LH up to `Luid`; read through
/// a pointer into the buffer GetAdaptersAddresses filled, never constructed.
#[repr(C)]
pub struct IP_ADAPTER_ADDRESSES {
    pub Length: u32,
    pub IfIndex: u32,
    pub Next: *mut IP_ADAPTER_ADDRESSES,
    pub AdapterName: *mut u8,
    pub FirstUnicastAddress: *mut IP_ADAPTER_UNICAST_ADDRESS,
    pub FirstAnycastAddress: *mut c_void,
    pub FirstMulticastAddress: *mut c_void,
    pub FirstDnsServerAddress: *mut c_void,
    pub DnsSuffix: *mut u16,
    pub Description: *mut u16,
    pub FriendlyName: *mut u16,
    pub PhysicalAddress: [u8; 8],
    pub PhysicalAddressLength: u32,
    pub Flags: u32,
    pub Mtu: u32,
    pub IfType: u32,
    pub OperStatus: u32,
    pub Ipv6IfIndex: u32,
    pub ZoneIndices: [u32; 16],
    pub FirstPrefix: *mut c_void,
    pub TransmitLinkSpeed: u64,
    pub ReceiveLinkSpeed: u64,
    pub FirstWinsServerAddress: *mut c_void,
    pub FirstGatewayAddress: *mut c_void,
    pub Ipv4Metric: u32,
    pub Ipv6Metric: u32,
    pub Luid: u64,
}

/// MIB_IF_ROW2 (1352 bytes on x64), opaque; fields are read by offset.
#[repr(C, align(8))]
pub struct MIB_IF_ROW2 {
    pub raw: [u8; 1352],
}

pub const MIB_IF_ROW2_IN_OCTETS: usize = 1208;
pub const MIB_IF_ROW2_OUT_OCTETS: usize = 1280;

#[link(name = "iphlpapi")]
extern "system" {
    pub fn GetAdaptersAddresses(family: u32, flags: u32, reserved: *mut c_void, addresses: *mut u8, size: *mut u32) -> u32;
    pub fn GetIfEntry2(row: *mut MIB_IF_ROW2) -> u32;
}

// ------------------------------------------------------------------ version resources

#[link(name = "version")]
extern "system" {
    pub fn GetFileVersionInfoSizeW(name: *const u16, handle: *mut u32) -> u32;
    pub fn GetFileVersionInfoW(name: *const u16, handle: u32, len: u32, data: *mut u8) -> BOOL;
    pub fn VerQueryValueW(block: *const u8, sub: *const u16, buffer: *mut *mut c_void, len: *mut u32) -> BOOL;
}

// ------------------------------------------------------------------ Authenticode

pub const WTD_UI_NONE: u32 = 2;
pub const WTD_REVOKE_NONE: u32 = 0;
pub const WTD_CHOICE_FILE: u32 = 1;
pub const WTD_CHOICE_CATALOG: u32 = 2;
pub const WTD_STATEACTION_VERIFY: u32 = 1;
pub const WTD_STATEACTION_CLOSE: u32 = 2;
pub const WTD_CACHE_ONLY_URL_RETRIEVAL: u32 = 0x1000;
pub const WTD_REVOCATION_CHECK_NONE: u32 = 0x10;
pub const CERT_NAME_SIMPLE_DISPLAY_TYPE: u32 = 4;
pub const WINTRUST_ACTION_GENERIC_VERIFY_V2: GUID = GUID::new(0x00AA_C56B, 0xCD44, 0x11d0, [0x8C, 0xC2, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE]);

#[repr(C)]
pub struct WINTRUST_FILE_INFO {
    pub cbStruct: u32,
    pub pcwszFilePath: *const u16,
    pub hFile: HANDLE,
    pub pgKnownSubject: *const GUID,
}

#[repr(C)]
pub struct WINTRUST_CATALOG_INFO {
    pub cbStruct: u32,
    pub dwCatalogVersion: u32,
    pub pcwszCatalogFilePath: *const u16,
    pub pcwszMemberTag: *const u16,
    pub pcwszMemberFilePath: *const u16,
    pub hMemberFile: HANDLE,
    pub pbCalculatedFileHash: *const u8,
    pub cbCalculatedFileHash: u32,
    pub pcCatalogContext: *mut c_void,
    pub hCatAdmin: HANDLE,
}

#[repr(C)]
pub struct WINTRUST_DATA {
    pub cbStruct: u32,
    pub pPolicyCallbackData: *mut c_void,
    pub pSIPClientData: *mut c_void,
    pub dwUIChoice: u32,
    pub fdwRevocationChecks: u32,
    pub dwUnionChoice: u32,
    pub pUnion: *mut c_void,
    pub dwStateAction: u32,
    pub hWVTStateData: HANDLE,
    pub pwszURLReference: *mut u16,
    pub dwProvFlags: u32,
    pub dwUIContext: u32,
    pub pSignatureSettings: *mut c_void,
}

#[repr(C)]
pub struct CATALOG_INFO {
    pub cbStruct: u32,
    pub wszCatalogFile: [u16; 260],
}

#[cfg(target_pointer_width = "64")]
const _: () = {
    assert!(std::mem::size_of::<WINTRUST_DATA>() == 88);
    assert!(std::mem::size_of::<WINTRUST_CATALOG_INFO>() == 72);
    assert!(std::mem::size_of::<WINTRUST_FILE_INFO>() == 32);
};

#[link(name = "wintrust")]
extern "system" {
    pub fn WinVerifyTrust(hwnd: HANDLE, action: *const GUID, data: *mut WINTRUST_DATA) -> i32;
    pub fn WTHelperProvDataFromStateData(state: HANDLE) -> *mut c_void;
    pub fn WTHelperGetProvSignerFromChain(prov: *mut c_void, signer: u32, counter: BOOL, counter_index: u32) -> *mut c_void;
    pub fn CryptCATAdminAcquireContext2(admin: *mut HANDLE, subsystem: *const GUID, hash_alg: *const u16, policy: *const c_void, flags: u32) -> BOOL;
    pub fn CryptCATAdminReleaseContext(admin: HANDLE, flags: u32) -> BOOL;
    pub fn CryptCATAdminCalcHashFromFileHandle2(admin: HANDLE, file: HANDLE, size: *mut u32, hash: *mut u8, flags: u32) -> BOOL;
    pub fn CryptCATAdminEnumCatalogFromHash(admin: HANDLE, hash: *const u8, size: u32, flags: u32, prev: *mut HANDLE) -> HANDLE;
    pub fn CryptCATCatalogInfoFromContext(catalog: HANDLE, info: *mut CATALOG_INFO, flags: u32) -> BOOL;
    pub fn CryptCATAdminReleaseCatalogContext(admin: HANDLE, catalog: HANDLE, flags: u32) -> BOOL;
}

#[link(name = "crypt32")]
extern "system" {
    pub fn CertGetNameStringW(cert: *const c_void, kind: u32, flags: u32, type_para: *const c_void, name: *mut u16, len: u32) -> u32;
}

// ------------------------------------------------------------------ CNG (SHA-256)

#[link(name = "bcrypt")]
extern "system" {
    pub fn BCryptOpenAlgorithmProvider(alg: *mut HANDLE, id: *const u16, implementation: *const u16, flags: u32) -> i32;
    pub fn BCryptCloseAlgorithmProvider(alg: HANDLE, flags: u32) -> i32;
    pub fn BCryptCreateHash(alg: HANDLE, hash: *mut HANDLE, object: *mut u8, object_len: u32, secret: *const u8, secret_len: u32, flags: u32) -> i32;
    pub fn BCryptHashData(hash: HANDLE, input: *const u8, len: u32, flags: u32) -> i32;
    pub fn BCryptFinishHash(hash: HANDLE, output: *mut u8, len: u32, flags: u32) -> i32;
    pub fn BCryptDestroyHash(hash: HANDLE) -> i32;
}

// ------------------------------------------------------------------ helpers

pub fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

pub fn from_wide(buf: &[u16]) -> String {
    let end = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
    String::from_utf16_lossy(&buf[..end])
}

/// Reads a NUL-terminated UTF-16 string.
///
/// # Safety
/// `p` must be null or point to a NUL-terminated UTF-16 string.
pub unsafe fn from_wide_ptr(p: *const u16) -> String {
    if p.is_null() {
        return String::new();
    }
    let mut len = 0;
    while *p.add(len) != 0 {
        len += 1;
    }
    String::from_utf16_lossy(std::slice::from_raw_parts(p, len))
}

pub fn last_error() -> u32 {
    unsafe { GetLastError() }
}

pub fn os_error(code: u32) -> io::Error {
    io::Error::from_raw_os_error(code as i32)
}

/// An owned kernel handle, closed on drop.
pub struct Handle(pub HANDLE);

unsafe impl Send for Handle {}
unsafe impl Sync for Handle {}

impl Handle {
    pub fn valid(h: HANDLE) -> Option<Handle> {
        if h.is_null() || h == INVALID_HANDLE_VALUE { None } else { Some(Handle(h)) }
    }
    pub fn raw(&self) -> HANDLE {
        self.0
    }
}

impl Drop for Handle {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}

/// An owned service-manager handle.
pub struct ScHandle(pub HANDLE);

impl Drop for ScHandle {
    fn drop(&mut self) {
        unsafe {
            CloseServiceHandle(self.0);
        }
    }
}

/// Byte-stream access to a pipe handle.
pub struct PipeStream(pub Handle);

impl io::Read for PipeStream {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        let mut n = 0u32;
        let len = buf.len().min(1 << 20) as u32;
        let ok = unsafe { ReadFile(self.0.raw(), buf.as_mut_ptr(), len, &mut n, std::ptr::null_mut()) };
        if ok == 0 {
            let e = last_error();
            if e == ERROR_BROKEN_PIPE || e == ERROR_HANDLE_EOF {
                return Ok(0);
            }
            if e != ERROR_MORE_DATA {
                return Err(os_error(e));
            }
        }
        Ok(n as usize)
    }
}

impl io::Write for PipeStream {
    fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
        let mut n = 0u32;
        let len = buf.len().min(1 << 20) as u32;
        let ok = unsafe { WriteFile(self.0.raw(), buf.as_ptr(), len, &mut n, std::ptr::null_mut()) };
        if ok == 0 {
            return Err(os_error(last_error()));
        }
        Ok(n as usize)
    }
    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

/// Converts a SID pointer to its string form.
pub fn sid_string(sid: *mut c_void) -> Option<String> {
    let mut out: *mut u16 = std::ptr::null_mut();
    unsafe {
        if ConvertSidToStringSidW(sid, &mut out) == 0 || out.is_null() {
            return None;
        }
        let s = from_wide_ptr(out);
        LocalFree(out as *mut c_void);
        Some(s)
    }
}

/// The current process token's user SID.
pub fn current_user_sid() -> Option<String> {
    unsafe {
        let mut token: HANDLE = std::ptr::null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return None;
        }
        let token = Handle(token);
        let mut needed = 0u32;
        GetTokenInformation(token.raw(), TOKEN_USER_CLASS, std::ptr::null_mut(), 0, &mut needed);
        if needed == 0 {
            return None;
        }
        let mut buf = vec![0u64; (needed as usize).div_ceil(8)];
        if GetTokenInformation(token.raw(), TOKEN_USER_CLASS, buf.as_mut_ptr() as *mut c_void, needed, &mut needed) == 0 {
            return None;
        }
        let sid = *(buf.as_ptr() as *const *mut c_void);
        sid_string(sid)
    }
}

/// A security descriptor allocated by ConvertStringSecurityDescriptor.
pub struct LocalSd(pub *mut c_void);

unsafe impl Send for LocalSd {}
unsafe impl Sync for LocalSd {}

impl LocalSd {
    pub fn from_sddl(sddl: &str) -> Option<LocalSd> {
        let mut sd: *mut c_void = std::ptr::null_mut();
        let ok = unsafe { ConvertStringSecurityDescriptorToSecurityDescriptorW(wide(sddl).as_ptr(), SDDL_REVISION_1, &mut sd, std::ptr::null_mut()) };
        (ok != 0 && !sd.is_null()).then_some(LocalSd(sd))
    }
    pub fn attributes(&self) -> SECURITY_ATTRIBUTES {
        SECURITY_ATTRIBUTES { nLength: std::mem::size_of::<SECURITY_ATTRIBUTES>() as u32, lpSecurityDescriptor: self.0, bInheritHandle: 0 }
    }
}

impl Drop for LocalSd {
    fn drop(&mut self) {
        unsafe {
            LocalFree(self.0);
        }
    }
}

/// Enables a privilege in the process token.
pub fn enable_privilege(name: &str) -> bool {
    unsafe {
        let mut token: HANDLE = std::ptr::null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, &mut token) == 0 {
            return false;
        }
        let token = Handle(token);
        let mut luid = LUID::default();
        if LookupPrivilegeValueW(std::ptr::null(), wide(name).as_ptr(), &mut luid) == 0 {
            return false;
        }
        let tp = TOKEN_PRIVILEGES { PrivilegeCount: 1, Privileges: [LUID_AND_ATTRIBUTES { Luid: luid, Attributes: SE_PRIVILEGE_ENABLED }] };
        AdjustTokenPrivileges(token.raw(), 0, &tp, 0, std::ptr::null_mut(), std::ptr::null_mut()) != 0 && last_error() == 0
    }
}
