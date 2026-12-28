# Performance analysis and optional read-only MCP

Click a performance card to open analysis; Back to files or Escape restores
the existing browser. Live activity uses the shared rolling hour. Recorded
ranges require Record history, default off. Retain 1, 7 or 30 days in the
configured Pathweft data location (Storage → Change location includes it).
Aggregate observations are stored every five seconds; a selection of heavy
processes every ten seconds. This is not a complete process execution audit.
Gaps and unavailable counters are not zero activity. Folder/file I/O is live
only and is never added to background history. Recording off preserves old
observations; retention is applied while recording.

Expanded analysis adapts SysOptimizer's History graph: peak-preserving rounded
steps, grouped event markers, a time cursor and overview navigation. Hover to see
recorded apps near a moment; click to pin, click the pin again to release it.
Drag across the graph or overview to select a range, scroll to zoom, or right-drag
to pan. Now clears the selection. Left/right keys inspect moments and up/down
visit event markers. Tables show the selected moment/range; missing snapshots
are explicit. Chart peaks are separate from the interval averages returned by
summary queries. Events remain collection/counter/gap facts and sampled spikes;
this view does not add a process-launch audit, temperatures or new collectors.

Agents on this PC reach the MCP through LLM Coordinator's Pathweft gate (since
Coordinator 0.29.31): `coordinator-client gate run --tool pathweft`, described by
the installed `pathweft-monitor` skill. The gate launches the installed
`C:\Program Files\Pathweft\Pathweft.exe --performance-mcp` itself, binds to the
server name "Pathweft" rather than a version, so updates need no rebinding, and
admits only `get_`/`list_`/`find_`/`search_` tools. Do not register the executable
directly as a per-chat MCP server. Pathweft keeps the `--performance-mcp`
argument and the server name stable, and gives every read tool one of those
prefixes; the review-gated write tools use `set_`.
Outside the gate, any client can start Pathweft.exe with the single argument
`--performance-mcp` over stdio. Use the same portable location
or PATHWEFT_PROFILE as the browser to select its recorded history. This entry
reads local history without launching a browser, collector, elevation prompt or network
listener. `get_current_usage` means latest recorded observation plus its age;
it may be absent or stale when recording is off or Pathweft has exited.

Tools: get_current_usage, get_usage_summary, get_top_processes, find_spikes,
get_app_history and get_events. `last_minutes` defaults to60, up to43200, or
use paired `from`/`to` ISO timestamps with an explicit timezone, up to30 days.
Metrics: cpu, ram (percent in summaries, bytes for processes), gpu, disk (bytes/s).
Select a GPU/physical-drive ID from current usage with `device`; historical
process disk activity is unavailable. App history requires `name`. `threshold`
defaults to80; `limit` is1..500 and truncated detail counts are reported.
Aggregates always include all matching stored observations. Sampled spikes
identify observed exceedances, not causes. Events cover collection/gap/counter
state, not security or exact app launches/exits. No mutation tools are exposed.

The app activity recorder adds get_run_history, get_workloads,
get_top_consumers, get_app_usage and get_activity_intervals. They take
`last_minutes` (default 1440, up to 43200) or `from`/`to`, an optional `name`
(part of the executable path, and for get_run_history also of the command
line; required by get_app_usage), `metric` (cpu, io,
memory or starts) and `limit` (1..500, default 50).

- get_run_history: exited program runs overlapping the range (path, PID, parent,
  start/exit, CPU, I/O, peak memory, exit code, launching workload) and, since
  1.1.88, `command_line` (passwords, tokens, keys and URL credentials masked; at
  most 2,048 characters) and `working_directory` (null when the process ended or
  was protected before it could be read). Runs recorded earlier have nulls.
  Short light processes are only counted in their workload.
- get_workloads: launching process trees, such as one build command, with
  process count, CPU, I/O, largest peak memory, duration and the first
  process's `root_command_line`.
- get_top_consumers: per-executable totals over the range from 5-minute usage
  buckets, long-running programs included.
- get_app_usage: the 5-minute buckets of executables whose path contains `name`.
- get_activity_intervals: recorder intervals with active, idle (no input for 5
  minutes) and locked state, lost-event counts and off gaps.

Since 1.1.68 the same server is named Pathweft and also answers these read-only
tools. Paged tools take `offset` and `limit` (1..500, default 100). Since 1.1.101
(MCP-09) every paged answer, search_files included, has `status`, `rows`,
`total`, `offset`, `limit`, `returned`, `has_more` and `next_offset` (null on the
last page), and the status ends with "Rows 1-100 of 247. More rows: call again
with offset 100" or "This is the last page". A full page of `limit` rows is one
page, not a cap. Time-range tools without an offset say when `limit` cut the
range short. Arguments outside each schema are
structured errors, and paths must be absolute local or UNC.

