# File hosts as extensions (S244, S246)

Owner (2026-12-23): "Why can you not wire in support for all JDownlader domains? Even the captcha handling should be leveraged by Pathweft" and "start with the ones I asked for. Can we wire them as extensions to avoid having to compile the app for each new one?" The ones asked for: Pixeldrain, MediaFire, FileKeeper, DataNodes, 1Fichier, MultiUp.

## Requirements

| ID | Requirement |
| --- | --- |
| HOST-01 | Extensions. A file host is one JavaScript file that the downloads service loads while it runs. A new or changed file works for the next link, without a build or a restart of Pathweft. A damaged file is left out and named with its reason; the others keep working. A script has no files, processes, registry or environment, only the functions below; it is stopped after 5 s of its own computing or at 64 MB. |
| HOST-02 | Where they are. The set that comes with Pathweft is built into the service. Files in the service's data folder, `hosts\*.js` (libraries in `hosts\lib`), are added to it; one with the id of a built-in host (script or Rust) replaces it when its `version` is at least that of the built-in script, so a host can also be repaired without a build. |
| HOST-03 | Updates. Settings, Internet, Downloads has a File hosts section: a table with a scroll bar of its own (owner, 2026-12-24: "It is too long of a table for the settings page itself") with a line for each site or family of sites: name, number of sites, version, origin; files with a problem and the user's own first; Update hosts, and a switch to look once a day (off at first). The set comes from Pathweft's repository over HTTPS with a SHA-256 per file in `index.json`; a file whose hash differs is refused and the earlier set stays whole. Only files that differ from those already there or built in are fetched, several at once. `index.json` numbers each set (`revision`, written by `node hosts/index.mjs`): a set that is not newer than the one built in or already there is not used. |
| HOST-04 | Waits. A wait on the host's page is a countdown on the download's row ("1Fichier: 45 s"). A longer one between free downloads puts the row on wait and it goes on by itself. Pause and Remove end a wait at once. A download of such a host whose link stopped working, and Try again, become a waiting row again, so the wait and the CAPTCHA have their place, and go on with the file they have. |
| HOST-05 | CAPTCHAs. When a host asks for one, Pathweft shows it in the picture-in-picture panel of the previews, over the Downloads view (owner, 2026-12-23: "For the captcha handling, maybe we could use the PiP like display showing in the download manager tab"), and the user answers it. The row that waits says "Answer the CAPTCHA" and opens the panel; several wait in line in the one panel, with the host and file name above. While another view is open the panel does not come up by itself: the Downloads entry shows that something waits, and a notice says so when notices are on. Once answered, the download goes on. Pathweft never answers one by itself and uses no solving service. Closing the panel fails the row with "The CAPTCHA was not answered"; Try again asks anew. Listing links never asks for a CAPTCHA. |
| HOST-06 | The asked hosts. 1Fichier (files and folders), DataNodes, FileKeeper and MultiUp (its mirrors as links of the same file) as extensions after JDownloader's plugins; Pixeldrain and MediaFire stay as they are. Acceptance: each lists name and size and downloads one real public file of each, or the exact step where the host stops is reported. |
| HOST-07 | The shared script. `lib/xfs.js` carries what JDownloader's XFileSharingProBasic does without an account, so another site of that script is a file of a few lines. |
| HOST-08 | The sites of the shared scripts. Every site of JDownloader's XFileSharing and YetiShare plugins whose domain still exists (checked 2026-12-24: 297 of 317 and 69 of 85) is taken, as two host files: `xfilesharing.js` (289 sites) and `yetishare.js` (68), each a table of sites. The rest have a host of their own (DataNodes, FileKeeper, Send.now), share a row with another plugin of the same domain, or give files to accounts only. What a site does differently stands in `lib/<family>-rules-*.js`. A row, its messages and its CAPTCHA carry the site's own name, never the family's; Settings shows each family once with its number of sites. A host file of its own for one of these sites, also the user's, is asked before the table. Adding or repairing a site needs no build. |
| HOST-09 | The other hosts with a CAPTCHA: KrakenFiles, Sendspace, VikingFile and Ufile, each a host file. |
| HOST-10 | Video sites of the shared script give the file their own download step offers, else the file their player names. A file site whose page shows a player for the file is asked for its download first and for the player last. A video's name without an ending gets `.mp4`, as in JDownloader. A site that only streams in pieces (HLS) says "<site> only streams this video", and nothing is saved. |
| HOST-11 | Honesty about what was tried. Each site is read as JDownloader's plugin reads it; the list of sites tried for real, with date and result, stands in DOWNLOADS-JDOWNLOADER.md. A site that no longer matches says so on the row and saves nothing. |
| HOST-12 | The remaining sites of JDownloader's plugins that exist and give a visitor a file in one piece (S249): large ones as a host file each, small ones in table files (`filehosts1` to `filehosts5`, `imagehosts`, `picturehosts`, `mediahosts`, `videosites`). A site stays out when every file needs an account or a paid plan, when it only streams in pieces, when it is gone, or when the way to its files is a check that a user would have to pass and Pathweft cannot show. |
| HOST-13 | One opening per address (owner, 2026-12-25, on a check Pathweft made of each address before the download: "adding extra checks that I haven't requested [...] at best slowdown the procedure to a crawl and at worst just crash the pipeline"). The address a site gives is opened by the download itself and by nothing before it, as in JDownloader; a download with one connection makes one request for it, without asking for size or ranges first. 1Fichier's addresses work for a single request, so each earlier try ended in "410 Gone" and used up the free download of that hour. A file whose name is not known takes it from the same answer. Acceptance (scenario with an address that answers one request only): the file arrives whole with one request; one cut off on the way goes on where it stopped with the next address. |
| HOST-14 | The CAPTCHA panel only when it is needed, and only as large as needed (owner, 2026-12-25: "I would expect either to show it only when it needs interaction from my side or show the window resized to the captcha size"). Cloudflare's check, which often passes without a click, runs out of sight first, whatever view is open and one after the other; its row says "Checking". The panel, the text on the Downloads entry and the notice come only when it asks for a click, does not go through or takes over 30 seconds. The other kinds always need the user and open at once. The panel has the size of the provider's box and grows only while a picture question is open. |
| HOST-15 | Nobody in front of it (owner, 2026-12-25, on rows that had failed with "The CAPTCHA was not answered": "I have to have the downloads page showing so the captcha resolves by itself? If I am not in front of it, it won't process?"). A CAPTCHA waits for the user without a time limit and never fails a row by waiting; one asked while Pathweft was closed is shown at its next start. Meanwhile it holds none of the places for downloads, and its site is not asked for the next file. |
| HOST-16 | A file is no page (2026-12-25, two FileKeeper rows that had failed with "FileKeeper: out of memory"). When a site answers its form with the file, the script is told that it is a file and gets no text of it; the service log notes status, type and length, no address. A file with an address of its own is downloaded from there; one that comes only as the answer to a form cannot be, and the row says so. An answer too large for a script says that. Acceptance: 8 MB of a file under any type end in an address or in one of those two texts, never in "out of memory". |
| HOST-17 | Public links of mega.nz (owner, 2026-12-26, on leaving Mega out: "this is not an excuse not to fix it"). File and folder links, also the older forms with `#!` and `#F!`, are downloaded without an account like those of any other host: names, sizes and folders show when the link is added, and pause, resume and a restart of Pathweft go on with the same file. The file is decrypted while it is written and checked against the value in its key before it counts as complete. When Mega's transfer limit is reached the row says so, waits as long as Mega names and goes on by itself with the same partial file; there is no way round the limit. A limit already met when the link is added holds for the download too, so Mega is not asked again before. When it is met before the files are known (a folder, or a link with two keys of which only Mega's answer shows the right one), the link stays in the Add box, cannot be added, and says from when "Look again" gets its files; nothing asks by itself. A link without its key, or with a wrong one, says that and is not added as a file, and the Add box asks for the key in its password field; a key typed there does not replace one that fits. Links in the forms of other programs (`mega:`, `mega://enc?`) are taken too. What JDownloader offers for Mega, row by row, what is still missing (accounts, folders of more than 500 files, some choices) and what is left out stand in [DOWNLOADS-MEGA.md](DOWNLOADS-MEGA.md). Names Windows takes for the same get a number, the same one each time. A file that does not match its key stays, and Resume fetches it again under a new name, unless the user chose in Settings to have it deleted or fetched again (MEGA-R8). The key is not sent to Mega and stands in no answer, log, notice or diagnostics; TorBox gets it only with a link that is sent there. |
| HOST-18 | What the site said (2026-12-26, rows with "FileKeeper did not give a download link", which told nobody what had happened). When a site of the shared script `lib/xfs.js` answers with a page that has no link, no form to go on and no error the script knows, the row says so and quotes the page: `<site> answered with a page without a download link. It says: "<words>"`. The words are the page's own message (an element named `err`, `alert`, `message`, `notice` or `over_player_msg`, in this order), else its first visible heading, else its title; at most 140 characters; the file's name alone does not count. A page without such words is not quoted. The answers JDownloader knows are named and tried again after its waits: an expired session, a video still being processed, "Wrong IP", "Expired", "No file", HTTP 403, 416 and 503. The service log has one line for each refusal of a site: of a wait only the site and the time, otherwise its text without the quoted page text, addresses, identifiers, long tokens, 4+ digit runs or file name. Acceptance: the tests of `filekeeper` for each of these answers. |

