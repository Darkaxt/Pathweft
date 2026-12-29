# Releasing Pathweft

How a release is made and checked, and the traps that have cost a build before. Status is in the GitHub issues (milestone "Implementation plan"); this file holds none.

## Order

1. **Source complete:** code, checks, Help, `whatsnew.txt`, `docs/releases/<version>.md`, the requirement documents and the `<Version>` in `FileExplorer.csproj`, all committed. Every user-facing change updates Help in the same release.
2. **Private scan** of the outgoing commits. It must exit 0 and say a plausible number of lines read; 0 lines read means it checked nothing.
3. **Audit** of the source. Only cheap checks (debug build, scenarios, unit tests) run beside it. Fix rounds go back as source, without a release build.
4. After AUTHORIZE: **build the changed native services** and keep their release folders with a `source.json`; services whose source is unchanged are reused, so that an update does not restart them.
5. **Debug build and scenarios**, then look at the rendered pictures: contrast, cut-off text, position. Defects have passed every check and were seen only there.
6. Merge into the release branch, prepare the build ticket from the final commit, **publish** and build the packaged-checks probe.
7. **Package** (`build.ps1` with the prebuilt publish), verify the corresponding sources, run `scripts/Invoke-S8PackageChecks.ps1`.
8. Private scan again, this time with the source zip.
9. **Push, tag, create the GitHub release**, then compare every asset's digest with `SHA256SUMS.txt`.
10. Write `docs/verification/<date>-<stage>-release.md`, push it, close the build ticket and the issues with their evidence, and remove the scratch, the older `dist` folder and superseded service folders.

Pushing `native/pathweft-downloads/hosts` to main is a deployment by itself: installed copies fetch it with Update hosts. Audit first.

## Building and packaging

- The publish's ProductVersion carries the commit. Any later commit, even one that changes only a check, forces a new publish: land every fix first.
- Run the packaged-checks probe beside the debug build when a stage changes something it counts (Settings cards, MCP tools): found after the publish, a stale count costs the whole build again.
- The version in the project file must be raised in the stage's commit; packaging refuses otherwise.
- Never edit or merge pinned source while a gated build of that folder is queued or running. Another worktree is fine.
- Product code must not use a member that lies inside `#if DEBUG`: the debug build and the scenarios pass and the publish fails.
- Packaging refuses a dirty working tree and an existing `dist/<version>`. After a correction remove the unpublished folder first.
- The light update is built against the last published `release-manifest.json` files; add each new one to that folder.
- A changed native lock file needs `Reuse-ReleaseSources.ps1 -RefreshRust`. A new entry in the specialist manifest also needs its source zip, its package and the source pins.
- "packaged-checks" in the build step is only the probe's build. The package passes when the check script exits 0 and its log holds no `"passed": false`.
- A data resource with dots in its name needs `WithCulture="false"`, or MSBuild takes the middle part for a language.

## Build tickets

- A correction keeps the requirement texts and IDs byte-identical, so they are read from a fixed commit of the specification; changed facts go into the reconciliation text.
- A failure found outside the gate is recorded with `build-fail` on the check that passed, then corrected. `--failed-attempt` takes the workflow id, not the attempt number, and attempt numbers rise: read them from `build-status`.
- After three corrections of a check, or when an attempt was cancelled, close the ticket with evidence and renew it. A renewal needs changed pinned source and keeps the stage's requirement list; scope added since goes into the reconciliation text and the specification. Never rename a stage to get around a refusal.
- A project with an uncorrected failure gets no other ticket until that one is corrected or closed.

## Changes that also need another file

| Change | Also |
| --- | --- |
| A Settings page or card, a control on a page | `tests/PackagedChecks`, the control list in `SettingsVerification.cs`, the reset card's key list |
| An MCP tool | `tests/PackagedChecks/Performance131.cs`, `PerformanceAnalysisVerification.cs` |
| Toolbar rules | the packaged checks Performance131 and Maintenance134 |
| Preview code | the appearance-preview scenario; `existing` does not cover it |
| Index code | the indexed-sizes, index-service and content-index scenarios |
| A new Windows build | `maxBuild` in `MaintenanceGuidance.json`; above it every row says "Not assessed" |
| The installer | `scripts/Invoke-UpdateProgressChecks.ps1` with a new run root and two different builds of the downloads service (`-DownloadsService` this release's, `-PreviousDownloadsService` an earlier one); Inno's `{ }` comments end at the first `}` |

## Scenarios

- Never on a PC in use: `performance-analysis`, `maintenance`, `menus`, `menus-ui`, the S4 archive scenario, content-live. They write system state, use the clipboard or need a private window station. They run in a Windows Sandbox.
- `network` runs in a Windows Sandbox too, not on a PC in use: beside it, programs with many graphics surfaces in one window stop answering for seconds (#731). A desktop of its own does not help. It passes in the Sandbox.
- A scenario stops at its first failure unless its parts are wrapped in `EveryPart`: one failure can hide unrun checks.
- Timing checks (menus, slow drives, downloads with byte limits, the fake index) fail beside other load, or when the scratch drive is held by other programs. Run them again alone before judging.
- `full` and `content-index` need the private inputs of the main checkout; a worktree has none.
- Build a view in a check also the way the app builds it. A view that was only given fakes has crashed in the installed app after 143 passing checks.
- A fake answers with the real service's formats and realistic amounts. Compare it with one real public sample.
- When a number on the screen is wrong, ask the service for its raw answer first.
- `PreviewMouseLeftButtonDown`, `MouseRightButtonUp` and `MouseDoubleClick` are direct events: raise `PreviewMouseDown` or `MouseUp`. `TextBlock.Text` is empty when the content is a hyperlink.
- Pictures of a passing scenario go with its folder unless a capture folder is given. Capture a whole window: a part of it has a transparent background.

## Windows Sandbox

- Write JSON and configuration files with a JSON writer, not a heredoc. PowerShell there is 5.1.
- Install StartAllBack as the signed-in user, not as System: as System it restarts Explorer in session 0 and the guest's desktop is lost.
- Keep databases and Recycle Bin work on the guest's own disk; on the mapped folder a delete raises a warning nobody sees.
- Windows Update is blocked in the image by policy; a guest test removes that policy first.
- Test connectivity by address and with retries. End helper processes by their exact id before cleaning.

## Files

Line endings differ per file and some files are mixed (`git ls-files --eol`). Git Bash's `sed -i` strips CR from the whole file. Edit such files with a tool that keeps the bytes.

## Diagnosing

- A hung app or check is read from outside: a trace of the process, then its threads and the async operations in its heap. A hung native service: `cdb -pv` with its symbols, and ask its local interface which calls still answer.
- A preview that stays at "Still loading" writes its steps to `preview-timing.log` in the settings folder; folder openings that do nothing write to `handoff.log`; freezes of the window to `hangs.log`.
