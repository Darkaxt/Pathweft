# What Pathweft takes from JDownloader (DL-12)

Owner (2026-12-21): "review JDownloader and extend aria2c support with JDownloader main capabilities (mainly related to resolution, not necesarily credentials or any other bloatware, although I believe that JDownloader has Torbox integration which we could leverage)".

Read: JDownloader 2 (https://jdownloader.org; source at https://svn.jdownloader.org/), the state of 2026-12-22, by source reading. Paths are below `src/` of its trunk; the page parser is in its browser project. TorBox's own API description (https://api.torbox.app/openapi.json and https://api-docs.torbox.app, same day) was read beside JDownloader's TorBox plugin. JDownloader's DLC key service was asked once with a made-up key, which came back unchanged.

## Capabilities

| Capability | JDownloader | Here | Why, and where |
| --- | --- | --- | --- |
| Links out of any pasted text (plain, tags, BBCode, escaped, percent-encoded, Base64, hex) | jd/parser/html/HTMLParser.java | Adopt | DL-13, resolver/text.rs. Reversed text and JavaScript `unescape` are left out: both are tricks of sites long gone. |
| Link crawler: queue, depth, duplicates, redirects | jd/controlling/linkcrawler/LinkCrawler.java | Adopt | DL-13, resolver/mod.rs, with fixed limits instead of settings. |
| Ordinary pages searched for files | LinkCrawler.java (deep decrypt), DirectHTTP.java (ENDINGS) | Adopt | DL-13. JDownloader asks first or needs a rule; Pathweft looks at a page the user gave and only takes links that look like files. |
| Telling a file from a page | LinkCrawlerDeepInspector.java | Adopt | DL-13, `is_file_answer`. |
| Name, size and online state before the download | jd/plugins/hoster/DirectHTTP.java and each host plugin | Adopt | DL-13. |
| Web server folder listings with subfolders | jd/plugins/decrypter/GenericHTTPDirectoryIndexCrawler.java | Adopt | DL-13. |
| File hosts and public shares | jd/plugins/hoster (1,436 files), jd/plugins/decrypter (866) | Adopt 29, skip the rest | DL-13, resolver/hosts; the table below. |
| Links that expire: asked for right before the download, and again when they stop working | host plugins ("directlink" properties), DownloadLinkCandidate retries | Adopt | DL-13 and DL-16, links.rs. |
| Container files DLC, CCF, RSDF | org/jdownloader/container/D.java, C.java, R.java | Adopt | DL-13, resolver/containers.rs. |
| Other container formats (JDC, metalink, SFDL, NZB, AMZ, .url) | org/jdownloader/container | Skip | Metalink is the engine's own (DL-01); JDC is JDownloader's own backup; SFDL and NZB need FTP lists and Usenet; the others are not links to files. |
| Click'n'Load | org/jdownloader/api/cnl2, jd/plugins/decrypter/DummyCNL.java | Adopt | DL-17. The page's key function is read, not run. |
| Packages: split archives together, names cleaned | org/jdownloader/controlling/packagizer, LinknameCleaner.java | Adopt in part | DL-13: parts of an archive form a package, a share's folders are kept. User-written packagizer rules are left out. |
| Mirrors of the same file | jd/controlling/downloadcontroller (mirror IDs) | Adopt in part | DL-13: the second is shown unticked. Switching mirrors by itself is left out. |
| TorBox | jd/plugins/hoster/TorboxApp.java, decrypter/TorboxAppCrawler.java | Adopt | DL-14, torbox.rs: hoster links as JDownloader does them (look in the account first, create, wait, one link per file, waits taken from Retry-After), torrents and magnets from TorBox's API. Its Usenet part and account notifications are left out. |
| Other multihosters and host accounts | about 40 multihoster plugins, account manager | Skip | Credentials; out of the owner's scope. |
| CAPTCHA dialogs | org/jdownloader/captcha | Adopt | HOST-05 (docs/DOWNLOADS-HOSTS.md): shown over the Downloads view, answered by the user. Solving services: skipped. |
| Link crawler rules written by the user | LinkCrawlerRule.java | Skip | A page gives its files without a rule; nothing asked for yet. |
| Extraction after download, archive passwords | org/jdownloader/extensions/extraction | Skip | Pathweft extracts archives itself; not resolution. |
| Clipboard watching | org/jdownloader/controlling/ClipboardMonitoring | Skip | It reads everything copied; Click'n'Load and the Add box cover the need. |
| Reconnect scripts, scheduler, event scripter, remote control, updater, banners | extensions, MyJDownloader, updatev2 | Skip | Not resolution. |
| Media sites | about 1,000 of the plugins | Adopt in part | HOST-12: those that give a visitor the file in one piece. Streams in pieces (HLS, DASH) are a video downloader's work. |

## Hosts

Taken when the plugin's free path needs no account, no CAPTCHA and no check of the browser. Each file in `native/pathweft-downloads/src/resolver/hosts` names its plugins.

| | Hosts |
| --- | --- |
| Files and folders | Pixeldrain, GoFile, MediaFire, Google Drive, OneDrive (personal), Archive.org, SourceForge, Buzzheavier, WeTransfer, SwissTransfer, Yandex Disk, pCloud, Mail.ru Cloud, FromSmash, Filemail, TransferNow |
| Single files, or a folder as one ZIP | Dropbox, FuckingFast, Box, Icedrive, Files.fm, Filebin, Qiwi, Workupload, GigaFile, SendGB, Ranoz, Rootz, Send.now |
| Not in JDownloader | GitHub releases (GitHub's public API) |
| Host files with a CAPTCHA or a wait (docs/DOWNLOADS-HOSTS.md) | 1Fichier, DataNodes, FileKeeper, MultiUp |
| Host files of S246 | KrakenFiles, Sendspace, VikingFile, Ufile; 289 sites on XFileSharing (`xfilesharing.js`) and 68 on YetiShare (`yetishare.js`) |
| Host files of S249, one each | 115 files, `hosts/*.js`: among them RapidGator, NitroFlare, Keep2Share, FileBoom, TezFiles, TurboBit, HitFile, DepositFiles, FileFactory, FilesMonster, MountFile, Uploadgig, 4shared, OpenDrive, MixDrop, Streamtape, Imgur, Flickr, DeviantArt, Pinterest, Tumblr, Wikimedia Commons, Bandcamp, Newgrounds, Jamendo, OpenSubtitles, Softpedia, CHIP, ModDB |
| Tables of S249 | File hosts `filehosts1` to `filehosts5` (122 sites), pictures `imagehosts` and `picturehosts` (22), audio and video `mediahosts` (31), video sites on the KernelVideoSharing script `videosites` (144) |
| Account needed | TeraBox, private Google Drive, Dropbox, OneDrive and Box items |
| A wait between free downloads | 1Fichier (TorBox lists it) |
| Encrypted files | None: Mega is resolved, decrypted while it is written (HOST-17) |
| Gone by JDownloader's own list | Zippyshare, Anonfiles, Bayfiles |
| No plugin of its own | Catbox and other plain hosts (their links are direct); SharePoint and Nextcloud shares (not taken) |

What is left are mostly video sites with a plugin of their own that stream in pieces, sites for adults, and sites that give files to accounts only.

The host files of S249 were not tried on live files either; their rules were compared with the same plugins. Left out for good: addresses worked out with a key taken from a site's program (NetEase Cloud Music), an invented device registration (5sing), a preview in place of the file sold (Shutterstock), and every way past a CAPTCHA or a wait. Where a site says that a file is offered only for looking or listening (ReverbNation, Zaycev.net, Jamendo, Streamflash), the row says so and nothing is saved.

Of the sites on the KernelVideoSharing script those for deepfakes, leaked or secretly recorded videos, recorded webcam shows, animals and anything that suggests minors are left out, and so are those that stream in pieces only or answer through an interface of their own.

SourceForge is read through its public file feed instead of its pages, which ask scripts for a browser check.

Tried on live pages on 2026-12-22, lists and downloads: GitHub releases, Archive.org, SourceForge, Google Drive (also a file too large for its virus scan), two web folders and an ordinary download page. Only for a share that does not exist: Pixeldrain, GoFile, MediaFire, Dropbox, WeTransfer, Filebin, SwissTransfer, Buzzheavier and Yandex Disk, which say so; Workupload asked for a browser check. The other hosts were not tried. The checks found four faults no recorded page had shown: too many requests at once, a quota page saved as the file, a feed limit and a dead link answered with an ordinary page.

The host files of S246 were not tried on live files: their domains answered on 2026-12-24, and their rules were compared with the plugins of JDownloader at 63c8087 (2026-12-23). Left out where the plugin runs the page's JavaScript or passes a check of the browser: Voe's newer pages, HexUpload's and FileFox's security pages; StreamBolt asks for a CAPTCHA kind Pathweft does not show.

What a unit test shows is that each host is read as JDownloader's plugin reads it, from answers written after the plugin. Hosts change; one that no longer matches shows "did not give a download link" in the list and the row.
