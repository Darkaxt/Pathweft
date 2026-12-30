# Browsing, Identity, Visibility and Productivity Requirements

Part of [`SPECIFICATION.md`](SPECIFICATION.md). Core browsing, file visibility, productivity, and file workflow requirements.

### Lenovo laptop controls and the component shapes (S230)

GitHub issue 62 (its first two stages, LN1 and LN2) and the owner's schematic sheet. Owner (2026-12-21): "go ahead with the next deliverable". Spec 1.220 adds LN-01..LN-11 in [LENOVO.md](LENOVO.md), their authority (power modes, Custom presets, mode by power source, device switches, keyboard backlight, display actions, the Laptop tab, quick controls tiles, MCP, safety), and THERM-57 (component shapes) in [THERMALS.md](THERMALS.md). They ship in S230 with DL-10, DL-11, DL-15 and CORE-48. LN-12, automation, Lenovo updates and the parity list are stage S232.

| ID | Requirement |
| --- | --- |
| CORE-48 | The list stays in the order its header says (owner, 2026-12-22, with a folder sorted by Size whose folders were in name order: "The sorting is not consistent, it says that it is sorting by Size but you can tell it is not"). Folder sizes, their latest change, Content counts, versions, hashes and properties arrive after the rows are listed, and files change while they are listed; when the column sorted by is one of those, the list is put in order again, at most once a second, keeping the selection, the keyboard and the scroll position, and never while a mouse button is pressed or a name is being typed. Rows of equal value are in name order. Folders stay before files. Acceptance (sizes scenario): four folders whose size order is not their name order show in size order once read; a folder that grows moves to its place and stays selected; with 70 rows of mostly equal sizes the others keep their places; Name order is untouched. |
| CORE-49 | A window that does not answer is recorded (owner, 2026-12-23, with Windows' message "Pathweft is not responding"; Windows keeps no detail of such a hang). When the window's thread gives no sign for 2 s, hangs.log in the settings folder gets the time, the last steps in Pathweft's own words, what the thread was running and the memory, and once it answers again how long it took. No path, file name or address; the last 60 lines; time asleep does not count. Acceptance (scenario): a blocked window thread leaves both lines, an idle one none. |
| CORE-50 | A drive that answers slowly does not hold the window (owner, 2026-12-23: "while exploring Google Drive"). Questions about a browsed path run on a worker; the window waits 150 ms at most for each and takes a later answer when it comes. Opening a file says "Opening…". The same holds for renaming, Rename all, new files and folders, Group, Compress, Undo, the editor (opening, saving, its watch and its session), aliases, workspaces and the operation history. On Google Drive other programs' menu commands load on their own thread. Acceptance: other-pcs scenario with delayed answers. |
| CORE-51 | Google Drive marks no file as online-only: everything on it counts as online and is read only when asked for (hash columns, text search, duplicates by content, folder comparison). |
| CORE-54 | Opening a folder never holds the whole window, however many archives it has and however slowly its drive answers (owner, 2026-12-24: "opening a folder shouldn't freeze the whole app"). A list asks nothing about its rows on the window's thread; columns that need the disk fill in later. Where the window itself must ask about many paths, one slow answer is waited for and the drive is not asked again for a second. On cloud drives and shares no archive is opened for its read-only mark. |

### Identity, browsing and interface

| ID | Requirement and acceptance |
| --- | --- |
| CORE-01 | Give Pathweft independent executable/product, settings, IPC/single-instance, agent/startup, shell, installer and updater identities. Verify side-by-side isolation from File Labs: no forwarding into, migrating, overwriting or uninstalling it. Establish isolation before ordinary-user-state runtime trials. |
| CORE-02 | Preserve usable folder navigation, tabs, one/two panes, selection, keyboard actions, clipboard and drag/drop. Verify representative real folders and cross-pane operations, including a large listing. Inherited source is not proof of runtime correctness. |
| CORE-03 | One settings interface owns integrations and module controls; normal views remain uncluttered. Settings starts with actionable preferences, not a search implementation/qualification report. Keep search instructions, version/paging/coverage details and verification terminology in Help or developer documentation; preserve concise actionable availability/unsupported-operation messages. Before accepting UI changes, establish concrete layout/display-scale expectations and inspect current rendered screenshots at representative sizes. |
| CORE-04 | S8 provides an alternate Native appearance with neutral surfaces, restrained selection/focus and Windows accent support. Appearance settings select the existing or Native theme and system/custom accent; persist the choice and apply it consistently to panes, settings, taskbar search and product dialogs. Follow Windows light/dark and high-contrast preferences where supported; retain readable text and keyboard focus. Inspect actual rendered single/split layouts and settings at 100%/150% scale and representative window widths, including live theme/accent changes and restart persistence. Keep the existing theme available. |
| CORE-05 | Before S8 compilation, review upstream source/dependency drift against the imported revisions, record concrete adoption/non-adoption decisions and integrate applicable fixes. Preserve fork identity, implemented Everything/native archive/preview/transfer behavior, source provenance and notices. Adopted behavior receives focused regression checks and the final integrated release verification; do not blindly replace fork implementations or upgrade dependencies without a relevant benefit. |
| CORE-06 | Automatic file opening (double-click/Enter) with the internal editor enabled must use the Windows association when the editor cannot read the file, without an editor error or empty window. Check actual readability before creating the editor, reuse decoded content once accepted, and preserve an already-open document's unsaved content. Apply the same decision to archive working copies while preserving their ownership. Disabling the editor uses Windows associations; explicit F4/Edit continues to request editing. Verify unsupported extensions and rejected HTML content/size through the actual double-click route, supported text/HTML, disabled-editor behavior, archive routing and absence of host focus. |
| CORE-07 | Replace the app-wide pink tile/dark-folder icon with a transparent Windows-yellow/gold folder, retaining the two-pane list motif with three left lines, two right lines and the central divider. Use contrasting brown marks, remove the bottom-right line, and fill the icon canvas enough to match Explorer's apparent folder size (about 92% width). Include native Windows icon sizes from 16 through 256 pixels. Apply through the shared WPF resource, executable/window/tray/shortcut identity and installer/uninstaller; verify alpha/color, small-size legibility and final packaged resources. |
| CORE-08 | Replace the sidebar's hard top/bottom scrolling cutoffs with a soft opacity fade over the final18 logical pixels of the content viewport, only on edges with content beyond them. Fade the viewport content, keeping the scrollbar, app title and footer controls sharp and interactive. Respect resize, scroll, section/extent and 100%/150% text-scale changes; show no fade when all content fits or in Windows high contrast. Use transparency over the existing background rather than a hardcoded color. Inspect actual top/middle/bottom WPF renders and verify scrollbar/input ownership without host desktop input. |
| CORE-09 | S8 This PC drive capacity/free/usage and network details plus truthful external connection speeds, as specified in current scope. Verify actual inventory, live refresh/navigation, unknown media/speed, native USB evidence and dark/light responsive layout. |
| CORE-10 | S8 dynamic detail columns described in current scope; verify data-driven visibility, asynchronous metadata/results, width/sort preservation and contextual navigation. |
| CORE-11 | S8 measured free-space percentages, shared capacity warning colors and provider-based cloud drive identity, as specified in current scope. Verify actual mounts and unavailable capacity. |
| CORE-22 | S17 approved yellow-folder/dark-compass application icon. Transparent multiresolution assets must remain legible at small sizes, retain polished larger detail, appear in embedded WPF/native/package surfaces, and preserve the existing Windows application/shortcut/Jump List identity. |
| CORE-24 | Next-release taskbar icon sizing: enlarge visible folder/compass artwork approximately10-15% relative to1.1.25 while preserving design, transparency, canvas bounds and Windows identity. Verify actual packaged taskbar appearance and small-size legibility at representative display scales. |
| CORE-25 | Next-release changelog artwork: use ImageGen to create twelve distinct, visually consistent Pathweft banners for January through December. Preserve the 960:170 banner presentation and release-month selection, bundle the complete annual set, avoid year rollover gaps, inspect each asset and verify all twelve month selections in the actual packaged changelog. S18 owns this next-release companion; no standalone artwork-only release is requested. |
| CORE-26 | Remove the duplicated address-bar drive-capacity strip; retain sidebar/lower-card capacity and real errors/loading. Read-only archives use the user-selected ImageGen diagonal corner ribbon with centered READ-ONLY text, faint fill/lines/text and the user's accepted0.55 overall opacity. Reach the outer pane's right/bottom borders through unused footer space; keep footer/actions readable and clickable. Editable archives stay unlabelled. Verify theme/scale/navigation and real edge alignment. S18 owns this same-release refinement. |
| CORE-27 | Actual foreground folder/address resolution/search work owns a subtle loading background inside the address field. Preserve its current surface as the active region, black remaining track in dark mode and suitable light/high-contrast appearance; use an indeterminate band when there is no meaningful total. Never fake percentages, reset drafts/caret/focus or flash this state for background sizing/metadata refreshes. Complete/error/cancel/superseding operations retire their own indication and animation. Qualify pending real work, actual completion/input preservation, theme/scaling/reduced-motion and delivered behavior in S18. |
| CRAFT-01 | Refresh the three delivered Office libraries to the reviewed WordCraft0.15.2, GridCraft0.16.1 and DeckCraft0.15.1 source pins. Preserve current declared-format support, actual pagination/sheet/slide navigation, import notes, original/MOTW preservation, single-attempt LibreOffice crash/error recovery and owned cancellation/exit. Compare old/new real rendering and qualify the complete workflow before adoption. |
| CRAFT-02 | Add source-built PhotoCraft0.20.2 read-only rendering for native .pcraft and PSD/PSB, retaining composition/layers where its importer supports them. Qualify actual inputs, not only extension registration; retain existing image preview behavior. No editor/CLI/service dependency. |
| CRAFT-03 | Add source-built VectorCraft0.21.1 read-only document/artboard rendering for its native format and qualified SVG/PDF-compatible AI inputs. Qualify real importers and report unsupported legacy AI/EPS explicitly rather than inferring support. Preserve existing working image/PDF paths. |
| CRAFT-04 | Add source-built FigCraft0.15.1 read-only native document/frame rendering. Qualify actual .figcraft input and assess .fig independently; preserve the current embedded-thumbnail route when native Figma parsing is unavailable. |
| CRAFT-05 | Qualify PdfCraft0.18.2's selected parser/text/render libraries against the existing Windows PDF viewer. Retain the existing rendering path unless an actual fidelity/resource comparison supports replacement; provide independently qualified native PDF text extraction through the owned core boundary. Scanned pages are image-only without OCR. |
| CRAFT-06 | Expose reusable read-only text extraction through the selected source-built cores and app-owned workers without breaking existing rendering calls. Return bounded batches of strings with stable native source locations (paragraph/table path, sheet/cell, slide/text object, PDF page and applicable native text layers/objects), continuation/completion and explicit unsupported/image-only/import-warning states. Do not equate successful rendering with text completeness. Qualify Unicode/order/locations, empty/protected/malformed input, cancellation, bounded replies and actual native exit; no index database, scheduler, full-text retention or OCR in this stage. |
| CRAFT-07 | Pin selected donor/font/dependency sources and actual build graphs/notices, inspect used-path advisories and Windows/runtime compatibility, and package only required libraries/runtime assets. Preserve source/preview leases, current storage settings and Windows identity; qualify sidebar/PiP/Windowed/archive and repeated selection/resource reclamation. Deliver one final normal release with complete corresponding sources, independent downloaded-package and applicable installed acceptance. |

On 2026-10-31, the user also requested EverythingToolbar's four inline search
toggles: Match case, Match whole word, Match path and Regex. They belong at the
right end of the single address/search field, with accessible names, tooltips,
visible selected states and actual Everything behavior. Match whole word is
disabled while Regex is enabled, matching the pinned donor. Options stay local
to each pane/search session and cross widget-to-pane handoff with its query;
they must not leak across the shared native client or bypass folder scope.

After verified v1.1.1 installation, the user reported the Settings action
"Restore previous folder handlers" clipped by the shared tab style's width cap.
CORE-03 requires its complete action label to fit or wrap at the minimum440-DIP
Settings width and at 100%/150% text scales. Preserve the width cap for actual
tabs and the existing restore action; do not invoke live recovery during visual
verification. This bounded correction remains S8 and receives a normal v1.1.2
patch through the existing release/install channel; v1.1.1 stays immutable.

On 2026-10-31, after v1.1.0 delivery, the user reported the Original theme's
active header/glow, excessive Settings prose, and the Native window's missing
green outer activation border. This reopens S8 for the bounded CORE-03/04
correction. Native window frames must use the actual Windows accent for the
active outer border when Windows enables colored title bars/borders, revert on
deactivation, refresh on system changes, and retain neutral caption surfaces.
Keep the existing Original theme selectable. Verify native DWM call results and frames
without taking host focus and inspect Settings at 100%/150%; no Sandbox/S6 work.
The user's later color clarification uses the sidebar's near-black background
for the Native dark outer window area behind the panes and summary cards; retain
the gray file-pane surfaces, Light mode and Windows high-contrast behavior.
The user subsequently reported a brown intermediate square on close and requested
black or immediate disappearance. After the header correction, qualify the
closing path and remove any Native client-only fade that exposes a colored DWM
surface. Preserve ordinary Windows closing behavior, settings and active work.

### File visibility and read-only cues (S4U)

On 2026-10-29 the user approved grayscale icons with a small lock and requested
Ctrl+H plus Linux-style dot names. This authorizes S4U before S5.

| ID | Requirement and acceptance |
| --- | --- |
| FILEUI-01 | Preserve icon shapes, filename brightness, selection and cloud/cut cues. Desaturate only icons/thumbnails and add a contrasting lower-right lock for confirmed read-only files or archive contents, in Details/List/icon views and physical unsupported containers/virtual entries. Give specific tooltip and accessible state. Directory ReadOnly customization bits do not prove access denial; do not infer ACL/admin rights or write user files to probe permission. Verify writable/read-only files, capability refusals, member states and refresh. |
| FILEUI-02 | Ctrl+H and the Hidden button share one persisted setting across both panes and widget. Handle file-list/filter/path contexts while preserving text, location/query and usable selection. Preserve inline rename and separate editor shortcuts; ignore auto-repeat/additional modifiers. Verify routed input/actions, both directions and separate-process persistence in an isolated profile. |
| FILEUI-03 | Hidden means Windows Hidden attribute or a basename starting '.', excluding navigation '.'/'..'. Apply the global setting to browsing/caches, breadcrumbs/path suggestions, recursive filesystem/Everything search and archives. Hide descendants of hidden directories from recursive search; direct navigation into a known hidden folder remains usable. Never alter filesystem attributes to implement visibility. Verify dot and Windows-hidden files/directories/descendants, ordinary dotted names, cache revisits, live attributes, paging/counts and real index behavior. |
| FILEUI-04 | While hidden files are concealed, a folder or archive listing's footer adds "· N hidden" for the entries FILEUI-03 left out of that listing (Windows Hidden, including protected system files, or dot-prefixed), counted by the same read with no extra enumeration and kept with the cached listing. Omit it when nothing is concealed or hidden files are shown; selection, filter, search and This PC footers are unchanged. The Hidden button stays a global setting and is never disabled by folder content. Verify the count against the folder on disk, a cached revisit and its absence when shown. |
| FILEUI-05 | The user's 2026-11-12 report: Copy path (menu and Ctrl+Shift+C, in panes and the search widget) puts each selected path in double quotes, one per line, as Explorer's Copy as path does, so a path with spaces pastes into a terminal as one argument. Pasting that text into the address field resolves it per SEARCH-01: surrounding whitespace and quotes are ignored, a folder opens and a file opens its folder with the file selected. Verify the quoted text and its round trip through the real address Enter route. |

Design contract: retain File Labs tokens and row metrics. Small 16-DIP icons
use an 8-DIP lock; tiles a 24-DIP lock. Keep icon opacity apart from existing
cut/inactive styling. Inspect actual hidden WPF Details/List/icon output at
100%/150% text scale. Approved generated concept supplies direction; production
uses existing native icons. Final packaged delivery remains S8; no stage release.
The expanded sidebar and new duplicate-finder scans use this same visibility
rule, retaining the tools' other exclusion rules. Indexed results are filtered
one requested page at a time; native match counts include filtered candidates,
and the footer distinguishes visible rows from candidates checked. Inaccessible
Windows attributes remain explicitly unknown; no writable/permission claim is
made from them. Dot names remain detectable even on an unavailable indexed path.

### Browsing productivity and smart destinations (S21)

ACTIVE since 2026-11-19 (owner: "You may start with S21"); after S20, before S19. The user registered the Linux
comparison's suggested features and the agreed browser-style address dropdown
as one future stage. This extends existing browsing rather than replacing its
working commands or importing a whole donor application. Scope registration
does not activate implementation or authorize changes to source/user/remote data.

| ID | Requirement and acceptance |
| --- | --- |
| BROWSE-01 | Extend the existing address field and suggestion popup with recent folders, pinned folders, already-open tabs, saved searches and filesystem path completions. Match folder names and full paths without requiring an absolute prefix, highlight matches and identify each result type with its icon/action and location. Rank strong matches first and then recency, deduplicate equivalent destinations without losing a distinct switch-to-tab action, and show recent destinations when the focused field is empty. Reuse existing history/pins/tab state; cached suggestions must not trigger recursive disk scans or cloud hydration on every keystroke. Preserve explicit filesystem completion as a supplement when a path is being entered; qualify matching/ranking against representative Unicode/UNC/archive inputs. |
| BROWSE-02 | Preserve keyboard/mouse behavior for the unified dropdown: Up/Down selects, Tab completes an applicable path, Enter activates the selected destination/tab/query and Escape dismisses suggestions without discarding the draft. A history-row remove control removes only that history entry, never source files, pins or open tabs; integrate clear-history/privacy behavior consistently. Background listing/sizing/search completions and popup interaction must not overwrite typed text, caret, selection or focus; obsolete work cannot replace current suggestions. Qualify actual editing, selection, navigation/tab activation, history removal, restart persistence, keyboard accessibility and light/dark/scaled layouts. |
| BROWSE-03 | Add named saved searches/smart destinations with persisted query, scope and relevant match options, reachable from the existing sidebar/address suggestions. Opening reruns the query against its qualified engine instead of storing a frozen result list. Support editing/renaming/removing the saved query without deleting files. Preserve Everything filename/path semantics and separately identify S19 content searches, selected-root coverage and unavailable/offline sources; content-query support depends on S19's verified capability. Qualify actual save -> restart -> reopen -> changed results and option/scope round trips. |
| BROWSE-04 | Add a user-configurable context-action editor backed by a documented configuration file, reusing Pathweft's configuration approach where appropriate. Actions specify name, icon, optional submenu, executable/arguments and applicability by file type and selection count, with explicit selected-path/current-folder placeholders. Qualify correct argument boundaries for spaces/Unicode/metacharacters, multiple selections, working directory, command errors and owned process lifecycle. Actions run only on explicit invocation; configuration is not automatic execution or a second folder-route registry owner. Integrate actions into the existing command/menu eligibility and presentation without a general-purpose plugin framework. |
| BROWSE-05 | Extend current folder-specific sorting/date grouping into complete per-folder view profiles: view mode, displayed columns/order/widths, grouping, folder-first/hidden visibility and preview preferences. Provide explicit current-folder, descendant and default application semantics, preserving unconfigured folders and user-selected global defaults. Resolve inheritance/reset behavior before implementation; do not let a saved profile silently change unrelated folders or unexpectedly persist temporary disk-analysis mode. Qualify navigation/restart, two-pane/tab independence, defaults/descendants, dynamic empty columns and exact restoration of existing modes. |
| BROWSE-06 | Extend the immediate-entry metadata comparison into recursive folder comparison with optional content comparison and a reviewed synchronization plan. Show proposed copy/replacement/deletion directions and conflicts before mutation, let users exclude/change operations, and distinguish metadata matches from verified content equality. Reuse existing transfer/conflict/Undo ownership and preserve newer destinations and source data under explicit choices; synchronization is manual and reviewed, not an unrequested background mirroring service. Qualify nested differences, equal-size changed content, conflicts, cancellation/partial failure, existing link traversal policy and actual applied outcomes on controlled fixtures. |
| BROWSE-07 | Add file/folder tags, ratings and comments with readable editing/display and filtering/search integration where qualified. Select and document metadata storage/identity behavior before implementation, including moves/renames, disconnected/cloud roots, unsupported filesystems and cross-machine portability. Do not claim universal provider synchronization or silently write alternate streams/sidecars into user content. Qualify actual persistence, mutation/restart, search and unavailable/stale cases under the selected explicit storage contract. |
| BROWSE-08 | Add an optional embedded terminal panel synchronized with the active local folder, including terminal directory changes navigating the browser when supported. Preserve the existing external-terminal shortcut and keep terminal sessions/processes owned across pane/tab switches, hide/close and application exit. Qualify actual terminal hosting, shell directory-change signals, quoting and feedback-loop prevention; display unsupported remote/archive contexts honestly. Do not substitute command injection or inferred prompt text for a qualified directory synchronization contract. |
| BROWSE-09 | Add direct saved SSH/SFTP and WebDAV connections within normal browsing, complementing existing UNC/mapped drives. Qualify protocol/library coverage, authentication/credential storage, SSH host identity/TLS validation, remote path/metadata semantics, listing/preview/transfers and cancellation/disconnection/recovery before advertising support. Preserve existing transfer/source-conflict handling and provider permission boundaries; do not pretend remote items have local paths or local Undo guarantees. Use controlled endpoints for mutation acceptance, never user servers as disposable fixtures. No FTP/NFS expansion is implied by the comparison examples. |
| BROWSE-10 | Add an explicitly invoked temporary live filter of entries in the current listing, distinct from recursive Everything search. Keep the unified address/search design; no permanently added second search bar. Make scope/state clear, retain hidden-file policy, and restore the unfiltered listing/selection appropriately when dismissed. Qualify typing/keyboard/cancellation, navigation, active background refresh and interaction with search/archive/analysis modes without silently changing recursive search semantics. |
| BROWSE-11 | Add contextual symbolic-link, hard-link and directory-junction creation with target inspection and honest type/eligibility, separate from existing .lnk shortcuts. Qualify actual Windows/filesystem/privilege/volume support, relative versus absolute targets, conflicts and broken links. Preserve existing non-following traversal/deletion policies; removing a link must not remove its target. Reuse current operation/Undo ownership where applicable and clearly report unsupported combinations instead of substituting copied contents or .lnk files. |
| BROWSE-12 | Verify every complete registered workflow through its real UI/state/filesystem/terminal/protocol boundaries, including coexistence with S19/S20, errors/cancellation, restart/privacy, source preservation and app-exit cleanup. Inspect any donor's actual code, dependency/license/runtime fit and retain exact adopted pins/notices; Linux feature parity does not imply importing KDE/GNOME runtime infrastructure. Establish measured resource budgets for suggestions, metadata, remote and terminal work; no unbounded corpus/connection polling or performance claims from feature lists. S21 owns one normal final release, corresponding source/notices, independent retrieval and applicable installed verification after implementation is separately authorized. No per-feature intermediate release. |

#### S21 design decisions (2026-11-19, owner start "You may start with S21")

- **BROWSE-01/02 sources.** One suggestion list fed by the open tabs of both panes
  (switch-to-tab action), every Quick access list (pinned), `RecentFolders`,
  saved searches and the existing filesystem completion. Matching is
  case-insensitive on the folder name and the full path, no absolute prefix
  needed; rank: name prefix, name substring, path substring, then kind order
  (tab, pinned, saved search, recent, completion) and recency. Equal paths
  collapse into one row, except that an open tab keeps its own switch row. An
  empty focused field lists recent destinations. Only completion touches the
  disk (one directory listing per typed parent, as today); every other source
  is in memory. A recent row has a remove button that removes only that history
  entry; Settings > Privacy gets Clear history. Results of an older keystroke
  never replace newer ones and never touch the draft, caret or focus.
- **BROWSE-03 storage.** `saved-searches.json` in Pathweft's data folder: name,
  query, scope folder (or This PC), match options. A Saved searches sidebar
  section and the address suggestions open one by rerunning it through the
  normal pane search. Rename, edit and remove change only that entry. Content
  queries arrive with S19; until then a saved search is a filename/path query.
- **BROWSE-04 actions.** `actions.json` in the data folder, documented in
  docs/CUSTOM-ACTIONS.md, edited in Settings > Actions. Fields: name, Fluent
  glyph, submenu, executable, arguments, working folder, file patterns,
  applies to files/folders, selection count (one, several, any). Placeholders:
  `%f` first selected path, `%F` every selected path, `%n`/`%N` names, `%d`
  current folder; each expands to one argument quoted by the Windows
  command-line rules. Actions appear in Pathweft's menu under Actions; they run
  only when clicked; a start failure is shown, the process is not owned past
  its start (as Open with).
- **BROWSE-05 profiles.** A folder profile holds view mode, shown columns with
  order and widths, sort, date grouping, folders first and hidden files. View >
  Folder view: Save for this folder, Save for this folder and its subfolders,
  Reset. The nearest saved ancestor that applies to subfolders, or the folder's
  own profile, wins; otherwise the user's current defaults apply. Existing
  per-folder sorts and date groups become profiles. Space analysis and search
  results are never saved into a profile; each pane and tab applies profiles on
  its own.
- **BROWSE-06 sync.** Compare with other pane gains Compare subfolders and
  Compare contents (xxHash3 through the hash cache). The result window lists
  each difference with a direction (copy left->right, right->left, delete,
  skip); conflicts (both changed or newer destination) default to skip. Apply
  runs through the normal transfer engine, deletions to the Recycle Bin, with
  Undo; nothing runs in the background.
- **BROWSE-07 storage.** A SQLite database in the data folder keyed by volume
  serial and NTFS/ReFS file ID (survives rename and move on the volume), with
  the path stored for display and for filesystems without stable IDs (FAT,
  network, cloud), where a rename loses the record. Nothing is written into
  files, alternate streams or sidecars. Tags, Rating and Comment are columns;
  the live filter (BROWSE-10) accepts `tag:`, `rating:` and `comment:`.
  Records whose file is gone are shown as stale in Settings and can be pruned.
- **BROWSE-08 terminal.** Windows Terminal's WPF control with ConPTY (donor
  inspected and pinned with notices before adoption), hosting the user's
  PowerShell 7 (falling back to Windows PowerShell) with shell integration:
  the prompt reports its folder with OSC 9;9 and prompt/command marks with OSC
  133. The browser follows a reported folder; the terminal follows the browser
  only while it sits at an empty prompt (Set-Location -LiteralPath). One
  session per pane, kept across tab switches and hide, ended on close or exit.
  Archive, search and remote folders show "not a local folder".
