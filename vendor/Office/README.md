# Bundled Office preview cores and fallback

Pinned WordCraft 0.21.0, GridCraft 0.20.0, DeckCraft 0.20.0, PhotoCraft 0.24.6,
VectorCraft 0.27.0, FigCraft 0.21.0 and PdfCraft 0.23.2 source-built DLLs run
inside Pathweft's private preview worker. No Craft GUI, CLI executable, installed
Office product, MCP or Coordinator is required. `runtime-manifest.json` records
source commits, exact native members/imports, ABI1 and font inputs. Its older
CLI/release hashes remain historical comparison provenance only. Qualification
status records the source/integration gate; combined delivered-package and
applicable installed-update checks belong to the release that ships them.

The minimal bridges live separately under native/office; donor lock pins remain
unchanged apart from the bridge package. PhotoCraft has one hash-bound source edit
(scripts/Apply-CraftSourcePatches.py, recorded as `sourcePatches` in the manifest):
its installed-font scan leaves out the Windows font service, which opens every
installed face a second time and added over a second to the first text of a
process. VectorCraft's bridge does the same through the donor's own setting. The
font folders and the registry still name the installed fonts.

VectorCraft is built with VECTORCRAFT_EMBED_FONTS=1 and VECTORCRAFT_PACKAGED=1.
Without them a desktop build reads its fonts from a folder beside the program, else
from the folder of the build itself, which exists only on the build machine.
Verify-CraftCorePaths.py rejects any core that names a build folder other than in
Rust source locations.

Word/Deck return native premultiplied RGBA. Grid's
native print painter produces an in-memory PDF display list rasterised with the
existing Windows PDF API inside the worker, with no converter process/PDF file.
The user selected this worker for real native crash recovery; one job/request
lifetime owns models, source snapshot, pipes and actual process exit.

`*-core-dependencies.json` describes the actual feature/Windows-target-selected
normal/build graphs: 197/146/112/382/353/219/160 packages respectively. These include build-time
packages, not an assertion that every package's code is linked. The older
`*-source-dependencies.json` contains full upstream workspace/CLI records only.
The isolated compiler is Rust 1.100.0 x86_64-pc-windows-msvc with Windows SDK
10.0.26100.0; the default host Rust toolchain is unchanged. To refresh the cores:

1. Update-CraftPins.py moves vendor/Craft/source-candidates.json to the newest
   stable releases; Prepare-CraftToolchain.ps1 installs the compiler.
2. Prepare-CraftCoreSources.py and Prepare-CraftFontSources.py, both with
   `--manifest vendor/Craft/source-candidates.json`, extract the pinned inputs.
3. For each core, `Build-CraftCore.ps1 -Phase Prepare` prints the cargo command,
   folder and environment; run it, then `-Phase Complete`, which rejects changed
   upstream lock records (Verify-CraftCoreLock.py) and build paths
   (Verify-CraftCorePaths.py) and writes the receipt. Pass
   `-Manifest vendor/Craft/source-candidates.json` to both: the default manifest
   holds the old pins until step 4.
4. Stage-CraftCandidate.py `--core-set sNNN-YYYYMMDD` adopts the builds into a new
   core set; point OfficeCoreRuntimeRoot in FileExplorer.csproj at it.
5. Collect-CraftCoreSources.py retains the selected crate sources and notices.
6. Run the preview scenarios with the scratch root moved away, as on any other
   machine, and compare text in bundled and in installed fonts with the old cores.

The release-pinned craft-fonts source revisions are recorded under each core's
`fonts` entry. Selected fonts are compiled into those DLLs; original
OFL/font/MIT/Apache notices are retained. `license-manifest.json` hashes all 1525
notices. Unchanged app-local VCRUNTIME140.dll comes from the official LibreOffice
MSI with the supplied Microsoft terms; other native imports are listed explicitly.

## Bundled LibreOffice recovery

The official LibreOffice26.2.7 Windows x64 MSI (source26.2.7.3,
commit08dfbf04dcac895fc3a8d30dbf5a00de1b9dda5e) is hash-checked and extracted as
data, never installed. `libreoffice-runtime-manifest.json` selects9124 members/
637027853 bytes: all format filters, native dependencies, private Python/UNO,
fonts, hyphenation and original LICENSE.html/license.txt/NOTICE are retained.
Interactive help/authoring assets, extra UI translations/icon themes and
spelling/thesaurus data are omitted with exact reasons/totals in the manifest.

