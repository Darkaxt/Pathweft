// MegaGames. After JDownloader's hoster/MegagamesCom.java (https://jdownloader.org).
const c = use("filehosts2-common");
const TYPE1 = /^\/(?:fixes|mods|trainers|videos)\/([a-z0-9-]+)$/i;
const TYPE2 = /^\/download\/(\d+)\/(\d+)$/i;

host({
  id: "megagames",
  name: "MegaGames",
  version: 1,
  domains: ["megagames.com"],

  takes(url) { return TYPE1.test(url.path) || TYPE2.test(url.path); },

  async list(url) {
    pw.setCookie(url.href, "has_js", "1");
    const res = await pw.get(url.href);
    if (res.gone || /class="messages error"/.test(res.text)) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const fn = TYPE1.test(url.path)
      ? res.text.match(/title="Download ([^<>"]+) now"/)?.[1]
      : res.text.match(/class="title page-title">Download ([^<>"]+)<\/h1>/)?.[1];
    const fs = res.text.match(/File size\s*<\/dt><dd>([^<>"]+)</)?.[1];
    if (!fn && !fs) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url) {
    pw.setCookie(url.href, "has_js", "1");
    let res = await pw.get(url.href);
    c.checkStatus(res);
    if (res.gone || /class="messages error"/.test(res.text)) throw pw.gone();
    const fn = TYPE1.test(url.path)
      ? res.text.match(/title="Download ([^<>"]+) now"/)?.[1]
      : res.text.match(/class="title page-title">Download ([^<>"]+)<\/h1>/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    if (TYPE1.test(url.path)) {
      const cont = res.text.match(/(\/?(?:download|get)\/[^<>"']+)/)?.[1];
      if (!cont) throw pw.error("MegaGames did not give a download link");
      const contUrl = pw.url(cont.startsWith("/") || cont.startsWith("http") ? cont : "/" + cont, res.url)?.href;
      res = await pw.get(contUrl, { headers: { Referer: res.url } });
      c.checkStatus(res);
    }

    const form = pw.forms(res.text).find(f => f.id === "megagames-download-form");
    if (!form) throw pw.error("MegaGames did not give a download link");
    if (/recaptcha/i.test(form.html)) {
      const sk = c.siteKey(form.html) ?? c.siteKey(res.text);
      if (!sk) throw pw.error("MegaGames uses a check that Pathweft cannot show");
      c.setField(form, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url }));
    }
    const post = await pw.post(pw.url(form.action || res.url, res.url)?.href ?? res.url, form.fields, { headers: { Referer: res.url } });
    c.checkStatus(post);
    const hostB64 = post.text.match(/from="([^<>"']+)"/)?.[1];
    let req = post.text.match(/req="([^<>"']+)"/)?.[1];
    if (!hostB64 || !req) throw pw.error("MegaGames did not give a download link");
    if (!/%[0-9a-f]{2}/i.test(req)) req = encodeURIComponent(req);
    const dllink = (use("base64").decode(hostB64) ?? "") + req;
    if (!/^https?:\/\//i.test(dllink)) throw pw.error("MegaGames did not give a download link");
    return { url: dllink, headers: { Referer: post.url }, connections: 1, name };
  },
});
