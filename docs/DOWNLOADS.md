# Downloads service (S229)

Authority for the DL requirements. GitHub issue 172. Owner (2026-12-18): "yeah aria2c, but lets see
if we can add the rusted source code instead of the binary itself (so we can add more modules,
integrate byparr support and son on)". Owner (2026-12-21) on release size: "you are really pushing
very small improvements lately". The option ships off.

## Engine source

The engine is aria2-rust (https://github.com/balovess/aria2_rust), a Rust rewrite of aria2 with the
same options and the same JSON-RPC interface, at commit 2fc9ecef50 (release 0.3.15, 2026-11-27).
Its four crates (aria2, aria2-core, aria2-protocol, aria2-rpc) are copied as source into
`native/pathweft-downloads/vendor/aria2-rust/` with their LICENSE, and built together with
Pathweft's own crate. No aria2c binary is shipped. Pathweft's changes to the copied crates are
listed in `native/pathweft-downloads/vendor/aria2-rust/PATHWEFT-CHANGES.md`;
`scripts/update-aria2-rust.py` copies a newer upstream commit over the vendored tree and lists the
files that collide with those changes.

## Requirements

| ID | Required behavior and acceptance |
| --- | --- |
| DL-01 | Engine from source. `native/pathweft-downloads` builds `pathweft-downloadd.exe` through the Rust gate from the vendored crates (HTTP/HTTPS, FTP, SFTP, BitTorrent, Metalink; no terminal UI). The upstream self-update path and its update helper are never reachable from Pathweft's binary. THIRD-PARTY-NOTICES.md names aria2-rust with its URL and commit. Acceptance: the gated build succeeds; the package holds `services/downloads/pathweft-downloadd.exe` and no aria2c; `pathweft-downloadd.exe --version` names the engine commit. |
| DL-02 | Per-user service process. `pathweft-downloadd.exe` runs as the signed-in user (no Windows service, no administrator rights), without a console window, one instance per user (a named mutex in the session's Local namespace). Its JSON-RPC listens on 127.0.0.1 only, on a free port chosen at start, with a random 32-byte secret. Port and secret are written to `downloads\rpc.json` in Pathweft's profile folder; the file's ACL grants only the user and SYSTEM. RPC calls without the secret are refused, except aria2's own catalogue calls system.listMethods and system.listNotifications, which aria2 answers without a token and which reveal no download. The engine's session (unfinished and paused downloads) is saved every 60 seconds and at shutdown, and restored at start. Its log rotates in `downloads\logs` (five files of 5 MB). Subcommands: `run` (default), `stop` (graceful shutdown of this user's instance through RPC, waiting up to 15 s), `--version`. Acceptance (downloads scenario): a second instance exits at once with a message; a call with a wrong secret is refused; the listener is bound to loopback only; a stop and restart keeps a paused download in the list with its progress. |
| DL-03 | Lifecycle. The service starts only when Downloads is on. Turning it on starts it and adds a per-user startup entry (HKCU Run, value `Pathweft Downloads`) so unfinished downloads resume at sign-in; turning it off stops it gracefully and removes the entry. Pathweft starts it when Downloads is on and it is not running. It keeps running when Pathweft closes. The installer stops it gracefully before replacing its files (`stop`), and Pathweft starts it again afterwards. If it exits unexpectedly, the Downloads view says it stopped and offers Start. Acceptance (scenario, with the startup entry written to a test registry key): on, off, restart after a kill, and the installer's stop step. |
| DL-04 | Settings. Settings, Services gets a Downloads entry beside the index and network services, with a Downloads switch (off by default). When on, ThermalsChoice-style rows show the download folder (default: the user's Downloads folder, Browse button), simultaneous downloads (default 5), connections per server (1-16, default 8), global download and upload limits (0 = no limit, KB/s), BitTorrent seeding (dropdown: Don't seed (default), Until ratio 1.0, For 1 hour), and Byparr (a switch, and when on, its address, default `http://localhost:8191`). Pathweft writes them to `downloads\settings.json`; the service applies a changed file within 2 s (aria2.changeGlobalOption for engine options) and reads it at start. Acceptance (scenario): each setting reaches the service's global options. |
| DL-05 | Downloads view. The Network window gets a fifth widget, Downloads (active downloads and total speed), shown while Downloads is on; selecting it shows the downloads list in the existing GridView ListView pattern: name, size, progress, download speed (Accent), upload speed (TransferWarn, torrents only), time left, status. Toolbar: Add (a URL, magnet link or several, one per line, through PromptDialog.Ask), Add torrent (a .torrent or .metalink file), Pause, Resume, Remove, Pause all, Resume all, Clear finished. Remove of an active download asks first (PromptDialog.Choose); a separate Remove and delete files also deletes the downloaded file and its control file after asking. A row's context menu adds Open, Show in Pathweft and Limit speed (per-download limit). The list refreshes every second while the view is shown and not at all while hidden. Acceptance (scenario, loopback fixture server): add from URL and from a .torrent file, progress and speed advance, pause, resume, remove, remove and delete files, clear finished, per-download limit reaches the service. |
| DL-06 | Finished downloads in the file explorer. Open starts the file with its default program; Show in Pathweft opens its folder in a Pathweft tab with the file selected; double-click on a finished row is Open. Pathweft's own downloads (light updates, firmware) are not routed through the service. Acceptance (scenario): Show in Pathweft selects the finished file in the test profile's pane. |
| DL-07 | Modules and Byparr. Pathweft's crate has a module interface: a module sees each download's state changes and may re-add a failed download with extra options. Byparr (https://github.com/ThePhaseless/Byparr) is the first module. When it is on and an HTTP(S) download fails with status 403, 429 or 503, the module asks Byparr (`POST <address>/v1`, `{"cmd":"request.get","url":...,"maxTimeout":60000}`), and when Byparr answers with a solution, re-adds the download once with the solution's cookies (Cookie header for that host) and user agent, to the same folder and file name, and removes the failed entry. A download is retried through Byparr at most once; the row shows "Through Byparr", and a failure shows Byparr's message. Byparr unreachable leaves the original error with "Byparr unreachable". Acceptance (scenario, fake Byparr on loopback and a fixture URL that answers 403 without the cookie): the retry succeeds with the cookie; a second 403 does not loop; Byparr off leaves the 403. |
| DL-08 | MCP. Read tools `downloads_list` (each download: id, name, status, size, done, speeds, folder) and `download_status` (one id, with its files and error). Write tools `download_add` (URLs or magnet links, or a .torrent path; optional folder), `download_pause`, `download_resume`, `download_remove` and `downloads_set_limits` (global or per download) go through Pathweft's existing MCP review window and change nothing until Apply. While Downloads is off the tools answer that it is off. Acceptance (scenario): the read tools answer from the running service; each write tool queues a review and acts only after Apply. |
| DL-09 | Privacy and robustness. Download URLs, file names and Byparr cookies stay local: they are not written to Pathweft's diagnostics ZIP (counts only) or to any public text; the cookie is not logged. A download folder that is missing is created; one that cannot be written fails that download with the engine's message and does not stop the service. A full disk fails that download with the engine's message and keeps its partial file and control file, so adding the same link again to the same folder continues it. Acceptance (scenario): the diagnostics ZIP holds the downloads count and no URL; an unwritable folder fails one download while another continues. |

## Interface between the service and Pathweft

All files are in `<profile>\downloads\`, where `<profile>` is Pathweft's profile folder (PATHWEFT_PROFILE in tests).

- Command line: `pathweft-downloadd.exe [run] --profile <profile>`; `pathweft-downloadd.exe stop --profile <profile>`; `pathweft-downloadd.exe --version`. Exit codes: 0 done, 2 already running (run), 3 not running (stop), 1 error.
- `stop` without `--profile` (the installer's step, which cannot resolve the user's profile): every running `pathweft-downloadd.exe` whose image path equals the stopping exe's own path is signalled through its named event `Local\Pathweft.Downloads.Stop.<pid>` (created by each instance at start), shuts down gracefully (session saved), and is terminated if it has not exited after 15 s. Instances started from another path (test builds) are not touched.
- Single instance: mutex `Local\Pathweft.Downloads.<first 16 hex of SHA-256 of the lower-cased full profile path>`.
- `rpc.json` (written by the service after its listener is up, removed at clean exit): `{"port":N,"secret":"<64 hex>","pid":P,"engine":"aria2-rust 0.3.15 2fc9ecef50","started":"<UTC ISO-8601>"}`. Pathweft calls `http://127.0.0.1:<port>/jsonrpc` with `token:<secret>` as the first parameter (aria2's convention).
- `settings.json` (written by Pathweft): `{"dir":"...","max_concurrent":5,"connections_per_server":8,"max_download_kbps":0,"max_upload_kbps":0,"seeding":"none|ratio1|hour1","byparr":{"enabled":false,"url":"http://localhost:8191"}}`. Missing or unreadable means the defaults.
- `modules.json` (written by the service when a module note changes): `{"<gid>":{"module":"byparr","note":"Through Byparr|Byparr unreachable|<Byparr message>","replaces":"<old gid>"}}`.
- `session.txt` (the engine's session file) and `logs\service.log`.

## Rulings

- Ruling: a per-user process, not a Windows service - downloads belong to the user and land in the user's folders, and nothing needs administrator rights - if wrong, a later stage moves it into a service with an impersonated writer.
- Ruling: Pathweft embeds the engine through the aria2 crate's own `App` (options built by Pathweft, not parsed from a user command line) and talks to it through its JSON-RPC - the engine stays unchanged and upstream updates stay mechanical - costs one loopback hop per call.
- Ruling: modules run in the service process beside the engine and act through its RPC - keeps Pathweft's code outside the vendored crates - a module that needs to see requests before they are sent (not needed for Byparr) would need a change in the vendored HTTP code.
- Ruling: BitTorrent seeding defaults to Don't seed - uploading stops when a torrent completes; while it downloads, its peers get pieces as BitTorrent requires - users who want to seed pick Until ratio 1.0 (no time limit) or For 1 hour (no ratio limit).
- Ruling (audit, 1.1.258): aria2's unauthenticated catalogue calls stay as aria2 defines them - they list method names only - a client cannot probe downloads without the secret.
- Ruling (audit, 1.1.258): a full disk fails the download instead of pausing it - the vendored engine marks storage errors as failures, and continue=true resumes the partial file when the link is added again - changing the engine's error model is a vendored change kept out of this release.
- Ruling: Byparr retries only on HTTP 403, 429 and 503 - those are what challenge pages answer with - a challenge served with status 200 is not caught.

## Review Focus

- The service is still running when the installer replaces it: the update must not fail or leave the old exe.
- Pathweft is opened twice, or the service is started at sign-in and by Pathweft at once: one instance.
- A paused 2 GB download survives sign-out and sign-in with its progress.
- Byparr returns a solution that still gets 403: no retry loop.
- rpc.json is stale after a crash (old port): Pathweft detects the dead port and restarts the service instead of showing an empty list.
