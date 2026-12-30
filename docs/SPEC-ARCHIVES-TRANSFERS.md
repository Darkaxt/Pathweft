# Archives and Transfer Requirements

Part of [`SPECIFICATION.md`](SPECIFICATION.md). Native archive browsing/editing, writable RAR, archive parity, and REA-driven transfers.

### Native archive browsing and editing

| ID | Requirement and acceptance |
| --- | --- |
| ARCHIVE-01 | Integrate a pinned 7-Zip-backed library/SDK into the file manager. Record exact read/write format capabilities, selected source/native dependencies and terms. Verify real ZIP/7z and representative additional supported formats without requiring a standalone archive utility window. |
| ARCHIVE-02 | Browse archive paths/folders through normal panes, tabs, breadcrumbs, selection and sorting, as virtual folders. Open an archive directly and navigate its tree without extracting the whole archive first. Preserve ordinary ZIP browsing and existing file-manager behavior. Verify representative nested paths and honest unsupported/corrupt/encrypted/multipart states. |
| ARCHIVE-03 | Provide rename/copy/cut/paste for writable formats, including filesystem-to-archive, archive-to-filesystem and archive-to-archive workflows. Keep one application action/transfer owner and explicit conflict decisions. Read-only formats expose their actual capabilities; do not imply write support where the backend lacks it. Verify real operations and destination contents through the integrated UI. |
| ARCHIVE-04 | Stage and verify archive edits before publishing a replacement. Failed/canceled writes preserve the original archive; a cut removes its source only after the destination operation is verified. Detect concurrent source changes before replacement. Verify conflicts, interrupted writes, invalid/traversal entry paths and data preservation; never silently extract an entry outside its selected destination. |
| ARCHIVE-05 | Open selected archive entries and integrate eligible internal previews through controlled, entry-bound extraction where needed. Own temporary content until its actual consumer is finished; do not delete files merely because a launcher exited or a delay elapsed. Passwords remain ephemeral/private. Verify opening/previewing actual entries, resource release and reviewed cleanup without executing content during preview. |

### Embedded writable RAR extension (S4R)

User authorization: "Give it a try, you can ... choose how to better integrate
it" (2026-10-29). Use the selected Rust library internally without deciding a
whole-application Rust migration. Full compatibility with every historical RAR
variant is not established by the upstream feature list; unsupported preservation
must be detected and reported rather than silently converting or losing data.

