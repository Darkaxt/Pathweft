// Shared YetiShare helper. After JDownloader's YetiShareCore.java (https://jdownloader.org).

const RESERVED_PATHS = /^(?:folder|shared|account|upgrade|faq|register|login|terms|contact|index|error)$/i;

const GONE_TEXTS = "File not found|File has been removed|Archivo se ha eliminado|Nie znaleziono pliku|Plik został usunięty|Dosya bulunamadı|Dosya kaldırıldı|Fichier introuvable";

function escapeRegex(text) {
  return String(text).replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

function fuid(url) {
  const path = typeof url === "string" ? (pw.url(url)?.path ?? "") : (url?.path ?? "");
  const m = path.match(/^\/([A-Za-z0-9]+)(?:\/|$)/);
  if (!m || RESERVED_PATHS.test(m[1])) return null;
  return m[1];
}

function fieldValue(form, name) {
  return form.fields.find(f => f[0] === name)?.[1] ?? null;
}

function setField(form, name, value) {
  const idx = form.fields.findIndex(f => f[0] === name);
  if (idx >= 0) form.fields[idx][1] = value;
  else form.fields.push([name, value]);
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

function getDataMap(html) {
  const text = String(html ?? "");
  const merged = {};
  let found = false;
  const dlTimer = text.match(/dlTimer\((\{[\s\S]*?\})\)/)?.[1];
  const candidates = dlTimer ? [dlTimer] : [];
  for (const m of text.matchAll(/x-data\s*=\s*"\s*(\{[\s\S]*?\})\s*"/gi)) candidates.push(m[1]);
  for (const raw of candidates) {
    try {
      const obj = JSON.parse(pw.unescape(raw));
      if (obj && typeof obj === "object") { Object.assign(merged, obj); found = true; }
    } catch { /* ignore non-JSON alpine expressions */ }
  }
  return found ? merged : null;
}

function isDownloadlink(url) {
  return Boolean(url && (url.includes("download_token=") || url.includes("/files/")));
}

function getDllink(html) {
  const text = String(html ?? "");
  const patterns = [
    /openUrl\(\s*["']((?:https?:)?\/\/[A-Za-z0-9.-]+\.[^/]+\/[^<>"]*?[?&]download_token=[A-Za-z0-9]+[^<>"']*?)["']/i,
    /source\s*:\s*["']((?:https?:)?\/\/[A-Za-z0-9.-]+\.[^/]+\/[^<>"]*?[?&]download_token=[A-Za-z0-9]+[^<>"']*?)["']/i,
    /["']((?:https?:)?\/\/[A-Za-z0-9.-]+\.[^/]+\/[^<>"]*?[?&]download_token=[A-Za-z0-9]+[^<>"']*?)["']/i,
    /"(https?:\/\/[^"]+(?<!\/themes)\/files\/[^"]+)"/i,
  ];
  for (const re of patterns) {
    const m = text.match(re);
    if (m && isDownloadlink(m[1])) return pw.unescape(m[1]);
  }
  return null;
}

function getContinueLink(html) {
  const text = String(html ?? "");
  const map = getDataMap(text);
  if (map?.link && typeof map.link === "string") return map.link;
  const link =
    text.match(/\$\('\.download-timer'\)\.html\("<a href='(https?:\/\/[^<>"]*?)'/i)?.[1] ??
    text.match(/class='btn btn-free'[^>]*href='([^<>"']*?)'>/i)?.[1] ??
    text.match(/<div class="captchaPageTable">\s*<form method="POST" action="(https?:\/\/[^<>"]*?)"/i)?.[1] ??
    text.match(/(https?:\/\/[^/]+\/[^<>"':]*pt=[^<>"']*)["']/i)?.[1] ??
    getDllink(text);
  return link ? pw.unescape(link) : null;
}

function getContinueForm(html, continueLink) {
  const all = pw.forms(html);
  let form = all.find(f => f.action && /pt=/i.test(f.action));
  if (!form) form = all.find(f => fieldValue(f, "submitted") === "1");
  if (!form) form = all.find(f => fieldValue(f, "submitted") !== null);
  if (!form) return null;
  if (continueLink && form.html.includes(continueLink)) return form;
  const out = {
    action: continueLink ?? form.action,
    method: form.method,
    id: form.id,
    name: form.name,
    fields: form.fields.map(f => [...f]),
    html: form.html,
  };
  setField(out, "submit", "Submit");
  if (fieldValue(out, "submitted") === null) setField(out, "submitted", "1");
  if (fieldValue(out, "d") === null) setField(out, "d", "1");
  return out;
}

function regexWaittime(html) {
  const text = String(html ?? "");
  const map = getDataMap(text);
  if (map) {
    const sec = map.seconds ?? map.cooldown;
    if (typeof sec === "number" && Number.isFinite(sec)) return String(Math.floor(sec));
  }
  return (
    text.match(/\$\('\.download-timer-seconds'\)\.html\((\d+)\);/i)?.[1] ??
    text.match(/var\s*seconds\s*=\s*(\d+);/i)?.[1] ??
    null
  );
}

function scanGenericFileSize(html) {
  let clean = String(html ?? "");
  clean = clean.replace(/<title[^>]*>[^<]*<\/title>/gi, "REMOVED_TITLE");
  clean = clean.replace(/<meta[^>]*>[^<]*<\/meta>/gi, "REMOVED_META");
  clean = clean.replace(/<meta[^>]*>/gi, "REMOVED_META");
  const bytes = clean.match(/(?:>\s*|\(\s*|"\s*|\[\s*|\s+)([0-9.]+(?:\s+|&nbsp;)?bytes(?![a-z/]|ps|\s*(?:Storage|Disk|Space|traffic)))/i);
  if (bytes) return bytes[1];
  const unit = clean.match(/(?:>\s*|\(\s*|"\s*|\[\s*|\s+)([0-9.]+(?:\s+|&nbsp;)?(?:TB|GB|MB|KB)(?![a-z/]|ps|\s*(?:Storage|Disk|Space|traffic)))/i);
  return unit ? unit[1] : null;
}

function scanInfo(html, url, id, isInfoPage) {
  const text = String(html ?? "");
  let filename = null, filesizeStr = null;

  const dlName = text.match(/<div class\s*=\s*"[^"]*dl__name"[^>]*>\s*([\s\S]*?)\s*<\/div>/i)?.[1];
  const dlSize = text.match(/<div class\s*=\s*"[^"]*dl__size"[^>]*>\s*([\s\S]*?)\s*(?:<\/div>|·)/i)?.[1];
  if (dlName) filename = pw.unescape(dlName).trim();
  if (dlSize) filesizeStr = pw.unescape(dlSize).trim();
  if (filename && filesizeStr) return { name: filename, size: pw.size(filesizeStr) };

  const betterName =
    text.match(/>\s*File Page Link\s*<\/span>\s*<pre>https?:\/\/[^/]+\/[A-Za-z0-9]+\/([^<]+)<\/pre>/i)?.[1] ??
    text.match(/>\s*(?:Information about|Informação sobre|Informacja o|Nazwa pliku) "([^"]+)"\s*</i)?.[1];
  if (betterName && !filename) filename = pw.unescape(betterName).trim();
  const betterSize = text.match(/Filesize\s*:\s*<\/span>\s*<span>([^<>"]+)</i)?.[1];
  if (betterSize && !filesizeStr) filesizeStr = pw.unescape(betterSize).trim();
  if (filename && filesizeStr) return { name: filename, size: pw.size(filesizeStr) };

  if (isInfoPage || /https?:\/\/[^/]+\/(?:account|register|account\/login|account\/logout)"/i.test(text)) {
    const candidates = [];
    if (filename) candidates.push(filename);
    const pushName = raw => { const n = raw ? pw.unescape(raw).trim() : ""; if (n && !candidates.includes(n)) candidates.push(n); };
    pushName(text.match(/<meta\s*name\s*=\s*"description[^"]*"\s*content\s*=\s*"\s*(?:Information about|informacje o)\s*([^<>"]+)\s*"/i)?.[1]);
    pushName(text.match(/class\s*=\s*"description-1[^"]*"\s*>\s*(?:Information about|informacje o)\s*([^<>"]+)\s*</i)?.[1]);
    pushName(text.match(/(?:Filename|Dateiname|اسم الملف|Nome|Dosya Adı|Nazwa Pliku)\s*:\s*<\/td>\s*<td(?: class="responsiveInfoTable")?>\s*([^<>"]*?)\s*</i)?.[1]);
    const tableData = [...text.matchAll(/class="responsiveInfoTable">([^<>"/]*?)</gi)].map(m => pw.unescape(m[1]).trim());
    if (!candidates.length && tableData[0]) pushName(tableData[0]);
    if (!filesizeStr) {
      filesizeStr = text.match(/(?:Filesize|Dateigröße|حجم الملف|Tamanho|Boyut|Rozmiar Pliku)\s*:\s*<\/td>\s*<td(?:\s*class="responsiveInfoTable")?>\s*([^<>"]*?)\s*</i)?.[1] ?? tableData[1] ?? null;
    }
    let best = null;
    for (const c of candidates) {
      if (!best || (best.includes("...") && !c.includes("...")) || best.length < c.length) best = c;
    }
    filename = best;
  }

  if (!filename || !filesizeStr) {
    const strong = text.match(/<strong>([^<>"]*?) \((\d+(?:,\d+)?(?:\.\d+)? (?:TB|GB|MB|KB|B))\)</i);
    if (!filename && strong) filename = pw.unescape(strong[1]).trim();
    if (!filesizeStr && strong) filesizeStr = strong[2];
  }
  if (!filesizeStr) {
    let forSize = text;
    if (filename) forSize = forSize.replace(new RegExp(escapeRegex(filename), "g"), "REMOVED_FILENAME");
    filesizeStr = scanGenericFileSize(forSize);
  }
  if (!filename && url?.parts?.length >= 2 && id && url.parts[0].toLowerCase() === id.toLowerCase()) {
    filename = url.parts[1];
  }
  return { name: filename ? pw.unescape(filename).trim() : null, size: filesizeStr ? pw.size(pw.unescape(filesizeStr)) : null };
}

function parseWaitSeconds(src) {
  const s = String(src ?? "");
  const h = Number(s.match(/(\d+)\s*hours?/i)?.[1] ?? 0);
  const m = Number(s.match(/(\d+)\s*minutes?/i)?.[1] ?? 0);
  const sec = Number(s.match(/(\d+)\s*(?:seconds?|segundos)/i)?.[1] ?? 0);
  return h || m || sec ? h * 3600 + m * 60 + sec + 1 : 0;
}

function getErrorMsgURL(res) {
  const u = pw.url(res?.url);
  return u?.query?.e ?? null;
}

function checkErrors(res) {
  const html = res?.text ?? "";
  const url = res?.url ?? "";
  const err = getErrorMsgURL(res);
  if (err) {
    if (new RegExp(`${GONE_TEXTS}|Plik nie jest publicznie`, "i").test(err)) {
      throw pw.gone();
    }
    if (/File is not publicly available|Ten plik jest za duży|Aby pobierać pliki tego rozmiaru|must register for a premium|must be a .* user to download/i.test(err)) {
      throw pw.error(err);
    }
    if (/You must wait|Você deve esperar/i.test(err)) {
      const wait = parseWaitSeconds(err) || 900;
      throw pw.retry(wait, err);
    }
    if (/maximum concurrent downloads|Osiągnięto maksymalną liczbę jednoczesnych pobrań/i.test(err)) {
      throw pw.retry(180, err);
    }
    if (/Could not open file for reading/i.test(err)) {
      throw pw.retry(3600, "Server error: Could not open file for reading");
    }
    if (/maximum permitted downloads|maximum download bandwidth|download limit/i.test(err)) {
      throw pw.retry(1800, err);
    }
    throw pw.retry(300, err);
  }
  if (/^https?:\/\/[^/]+\/register(?:\.html)?\?f=/i.test(url)) {
    throw pw.error("Account required to download this file");
  }
  if (/Error: Too many concurrent download requests/i.test(html)) {
    throw pw.retry(180, "Wait before starting new downloads");
  }
  if (/>\s*File is not publicly available/i.test(html)) throw pw.gone();
  if (/^unknown user$/i.test(html.trim())) throw pw.retry(1800, "Server error: Unknown user");
  if (/^ERROR: Wrong IP$/i.test(html.trim())) throw pw.retry(300, "Server error: Wrong IP");

  const waitMatch = html.match(/>\s*(You must wait \d+ minutes?(?: \d+ (?:segundos|seconds))?[^<]*between downloads)/i);
  if (waitMatch) {
    const wait = parseWaitSeconds(waitMatch[1]) || 900;
    throw pw.retry(wait, pw.unescape(waitMatch[1]).trim());
  }
  if (res.status === 429) throw pw.retry(300, "Too many requests (429)");
  if (res.status === 503) throw pw.retry(60, "Server busy (503)");
  if (res.status === 403) throw pw.retry(300, "Server error 403");
}

function isErrorAddress(res) {
  return /\/(?:error|index)\.html/i.test(res?.url ?? "");
}

/** A page that leads to a file: a download table or timer, a next step, or the file's password. */
function isFilePage(res, continueLink) {
  const html = res?.text ?? "";
  if (continueLink || /showFileInformation\((\d+)/i.test(html)) return true;
  if (pw.forms(html).some(f => fieldValue(f, "filePassword") !== null)) return true;
  return /class="downloadPageTable(?:V2)?"|class="download-timer"/i.test(html) && !isErrorAddress(res);
}

/** The site says that the file is not there. JDownloader takes every unknown page for that; here such a page is an error (HOST-11). */
function isOfflineWebsite(res) {
  return res.gone || isErrorAddress(res) || new RegExp(`>\\s*(?:Error:\\s*)?(?:${GONE_TEXTS})`, "i").test(res.text ?? "");
}

function checkFilePage(site, res, continueLink) {
  if (!res.gone && site.isFilePage(res, continueLink)) return;
  if (isOfflineWebsite(res)) throw pw.gone();
  if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
  throw pw.error(`${site.opts.name} did not answer as expected`);
}

/** The kind of refusal a step ends in, or null. */
function refusal(step) {
  try { step(); return null; } catch (e) {
    if (!e.refusal) throw e;
    return e.refusal.kind;
  }
}

async function handleCaptcha(html, form, pageUrl) {
  const scope = form?.html ?? "";
  const full = String(html ?? "");
  if (/cf-turnstile|challenges\.cloudflare\.com\/turnstile/i.test(scope) || /cf-turnstile/i.test(full)) {
    const siteKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!siteKey) throw pw.error("Turnstile CAPTCHA site key not found");
    const token = await pw.captcha({ kind: "turnstile", siteKey, page: pageUrl });
    setField(form, "cf-turnstile-response", token);
    setField(form, "cf-recaptcha-response", token);
    return true;
  }
  if (/h-captcha|hcaptcha\.com/i.test(scope) || /h-captcha/i.test(full)) {
    const siteKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!siteKey) throw pw.error("hCaptcha site key not found");
    const token = await pw.captcha({ kind: "hcaptcha", siteKey, page: pageUrl });
    setField(form, "h-captcha-response", token);
    setField(form, "g-recaptcha-response", token);
    return true;
  }
  if (/g-recaptcha|data-sitekey\s*=/i.test(scope) || /g-recaptcha|data-sitekey\s*=/i.test(full)) {
    const siteKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!siteKey) throw pw.error("reCAPTCHA site key not found");
    const token = await pw.captcha({ kind: "recaptcha2", siteKey, page: pageUrl });
    if (/capcode/i.test(full)) setField(form, "capcode", "false");
    setField(form, "g-recaptcha-response", token);
    return true;
  }
  if (/recaptcha\/api\/noscript\?k=/i.test(full)) throw pw.error("Website uses unsupported reCAPTCHA v1");
  return false;
}

/** The steps of one site: the shared ones, or its own. */
function steps(opts) {
  const doFuid = url => (opts.fuid ? opts.fuid(url, fuid) : fuid(url));
  const hostHeaders = url => (opts.headers ? opts.headers(url) : {});
  const doScanInfo = (html, url, id, isInfo) => {
    const base = scanInfo(html, url, id, isInfo);
    return opts.scanInfo ? opts.scanInfo(html, url, id, base) : base;
  };
  const doGetContinueLink = (html, url) => (opts.getContinueLink ? opts.getContinueLink(html, url, () => getContinueLink(html)) : getContinueLink(html));
  const doRegexWaittime = html => (opts.regexWaittime ? opts.regexWaittime(html, regexWaittime) : regexWaittime(html));
  const doCheckErrors = res => (opts.checkErrors ? opts.checkErrors(res, checkErrors) : checkErrors(res));
  const doIsFilePage = (res, cont) => (opts.isFilePage ? opts.isFilePage(res, cont, isFilePage) : isFilePage(res, cont));

  async function postProcess(res, headers) {
    return opts.postRequest ? opts.postRequest(res, headers) : res;
  }

  async function reqGet(address, headers) {
    return postProcess(await pw.get(address, { headers }), headers);
  }

  async function reqPost(address, form, headers) {
    return postProcess(await pw.post(address, form, { headers }), headers);
  }

  async function doWait(html, t0) {
    const waitStr = doRegexWaittime(html);
    const total = waitStr ? Number(waitStr) : 0;
    if (total <= 0) return;
    const elapsed = Math.floor((Date.now() - t0) / 1000);
    const rem = total - elapsed;
    if (rem > 0) await pw.wait(rem, `${opts.name}: ${rem} s`);
  }

  function makeHeaders(referer, baseHeaders) {
    return opts.noReferer ? Object.assign({}, baseHeaders) : Object.assign({ Referer: referer }, baseHeaders);
  }

  return { opts, hostHeaders, reqGet, reqPost, doWait, makeHeaders, fuid: doFuid, scanInfo: doScanInfo, getContinueLink: doGetContinueLink, regexWaittime: doRegexWaittime, checkErrors: doCheckErrors, isFilePage: doIsFilePage };
}

/** What `list` answers for a page of one file. */
function row(url, name, size, gone = false) {
  return { package: null, files: [{ page: url.href, name, size, folder: [], gone }], folders: [], links: [] };
}

/** The name and size on the info page, or on the file's own page. */
async function list(site, url) {
  const id = site.fuid(url);
  if (!id) throw pw.gone();
  const headers = site.hostHeaders(url);
  if (site.opts.infoPage !== false) {
    const res = await site.reqGet(`${url.origin}/${id}~i`, headers);
    const err = getErrorMsgURL(res);
    if (!err || !/File is not publicly available|Plik nie jest publicznie/i.test(err)) {
      const refused = refusal(() => site.checkErrors(res));
      if (refused) return row(url, null, null, refused === "gone");
      if (isOfflineWebsite(res) || />\s*Status\s*:?\s*<\/[^>]*>\s*<[^>]*>\s*(?:Deleted|Usunięto|Usunięty|Silindi|Çöp)\s*<\//i.test(res.text)) {
        return row(url, null, null, true);
      }
      // Sent to some other page (a login, the front page): the file's own page says more.
      if (res.status < 500 && res.url.includes("~i")) {
        const info = site.scanInfo(res.text, url, id, true);
        return row(url, info.name, info.size);
      }
    }
  }
  const res = await site.reqGet(url.href, headers);
  if (isDirectDownloadResponse(res)) {
    const len = res.headers?.["content-length"];
    return row(url, filenameFromDisposition(res), len && /^\d+$/.test(len) ? Number(len) : null);
  }
  const refused = refusal(() => {
    site.checkErrors(res);
    checkFilePage(site, res, site.getContinueLink(res.text, res.url));
  });
  if (refused) return row(url, null, null, refused === "gone");
  const info = site.scanInfo(res.text, url, id, false);
  return row(url, info.name, info.size);
}

/** From the file's page to its address: up to eight pages of waits and CAPTCHAs. */
async function direct(site, url, password) {
  const { opts } = site;
  const detailsPath = opts.fileDetailsPath ?? "/account/ajax/file_details";
  const id = site.fuid(url);
  if (!id) throw pw.gone();
  const baseHeaders = site.hostHeaders(url);
  let res = await site.reqGet(url.href, baseHeaders);
  if (isDirectDownloadResponse(res)) {
    return { url: res.url, headers: site.makeHeaders(url.href, baseHeaders), connections: opts.connections ?? 1, name: filenameFromDisposition(res) };
  }
  site.checkErrors(res);
  const firstCont = site.getContinueLink(res.text, res.url);
  checkFilePage(site, res, firstCont);
  const info = site.scanInfo(res.text, url, id, false);

  // Old YetiShare password form
  const oldPwForm = pw.forms(res.text).find(f => fieldValue(f, "filePassword") !== null);
  if (oldPwForm) {
    if (!password) throw pw.password();
    setField(oldPwForm, "filePassword", password);
    const action = oldPwForm.action ? (pw.url(oldPwForm.action, res.url)?.href ?? res.url) : res.url;
    res = await site.reqPost(action, oldPwForm.fields, site.makeHeaders(res.url, baseHeaders));
    if (isDirectDownloadResponse(res)) {
      return { url: res.url, headers: site.makeHeaders(url.href, baseHeaders), connections: opts.connections ?? 1, name: filenameFromDisposition(res) ?? info.name };
    }
    if (pw.forms(res.text).some(f => fieldValue(f, "filePassword") !== null)) throw pw.password();
    site.checkErrors(res);
  }

  // Pre-download loop
  let captchaAttempts = 0;
  for (let page = 0; page < 8; page++) {
    const t0 = Date.now();
    let continueLink = null;
    const internalId = res.text.match(/showFileInformation\((\d+)/i)?.[1];
    if (internalId) {
      const detailsUrl = pw.url(detailsPath, res.url)?.href ?? `${url.origin}${detailsPath}`;
      const detailsRes = await site.reqPost(detailsUrl, [["u", internalId], ["p", "true"]], site.makeHeaders(res.url, baseHeaders));
      let html = detailsRes.text;
      try { const j = JSON.parse(detailsRes.text); if (j?.html) html = String(j.html); } catch { /* raw html */ }
      const pwForm = pw.forms(html).find(f => f.id === "folderPasswordForm" || fieldValue(f, "folderPassword") !== null);
      if (pwForm) {
        if (!password) throw pw.password();
        setField(pwForm, "folderPassword", password);
        const pwAction = pwForm.action ? (pw.url(pwForm.action, res.url)?.href ?? res.url) : res.url;
        const pwRes = await site.reqPost(pwAction, pwForm.fields, site.makeHeaders(res.url, baseHeaders));
        let ok = false;
        try { ok = JSON.parse(pwRes.text)?.success === true; } catch { /* ignore */ }
        if (!ok) throw pw.password();
        const d2 = await site.reqPost(detailsUrl, [["u", internalId], ["p", "true"]], site.makeHeaders(res.url, baseHeaders));
        try { const j = JSON.parse(d2.text); if (j?.html) html = String(j.html); } catch { html = d2.text; }
      }
      res = Object.assign({}, res, { text: html });
      continueLink = site.getContinueLink(html, res.url);
      if (!continueLink && new RegExp(`triggerFileDownload\\(${internalId}\\b`).test(html)) {
        const directUrl = `${url.origin}/account/direct_download/${internalId}`;
        return { url: directUrl, headers: site.makeHeaders(res.url, baseHeaders), connections: opts.connections ?? 1, name: info.name };
      }
    } else {
      continueLink = site.getContinueLink(res.text, res.url);
    }

    const continueForm = getContinueForm(res.text, continueLink);
    if (!continueForm && !continueLink) {
      site.checkErrors(res);
      if (/^https?:\/\/[^/]+\/?$/i.test(res.url)) throw pw.error("This file is only available for premium users");
      throw pw.error(`${opts.name} did not give a download link`);
    }

    if (isDownloadlink(continueLink)) {
      await site.doWait(res.text, t0);
      const resolved = pw.url(continueLink, res.url)?.href ?? continueLink;
      return { url: resolved, headers: site.makeHeaders(res.url, baseHeaders), connections: opts.connections ?? 1, name: info.name };
    }

    let didCaptcha = false;
    if (!continueForm) {
      await site.doWait(res.text, t0);
      const nextUrl = pw.url(continueLink, res.url)?.href ?? continueLink;
      res = await site.reqGet(nextUrl, site.makeHeaders(res.url, baseHeaders));
    } else {
      const waitSeconds = Number(site.regexWaittime(res.text) ?? 0);
      const long = waitSeconds > 90;
      if (long) await pw.wait(waitSeconds, `${opts.name}: ${waitSeconds} s`);
      const tc = Date.now();
      didCaptcha = await handleCaptcha(res.text, continueForm, res.url);
      if (!long) await site.doWait(res.text, tc);
      const action = continueForm.action ? (pw.url(continueForm.action, res.url)?.href ?? res.url) : res.url;
      res = await site.reqPost(action, continueForm.fields, site.makeHeaders(res.url, baseHeaders));
    }

    if (isDirectDownloadResponse(res)) {
      return { url: res.url, headers: site.makeHeaders(url.href, baseHeaders), connections: opts.connections ?? 1, name: filenameFromDisposition(res) ?? info.name };
    }
    site.checkErrors(res);
    if (didCaptcha) {
      captchaAttempts++;
      if (captchaAttempts >= 3) throw pw.error("Wrong CAPTCHA");
    }
  }

  site.checkErrors(res);
  throw pw.error(`${opts.name} did not give a download link`);
}

function create(opts) {
  const site = steps(opts);
  return {
    id: opts.id,
    name: opts.name,
    version: opts.version ?? 1,
    domains: opts.domains ?? [],
    takes: opts.takes ?? (url => site.fuid(url) !== null),
    list: url => list(site, url),
    direct: (url, password) => direct(site, url, password),
  };
}

return {
  create,
  fuid,
  scanInfo,
  regexWaittime,
  getContinueLink,
  getContinueForm,
  getDllink,
  isDownloadlink,
  checkErrors,
  isFilePage,
  fieldValue,
  setField,
};
