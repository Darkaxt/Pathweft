# Downloads: videos that a site streams in pieces (S285)

Issue 441 names the need: video sites that hand out a playlist (HLS, `.m3u8`) and hundreds of pieces instead of one file. Owner, 2026-12-23: "Why can you not wire in support for all JDownlader domains?" Owner, 2026-12-29, on this feature: "if you are implementing that, consider adding support (importing) "Re-encode"": the converter has requirements of its own and shares STREAM-14 with this document.

Original: JDownloader 2, `GenericM3u8`, `GenericM3u8Decrypter`, `HLSDownloader`, `M3U8Playlist`, `HlsContainer` at mirror commit `63c8087d` (2026-12-23). It continues [DOWNLOADS.md](DOWNLOADS.md) and [DOWNLOADS-HOSTS.md](DOWNLOADS-HOSTS.md); it replaces what HOST-10 and HOST-12 say about sites that only stream.

## Requirements

| ID | Requirement and acceptance |
| --- | --- |
| STREAM-01 | **What counts as a stream.** An address ending in `.m3u8` (with a query or fragment behind it), `m3u8://` in front of any address, an answer of type `application/vnd.apple.mpegurl` or `application/x-mpegurl`, and any answer that begins with `#EXTM3U` when a file was asked for, also when it is sent as a picture or as plain data. The text of a playlist is never saved as the file. `forced_referer=` in the address is read as in JDownloader (hex, Base64 or text). A missing, unknown or doubled attribute never fails a playlist; the last value counts. A playlist that names no codec or size is judged by its first piece. |
| STREAM-02 | **What goes along.** The page's address as referrer, the download's headers and the cookies go with the playlist, the keys and the pieces; each host gets only its own cookies, and a saved sign-in goes to its own host only. A playlist that answers 403 or 404 is asked for once more with the page it was found on as referrer. When the playlist, a key or a piece still answers 403, or 429 or 503, Byparr helps once per download as it does for a file (DL-07), and its cookies and user agent then go with all requests to that host. |
| STREAM-03 | **Choice.** The link's row in the Add box, and the row of a waiting download, offer the qualities (height, frame rate, codec, size where it is known), the sound tracks and the subtitles of the playlist. The same quality offered twice is shown once, with the highest bandwidth. More than one quality or track can be taken at once, each as a download of its own. Nothing is asked: without a choice the preferred one is taken (STREAM-04). |
| STREAM-04 | **Preferred quality** in Settings: best (at first), or a height: the next one at or above it, else the best. Preferred languages of sound and subtitles, and whether subtitles are taken along (off at first), into the video or as a file beside it. |
| STREAM-05 | **The choice is kept.** The playlist is loaded anew at the start and after a pause; the chosen quality is found again by its size, frame rate, codec and tracks, not by its place in the list. One that is gone is named in the row; no other is taken silently. |
| STREAM-06 | **The engine fetches the pieces itself**, through its own connections: the limits for all and for one download, the number of tries and the wait, the proxy with its exceptions, IPv6, and "give up after no answer" hold as for a file. That time counts from the last byte that arrived, so a long video is never ended by it. Several pieces come at once, as many as the setting for connections per server allows. |
| STREAM-07 | **Pause, resume, restart.** Pieces that are there stay, also over a restart of the service or the PC, and the download goes on with the next missing one, also when the new playlist has new addresses for the same pieces. A piece cut off half way goes on where it stopped when the site allows it. |
| STREAM-08 | **No holes.** A piece that cannot be fetched after its tries makes the download fail with the piece's number and the site's answer; Resume tries it again. For pieces that the site has lost for good the failed row offers "Join without the missing pieces"; the result is then marked "Incomplete: n of m pieces missing", also for programs. Without that press a file never counts as complete with a piece missing. |
| STREAM-09 | **What a playlist may contain:** AES-128 with a key and a start value that change from piece to piece; SAMPLE-AES with a plain key (in MPEG-TS the engine decrypts it itself, as FFmpeg 9.1 does it wrongly without an error); byte ranges; a header piece (fMP4); discontinuities, joined to one running time; pieces that begin with a picture (PNG, JPEG, GIF), which is cut off; pieces with any file ending; address parts that a host script wants added to each piece. Keys of a copy protection system (FairPlay, Widevine, PlayReady) end the row with "This video is copy protected", before anything is fetched. |
| STREAM-10 | **Separate sound and subtitles** are fetched like the picture and joined into one file. A video whose playlist names a separate sound track is never saved without it. The times of subtitle pieces are corrected by their `X-TIMESTAMP-MAP` before joining, which FFmpeg ignores. |
| STREAM-11 | **Live.** A stream without an end is saved from now on. The row says "Live" with the time saved so far; Finish ends it and keeps a complete file; Pause does the same after a word of explanation, as a live stream cannot go on later. New pieces are read from the playlist at the interval it names. |
| STREAM-12 | **Names.** The title a page or host script gives, else the playlist's own title, else the name in the address when it says something ("master", "index" and "playlist" do not). Behind it the height, and the languages when there is more than one. A setting adds the bandwidth; another puts each quality in a folder of its own; both off at first. A name typed by the user is kept. |
| STREAM-13 | **Formats.** The ending follows the codecs: mp4 for H.264, HEVC, AV1 and VVC, webm for VP8 and VP9, m4a, mp3, ac3, ec3, flac, opus for sound alone. The user can choose mkv or ts instead, or "sound only" as it is, m4a, mp3 or ogg. An ending typed in the name chooses the format: mp4, m4v, mkv, ts, mov, webm, avi, flv, mpg, mpeg, and for sound mp3, m4a, aac, flac, ogg, opus, wav. Picture and sound are copied when the format can hold them and players can read them there (not VP9 in ts, HEVC in avi, AAC in wav) and converted when it cannot, at a quality without visible loss (H.264 or VP9 at CRF 18, MPEG-2 and MPEG-4 at the finest useful step, sound at 192 kbit/s, FLAC and WAV without loss); the row says "Converting" then. The file has the site's date when that setting is on. |
| STREAM-14 | **FFmpeg comes with Pathweft:** one pinned build with ffprobe and the x265 encoder, checked by hash, used for joining here and for converting ([VIDEO-CONVERTER.md](VIDEO-CONVERTER.md)). Settings can name another one; a wrong path is said at once and the shipped one used. That it ends without an error proves nothing: the result is read back (tracks, codecs, length) before the row says Complete. It reads only files that the engine made: a playlist rewritten to local names, no network, and no name from the site. It runs without a window, at low priority, and ends with the service. A light update carries it only when it changed. When it does not answer for 120 seconds while joining, it is ended and the row says so. |
| STREAM-15 | **States.** Finding qualities, Downloading (pieces done of all, size so far and expected, speed), Joining (with progress), Complete; each failure in words with FFmpeg's last line in Details. A disk that is full keeps the pieces; joining needs room for the video a second time, which is looked at before it begins. The pieces lie in a folder beside the target that goes when the file is complete or the download is removed with its files. |
| STREAM-16 | **Sites.** The shared scripts for XFileSharing video sites and KVS sites give a stream when there is no whole file; a KVS address that turns out to be a playlist is taken as one. Dropbox, Google Drive, Yandex Disk and Voe fall back to the stream where JDownloader does. The other sites that only stream follow as host files (S249), which need no new version of Pathweft. |
| STREAM-17 | **Piece lists from host scripts.** A host script can hand the engine a list of pieces instead of a playlist: qualities, and for each the pieces of the picture and of the sound, with header piece, byte ranges and sizes. Everything above holds for it. So sites that stream by DASH or by a list of their own can come as host files, YouTube and Playhydrax among them (S249). |

