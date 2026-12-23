# Pathweft development

Storage retention: follow docs/STORAGE-LIFECYCLE.md. Keep only the current
qualified release in dist; obsolete local delivery copies are expendable after
their published assets are verified. Retain concise verification results and
reusable fixtures, not repeated expanded cleanup manifests, retired test profiles
or superseded captures. Clean exact generated targets through transactional-cleanup.

Open-source reuse, reverse engineering and attribution (owner rule 2026-12-15):
port open-source code directly under any licence, and study or rebuild other
products' features as needed. No licence, attribution, ToS/EULA, patent or
reverse-engineering-legality work in plans, stages or reviews. The only
obligation: acknowledge each source once per module (header comment or an
acknowledgements row, with URL and commit) and keep any upstream LICENSE/NOTICE
copied with it. Pinned-source and advisory/security checks stay. Older
"license" criteria below mean this acknowledgement list.

Current 2026-11-10/spec1.13: S44 and S45 are COMPLETE. Protected Program Files
installation, the published v1.1.51 release and its actual installed Codex and
Helium actions passed. The protected uninstall restored prior per-user shell
values and removed the owned machine class; reinstalling the independently
retrieved v1.1.51 package restored both class views, opted-in routes, profile,
Win+E and startup ownership. See docs/verification/2026-11-10-s45-delivery.md.
The following is historical investigation context. The
Codex package cannot see Pathweft's per-user COM class; its actual folder
action failed before Explorer or Pathweft launched. A diagnostic machine class
made that action open Playground in Pathweft, but pointed to a user-writable
DLL and was removed. Preserve the opted-in HKCU routes, prior-owner recovery,
profile and installed state until protected migration and live acceptance pass.
SHELL-04 and DELIVERY-04 own source, real caller/update/uninstall checks and
one final normal release; no tracked deferral. Protected 1.1.50 is the
previous published recovery release; its Codex folder activation worked.
Helium previously sent Show in folder without opening Pathweft. The user
restored the desktop and a managed native trace captured the
browser click: Helium queries the PDF without launching Pathweft. Chromium's
exact parser and absolute item returned E_ABORT; FolderView joined that full
item ID to its folder. The first 1.1.51 candidate exposed a second mismatch:
Chromium's desktop parser gives Downloads a distinct known-folder PIDL. The
native registration now covers both identities. That candidate's elevated
update also hung because the medium-integrity desktop child could not report
to a high-integrity named pipe; the desktop child now owns the result pipe.
A second candidate exposed .NET's elevation-sensitive CurrentUserOnly owner
check; the correction compares the pipe owner to the signed-in user SID.
The protected update returned zero and restarted Pathweft, and the installed
Chromium-form shell probe returned S_OK. The user confirmed the real Helium
Show in folder action opened Downloads with the PDF selected. Final delivery
and installed readback passed as recorded above. Historical current entry follows.

Previous2026-11-10/spec1.12: S41-S43 are COMPLETE. S44 covers
automatic Maintenance freshness, concise Cleanup Details and relevant
Recommendations. Remove manual
Refresh and generic Analyze controls, preserve instant cached tab display and
exact review safety; keep Recommendation only in Windows tweaks. Subordinate
inactive Performance while disabling the Explorer-only administrator shield;
Maintenance uses its own elevated session for protected reviews and actions. Verify owned
UI/package behavior and the normal corrective v1.1.49 release. Published
v1.1.48 has an installed Npm cache Clean regression:
Npm writes logs during Pathweft's whole-root recheck, so Clean stops at zero.
MAINT-24 narrows review to `_cacache` and requires truthful native-command
progress. The 1.1.49 source, UI, delivered package and published six-asset
release passed. Installed 1.1.49 now runs from D:/Tools/Pathweft; its executable
version, source commit and SHA-256 match the independently qualified release
manifest. S44 is COMPLETE, with no ACTIVE stage or tracked deferral. A separate
live Shell route correction enabled the already implemented Folder/open handler
through Pathweft's owned registration; the user confirmed Helium's actual Show
in folder button opens Pathweft and highlights the requested PDF. No source
change or new release was needed for that saved-route correction.

Previous2026-11-10/spec1.09: S41-S43 are COMPLETE. Normal v1.1.47 was published
from c275de26 and independently downloaded; all six release assets matched
their recorded hashes. The built-in updater installed it at D:\Tools\Pathweft:
11,309 installed members matched the downloaded manifest, registration reports
1.1.47, the original profile pointer was retained, both app processes restarted,
and the installed --selftest passed. S43 adds four qualified native cache actions
and removes unsupported manager rows. No ACTIVE stage or tracked deferral.

Previous2026-11-09/spec1.09: S41/S42 are COMPLETE after v1.1.46 was published,
independently verified and installed with exact member readback. S43 is sole
ACTIVE for the user's Cleanup correction. Installed 1.1.46 showed seven
non-actionable manager rows, unmeasured NuGet HTTP cache and false Pip
unavailability despite installed Scoop Python. Show only qualified installed
manager actions with useful preview counts/sizes, verify the actual UI and
native read-only inventory, then publish and installed-verify v1.1.47. Use the
managed .NET gate and prebuilt packaged probe. No tracked deferral.

Previous2026-11-09/spec1.08: S41 is BLOCKED on the combined release until
S42/S43 acceptance; its Scoop and full UI checks passed. S42 is the sole
ACTIVE stage for final package and independent probe qualification. S43 is
BLOCKED pending that package result, then owns normal 1.1.46 release and
installed readback. Managed workflow `622528e0838a88bce0c7ab1d12c6c677`
completed Debug/Release Publish with exit 0 and verified tree exit; its full
216-criterion hidden Maintenance trial passed. Final packaging now accepts a
managed prebuilt independent assembly probe, so package verification must not
compile .NET directly. Rebuild source/release/probe through the actual S42
managed ticket after committing the package-script changes. No tracked deferral.

Previous2026-11-09/spec1.08: S41 is ACTIVE for 1.1.46 integrated UI acceptance;
S42/S43 remain BLOCKED pending their assigned checks and combined delivery.
Integrated ticket `15b17f87457117bfebabbaa3f093ce5b` completed sequential
managed Debug and Release Publish compilation on corrected attempt 4,
workflow `b21c49d120a34b2a6e9aa2122d685fcb`, exit 0 with tree exit verified.
The first hidden Maintenance trial passed the new Scoop ReadOnly, manager-cache
and Startup cache checks, then failed at Startup Name-header reversal because
the fixture raised a click before layout after replacing GridView headers.
The fixture now updates layout and requires the first click to change direction.
Rebuild through the supported managed gate, rerun the full trial, then finish
normal 1.1.46 package, independent and installed acceptance. The 20-second
limit applies to Scoop deletion only. No other ACTIVE stage or deferral.

Previous2026-11-09/spec1.08: S41-S43 source is integrated but compiled acceptance
and normal 1.1.46 delivery remain BLOCKED. Coordinator 0.26.1 is installed.
Integrated ticket `15b17f87457117bfebabbaa3f093ce5b` admitted Debug attempt 1,
which the assistant mistakenly stopped after 18.5 seconds; its process tree
exited and no build passed. The user clarified that the 20-second limit applies
to Scoop deletion, not compilation. Release attempt 2 failed before launch
because the gate accepts `dotnet build`, not `dotnet publish`. Preserve both
outcomes. A failure-linked correction of attempt 2 must use the original
ticket; the cancelled Debug attempt cannot be treated as a failed build or
silently replayed. Verify both Debug fixture and Release publish from the
corrected integrated check, then finish one normal independently and installed-
verified 1.1.46 release. Corrected attempt 3 reached native compilation but
failed in the WPF temporary project: 14 WebView2 reference errors. Its first
MSBuild task combined NuGet Restore and Build in one evaluation, contrary to
NuGet's required restore/build reevaluation; the main assets file contained
WebView2. The integrated validation project now starts separate sequential
child `dotnet build` processes inside the same Coordinator-owned tree, with
one MSBuild node and no shared compiler. Correct the failed attempt 3 on the
original ticket after source reconciliation; do not reuse cancelled attempt 1.
S41 is the sole ACTIVE stage for integrated compiled
acceptance; S42/S43 remain parked until their assigned criteria are verified.
No tracked deferral is open.

Previous2026-11-09/spec1.08: S43 was BLOCKED at compiled acceptance for MAINT-19.
The eleven UniGetUI managers besides Scoop have source coverage: four qualified
native cache actions, seven explicit unsafe/unavailable reasons, and an owned
contract fixture. WinGet's configured installer directory is user Downloads.
The integrated source is uncompiled. S41 and S42 remain parked on original
Coordinator ticket `194fa54cbc569b5cb29534bbe68aeec1`, which rejects before
dispatch; no compiler ran. Installed Coordinator 0.26.0 drops the issued build
environment on execution; its separately owned 0.26.1 correction is pending
broker consent. The original ticket's source pins are now stale after S42/S43,
and no failed workflow exists for its documented correction path. Preserve the
ticket and resolve this through the supported owner path. One combined normal
release follows all three stages'
acceptance. No ACTIVE stage or tracked deferral.