| ID | Requirement and acceptance |
| --- | --- |
| RAR-01 | Pin rars source and dependency lock, record licenses/provenance, and build a native library loaded in process by Pathweft. No WinRAR/rars executable dispatch for application operations. Missing/incompatible native support leaves RAR reading available and editing honestly unavailable. Verify actual loaded DLL identity and reproducible build inputs. |
| RAR-02 | Integrate RAR creation and eligible existing-archive rename/delete/copy/cut/paste through existing panes, shared actions and Ferry queue. Include filesystem-to-RAR, RAR-to-filesystem and archive-to-archive transfers, nested/Unicode/empty directories, conflicts and delete-all. Existing ZIP/7z/TAR behavior must remain verified. New archives use an explicitly recorded modern RAR format. |
| RAR-03 | Preflight source preservation through the pinned library before offering/publishing edits. Qualify supported solid and encrypted single-file archives; preserve their supported names, content, timestamps/attributes, comments and encryption settings. Refuse unsupported metadata, links, ambiguous names, codecs and multipart rewrites with a concrete reason. Do not claim every RAR variant writable; maintain an explicit capability table backed by fixtures. Passwords remain session-only and absent from logs. |
| RAR-04 | Reuse staged verification and atomic replacement: independently decode the staged output with 7-Zip and compare all expected names/content before publication; exercise UnRAR interoperability independently on representative writer outputs. Source/input changes, native failure, cancellation and failed verification preserve originals and retain cut sources. Own native buffers, callbacks and scratch through actual completion; verify no orphan process or locked input/output. |
| RAR-05 | Verify the complete integration through hidden real WPF pane/action/queue workflows, including preview and encrypted password handling, plus focused data-preservation and interoperability contracts. Retain actionable evidence, clean expendable scratch, reconcile RAR-01..05 and commit/push/read back. Final package/source/license/install and downloadable delivery remain S8; no intermediate product release. |
| RAR-06 | Upstream review of 2026-11-23 (rars 0.13.0: reader end-of-member and end-of-archive handling, split-volume boundaries, RAR 2.9-4 writing and RAR 5 decoding fixes, plus a breaking Rust API change): adopt rars 0.13.0 (`f7098c7b9a1e844555daad1d376fd1f043adba2c`) only after qualifying archive read, write, recovery and the packaged DLL; the runtime becomes 0.13.0-pathweft.1, native ABI 2 unchanged, with Pathweft's behavior unchanged (the bridge keeps its operations, JSON and timestamps; RAR 1.5-4 timestamps are copied through rars' own time copy). Acceptance: the DLL is built from the locked sources through the Rust gate and its provenance manifest regenerated; the RAR contracts pass (creation, rename/add/delete, 7-Zip decode, failed publication, delete-all, solid and encrypted rar4/rar5/rar7 rewrites, unsupported refusals, native cancellation, transfers, DLL identity) and new contracts refuse truncated and header-damaged archives without changing their bytes; ARCHIVE-12's RAR writer settings are created and read back in the RAR contracts (Maximum, solid, 3% recovery record found by the native reader, password with encrypted names, 1 MB volumes within their size, decoded with the password; the S4 UI trial is not run because it uses the owner's clipboard); official UnRAR extracts the edited fixtures and that volume set; a missing or incompatible DLL leaves browsing available and editing honestly unavailable; the package ships the qualified DLL and corresponding Rust sources vendored from the new lock (the build refuses vendored sources that differ from the lock). If a criterion fails, the 0.12.3 pin stays. |

### REA-driven transfer improvements

After S4U closure, the user requested the next stage on 2026-10-29, authorizing
S5 investigation, evidence-backed adoption and integrated transfer implementation.
No later stage is activated and final product packaging/publication remains S8.

The user clarified S5 on 2026-10-29: reconstruct the observed TeraCopy workflow
inside Pathweft, without the additional staged overwrites or source locks held
across copying/verification. Copies write directly to their selected destination
using normal native sharing. Cancellation removes the current incomplete or
unverified copied output and retains the source; completed outputs remain, and
the previous contents of an overwritten destination are not restored. Extra
protections may be considered only if a later demonstrated need warrants them;
they are not required tracked deferrals. Source preservation, correct conflict
decisions, verification before copied-move source removal, truthful outcomes and
the metadata/filesystem criteria below still apply.

The user then requested continued comparison and implementation: **"keep
comparing our pipeline against TeraCopy, and implementing the findings, until
there are no more lessons to be learned."** This reopens S5 after its initial
verified closure. Maintain the complete comparison/findings inventory, implement
useful supported findings, and continue investigation when evidence exposes
another actionable difference. Do not treat one faster sample or completion of
the first two optimizations as exhaustion of the objective. Preserve the existing
behavioral contract and record unsupported inferences and rejected experiments.