## The original, row by row

Rows that work the same are named by their requirement; the list with sources of every row is in the comment on issue 441.

| JDownloader | Here |
| --- | --- |
| Links by ending, `m3u8://`, content type; playlist sent as a picture; referrer in the link; second try after 403 or 404; other type only logged | STREAM-01, STREAM-02 |
| Opens the page of the referrer first | STREAM-02: the page is opened by the look at the link; a pasted address with `forced_referer` opens it as JDownloader does |
| One row for every quality × sound × subtitle, the user deletes what he does not want | STREAM-03: one row with choices, several can be taken; better, as nothing has to be deleted |
| Same quality once, best by bandwidth, next height at or above the target | STREAM-03, STREAM-04 |
| Quality found again at the start | STREAM-05 |
| Separate sound, subtitles (mov_text in mp4, unchanged in mkv) | STREAM-10 |
| Closed captions: read, not offered | The same: they stay inside the picture's stream |
| Package and file name, bandwidth in names, group by resolution | STREAM-12 |
| Ending by codec, output format by the ending of the name (16 endings; ts is a 17th here), commands for other formats | STREAM-13 |
| Crawl modes from "slow" to "superfast" | Better here: qualities show at once from the playlist, sizes fill in afterwards, so there is no speed to choose |
| Path of ffmpeg and ffprobe | STREAM-14 (ffprobe is looked for beside it) |
| Offer to install FFmpeg, "Skipped - FFmpeg missing", "Restart Required" | Better here: it is part of Pathweft |
| FFmpeg command lines as text settings | STREAM-13: the results they are for are choices. Free text: extra arguments for joining, under Advanced |
| Fetches the pieces itself, one after the other; limits hold; cookies per host | STREAM-02, STREAM-06 (several at once) |
| No pause, no resume | STREAM-07 |
| 5 tries with growing waits, 502 to 504 again, 429 with longer waits, then slower for that host | STREAM-06: the settings for tries and waits, and the engine's own handling of 429 |
| Up to 5 failed pieces and 10 % of a piece may be missing | STREAM-08: only when the user says so, and the result says it |
| Timeouts, FFmpeg silent for 120 s | STREAM-06, STREAM-14 |
| Size estimate | STREAM-15 |
| Disk full, path not usable, long paths | STREAM-15; long paths as for every download |
| AES-128 (switched off but for two sites), SAMPLE-AES refused, unknown methods | STREAM-09 |
| Byte ranges, fMP4, discontinuities, picture in front, address parts | STREAM-09 |
| Live: the pieces listed at the start; "Stop = finished" for one site | STREAM-11 |
| Data about the video in the file (two sites) | STREAM-12: title and page address go into the file when the host script gives them |
| "Converting", "Merging", "Merging failed", "FFmpeg failed", "Encrypted HLS is not supported" | STREAM-15, STREAM-09 |
| DASH: only through the scripts of YouTube and Playhydrax, which make a piece list | STREAM-17; their host files belong to S249. A bare `.mpd` address: the row says "This stream format (DASH) is not supported", as JDownloader takes none either |