- get_maintenance(category, target): rows of Startup, Services, Windows tweaks,
  Windows apps or Security check as the Maintenance tab shows them, read as the
  signed-in user. Cleanup lists each target (or one `target` id) with its size,
  file count and the method used: the Pathweft index for the temporary-file,
  error-report and thumbnail folders, the package manager's own report for its
  cache, otherwise a direct measurement. User temporary files means the
  signed-in user's TEMP folder, not the TEMP of the program that started the MCP. This is a size report, not the exact
  review the tab performs before cleaning; nothing is removed.
- get_maintenance_changes: Pathweft's Maintenance change journal (id, kind,
  phase, what it saved, whether it can be restored). It records no times.
- list_folder(path), get_file_details(path): metadata only (sizes, times,
  attributes, link targets, executable version details); contents are never read,
  with one exception that must be asked for: `game` true with get_file_details
  reads at most 16 MB of that file and adds `game`: console, title, encrypted and
  rows (name, value) as on the preview's card, or `reason` (not_a_game,
  online_only, private_drive, unreadable). Title keys are left out.
- get_folder_size(path) or get_folder_size(paths): the Pathweft index's folder
  size, otherwise Pathweft's cached size if still current, otherwise unknown. It
  never starts a scan. Since 1.1.89, `paths` takes 1 to 1,024 folders and asks
  the index once; it returns `rows` in the same order and `total`.
- search_files(query, match_path, match_case, whole_word, regex, sort,
  descending, visible_only, locations, archives, offset, limit): the Pathweft index service with Everything-style
  syntax (docs/index-service/PROTOCOL.md); unsupported functions are refused with
  a message. Sort by name, path, size, extension, created or modified. Returns
  path, type, size, created, modified and attributes, with the total; the status
  says when the index is still updating. An unavailable index is reported, and
  the MCP never restarts it. Since 1.1.89 (MCP-08):
  - `archives` (since 1.1.275, ARCS-07): hide (default), include or only what lies
    inside zip, 7z and rar archives; `crc32:` and `blake2sp:` imply include. Such a
    row has `archive`: path, stored, index, checksum_type, checksum, flags, local_time.
  - `updating`, `updating_stores` and `elapsed_us` are the service's own fields.
    A zero total while a store is updating may not be a real no-match.
  - `visible_only` keeps only what the signed-in user can open; the total and
    paging follow it.
  - `locations` (0 to 10, default 0) gives each file hit of a `content:` query
    the stored start of up to that many matching chunks, verbatim from the
    content worker: `{"line","column","offset"}` (1-based line and column,
    UTF-8 byte offset) for text, or page, sheet, slide and similar fields plus
    `"engine":1` for documents. No length, no text, no terms (IDX-18).
- get_index_status: the service's `status` reply as sent: version, protocol,
  pid, uptime, memory, and per store name, kind (`ntfs` or `folder`), state
  (`loading`, `scanning`, `reloading`, `ready`, `offline`, `error`,
  `waiting-for-user`), items, folders, load time, memory, error and owner.
  `ready`, `scanning` and `reloading` stores still answer searches.
- get_content_status: `content` (per content-indexed folder: files, pending,
  current, stale, failed, unsupported, unavailable, reconciled, error;
  `store_bytes`; `waiting`, the pending and stale files without an error) and
  `scopes` (path, added, reconciled, error). Times are Unix seconds, 0 if never.
  The status says when no folder is content-indexed, in which case `content:`
  matches nothing.
- get_content_state(folder, offset, limit): the files directly in one folder
  (not subfolders) with state (`pending`, `current`, `stale`, `failed`,
  `unsupported`, `unavailable`), `indexed` (Unix seconds) and error. A folder the
  caller cannot list is an error.
- No MCP tool adds or removes content-indexed folders, adds or removes index
  folders, or rescans; those stay in Pathweft's Settings. A version-1 index
  service (no content index) is reported as such.
- get_boots, get_system_changes, get_insights: Windows starts, updates and
  driver/feature/app changes, and derived findings as in the Insights view.
  They take `last_minutes` (default 30 days) or `from`/`to`. Installed-app
  changes come from baselines Pathweft already saved; no new baseline is taken.
  Windows lets only administrators read the boot diagnostics log; see below.