- **BROWSE-09 remote.** SFTP through SSH.NET (MIT); WebDAV through Pathweft's
  own PROPFIND/GET/PUT/MOVE/DELETE client on HttpClient. Saved connections in
  `connections.json`; passwords and key passphrases in Windows Credential
  Manager. SSH host keys: first connection shows the fingerprint and asks;
  a changed key is refused. TLS uses Windows validation with no bypass.
  Remote folders browse in a pane under `sftp://` and `webdav(s)://` addresses;
  preview and open download to a task temp copy; copy and move in both
  directions go through the transfer window with cancellation. No Undo and no
  local-path claims for remote items. Mutation tests use local rclone
  endpoints serving a disposable folder, never user servers.
- **BROWSE-10 filter.** Ctrl+Shift+F (and View > Filter) shows a filter chip in
  the address field: typing narrows the current listing by name (and the
  BROWSE-07 fields); Escape or leaving the folder restores the full listing
  and keeps the selection that is still visible. Hidden-file policy and
  background refresh keep applying; recursive search is unchanged.
- **BROWSE-11 links.** New > Link... creates a symbolic link (file or folder),
  hard link (file, same volume) or junction (folder, local volume) with an
  absolute or relative target; unavailable kinds are disabled with the reason
  (Developer Mode or administrator for symbolic links). Properties shows a
  link's kind and target, broken links are marked, and deleting a link never
  touches its target.