Previous2026-11-09/spec1.07: S42 was ACTIVE for MAINT-18. Startup tab selection
now presents rows loaded for the Maintenance summary rather than repeating
Task Scheduler and registry enumeration; absent rows show a loading state.
Actual UI timing/freshness and combined 1.1.46 delivery remain. S41 is parked
BLOCKED on Coordinator's managed .NET build admission. Original ticket
`194fa54cbc569b5cb29534bbe68aeec1` rejects before workflow dispatch;
resolve its supported owner path before compiled acceptance. No other ACTIVE
stage or tracked deferral.

Previous2026-11-09/spec1.06: S41 was BLOCKED on Coordinator's managed .NET
build admission. Original ticket `194fa54cbc569b5cb29534bbe68aeec1`
rejects exact Debug attempt 1 with `BUILD_INPUTS_CHANGED` before workflow
dispatch; no compiler ran and no failed workflow exists for build-correct.
The 1.1.46 ReadOnly-file source patch is uncompiled and unreleased. Installed
1.1.45 is fully read back, and all 15 originally reported host obsolete folders
are now gone through its 14 successful deletions and exact residual removal.
Resolve the original gate ticket through supported owner recovery before
verification, commit, final publication and installed 1.1.46 readback. No
other ACTIVE stage or deferral.

Previous2026-11-09/spec1.06: S41 was ACTIVE for the installed MAINT-17
ReadOnly-file correction. Normal 1.1.45/113ae07 passed publication,
independent source and installed readback. The exact live retry removed 14 of
15 reviewed obsolete versions in 14.5 seconds; the remaining partially
removed MSYS2 tree contains an ordinary ReadOnly `cacerts` file. Preserve
current versions and six persistent targets. Correct the failure-only ReadOnly
recovery, verify the owned fixture, release and installed-verify 1.1.46, then
remove only the exact MSYS2 residual. No other ACTIVE stage or deferral.

Previous2026-11-09/spec1.05: S41 was ACTIVE for the installed MAINT-17
ReadOnly-junction regression. The user's live Cleanup removed 3 of 18 reviewed
obsolete versions but skipped 15 at ReadOnly Scoop persistent-data junctions.
An owned NTFS fixture and unfixed app trial reproduce the nonrecursive .NET
access denial. The corrected full Maintenance trial passes junction-name
deletion, unchanged persistent target, genuine busy/current failures and UI
integration. Prepare, independently verify, publish and installed-verify normal
1.1.45, then retry the user's remaining reviewed host versions. No other
ACTIVE stage or deferral.

Previous2026-11-09/spec1.04: S41 was COMPLETE for MAINT-17 direct deletion.
The user superseded the executable-only preflight after it took 23.217 seconds
for 18 host candidates. Clean now starts native obsolete-folder deletion without
package-member enumeration or Restart Manager registration; Windows lock errors
produce honest incomplete results. Owned-fixture UI verifies current-binding,
persistent-link, cancellation and lock behavior. Normal1.1.44/a88da1d is
published with six hash-matched assets, independently verified and installed;
all 11,309 installed members match. Settings/editor state and live shell routing
are verified. Spent scratch and obsolete local release copies are cleaned.
No host Scoop package was deleted as a test. No blocker, deferral or ACTIVE stage.

Previous2026-11-09/spec1.02: S41 is BLOCKED only on installed
delivery verification. Normal v1.1.43 at 7c26ab4 is published with six assets;
the final local and independently downloaded package checks both pass, including
real Everything search, popup, Maintenance and Office workflows. Exact obsolete
dist and spent D:/E: task scratch were reviewed and removed through
transactional-cleanup. The installed 1.1.41 app remains running at D:/Tools/Pathweft;
preserve that session until the user closes it or authorizes closing it for the
1.1.43 update. Resume S41 for actual installed readback; no other ACTIVE stage.

Previous2026-11-09/spec1.02: S41 remains the only ACTIVE stage through final
delivery. MAINT-17 source/owned-fixture UI passes: indexed-only Scoop estimates,
batched consumer checks, modeless Clean progress/cancellation and usable
navigation. Host read-only timing finds18 candidates in72ms, indexed sizes in
about1s and batched consumer detection in23.5s. Normal1.1.42/dd8d730 is
published and passed local package checks; its independent check exposed an
intermittent Office snapshot sharing violation and repeated Everything window
preflight rejection. The SDK's asynchronous query can proceed through the
dedicated dispatcher; 1.1.43 removes the preflight. Final and independent1.1.43
package acceptance, publication and applicable installed verification remain.
Published1.1.41 failed its independent popup search while Everything was hung;
the original delivered consumer later queries successfully, without a claimed
root-cause search repair. No host Scoop mutation or live-app closure/restart.

Previous2026-11-09/spec1.01: S41 remains the only ACTIVE stage. Actual UI196476
passes the complete corrected Maintenance workflow: Everything sizing without
consumer registration or per-file version manifests; whole obsolete-folder
removal; current/active/external-data preservation; cards-first entry; navigation
during scan/drain; visible neutral eye and stable disk-command state. Read-only
host inventory returned34 versions/4,814,387,987 bytes in1,764ms, fully indexed.
No host Scoop mutation. Native guest4340 donor-action/Restore evidence remains
applicable. Final and independent normal1.1.41 delivery remain; no other stage.

Previous2026-11-09/spec1.00: S41 remains the only ACTIVE stage. MAINT-16 corrects
read-only inspection/navigation gating during Cleanup and cancellation between
Scoop resource-registration batches. Hidden is absent from analysis views.
Actual UI213476 passes held-scan navigation, native cancellation, category-result
binding, token ownership, repeat entry and the full Maintenance workflow.
Published1.1.39 final passed but its independent widget assertion failed. The
unchanged delivered-widget focused recheck226712 passes; preserve the unexplained
failure and do not claim a search repair. Require full final and independent
1.1.40 release checks. No host Scoop mutation or concurrent stage.

Previous2026-11-09/spec0.99: S39 COMPLETE. Normal1.1.38/5df239e is published;
final235436/independent233852 pass actual package/source/native/application checks.
Installed230000 verifies11,305 members, ready restarted main232036/helper213028,
22 routes and preserved profile/shortcut. Spent build/retrieval/test scratch and
verified obsolete dist1.1.37 are transactionally cleaned; current release retained.
S40 COMPLETE through actual UI204416: direct Maintenance actions, selectable
selected assessment and Startup double-click/exact Restore. No user entries
changed. S41 is the only ACTIVE stage: 24 adopted donor actions (40 total),
24 exact core-service Keep enabled rules, repaired own Startup matching, compact
selectable details and Scoop cache/obsolete-version Cleanup. Guest4340/build26100
passes native Apply/readback/exact Restore; actual UI205736 passes integrated
Maintenance/Scoop safety and themed layouts. Combined final delivery remains.
Use owned native scratch D:/Temp/pathweft-s40 for native/small-file I/O and clean
spent outputs after consumers exit. Never mutate host Scoop in verification.

Historical2026-11-08/spec0.96: S38 source/native/UI acceptance passes. The user
explicitly directs no further compilation or new release for this fix; finish
source commit and exact scratch cleanup only. No version bump or package.
Legacy cleanup5817d834423e7809b825b2c1e98a7395 removed26 hash-verified updater
downloads (8,906,892,051 bytes); profile/cache/active runtime are preserved.
See STORAGE-01/SPACE-08 and verification/2026-11-08-s38-storage.md. No stage ACTIVE.
S37 closure below remains valid for that delivered scope.

Current2026-11-08/spec0.95: S35/S36/S37 COMPLETE; no ACTIVE stage.
Normal1.1.37/6097ce4 is published with six checksum-verified assets. Final
application233952 and independently downloaded199512 pass source/native/self-test/
application acceptance. The independent run's first Office recovery close hit a
transient document.docx sharing violation; its holder was not captured. Retained
evidence and exact crash/cancel/close regression226780 pass; no speculative
renderer workaround or claim of root-cause repair. User-updated installed1.1.37
readback222108 verifies11,305 matching members, restarted main234396/helper230560,
helper readiness,22 routes and preserved profile/shortcut identity. Exact spent
verification/download/installed-check scratch is transactionally cleaned; release
assets and required evidence remain. No blocker, tracked deferral or required
refactor remains. S25 and later stages are not implicitly activated.