- Network (NET-12, S106) reads the Pathweft network monitor service through its
  local pipe (`Pathweft.Network.v1`, docs/NETWORK-MONITOR.md section 5). When the
  service is not running, both tools return an error that says so. Ranges take
  `last_minutes` (default 60, at most 366 days) or `from`/`to` (ISO times with Z
  or an offset).
  - get_network_usage(last_minutes, from, to, app, offset, limit): per-app bytes
    received (`in`) and sent (`out`), largest first, with `by_iface` (physical,
    tailscale, vethernet, loopback, other). The answer also gives `tier` (minute,
    hour, day or month, chosen by the service for the range), `coverage_from`,
    `network_total` (without loopback and Tailscale tunnel overhead), `totals`
    per interface class and `gaps` (`[start, end, reason]`). WSL and Hyper-V
    guests are one row of kind `guests`, measured from the vEthernet adapter
    counters once a minute, with no connection rows. Bytes inside a gap
    are unknown, not zero. Paged like the other tools. `app` is an identity id
    from these rows.
  - get_network_connections(last_minutes, from, to, app, ip, port, iface, after,
    limit): fine-tier rows, oldest first. Each row has `id`, `t`, `app` and
    `app_name`, `ip`, `port`, `proto`, `iface`, `in`, `out`, `dns` and
    `dns_match`. At most `limit` rows (500); when `has_more` is true, call again
    with `after` = `next_after`. Fine rows are kept for a limited time;
    `retention_from` is the oldest row kept, and `complete_coverage` is false
    when retention has already removed rows the range asks for. Before the
    service's first row nothing was recorded. Loopback is not recorded at
    this tier.
  - Nothing is blocked, allowed or changed; the tools only read.
- Control D (MCP-10, S189), from the log Pathweft collects (Settings >
  Control D) and, for rules, Control D itself with the token saved in Pathweft:
  - get_controld_status: on or off, `token_saved` (the token is never given),
    `write_token_needed`, the endpoints and the main one, kept days, the last
    collection, error and retry, and the span of the collected log.
  - get_controld_decisions(last_minutes, from, to, endpoint, domain, decision,
    offset, limit): decisions newest first; `endpoint` by id or name, `domain`
    with its subdomains, `decision` blocked, allowed, redirected or failed;
    paged like the other tools; `gaps` are periods whose log was not read.
  - get_controld_summary(last_minutes, from, to, endpoint): counts per decision
    and the 20 domains asked most often in each.
  - get_controld_rule(domain, endpoint): the domain's custom rule in the
    endpoint's profile (default the main endpoint), the profile and folders.
- Firewall: get_firewall_blocks lists Pathweft's own blocks (app, name,
  direction, whether the rule is still present), whether Protect is on, folder
  blocks and the count of migrated rules.
- Thermals (THERM-12, S194): get_thermals(metric, last_minutes, from, to,
  limit) reads Pathweft's hardware service: `snapshot` (the current reading,
  the CPU and GPU maximums and since when, the last spike, stale), `health`
  (version, uptime, samples, CPU temperature availability), `history` of one
  metric (cpu_temp default, cpu_load, cpu_power, gpu_temp, gpu_load, gpu_power,
  gpu_mem_temp; last 60 minutes default) as [time, average, maximum] points,
  `spikes` (newest first, `limit` default 20) and `stability` (WHEA errors,
  unexpected shutdowns and blue screens from the last 7 days, with
  `stability_available`). Read only.
- Write tools (MCP-11, S189): set_controld_rule(domain, action block, allow or
  remove, endpoint, enabled, folder, comment) and set_firewall_block(app,
  direction in or out, block; allowing a direction Windows Firewall's default
  blocks adds Pathweft's allow rule). Each call opens Pathweft's own review window on
  the desktop; nothing changes unless the owner presses Apply there. The answer's
  `state` is Confirmed, Not confirmed, Not applied, Write token needed, Nothing
  to change or Declined (closed, cancelled, or unanswered for 10 minutes), with
  `detail`, `review` (what the window showed) and `after`. The Control D token
  never leaves Pathweft. The gate admits the `set_` tools once LLM Coordinator
  allows that prefix.

Apart from those two write tools, nothing is applied, cleaned or uninstalled. Since 1.1.69, reads that Windows keeps
for administrators use the administrator session (boot diagnostics, the Security
check, folders only administrators can list). The installed copy starts that session
through its on-demand task after your one approval, never with a prompt, and ends it
when the MCP exits. Without it (a portable copy, never approved, or turned off) these
read as the signed-in user and say what could not be read.

MCP stdio lifecycle and negotiation follow the [protocol specification](https://modelcontextprotocol.io/specification/2025-06-18/basic/lifecycle)
and [transport contract](https://modelcontextprotocol.io/specification/2025-06-18/basic/transports).
Supported versions:2025-06-18 and2024-11-05. Unknown proposals negotiate2025-06-18.
Requests are limited to65,536 characters. Closing stdin ends the server.
