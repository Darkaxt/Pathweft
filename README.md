# Pathweft

**Browse. Find. Preview. Move. And see what your PC is doing.**

Pathweft is a native WPF file manager for Windows 11. It started as a fork of
[File Labs](https://github.com/limburatorul/file-labs) and has grown into one
place for files, search, previews, archives and transfers, plus a Network view,
system analysis and maintenance pages that answer "what is my PC doing, and
why?". It supports single and split folder views and keeps one shared transfer
queue.

Installer and portable packages, with matching source, dependency notices and
checksums, are on [Pathweft releases](https://github.com/Darkaxt/Pathweft/releases).
What changed in each version is in [What's new](whatsnew.txt). Inherited File
Labs releases are separate products.

![Traffic Monitor](docs/images/readme/traffic-monitor.png)

## Files

- **Search.** The pane's address field tries paths first, then searches the
  folder; This PC searches the whole index. Pathweft's own index service
  (installed and updated by setup) also feeds the Start menu's search. Pathweft
  does not change the Windows Search service or its indexing.
- **Previews.** The side pane and Space preview show pictures, video and audio,
  documents, eBooks (EPUB, FB2, MOBI, AZW3) as native pages, 3D models and
  Blender files, and archives as expandable trees without extracting them. A
  picture can be detached into its own window while the arrows keep browsing.
- **Archives.** ZIP, 7z and TAR are browsed and edited natively with the same
  rename, copy, cut and paste as folders. Eligible RAR variants are read and
  edited through the embedded Rust library; the rest stay read-only and say
  why. No 7-Zip or WinRAR install is needed.
- **Transfers.** One queue owns conflicts, cancellation, verification and
  progress for every copy and move.
- **Folders.** Folder sizes and a content column, sort orders carried into
  subfolders, Ctrl+P for split panes, Ctrl+H for hidden files. This PC shows
  capacity, file system, network targets, USB link speeds and drive health.

## Network view

GlassWire's features, rebuilt in Pathweft's own look and fed by Pathweft's
network monitor service. The widgets along the bottom are also the tabs.

- **Traffic Monitor**: traffic over time per app, with pins, hovers, events and
  a world map of where connections go.
- **Protect**: per-app In and Out pills for Windows Firewall. Block adds
  Pathweft's block rule; Allow removes it, or adds Pathweft's allow rule when
  Windows Firewall blocks the app by default. A rules report shows owners,
  duplicates, missing programs and overridden allows.
- **Control D** (optional, off by default): every DNS decision your Control D
  profile made, with the reason and the app that asked. Each decision is a
  pill: Allow, Block, Edit rule or Remove rule, read back from Control D.
- **Network Scanner**: the devices on your network.

![Protect](docs/images/readme/protect.png)

![Control D](docs/images/readme/controld.png)

## System analysis

CPU, memory, GPU and disk pages in real units, with history graphs, top apps,
what caused a spike, boot times and an operation history.

![CPU page](docs/images/readme/cpu.png)

## Maintenance

- **Windows apps**: one package manager over WinGet and the other sources,
  with updates, installs and uninstalls through Pathweft's own administrator
  session (one approval, not a UAC prompt per package). Your own forks are
  recognised and never overwritten by an upstream package.
- **Windows Update**: available and installed updates, hiding, modes and
  policies, an offline scan and manual downloads.
- **Startup**: every startup source, with clean-up and restore.
- **Services** and a **security check** that explains why each setting is
  recommended.

## Start menu

An optional Start menu of Pathweft's own: All Programs, jump lists, pins,
power menu and a search over the index, ordered by what you use. Ctrl+Alt+Space
opens its search.

## Agents (MCP)

`Pathweft.exe --performance-mcp` is an MCP server for AI agents: CPU, memory,
disk, network, maintenance, folder sizes and index search. Two tools can ask for
changes (a Control D rule, an app's firewall block); each one opens Pathweft's
review window and nothing changes until you press Apply. See
[Performance MCP](docs/PERFORMANCE-MCP.md).

## Settings

Settings > Appearance offers Original or Native, following Windows light/dark
and accent or explicit choices. Settings > Windows integration owns opt-in
folder routing and Win+E. New features that change behaviour ship turned off.

Folder routing covers normal Shell verbs and shortcuts. Explicit Explorer
launches, virtual Shell locations and common Open/Save dialogs remain Windows
surfaces. Pathweft's own `/select` command selects an item; direct
`SHOpenFolderAndSelectItems` is not supported. See [usage](docs/RELEASE-USAGE.md).

## Development and evidence

Windows, PowerShell 7, Git and the .NET SDK selected by `global.json` are
required; the Rust toolchain builds the native services. The application targets
.NET 10; self-contained packaging includes its desktop runtime. The optional F4
editor requires WebView2 Evergreen.

```powershell
pwsh -NoProfile -File scripts/Build-Development.ps1 -ScratchRoot D:/Temp/pathweft-development-build
```

Use app-owned hidden diagnostics for UI verification, without activating the
user's windows or synthesizing desktop input. The screenshots above come from
those diagnostics with test data.

- [Authoritative specification](docs/SPECIFICATION.md)
- [Stage plan and reconciliation](docs/IMPLEMENTATION-PLAN.md)
- [Development and packaging](docs/DEVELOPMENT.md)
- [Network monitor](docs/NETWORK-MONITOR.md)
- [S8 delivery contract](docs/S8-DELIVERY.md)
- [Preview modules](docs/PREVIEW-MODULES.md)
- [Archive capabilities](docs/ARCHIVES.md)
- [Transfer evidence and measured limits](docs/verification/2026-10-29-s5.md)

## Provenance and licensing

File Labs was imported at `a8d5a5ca81ab4b70d26e293e69b9cc402baa77b6`;
selected fixes through `9bfbbce` are included. Donor/dependency
revisions and notices remain under `vendor/`.

Inherited source retains its [MIT notice](LICENSE). Imported QuickLook source, and MOBI/AZW3 reading adapted from calibre
(vendor/Calibre), make the combined application [GPL-3.0-or-later](COPYING-GPL-3.0.txt).
Dependencies retain their terms; see [distribution notices](docs/THIRD-PARTY-NOTICES.md).
Final delivery must include matching application/dependency source, checksums
and accurate signing status alongside the installer and portable package.