| ID | Requirement and acceptance |
| --- | --- |
| TRANSFER-01 | Use the installed `reverse-engineer-anything` (REA) skill on an exactly identified TeraCopy artifact before selecting transfer changes. Record version, origin, signature/hash and relevant configuration. Trace scheduling, copy/verification, conflicts, pause/cancel, failure/recovery and progress with retained Evidence IDs. Separate static findings, runtime observations, inferences and unknowns. Neither marketing nor upstream changelogs satisfies this criterion. |
| TRANSFER-02 | Derive a bounded adoption table: TeraCopy behavior, evidence, current gap, implementation decision and acceptance check. Reconstruct useful behavior in Pathweft-owned code without a TeraCopy runtime dependency. Resolve design-critical unknowns before dependent implementation; decompiled pseudocode is not original buildable source. Full TeraCopy feature parity is not implied. |
| TRANSFER-03 | Integrate one queue with coherent conflict decisions, truthful progress/outcomes, pause/resume and cancellation. Failed/skipped/unverified/incomplete members must not be presented as wholly successful. Verify copy, same-volume move, cross-volume move, merge and overwrite through real callers. |
| TRANSFER-04 | Preserve source data on failed/cancelled operations and failed verification; remove moved sources only after required copy/verification succeeds. Use direct destination writes with normal source sharing. Cancellation cleans up the current incomplete/unverified copied output; completed outputs remain and overwritten old destination contents are not restored (unless "Keep the old file until the new one is complete" is on: TRANSFER-20, TRANSFERS.md). Define and verify links/reparse points, timestamps, attributes, alternate streams and filesystem limitations. Report unsupported preservation. Use disposable fixtures for denied access, destination-full/disappearing and changing-source cases. |
| TRANSFER-05 | Compare many-small-file and large-file workloads across the identified TeraCopy version, inherited baseline and changed implementation under equivalent conditions. Record files/bytes, storage/filesystems, caching/verification, wall time, CPU and memory. Choose concurrency/buffering/scheduling from evidence; no invented speedup promise or unmeasured aggregation mechanism. Adopted performance changes need measured benefit without correctness regression. |
| TRANSFER-06 | State and verify the recovery guarantee precisely. Live pause/resume, device interruption and process-restart recovery differ. Select the required behavior from REA findings in the adoption table; never call an in-memory queue durably resumable. Since S248 the queue is written down and offered after a restart: TRANSFER-21 to 24 in TRANSFERS.md. Keep user data outside fixtures untouched. |
| TRANSFER-07 | Continue comparing the complete transfer pipeline with the qualified TeraCopy reference and implement evidence-backed lessons. Maintain findings for enumeration/metadata/streams, copy/hash/verification, scheduling/buffers, conflicts/progress/control and failure/recovery. Cover representative small, large and mixed workloads and applicable volume paths. Separate I/O profiles from timing; compare relevant before/after and donor samples under matched conditions, repeat measurements to assess variability, and reverify affected integrated behavior. Every discovered candidate must be implemented and verified, experimentally rejected with evidence, or remain explicitly unresolved; do not declare exhaustion while actionable findings or uninvestigated pipeline differences remain. No new donor runtime dependency, optional protective workflow or later-stage implementation is implied. |

TeraCopy evidence drives transfer design. Read inherited source only for actual
integration points/gaps and preservation of valid behavior; repeated upstream
review is not a substitute for REA.

Implementation decision under the user's existing instruction to match TeraCopy
without optional protective workflows: qualified NTFS fixtures show that the
donor copies compressed and sparse contents into ordinary destination files.
Compression policy and sparse allocation are filesystem limitations to report
under TRANSFER-04, not reasons to reject an otherwise correct copy. Keep source
data, verification, cancellation and basic attributes/timestamps unchanged;
report compression-state differences and lack of a sparse-allocation guarantee.
Encrypted files still require encryption preservation or explicit failure;
encrypted directory policy remains unsupported. This decision replaces the
derived adoption document's earlier blanket storage-attribute failure rule.

Before REA use, read the installed skill, gate/reconstruction references and
`E:/Tools/REA/STORAGE.md`. Use the installed Coordinator workflow and version-pinned
launcher, retaining original sessions through completion. Preserve existing
legacy bindings and unrelated projects. For new storage, retain findings and
validation evidence on D:, use E: for disposable generation except native/build
I/O on D:, and G: for long-term archives. Existing E: bindings are migration
constraints, not permission to reconfigure the runtime. Authenticate exported
Evidence, close owned analysis and verify worker exit before cleaning scratch.