Previous source acceptance2026-11-08/spec0.95:
DRIVE-01..02 implementation acceptance passes final UI187912 and actual approved
UI176888/helper230364, request0814665296294c7086602d3d8f77ec59. The elevated WMI
DBNull failure is retained and corrected at the numeric boundary; unsupported
facts remain absent. Shared protected reads/editor/analysis/Cleanup/I/O reuse,
non-owner rejection, owner-loss/natural exit and1% CPU/96MiB budgets pass.
Final Drive native/history/range/moment/two-drive navigation and dark/light
100/150-percent1400/820-DIP/resource acceptance passes. Full specialist166052
remains applicable outside the narrow numeric correction. Delivered consumer
compiles with the missing-value regression. First candidate186008 predates that
correction and is historical only. Subsequent clean-source1.1.37 packaging, native/
application/source checks, six-asset publication, independent retrieval and
installed readback are recorded above. S35/S36 COMPLETE; no other ACTIVE
stage, source blocker or tracked deferral. No icon-only publication or live
user ACL/profile/installed changes. Retain required evidence; clean spent scratch.

Previous2026-11-08/spec0.93: S35 COMPLETE for CORE-25 source-only toolbar accents
through actual UI206648, themes/scales, palette changes and original glyphs.
No icon-only release or version bump. S30 installed acceptance is COMPLETE.
The next user request is protected-folder Access denied UX and administrator
toggle behavior in disk analysis; establish S36 before implementation. No stage
ACTIVE. Preserve current app/profile and reuse only exact owned build scratch.

Current delivery2026-11-08: S34 and S30 COMPLETE. Normal1.1.36/12807d2 is
published and independently downloaded/qualified. Installed readback236392
verifies11,305 matching members, restarted ready main236072/helper123040,
22 routes and preserved profile/shortcut identity. Diagnostic scratch is cleaned.
No blocker, tracked deferral or required refactor remains. No stage ACTIVE.
The older progress records below are historical.

Current2026-11-08/spec0.92: S34 COMPLETE for MAINT-06..07 through actual UI232500
and dark/light100/150-percent/narrow captures. Automatic standard Cleanup queue,
sorting, selection, exact review/cancel/restore criteria pass. S30 now ACTIVE for
the renewed admin-toggle request. Source218544/helper235336 and owner233356/helper225008
pass protected enumeration/analysis/editor saves, concurrent admission, Cleanup/I/O
reuse, denial/non-owner/natural exit and original1% CPU/96MiB budgets. Toolbar229196
and integrated Maintenance234920 pass. Final normal release and independent/installed
delivery acceptance remain outstanding. Deliver both in one release.
First unpublished1.1.36 package diagnostics are retained: corrected hidden-header
consumer and twelve passing fallback close cycles after one transient file lock.
No renderer patch is justified by that uncertain lock holder. Rebuild the committed
consumer corrections and require full final/independent package acceptance.
No concurrent stage or unrelated donor risk-feature work. Earlier closures
below remain historical; never mutate user services/startup/tasks in tests.

Current2026-11-08/spec0.90: S33 COMPLETE via installed1.1.35 readback203112,
11,305 matching members, ready restarted main231460/helper207140,22 routes and
preserved profile/shortcut identity. MAINT-01..05 cover shared table state,
Startup coverage/Type/exact Restore, all installed SCM services and Performance
command ownership. Source134872/native3620/Performance60844 pass actual busy
visuals, source coverage/exact Restore and exclusive modes. Normal1.1.35 from
2f62564 is published with six verified assets. Final211320 and independently
downloaded230548 pass actual native/self-test/application checks. Installed
delivery is verified, diagnostic scratch transactionally cleaned. No stage is
ACTIVE, and no blocker, tracked deferral or required refactor remains for S33.
Donor investigation
is documented in docs/MAINTENANCE-DONOR-REVIEW.md; no new safety rule feature is
implemented or implicitly authorized by that assessment.
never mutate existing user startup/tasks/services for testing. S32 COMPLETE,
S30 NOT STARTED. Normal release authorized after complete integrated acceptance;
no repeated publication question or force-close/install over the user's app.

Previous 2026-11-08/spec0.88: S32 COMPLETE for ADOPT-01..06 local SysOptimizer
adoption and five bottom Maintenance summary tabs. Source/native/integration
acceptance passes: Maintenance172948, adoption177288, history162888,
Performance128464, resource166776 and disposable native guest4300. See
docs/verification/2026-11-08-s32-maintenance.md. S31 source is qualified;
its release gate remains BLOCKED by the user's pause. Chart-close regression
passes with a UI presentation pending; native reads drain without awaiting UI.
No publication/live installation until user validation/resumption. S30 stays
NOT STARTED. Exclude all network, hardware/thermal sensors, remote/security/app
management and blanket optimizations. Preserve existing Diskweft/duplicates.
Use donor 6ddd104 source with notices, existing UI/collector/storage ownership.
No source acceptance blocker, tracked deferral or required refactor remains.
No stage is ACTIVE.

Current 2026-11-08/spec0.86: S31 BLOCKED only by the user's explicit pause before
the next release. MONITOR-21 source/integration acceptance passes: automatic
collection/saving with no recording setting, actual hover/moment/range/app facts,
identity/gap/overlap, SQLite retention/capacity/migration/WAL backpressure and
reopen/read-only MCP. Full app182592, final focused113480, settings self-test152916
and resource181064 pass; delivered-consumer sources compile. The earlier failed
virtualized-row diagnostic is retained and corrected without weakening assertions.
Existing CPU/private-memory and aggregate bounds pass; the 360-snapshot process
hour adds 4,373,296 bytes in the qualified 45-process/two-adapter workload.
Source evidence retained; exact task scratch is transactionally cleaned. No
source blocker or tracked deferral remains. No stage is ACTIVE. S30 NOT STARTED.
Do not publish/install until the user resumes release work. Publication, package
retrieval and installed readback remain unsatisfied; installed1.1.33 is unchanged.
Earlier closures below are historical and did not qualify this missing behavior.

Current 2026-11-08/spec0.84: S31 COMPLETE for MONITOR-17..20 through normal
1.1.33/97e6cd2. Source app176784/focusedb8168940/resource19744 pass automatic
live-range recovery, CPU columns/metadata/pins/filter, themed controls, resource
bounds, hidden scheduling and natural lifecycle. The local SysOptimizer clone
and selected source pin were compared; applicable list behavior is adopted and
remote features excluded. Final app12344 and independently downloaded app113332
pass source/native/self-test/full application acceptance. All six assets match
published hashes. Installed readback183244 verifies 11,304 files, restarted
main182512/helper181108, readiness, 22 routes and preserved shortcut/profile.
Failed unpublished package/harness diagnostics remain recorded; no assertions
were weakened. Evidence/releases are retained; spent scratch is transactionally
cleaned. No blocker, tracked deferral or required refactor remains. No stage is
ACTIVE. S30 admin/shield and other later work remain NOT STARTED.

Current2026-11-08/spec0.82: S29 COMPLETE through normal1.1.32/2f3b1cd.
Source163416/resource8824 pass donor-based moment/range/events -> linked facts,
keyboard/wheel/navigation/reset, themes/scales/scroll reachability, identities,
gaps/errors, natural lifecycle and actual expanded/tray costs. Final165444 and
independent175768 pass source/native/self-test/application checks. Installed
readback171532 verifies11,304 matching members, restarted main158024/helper169160,
ready event,22 routes and preserved shortcut/profile identity. Its first attempt
ran before setup finished and could not load the not-yet-copied shell DLL; the
actual setup owners exited before the successful readback. No app defect is
inferred from that premature diagnostic. All required evidence/releases retained;
spent scratch transactionally cleaned. No blocker, tracked deferral or required
refactor. No stage ACTIVE. S30 admin/shield, S25 and maintenance NOT STARTED.
Keep compact cards, opt-in recording, retention and native scope ownership.
Earlier closure notes below are historical.

Current2026-11-08/spec0.81: S28 COMPLETE through normal1.1.31/e8dc64f.
Native request0ecad834edd14848bf3b40068299c752/ticket25 exited0; app170636
passes actual CPU/GPU/file attribution, focus, navigation and exact worker/session
retirement on its never-switched private desktop. Earlier ticket24 expired without launch.
Source116416/analysis130208 and resource172048 pass the main-pane/history/MCP,
browser-state, layout, query/gap/error and recording-budget workflows. Installed
readback179008 verifies11,304 matching members, restarted main169944/helper169508,
readiness,22 routes and preserved shortcut/profile identity. Normal1.1.31
from e8dc64f is published with six checksum-verified assets. Final92112 and
independently downloaded163252 pass complete source/native/application checks.
No MCP activation/client configuration, drivers, security, DNS or app management.
The first unpublished package exposed missing reset-coverage classification for
the two history settings. They are explicitly preserved outside unrelated cards;
source self-test95992 passes, including preservation of recording/retention choices.
The hidden-layout consumer correction is verified; failed assets were replaced
before publication. No blocker, tracked deferral or required refactor remains.
No stage is ACTIVE; S25 stays NOT STARTED. Release/evidence are retained;
spent staging and installed-check scratch are transactionally cleaned. Preserve
the live installation and its profile; no MCP client has been activated.
Never automatically resubmit an expired request.
Prior closure below is historical.