Ruling (2026-12-25): an answer given long after the question goes to the site as it is; when the site no longer takes it, the row shows the site's words and Resume asks anew. A time limit of our own would fail rows the site still serves.

Ruling (2026-12-25): only Cloudflare's visible box runs out of sight (HOST-14), because Cloudflare itself decides there whether a click is needed and says so. Nothing is clicked or filled in for the user. A box that waits for Continue still waits for it.

HOST-06, DataNodes: the owner downloaded several real files with 1.1.280 on 2026-12-25, with Cloudflare's check in the panel. A real 1Fichier download has not been confirmed.

Ruling (2026-12-25): with the check of HOST-13 also went "The site sent a page instead of the file"; a script that knows such a page refuses it before it gives an address (Google Drive's does). The look at the name (DL-13, DL-32) stays: it asks DNS only, not the site.

Ruling (2026-12-25): DataNodes gets the request its own page sends, with the page's `X-Dn-Dl` header, address and fields; that header is the same for everybody and answers no check. When the site asks for a reload, Pathweft starts over once, as the page does, with a new CAPTCHA for the user; after that the row shows the site's words.

Ruling (2026-12-24): no script fills a site's CAPTCHA, anti-spam or bot check with a value of its own, also where JDownloader does; the site then ends in "<site> uses a check that Pathweft cannot show" or stays out (edisk.cz, upstore.net, upfile.vn, 10drives.com, 72dj.com).
Ruling (2026-12-24): some old sites write a CAPTCHA's digits into the page as text, which JDownloader reads by itself. Pathweft shows them and the user types them (HOST-05); the shared script answered them itself up to 1.1.271.
Ruling (2026-12-24): not a check, and so sent as the page sends it: a cookie or field that only answers the page's question about age, ad blocking or a button pressed (`adb`, `has_js`, `human` before the CAPTCHA that follows, `allow-download`, `isAdult`), and a value the page hands every visitor in its text to send back (Uploadgig). A cookie worked out to show that a browser ran the page's script is a check.
Ruling (2026-12-24): Primeplus' client name and secret (`pp_web_app`) are taken to be its web page's own, as the name says (not checked on the live page); they stay, as the key LiveMixtapes' page sends for every visitor. Keys that exist only inside a program do not.

No account logins.

## A host file

`native/pathweft-downloads/hosts/<id>.js`, a function body (no import or export; `await` only inside async functions). The first line is a comment naming its origin.

```js
// Example. After JDownloader's hoster/ExampleCom.java (https://jdownloader.org).
const xfs = use("xfs");            // hosts/lib/xfs.js, whose body ends with: return { ... };
host({
  id: "example",                   // short, lower case, never changed
  name: "Example",
  version: 1,                      // whole number, raised with every change
  domains: ["example.com"],        // subdomains included
  takes(url) { return true },      // optional: is this address a file or folder? url as below
  async list(url, password) {      // names and sizes; never waits, never asks a CAPTCHA
    return { package: null, files: [{ page: "https://example.com/f/1", name: "a.zip", size: 12, folder: [], gone: false }], folders: [["https://example.com/d/2", "sub"]], links: [] };
  },
  async direct(url, password) {    // right before the download; may wait and ask
    return { url: "https://cdn.example.com/x", headers: { Referer: url.href }, connections: 1, name: "a.zip" };
  },
});
```

- `page` is a lasting address that `direct` is given later, also after a restart; never a link that expires. `name` and `size` may be null. `links` are addresses on other hosts (MultiUp's mirrors); the service resolves them like pasted ones. A host that only gives links has no `direct`.
- `url` is `{ href, origin, host, path, parts, query, hash }`: `parts` the non-empty path parts, `query` an object of decoded values.
- Only what the host says is reported; nothing is guessed. A page that no longer matches is `throw pw.error("Example did not give a download link")`, never an empty answer.

## What a script can call

| Call | Meaning |
| --- | --- |
| `await pw.get(address, options)`, `await pw.post(address, form, options)` | One request. `form` is an object or an array of pairs, sent as a form; `options`: `{ headers, follow (true), json (a body sent as JSON), headersOnly }`. Answer: `{ status, ok, gone, url (after redirects), headers (lower-case names), text }`. The cookies are kept for the whole call and go to the download. A network failure throws. |
| `pw.cookie(address, name)`, `pw.setCookie(address, name, value)` | One cookie. |
| `pw.url(address, base)` | An address as `url` above, relative ones against `base`; null when it is none. |
| `pw.size("1.5 GB")` | Bytes (1024-based), or null. |
| `pw.unescape(text)` | HTML entities decoded. |
| `pw.forms(html)` | `[{ action, method, id, name, fields: [[name, value]] , html }]`, values decoded; hidden, text and submit inputs, no disabled ones. |
| `await pw.wait(seconds, why)` | A countdown (HOST-04), at most 600 s. Only in `direct`. |
| `await pw.captcha({ kind, siteKey, page, action, invisible, image })` | Asks the user (HOST-05) and gives the token or the text. `kind`: `recaptcha2`, `recaptcha3`, `hcaptcha`, `turnstile`, `image` (`image` is then the picture's address), `text` (`text` is then what the page shows). Only in `direct`. |
| `pw.log(text)` | A line for a developer; never addresses, names, cookies or tokens. |
| `throw pw.gone()`, `pw.password()`, `pw.error(text)`, `pw.retry(seconds, text)` | Not there; needs its password (or this one is wrong); a short sentence shown as it is; the same, tried again by itself after the time, as often as the host says so. A script that catches one reads `e.refusal.kind`: `gone`, `password`, `error` or `retry`. |

A script has the JavaScript language and the calls above, nothing of a browser or of Node: no `atob` (`use("base64")` has `decode` and `encode`), no `URL`, no timers. `run.mjs` fails a script that uses one.

## The shared scripts

`lib/family.js` makes one host of many sites. A site is a row `["main.com other.com", { … }]`: the first domain names it; `old` are domains that are gone and are asked on the first one; `www: true` and `http: true` set the address; `connections` as in `direct`; `video: true` for HOST-10. Any other member replaces a step of the shared script for that site and gets the shared step as its last argument, so a site writes only what differs. Rules longer than a line stand in `lib/xfs-rules-files.js`, `lib/xfs-rules-files2.js`, `lib/xfs-rules-video.js` and `lib/yeti-rules.js` by the site's first domain. A domain in two rows, or rules for one site in two files, is an error when the file loads.

Members of `lib/xfs.js`: `fuid(url, base)`, `address(url, id)`, `headers(url)`, `takes(url)`, `list(url, password, base)`, `direct(url, password, base)`, `scanInfo(html, url, id, base)` (`base` is the shared result), `isOffline(res, base)`, `isPremiumOnly(res, base)`, `checkErrors(res, base)`, `regexWaittime(html, base)`, `isPasswordProtected(html, form, base)`, `findFormDownload1(html, base)`, `findFormDownload2(html, url, id, base)`, `handleCaptcha(html, form, pageUrl, base)`, `getDllink(html, currentUrl, base)`, `noReport: true` (the site has no "report this file" page to read a name from), `noSize: true` (the page shows a size that is not the file's). For `video: true` also `videoLink(html, address)` (the address in the player), `officialVideo(res, url, id, site)` (the site's own download step), `embed: true` (the player is on `/embed-<id>.html`), `noEmbedReferer`, `officialWait` (seconds) and `officialPrefix`.

Members of `lib/yeti.js`: `fuid`, `headers`, `scanInfo`, `isFilePage(res, continueLink, base)` (the page leads to a file), `checkErrors`, `regexWaittime`, `getContinueLink(html, address, base)`, `postRequest(res, headers)`, `infoPage: false` (the site has no `~i` page), `fileDetailsPath` and `noReferer`.

A file counts as gone only when the site says so: 404 or 410, its error address, or its own words. A server error is tried again and any other page ends in "<site> did not answer as expected", where JDownloader takes such a page for a missing file (HOST-11).

## Tests

`hosts/tests/<id>.json`, run by `node hosts/tests/run.mjs [id]` and by the service's own unit tests:

```json
[{ "name": "a file", "call": "direct", "url": "https://example.com/f/1", "password": null,
   "web": [{ "method": "GET", "url": "https://example.com/f/1", "form": null, "status": 200, "headers": {}, "setCookies": { "a": "1" }, "text": "<html>", "finalUrl": null }],
   "captcha": "TOKEN",
   "waits": [5], "captchas": [{ "kind": "recaptcha2", "siteKey": "K" }],
   "result": { "url": "https://cdn.example.com/x" } }]
```

`web` is used in order; a request that is not the next one (method, address, and `form` when given: those fields must be there) fails the test. `result` and `captchas` are compared by the members given; a refusal is `"error": { "kind": "gone|password|error|retry", "text": "…", "seconds": 60 }`. `waits` is every `pw.wait` in order.

## Review Focus

- The service stops during a wait or a CAPTCHA: the row is there again afterwards and starts that step anew.
- Two downloads of one host at once, of which the host allows one: the second waits and says so.
- A script that loops for ever or asks for one page after another without end.
- An update cut off halfway, or `index.json` naming a file outside the folder.
- A link of a site that exists in a table and as the user's own file; a link on a site's old domain; a page of a listed site that is no file (its help or login).
- A CAPTCHA whose token has run out by the time the wait is over.
- A Cloudflare check out of sight whose download is removed or paused meanwhile, or while Pathweft is closed to the notification area.
