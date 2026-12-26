// Shared XFileSharingPro helper. After JDownloader's XFileSharingProBasic.java (https://jdownloader.org).

const FUID_PATTERNS = [
  /^\/(?:d|e|file)\/([a-z0-9]{12})(?:\/|$)/i,
  /^\/embed-([a-z0-9]{12})(?:\.html)?$/i,
  /^\/([a-z0-9]{12})(?:\/|$)/i,
  /^\/d\/([A-Za-z0-9]+)(?:\/|$)/,
];

const OFFLINE_PATTERNS = [
  /^\s*No such file\s*$/i,
  />\s*(?:[*-]\s*)?File Not Found\s*</i,
  />\s*(?:[*-]\s*)?File Deleted\s*</i,
  />\s*(?:[*-]\s*)?The file was (?:removed|deleted) by/i,
  />[^<>:"]*Reason for deletion:?/i,
  />\s*(?:[*-]\s*)?File has been removed due to copyright issues\s*</i,
  />\s*(?:[*-]\s*)?The file expired/i,
  />\s*(?:[*-]\s*)?Sorry, we can't find the page you're looking for/i,
  />\s*(?:[*-]\s*)?File could not be found due to expiration or removal by the file owner/i,
  />\s*(?:[*-]\s*)?The file of the above link no longer exists/i,
  />\s*(?:[*-]\s*)?video you are looking for is not found/i,
  />\s*(?:[*-]\s*)?The file you were looking for doesn't exist/i,
  />\s*(?:[*-]\s*)?File is not? longer available as it/i,
  /^File was deleted$/i,
];

const PREMIUM_TEXTS = [
  "The file you requested reached max downloads",
  "This file reached max downloads",
  "Available Only for Premium Members",
  "File is available only for Premium users",
  "Please Buy Premium To download",
  "This file is not available for free download",
  "Only Premium user can download this file",
  "This video is available for Premium Users only",
  "This file is available for Premium Users only",
];

function escapeRegex(text) {
  return String(text).replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

function fuid(url) {
  const path = typeof url === "string" ? (pw.url(url)?.path ?? "") : (url?.path ?? "");
  for (const re of FUID_PATTERNS) {
    const m = path.match(re);
    if (m) return m[1];
  }
  return null;
}

function takes(url) {
  return fuid(url) !== null;
}

function isOffline(res) {
  if (!res) return false;
  if (res.gone) return true;
  const html = res.text ?? "";
  return OFFLINE_PATTERNS.some(re => re.test(html));
}

function scanGenericFileSize(html) {
  let clean = String(html ?? "");
  clean = clean.replace(/<title[^>]*>[^<]*<\/title>/gi, "REMOVED_TITLE");
  clean = clean.replace(/<meta[^>]*>[^<]*<\/meta>/gi, "REMOVED_META");
  clean = clean.replace(/<meta[^>]*>/gi, "REMOVED_META");
  const bytesMatch = clean.match(/(?:>\s*|\(\s*|"\s*|\[\s*|\s+)([0-9.]+(?:\s+|&nbsp;)?bytes(?![a-z/]|ps|\s*(?:Storage|Disk|Space|traffic)))/i);
  if (bytesMatch) return bytesMatch[1];
  const unitMatch = clean.match(/(?:>\s*|\(\s*|"\s*|\[\s*|\s+)([0-9.]+(?:\s+|&nbsp;)?(?:TB|GB|MB|KB)(?![a-z/]|ps|\s*(?:Storage|Disk|Space|traffic)))/i);
  return unitMatch ? unitMatch[1] : null;
}

function scanInfo(html, url, id, noSize) {
  const text = String(html ?? "");
  const quotedId = id ? escapeRegex(id) : null;
  let filename = text.match(/name="fname"[^>]*value="([^"]+)"/i)?.[1] ?? null;
  if (!filename) {
    filename = text.match(/class\s*=\s*"dfilename"[^>]*>\s*(?:<div>)?\s*([^<>"]*?)<\//i)?.[1] ?? null;
  }
  if (!filename) {
    filename = text.match(/<div[^>]*id\s*=\s*"dfilename"[^>]*>\s*(?:<div>)?\s*([^<>"]*?)<\//i)?.[1] ?? null;
  }

  let filesizeStr = null;
  const textareas = [...text.matchAll(/<textarea[^>]*>([\s\S]*?)<\/textarea>/gi)].map(m => m[1]);
  if (textareas.length) {
    const names = new Map();
    const addName = n => { if (n) names.set(n, (names.get(n) ?? 0) + 1); };
    const urlRe = quotedId ? new RegExp(`(?:^|=\\s*")https?://[^/]+/${quotedId}/([^/?]+?)(?:\\.html)?(?:\\s*$|"\\s+)`, "i") : null;
    for (const ta of textareas) {
      if (urlRe) {
        const m = ta.match(urlRe);
        if (m) addName(m[1]);
      }
      const thumb = ta.match(/\[URL=[^\]]+\]\[IMG\][^\[]+\[\/IMG\](.*?)\[\/URL\]/i)?.[1];
      if (thumb) addName(thumb);
      if (!filesizeStr) {
        filesizeStr = ta.match(/([\d.]+\s*(?:B|KB|MB|GB|TB))(?:\[\/URL\]|<\/a>)/i)?.[1] ?? null;
      }
    }
    if (!filename && names.size) {
      filename = [...names.entries()].sort((a, b) => b[1] - a[1])[0][0];
    }
  }

  if (!filename && quotedId) {
    filename = text.match(new RegExp(`You have requested[\\s\\S]*?https?://(?:www\\.)?[^/]+/${quotedId}/([^<>"]+)<`, "i"))?.[1] ?? null;
  }
  if (!filename) {
    filename = text.match(/<h2>\s*Download File\s*(?:<(?:span|b)[^>]*>)?\s*(.+?)\s*<\/(?:span|b|h2)>/i)?.[1] ?? null;
  }
  if (!filename) {
    filename = text.match(/Filename:?\s*(?:<[^>]+>\s*)+([^<>"]+)/i)?.[1] ?? null;
  }
  if (!filename || !filesizeStr) {
    const table = text.match(/<h\d+>\s*Download\s*File\s*<\/h\d+>\s*<table[^>]*>([\s\S]*?)<\/table>/i)?.[1];
    if (table) {
      if (!filename) filename = table.match(/<td>\s*<font[^>]*>\s*(.*?)\s*<\/font>/i)?.[1] ?? null;
      if (!filesizeStr) filesizeStr = table.match(/>\s*Size\s*:\s*([0-9.]+\s*(?:TB|GB|MB|KB|B))/i)?.[1] ?? null;
    }
  }
  if (!filename) {
    filename = text.match(/<h4 [^>]*>\s*Download\s*([^<]*?)\s*<\/h\d+>/i)?.[1] ?? null;
  }
  if (!filename && url?.parts?.length >= 2 && id && url.parts[0].toLowerCase() === id.toLowerCase()) {
    filename = url.parts[1].replace(/\.html$/i, "");
  }

  if (!filesizeStr) {
    filesizeStr = text.match(/\((\d+\s*bytes)\)/i)?.[1] ?? null;
  }
  if (!filesizeStr) {
    filesizeStr = text.match(/id\s*=\s*"fsize[^"]*"\s*>\s*([0-9.]+\s*[MBTGK]+)\s*</i)?.[1] ?? null;
  }
  if (!filesizeStr) {
    filesizeStr = text.match(/class\s*=\s*"statd"\s*>\s*size\s*<\/span>\s*<span>\s*([0-9.]+\s*[MBTGK]+)\s*</i)?.[1] ?? null;
  }
  if (!filesizeStr) {
    let forSize = text;
    if (filename) {
      forSize = forSize.replace(new RegExp(escapeRegex(filename), "g"), "REMOVED_FILENAME");
      forSize = forSize.replace(new RegExp(escapeRegex(pw.unescape(filename)), "g"), "REMOVED_FILENAME");
    }
    filesizeStr = scanGenericFileSize(forSize);
  }

  const cleanName = filename ? pw.unescape(filename).trim() : null;
  const parsedSize = !noSize && filesizeStr ? pw.size(pw.unescape(filesizeStr)) : null;
  return { name: cleanName || null, size: parsedSize };
}

function regexWaittime(html) {
  const text = String(html ?? "");
  return (
    text.match(/id=(?:"|')countdown_str(?:"|')[^>]*>[^<>]*<span id=[^>]*>\s*(\d+)\s*<\/span>/i)?.[1] ??
    text.match(/class="seconds"[^>]*>\s*(\d+)\s*<\/span>/i)?.[1] ??
    text.match(/class="seconds"[^>]*>\s*(\d+)\s*</i)?.[1] ??
    text.match(/id="seconds"[^>]*>\s*(\d+)\s*</i)?.[1] ??
    null
  );
}

function fieldValue(form, name) {
  return form.fields.find(f => f[0] === name)?.[1] ?? null;
}

function setField(form, name, value) {
  const idx = form.fields.findIndex(f => f[0] === name);
  if (idx >= 0) form.fields[idx][1] = value;
  else form.fields.push([name, value]);
}

function removeField(form, name) {
  form.fields = form.fields.filter(f => f[0] !== name);
}

function findFormDownload1(html) {
  const form = pw.forms(html).find(f => fieldValue(f, "op") === "download1");
  if (!form) return null;
  removeField(form, "method_premium");
  const mf = fieldValue(form, "method_free");
  if (!mf) {
    const val = form.html.match(/"method_free"\s+value="([^<>"]+)"/i)?.[1] ?? "Free Download";
    setField(form, "method_free", pw.unescape(val));
  }
  return form;
}

function findFormDownload2(html) {
  const all = pw.forms(html);
  let form = all.find(f => /method_/i.test(f.html) && (fieldValue(f, "op") ?? "").includes("download"));
  if (!form) form = all.find(f => f.name === "F1");
  if (!form) form = all.find(f => fieldValue(f, "op") === "download2");
  if (!form) return null;
  const adblock = fieldValue(form, "adblock_detected");
  if (adblock === "") setField(form, "adblock_detected", "0");
  return form;
}

function isPasswordProtected(html, form) {
  if (/<br>\s*<b>\s*Passwor[dt]\s*:?\s*<\/b>\s*(?:<input|<\/div)/i.test(html ?? "")) return true;
  if (form && fieldValue(form, "password") !== null) return true;
  return false;
}

async function handleCaptcha(html, form, pageUrl) {
  if (!form) return false;
  const scope = form.html ?? "";
  const full = String(html ?? "");

  // Cloudflare Turnstile
  if (/cf-turnstile|challenges\.cloudflare\.com\/turnstile/i.test(scope)) {
    const siteKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!siteKey) throw pw.error("Turnstile CAPTCHA site key not found");
    const token = await pw.captcha({ kind: "turnstile", siteKey, page: pageUrl });
    setField(form, "cf-turnstile-response", token);
    return true;
  }

  // hCaptcha
  if (/h-captcha|hcaptcha\.com/i.test(scope)) {
    const siteKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!siteKey) throw pw.error("hCaptcha site key not found");
    const token = await pw.captcha({ kind: "hcaptcha", siteKey, page: pageUrl });
    setField(form, "h-captcha-response", token);
    setField(form, "g-recaptcha-response", token);
    return true;
  }

  // reCAPTCHA v2
  const siteKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
  if (/g-recaptcha/i.test(scope) || siteKey) {
    const key = siteKey ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!key) throw pw.error("reCAPTCHA site key not found");
    const token = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: pageUrl });
    setField(form, "g-recaptcha-response", token);
    return true;
  }

  // Digits written into the page: the user types them like any other CAPTCHA (HOST-05)
  if (/;background:#ccc;text-align/i.test(scope) || /;background:#ccc;text-align/i.test(full)) {
    const letters = [...full.matchAll(/<span style=.position:absolute;padding-left:(\d+)px;padding-top:\d+px;.>(&#\d+;)<\/span>/gi)];
    if (!letters.length || letters.length > 16) throw pw.error("Could not read text CAPTCHA");
    letters.sort((a, b) => Number(a[1]) - Number(b[1]));
    const code = await pw.captcha({ kind: "text", text: letters.map(m => pw.unescape(m[2])).join(""), page: pageUrl });
    setField(form, "code", code);
    return true;
  }

  // Standard image CAPTCHA
  if (/\/captchas\//i.test(scope) || /\/captchas\//i.test(full)) {
    const raw =
      scope.match(/https?:\/\/[^"'\s<>]+\/captchas\/[^"'\s<>]+/i)?.[0] ??
      full.match(/https?:\/\/[^"'\s<>]+\/captchas\/[^"'\s<>]+/i)?.[0] ??
      full.match(/(\/captchas\/[a-z0-9]+\.(?:jpe?g|png|gif))/i)?.[1];
    if (!raw) throw pw.error("CAPTCHA image address not found");
    const image = pw.url(raw, pageUrl)?.href ?? raw;
    const code = await pw.captcha({ kind: "image", image, page: pageUrl });
    setField(form, "code", code);
    return true;
  }

  if (/api\.recaptcha\.net|google\.com\/recaptcha\/api\//i.test(full)) {
    throw pw.error("Website uses unsupported reCAPTCHA v1");
  }

  return false;
}

function getDllink(html, currentUrl, domains) {
  const text = String(html ?? "");
  const hostPart = domains.length ? `(?:[a-z0-9.-]+\\.)?(?:${domains.map(escapeRegex).join("|")})` : "[a-z0-9.-]+";
  const patterns = [
    new RegExp(`"(https?://(?:\\d{1,3}(?:\\.\\d{1,3}){3}|${hostPart})(?::\\d+)?/(?:files|d|cgi-bin/dl\\.cgi|dl)/(?:\\d+/)?[a-z0-9]+/[^<>"/]*)"`, "i"),
    new RegExp(`(https?://(?:\\d{1,3}(?:\\.\\d{1,3}){3}|${hostPart})(?::\\d+)?/(?:files|d|cgi-bin/dl\\.cgi|dl)/(?:\\d+/)?[a-z0-9]+/[^<>"/']*)'\\s*\\)\\s*;`, "i"),
    new RegExp(`(https?://(?:\\d{1,3}(?:\\.\\d{1,3}){3}|${hostPart})(?::\\d+)?/(?:files|d|cgi-bin/dl\\.cgi|dl)/(?:\\d+/)?[a-z0-9]+/[^<>"'/]*)`, "i"),
    /href="(https?:\/\/[^"]+)"[^>]*>\s*(?:<i[^>]*>[^>]*\/i>)?\s*Direct Download Link/i,
    /href="(https?:\/\/[^"]+)"[^>]*>\s*(?:<i[^>]*>[^>]*\/i>)?\s*Lancer le téléchargement/i,
    /href="(https?:\/\/[^"]+)"[^>]*>\s*<i[^>]*class\s*=\s*"[^"]*fa-download[^"]*"/i,
  ];
  for (const re of patterns) {
    const m = text.match(re);
    if (m && m[1] && m[1] !== currentUrl) {
      return pw.unescape(m[1]);
    }
  }
  return null;
}

function getPremiumOnlyMessage(html) {
  const text = String(html ?? "");
  for (const phrase of PREMIUM_TEXTS) {
    const m = text.match(new RegExp(`>(\\s*${escapeRegex(phrase)}[^<]*)`, "i"));
    if (m) return pw.unescape(m[1]).trim();
  }
  const m1 = text.match(/>((?:\s*Sorry\s*,)?\s*This file (?:can|only can|can only) be downloaded by[^<]+)/i);
  if (m1) return pw.unescape(m1[1]).trim();
  const m2 = text.match(/>\s*(You can download files up to \d+ [^<]*)/i);
  if (m2) return pw.unescape(m2[1]).trim();
  return null;
}

function isPremiumOnly(res) {
  const url = res?.url ?? "";
  if (/\/\?op=login&redirect=|\/login\?redirect=/i.test(url)) return true;
  return getPremiumOnlyMessage(res?.text ?? "") !== null;
}

const WRONG_CAPTCHA = />\s*Wrong captcha/i;

function checkErrors(res, isPremiumFn) {
  const html = res?.text ?? "";
  if (/>\s*Wrong password/i.test(html)) throw pw.password();
  if (WRONG_CAPTCHA.test(html)) throw pw.error("Wrong CAPTCHA");
  if (/>\s*Skipped countdown\s*</i.test(html)) throw pw.error("Countdown was skipped");

  let waitText = html.match(/((?:You have reached the download[- ]limit|You have to wait)[^<>]+)/i)?.[1] ?? null;
  if (!waitText) {
    waitText = html.match(/Download limit reached\.\s*Please wait\s*(.*?)\s*before your next download/i)?.[1] ?? null;
  }
  if (waitText) {
    const days = Number(waitText.match(/(\d+)\s*days?/i)?.[1] ?? 0);
    const hours = Number(waitText.match(/(\d+)\s*hours?/i)?.[1] ?? 0);
    const minutes = Number(waitText.match(/(\d+)\s*minutes?/i)?.[1] ?? 0);
    const seconds = Number(waitText.match(/(\d+)\s*seconds?/i)?.[1] ?? 0);
    const total = days || hours || minutes || seconds ? days * 86400 + hours * 3600 + minutes * 60 + seconds + 1 : 3600;
    throw pw.retry(total, pw.unescape(waitText).trim());
  }

  const maxLimit = html.match(/>\s*(You have reached the maximum limit \d+ files in \d+ hours)/i)?.[1];
  if (maxLimit) throw pw.retry(900, pw.unescape(maxLimit).trim());

  if (/You're using all download slots for IP/i.test(html)) {
    throw pw.retry(300, "Too many simultaneous downloads");
  }
  if (/Error happened when generating Download Link/i.test(html)) {
    throw pw.retry(600, "Error happened when generating download link");
  }

  const premMsg = getPremiumOnlyMessage(html);
  if (premMsg) throw pw.error(premMsg);
  if (isPremiumFn(res)) throw pw.error("This file is only available for premium users");

  if (/>\s*Expired download session/i.test(html)) {
    throw pw.retry(600, "Expired download session");
  }
  if (res.status === 500 || />\s*This server is in maintenance mode/i.test(html) || />\s*Technical Maintenance\s*</i.test(html)) {
    throw pw.retry(1800, "Server is under maintenance");
  }
  if (isOffline(res)) throw pw.gone();

  if (/>\s*Video is processing now/i.test(html)) throw pw.retry(600, "The video is still being processed");
  if (/>\s*Downloads disabled for this file/i.test(html)) throw pw.error("Downloads disabled for this file");
  if (/>\s*Downloads are disabled for your country/i.test(html)) throw pw.error("Downloads are disabled for your country");
  if (/>\s*File was locked by administrator/i.test(html)) throw pw.error("File was locked by administrator");
  if (/>\s*Couldn't generate direct link/i.test(html)) throw pw.retry(60, "Could not generate direct link");

  if (res.status === 403 || res.status === 416) throw pw.retry(300, `Server error ${res.status}`);
  if (res.status === 503) throw pw.retry(900, "Server error 503: too many connections");
}

/** A file server's short answers in place of a page (JDownloader's checkServerErrors). */
function checkServerErrors(res) {
  const text = String(res?.text ?? "").trim();
  if (/^(?:No file|error_nofile|Not Found|No such file)$/i.test(text)) throw pw.retry(1800, "The server does not find the file");
  if (/^Wrong IP$/i.test(text)) throw pw.retry(7200, "The server says: Wrong IP");
  if (/^Expired$/i.test(text)) throw pw.retry(7200, "The server says: Expired");
  if (/^File Not Found$|<h1>404 Not Found<\/h1>/i.test(text)) throw pw.retry(1800, "Server error 404");
}

/** A page's own words as one short line, or null (HOST-18, #511). Only the file's name is left out; the log scrubs the rest. */
function plainWords(raw, fileName) {
  let text = pw.unescape(String(raw ?? "")).replace(/"/g, "'").replace(/\s+/g, " ").trim();
  const parts = String(fileName ?? "").split(/[\s._-]+/).filter(Boolean).map(escapeRegex);
  if (parts.length && String(fileName).length > 3) {
    const name = parts.length > 1 ? `${parts.slice(0, -1).join("[\\s._-]+")}(?:[\\s._-]+${parts[parts.length - 1]})?` : parts[0];
    text = text.replace(new RegExp(name, "gi"), "\u2026");
  }
  text = text.replace(/\u2026(?: \u2026)+/g, "\u2026");
  if (!/\p{L}{2}/u.test(text)) return null;
  return text.length > 140 ? text.slice(0, 139).trimEnd() + "\u2026" : text;
}

/** One linear pass over HTML: skips comments, script/style/template/noscript and hidden subtrees (#512, #527). */
function pageWords(html, fileName) {
  const page = String(html ?? "");
  if (page.length <= 100 && !page.includes("<")) return plainWords(page, fileName);
  const kinds = [/err/i, /alert/i, /message/i, /notice/i, /over_player_msg/i];
  const voidTags = /^(?:area|base|br|col|embed|hr|img|input|link|meta|param|source|track|wbr)$/;
  const skipTags = /^(?:script|style|noscript|template)$/;
  const found = [null, null, null, null, null];
  let heading = null, title = null;
  const stack = [], open = new Map(); // how many of each tag are open
  // An outer element has the words of those inside it, so one at a time collects for each kind: the walk stays linear.
  const collecting = new Set(), taken = new Set();
  let hiddenDepth = 0, skipDepth = 0;

  const finish = frame => {
    open.set(frame.tag, open.get(frame.tag) - 1);
    if (collecting.delete(frame)) for (const k of [].concat(frame.collect)) taken.delete(k);
    if (frame.hidden) hiddenDepth--;
    if (frame.skip) skipDepth--;
    if (!frame.collect || !frame.buf) return;
    const words = plainWords(frame.buf, fileName);
    if (!words) return;
    if (frame.collect === "title") { if (title === null) title = words; }
    else if (frame.collect === "heading") { if (heading === null) heading = words; }
    else for (const k of frame.collect) { if (found[k] === null) found[k] = words; }
  };

  for (let i = 0, n = page.length; i < n; ) {
    if (page[i] === "<") {
      if (page.startsWith("<!--", i)) {
        const end = page.indexOf("-->", i + 4);
        i = end < 0 ? n : end + 3;
        continue;
      }
      if (page[i + 1] === "/" && /[a-z]/i.test(page[i + 2] ?? "")) {
        const gt = page.indexOf(">", i + 2);
        const rawEnd = gt < 0 ? n : gt;
        const tag = page.slice(i + 2, rawEnd).trim().toLowerCase().split(/\s/)[0];
        if (open.get(tag)) {
          for (let last = ""; last !== tag; ) { const frame = stack.pop(); finish(frame); last = frame.tag; }
        }
        i = gt < 0 ? n : gt + 1;
        continue;
      }
      if (/[a-z]/i.test(page[i + 1] ?? "")) {
        let j = i + 1;
        while (j < n && /[a-z0-9-]/i.test(page[j])) j++;
        const tag = page.slice(i + 1, j).toLowerCase();
        const attrStart = j;
        let quote = "";
        while (j < n && (quote || page[j] !== ">")) {
          const ch = page[j++];
          if (quote) { if (ch === quote) quote = ""; }
          else if (ch === '"' || ch === "'") quote = ch;
        }
        const selfClose = j > attrStart && page[j - 1] === "/";
        const attrs = page.slice(attrStart, selfClose ? j - 1 : j);
        i = j < n ? j + 1 : n;
        if (selfClose || voidTags.test(tag)) continue;

        const isSkip = skipTags.test(tag);
        const isHidden = /(?<![-\w])hidden(?=\s*=|\s|$)|display\s*:\s*none|visibility\s*:\s*hidden/i.test(attrs);
        let collect = null;
        if (skipDepth === 0 && !isSkip) {
          if (tag === "title" && title === null && !taken.has("title")) collect = "title";
          else if (hiddenDepth === 0 && !isHidden) {
            if (/^h[1-6]$/.test(tag) && heading === null && !taken.has("heading")) collect = "heading";
            else if (tag !== "html" && tag !== "head" && tag !== "body") {
              const names = [...attrs.matchAll(/\s(?:class|id)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+))/gi)]
                .map(a => a[1] ?? a[2] ?? a[3]).join(" ");
              if (names) {
                const buckets = [];
                for (let k = 0; k < kinds.length; k++) if (found[k] === null && !taken.has(k) && kinds[k].test(names)) buckets.push(k);
                if (buckets.length) collect = buckets;
              }
            }
          }
        }
        if (isHidden) hiddenDepth++;
        if (isSkip) skipDepth++;
        const frame = { tag, hidden: isHidden, skip: isSkip, collect, buf: "" };
        stack.push(frame);
        open.set(tag, (open.get(tag) ?? 0) + 1);
        if (collect) { collecting.add(frame); for (const k of [].concat(collect)) taken.add(k); }
        continue;
      }
      const gt = page.indexOf(">", i + 1);
      i = gt < 0 ? n : gt + 1;
    } else {
      const next = page.indexOf("<", i);
      const end = next < 0 ? n : next;
      if (skipDepth === 0 && hiddenDepth === 0 && collecting.size) {
        const chunk = page.slice(i, end);
        for (const f of collecting) {
          if (f.buf.length < 500) f.buf += (f.buf ? " " : "") + chunk.slice(0, 500 - f.buf.length);
        }
      }
      i = end;
    }
  }
  while (stack.length > 0) finish(stack.pop());
  return found[0] ?? found[1] ?? found[2] ?? found[3] ?? found[4] ?? heading ?? title ?? null;
}

function isDirectDownloadResponse(res) {
  if (typeof res.file === "boolean") return res.file;
  const cd = res.headers?.["content-disposition"] ?? "";
  if (/attachment/i.test(cd)) return true;
  const ct = (res.headers?.["content-type"] ?? "").toLowerCase();
  if (ct && !ct.includes("text/html") && !ct.includes("application/xhtml") && !ct.includes("application/json") && !ct.includes("text/plain")) {
    return true;
  }
  return false;
}

function filenameFromDisposition(res) {
  const cd = res.headers?.["content-disposition"] ?? "";
  const m = cd.match(/filename\*?=(?:UTF-8''|"?)([^";]+)/i);
  if (!m) return null;
  try { return decodeURIComponent(m[1].trim()); } catch { return m[1].trim(); }
}

/** A video site often leaves the file's ending out of its names. */
function videoName(name) {
  return !name || /\.(?:mp4|mkv|avi|mov|webm|wmv|flv|m4v|mpe?g|m2?ts|ogv|3gp|mp3|m4a|zip|rar|7z|iso|srt|\d{3})$/i.test(name) ? name : name + ".mp4";
}

/** The answer of a site's own address, which has to be JSON. */
function json(res, site) {
  try { return JSON.parse(res.text); } catch { throw pw.error(`${site} did not answer as expected`); }
}

/** The steps of one site: the shared ones, or its own. */
function steps(opts) {
  const domains = opts.domains ?? [];
  // What a site may do its own way (docs/DOWNLOADS-HOSTS.md, "The shared scripts"). Each gets the shared way as its last argument.
  const doFuid = url => (opts.fuid ? opts.fuid(url, fuid) : fuid(url));
  const doIsOffline = res => (opts.isOffline ? opts.isOffline(res, isOffline) : isOffline(res));
  const doIsPasswordProtected = (html, form) => (opts.isPasswordProtected ? opts.isPasswordProtected(html, form, isPasswordProtected) : isPasswordProtected(html, form));
  const address = (url, id) => (opts.address ? opts.address(url, id) : url.href);
  const hostHeaders = url => (opts.headers ? opts.headers(url) : {});
  // JDownloader's isVideohosterEmbedHTML: the page offers its own player for this file.
  const showsPlayer = (html, id) => new RegExp(`\\/(?:embed-|e\\/)${escapeRegex(id)}`, "i").test(html ?? "");
  const doScanInfo = (html, url, id) => {
    const base = scanInfo(html, url, id, opts.noSize);
    const info = opts.scanInfo ? opts.scanInfo(html, url, id, base) : base;
    return opts.video || showsPlayer(html, id) ? { name: videoName(info.name), size: info.size } : info;
  };
  const doRegexWaittime = html => (opts.regexWaittime ? opts.regexWaittime(html, regexWaittime) : regexWaittime(html));
  const doFindForm1 = html => (opts.findFormDownload1 ? opts.findFormDownload1(html, findFormDownload1) : findFormDownload1(html));
  const doFindForm2 = (html, url, id) => (opts.findFormDownload2 ? opts.findFormDownload2(html, url, id, findFormDownload2) : findFormDownload2(html));
  const doHandleCaptcha = (html, form, pageUrl) => (opts.handleCaptcha ? opts.handleCaptcha(html, form, pageUrl, handleCaptcha) : handleCaptcha(html, form, pageUrl));
  const doGetDllink = (html, currentUrl) => (opts.getDllink ? opts.getDllink(html, currentUrl, h => getDllink(h, currentUrl, domains)) : getDllink(html, currentUrl, domains));
  // A video site gives its file behind a "download" step or only in its player.
  const video = async (res, url, id, last) => (opts.video || (last ? showsPlayer(res.text, id) : /download_video\(/i.test(res.text ?? "")) ? use("xfs-video").link(res, url, id, { opts, getDllink: doGetDllink, submit: submitForm, captcha: doHandleCaptcha, headers: hostHeaders(url) }) : null);
  const doIsPremiumOnly = res => (opts.isPremiumOnly ? opts.isPremiumOnly(res, isPremiumOnly) : isPremiumOnly(res));
  const doCheckErrors = res => (opts.checkErrors ? opts.checkErrors(res, r => checkErrors(r, doIsPremiumOnly)) : checkErrors(res, doIsPremiumOnly));

  async function submitForm(form, currentUrl, extraHeaders) {
    const action = form.action ? (pw.url(form.action, currentUrl)?.href ?? currentUrl) : currentUrl;
    const headers = Object.assign({ Referer: currentUrl }, extraHeaders, form.headers);
    if (form.method === "GET") {
      const query = form.fields.map(f => `${encodeURIComponent(f[0])}=${encodeURIComponent(f[1] ?? "")}`).join("&");
      return pw.get(query ? `${action.split("?")[0]}?${query}` : action, { headers });
    }
    const res = await pw.post(action, form.fields, { headers });
    // The address alone gives the page again: the file came only as the answer to the form.
    if (res.url === pw.url(action)?.href && isDirectDownloadResponse(res)) throw pw.error(`${opts.name} sent the file as the answer to its form, and Pathweft downloads files only from an address of their own`);
    return res;
  }

  /** The name on the "report this file" page, for a site that does not show it on the file's own page. */
  async function nameFromReport(url, id) {
    if (opts.noReport) return null;
    const res = await pw.get(`${url.origin}/?op=report_file&id=${id}`, { headers: hostHeaders(url) });
    const row = res.ok ? String(res.text ?? "").match(/<b>Filename\s*:?\s*<[^\n]+<\/td>/i)?.[0] : null;
    const name = row?.match(/>([^>]+)<\/td>$/)?.[1] ?? (res.ok ? res.text?.match(/Filename:\s*<\/b>([^<]+)<\/div>/i)?.[1] : null);
    return name ? pw.unescape(name).trim() : null;
  }

  return { opts, address, hostHeaders, video, submitForm, nameFromReport, fuid: doFuid, isOffline: doIsOffline, isPasswordProtected: doIsPasswordProtected, scanInfo: doScanInfo, regexWaittime: doRegexWaittime,
    findForm1: doFindForm1, findForm2: doFindForm2, handleCaptcha: doHandleCaptcha, getDllink: doGetDllink, checkErrors: doCheckErrors };
}

/** What `list` answers for a page of one file. */
function row(url, name, size, gone = false) {
  return { package: null, files: [{ page: url.href, name, size, folder: [], gone }], folders: [], links: [] };
}

/** The name and size on the file's page. */
async function listShared(site, url) {
  const id = site.fuid(url);
  if (!id) throw pw.gone();
  const res = await pw.get(site.address(url, id), { headers: site.hostHeaders(url) });
  if (isDirectDownloadResponse(res)) {
    const name = filenameFromDisposition(res) ?? (url.parts.length >= 2 ? url.parts[1] : null);
    const len = res.headers?.["content-length"];
    const size = len && /^\d+$/.test(len) ? Number(len) : null;
    return row(url, name, size);
  }
  if (site.isOffline(res)) {
    return row(url, null, null, true);
  }
  const info = site.scanInfo(res.text, url, id);
  if (!info.name) info.name = await site.nameFromReport(url, id);
  return row(url, info.name, info.size);
}

/** From the file's page to its address: the steps, the wait and the CAPTCHA. */
async function directShared(site, url, password) {
  const { opts } = site;
  const id = site.fuid(url);
  if (!id) throw pw.gone();
  const baseHeaders = site.hostHeaders(url);
  let res = await pw.get(site.address(url, id), { headers: baseHeaders });

  if (isDirectDownloadResponse(res)) {
    return {
      url: res.url,
      headers: Object.assign({ Referer: url.href }, baseHeaders),
      connections: opts.connections ?? 1,
      name: filenameFromDisposition(res),
    };
  }

  if (site.isOffline(res)) throw pw.gone();
  const info = site.scanInfo(res.text, url, id);

  let dllink = site.getDllink(res.text, res.url);
  if (dllink) {
    return { url: dllink, headers: Object.assign({ Referer: res.url }, baseHeaders), connections: opts.connections ?? 1, name: info.name };
  }

  const direct = await site.video(res, url, id);
  if (direct) return Object.assign({ connections: opts.connections ?? 1, name: info.name }, direct);

  site.checkErrors(res);

  const form1 = site.findForm1(res.text);
  if (form1) {
    const wait1 = Number(site.regexWaittime(res.text) ?? 0);
    if (wait1 > 0) await pw.wait(wait1, `${opts.name}: ${wait1} s`);
    res = await site.submitForm(form1, res.url, baseHeaders);
    if (isDirectDownloadResponse(res)) {
      return { url: res.url, headers: Object.assign({ Referer: url.href }, baseHeaders), connections: opts.connections ?? 1, name: filenameFromDisposition(res) ?? info.name };
    }
    site.checkErrors(res);
    dllink = site.getDllink(res.text, res.url);
    if (dllink) {
      return { url: dllink, headers: Object.assign({ Referer: res.url }, baseHeaders), connections: opts.connections ?? 1, name: info.name };
    }
  }

  let form2 = site.findForm2(res.text, res.url, id);
  if (form2) {
    for (let attempt = 0; attempt < 3; attempt++) {
      const waitStr = site.regexWaittime(res.text);
      const waitSeconds = waitStr ? Number(waitStr) : 0;
      const long = waitSeconds > 90; // an answer to a CAPTCHA lasts about two minutes

      if (site.isPasswordProtected(res.text, form2)) {
        if (!password) throw pw.password();
        setField(form2, "password", password);
      }

      if (long) await pw.wait(waitSeconds, `${opts.name}: ${waitSeconds} s`);
      const t0 = Date.now();
      const asked = await site.handleCaptcha(res.text, form2, res.url);

      if (waitSeconds > 0 && !long) {
        const elapsed = Math.floor((Date.now() - t0) / 1000);
        const remaining = waitSeconds - elapsed;
        if (remaining > 0) await pw.wait(remaining, `${opts.name}: ${remaining} s`);
      }

      res = await site.submitForm(form2, res.url, baseHeaders);
      if (isDirectDownloadResponse(res)) {
        return { url: res.url, headers: Object.assign({ Referer: url.href }, baseHeaders), connections: opts.connections ?? 1, name: filenameFromDisposition(res) ?? info.name };
      }
      // Nobody was asked, so nobody answered wrongly.
      if (asked === false && WRONG_CAPTCHA.test(res.text ?? "")) throw pw.error(`${opts.name} wants a CAPTCHA that Pathweft did not find on its page`);
      site.checkErrors(res);
      dllink = site.getDllink(res.text, res.url);
      if (dllink) {
        return { url: dllink, headers: Object.assign({ Referer: res.url }, baseHeaders), connections: opts.connections ?? 1, name: info.name };
      }
      form2 = site.findForm2(res.text, res.url, id);
      if (!form2) break;
    }
  }

  site.checkErrors(res);
  const played = opts.video ? null : await site.video(res, url, id, true);
  if (played) return Object.assign({ connections: opts.connections ?? 1, name: info.name }, played);
  checkServerErrors(res);
  const words = pageWords(res.text, info.name);
  throw pw.error(`${opts.name} answered with a page without a download link.${words ? ` It says: "${words}"` : ""}`);
}

function create(opts) {
  const site = steps(opts);
  return {
    id: opts.id,
    name: opts.name,
    version: opts.version ?? 1,
    domains: opts.domains ?? [],
    takes: opts.takes ?? (url => site.fuid(url) !== null),

    async list(url, password) {
      return opts.list ? opts.list(url, password, () => listShared(site, url)) : listShared(site, url);
    },

    async direct(url, password) {
      if (!opts.direct) return directShared(site, url, password);
      const file = await opts.direct(url, password, () => directShared(site, url, password));
      return opts.video ? Object.assign({}, file, { name: videoName(file.name) }) : file;
    },
  };
}

return {
  create,
  fuid,
  takes,
  isOffline,
  scanInfo,
  regexWaittime,
  findFormDownload1,
  findFormDownload2,
  handleCaptcha,
  getDllink,
  isPremiumOnly,
  checkErrors,
  fieldValue,
  setField,
  removeField,
  json,
};
