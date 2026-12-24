// DooDrive. After JDownloader's hoster/DoodriveCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/f\/([a-z0-9]+)$/i)?.[1] ?? null;
}

function isOffline(res) {
  return res.gone || /<title>\s*File Not Found|>\s*The file you are trying to download is no longer available|>\s*The file has expired|>\s*The file was deleted by/i.test(res.text);
}

function parseInfo(html) {
  const fn = html.match(/<h1 class="uk-h4 uk-margin-small uk-text-truncate"[^>]*>([^<>"]+)</)?.[1]
    ?? html.match(/>\s*Name:\s*<\/strong>\s*<span[^>]*>\s*([^<>"]+)\s*</)?.[1]
    ?? html.match(/readonly\s*>\s*\[url\s*=\s*https?:\/\/[^/]+\/f\/[a-z0-9]+\s*\]\s*(.*?)\s*\[\/url\]/i)?.[1];
  const fs = html.match(/Download\s*\((\d+(?:\.\d+)? [A-Za-z]+)\)/)?.[1]
    ?? html.match(/File size:\s*<\/strong>\s*<span[^>]*>\s*([^<]+)\s*</)?.[1];
  return { name: fn ? pw.unescape(fn).trim() : null, size: fs ? pw.size(fs) : null };
}

host({
  id: "doodrive",
  name: "DooDrive",
  version: 1,
  domains: ["doodrive.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    pw.setCookie(url.href, "cookieconsent", "1");
    const res = await pw.get(url.href);
    if (isOffline(res)) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const { name, size } = parseInfo(res.text);
    if (!name && size === null) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, name, size, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    pw.setCookie(url.href, "cookieconsent", "1");
    let res = await pw.get(url.href);
    c.checkStatus(res);
    if (isOffline(res)) throw pw.gone();
    const { name } = parseInfo(res.text);

    const step1 = pw.forms(res.text).find(f => c.getField(f, "f") !== null);
    if (!step1) throw pw.error("DooDrive did not give a download link");
    if (/g-recaptcha|recaptcha-submit/i.test(step1.html)) {
      const sk = c.siteKey(step1.html) ?? c.siteKey(res.text);
      if (!sk) throw pw.error("DooDrive uses a check that Pathweft cannot show");
      c.setField(step1, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url }));
    }
    res = await pw.post(pw.url(step1.action || res.url, res.url)?.href ?? res.url, step1.fields, { headers: { Referer: res.url } });
    c.checkStatus(res);

    const step2 = pw.forms(res.text).find(f => c.getField(f, "data") !== null);
    if (!step2) throw pw.error("DooDrive did not give a download link");
    res = await pw.post(pw.url(step2.action || res.url, res.url)?.href ?? res.url, step2.fields, { headers: { Referer: res.url } });
    c.checkStatus(res);

    for (let i = 0; i < 2; i++) {
      const f = pw.forms(res.text).find(x => c.getField(x, "CSRFToken") !== null);
      if (!f) break;
      res = await pw.post(pw.url(f.action || res.url, res.url)?.href ?? res.url, f.fields, { headers: { Referer: res.url } });
      c.checkStatus(res);
    }

    const step5 = pw.forms(res.text).find(f => f.action && /direct-downloader/i.test(f.action));
    if (step5) {
      res = await pw.post(pw.url(step5.action, res.url)?.href ?? res.url, step5.fields, { headers: { Referer: res.url } });
      c.checkStatus(res);
    }

    const dllink = res.text.match(/(https:\/\/[^/]+\/d\/[^"]+)"/)?.[1];
    if (!dllink) throw pw.error("DooDrive did not give a download link");
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
  },
});
