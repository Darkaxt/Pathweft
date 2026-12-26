// Shared helpers for filehosts3, imagehosts and standalone hosts.

function row(url, name, size, gone = false) {
  return { package: null, files: [{ page: url.href, name: name ?? null, size: size ?? null, folder: [], gone }], folders: [], links: [] };
}

function fieldValue(form, name) {
  return form?.fields?.find(f => f[0] === name)?.[1] ?? null;
}

function setField(form, name, value) {
  const idx = form.fields.findIndex(f => f[0] === name);
  if (idx >= 0) form.fields[idx][1] = value;
  else form.fields.push([name, value]);
}

function absUrl(href, base) {
  if (!href) return null;
  return pw.url(pw.unescape(String(href)).trim(), base)?.href ?? null;
}

function isDirect(res) {
  if (typeof res?.file === "boolean") return res.file;
  const cd = res?.headers?.["content-disposition"] ?? "";
  if (/attachment/i.test(cd)) return true;
  const ct = (res?.headers?.["content-type"] ?? "").toLowerCase();
  return Boolean(ct && !ct.includes("text/html") && !ct.includes("application/xhtml") && !ct.includes("application/json") && !ct.includes("text/plain") && !ct.includes("application/xml"));
}

function filenameFromDisposition(res) {
  const cd = res?.headers?.["content-disposition"] ?? "";
  const m = cd.match(/filename\*?=(?:UTF-8''|"?)([^";\r\n]+)/i);
  if (!m) return null;
  try { return decodeURIComponent(m[1].trim()); } catch { return m[1].trim(); }
}

function contentLength(res) {
  const len = res?.headers?.["content-length"];
  return len && /^\d+$/.test(len) ? Number(len) : null;
}

function checkStatus(res, name) {
  if (res.gone) throw pw.gone();
  if (res.status === 429) throw pw.retry(300, "Too many requests (429)");
  if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
  if (res.status >= 400) throw pw.error(`${name} did not answer as expected`);
}

function listFail(url, res, isGone) {
  if (isGone || res.gone) return row(url, null, null, true);
  return row(url, null, null, false);
}

function directFail(res, name, isGone) {
  if (isGone || res.gone) throw pw.gone();
  if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
  throw pw.error(`${name} did not answer as expected`);
}

async function handleCaptcha(html, form, pageUrl, name) {
  if (!form) throw pw.error(`${name} did not give a download link`);
  const scope = form.html ?? "";
  const full = String(html ?? "");
  if (/cf-turnstile|challenges\.cloudflare\.com\/turnstile/i.test(scope) || /cf-turnstile/i.test(full)) {
    const siteKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!siteKey) throw pw.error(`${name} Turnstile site key not found`);
    const token = await pw.captcha({ kind: "turnstile", siteKey, page: pageUrl });
    setField(form, "cf-turnstile-response", token);
    return true;
  }
  if (/h-captcha|hcaptcha\.com/i.test(scope) || /h-captcha/i.test(full)) {
    const siteKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!siteKey) throw pw.error(`${name} hCaptcha site key not found`);
    const token = await pw.captcha({ kind: "hcaptcha", siteKey, page: pageUrl });
    setField(form, "h-captcha-response", token);
    setField(form, "g-recaptcha-response", token);
    return true;
  }
  if (/g-recaptcha|data-sitekey\s*=/i.test(scope) || /g-recaptcha/i.test(full)) {
    const siteKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!siteKey) throw pw.error(`${name} reCAPTCHA site key not found`);
    const token = await pw.captcha({ kind: "recaptcha2", siteKey, page: pageUrl });
    setField(form, "g-recaptcha-response", token);
    return true;
  }
  return false;
}

function cleanName(raw) {
  if (!raw) return null;
  const s = pw.unescape(String(raw)).replace(/[\r\n\t]+/g, " ").trim();
  return s || null;
}

function jsonParse(text, name) {
  try { return JSON.parse(text); } catch { throw pw.error(`${name} did not answer as expected`); }
}

// The site's own address for a missing file; any other page it leads to says nothing about the file (HOST-11).
function goneAddress(res, id) {
  return !res.url.includes(id) && /\/(?:404|410|error|not[-_]?found|deleted|removed)\b/i.test(res.url);
}

return {
  goneAddress,
  row,
  fieldValue,
  setField,
  absUrl,
  isDirect,
  filenameFromDisposition,
  contentLength,
  checkStatus,
  listFail,
  directFail,
  handleCaptcha,
  cleanName,
  jsonParse,
};
