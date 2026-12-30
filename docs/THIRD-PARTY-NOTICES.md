# Distribution notices and corresponding source

Pathweft's combined QuickLook-derived application is GPL-3.0-or-later; see
COPYING-GPL-3.0.txt. Original File Labs code retains its MIT notice in LICENSE.
Original selected-source notices, hashes and revisions are under vendor/.
Those notices remain distributed with the application.

| Component | Version/source | Distribution material |
| --- | --- | --- |
| SysOptimizer selected performance/history/MCP policies | 6ddd104fe4fc3f990bc2a9b376e5795943541d49 | MIT copyright2026 Protagonist Labs; full terms and selected original sources under vendor/SysOptimizer in the application source archive. Adapted query/observation policy only; no standalone donor runtime, driver or MCP configuration ships. |
| Maintenance tweak donors (S47a) | Win11Debloat 516fe42, Sophia Script b9010fc, SophiApp a774d3a, WinUtil 2ef5e5d, Bloatynosy 489a9de, RemoveWindowsAI 793e458 (KalebGreek mirror), UnattendedWinstall 3414845 | MIT; each donor's full licence, selected original files and hashes under vendor/<donor> (source-manifest.json) in the application source archive. Individual registry values and scheduled-task paths reimplemented as typed journaled actions; no donor script ships or runs |
| Bulk Crap Uninstaller (S47b) | Klocman/Bulk-Crap-Uninstaller 30da609 | Apache-2.0; licence, NOTICE, cited original files and hashes under vendor/BulkCrapUninstaller (source-manifest.json) in the application source archive. Uninstaller sources, quiet switches, bulk ordering and leftover confidence scoring re-implemented in Pathweft code; no BCU binary, list control or rating service ships or runs |
| UniGetUI package-manager adapters (S138) | marticliment/UniGetUI 8890daef642417bcd19dfe3750a0d7fedd3197cd | MIT, Copyright (c) 2025 Martí Climent; licence and cited original files with SHA-256 under vendor/UniGetUI (source-manifest.json) in the application source archive. Command construction, table/JSON/feed parsing and exit-code classification for WinGet CLI, Scoop, Chocolatey, npm, pip, Cargo (source builds), .NET Tool, PowerShell 5 and PowerShell 7 adapted into Pathweft's Packages/*.cs; no UniGetUI UI, settings, telemetry or elevator ships |
| Store app ratings (S47b) | Win11Debloat 516fe42 (Config/Apps.json), Bloatynosy 489a9de (Data/AppRules.ini) | MIT; files and hashes under the same vendor/<donor> pins. Ratings reviewed into Pathweft's guidance catalog as descriptive advice; removal stays an explicit user choice |
| Security check and hardening donors (S47c) | HardeningKitty da09760 (scipag), Harden Windows Security abe25f9 (HotCakeX) | MIT; licences, the unchanged HardeningKitty machine finding list (embedded, evaluated read-only) and the cited Harden Windows Security files with hashes under vendor/HardeningKitty and vendor/HardenWindowsSecurity (source-manifest.json) in the application source archive. Hardening values reimplemented as typed journaled tweaks; no donor script ships or runs |
| File Labs | imported a8d5a5c, selected fixes through 9bfbbce | Original MIT LICENSE; Pathweft source/tag and upstream history |
| EverythingToolbar | a4379f181ea8e9b4d3ff8b0e5178d8d39491830c | MIT, vendor/EverythingToolbar/NOTICES.txt |
| Pathweft index service | native/pathweft-index 0.1.0 (services\file_index\pathweft-indexd.exe, services\file_index\pwindex.exe) | GPL-3.0-or-later Pathweft source with its Cargo.lock in the application source archive; linked crates aho-corasick 1.1.5, itoa 1.0.19, memchr 2.8.3, regex 1.13.2, regex-automata 0.4.19, regex-syntax 0.8.12, serde/serde_core 1.0.230, serde_json 1.0.154 and zmij 1.0.23, and in pathweft-indexd.exe rusqlite 0.41.1, libsqlite3-sys 0.39.1, bitflags 2.13.2, fallible-iterator 0.3.0, fallible-streaming-iterator 0.1.9 and smallvec 1.16.6, under their MIT terms; SQLite 3.54.1 (public domain) compiled in for the content index; full texts in services\file_index\THIRD-PARTY-LICENSES.txt |
| Pathweft network monitor service | native/pathweft-network 0.1.0 (services\network\pathweft-netd.exe) | GPL-3.0-or-later Pathweft source with its Cargo.lock in the application source archive; linked crates rusqlite 0.41.1, libsqlite3-sys 0.39.1, bitflags 2.13.2, fallible-iterator 0.3.0, fallible-streaming-iterator 0.1.9, hashbrown 0.17.2, hashlink 0.12.2, itoa 1.0.19, memchr 2.8.3, serde/serde_core 1.0.230, serde_json 1.0.154, smallvec 1.16.6, windows-link 0.2.1, windows-sys 0.61.2 and zmij 1.0.23 under their MIT terms, and foldhash 0.2.0 under the Zlib licence; SQLite 3.54.1 (public domain) compiled in for the store; full texts in services\network\THIRD-PARTY-LICENSES.txt |
| Pathweft ambient light engine (AMB-10) | native/pathweft-lights 0.1.0 (services\lights\pathweft-lights.exe) | GPL-3.0-or-later Pathweft source with its Cargo.lock in the application source archive. Capture shader, sampling, light drivers and light map after https://github.com/Darkaxt/OpenRGB-Ambient (after https://github.com/krojew/OpenRGB-Ambient, GPL-3.0) and https://github.com/Darkaxt/OpenRGB (after https://github.com/CalcProgrammer1/OpenRGB, GPL-2.0-or-later); warm screen after https://github.com/Tyrrrz/LightBulb (MIT). Linked crates and their full texts in services\lights\THIRD-PARTY-LICENSES.txt |
| Lenovo Legion Toolkit (LN-01..LN-10) | https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit ab16eb1b, the continuation of https://github.com/BartoszCichecki/LenovoLegionToolkit | GPL-3.0; its Lenovo firmware interface (power modes, Custom presets, device switches, keyboard lighting) ported to native/pathweft-hardware/Laptop and Thermals/DisplayActions.cs |
| JDownloader 2 (DL-12, DL-13, DL-14, DL-17) | https://jdownloader.org (https://svn.jdownloader.org/), as of 2026-12-22 | GPL-3.0; link parser, crawler rules, container formats, host plugins and TorBox handling rewritten in Rust and, for the host files, in JavaScript (native/pathweft-downloads/hosts) under native/pathweft-downloads/src/resolver, torbox.rs and server.rs; each file names its source |
| OpenRGB (AMB-01), LightBulb (AMB-04) | https://github.com/CalcProgrammer1/OpenRGB, https://github.com/Tyrrrz/LightBulb | GPL-2.0-or-later, MIT; the programs are not included: Pathweft drives a running OpenRGB-Ambient plugin over its local pipe, or its own engine (the row above) |
| EDAmbilight (AMB-41) | https://github.com/leandor70/EDAmbilight v1.2.0, web/preview.html with its script, style and fonts | MIT; Stefano Indraccolo; LICENSE and the hashes and changes (provenance.json) beside it in vendor\EDAmbilight. The fonts Orbitron and Rajdhani are under the SIL Open Font License 1.1, Material Symbols under Apache-2.0 |
| rquickjs 0.11.0 with QuickJS-NG, include_dir 0.7.4 (HOST-01) | https://github.com/DelSkayn/rquickjs, https://github.com/quickjs-ng/quickjs, https://github.com/Michael-F-Bryan/include_dir | MIT; built into services\downloads\pathweft-downloadd.exe |
| aria2-rust (DL-01) | https://github.com/balovess/aria2_rust 2fc9ecef50 (0.3.15) | GPL-3.0-or-later; four crates (aria2, aria2-core, aria2-protocol, aria2-rpc) and LICENSE vendored under native/pathweft-downloads/vendor/aria2-rust/ and built into services\downloads\pathweft-downloadd.exe; Pathweft changes tracked in PATHWEFT-CHANGES.md |
| Network view data (NET-39, NET-40, NET-43) | DB-IP IP to Country Lite 2026-12; Natural Earth admin-0 1:50m; famfamfam-flags 1.0.0; IEEE MA-L/MA-M/MA-S listings of 2026-12-05 | DB-IP: CC BY 4.0, "IP Geolocation by DB-IP (https://db-ip.com)" shown in Help; Natural Earth and famfamfam flags: public domain; IEEE: public registry listings. Embedded in Pathweft.exe; notices in vendor/NetworkData/NOTICES.txt, sources, hashes and the generator (scripts/build-network-data.py) in the application source |
| blend-viewer Rust crates (PREVIEW-46) | alexngai/blend-viewer 300017a57b8344663e3986dea9da1940063afa7e: blend-dna, blend-scene, blend-eval (native/pathweft-blend/vendor), built into Blend\pathweft-blend.exe | MIT OR Apache-2.0, copyright blend-view contributors; LICENSE-MIT and LICENSE-APACHE beside the converter (Blend\LICENSE-MIT.txt, Blend\LICENSE-APACHE.txt) and in native/pathweft-blend/vendor; crates unchanged, see vendor/UPSTREAM.md |
| Diskweft selected scanner source | 82ac41c9a74f3cd0ee6ae44c6bdeb0c7328eb980 | MIT, Protagonist Labs copyright and complete terms in vendor/Diskweft/NOTICES.txt; selected original file hashes and adapted Pathweft source in the application source archive. No standalone Diskweft app ships |
| PowerToys selected file tools (PowerRename, File Locksmith, Registry Preview, New+, Image Resizer, Text Extractor) | 2d817b0a3a7e16cce7f66820932d91a86c863cc7 | MIT, Microsoft Corporation copyright, plus the Brice Lambson (Image Resizer) and Chris Davis (SmartRename) notices, complete terms in vendor/PowerToys/NOTICES.txt; selected original file hashes in vendor/PowerToys/source-manifest.json and the managed ports (Tools/*.cs) in the application source archive. No PowerToys runner, settings, shell extension or native module ships |
| calibre MOBI/KF8 reading (EBOOK-01) | kovidgoyal/calibre 8f8119ef2d4fb902540022b7a8b0bcb7080c85a7 | GPL-3.0; licence, COPYRIGHT, NOTICES.txt and the selected original files with SHA-256 under vendor/Calibre (source-manifest.json) in the application source archive. Adapted into Preview/Ebook/MobiReader.cs with its attribution header; calibre itself does not ship or run |
| WuMgr Windows Update manager (S165, #48) | Darkaxt/wumgr 9817508de95dca55f1c442676741a69dcbf27552 (maintained fork of DavidXanatos/wumgr) | GPL-3.0; licence, NOTICES.txt and the cited original files with SHA-256 under vendor/WuMgr (source-manifest.json) in the application source archive. Search criteria, update re-finding, Microsoft Update registration, wusa removal, history reading and the HRESULT message table rebuilt in WindowsUpdate/*.cs; no WuMgr UI, settings, task or service ships or runs |
| QuickLook selected viewers | 2ec219aa18416c6e3b89d6aad3d82d10610f917f | Selected file GPL headers plus Common MIT notice; full adapted source and original references |
| 7-Zip | 26.05 | LGPL/BSD/unRAR terms under SevenZip/ and vendor/SevenZip; full matching source archive |
| SharpSevenZip | 2.0.130-pathweft.1, upstream 9b2379b | LGPL-3.0-or-later; full original source, reviewed empty-directory.patch and reproduction scripts |
| rars / Pathweft bridge | 0.13.0 / f7098c7 | Apache-2.0 donor, GPL-3.0-or-later bridge; Cargo.lock, native source and vendored locked dependencies |
| F3D and linked runtime dependencies | 4.0.0 / b72c7b5 | BSD-3-Clause core; all supplied dependency licenses under F3D/licenses; matching source/build recipes |
| FFmpeg / OpenH264 in F3D's runtime | 9.0.1 / 2.6.0 | Actual avcodec configuration reports LGPL-2.1-or-later and libopenh264; full source archives and matching superbuild configure/patch recipes |
| MPV / media FFmpeg / libplacebo | e471496c56 / 9a861e9687 / 285d1cc8af | Darkaxt/vlc redesign-v1.1.1 source baseline with Pathweft's isolated FriBidi refresh; GPL/version3 linked media build. MPV/licenses contains verified linked-library notices; vendor/MPV identifies every source/hash; corresponding dependency source includes the native build/patch/SDK recipes. Separate from F3D's FFmpeg |
| FriBidi in libmpv/libass | 1.0.18 | LGPL-2.1-or-later; exact source/license and isolated Pathweft refresh recipe accompany the native runtime. Other media source revisions retain the donor baseline |
| Marked in the editor | 18.1.2 / 5beecae42b | MIT, vendor/Marked/LICENSE.md; verified npm bundle plus complete pinned Git source in the dependency archive |
| Markdig | 1.5.0 | BSD-2-Clause, vendor/Markdig |
| ZstdSharp.Port | 0.8.6 | MIT, Oleg Stepanischev; Zstandard in .NET for compressed game files (https://github.com/oleg-st/ZstdSharp) |
| rom-properties | 2.9, ported source | GPL-2.0-or-later, David Korth; the readers under Games/ (https://github.com/GerbilSoft/rom-properties) |
| System.IO.Hashing | 10.0.14 | MIT, Microsoft .NET runtime source/license |
| Performance ETW support | Microsoft.Diagnostics.Tracing.TraceEvent4.0.0; NETCore.Client0.2.661903; Logging.Abstractions8.0.3; DependencyInjection.Abstractions8.0.2 | Microsoft/.NET Foundation MIT notices under vendor/Performance. Exact original packages, pinned full upstream sources and selected graph accompany the dependency-source release. Windows PDH/GetSystemTimes/DXGI/ETW are OS APIs; no separately installed monitoring service is required. Framework-forwarded TypeExtensions4.7.0 resolves through the installed .NET10 runtime |
| WebView2 SDK | 1.0.4314.35 | Microsoft SDK terms; installed Evergreen runtime is a separate Windows dependency |
| Monaco editor | Vendored snapshot, exact shipped hashes in release-manifest.json | Editor/vs and its supplied MIT license/notices |
| .NET Desktop runtime | 10.0 (x64) | Not redistributed: Pathweft is framework-dependent and Setup installs Microsoft's own runtime installer when it is missing |
| Specialist managed parsers | Exact source/package/native assets in vendor/Specialists/source-manifest.json and vendor/Specialists/runtime-manifest.json | CsvHelper (Apache-2.0 choice), ELFSharp/LiteDB/MimeKit/BouncyCastle/Prefetch/ApkReader/managed MediaInfo/RtfPipe (MIT), OpenMcdf (MPL-2.0), Serilog/SQLitePCLRaw (Apache-2.0), Microsoft.Data.Sqlite (MIT). Original full license texts under vendor/Specialists/licenses; full source and original package archives accompany the dependency-source release |
| Native MediaInfo | Official signed26.10 DLL; vendor/Specialists/mediainfo-runtime.json | MediaInfoLib BSD-2-Clause, ZenLib/zlib permissive notices under licenses/MediaInfo. Official all-inclusive source and original Windows DLL package accompany the dependency-source release. No installer or Shell extension is used |
| Embedded document cores | WordCraft 0.21.0 / GridCraft 0.20.0 / DeckCraft 0.20.0 / PhotoCraft 0.24.6 / VectorCraft 0.27.0 / FigCraft 0.21.0 / PdfCraft 0.23.2; exact source/native/font pins and ABI under vendor/Office | Source-built DLLs/minimal Pathweft bridges in an owned worker; MIT/Apache-2.0, original font/OFL and Rust dependency notices under Office/licenses. Complete donor/font archives, selected core graphs and 461 dependency archives accompany corresponding sources. No Craft CLI/GUI/MCP ships; qualification status blocks final packaging until acceptance passes |
| LibreOffice fallback | Official 26.8.4 Windows x64 / source 26.8.4.1; selected 9,069-member runtime, MSI and source hashes in vendor/Office/libreoffice-source.json | Original MPL-2.0/LGPLv3+ and third-party terms in Office/LibreOffice/LICENSE.html, license.txt and NOTICE; complete official core/dictionaries source packs contain external build/patch/download recipes. Dependency manifest preserves full source table/actual PE imports without claiming all platform/build inputs are linked. Private Python/UNO and original Microsoft app-local redistributable terms are supplied; no system installation/registration |

OpenMcdf is unmodified; its complete MPL-covered source is supplied. Recipients
may obtain and modify that source under MPL-2.0. RtfPipe's NuGet artifact omits an
exact repository revision; the recorded build-era source snapshot is explicitly
qualified as uncertain rather than an asserted byte-for-byte source identity.
The exact original NuGet artifact and MIT source/license are retained. ApkReader's
source archive omits a license file, but its shipped NuGet metadata explicitly
declares MIT and authors Soar360 QL-Win; both the declaration and standard terms
are preserved. No additional license is inferred for omitted donor services.

The Craft donors' MIT/Apache terms do not replace their dependencies' terms.
Selected `imbl`/`imbl-sized-chunks` retain MPL-2.0+ notices and complete source;
bundled fonts retain their OFL/Ubuntu-font terms, and the selected JPEG encoder
retains its IJG notice. The exact selected graphs and1055 original notice files
are supplied under Office/. Corresponding sources include all selected registry/
Git archives and complete donor/font inputs, including unmodified MPL-covered files.

The matching normal release provides Pathweft-VERSION-source.zip and
Pathweft-VERSION-dependency-sources.zip alongside the binaries and checksums.
The dependency archive includes complete pinned 7-Zip, SharpSevenZip, F3D,
FFmpeg/OpenH264 sources, MPV's linked dependency/build-source closure and the native Rust dependency graph. Source acquisition and
build recipes are reviewable scripts in scripts/. The included F3D superbuild
revision 2aada7d4c6a1dff3f2288008031e8a31ffc0428f, from before the SDK release,
contains the matching FFmpeg shared-library/OpenH264 configure and Windows patch
recipes. The recipes inside F3D's own older workflow use a different codec build;
do not use those to describe the bundled runtime. Its actual native metadata is
checked directly during packaged verification. Keep OpenH264's supplied notices.
The interop source must receive vendor/SharpSevenZip/empty-directory.patch before
building 2.0.130-pathweft.1. Keep all original third-party notices.

For offline native Rust rebuilding, copy rust-vendor/ beside native/pathweft-rars,
put cargo-config.toml at that project's .cargo/config.toml, and change its directory
entry to that copied rust-vendor directory. Use the pinned toolchain and lockfile.
The bridge, application and replacement shared libraries are not signature-locked.

.NET runtime source/licenses: https://github.com/dotnet/runtime/tree/v10.0.14
Windows Desktop source/licenses: https://github.com/dotnet/wpf/tree/v10.0.14
WebView2 terms: https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4314.35

## Light kind miniatures

- **Source**: Generated device miniatures from `Darkaxt/OpenRGB-Ambient` (`61e5113`, `assets/office/devices/*.png`), resized to 192 px and stored by kind under `Ambient/kinds/`. `lamp.png` was generated for Pathweft in the same look.