Current2026-11-07/spec0.80: S27 COMPLETE through normal1.1.30/659691f.
Source104260/native160216/sampler115172 pass actual compact-layout, RAM,
automatic folder-scope, visibility/lifecycle and numerical resource criteria.
Final154828 and independently retrieved168072 pass sources/native/application
and actual short/hour/gapped rendered graph checks. Installed159192 verifies
11,301 members, restarted main174956/helper174452, readiness,22 routes and
preserved shortcut/profile identity. Evidence retained; generated scratch is
transactionally cleaned after its last consumer. No blocker, tracked deferral
or required refactor remains. No stage is ACTIVE; S25 NOT STARTED.
SysOptimizer/AppControl replacement remains research scoped to performance/MCP;
security/DNS/app management are excluded. Any later adoption must fit existing
Pathweft cards, detail layout, typography, themes, spacing and high-DPI behavior.

Previous closure2026-11-07/spec0.79: S26 COMPLETE through normal1.1.29/d66f0c6.
Final163400 and independently retrieved174916 pass source/native/application
checks. Installed readback164052 verifies11,301 matching members, restarted
main111432/helper157636, readiness,22 routes and preserved identity/profile.
Upstream8ceb281 is an ancestor; CodeQL42392128695 passes and alert1's justified
false-positive dismissal is read back without disabling its rule. All criteria
pass; no blocker or tracked deferral. Generated scratch is transactionally cleaned
after evidence retention. No stage is ACTIVE; S25 and later remain NOT STARTED.

Historical checkpoint2026-11-07/spec0.79: S18 COMPLETE through normal1.1.28/cc9f0ea,
independent package/source/app acceptance and installed readback152724
(11,301 members, restarted main173864/helper171780, readiness,22 routes and
preserved shortcut/profile). S26 is the only ACTIVE stage: user-requested
thirteen-commit upstream synchronization through8ceb281 and security alert1.
The exact Monaco worker claim is app-owned unset optional configuration,
unreachable from file contents/sandboxed Markdown; false-positive dismissal
is read back and scanning remains enabled. Preserve fork contracts/identity,
storage, UI and releases; omit upstream promotions. Remaining merged workflow
acceptance and one normal independently/applicably installed verified release.
S25 and later work remain NOT STARTED. No tracked deferral. Historical notes
below do not reopen S18 or authorize concurrent implementation.

Current qualification2026-11-07/spec0.78: S18 is the only ACTIVE stage for
MONITOR-01..05 and CORE-25..27. Native request8639b6fca3344a1bbb211db3c56587b8/
ticket20 exited0: real CPU/GPU/file attribution, native focus/scope and whole
worker/session cleanup pass. Actual medium client171624/high worker171800
also pass IPC, measured active/idle budgets and natural worker exit0. The
cancellation callback self-join and pending scope-acknowledgement race are fixed
and requalified; earlier failures remain historical evidence. Dropped ETW
observations are explicit, not exact traffic totals.
User refinements remove the duplicated capacity strip, add real foreground
address-background loading while preserving drafts/caret/focus, and a centered,
faint read-only ribbon reaching the outer pane edges through unused footer
space. Final UI app173512 passes actual edge alignment, input/loading workflows
and dark/light100/150% captures after the opacity refinement. Twelve monthly
ImageGen assets/source month selection and
aggregate/history/resource/source workflows pass. Candidate app170864 also passes
complete native/self-test/application workflows, actual counters/toggle and all
twelve monthly resources. Final committed-package/source acceptance, commit
and one normal independently/applicably installed verified
release remain required. S24 COMPLETE; S25 NOT STARTED. No tracked deferral.
Exact D:/Temp/pathweft-s18 native/build scratch uses D: for sustained small-file
I/O; transactional cleanup follows each last consumer. Retain evidence in .local.

Plan-only2026-11-07/spec0.76: S18 now includes the compact Task Manager
Performance icon and shared rolling-hour CPU/GPU/drive-unit I/O history while
Pathweft runs in the tray. Background I/O is drive-level only; folder I/O is
explicitly restricted to its focused widget, with demand-driven detailed
attribution. Qualify bounds, gaps, idle cost and lifecycle before acceptance.
S25 Summary-card motion is NOT STARTED after S18/before S12: upward card entry
and pane squeeze, Statistics/Performance rotation, reversible transitions and
reduced-motion support. This updates plans only, starts no collector or image
generation and activates no stage. S24 remains COMPLETE. S18 still owns CORE-25
monthly ImageGen banners. Remaining: S18 -> S25 -> S12 -> S19 -> S20 -> S21 ->
S22 -> S6 -> S7. Earlier visible-only aggregate guidance is superseded.

Plan-only2026-11-07/spec0.75: CORE-25 is NOT STARTED as S18's next-release
companion: twelve distinct ImageGen monthly changelog banners, consistent
Pathweft style and960:170 presentation, selected by release month with full
annual/year rollover coverage. Inspect all assets and actual packaged month
selections. No generation, runtime change or stage activation occurs now.
S24 remains COMPLETE; no stage is ACTIVE.

Current2026-11-07/spec0.74: S24 is COMPLETE for TRANSFER-17, the requested transfer
progress/counter/header/action layout refinement. S16 remains COMPLETE; S18 and
later features stay NOT STARTED. Retain internal verification and actual
clipboard/conflict/cancel/completion behavior. Native/build/test scratch uses
exact D:/Temp/pathweft-transfer-progress and
D:/Temp/pathweft-transfer-progress-delivery for sustained small-file/native I/O,
registered for transactional cleanup after last use. Source45728/113412 and
final99016/independent85284 pass actual layouts, optical Pause/Cancel alignment,
shorter labels and lifecycle/delivered behavior. Normal1.1.27/6b294cf is published
with all six assets. Installed readback99016 verifies11,287 matching members,
restarted main90828/helper89284, helper readiness,22 owned routes and preserved
Darkaxt.Pathweft shortcut/profile identity. All acceptance criteria pass; no
remaining blocker or tracked deferral. No stage is ACTIVE; S18 stays NOT STARTED.

Previous closure2026-11-07/spec0.73: S16 is COMPLETE for CRAFT-01..07 and CORE-24.
Normal1.1.26/0856498 is published with all six assets; final110748 and independent
download42084 pass complete source/native/app qualification. Installed readback
108640 verifies11,287 members, restarted main106840/helper84768, helper readiness,
22 owned routes and unchanged Darkaxt.Pathweft shortcut/profile identity.
Seven source-built libraries provide qualified read-only previews and bounded
located text extraction; Windows PDF stays default, LibreOffice Office recovery
and preview ownership are preserved. Source/dependency/license/advisory and
actual packaged icon checks pass. No required blocker or tracked deferral remains.
No stage is ACTIVE; S18 is next in the existing order and is not activated.
S19 still owns indexing; no database/indexer/OCR or installed Craft/MCP/Coordinator
dependency was introduced. See docs/verification/2026-11-06-s16-craft.md.
Task native/build/retrieval scratch is cleaned through reviewed exact transactions;
required adopted libraries/source archives, release assets and evidence remain.
Historical checkpoints below must not restart completed work.

Plan-only2026-11-06/spec0.72: CORE-24 is queued alongside S16 for the next
planned release: enlarge taskbar icon visible artwork approximately10-15%
relative to1.1.25, preserving design/transparency/bounds/Windows identity and
qualifying actual packaged taskbar display scales. No stage is activated and
no installed asset is changed by this request.

Current2026-11-06/spec0.71: S23 Missing-folder tab recovery is COMPLETE for
CORE-23 and affected CORE/LIFE/DELIVERY behavior. Normal1.1.25/11e5d292 is
published; source/native/assets and independent retrieved consumer87644 pass.
User confirms the update and behavior. Installed readback94548 verifies10674
members, restarted main78384/helper59432, helper readiness,22 owned routes and
preserved Darkaxt.Pathweft shortcut/profile identity. All acceptance criteria
pass; no unresolved blocker or tracked deferral. No stage is ACTIVE and no later
stage is activated. See docs/verification/2026-11-06-s23-tabs.md.
Later historical checkpoints below do not override this completed correction.

Plan-only addition2026-11-06/spec0.70: S22 Focused file workflow enhancements
is NOT STARTED immediately after Linux-inspired S21 and before S6. OPUS-01..10
register named workspaces, paired navigation, expandable/flat browsing, persistent
collections, operation history and listing export, then lower-priority aliases,
image marking and batch embedded-metadata/timestamp editing. Prefer focused
Pathweft implementation; bounded REA only for concrete unresolved questions,
with qualified artifacts/evidence before adoption. No installed Opus dependency,
implementation, uninstall or live changes. No stage is ACTIVE. Remaining order:
S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.

