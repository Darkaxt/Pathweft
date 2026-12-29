# Video converter (S287)

Owner, 2026-12-29, on the streamed videos: "if you are implementing that, consider adding support (importing) "Re-encode"". Re-encode is his own converter: a queue that turns finished videos into H.265 while Windows is locked.

Original: Re-encode 2.0.3 (Rust, private repository, commit `f083ad4`), its browser extension as the only known caller, its documents. It continues [DOWNLOADS-STREAMS.md](DOWNLOADS-STREAMS.md), whose FFmpeg it uses (STREAM-14).

## Requirements

| ID | Requirement and acceptance |
| --- | --- |
| CONV-01 | **A program of its own**, `pathweft-convertd.exe`: per user, without administrator rights and without a window, one per Windows session. It works with Pathweft closed and has its own sign-in entry while it is on, like the downloads service (DL-03), so a waiting queue goes on after a restart of Windows without Pathweft being opened. Pathweft and a hand-over start it too. It ends when it is told to or when it is switched off. It sleeps while there is nothing to do. When it ends unexpectedly, Pathweft and the next hand-over start it again. Off until it is switched on, or the old converter is taken over (CONV-13). |
| CONV-02 | **The queue** survives a power cut: a job is stored before the answer says so. First in, first out, one at a time. The same file (path, size and time of change; one path however it is written) is not queued twice, and one that failed goes back in when it is sent again. |
| CONV-03 | **Only while Windows is locked**, per job, on at first. On unlock, or when the state is not known, the running work is suspended at once and goes on at the next lock without losing progress, however long that takes. A job without this condition runs at once and is never paused by an unlock. A lock that comes while the queue sleeps wakes it. |
| CONV-04 | **It stays out of the way:** at most 5 % of the processor at first (a setting, 1 to 100), idle priority, very low disk and memory priority, held for every helper process; one thread for each part of the work up to a limit of 10 %, above that as many as the limit can use; FFmpeg never outlives the converter. With "only on mains power" (off at first) it is suspended on battery. |
| CONV-05 | **Quality:** High (CRF 24, slow; at first), Medium (CRF 28, medium), Small (CRF 30, fast), all H.265 with x265. Size, frame timing, colour information, HDR data and rotation stay as they are; HDR data of a kind that the encoder cannot carry on (Dolby Vision, HDR10+) makes the job fail with its name, before it starts: x265 drops HDR10+ without a word, and it shows only in the data of the frames; all sound tracks are copied unchanged. The result carries the mark `h265-reenc` in its comment, as before. |
| CONV-06 | **Nothing is lost silently.** Subtitles, chapters, attachments and cover pictures are kept. The container stays what its name says (mp4, m4v, mov, mkv); a file whose container cannot hold H.265 (webm, avi, flv, wmv, ts and others) becomes an `.mkv` beside it and takes its place only after the checks. A track that cannot be kept makes the job fail with its name; the original stays. |
| CONV-07 | **Checks before the original is replaced:** the same number of picture, sound and subtitle tracks; H.265 with the same width, height and, when known, number of frames; each sound track with the same codec, channels, layout and rate; a length that differs by at most 0.1 s or two frames. |
| CONV-08 | **Replacing.** Only a smaller result replaces the original, in one step, after it is written to the disk, and only when the path still leads to the same file. Created, changed and accessed times, attributes, permissions and other data streams are carried over. Already H.265, or not smaller: the original stays and the row says which of the two. After any failure the original is as it was. When another program holds the original so that it cannot be replaced, the finished and checked result is kept, the row says who or what it waits for, and the replacement is tried again each minute and at each lock; Remove deletes the result. While a job runs nobody can write to its file; reading, renaming and deleting stay possible. |
| CONV-09 | **After an interruption** (stop, crash, restart of Windows, update) the job goes on in its old place in the queue. The picture is converted in parts of some minutes, cut at key frames and joined at the end; sound, subtitles and the rest are copied once from the original. Finished parts lie in a hidden folder beside the original, on the same drive, and stay, so an interruption loses at most the part in work; they count only while the original is unchanged. Pathweft's setup leaves a running or suspended converter alone when its own files and FFmpeg's are the same by content; otherwise it stops it, and it goes on after the update. A part that cannot be read or removed, or one that belongs to no job, stops only that job, not the queue. A disk that is full, or a drive that is away, says so; the job waits for the drive. |
| CONV-10 | **Page** "Converter", with the downloads in the Network view: running (progress, time left, speed, paused and why), waiting, done (old and new size, saved in all), failed with the reason. Add files, Start now (without waiting for the lock), Pause and Resume of all, Try again, Remove, Move up and down, Clear finished, Show in folder; quality and lock condition per job. Search, columns and the "at once" command bar are those of the downloads page. |
| CONV-11 | **Ways in.** The right-click menu of video files and of a selection ("Convert to H.265"); a switch "Convert finished videos" for downloads, off at first, for all or for streamed ones, and per download in the Add box; "Convert to H.265" on a finished download's row. A file that a torrent still seeds waits until the seeding has ended; the page; `--convert` for programs with `add`, `list`, `remove`, `retry`, `pause`, `resume`, `stop`, `settings` and `status`; agents with `get_conversions` and `set_conversion` through the review window; automations: "A conversion finished" as a trigger and "Convert files" as an action. |
| CONV-12 | **Hand-over from the browser.** The program answers the browser's native messages as Re-encode does: framing, `ping`, `status`, `encode` with `filePath`, `preset`, `startWhenLocked`, `downloadId`; `requestId` comes back unchanged; `queued` or `skipped` only once the job is stored; `failed` with a readable reason. It recognises a start by Chromium (extension address) and by Firefox (manifest path) without a word of its own. The present extension works without a change. |
| CONV-13 | **Taking over Re-encode.** Settings offers it when it is found: what will move is shown first (jobs waiting, history, browsers registered). Then its programs are asked to stop, its queue and history are copied by SQLite's own backup, an interrupted job goes back to waiting, the browser registrations that lead to it are pointed to Pathweft with the same callers, and its start with Windows is switched off. Its files stay where they are, and "Give back" undoes all of it, with jobs done since then kept. The two never run at the same time. This happens only when the owner presses it. Uninstalling Pathweft gives back first, so no browser is left pointing at a program that is gone. |
| CONV-14 | **What it says.** After an unlock one notice with the numbers of successful and failed jobs of the locked time, without file names, with "Show queue"; shown once, also over a restart; nothing when no job ended. When Pathweft is not running, the converter starts it only to show this notice, in the same style, and "Show queue" opens the page. Pathweft's own icon by the clock shows the state in its text and menu; there is no second icon. Notices have their switch with the others. |
| CONV-15 | **Settings** under Internet, Downloads, Converter: the switch, quality, only while locked, processor limit, mains power, convert finished videos, FFmpeg (STREAM-14), take over. In the settings backup, as they hold nothing private; the queue and the history, which name files, are in no backup. |
| CONV-16 | **Logs and diagnostics:** a log that is limited in size, without file names; diagnostics hold counts only. Help, What's new and the settings search have their rows. |

