// Shared helpers for CAPTCHA file hosts (filehosts1 and standalone ports).

function row(page, name, size, gone = false) {
  return { package: null, files: [{ page, name: name ?? null, size: size ?? null, folder: [], gone: !!gone }], folders: [], links: [] };
}

function clean(s) {
  return s == null ? null : pw.unescape(String(s)).trim() || null;
}

// A name out of an address; a stray % leaves it as it is.
function decode(s) {
  try { return decodeURIComponent(s); } catch { return s; }
}

function checkRes(res, siteName, isGone) {
  if (res.gone || (isGone && isGone(res))) throw pw.gone();
  if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
}

function listRes(res, page, name, size, isGone) {
  if (res.gone || (isGone && isGone(res))) return row(page, null, null, true);
  if (res.status >= 500) return row(page, null, null, false);
  return row(page, clean(name), typeof size === "number" ? size : (size ? pw.size(size) : null), false);
}

function setField(form, key, value) {
  const i = form.fields.findIndex(f => f[0] === key);
  if (i >= 0) form.fields[i][1] = String(value);
  else form.fields.push([key, String(value)]);
}

function hasField(form, key) {
  return form.fields.some(f => f[0] === key);
}

function formAction(form, baseUrl) {
  return form.action ? (pw.url(form.action, baseUrl)?.href ?? baseUrl) : baseUrl;
}

function buildGetUrl(action, fields) {
  const qs = fields.map(([k, v]) => `${encodeURIComponent(k)}=${encodeURIComponent(v)}`).join("&");
  if (!qs) return action;
  return action + (action.includes("?") ? "&" : "?") + qs;
}

async function submitForm(form, baseUrl, options = {}) {
  const action = formAction(form, baseUrl);
  if (form.method === "GET") return pw.get(buildGetUrl(action, form.fields), options);
  return pw.post(action, form.fields, options);
}

function siteKey(html, kind) {
  const s = String(html ?? "");
  if (kind === "turnstile") {
    return (
      s.match(/cf-turnstile[^>]*data-sitekey=["']([^"']+)["']/i)?.[1] ??
      s.match(/data-sitekey=["']([^"']+)["'][^>]*cf-turnstile/i)?.[1] ??
      s.match(/data-sitekey\s*=\s*["']?\s*(0x[0-9A-Za-z_-]{10,})/i)?.[1] ??
      s.match(/sitekey\s*[:=]\s*["'](0x[0-9A-Za-z_-]{10,})["']/i)?.[1] ??
      s.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? null
    );
  }
  if (kind === "hcaptcha") {
    return (
      s.match(/h-captcha[^>]*data-sitekey=["']([^"']+)["']/i)?.[1] ??
      s.match(/data-sitekey=["']([^"']+)["'][^>]*h-captcha/i)?.[1] ??
      s.match(/hcaptcha\.render\([^)]*sitekey["']?\s*:\s*["']([^"']+)["']/i)?.[1] ??
      s.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? null
    );
  }
  return (
    s.match(/g-recaptcha[^>]*data-sitekey=["']([^"']+)["']/i)?.[1] ??
    s.match(/data-sitekey=["']([^"']+)["'][^>]*g-recaptcha/i)?.[1] ??
    s.match(/sitekey["']?\s*[:=]\s*["']([^"']+)["']/i)?.[1] ??
    s.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? null
  );
}

function parseJson(text, siteName) {
  try { return JSON.parse(text); } catch { throw pw.error(`${siteName} did not answer as expected`); }
}

async function waitSeconds(seconds, why, since) {
  let left = Math.ceil(Number(seconds) || 0);
  if (since != null) left -= Math.floor((Date.now() - since) / 1000);
  if (left > 600) throw pw.retry(left, why);
  if (left > 0) await pw.wait(left, why);
}

// The site's wait and its CAPTCHA together: a short wait runs from the moment the CAPTCHA is asked, a long one comes first.
async function captchaAndWait(seconds, spec, why) {
  const wait = Number(seconds) || 0;
  if (wait > 90) await waitSeconds(wait, why);
  const since = Date.now(), answer = await pw.captcha(spec);
  if (wait <= 90) await waitSeconds(wait, why, since);
  return answer;
}

return { captchaAndWait, row, clean, decode, checkRes, listRes, setField, hasField, formAction, buildGetUrl, submitForm, siteKey, parseJson, waitSeconds };
