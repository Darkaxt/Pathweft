// Shared helpers for filehosts2 and standalone hosts.

function checkStatus(res) {
  if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
}

function listRow(page, name, size, gone) {
  return {
    package: null,
    files: [{ page, name: name ?? null, size: size ?? null, folder: [], gone: !!gone }],
    folders: [],
    links: [],
  };
}

function setField(form, key, val) {
  const i = form.fields.findIndex(f => f[0] === key);
  if (i >= 0) form.fields[i][1] = String(val);
  else form.fields.push([key, String(val)]);
}

function getField(form, key) {
  return form.fields.find(f => f[0] === key)?.[1] ?? null;
}

function siteKey(html) {
  const s = String(html ?? "");
  return (
    s.match(/data-sitekey\s*=\s*["']([^"']+)["']/i)?.[1] ??
    s.match(/sitekey['"]?\s*[:=]\s*['"]([^'"]+)['"]/i)?.[1] ??
    null
  );
}

async function waitAndCaptcha(waitSec, captchaOpts, why) {
  const w = Math.max(0, Math.ceil(Number(waitSec) || 0));
  if (w > 600) throw pw.retry(w, "Download limit reached");
  if (!captchaOpts) {
    if (w > 0) await pw.wait(w, why);
    return null;
  }
  if (w > 90) {
    await pw.wait(w, why);
    return await pw.captcha(captchaOpts);
  }
  const t0 = Date.now();
  const token = await pw.captcha(captchaOpts);
  if (w > 0) {
    const left = Math.ceil(w - (Date.now() - t0) / 1000);
    if (left > 0) await pw.wait(left, why);
  }
  return token;
}

return { checkStatus, listRow, setField, getField, siteKey, waitAndCaptcha };