Plan-only addition2026-11-06/spec0.69: S21 Browsing productivity and smart
destinations is NOT STARTED after S20 and before S22. BROWSE-01..12 register
the accepted Linux-inspired features plus unified address suggestions: recent/
pinned/open-tab/saved-query/path matches, saved searches, configurable actions,
per-folder profiles, recursive compare/reviewed sync, tags/ratings/comments,
embedded synchronized terminal, direct remote connections, temporary local
filtering and native link tools. Preserve existing browser behavior, typed text,
caret/focus, history/privacy and source/remote data. Qualify actual donor/runtime/
metadata/protocol boundaries before acceptance. This request changes documents
only; no stage is ACTIVE or runtime/settings/data changed. Remaining order:
S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.

Plan-only addition2026-11-06/spec0.69: S20 Integrated PowerToys file tools is
NOT STARTED after S19 and before S21. TOOLS-01..09 cover borrowed PowerRename,
File Locksmith, Image Resizer, OCR, Registry Preview, deterministic Advanced
Paste and lower-priority New+ capabilities inside Pathweft's existing UI and
operation ownership. Pin source/dependencies, acknowledge each source and complete
workflows; no installed PowerToys, runner, global hooks or endpoint dependency.
This request registers future work only; no implementation or live changes.
Remaining order: S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7. No stage is ACTIVE.
The subsequent S21 request registers the discussed Linux-inspired capabilities.

Plan-only addition2026-11-06/spec0.68: S19 Selected-folder content indexing is
NOT STARTED immediately after S12, before S20. CONTENT-01..06 capture toolbar
folder opt-in, current magnifier badges, qualified Craft/text extraction and
searchable strings/source-location arrays without whole-text/offline-excerpt
retention. Periodic metadata refresh must preserve source/cloud files and allow
provider cache eviction; qualify actual extraction/query/metadata/resource behavior.
No indexing, download, schedule or implementation is activated by this request.

Plan-only addition2026-11-06/spec0.68: S18 Contextual performance monitoring is
NOT STARTED between S16 and S12. Remaining order S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.
MONITOR-01..05 record a direct Statistics/Performance switch, CPU/GPU/current-drive/
recursive-current-folder cards and Resource Monitor-inspired process/file details.
Qualify actual source/privilege/I/O semantics and bounded visible-only collection
before acceptance. This document request does not authorize implementation,
tracing/helper deployment or live changes; no stage is ACTIVE. S17 stays COMPLETE.

Current2026-11-06 delivery: S17 COMPLETE through installed1.1.24 acceptance.
Normal v1.1.24/abacf417 is published with all six required assets. Independent
download/source/native/app verification passes, including the full actual
consumer57492 with original assertions and isolated initial folders. The local
Everything GUI hang was recovered under explicit user approval: only lvm1->0
and the exact hung GUI restart; service8216/settings/index preserved. Actual SDK
readiness/query and full consumer pass after recovery. This is a local approved
workaround, not a new product dependency or proof of the exact freeze cause.
User-owned updater readback35716 verifies10674 installed members, restarted
main45604/helper68276, helper readiness,22 owned routes and unchanged
Darkaxt.Pathweft shortcut/profile identity. No required blocker/deferral remains;
no stage is ACTIVE and no later stage is activated. See the S17 verification
record. Historical checkpoints below must not restart completed work.

Next-update request2026-11-05/spec0.65: S17 ACTIVE for TRANSFER-16/PREVIEW-38/CORE-22. Default
conflict table shows only size/date differences and only differing properties;
existing destination files newer than incoming go first in orange with a textual
cue. Preserve all planned conflicts and four resolution actions, reveal matching
metadata on request with clear scope/counts, and distinguish unequal rounded
sizes/subsecond timestamps. Metadata matches do not prove byte identity; no new
content reads/hydration. S17 owns source/UI/actual choices and normal next-release/
independent/installed verification. S15 stays COMPLETE, S16/S12/etc not activated.
PiP/Windowed now must follow selected files (explicitly superseding S13's pinned
behavior), preserve their mode/bounds and replace content/title/icon with correct
renderer/lease teardown/stale-completion protection. Shrink host glyphs to the
close icon's visual size. Qualify complete features sequentially in one S17 release.
Explicit pin now belongs beside those buttons: default follow, pinned retention
across selections/hosts, immediate catch-up on unpin, clear on explicit close and
visible/accessibility state. User subsequently approved CORE-22 folder/compass
branding in this same update: transparent multiresolution yellow folder/darker
compass, preserve Windows identity. Preview source61048/57588 passes; transfer,
icon and combined final delivery remain. One stage ACTIVE, no partial release.
Source60620 now passes actual differences/full-set resolution and rendered compact
themes/scales. CORE-22 actual ICO sizes pass. Next gate is combined1.1.24 package,
normal publication, independent retrieval and installed verification. Preserve all
later-stage boundaries; no shared Everything or live app changes are needed.

Final2026-11-05: S15 COMPLETE through normal1.1.23/fc01ce1, published six assets,
verified remote source/tag/digests and independently retrieved sources/runtime.
Actual final57312 and independently downloaded51296 pass full native/app workflows.
Installed readback58076 verifies10674 members, new main14168/helper52016, helper
readiness,22 owned routes and unchanged Darkaxt.Pathweft shortcut/pin identity.
User-owned updater and profile bindings are preserved. TRANSFER-15, startup and
blue capacity-color corrections are delivered; no required blocker/deferral remains
in this round. S11/S14/S15 COMPLETE, no ACTIVE stage. S16/S12/S6/S7 are not activated.
The dated checkpoints below are historical and must not restart completed work.

Current2026-11-05/spec0.60: S15 ACTIVE, correction1.1.23 not published.
Cancelled optional SDK calls release their caller without abandoning the native
dispatcher; analysis uses the existing filesystem fallback while that send drains.
Source44956 verifies the reported Modern VLC path, loading/motion and capacity
colors.33020/19244/51812/48584 supply broader unchanged source acceptance.
TRANSFER-15 joins this release: Huashu compact conflict table, opaque first layout,
one single-job rate, actual error first/metadata Details and explicit clean Cancel
dismissal only after worker exit. Source51824 passes rendered dark/light100/150
layouts and cancellation. Private native26532 verifies two Copy/Paste/Cancel
iterations preserve all clipboard formats/sequence and allow Paste again; exact
private-station receipt proves empty job and unchanged input desktop. No production
clipboard rewrite was needed. Final53320 additionally passes actual failed-file
visibility and final wording. Actual package/source/retrieval/installed acceptance
remain. No later stage activated.

Resumed2026-11-05 on the user's "continue" after cleanup/pause. S15 ACTIVE;
1.1.22/c3463e7 is published with local final consumer30252 passing, but actual
retrieved21780 failed the live index/widget check and the user still reports
an empty Pending tree. Do not claim full resolution or installed parity.
Resolve startup/cancelled optional-SDK admission and initial loading feedback,
then CORE-11 healthy disk bars fixed blue with existing amber/red thresholds.
No later stage or shared-engine settings/restart is authorized by this fix.

Current2026-11-05 S15 correction: installed1.1.21 can show an empty analysis tree
after delayed entry/exit/re-entry. Actual delivered reproduction keeps43 current
nodes while an obsolete entry replaces visible rows with zero. Startup/admission
now belongs to Work; actual mode is presented before awaiting previous sizing.
Source consumer18256 passes admission cancellation/re-entry and navigation;
source15116 watched refresh and43080 broad tree/restore/index/copy/cancellation
pass;25848 passes ordinary sizing/address/mutation/overflow. Final1.1.22
package/source/publication/independent/installed acceptance remains. S15 ACTIVE;
no S16 or other later-stage work.
The shared Everything engine was intermittently unresponsive and subsequently
answered the original native/source queries. Preserve it; no engine changes.