Unsupported primary formats (including legacy PPT/ODP and Visio), failed imports,
failed renders and abnormal worker exit use this fallback once, after the old
owned process tree exits. Cancellation/input-policy rejection cannot start it.
The private headless pipe/profile avoids the system Office instance. Every load
is read-only, uses MacroExecutionMode=NEVER_EXECUTE, UpdateDocMode=NO_UPDATE and
abort-only interaction. Pathweft owns diagnostics/recovery; early crash dumps
cannot write into the installed program tree. Both-engine failures stay explicit.

`libreoffice-dependencies.json` records233 distributed PE import boundaries and
the official149-entry external-source download table plus build/patch recipe
hashes. That source table includes other platforms/build-only/omitted features;
it is not a falsely precise linked SBOM. The shipped original LICENSE.html
includes static third-party code terms. Complete official core/dictionaries
archives contain the matching recipes/download hashes; `make fetch` uses those
declared external inputs. Help/translation source packs are omitted because
those resource packs do not ship.

Stage-OfficeSources.ps1 verifies/stages complete donor/font archives,461 selected
Rust/Git dependency archives, the notices, selected graph/runtime/source manifests
and both complete fallback source packs. The matching Pathweft source contains
the bridges, worker and preparation/build/verification scripts. Do not substitute
selected source snippets or a release URL for the complete corresponding source.

## Selected dependency advisory review

The 2026-12-22 review queried OSV for all 633 crate identities in the seven
selected Windows normal/build graphs. One crate has open advisories: serde_json
1.0.154, in every core except VectorCraft, pinned by the newest upstream releases.

- [Stack overflow on nested RawValue](https://rustsec.org/advisories/RUSTSEC-2026-0650.html)
  and [unvalidated RawValue](https://rustsec.org/advisories/RUSTSEC-2026-0649.html)
  need the crate's `raw_value` feature. No workspace of those six cores enables it.
- [Non-UTF-8 error text for a boolean map key](https://rustsec.org/advisories/RUSTSEC-2026-0659.html)
  needs a map with boolean keys and affects only the error message.

A fault in any core ends the preview worker, not Pathweft. The ZIP advisories of
the previous cores no longer apply: every core now uses zip 9.1.0 or later, past
all the fixed versions. chrono 0.4.45 and Photo's ttf-parser 0.25.1 carry
unmaintained notices without a demonstrated vulnerability.

PhotoCraft's and VectorCraft's graphs now contain an HTTP client (ureq, through
the shared font store's optional downloads). The previews call no function that
uses it: the built libraries import no network API and contain no code of the
client or its TLS library. This is a review of these read-only previews, not of the
donor applications.

Selected registry archives match lock checksums; exact git/font sources and all
original terms are retained. Actual Windows x64 PE imports are OS/UCRT plus
bundled VCRUNTIME140. PE minimum OS metadata alone is not a
supported-Windows-version guarantee.

Extraction is additive to rendering ABI1: bounded strings with native locations,
continuations and explicit coverage/status. It does not retain a second full-text
document or provide OCR/indexing. Photo/Vector/Fig return editable text objects;
outlines, raster text, linked proxies and unsupported interpretation remain outside
coverage. PDF returns interpreted glyph/line geometry; Windows PDF remains the
default renderer. See native/office/README.md for per-core formats and limits.

The official [26.2.7 announcement](https://blog.documentfoundation.org/blog/2026/11/03/libreoffice-26-2-7/)
confirms Windows10+ and Python3.12.16. Its26.2 branch reaches end of life on
2026-11-30; qualify a supported26.8 successor before that maintenance boundary.
The [official advisories](https://www.libreoffice.org/security/) reviewed on
2026-11-04 list the applicable recent link/import fixes as addressed by26.2.5
or earlier; the selected26.2.7 contains those fixes. This is an advisory/pin
review, not a guarantee about all unknown parser faults or optional features.