- **BROWSE-13 variable suggestions** (spec 1.60, S70; owner 2026-11-24: "what I
  miss is any autocomplete suggestions" after typing `%Lo`). Address text that
  starts with `%` and has no closing `%` or backslash lists, as Explorer does,
  the environment variables whose name starts with the typed text and whose
  value is an existing local folder, as `%NAME%` rows showing the folder. Enter
  or a click opens the folder; Tab writes `%NAME%\` so folder completion
  continues below it. Network values are not probed.
- **BROWSE-14 back and forward history** (spec 1.84, S92; owner 2026-11-30: "Can we add right click context menu to the back and forward explorer buttons to show the history of previous and next file paths?"). Right-clicking Back lists the tab's earlier folders, nearest first; right-clicking Forward lists its later folders, nearest first, as Explorer's Back and Forward do. Each row shows the folder's icon and name, with the folder it is in muted at the right and the full path as its tooltip. A click goes to that folder in one step: the folders passed over move to the other button's list, exactly as that many single clicks would. A middle click opens it in a new tab behind the current one. With no earlier (or later) folder nothing opens. Acceptance: debug build; source inspection of the step arithmetic against single Back and Forward; existing scenario passes; owner check after install.
- **BROWSE-15 Back and Forward enabled only with somewhere to go** (spec 1.89, S95; owner 2026-12-01: "I can confirm that the context menu works over the back button, but the forward button shouldn't be enabled when there is nothing to forward to"). Back is enabled only while the tab has an earlier folder and Forward only while it has a later one, as in Explorer; disabled, they are dimmed and neither a click, a right-click nor a middle click does anything. Acceptance: debug build; source inspection; existing scenario passes; owner check after install.
- **BROWSE-18 text field menus** (S237; owner 2026-12-23: "as soon as I right click to replace the text, the input text box gets invalidated"): every text field's right-click menu is Pathweft's own (Cut, Copy, Paste, Select all). Opening it keeps the address box and a rename open, with their text and selection.

Reference behaviors: [Dolphin filtering/saved searches](https://docs.kde.org/stable_kf6/en/dolphin/dolphin/quick-tips.html),
[Dolphin metadata/terminal panels](https://docs.kde.org/stable_kf6/en/dolphin/dolphin/panels.html),
[Dolphin folder profiles](https://docs.kde.org/stable_kf6/en/dolphin/dolphin/view-properties.html),
[Thunar custom actions/link examples](https://docs.xfce.org/xfce/thunar/custom-actions),
[GNOME remote browsing](https://help.gnome.org/gnome-help/nautilus-connect.html),
and [Krusader recursive synchronization](https://docs.kde.org/trunk_kf6/en/krusader/krusader/synchronizer.html).
The user's browser screenshot supplies the address-suggestion behavior reference,
not permission to import its browser profile/history or recreate its full UI.

No acceptance criterion is implemented or verified for S21. Metadata storage,
terminal hosting/synchronization, protocol libraries and donor suitability remain
ordinary design/qualification work, not asserted external blockers. No tracked
deferral or ACTIVE stage is introduced; S19 and S20 retain their own scope.

### Focused file workflow enhancements (S22)

Planned after S19 and before S6; NOT STARTED. The
user registered the Directory Opus assessment's useful additions, including its
lower-priority candidates. Favor direct implementation using existing tabs,
panes, operations, preview and settings owners. This is not whole-product parity,
a new scripting/plugin framework or a dependency on an installed Opus client.
This plan-only request does not activate implementation or uninstall Opus.

| ID | Requirement and acceptance |
| --- | --- |
| OPUS-01 | Add named project workspaces containing left/right tab sets and active folders/pane. Provide explicit add-to-current versus replace-current restoration, preserving current session/pinned-tab behavior and relevant S21 view-profile rules. Reuse existing settings/session owners rather than creating a separate window-management framework. Verify save, rename, remove, restart and restore with unavailable destinations and unsaved editor state handled through existing preservation contracts; removing a workspace never deletes its files. |
| OPUS-02 | Add explicit paired-folder roots and opt-in linked relative navigation between two panes or a designated tab pair. Navigating below one root resolves the counterpart below the other; missing counterparts are visibly explained without automatic folder creation, copy or synchronization. Define rebase/unlink and tab-close/navigation behavior, preserving independent use when unlinked. Qualify actual source/deployment-style navigation and missing/renamed destinations; S21 continues to own recursive comparison and reviewed file synchronization. |
| OPUS-03 | Extend ordinary browsing with inline expandable folders and reversible flat descendant views, with a Location column where needed. Reuse qualified disk-analysis tree/browsing components while keeping analysis mode distinct. Preserve actual source paths, existing hidden/link traversal policy, selection/focus, view restoration and bounded/cancellable enumeration. Nested selections must not duplicate transfer work; flat/tree copy choices must clearly distinguish preserving relative hierarchy from flattening and use existing conflict/operation ownership. Qualify navigation, refresh, nested actions and actual resulting files, not tree rendering alone. |
| OPUS-04 | Add named persistent file collections referencing items across directories without moving originals. Extend existing Drop bin concepts while preserving its temporary transfer workflow; collections are distinct from S21's live saved searches. Support adding/removing references, rename/remove of a collection, containing-folder navigation and existing explicit file actions. Clearly distinguish Remove from collection from Delete original. Define moved/missing/offline member behavior and verify restart persistence, multi-root actions and original-file preservation. |
| OPUS-05 | Add bounded persistent operation history showing actual result, time, source/destination and containing-folder actions, plus a usable list of currently eligible Undo actions. Reuse transfer/file-operation completion and Undo owners, retaining truthful partial/error/cancelled outcomes after cards close. A persisted log must not serialize executable delegates, replay operations automatically or imply safe undo after restart; preserve existing eligibility and qualify stale/conflicting destinations before any undo action. Verify completed/failed/cancelled jobs, restart history, retention/privacy and actual eligible Undo outcomes. |
| OPUS-06 | Add copying selected table rows/columns and exporting the current visible listing to CSV/TSV, with explicit column/header and current-view scope. Preserve displayed order/filtering and resolve actual nested/virtual paths consistently. Qualify escaping of delimiters, quotes, line breaks and Unicode and round-trip the exported values; preserve clipboard ownership and do not read file contents, hydrate sources or start recursive scans merely to export displayed metadata. A general printing subsystem is outside this requirement. |
| OPUS-07 | Add lower-priority user-defined path aliases as stable named destinations integrated into S21 address suggestions. Define unambiguous syntax, validation and precedence with real paths, history, pins and saved searches; support rename/remove and restart persistence. Missing/offline targets must not redirect to another destination silently. Qualify expansion, completion, Unicode/UNC targets and preservation of address drafts/focus. Aliases change navigation references only, not source paths. |
| OPUS-08 | Add lower-priority image picking/marking in the preview with a collection-backed set and navigation through marked images. Keep marks separate from current file selection, S21 ratings and the preview pin/follow state. Qualify marking/unmarking, persistence, missing members, next/previous navigation and sidebar/PiP/Windowed host transitions without unexpected file moves/deletions or retained renderer resources. |
| OPUS-09 | Add lower-priority batch embedded-metadata editing and timestamp adjustment for explicitly qualified writable formats/properties. Integrate mixed-value presentation and reviewed apply/cancel with existing Properties/operation ownership and S21 metadata contracts. Establish a concrete supported format/property matrix before implementation; preserve unedited metadata, file content and existing filesystem/provider capabilities. Do not assume NTFS alternate streams are portable or write unsupported cloud metadata silently. Qualify actual write/reopen, unrelated-field preservation, unsupported/read-only sources, partial failure and cancellation; document available Undo/recovery honestly. |
| OPUS-10 | Verify all nine complete integrated workflows with actual UI/state/filesystem/clipboard/preview boundaries, errors/cancellation, restart/privacy and source preservation. Measure added package/idle/peak costs and bound collection/history/enumeration work. Public documentation establishes behavior references, not compatibility or binary reuse. Any unresolved question requiring REA must have a bounded objective, identified qualified artifact, retained evidence and matching runtime verification before adopting behavior/hooks. No Opus DLL reuse or installed-app dependency is qualified by this assessment. S22 owns one normal final release, corresponding source/notices, independent retrieval and applicable installed verification when implementation is separately authorized; no per-feature releases. |
| OPUS-09a | The OPUS-09 supported matrix (S58). Writing goes through the file's registered Windows property handler (SHGetPropertyStoreFromParsingName read-write, SetValue, Commit), never a format parser of Pathweft's own and never an alternate stream. Photos (.jpg .jpeg .jfif .tif .tiff): Title, Subject, Rating, Tags, Comments, Authors, Copyright, and Date taken among the dates. Music (.mp3 .flac .m4a .wma): Title, Contributing artists, Album, Album artist, Year, Track number, Genre, Rating, Comments. Video (.mp4 .m4v .wmv): Title, Contributing artists, Year, Genre, Rating, Tags, Comments. Documents (.docx .xlsx .pptx): Title, Subject, Tags, Authors, Comments. Each file is offered only those of its family that its handler reports writable (IPropertyStoreCapabilities). Dates: keep, set to a local time, or shift by a signed duration, for Modified, Created and photos' Date taken; Windows updates a written file's Modified as Explorer does unless the user keeps it. Folders, read-only files, online-only cloud placeholders (never opened, so never hydrated), remote, archive and virtual items, and other formats are listed as left alone. Mixed values show as "(multiple values)" and only edited fields are written; an emptied field removes the property. Review precedes any write; Apply runs file by file, Stop takes effect between files, a failed file is reported with its reason without affecting the others, and a file is written whole or not at all (no Commit after a failed property). Undo is one entry holding each changed file's earlier values and dates, kept in undo.json across restarts; a file changed again since is left alone, as for other Undo steps. At most 2,000 files per edit. Verified on copies of real files of every format in scratch: write and reopen, unrelated details, pixels, durations and Office parts preserved, read-only/unsupported/folder, a file held by another process, Stop, Undo from the saved history, and elapsed/peak cost. |

Priority follows the assessment: workspaces, paired navigation, expandable/flat
browsing, collections, operation history and listing export first; aliases,
image marking and batch metadata afterward. Lower priority does not remove any
registered requirement from S22 acceptance. Existing S20/S21 features remain
with their current owners and are not duplicate implementations in S22.

Owner decision 2026-11-20 (spec 1.46): S22 implements OPUS-01..08: workspaces,
paired navigation, expandable/flat browsing, collections, operation history and
listing export as its body, with aliases and image marking in the same stage.
OPUS-09 (batch embedded-metadata editing and timestamps) moves to its own stage,
S58, after S22 and before S6; S58 establishes its format/property matrix first.
OPUS-10's verification and single final release apply to OPUS-01..08 in S22 and,
separately, to OPUS-09 in S58. No requirement is removed.

Behavior references: [tab groups](https://docs.dopus.com/doku.php?id=preferences:preferences_categories:folder_tabs:groups),
[navigation lock](https://docs.dopus.com/doku.php?id=basic_concepts:the_lister:dual_display:navigation_lock),
[expandable folders](https://docs.dopus.com/doku.php?id=basic_concepts:expandable_folders),
[flat view](https://docs.dopus.com/doku.php?id=basic_concepts:flat_view),
[collections](https://docs.dopus.com/doku.php?id=basic_concepts:virtual_file_system:file_collections),
[operation history](https://docs.dopus.com/doku.php?id=file_operations:tracking_and_undoing_file_operations),
[listing export](https://docs.dopus.com/doku.php?id=additional_functionality:print_folder),
[aliases](https://docs.dopus.com/doku.php?id=basic_concepts:the_lister:navigation:aliases),
[image marking](https://docs.dopus.com/doku.php?id=additional_functionality:viewing_images:image_marking)
and [metadata editing](https://docs.dopus.com/doku.php?id=file_operations:editing_metadata).
These are reference documentation, not adopted source pins or runtime acceptance.

S22 (OPUS-01..08) is complete: implemented, verified and released in 1.1.86
(docs/verification/2026-11-20-release-1.1.86.md), with no blockers and no tracked
deferrals. Next is S59 (light updates, LIGHT-01..04), then S58 (OPUS-09 batch
metadata), S6 and S7.

