// Shared helpers for CAPTCHA file hosts (filehosts1 and standalone ports).
const { row, setField, siteKey, parseJson, waitSeconds, waitAndCaptcha } = use("common");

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

// The site's wait and its CAPTCHA together: a short wait runs from the moment the CAPTCHA is asked, a long one comes first.
function captchaAndWait(seconds, spec, why) {
  return waitAndCaptcha(seconds, spec, why);
}

return { captchaAndWait, row, clean, decode, checkRes, listRes, setField, hasField, formAction, buildGetUrl, submitForm, siteKey, parseJson, waitSeconds };