### Archive parity (S4P)

Owner direction 2026-11-16 on issue #9 ("Please reach full parity with native behavior"), with the earlier
1.1.71 corrections. Items inside an archive behave like items on disk; ARCHIVE-01..05 still apply.

| ID | Requirement and acceptance |
| --- | --- |
| ARCHIVE-06 | The item and background menus inside an archive offer the disk menus' commands, grouped the same way: Open, Open in new tab/other pane, Open with, Run with PowerShell/as administrator, Edit (several), Compare, Notepad++ (on owned working copies), Quick View, Cut/Copy/Paste/Paste into folder, Rename, Rename all (one staged edit, so names can swap), Delete, Copy/Move to other pane, Copy to, Move to, Group into new folder, Add to Drop bin, Copy path/name, Compress to ZIP/RAR (beside the outermost real archive), Checksum SHA-256 from the entry, New folder/New file, View/Sort/Select/Refresh, Archive tools, Show the archive and Properties. Commands Explorer doesn't offer inside archives (shortcut, Windows menu, Pin, Undo, Delete permanently) are absent. A read-only archive disables write commands with the reason as tooltip. Verify the menu inventory and representative actions. |
| ARCHIVE-07 | Extraction, Ctrl+C into other apps (delay-rendered CF_HDROP) and drag-out run as Transfers jobs: one extraction pass per archive, temporary file beside the target, size check and read-back verification when verification is on, stored CRC-32 checks for edits, Keep both keeps the existing file as "name.old.ext", conflicts name source and target. No separate Extract commands where native integration exists. Verify copy-out, clipboard and drag-out contents. |
| ARCHIVE-08 | An archive inside an archive browses like a folder through an owned working copy; edits to it are written back into the outer archive in the same job, and working copies are released at exit. |
| ARCHIVE-09 | Passwords are asked on demand: before opening, copying or editing encrypted entries, and on opening an archive whose names are encrypted (or whose encrypted entry holds the archive being opened). Cancelling leaves the archive closed. Verify on the encrypted-names fixture. |
| ARCHIVE-10 | Properties (Alt+Enter) inside an archive show name, type, location, size, method, CRC-32, encryption, modified/created, attributes and comment; folders and several items show counts and totals; every selection shows the archive's format, packed and unpacked size, ratio and whether it is solid. |
| ARCHIVE-11 | Owner direction 2026-11-17: the Archive group offers Compress to 7z beside ZIP and RAR, on disk and inside archives, through the same native backend, verified staging and Transfers job as ZIP. Verify a real 7z creation and its content. |
| ARCHIVE-12 | Owner direction 2026-11-17 (after 1.1.73): Archive -> Compress..., on disk and inside archives, opens a native settings dialog before anything is written, as 7-Zip's Add to archive does: the archive's path (Browse...), format (ZIP, 7z, RAR, TAR), compression level (Store..Ultra), method per format (7z LZMA2/LZMA/PPMd/BZip2; ZIP Deflate/Deflate64/BZip2/LZMA/PPMd), dictionary and word size, solid block size (7z; solid or not for RAR), CPU threads, split to volumes (presets or a custom K/M/G size), a password entered twice or shown (AES-256; ZIP may choose ZipCrypto and, as in 7-Zip, takes only printable ASCII passwords, refused in the dialog; 7z and RAR may encrypt file names), a RAR recovery record, and Delete files after compression. Options that don't apply to the chosen format are disabled. The archive goes through the same verified staging and Transfers job as Compress to ZIP: it is read back with the password, every file's decrypted content must match its input, encrypted entries and hidden names are checked, and only then is it published, all volumes or none (7z/ZIP/TAR volumes are name.ext.001..., byte pieces of the verified archive; RAR volumes are name.partN.rar; no volume exceeds the size asked for, recovery record and headers included). RAR dictionary and threads are chosen by the native RAR writer (runtime rars 0.12.3-pathweft.2, ABI 2). Delete after sends the inputs to the Recycle Bin, undoable with Ctrl+Z, only after verified publication, and is unavailable inside archives. The last settings are remembered, never the password or Delete after. Verify through the real menu: each format with its settings read back (7z method, dictionary and solid block; ZIP AES; RAR volumes with recovery), encrypted names unreadable without the password, 1 MB volumes joining into the verified archive, Delete after with Undo, a password mismatch refused, remembered settings without the password, creation from inside an archive, and the dialog at both scales in every theme. |
| TRANSFER-19 | Attributes never fail a copy: when the destination can't keep Read-only, Hidden, System or Archive (Google Drive dropped Archive), the file is copied and the job ends with an orange note naming what wasn't kept. |
| BIN-01 | Recycle Bin: Restore and Delete permanently are enabled only with a selection; Empty Recycle Bin takes everything. |
| SPACE-10 | The space analyzer waits at most 5 seconds for Everything's folder sizes, then measures on disk, so a slow index never leaves it pending. |
| SPACE-11 | Owner report 2026-11-17: clicking the analysis tab's own tab reset it to the folder listing, other tabs could not be visited without losing the analysis, and Delete (key or menu) on a tree row seemed to do nothing. As in Explorer, clicking the tab on screen changes nothing. Switching to another tab (or opening, closing or moving other tabs) keeps the analysis with its tab: its measurement continues in the background, folder sizing waits for it, and returning shows the same rows, expansion, selection and scroll without measuring again. Closing the tab ends it. Changes made while the tab is in the background are picked up by F5. Deleting a row through Pathweft (Delete, Shift+Delete, the menu) removes it and its size, files and folders from every folder above it at once, selects the row that moved into its place, then re-measures that branch quietly. Verify with the real tab buttons and context-menu Delete on an owned fixture. |
| ARCHIVE-13 | Owner direction 2026-11-18 (with S20): "the new Compress... has no icon" and "remove Nanazip from the extended context menu since all its features should already be supported by Compress...". Every command in the Archive group, on disk and inside archives, carries an icon in Pathweft's own command style. Before NanaZip leaves Pathweft's menu, the Archive group covers what NanaZip's menu offers for a selection: on an archive file on disk, Open archive (browses into it), Extract files... (choose the destination folder), Extract here, Extract to "<name>\" and Test archive; on any selection, Compress and email (ZIP or 7z, then the default MAPI mail client's new message with the archive attached, as NanaZip does) and a Checksum submenu with CRC-32, CRC-64, MD5, SHA-1, SHA-256, SHA-384, SHA-512, SHA3-256, XXH64 and XXH3-64, plus all of them at once (a value copied to the clipboard is still compared). Extraction runs as a Transfers job with the archive's password, conflict choices, verification and cancellation of copying archive entries out; Test archive reads every entry and reports what fails its stored check. Pathweft's own menus (More actions) then leave out NanaZip's packaged command; Windows' own menu (Ctrl+right-click) and Explorer are unchanged. NanaZip's long tail of hashers (GOST, Whirlpool, EDON-R and others) is not part of Pathweft. Verify through the real menu on owned fixtures: each extract choice with a password-protected archive, Test archive on a good and a corrupted archive, every checksum against NanaZipC on the same file, Compress and email up to the MAPI call (no message is sent), and NanaZip absent from Pathweft's menu while installed. |
| ARCHIVE-14 | Owner direction 2026-11-18: Compress... "is too long". The dialog uses two columns as 7-Zip's Add to archive does: the archive path across the top, the format, level, method, dictionary, word, solid block, threads and volumes on the left, encryption and options on the right, and Cancel/Compress at the bottom, with no scrolling at 100% and 150% in every theme. Behaviour, remembered settings and refusals are those of ARCHIVE-12. |
| ARCHIVE-16 | Ctrl+C in an archive unpacks nothing (owner, 2026-12-23): files are unpacked at the paste, never for a program that only watches the clipboard. |