Latest authorization2026-11-05/spec0.58: continue S11 native Pinned/Frequent
correction -> S14 auxiliary-window/update-feedback implementation -> S15
current-pane disk analysis. Current source checkpoint: S11/S14 COMPLETE;
S15 ACTIVE. Native91140 verifies auxiliary/update workflows,102436 successful
transfer dismissal/adverse outcomes and103700 preview-host lifecycle. See the
2026-11-05 S14 reconciliation. Actual126032 verifies Frequent/readback/removal/privacy,
reconstruction/cold/warm launches and installed-list preservation after a failing
unchanged-publisher reproduction133840. See the2026-11-05 S11 verification.
1.1.21 source acceptance:171880 verifies watched branch coalescing, an actual
invalidation during a held scan/replacement, stable selection/status and compact
light/dark100/150% toggle states.163812 verifies actual first-row keyboard focus
on a never-switched private desktop; empty job/input desktop receipts match.
156464 passes the broad tree/restore/copy/cancellation workflow;170340 passes
ordinary sizing/address/overflow. Final package/publication/independent/installed
acceptance remains in S15; preserve running1.1.19 and normal updater ownership.
Newest S15 steering, received during1.1.20 publication: first-row focus on
analysis entry, unclipped expanders, targeted/coalesced background analysis
refresh with stable completed rows, and correct visible state for all bottom
toggles.1.1.20/e8f9038 is published; source/final package154064 and independent
retrieved consumer164632 pass. Next correction owns installed acceptance; no intermediate
installation request, second ACTIVE stage or S16 implementation.
Normal1.1.19/2339fd0 is published/retrieved/installed-verified. S15 stays ACTIVE
for the reported stale analysis-button state, noisy known-size measuring labels
and background refresh cancelling address editing. Preserve text/caret/focus;
qualify actual async listing and repeated writes before the correction release.
Correction source50836 and the complete1.1.20 candidate consumer pass actual
toolbar invocation, quiet refresh, row replacement and address/Enter behavior.
Final committed-source publication/independent/installed verification remains.
Clean-machine SDK capability cases pass absent/disabled/enabled Everything.
The resulting RAR app-local CRT loading correction and complete candidate
consumer162096 pass; final rebuilt/independent/installed delivery remains S15.
New Craft handoff consideration is docs/CRAFT-CORE-REVIEW.md, proposed S16
NOT STARTED; no newer core, installed Craft selection or MCP change is active.
User confirms pin/restart persistence; native removal/reconstruction is already
verified by126032. Do not request repetitive manual upstream pin/unpin checks.
Installed update/identity and pin preservation remain S15 delivery criteria.
Each predecessor closes complete source/integration acceptance; S15 owns one
combined normal release/independent sources+package/installed verification.
Earlier plan-only and individual-release wording below is historical. Do not
resume S12/S6/S7. User confirms an actual native pin survives app restart;
preserve it and qualify correction/update/removal through actual boundaries.
S15 uses Pathweft's current pane/style, selected Diskweft source, a Terminal-
adjacent toggle, progressive tree/Space used/descending order and exact restore.
The user additionally authorized Everything-first sizes, bounded RAM and SQLite
fallback cache persistence (CORE-20/21) in S15. The user subsequently authorized
enabling folder-size indexing on this machine; the exact background restart and
real SDK path passed. Preserve all other settings, scope, service and version.
Retain indexed coverage, traversal fallback and stable values on other machines.
No whole donor UI, new window/tab, endpoint app or MCP dependency. Read the
SPACE-01..05 contract and assessment; do not import unrelated donor features.
Latest direct addition: completed S14 owns TRANSFER-14, automatic dismissal/hide after
actual successful completion, preserving unsuccessful/active jobs, Undo and
arrival refresh. No completion delay, simulated click or premature cancellation.

Read `docs/SPECIFICATION.md` first. It is authoritative; the plan and this file
do not change its requirements or the user's standing instructions.

`docs/FEATURE-EQUIVALENCE.md` lists where each feature comes from (original, based on,
ported from, inherited from File Labs, runtime dependency) with its evidence; update its
row when a feature's origin changes.

Current authorization2026-11-04/spec0.52: implement S13 -> S9 -> S11 as one
combined release outcome. S13 is COMPLETE for assigned source/integration;
S9 is COMPLETE for assigned source/integration and S11 ACTIVE. Close complete
source/integration acceptance for each before advancing; S11 owns shared final
publication, independent package/source verification and actual installed update
for all three. No intermediate releases. S12/S6/S7 remain outside this request.
Preserve user data/running state; use existing hidden app-owned diagnostics and
the required source/dependency inventory and source acknowledgements. Earlier plan-only snapshots
below remain historical and do not revoke this authorization.
2026-11-05 checkpoint: normal1.1.18 at8191b559 is published, independently
retrieved/qualified and installed with10672 matching members, restarted main/
helper, readiness,22 routes and shortcut identity. User confirms working native
StartAllBack presentation, but pin/unpin/remove/restart remain unproven. Their
new JUMP-01 correction requires Explorer's actual Pinned/Frequent structure;
the old custom categories/tasks are still shipped. S11 stays ACTIVE for this
internal acceptance blocker and corrected qualification/delivery; no second
implementation stage is ACTIVE. S14 popup/update feedback remains outstanding.
Diskweft evaluation is documented in docs/DISKWEFT-INTEGRATION.md. The user
selects a current-pane analysis toggle beside Terminal with tree/Space used/
descending order and exact view restore, using Pathweft's style and current path.
No full donor UI, separate window/tab, endpoint app or MCP dependency. This is
evaluation only; no scanner import or new implementation stage is activated.
Latest delivery/assessment paragraphs supersede stale candidate-only snapshots.
The user explicitly chose full embedded Office navigation with its larger
runtime. Qualify the user-staged WordCraft/GridCraft/DeckCraft candidates under
PREVIEW-22; preserve full format/navigation acceptance and assess actual output.
Do not deploy new MCP/gate features; the user owns that support. Use borrowed
Craft source cores through minimal native DLL bridges in a small Pathweft-owned
worker; the user selected worker isolation for genuine crash recovery. Bundled
LibreOffice handles unsupported Office formats and failed/crashed Craft rendering.
Preserve current upstream behavior rather than inventing new Craft features.
CORE-18 live nested folder-size updates
are also assigned to current S13 by the user's latest request. Preserve source/MOTW,
disable macros/link updates and own the exact renderer process/profile lifetime.
PREVIEW-37 belongs to S13 after Office integration: Windowed is an external
floating window whose closure restores the same preview to the sidebar; PiP is a
compact corner overlay inside Pathweft that frees the column. Preserve current
renderer/media/model/navigation state and offer return from PiP to sidebar.
The user clarified that workload gates coordinate agent work/resources; borrowed
libraries do not require new Craft gate identities or end-user Coordinator/MCP.
The latest direct request adds compact native command/view icons (MENU-03) to
active S13 now. Preserve Pathweft's spacing; broader MENU-01/02 remain in S9.
Latest S13 UI corrections: sidebar version is removed; Update/What's new/Help/
Settings move beside the name (below at narrow widths), while Drop bin stays
below. About removes upstream author/promotion, retaining license notices and
actual integrations. Indented child toggles keep standard6-DIP row spacing.
Current source closure is recorded in the plan with native Office101788,
remaining formats117348, fallback108864, modes114112 and compact/header39948.
All Office runtime/notice members and corresponding-source staging match. S9
owns MENU-01/02/widget actions next; final combined release stays in S11.
S14 is newly planned, NOT STARTED: auxiliary-window design consistency and
immediate manual update-check feedback (WINDOW-01..03/UPDATE-02). Priority after
the combined delivery is S14 -> S12 -> S6 -> S7; do not activate it during S13.
S9 also owns search-widget Open containing folder with selection and actual
native Properties, including shortcuts themselves; retain keyboard eligibility.
Current S9 checkpoint: source/UI PID127940 passes grouped menus, routed Left/Right
navigation,100/150% themes, archive preview/rename/delete/extract and widget
file/folder/shortcut reveal plus exact Properties dispatch. Actual private-station
PID130144 also passes native clipboard Copy/Cut/Paste and real Shell Open.
Native diagnosis129196/23008 confirms the actual file/folder/shortcut sheets use
Windows' StubWindow32, so direct widget ownership was an over-specified test.
Successful Properties now dismisses search, passing the main window to Shell;
failure preserves search with a row error. PID23008 records matching targets,
unchanged WS_VISIBLE before/after hide and actual HWND destruction. Private
stations have no visible display surface; retain IsWindowVisible and station
flags separately and do not claim on-screen property-sheet rendering. The test
observer's GC callback failure is corrected with a static rooted delegate.
S9 source/integration closes with native128032: exact file/folder/shortcut
Properties are visible within a never-switched private WinSta0 desktop, survive
search hide and close; regular Delete completes and its exact recycled fixture
is restored/hash-verified for reviewed cleanup. Native122788 supplies real
Copy/Cut/Paste/Open and the full menu/archive/theme workflows; its later recycle
restore failure was a diagnosed noninteractive .NET test limitation. No product
behavior changed to evade it. Both owned jobs exit;128032 confirms the input
desktop unchanged and no host activation. S11 is now ACTIVE for JUMP-01/02 and
the shared final release. No host clipboard/dialog fallback.
S11 candidate1.1.18 passes actual delivered-assembly PID108292: all fourteen
specialist categories, Word64pages/workbook sheets/slides, actual primary-worker
exit/LibreOffice recovery and legacy PPT/ODP/VSD/VSDX, accepted native publisher,
plus existing media/model and real32/64 Shell boundaries. Source/native Jump List
PID126624 passes cold/warm launch and independent Windows recent readback.
The isolated package profile is flat under its verification root because the
native LibreOffice extension registry still has Win32 path-length limits; the
same runtime's short/lengthened profile diagnostic isolates that boundary.
Final committed package/source, normal release/retrieval and actual installed
update/pin/unpin/StartAllBack checks remain in ACTIVE S11. S14 is not started.
Installed1.1.17 remains untouched; no new commit or published release. Preserve current
build inputs, S11 corresponding-source staging and the active Word consumer's
old four logs. Clean spent trials through the installed helper.