## Where it applies

| Way in | What it gets |
| --- | --- |
| Add box, pasted links, clipboard, Click'n'Load, links found on a page | STREAM-01 to STREAM-05 |
| Drag and drop on the downloads page | the same, as far as an address can be dropped there today; there is no other browser hand-over than Click'n'Load |
| A saved `.m3u8` file | not applicable: neither JDownloader nor Pathweft takes one, and its pieces mostly have no full address |
| Byparr | STREAM-02 |
| `--downloads` for programs: find, submit, options, state | `submit` takes a stream, as `find` does; the choices are `quality`, `audio`, `subtitles`, `container`; `finish` for a live one; pieces, state and choices in the answers |
| Agents (`download_*` tools), and the reviewed request | the same names; the review names quality and tracks |
| Settings, settings of programs | STREAM-04, STREAM-12, STREAM-14 |
| Mirrors, folders by type, unpacking, schedule, concurrent downloads, drop-downs of the toolbar | hold as for a file; unpacking does nothing with a video |
| TorBox | gives whole files; nothing changes |
| Torrents | not applicable: they have no playlists |
| Settings backup | the settings of the downloads service stay on the PC, as documented |
| Diagnostics | counts only; no address, title or key |
| Help, What's new, docs/DOWNLOADS*.md | rows for each |

## Rulings

- Ruling: one full FFmpeg for joining and converting, shipped with Pathweft - the converter needs an H.265 encoder anyway, and a separate small build or a young Rust crate would be a second thing to keep up to date - cost if wrong: a larger setup; measured: the GyanD essentials build 9.1 adds about 30 MB to the setup, no official shared build is smaller.
- Ruling: the engine fetches, FFmpeg only joins local files - only so do limits, tries, resume and the check for holes work - cost if wrong: more code in the engine than calling FFmpeg with the address.

## Review focus

- A video of three hours on a slow line, with a pause, a restart of the PC and an address that has expired in between.
- A playlist with separate sound of another piece length, and discontinuities in one of both.
- A piece missing in the middle; a site that answers 200 with an error page instead of a piece.
- A playlist that names local files or addresses in the home network.
- A site behind a browser check whose cookies end in the middle of the video.
- A live stream that ends by itself, or whose list moves on faster than the line.
