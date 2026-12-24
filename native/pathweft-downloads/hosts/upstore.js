// Upstore. After JDownloader's hoster/UpstoRe.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  const m = (url?.path ?? "").match(/^\/([A-Za-z0-9]{2,})(?:\/([^/]+))?$/);
  if (!m || /^(?:faq|terms|dmca|privacy|premium|contacts|imprint)$/i.test(m[1])) return null;
  return m[1];
}

function isOffline(res) {
  return res.gone || />\s*File not found<|>File was deleted by owner or due to a violation of service rules\.|>SmartErrors powered by/i.test(res.text);
}

function checkErrors(res) {
  c.checkStatus(res);
  if (isOffline(res)) throw pw.gone();
  const t = res.text;
  const waitMin = t.match(/Please wait (\d+) minutes before downloading next file/)?.[1];
  if (waitMin) throw pw.retry((Number(waitMin) + 1) * 60, `Please wait ${waitMin} minutes`);
  if (/File size is larger than|it can be downloaded only with premium|>\s*This file is available only for Premium users/i.test(t)) {
    throw pw.error("This file is available only for Premium users");
  }
  if (/>\s*Server for free downloads is overloaded<|Sorry, download server with your file is temporarily unavailable/i.test(t)) {
    throw pw.retry(1800, "Server for free downloads is overloaded");
  }
  if (/>\s*Server with file not found</i.test(t)) throw pw.retry(3600, "Server with file not found");
  const err = t.match(/<span class="error"[^>]*>(.*?)<\/span>/i)?.[1];
  if (err && /No slots for free users|Under maintenance/i.test(err)) throw pw.retry(600, pw.unescape(err).trim());
}

host({
  id: "upstore",
  name: "Upstore",
  version: 1,
  domains: ["upstore.net", "upsto.re"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const page = `https://upstore.net/${id}`;
    pw.setCookie(page, "lang", "en");
    const res = await pw.get(page);
    if (isOffline(res)) return c.listRow(page, null, null, true);
    if (res.status >= 500) return c.listRow(page, null, null, false);
    const info = res.text.match(/<h2 style="margin:0">([^<]+)<\/h2>\s*<div class="comment">([^<]+)</);
    const fn = info?.[1] ?? res.text.match(/<title>Download file ([^<>"]*?) &mdash; Upload, store &amp; share your files on/)?.[1];
    const fs = info?.[2];
    if (!fn && !fs) return c.listRow(page, null, null, false);
    return c.listRow(page, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const page = `https://upstore.net/${id}`;
    pw.setCookie(page, "lang", "en");
    let res = await pw.get(page);
    checkErrors(res);
    const info = res.text.match(/<h2 style="margin:0">([^<]+)<\/h2>\s*<div class="comment">([^<]+)</);
    const fn = info?.[1] ?? res.text.match(/<title>Download file ([^<>"]*?) &mdash; Upload, store &amp; share your files on/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    const slowForm = pw.forms(res.text).find(f => f.fields.some(p => /Slow download/i.test(p[1])));
    if (slowForm) {
      const sVal = c.getField(slowForm, "s") ?? "";
      await pw.wait(6, "Upstore terms wait");
      const terms = await pw.get(`https://upstore.net/main/acceptterms/?s=${encodeURIComponent(sVal)}&ajax=1`, { headers: { Referer: res.url } });
      c.checkStatus(terms);
      const tVal = terms.text.match(/name=t\]'\)\.val\('(\d+)/)?.[1];
      const hAdd = terms.text.match(/\+'(.*?)'/)?.[1];
      if (!tVal || hAdd == null) throw pw.error("Upstore did not give a download link");
      c.setField(slowForm, "t", tVal);
      const oldH = c.getField(slowForm, "h") ?? "";
      c.setField(slowForm, "h", oldH.slice(0, 10) + hAdd);
      await pw.wait(6, "Upstore download wait");
      const act = pw.url(slowForm.action || res.url, res.url)?.href ?? res.url;
      res = await pw.post(act, slowForm.fields, { headers: { Referer: res.url } });
      checkErrors(res);
    }

    const capForm = pw.forms(res.text).find(f => f.fields.some(p => /Get download link/i.test(p[1])));
    if (!capForm) throw pw.error("Upstore did not give a download link");
    const waitSec = Number(res.text.match(/var sec = (\d+)/)?.[1] ?? 0);
    const sk = c.siteKey(capForm.html) ?? c.siteKey(res.text);
    if (/h-captcha|hcaptcha/i.test(res.text) && sk) {
      const token = await c.waitAndCaptcha(waitSec ? waitSec + 1 : 0, { kind: "hcaptcha", siteKey: sk, page: res.url }, "Upstore free download wait");
      c.setField(capForm, "kpw", "spam");
      c.setField(capForm, "antispam", "spam");
      c.setField(capForm, "g-recaptcha-response", token);
      c.setField(capForm, "h-captcha-response", token);
    } else if (waitSec > 0) {
      await pw.wait(Math.min(waitSec + 1, 600), "Upstore free download wait");
    }

    const act2 = pw.url(capForm.action || res.url, res.url)?.href ?? res.url;
    const dlRes = await pw.post(act2, capForm.fields, { headers: { Referer: res.url } });
    c.checkStatus(dlRes);
    if (/limit for today|several files recently/i.test(dlRes.text)) throw pw.retry(10800, "Download limit reached");
    const dllink = dlRes.text.match(/<div style="margin: 10px auto 20px" class="center">\s*<a href="(https?:\/\/[^<>"]*?)"/)?.[1]
      ?? dlRes.text.match(/"(https?:\/\/d\d+\.[^/]+\/l\/[^<>"]*?)"/)?.[1];
    if (!dllink) {
      checkErrors(dlRes);
      throw pw.error("Upstore did not give a download link");
    }
    return { url: dllink, headers: { Referer: dlRes.url }, connections: 1, name };
  },
});