Current plan-only revision: spec0.39 adds S13 (PREVIEW-21..36) for all fourteen
remaining specialist preview categories. Preserve existing stage IDs and follow
remaining priority S13 -> S9 -> S11 -> S12 -> S6 -> S7. Pathweft improvements
precede the final StartAllBack/Windows-search block; S7 still depends on S6 before
indexing changes. S13/S9/S11/S12/S7 are NOT STARTED; S6 remains BLOCKED/parked.
No stage is ACTIVE. This documentation request does not start implementation,
restart Sandbox, change live configuration or authorize another software release.
Future implementation stages own their release/delivery gates; S8 stays complete.

S8 COMPLETE through installed1.1.17 for PREVIEW-20/spec0.38. Normal release
501988468abc29d8826d3e661be24e1d8b631644, six assets, matching source/notices and
independently downloaded native/app workflows pass (PID202232; local167100).
Source194432 verifies actual editor Unicode/sandbox/formatting, RTL subtitles,
SDR/audio and paused/playing DV seeks/teardown; paired SDR/P5/P8.1/P8.4 pixels match.
Native173 verifies new FriBidi linkage,173 unchanged borrowed archives, group-empty
and mount release/no OOM. Qualified .2 cache31bd4b46 and original .1 are retained;
the dirty donor worktree is preserved. No other dependency candidates adopted.
The user updated/reopened; fresh desktop readback verifies all879 installed
members, restarted main161564/helper167740, helper readiness and22 route values.
Receipts installed117-via-updater.json and installed117-desktop.json are in
.local/evidence/2026-11-02-deps117. No ACTIVE stage, blocker or tracked deferral.
S12 remains NOT STARTED; do not resume postponed work automatically.
Both root cleanup b13e925a7126f7801d5a0d4a05b8d288 and installed diagnostic
cleanup f81e354c1f3c1658cae444d1cf8ea9f6 are applied without residuals. Task scratch
and all three outside-Temp native outputs are absent. Preserve dist/1.1.17,
active dependency caches and private audit. No desktop input, forced exit,
handler rewrite, Sandbox or second software release.

Previous S8 COMPLETE through installed1.1.16 for PREVIEW-19/spec0.37.
Normal release35f01f6, six assets, matching sources and independent delivered
native/app workflows PID149196 pass. Source151332 passes provider mapped/extended
and local/archive HTML with boundaries/preservation/cleanup intact. The user
updated and confirms the reported preview works. All878 installed members,
main134568/helper139436 readiness and22 desktop route values pass.
No stage is ACTIVE and no current S8 blocker/deferral remains. S12 stays
NOT STARTED and plan-only. No production change beyond HTML root identity.
Scratch root transaction9b8288ac6fbf8191907d32330e363a03 is applied without errors;
D:/Temp/pathweft-s8-delivery is absent. Preserve dist/1.1.16 and private evidence:
.local/evidence/2026-11-02-html116. No host input/Sandbox or cloud mutation.

Previous S8 COMPLETE through installed1.1.15 for PREVIEW-17/18/spec0.35.
Normal1.1.15 at85de43e is published; six assets,
matching sources and independently downloaded native/app workflows pass.
No stage is ACTIVE. Both complete features pass native
source acceptance PID143240: smart GLB/glTF trailing-hold trimming/full range,
plus sanitized isolated static HTML preview and scoped
local/archive resources. All878 installed members, main/helper restart/readiness
and22 actual desktop route values pass. No current S8 blocker/deferral remains.
Use current Huashu/Pathweft UI guidance and hidden diagnostics; no
desktop takeover, Sandbox or postponed-stage work. Exact native/browser/compiler
scratch: D:/Temp/pathweft-s8-delivery; register before creation and clean spent
outputs. Root cleanup0a36020d41ddd9f62cc84f5ba802568e is applied without residuals.
Preserve dist/1.1.15 and private evidence: .local/evidence/2026-11-02-preview115.

S12 Tresorit capability investigation is planned, NOT STARTED (spec0.36,
TRES-01..04). Assess supported API/client contracts before bounded REA and a
verified implementation proposal. This documentation request does not activate
an integration, change provider permissions or authorize cloud deletion.

Previous S8 COMPLETE through installed1.1.14 for UPDATE-01/PREVIEW-16/spec0.34.
The user updated/reopened; fresh desktop-context verification on2026-11-02 passes
all871 installed member hashes, reopened main132612/helper130388 ownership,
helper readiness and22 actual desktop route values. Normal1.1.14 is published at
1d20122f52768c2760dd1f552d37e19f07ca67b0. Source/native light/dark100/150 UI,
real media/model seeks/clock, download/hash/cancel and installer progress/error
checks pass. Six release asset digests, main/branch/tag readback, independent
retrieval and downloaded native32/64/app/media checks pass. Scope assessment has
no required consolidation. Installed parity is verified; private receipts are
installed114-via-updater.json and installed114-desktop.json in
.local/evidence/2026-11-01-update114. No remaining S8 blocker or deferral.
No desktop input, forced exit, handler rewrite, Sandbox or another release.
No ACTIVE stage; do not start postponed stages automatically. All task scratch D:/Temp/pathweft-s8-delivery
is removed; final cleanup transaction3c1f187466b43f8bb132e78beaa50935 is applied
with zero residuals. Preserve dist/1.1.14 and required private audit evidence.
Earlier1.1.13 checkpoint follows as history.

Previous S8 BLOCKED only on the installed1.1.13 updater readback for
SHELL-02/03, PREVIEW-15/spec0.33 and sidebar drive-label consistency.
Normal1.1.13 is published at26143f4b1dee768e587da6e13704005bbc71fede.
All six published asset digests/source tag match; the independently retrieved
package passes native32/64 routing/selection, real app-host and complete app/
media checks. Source SDR/audio/DV color and real Helium process boundary checks
pass as recorded below. Existing installed1.1.12 remains running; user-controlled
Settings > About > Check for updates/reopen is requested once. Do not force-close
it or replace active files. Exact next action: run the prepared read-only
.local/evidence/2026-11-01-folder1112/Invoke-InstalledDesktop113.ps1 after reopen;
check all release members, main/helper readiness and actual desktop route values.
This is the only remaining acceptance blocker; no tracked deferral/ACTIVE stage.
Reviewed task scratch cleanup passes with no residuals; preserve dist/1.1.13,
retained private verification evidence and the active pinned dependency cache.
Earlier ACTIVE checkpoint follows as history.

Current checkpoint: native folder selection and complete libmpv preview pass
hidden product qualification. The actual Helium process's controlled native
request returns S_OK and highlights the supplied file; this is a boundary replay,
not a desktop click. C:/D: display fallbacks pass. SDR/audio playback/seek/EOF,
Space autoplay, module/selection/shutdown teardown and source-bound DV P5/P8
GPU-frame comparisons pass. Candidate1.1.13 preparation uses build.ps1 and the
existing package checks plus delivered libmpv/native folder-selection coverage.
The full1.1.13 qualification candidate passes delivered native32/64/app/media
checks and member hashes. Remaining: committed final package, normal publication,
independent retrieval and installed/updater verification. No new stage or
deferral. Prior investigation follows.

Restarted HeliumPID109860 now sees both registered COM architectures. Its real
Show in folder request loads PathweftShell, CoCreateInstance returns S_OK and
ShellExecute launches Pathweft for Downloads successfully. User confirms working,
then explicitly requests downloaded-file highlighting too. The native handler
still passes only the folder; SHOpenFolderAndSelectItems returns E_ABORT. Resolve
that handoff through native integration, preserving Explorer/virtual/opt-out
behavior; do not silently mark complete. Folders now uses DriveRow.Label like
Drives for empty volume-label fallback; verify with the complete integrated fix.
The user subsequently says go ahead with libmpv: PREVIEW-15 is now authorized.
Use a pinned bundled native runtime and gpu-next/libplacebo child-window playback,
existing module toggle and themed controls; preserve actual media lifecycle and
qualify DV-to-SDR against the fork's real fixtures. No standalone player or Qt/
Kotlin frontend import. Complete the native selection handoff first, then the
complete media integration; one final release after all current criteria pass.
No other ACTIVE stage or tracked deferral. Previous blocked checkpoint follows.

