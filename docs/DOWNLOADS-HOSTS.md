# File hosts as extensions (S244)

Owner (2026-12-23): "Why can you not wire in support for all JDownlader domains? Even the captcha handling should be leveraged by Pathweft" and "start with the ones I asked for. Can we wire them as extensions to avoid having to compile the app for each new one?" The ones asked for: Pixeldrain, MediaFire, FileKeeper, DataNodes, 1Fichier, MultiUp.

## Requirements

| ID | Requirement |
| --- | --- |
| HOST-01 | Extensions. A file host is one JavaScript file that the downloads service loads while it runs. A new or changed file works for the next link, without a build or a restart of Pathweft. A damaged file is left out and named with its reason; the others keep working. A script has no files, processes, registry or environment, only the functions below; it is stopped after 5 s of its own computing or at 64 MB. |
| HOST-02 | Where they are. The set that comes with Pathweft is built into the service. Files in the service's data folder, `hosts\*.js` (libraries in `hosts\lib`), are added to it; one with the id of a built-in host (script or Rust) replaces it when its `version` is at least that of the built-in script, so a host can also be repaired without a build. |
| HOST-03 | Updates. Settings, Internet, Downloads has a File hosts section: the hosts with name, version and origin, Update hosts, and a switch to look once a day (off at first). The set comes from Pathweft's repository over HTTPS with a SHA-256 per file in `index.json`; a file whose hash differs is refused and the earlier set stays whole. `index.json` numbers each set (`revision`, written by `node hosts/index.mjs`): a set that is not newer than the one built in or already there is not used. |
| HOST-04 | Waits. A wait on the host's page is a countdown on the download's row ("1Fichier: 45 s"). A longer one between free downloads puts the row on wait and it goes on by itself. Pause and Remove end a wait at once. A download of such a host whose link stopped working, and Try again, become a waiting row again, so the wait and the CAPTCHA have their place, and go on with the file they have. |
| HOST-05 | CAPTCHAs. When a host asks for one, Pathweft shows it in the picture-in-picture panel of the previews, over the Downloads view (owner, 2026-12-23: "For the captcha handling, maybe we could use the PiP like display showing in the download manager tab"), and the user answers it. The row that waits says "Answer the CAPTCHA" and opens the panel; several wait in line in the one panel, with the host and file name above. While another view is open the panel does not come up by itself: the Downloads entry shows that something waits, and a notice says so when notices are on. Once answered, the download goes on. Pathweft never answers one by itself and uses no solving service. Closing the panel or 5 minutes without an answer fails the row with "The CAPTCHA was not answered"; Try again asks anew. Listing links never asks for a CAPTCHA. |
| HOST-06 | The asked hosts. 1Fichier (files and folders), DataNodes, FileKeeper and MultiUp (its mirrors as links of the same file) as extensions after JDownloader's plugins; Pixeldrain and MediaFire stay as they are. Acceptance: each lists name and size and downloads one real public file of each, or the exact step where the host stops is reported. |
| HOST-07 | The shared script. `lib/xfs.js` carries what JDownloader's XFileSharingProBasic does without an account, so another site of that script is a file of a few lines. |

No account logins. Mega stays with TorBox.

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
| `await pw.captcha({ kind, siteKey, page, action, invisible, image })` | Asks the user (HOST-05) and gives the token or the text. `kind`: `recaptcha2`, `recaptcha3`, `hcaptcha`, `turnstile`, `image` (`image` is then the picture's address). Only in `direct`. |
| `pw.log(text)` | A line for a developer; never addresses, names, cookies or tokens. |
| `throw pw.gone()`, `pw.password()`, `pw.error(text)`, `pw.retry(seconds, text)` | Not there; needs its password (or this one is wrong); a short sentence shown as it is; the same, tried again by itself after the time, as often as the host says so. A script that catches one reads `e.refusal.kind`: `gone`, `password`, `error` or `retry`. |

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
- A CAPTCHA whose token has run out by the time the wait is over.
