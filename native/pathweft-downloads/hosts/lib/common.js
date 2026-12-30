// Shared helpers used across host libraries (row, form fields, site keys, wait/CAPTCHA, JSON).

function row(page, name, size, gone = false) {
  const href = typeof page === "string" ? page : page.href;
  return { package: null, files: [{ page: href, name: name ?? null, size: size ?? null, folder: [], gone: !!gone }], folders: [], links: [] };
}

function fieldValue(form, key) {
  return form?.fields?.find(f => f[0] === key)?.[1] ?? null;
}

function setField(form, key, value) {
  const i = form.fields.findIndex(f => f[0] === key);
  if (i >= 0) form.fields[i][1] = String(value);
  else form.fields.push([key, String(value)]);
}

function siteKey(html, kind) {
  const s = String(html ?? "");
  if (kind === "turnstile") {
    return (
      s.match(/cf-turnstile[^>]*data-sitekey=["']([^"']+)["']/i)?.[1] ??
      s.match(/data-sitekey=["']([^"']+)["'][^>]*cf-turnstile/i)?.[1] ??
      s.match(/data-sitekey\s*=\s*["']?\s*(0x[0-9A-Za-z_-]{10,})/i)?.[1] ??
      s.match(/sitekey\s*[:=]\s*["'](0x[0-9A-Za-z_-]{10,})["']/i)?.[1] ??
      s.match(/data-sitekey\s*=\s*["']([^"']+)["']/i)?.[1] ?? null
    );
  }
  if (kind === "hcaptcha") {
    return (
      s.match(/h-captcha[^>]*data-sitekey=["']([^"']+)["']/i)?.[1] ??
      s.match(/data-sitekey=["']([^"']+)["'][^>]*h-captcha/i)?.[1] ??
      s.match(/hcaptcha\.render\([^)]*sitekey["']?\s*:\s*["']([^"']+)["']/i)?.[1] ??
      s.match(/data-sitekey\s*=\s*["']([^"']+)["']/i)?.[1] ?? null
    );
  }
  return (
    s.match(/g-recaptcha[^>]*data-sitekey=["']([^"']+)["']/i)?.[1] ??
    s.match(/data-sitekey=["']([^"']+)["'][^>]*g-recaptcha/i)?.[1] ??
    s.match(/sitekey["']?\s*[:=]\s*["']([^"']+)["']/i)?.[1] ??
    s.match(/data-sitekey\s*=\s*["']([^"']+)["']/i)?.[1] ?? null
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

// Wait and CAPTCHA together: a short wait runs from when the CAPTCHA is asked, a long one (>90 s) comes first.
async function waitAndCaptcha(seconds, ask, why, overLimitWhy) {
  const w = Math.max(0, Math.ceil(Number(seconds) || 0));
  if (w > 600) throw pw.retry(w, overLimitWhy ?? why);
  if (!ask) {
    if (w > 0) await pw.wait(w, why);
    return null;
  }
  if (w > 90) {
    await pw.wait(w, why);
    return typeof ask === "function" ? await ask() : await pw.captcha(ask);
  }
  const since = Date.now();
  const answer = typeof ask === "function" ? await ask() : await pw.captcha(ask);
  await waitSeconds(w, why, since);
  return answer;
}

async function solveWidgetCaptcha(html, form, pageUrl, opts = {}) {
  if (!form) return false;
  const scope = form.html ?? "";
  const full = String(html ?? "");
  const pre = opts.prefix ? `${opts.prefix} ` : "";
  const keyIn = (a, b) => a.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? b.match(/data-sitekey=["']([^"']+)["']/i)?.[1];

  if (/cf-turnstile|challenges\.cloudflare\.com\/turnstile/i.test(scope) || (opts.fullTurnstile && /cf-turnstile/i.test(full))) {
    const key = keyIn(scope, full);
    if (!key) throw pw.error(`${pre}Turnstile ${opts.prefix ? "" : "CAPTCHA "}site key not found`);
    const token = await pw.captcha({ kind: "turnstile", siteKey: key, page: pageUrl });
    setField(form, "cf-turnstile-response", token);
    if (opts.turnstileRecaptchaField) setField(form, "cf-recaptcha-response", token);
    return true;
  }
  if (/h-captcha|hcaptcha\.com/i.test(scope) || (opts.fullHcaptcha && /h-captcha/i.test(full))) {
    const key = keyIn(scope, full);
    if (!key) throw pw.error(`${pre}hCaptcha site key not found`);
    const token = await pw.captcha({ kind: "hcaptcha", siteKey: key, page: pageUrl });
    setField(form, "h-captcha-response", token);
    setField(form, "g-recaptcha-response", token);
    return true;
  }
  const scopeKey = scope.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
  const hasRecap =
    /g-recaptcha/i.test(scope) ||
    Boolean(scopeKey) ||
    (opts.scopeSiteKey && /data-sitekey\s*=/i.test(scope)) ||
    (opts.fullRecaptcha && (/g-recaptcha/i.test(full) || (opts.fullSiteKey && /data-sitekey\s*=/i.test(full))));
  if (hasRecap) {
    const key = scopeKey ?? full.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!key) throw pw.error(`${pre}reCAPTCHA site key not found`);
    const token = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: pageUrl });
    if (opts.capcodeField && /capcode/i.test(full)) setField(form, "capcode", "false");
    setField(form, "g-recaptcha-response", token);
    return true;
  }
  return false;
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

return { row, fieldValue, setField, siteKey, parseJson, waitSeconds, waitAndCaptcha, solveWidgetCaptcha, isDirect, filenameFromDisposition };