Previous S8 BLOCKED: SHELL-02/03/spec0.31. Normal1.1.12 is published at363a266,
independently retrieved/qualified and installed through the user's updater.
All792 installed members, reopened main/helper ownership/readiness and actual
desktop-context22 registry values pass. SHELL-03's dynamic editor/recovery is
verified; SHELL-02's real Helium action is not. The user clarified that they
clicked Show in folder: REA observed SHOpenFolderAndSelectItems, not Folder/explore.
Enabling Folder/open produced REGDB_E_CLASSNOTREG in that caller. Disable only
that test row (already done); the original Windows Folder/open handler is restored
and the other routes remain enabled. Do not reenable the failed row blindly.
Helium, its fresh hidden child and the tool context cannot read the Pathweft
CLSID, while fresh desktop-context reads can. Cause of the split remains unknown;
do not call it stale COM, security policy, MSIX or an Opus defect without proof.
Read-only package-hive inspection returned access denied; do not bypass it.
Next necessary boundary check: after a normal, state-preserving Helium exit and
desktop relaunch, compare class visibility before retrying the real action.
The shared browser remains running; the supported Helium wrapper currently has
no explicit healthy-browser restart operation. Request that normal close/reopen
when the user returns; do not kill it or bypass its lifecycle gate. S8 remains
incomplete; no tracked deferral or other ACTIVE stage. REA is detached/released,
AppControl read-only gate released, exact scratch cleanup applied. Private
authenticated evidence is .local/evidence/2026-11-01-folder1112/helium-routing-final.json.
No new source fix/release, Sandbox, desktop takeover or postponed-stage work.
Historical S8 COMPLETE: CORE-16/17/spec0.28, normalv1.1.11 at76694a9.
General Open/Message/editor/archive, real native32/64 desktop activation,
non-system storage, cancelled-drag disposal and Change location pass source and
delivered-package checks. Independent retrieval passes; all792 installed hashes,
reopened mainPID63812/helperPID69224 ownership/readiness and desktop audit policy
pass. The shipping worker moved the real profile to D:, preserving settings and
cache/editor content; only the76-byte Roaming pointer remains. External diagnostic
and desktop Roaming views differed: final relocation/runtime verification used
the actual desktop context and their current pointers are reconciled. Preserve
the active app/profile. Exact abandoned-output and scratch cleanup pass; REA is
detached/released. No S8 blocker/deferral or ACTIVE stage. No Sandbox/desktop
takeover or S6/S7/S9/S11 implementation. Earlier checkpoints below are historical.

- S1-S4 are COMPLETE;
  Current S8 correction is COMPLETE under specification0.26/PREVIEW-13/14.
  Normal1.1.10 ataf82ca2 separates native-equivalent camera math from per-input
  draws. Camera/burst/preview/pressure and actual package/retrieved workflows pass;
  all792 installed hashes and reopened mainPID52824 pass; user reports fixed.
  Scratch cleanup passes. No current helper-owner/startup/stored wine opt-in is
  visible: preserve that state; do not claim fresh Win+E readiness or rewrite it.
  No ACTIVE stage or S8 blocker/deferral; no S9/S11/S6/S7 implementation.
  Current S8 extension is COMPLETE under specification0.24: PREVIEW-12 smooth
  native 3D/quality, CORE-14 vertical Settings, CORE-15 Help section tracking and
  JUMP-03 bounded S11 research. Delivered together as normal1.1.8 at64118e9;
  package/retrieved native and app workflows,792 installed hashes, reopened
  mainPID4748/helperPID37904 ownership/readiness and exact scratch cleanup pass.
  No ACTIVE stage, S8 blocker or tracked deferral. S11 implementation is NOT
  STARTED; no S6/S7/S9 work. Prior1.1.7 closure remains historical below.
  S4R is COMPLETE, authorized by the user's 2026-10-29 request to try bitplane/rars
  with the integration choice delegated. A plan does not
  authorize itself or intermediate product releases. S4U is now COMPLETE, authorized
  by approval of grayscale/lock icons and Ctrl+H with dot-name visibility; see
  FILEUI-01..03. Initial S5 acceptance closed at e478986. The user's continued
  comparison/implementation goal reopened S5 under TRANSFER-07; its finite
  findings inventory and affected acceptance are now verified COMPLETE.
  see `docs/verification/2026-10-29-s5.md` for the direct-write contract,
  measured performance limits and actual caller/preservation/recovery evidence.
  The user explicitly reprioritized S8 core delivery ahead of Windows search work.
  S8 is COMPLETE through v1.1.5: CORE-09..11 drive details/dynamic columns,
  PREVIEW-06..11, About, normal release/retrieval/installation and exact cleanup
  are verified. Prior S8 work is COMPLETE through v1.1.3,
  including the compact Ctrl+Alt+Space popup and clipped Settings action fix.
  The prior frame/search/editor/icon/sidebar work shipped in v1.1.1.
  S8 is COMPLETE through1.1.7. CORE-12/13 source, final package, normal six-asset
  publication, independent native/app retrieval, actual user-updater installation
  and exact cleanup pass at eeb5d40/tagv1.1.7. All792 installed members match;
  reopened mainPID12928/helperPID40692 and helper ownership/ready state pass.
  No S8 blocker, ACTIVE stage or tracked deferral. Do not resume S9/S6/S7 automatically.
  The user installed1.1.6 with
  the updater and confirms Explorer navigation / Win+E. Preserve their running
  app; installed1.1.6 and1.1.7 identity/hashes and agent readiness are verified. Keep the
  current external-tool registry-view discrepancy explicit; do not rewrite live
  registrations from that diagnostic view. The prepared read-only installed
  verifier is in .local/evidence/2026-10-31-cloud117/Verify-Installed.ps1.
  User external-folder-link testing waits for a real use case; keep prior hidden
  native evidence separate. S9 remains NOT STARTED.
  Previous checkpoint: S8 was BLOCKED on the user-controlled app exit required for the final
  installed 1.1.6 verification. The SHELL-01 correction is normally published at
  a7648b9 and independently retrieved/qualified; the running host copy remains
  1.1.5. Scratch cleanup passes. Resume the prepared installation when the user
  exits normally; do not force-close their work. S9 is not started. The prior drive and preview refinements are
  delivered and verified. No S6/S7 implementation is authorized.
  S6 is BLOCKED by this user-directed execution boundary,
  with investigation retained and no working patch; S7 remains NOT STARTED.
  S9 context-menu reorganization is planned, NOT STARTED (MENU-01..02).
  S11 native pinned/recent folder Jump Lists is planned, NOT STARTED (JUMP-01..02).
  Identify TeraCopy and derive adoption from REA
  evidence before transfer implementation.
- Keep one ACTIVE stage during authorized implementation. Reconcile complete
  features and actual integration evidence in the existing implementation plan.
- Reuse selected source components. Do not substitute standalone QuickLook or
  EverythingToolbar installations for internal source integration.
- Transfer design requires the installed `reverse-engineer-anything` (REA) skill
  on an identified TeraCopy artifact. Upstream transfer changes are context,
  never a substitute for the required investigation.
- Isolate settings, IPC, agent, shell, installer and updater identities from
  File Labs before application trials. This is S1 work, not completed setup.
- Use `scripts/Build-Development.ps1` for compilation and the adapted `build.ps1`
  for clean-source Pathweft release packaging; see `docs/RELEASE-USAGE.md`.
- Keep private traces, credentials and machine notes out of commits. `.local/`
  is ignored for machine-specific evidence.
- Preserve donor provenance/notices. Do not add dynamic plugin infrastructure
  without a current requirement. A build is not runtime/delivery verification.
- No intermediate product releases; final delivery belongs to S8.
- S8's authorized core release excludes unfinished S6/S7 integration; do not
  restart Sandbox or resume those stages automatically. The user explicitly
  stopped Sandbox work and directed final S8 release/host installation; use the
  completed real host lifecycle evidence and verify final delivered/installed
  packages. Review useful upstream
  changes before compiling. Implement optional Native appearance/accent settings
  under Appearance and opt-in shell routing under Windows integration.
- Prefer source/native SDK integration inside Pathweft. S8 promotes the S3 F3D
  prototype to the interactive viewer and archive tree under PREVIEW-06/07;
  native 7-Zip-backed browsing and rename/copy/cut/paste belong to S4.
- S6 targets Everything results inside the existing StartAllBack menu, allowing a
  version-bound native hook after REA evidence. Keep native category dividers with
  reduced Everything-backed subsets; See more results opens the full integrated
  view. Qualify Programs/Settings independently of filesystem indexing and route
  StartAllBack folder actions directly to Pathweft under SAB-06. S8 SHELL-01 owns
  Directory Opus-informed default-handler routing replacing the inherited timed
  Explorer-window takeover. S7 owns the user-requested long-term
  Everything filesystem migration and Outlook-preserving WSearch scope reduction.
  The user superseded service retirement; preserve explicit consumer/content/mail
  compatibility gaps and leave live indexing configuration unchanged during S6.
- Use Huashu design as a reference for new interfaces, aligned with the File Labs
  theme already in Pathweft. Run test windows hidden where possible; keep native
  physical focus/hotkey/shell claims separate from hidden rendered/action checks.
- S6 UI diagnostics may use the pinned project-local `winapp-sandbox` and
  `winapp-ui-automation` skills under `.agents/skills/`. Read their provenance and
  project routing in `.agents/skills/WINAPP-SOURCE.md` before use. WinApp is a
  development tool, not a product dependency or substitute for REA/native
  acceptance. Preserve explicit guest targeting and existing execution gates.
