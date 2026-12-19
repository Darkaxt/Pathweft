# Pathweft feature origins

Where each user-facing Pathweft feature comes from. Snapshot: commit bf4f71c (1.1.247), plus SAB-33 in 1.1.248 (the Start menu's item and power menus with pictures and in its colours: Original). Compiled from three read-only surveys of the specification, Help, acknowledgements and file headers; it is a map, not a legal record. The acknowledgements themselves are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Definitions

- **Fully ported:** the counterpart's whole feature logic was translated, with source evidence (a file header, source comment, vendor manifest or notice).
- **Partially ported:** some of it was translated; the row lists the exclusions.
- **Fully based on:** the counterpart's whole feature, its behaviour and interface, is modelled; the code is Pathweft's own.
- **Partially based on:** only some of its behaviour or interface is modelled (the row says which); the code is Pathweft's own.
- **Unknown extent (ported):** a port is evidenced, but how much was ported is not measured. Such a row never says "Fully".

Every row below uses these terms.

## How to read it

| Classification | Meaning |
| --- | --- |
| Original | Pathweft's own design and code. |
| Fully / Partially based on X | Behaviour or interface modelled on X (including behaviour reconstructed from X's shipped binary); the code is Pathweft's. |
| Fully / Partially ported from X; Unknown extent ported from X | X's source was read and translated or adapted (see Definitions). Claimed only where a file header, a source comment, a vendor manifest or the notices say so; never from similar names. |
| Inherited from File Labs | Came with the source import of File Labs (a8d5a5c, selected fixes to 9bfbbce) and has been extended since. |
| Runtime dependency | A bundled library or tool does the work (7-Zip, mpv, F3D, LibreHardwareMonitor and others). |

Two things are kept apart from origin:

- **Windows or Explorer convention:** a feature that behaves as Windows does (slow-click rename, the Recycle Bin, Task Manager's pages). That says what it does, not where its code came from.
- **Command coverage:** offering the same commands as another program (Archive covers what NanaZip's menu offers; Tools → What's using this? covers File Locksmith) says nothing about code origin either.

"Uncertain" marks rows whose evidence is thin: comments only, or the absence of a source comment.

## Files, shell, Start menu, transfers, archives, tools and cloud

| Feature | Pathweft UI | Classification | Counterpart | Evidence | Gaps / exclusions | Uncertain? |
|---|---|---|---|---|---|---|
| Folder navigation, tabs, one/two panes, selection, keyboard, clipboard, drag/drop (core shell of the app) | Main window panes and tabs | Inherited from File Labs (heavily extended since) | File Labs | README:5-6,129; SPEC CORE-02 ("Inherited source is not proof of runtime correctness"); SPEC:2642 fork pin | Many later additions (TABS-08/09, CORE-23 tab recovery) are Original | Yes: the file-level split between inherited and new code was not measured |
| Explorer interaction conventions (slow-click rename, Ctrl+drag duplicate "name - Copy", drop rules Ctrl/Shift, edge auto-scroll, Back/Forward history menu, Shift+Delete default, selection after delete) | Panes | Original code; reproduces an Explorer convention | Windows Explorer | PaneView.xaml.cs:479,963,3250,3482,3557; PaneSpace.cs:306; MainWindow.xaml.cs:1243,1564; Ferry.cs:435; Help:78,96,99 | none | No |
| Row look (File Labs tokens and row metrics) | Panes | Inherited from File Labs (design tokens kept) | File Labs | SPEC:2749 "retain File Labs tokens and row metrics" | | No |
| Recency colouring of dates and File version column | Details view columns | Partially based on OneCommander (behaviour) | OneCommander | PaneView.xaml.cs:248, 1672 ("OneCommander-style") | | Yes: comments only |
| Select by pattern (`*.*` = all), Num + / − / * | Select menu | Partially based on Total Commander (behaviour); Num + / Num − / Num * present in the File Labs import (a8d5a5c) | Total Commander | PaneView.xaml.cs:2408; Help:130-132 | | No |
| Columns catalog, content column, folder date = latest change inside, copy details, listing export | Column header menu | Original | none | SPEC COLS-05..07 (owner requests) | | No |
| Per-folder sort/view profiles, address dropdown suggestions, saved searches, custom context actions, folder compare | Address bar, sidebar, Settings | Original (scope from a Linux file-manager comparison, no named donor) | none | SPEC S21 BROWSE-01..06, SPEC:3296-3300 | | Yes: the comparison products are not named in the spec excerpt read |
| Embedded terminal | Pane → terminal panel | Original integration; runtime dependency | Windows Terminal WPF control + ConPTY | PaneTerminal.cs:1-3 (BROWSE-08); Terminal/DONOR.md | EasyWindowsTerminalControl looked at, not adopted | No |
| SFTP / WebDAV browsing | Panes, sftp:// webdav:// | Original (WebDAV client own code); runtime dependency SSH.NET | SSH.NET | PaneRemote.cs:1-4 (BROWSE-09); Remote/THIRD-PARTY-NOTICE.txt | No Undo, no watching/sizing/indexing remotely | No |
| Workspaces (named tab sets of both panes, replace or add) | Sidebar → Workspaces | Original code; partially based on Directory Opus (from its assessment) | Directory Opus | Help:49; OPUS-01; SPEC:3431-3432; Notes/Workspaces.cs |  | No |
| Link panes (paired roots, linked navigation) | Right-click a folder's background → Tools → Link panes | Original code; partially based on Directory Opus (from its assessment) | Directory Opus | Help:50; OPUS-02; SPEC:3431-3432 |  | No |
| Expandable folders | Right-click empty space → View → Expandable folders | Original code; partially based on Directory Opus (from its assessment) | Directory Opus | Help:200; OPUS-03; SPEC:3431-3432; absent from the File Labs import |  | No |
| Flat view (all files below a folder, Location column) | Right-click empty space → View → Flat view | Original code; partially based on Directory Opus (from its assessment) | Directory Opus | Help:201; OPUS-03; SPEC:3431-3432; absent from the File Labs import |  | No |
| Collections (named cross-folder lists) | Right-click → Add to collection; Drop bin → Save as collection; sidebar Collections | Original code; partially based on Directory Opus (from its assessment) | Directory Opus | Help:51; OPUS-04; SPEC:3431-3432; Notes/Collections.cs | Distinct from saved searches | No |
| Operation history (500 operations, 90 days, real outcome, Undo from the list) | History button → Operation history… | Original code; partially based on Directory Opus (from its assessment) | Directory Opus | Help:44-45; OPUS-05; SPEC:3431-3432; Notes/OperationHistory.cs |  | No |
| Path aliases (@name in the address bar) | Right-click a folder's background → Tools → Add alias / Path aliases… | Original code; partially based on Directory Opus (from its assessment) | Directory Opus | Help:52; OPUS-07; SPEC:3431-3432; Notes/Aliases.cs |  | No |
| Undo (Ctrl+Z, folder menu Undo …) | Ctrl+Z; folder right-click → Undo | Inherited from File Labs (Undo present in the import), extended originally (per-folder Undo history) | File Labs; Windows Explorer convention (Ctrl+Z) | Help:104; UNDO-01; Undo in a8d5a5c ContextMenus.cs/FileOps.cs |  | Yes: split not measured |
| Ctrl+G in an Open or Save dialog (dialog goes to Pathweft's folder) | Ctrl+G in an Open/Save dialog | Inherited from File Labs (present in the import, Agent.cs) | File Labs | Help:220; MainWindow.xaml.cs:1062; Ctrl+G in a8d5a5c Agent.cs/MainWindow.xaml.cs | Only while Pathweft is the default file manager | Yes: later changes not traced |
| Portable copy (settings in Data beside it) | Portable zip | Inherited from File Labs (portable mode present in the import), extended originally (package contents, updates open the release page) | File Labs | Help:88; SEARCH-08; Portable in a8d5a5c App.xaml.cs |  | Yes: split not measured |
| Administrator view (elevated reads, previews and editor through the administrator session; network shares read with your own access) | Administrator view; preview; editor | Original | none | Help:151-152; ACCESS-08..10; ElevatedReads.cs | Mapped network drives never elevated (ACCESS-09) | No |
| Run as administrator | Right-click → Tools → Run as administrator | Inherited from File Labs (runas present in the import); Windows convention | File Labs; Windows Explorer | Help:178; runas in a8d5a5c FileOps.cs |  | No |
| Item commands kept from File Labs: Create shortcut, Mount disk images, Group into new folder, Copy to / Move to recent folders, Copy as path (Ctrl+Shift+C), Show in File Explorer, Edit with Notepad++, Compare panes (Shift+F2), terminal here (Ctrl+`), Pin to Quick access (Ctrl+D) | Right-click menus and keys | Inherited from File Labs (each present in the import), extended since | File Labs; Windows Explorer conventions (shortcut, mount, Copy as path) | Help:85,105,118,159,164,177,179,183,184; MENU-11 (Send with…); each string found in a8d5a5c ContextMenus.cs/FileOps.cs | Transfer → Send with… is Original (MENU-11) | Yes: later changes not traced per command |
| Ctrl+right-click: the full Windows menu | Ctrl+right-click; Settings → Files → Context menu | Original; Windows convention | Windows Explorer | Help:180; MENU-07 |  | No |
| Keyboard shortcuts (tabs, panes, moving around, files, views) | Help topics Panes and tabs, Moving around, Files, View | Inherited from File Labs (most keys listed in its Help), extended originally | File Labs; Windows Explorer conventions | Help:56-71, 75-90, 94-109, 188-199; same keys in a8d5a5c HelpWindow.xaml.cs | Newer keys (Ctrl+B, Ctrl+G route, Alt+P) are Original or listed in their own rows | Yes: per-key split not measured |
| Close to the notification area | Settings → Close to the notification area | Inherited from File Labs (present in its Help) | File Labs | Help:221; a8d5a5c HelpWindow.xaml.cs |  | Yes |
| Folder routes, Show in folder, fallback to Explorer when a folder doesn't open | Settings → Windows integration | Original (part of the shell integration rework) | Windows Explorer (fallback) | Help:208,217,218; SHELL-01 |  | No |
| Drop bin | Drop bin panel, Ctrl+B | Original | none | DropBin.cs:1-5 | | No |
| Find duplicates | Tools → Find duplicates | Original | none | DuplicatesWindow.xaml.cs:1-2 | | No |
| Recycle Bin window (read from disk) | Recycle Bin | Original; reproduces Explorer's Recycle Bin | Windows Recycle Bin | RecycleBinWindow.xaml.cs:1 | | No |
| Right-click menu: organized groups plus other programs' shell verbs and handlers | Item/folder/empty-space/drive menus | Original code; reproduces Explorer (loads registered extensions) | Windows Explorer shell menu | ContextMenus.cs:158,358; SPEC MENU-06, SPEC:3061 (replaces File Labs promotions); Help:181 | | No |
| Sync badges (cloud overlay icons) | File icons | Original; reproduces Explorer | Explorer icon overlays | Thumbnails.cs:88; Help:197 | | No |
| Shell integration (default folder handler, Win+E routing) | Settings | Original rework, partially based on Directory Opus's Explorer replacement (investigated) | Directory Opus; replaced File Labs' timed Explorer-window takeover | SPEC SHELL-01 | | Yes: whether the DOpus investigation shaped code is not stated |
| Jump list | Taskbar jump list | Original | Windows jump lists | docs/S11-JUMP-LIST.md, FolderJumpList.cs | | Yes: doc not read in full |
| Pathweft Start menu (opens instead of StartAllBack's; pins, cascades, power menu, new-program marking, settings seeded from StartAllBack) | Win key / Start orb; Settings → Start menu | Fully based on StartAllBack (behaviour/UI); new-program rule read from StartAllBack's code (REA) | StartAllBack | StartMenu/*.cs SAB-02..27; StartMenuItems.cs:497 "read from its code (S114, #23)"; StartMenuSettings.cs:6-12 | Coexists with StartAllBack; Win key mode option; no StartAllBack code shipped | Yes: "read from its code" is reverse-engineered behaviour, not a source port |
| Start menu search | Start menu search box | Original; uses Pathweft index service | none | SPEC SAB-03 | | No |
| Transfer engine (queue, direct copy, verification, conflicts, pause/cancel, move verify) | Transfers window | Partially based on TeraCopy (behaviour reconstructed via REA of the 4.0.5 binary), Pathweft code | TeraCopy 4.0.5 | SPEC TRANSFER-01..07; docs/S5-TRANSFER-ADOPTION.md ("internal algorithm was not recovered", no TeraCopy dependency); Ferry.cs:1-4 | Hash-during-copy and CopyFileEx are Pathweft's own choices; queue originally File Labs' ("Ferry") | Partly: how much of Ferry is inherited is not measured |
| Transfer progress card and differences-first conflict review | Transfers window | Original (owner-designed) | none | SPEC TRANSFER-14..17 | | No |
| Copies to limited destinations (ADS, attributes dropped with note) | Transfers | Original; matches Explorer's tolerance | Explorer | SPEC TRANSFER-18,19 | | No |
| Archive browsing/editing as folders, extraction, test | Panes inside archives | Original code; runtime dependency 7-Zip 26.05 via SharpSevenZip (patched); RAR write via rars | 7-Zip, SharpSevenZip, rars | docs/ARCHIVES.md:1-16; NOTICES rows | Package signatures not preserved; some formats read-only | No |
| Compress… dialog | Archive → Compress… | Partially based on 7-Zip's Add to archive (behaviour/UI) | 7-Zip | CompressDialog.xaml.cs:1-3; SPEC ARCHIVE-12 | | No |
| Archive group commands, checksums (CRC/SHA menu), Send by mail | Right-click → Archive | Command coverage equivalent to NanaZip (replaces its menu); output format matches 7-Zip; code Original | NanaZip, 7-Zip | ArchiveTools.cs:8,32,61,300; Checksums.cs:1-3; SPEC ARCHIVE-13 | Coverage parity is not code origin | No |
| Archive Properties | Alt+Enter in archive | Original | none | SPEC ARCHIVE-10 | | No |
| PowerRename engine in multi-rename | F2 with several selected | Partially ported from PowerToys PowerRename (engine); dialog partially based on Total Commander multi-rename | PowerToys 2d817b0a; Total Commander | Tools/PowerRename.cs:8-13; MultiRenameDialog.xaml.cs:1-3; TOOLS-01 | Not ported (PowerRename.cs:13): EXIF/XMP metadata tokens (they stay literal), the boost regex engine, MAX_PATH truncation. Dialog is "Total Commander's in small" | No |
| What's using this? (who holds a file or anything under a folder) | Right-click → Tools → What's using this?; failed transfer/delete details | Partially ported from PowerToys File Locksmith: its process/handle scan (NtdllExtensions, find_processes_recursive, pid_to_full_path, IsProcessElevated) | PowerToys 2d817b0a | Tools/FileLocksmith.cs:7-12; ContextMenus.cs:231,269; Help:170; TOOLS-02 | Read-only: ending processes and closing handles not taken; File Locksmith's own window not ported (Pathweft's UI) | No |
| Image Resizer | Right-click on images | Partially ported from PowerToys Image Resizer | PowerToys 2d817b0a | Tools/ImageResizer.cs:10-13; TOOLS-03 | AI super-resolution, PowerToys settings dropped | No |
| Text Extractor (OCR text in pictures) | Image preview → text button | Partially ported from PowerToys Text Extractor (PowerOCR engine); Windows OCR runtime | PowerToys 2d817b0a | Tools/TextExtractor.cs:14-15; TOOLS-04; Help:173 | Engine only, UI Pathweft's; screen-region capture not ported; installed Windows languages only | No |
| Registry Preview | .reg preview | Partially ported from PowerToys Registry Preview (parser) | PowerToys 2d817b0a | Tools/RegistryFile.cs:7; TOOLS-05 | Parser only, UI is Pathweft's | No |
| Paste as file | Right-click → Paste as file | Partially based on PowerToys Advanced Paste (deterministic subset) | PowerToys | Tools/PasteAsFile.cs:11; TOOLS-06 | No AI paste | Yes: says "the deterministic part of", no port wording |
| New+ templates | New menu | Unknown extent ported from PowerToys New+ ("C# reimplementation following") | PowerToys 2d817b0a | Tools/NewPlus.cs:7; TOOLS-07 | Own template folder | No |
| Tresorit Drive integration (Tresorit's shell commands, tresor delete wording, deleted-files wording, account storage label) | Panes on Tresorit Drive | Original; reproduces Tresorit's own Explorer behaviour | Tresorit app | SPEC TRES-05..08; research/S12-TRESORIT.md | No service/S3/core integration, no cloud mutation | No |
| Google Drive streaming mounts (real capacity, attribute tolerance) | Drives, transfers | Original | Google Drive for desktop | SPEC CORE-13 (SPEC:2388), TRANSFER-19; CloudVolumes.cs | | Yes: CloudVolumes.cs not read in detail |
| OneDrive | none found | Not found as a dedicated feature (only generic sync badges/shell verbs) | OneDrive | no OneDrive hits in CloudVolumes.cs / Help | | Yes |

## Search, index, previews, editors, settings and delivery

| Feature | Pathweft UI | Classification | Counterpart | Evidence | Gaps / exclusions | Uncertain? |
|---|---|---|---|---|---|---|
| Pathweft index service (file-name index) | Settings → Services → Index; pane search | Original (Rust service); behaviour partially based on Everything (MFT read + USN journal) | Everything (voidtools) | docs/index-service/SPEC.md:4-14; SEARCH-06, SEARCH-09; THIRD-PARTY-NOTICES row "Pathweft index service" GPL-3.0 Pathweft source | Everything engine retired at 1.1.79 (SPEC 2645); non-NTFS drives/shares only via folder roots | No |
| Address-or-search field, Aa/Ab/..\/.* switches | Path row (Ctrl+F/Ctrl+L) | Partially ported from EverythingToolbar (search clients/controls); switches based on EverythingToolbar's four inline toggles | EverythingToolbar a4379f1 | SPEC 2643, 2704-2707, SEARCH-01; NOTICES row EverythingToolbar | File Labs' recursive 10k-cap search replaced (SPEC 2652) | Yes: how much ET code survived the Everything→own-index switch not checked |
| Index contents / content: search | Bottom bar → Index contents; `content:` | Original (Search/ContentIndexer.cs, ContentExtractors.cs) | — | Help "Index contents", "content:"; docs/index-service/CONTENT-INDEX.md | No OCR for image-only files (ContentIndexer.cs:135) | No |
| Mapped network drives / folder roots | Settings → Services → Index | Original | — | Help "Mapped network drives"; Search/NetworkDrives.cs | — | No |
| Folder sizes, folder date, Content column | File list columns | Original (index-fed; SizeCache.cs) | Everything-first sizing earlier (SPEC 1780) | Help "Folder sizes", "A folder's date", "Content column" | — | No |
| Analyze space | Button beside Terminal | Partially ported from Diskweft (traversal/accounting) | Diskweft 82ac41c | SpaceScan.cs:14; SPACE-04; NOTICES Diskweft row | — | No |
| Space / Quick View preview host | Space, side pane (Alt+P), floating window | Partially ported from QuickLook (IViewer contract, session lifecycle) | QuickLook 2ec219a | Preview/IViewer.cs:1 "Ported from QuickLook.Common"; PreviewSession.cs:1; PREVIEW-01 | No QuickLook plugin marketplace/tray/hook (SPEC 2820, PREVIEW-01). Windows convention: Space-to-preview | No |
| Text/code, Markdown viewers | Preview | Partially ported from QuickLook (TextViewer sniff, MarkdownViewer ext. selection); Markdig runtime | QuickLook; Markdig | BuiltinViewer.cs:1,33; MarkdownContent.cs:1 | — | No |
| CSV, certificate, package, design thumbnail, minidump, ELF viewers | Preview | Partially ported from QuickLook (CsvViewer, CertViewer, AppViewer, ThumbnailViewer, DumpViewer, ELFViewer) | QuickLook | file headers of CsvViewer.cs, CertificateViewer.cs, PackageInspection.cs, DesignThumbnailViewer.cs, DumpInspection.cs, ExecutableInspection.cs; PREVIEW-23..32 | Per-format matrix PREVIEW-21 | No |
| Database, mail, binary, CHM, CLSID, prefetch, registry (.reg), shortcut viewers | Preview | Partially based on QuickLook categories (PREVIEW-21..35); runtime deps LiteDB, MimeKit etc. | QuickLook | SPEC 2815-2838; no "adapted from" comment in DatabaseViewer/MailViewer/BinaryViewer/CompiledHelpViewer/RegistryViewer/ShortcutInspection seen | Active content blocked (PREVIEW-25, 34) | Yes: not every file header checked |
| MediaInfo report | Preview | Partially based on QuickLook MediaInfoViewer; runtime dependency MediaInfo DLL | QuickLook; MediaInfoLib | PREVIEW-29; NOTICES "Native MediaInfo" | — | Yes |
| Pictures / video / audio playback (Loop, seek) | Preview | Original UI; runtime dependency mpv/FFmpeg/libplacebo | mpv (Darkaxt/vlc build) | Preview/Mpv*.cs; NOTICES MPV row; PREVIEW-40 | — | No |
| PDF pages | Preview | Original viewer on Windows' own PDF renderer (Windows.Data.Pdf, the default); optional runtime dependency PdfCraft core | Windows.Data.Pdf; PdfCraft | Preview/BuiltinViewer.cs:11,178; Preview/PreviewModules.cs "PDF (Craft)" (optional, Windows PDF stays the default); PdfCraft also reads PDF text for the content index (Search/ContentIndexer.cs:129) | — | No |
| Layered images (PhotoCraft documents, PSD, PSB) | Preview | Original viewer; runtime dependency PhotoCraft core (source-built), read-only layer composition | PhotoCraft | Preview/PreviewModules.cs "Layered images"; NOTICES "Embedded document cores" | No editor launch | No |
| Vector artwork (VectorCraft artboards, SVG, PDF-compatible AI) | Preview | Original viewer; runtime dependency VectorCraft core (source-built) | VectorCraft | Preview/PreviewModules.cs "Vector artwork"; NOTICES "Embedded document cores" | No editor launch; linked files not loaded | No |
| Interface designs (FigCraft pages and frames, best-effort Figma) | Preview | Original viewer; runtime dependency FigCraft core (source-built) | FigCraft | Preview/PreviewModules.cs "Interface designs"; NOTICES "Embedded document cores" | Separate from the design thumbnail viewer, whose embedded previews keep priority | No |
| Office documents | Preview | Runtime dependency WordCraft/GridCraft/DeckCraft cores, LibreOffice fallback | Craft cores; LibreOffice 26.2.7 | OfficeViewer.cs; NOTICES Office rows; PREVIEW-22, -39 | — | No |
| eBooks (EPUB, FB2, MOBI, AZW3) | Preview | MOBI/AZW3 partially ported from calibre; EPUB/FB2 original | calibre 8f8119e | Preview/Ebook/MobiReader.cs:1; EBOOK-01; NOTICES calibre row | — | Partial: EPUB/FB2 origin by absence of comment |
| 3D models (glb etc.) | Preview (opt-in module) | Runtime dependency F3D (source-derived C API use) | F3D 4.0.0 | PREVIEW-05, -07; F3dNative.cs | — | No |
| Blender .blend preview | Preview | Runtime dependency blend-viewer crates (bundled converter) | alexngai/blend-viewer 300017a | PREVIEW-46; NOTICES row | No Blender needed | No |
| Archive tree preview | Preview | Original UI; runtime dependency 7-Zip/SharpSevenZip | 7-Zip | PREVIEW-06, -10 | — | No |
| Executable details | Preview | Original (resource metadata) | — | PREVIEW-09 | — | Yes |
| Mark images | Preview Mark button / M | Original code; partially based on Directory Opus (feature from the Directory Opus assessment) | Directory Opus | OPUS-08; SPEC:3431-3432 | — | No |
| Picture-in-picture / floating preview, slow-preview timer | Preview card | Original | — | PREVIEW-37, -43, -47; Help "A preview that takes long" | — | No |
| Preview modules on/off | Settings → Files → Preview modules | Original | — | PREVIEW-03 | — | No |
| Built-in code editor (F4), Compare in editor, Markdown preview | F4; right-click → Compare in editor | Original host; runtime dependency Monaco + Marked (WebView2) | Monaco, Marked | Editor/; EditorWindow.cs; NOTICES Monaco/Marked rows | WebView2-based | No |
| Tags and notes (tags, rating, comment) | Right-click → Tags and notes… | Original | — | Notes/FileNotes.cs, NotesDialog.cs; Help entry | — | No |
| Edit metadata (batch) | Right-click → Tools → Edit metadata… | Original code, partially based on Directory Opus (feature from its assessment); Windows property handler does the writing (Windows convention) | Directory Opus | Notes/EmbeddedMetadata.cs:29; OPUS-09, OPUS-09a; SPEC:3431-3432 | Only qualified formats | No |
| Appearance (backdrop, opacity, background picture, accent, row height, text size, animations) | Settings (Ctrl+,) | Partially inherited from File Labs (tokens, row metrics), extended originally | File Labs | SPEC 2749 "retain File Labs tokens and row metrics"; Appearance.cs | — | Yes: exact split inherited vs added not traced |
| Settings window, Reset to defaults, tooltip delay | Settings | Inherited from File Labs (window) + original cards | File Labs | README.md:6,129; Help entries | — | Yes |
| Accessibility (accessible names, keyboard) | Throughout | Original requirement set (e.g. UPDATE-02, SPACE-01) | — | SPEC | — | Yes: no dedicated a11y spec found |
| Settings → Services (one service at a time: Index, Network, Hardware, Control D; chips, tiles, tables) | Settings → Services | Original (owner design; the pill is the Network view's) | none | Help:226; SERVICES-01..05 | Distinct from Maintenance → Services (Windows services list) | No |
| Help (F1) | Sidebar Help | Original | — | HelpWindow.xaml.cs | — | No |
| Setup / installer, portable zip | Installer | Original identity (CORE-01 separates from File Labs); installs .NET runtime if missing | File Labs (identity replaced) | CORE-01; installer/; NOTICES .NET row | — | Partial |
| Update checks (hourly, accent dot) | Sidebar update button | Original (replaced File Labs updater identity) | — | UPDATE-02..05; Updater.cs, UpdateChecks.cs | — | No |
| Light updates | Update window | Original | — | LIGHT-01..04 (SPEC 3475-3488) | Only from a listed base version | No |
| What's new | Sidebar button | Original | — | WhatsNewWindow.cs; whatsnew.txt | — | No |
| MCP tools (agents) | Pathweft.exe --performance-mcp via Coordinator gate | Partially ported from SysOptimizer (performance/history/MCP policies); file/maintenance tools original | SysOptimizer 6ddd104 | NOTICES SysOptimizer row; MCP-01..03; docs/PERFORMANCE-MCP.md | Write tools need review window (McpReview.cs) | Partial |

## Performance, hardware, network, maintenance and packages

Nothing in this part came with File Labs: the a8d5a5c tree has no performance, maintenance, network, thermal or package files.

| Feature | Pathweft UI | Classification | Counterpart | Evidence | Gaps / exclusions | Uncertain? |
|---|---|---|---|---|---|---|
| CPU / RAM / GPU / disk pages, real units, top apps | Performance → CPU, Memory, GPU, Drive I/O, Folder I/O | Original (Windows convention: Task Manager's Performance tab); runtime dependency LibreHardwareMonitorLib, TraceEvent ETW | Task Manager | README "System analysis"; THIRD-PARTY-NOTICES row "Performance ETW support"; native/pathweft-hardware/THIRD-PARTY-LICENSES.txt | n/a | no |
| History graphs, spikes ("what caused a spike"), heavy-app policy, history queries | Performance → each page's history; MCP | Partially ported from SysOptimizer 6ddd104 | SysOptimizer | PerformanceHistory.cs:8 "adapted from SysOptimizer"; vendor/SysOptimizer manifest "Selected History chart code: absolute-time round-duration columns, peak buckets… pin/range/pan/zoom and overview" | only selected policies/chart code | no |
| CPU spike log, process sampler, stability events | Performance → Thermals → Temperatures / Stability events | Partially ported from taskbar-thermals | taskbar-thermals | THIRD-PARTY-LICENSES.txt "Portions adapted from taskbar-thermals (SensorReader.cs, ProcessSampler.cs, SpikeLogger.cs)"; "Adapted from taskbar-thermals StabilityMonitor/Metrics"; THERM-04 keeps its spikes.csv columns | taskbar-thermals replaced completely (THERMALS.md:3) | no |
| Record app activity (programs run, CPU, memory, disk, masked command line, 7 days) | Settings → Startup → Record app activity; MCP | Original (elevated logon recorder, own activity store) | none | Help:36; ACTIVITY-01..08; ActivityRecorder.cs, ActivityQuery.cs | Off until turned on | no |
| Boot times and event readers | Performance → boots | Partially ported from SysOptimizer | SysOptimizer | PerformanceBoot.cs:1 | n/a | no |
| Drive health warnings | This PC / Performance → drives | Partially ported from SysOptimizer (projection, cadence, warning policy); reads through Windows' own storage APIs (no DiskInfoToolkit, which only the hardware service's sensor library uses) | SysOptimizer | DriveHealth.cs:10-13 | n/a | no |
| Taskbar temperature readout | Settings → Thermals (helper strip above the taskbar) | Fully based on taskbar-thermals (replacement), code Pathweft's apart from the adapted sampler parts above | taskbar-thermals | THERM-05, THERM-13 (parity checklist issue 60) | off by default | low |
| Thermals widget and Thermals page tabs | Performance strip → Thermals → Temperatures, Components, Stability events, Cooling | Original (layout follows Pathweft's Network tabs) | n/a | THERM-10, THERM-19, THERM-27 | n/a | no |
| Components heat map (generic PC schema) | Thermals → Components | Original (owner design) | n/a | THERM-23 | n/a | no |
| Sensors (CPU/GPU/board, fans) | Thermals, hardware service | Runtime dependency LibreHardwareMonitorLib 0.9.6 (+ RAMSPDToolkit, DiskInfoToolkit, HidSharp) | LibreHardwareMonitor | THIRD-PARTY-LICENSES.txt | n/a | no |
| Laptop fan speed readers (Uniwill, ASUS, Lenovo WMI) | Thermals → Components / fans | Fully ported from THRM's internal/laptopfan package at the pinned THRM version 655646e (the readers only) | THRM | native/pathweft-hardware/LaptopFanReader.cs:1-5 "ported from THRM internal/laptopfan" | read only | no |
| Cooler control (Flydigi cooler HID protocol, curves, EMA, spike filters, learning, gears, schedules, safety, sleep hand-off) | Thermals → Cooling | Partially ported from THRM (TIANLI0/THRM) at the pinned version f402304: the protocol and control logic listed in the Feature cell | THRM | THERMALS.md:117-119, THERM-14..18, THERM-28..30 ("ported from THRM … internal/device/rgb.go, query.go"); many "as THRM does" comments in Cooler/*.cs, CoolingView.cs | RTSS overlay dropped (THERMALS.md:12); Pathweft leaves cooler alone while THRM runs; off by default; later THRM changes are tracked separately in the GitHub issue "THRM parity: learning follows the cooler's thermal inertia (THRM 695dfb5)" | no |
| Lights / RGB and device info | Thermals → Cooling | Unknown extent ported from THRM at f402304 | THRM | THERM-30 | later THRM changes are tracked separately in the GitHub issue "THRM parity: learning follows the cooler's thermal inertia (THRM 695dfb5)" | yes: extent not measured |
| Import THRM settings | Settings → Thermals → Cooler | Original (interop reading THRM config.json) | THRM | THERM-18, THERM-20 | read only | no |
| Laptop fans follow the cooler (Lenovo fan table) | Thermals → Cooling → setting | Original logic; buffer layout "as Lenovo Legion Toolkit sends it" | Lenovo Legion Toolkit (format reference only) | native/pathweft-hardware/Cooler/LaptopFans.cs:1-5, :298; THERM-24/25; CoolingView.cs:903 warns LLT writes the same table | no power-mode switching; no general LLT feature parity found in scope | yes: no "ported from LLT" acknowledgement, so "based on" for the table format only |
| Traffic Monitor (per-app traffic over time, pins, hovers, events, world map) | Network → Traffic Monitor | Fully based on GlassWire (UI/behaviour), code Pathweft's; native service pathweft-netd; data DB-IP, Natural Earth, famfamfam flags | GlassWire | README "GlassWire's features, rebuilt in Pathweft's own look"; NETWORK-MONITOR.md NET-14..36; comments "as GlassWire's…"; vendor/NetworkData/SOURCES.md | GlassWire's Log Analysis dropped, Hardware Resources covered by Performance (NET-35) | no |
| Network widgets as tab selectors | Network view bottom | Partially based on GlassWire, owner design | GlassWire | NET-35 | n/a | no |
| Protect (per-app In/Out firewall pills, rules report) | Network → Protect | Partially based on GlassWire (Firewall tab look); rule logic original over Windows Firewall (Windows convention) | GlassWire | README; "as GlassWire's icon pill", NetworkProtect.cs comments | n/a | no |
| Network Scanner | Network → Network Scanner | Partially based on GlassWire (its Network Scanner tab is named in the GlassWire audit that NET2 answers); code original; OUI data IEEE | GlassWire | NETWORK-MONITOR.md:4-9, :39, :133, :163 (issue "Network Scanner"); NetworkScanner.cs has no source comment | n/a | yes: GlassWire is named as the tab to have, but no code or spec line says the scanner's behaviour follows GlassWire's |
| Control D DNS decisions, policy, rule pills | Network → Control D (off by default) | Original client over the Control D API; parity work against a separate DNS-filter companion | Control D dashboard / companion app | SPECIFICATION.md CTRLD-*, :69; ControlD*.cs | n/a | yes: counterpart name not explicit in the evidence read |
| Startup inventory, clean-up, restore | Maintenance → Startup | Partially ported from SysOptimizer (catalogue/Run enumeration); Windows convention (Task Manager Startup) | SysOptimizer, Autoruns-style | Maintenance.cs:48 | unknown third-party entries "Not assessed" | no |
| Services list and recommendations | Maintenance → Services | Partially ported from SysOptimizer ServiceManager; recommendations based on WinUtil description/source separation | SysOptimizer, WinUtil | Maintenance.cs:48; MAINTENANCE-DONOR-REVIEW.md | no Server defaults | no |
| Windows tweaks (typed, journaled, Restore) | Maintenance → Windows tweaks | Partially ported from SysOptimizer TweakService; definitions adapted from Win11Debloat, Sophia, SophiApp, WinUtil, Bloatynosy, RemoveWindowsAI, UnattendedWinstall, HardenWindowsSecurity | those donors | MaintenanceTweaks.cs:7; MaintenanceS47Tweaks.cs; vendor/*/source-manifest.json "adaptation"; THIRD-PARTY-NOTICES.md:11 | no donor scripts run, no presets or default resets | no |
| Security check | Maintenance → Security check | Runtime data: HardeningKitty finding list shipped unchanged, evaluated by Pathweft code; rationale original | HardeningKitty | vendor/HardeningKitty manifest; MaintenanceSecurity.cs; SecurityRationale.tsv | HailMary/apply modes not used | no |
| Cleanup (Scoop old versions, manager caches) | Maintenance → Cleanup | Partially based on Scoop conventions (vendor manifest); review original | Scoop | vendor/Scoop manifest; ScoopCleanup.cs, ManagerCleanup.cs | ambiguous installs preserved | low |
| App uninstalls, leftovers scan | Maintenance → Windows apps | Partially ported from BulkCrapUninstaller (sources, quiet switches, ordering, leftover scoring) | BCUninstaller | vendor/BulkCrapUninstaller manifest; MaintenanceApps.cs, MaintenanceLeftovers.cs | n/a | no |
| Package manager (WinGet, Scoop, Chocolatey, npm, pip, Cargo, .NET Tool, PowerShell) | Maintenance → Windows apps | Partially ported from UniGetUI (command construction, parsing, exit codes) | UniGetUI | "Adapted from UniGetUI (MIT…)" headers (9 files); vendor/UniGetUI manifest | own admin session instead of per-package UAC; fork recognition original | no |
| Windows Update (search, hide, modes, policies, offline scan, history, error table) | Maintenance → Windows Update | Partially ported from WuMgr 9817508 (agent logic, error table generated from UpdateErrors.cs); UI Pathweft's | WuMgr | vendor/WuMgr/NOTICES.txt | n/a | no |
| Performance MCP (read tools + reviewed change requests) | `--performance-mcp` | Partially ported from SysOptimizer tool vocabulary; review window original | SysOptimizer | vendor/SysOptimizer manifest; README Agents | n/a | no |

## Explicit source ports, in short

- **PowerToys** (2d817b0a): PowerRename's engine (without metadata tokens, boost or MAX_PATH truncation), File Locksmith's scan, Image Resizer (in part), Text Extractor's OCR engine, Registry Preview's parser. New+ is a reimplementation following it (extent unknown); Paste as file follows Advanced Paste's deterministic part.
- **QuickLook** (2ec219a): the preview host contract and session lifecycle, and the text, Markdown, CSV, certificate, package, design thumbnail, minidump and ELF viewers.
- **calibre** (8f8119e): MOBI and AZW3 reading.
- **Diskweft** (82ac41c): Analyze space's traversal and accounting.
- **EverythingToolbar** (a4379f1): parts of the search field and its four switches (how much survived the move to Pathweft's own index is not measured).
- **THRM** (pinned at f402304): cooler control, lights and device information, and the laptop fan readers, as of that version; later THRM changes are tracked separately in the GitHub issue "THRM parity: learning follows the cooler's thermal inertia (THRM 695dfb5)".
- **SysOptimizer** (6ddd104): history charts and policies, boot readers, drive health policy, startup and services enumeration, the tweak service and the MCP vocabulary.
- **taskbar-thermals:** the sensor reader, process sampler, spike log and stability monitor.
- **UniGetUI:** package-manager command construction, parsing and exit codes.
- **BulkCrapUninstaller:** uninstall sources, quiet switches, ordering and leftover scoring.
- **WuMgr** (9817508): Windows Update agent logic and its error table.
- **Tweak donors:** Win11Debloat, Sophia, SophiApp, WinUtil, Bloatynosy, RemoveWindowsAI, UnattendedWinstall and HardenWindowsSecurity (tweak definitions). HardeningKitty's finding list ships unchanged as data.

Behaviour only, no code: GlassWire (Traffic Monitor and Protect; the Network Scanner only as the GlassWire tab Pathweft set out to match, NETWORK-MONITOR.md:4-9; whether its behaviour follows GlassWire's is uncertain), TeraCopy (transfers), StartAllBack (the Start menu, including rules read from its binary), Everything (the index's approach), Total Commander, OneCommander and Directory Opus (single features). Lenovo Legion Toolkit is a reference for the fan-table layout only.

## Open questions

- How much of the core browsing code and of the transfer queue (Ferry) is still File Labs' has not been measured.
- OneDrive has no dedicated handling beyond the generic sync badges and shell commands.
- The Network Scanner and Control D rows have no explicit counterpart comment; the Network Scanner's GlassWire origin is uncertain.
- Several preview rows (database, mail, binary, CHM, registry, shortcut, MediaInfo, executable details) rest on the absence of a source comment.
- The split between File Labs' appearance and settings code and Pathweft's additions is not traced.
- Help topics were walked one by one for this revision; File Labs inheritance for the added rows rests on the command or key being present in the a8d5a5c import, not on a code diff.
- The surveys read file headers and targeted searches, not every file: the coverage checklists are the 192 Help topics and the specification's requirement families.