## The original, row by row

| Re-encode | Here |
| --- | --- |
| Native messages: framing, limits, `ping`, `status`, `encode` and all its answers | CONV-12 |
| Two host names, manifests, registered browsers, allowed callers | CONV-13; new registrations are made for Chrome, Edge, Helium, Brave and Firefox with the callers found, as only the browser checks them |
| Modes tray, agent, host, `agent --once`, stop, diagnostics, backup | CONV-01, CONV-11 (`status`, `pause`); `--once` and a separate root as test options; a copy of queue and history is made before the take-over (CONV-13) |
| Queue in SQLite, order, one at a time, duplicates, sending a failed one again | CONV-02 |
| Recovery at the start; an interrupted job starts from zero at the end of the queue | CONV-09; better: it keeps its place and its finished parts |
| No pause, remove, reorder or retry button | CONV-10 |
| Lock detection, suspend and resume, jobs without the condition | CONV-03 |
| 5 % processor, idle, very low disk and memory priority, one thread for each part, no window, nothing outlives it | CONV-04 |
| FFmpeg from PATH and the registry | Better: it comes with Pathweft; another one by a setting (STREAM-14) |
| Three qualities, sound copied, frame timing, mark, index in front | CONV-05 |
| Always MP4 content, whatever the name; subtitles, attachments and data dropped | CONV-06 |
| Checks of tracks, sizes, frames, length | CONV-07 |
| Already H.265, not smaller, no sound, no picture, empty, busy | CONV-08; each has its own words in the row |
| Three times kept, flush, one-step replacement, same file check | CONV-08 |
| Partial file beside the source, scratch folder | CONV-09; the scratch folder is the profile's, not a fixed drive |
| Tray icon in four states with texts, double-click, menu, Exit | CONV-14, CONV-10; "Exit" is the switch and Pause |
| Queue window: 20 records as raw text | CONV-10 |
| Unlock summary: when, what counts, text, "Show queue", 8 s, pointer over it | CONV-14, in Pathweft's notice style |
| Logs per mode without a limit | CONV-16 |
| Start with Windows by a shortcut | CONV-01: its own sign-in entry |
| Installer, recovery copy, rollback | Pathweft's setup; "Give back" in CONV-13 |
| Extension: its two switches, pending list, retries, notices | stay in the extension |

## Where it applies

Window (page, right-click menu, Add box, Settings), notices and icon, command line, agents, automations, browser, downloads (a finished file, a file per torrent, an unpacked video), restart and recovery: requirements above. Not applicable: the remote view of other PCs, which shows files and starts no work there; files inside archives and on read-only or streamed cloud places, where the original could not be replaced: the command is off there and says why; a mounted vault: allowed by the user's own click, but no name of it is kept in the history after the drive goes.

## Rulings

- Ruling: a program of its own, not a part of the downloads service - converting for days at 5 % and suspending processes must not touch downloads, and the browser starts it by itself - cost if wrong: one more program to ship and update.
- Ruling: STREAM-14's limit of 120 seconds without an answer holds for joining only, never for a conversion that is suspended or slow.
- Ruling: converting in parts (CONV-09) rests on a trial with made-up videos: the same number and times of frames, sound in step, and no visible loss at the joins - days of work at 5 % should not be lost by a restart - the trial passed (2026-12-29, FFmpeg 9.1): cut at key frames with the times kept, converted with the times passed through, joined without durations of their own; every frame within 1 ms of a conversion in one go, same size and quality, about 7 % more time with parts of one minute.
- Ruling: no "keep the PC awake while converting" - the original has none, and it would change how the laptop sleeps.
- Ruling: conversion by the graphics card is not offered - the original is x265 at a measured quality; it can be added as a further quality when asked for - cost if wrong: slow conversions stay slow.

## Review focus

- Lock, unlock and lock again within a second; sleep while a conversion is suspended; sign-out in the middle.
- A file of 40 GB, two sound tracks, subtitles in picture form, variable frame rate, HDR.
- The original is renamed, changed or deleted while its job runs or waits.
- Both converters installed; the old one still running when the take-over is pressed; a take-over that is interrupted half way.
- A hand-over from the browser while Pathweft is being updated; an update in the middle of a conversion.
- Windows restarts by itself at night and nobody opens Pathweft for days.
