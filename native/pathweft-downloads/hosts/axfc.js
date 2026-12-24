// AXFC. After JDownloader's hoster/AxfcNet.java (https://jdownloader.org).
const c = use("filehosts2-common");
const PATH_RE = /^\/(u|uploader\/[^/]+\/so)\/(\d+)[^/]*$/;

function cleanUrl(url) {
  return url.origin + url.path.replace(/&.*$/, "");
}

host({
  id: "axfc",
  name: "AXFC",
  version: 1,
  domains: ["axfc.net"],

  takes(url) { return PATH_RE.test(url.path); },

  async list(url) {
    const page = cleanUrl(url);
    const res = await pw.get(page);
    if (res.gone) return c.listRow(url.href, null, null, true);
    if (res.status >= 500 || res.status === 403) return c.listRow(url.href, null, null, false);
    const fn = res.text.match(/name="download"[^>]*>\s*<\/a>\s*<h2>Download \d+\.[^\(]*\(([^<]+)\)\s*<\/h2>/)?.[1];
    const fs = res.text.match(/<b>\s*Size\s*<\/b>\s*<\/span>\s*<span[^>]*>([^<]+)<\/span>/)?.[1];
    if (!fn && !fs) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url, password) {
    const page = cleanUrl(url);
    const res = await pw.get(page);
    c.checkStatus(res);
    if (res.gone) throw pw.gone();
    if (res.status === 403) throw pw.error("AXFC did not answer as expected");
    const fn = res.text.match(/name="download"[^>]*>\s*<\/a>\s*<h2>Download \d+\.[^\(]*\(([^<]+)\)\s*<\/h2>/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    const form = pw.forms(res.text).find(f => f.action && /dl2\.pl/i.test(f.action));
    if (!form) throw pw.error("AXFC did not give a download link");

    let pass = password ?? url.query.key ?? null;
    if (c.getField(form, "keyword") !== null) {
      if (!pass) throw pw.password();
      c.setField(form, "keyword", pass);
    }

    const capPath = res.text.match(/"(\/u\/captcha\.pl[^"]+)"/)?.[1];
    if (capPath) {
      const capUrl = pw.url(capPath, res.url)?.href;
      const code = await pw.captcha({ kind: "image", image: capUrl, page: res.url });
      c.setField(form, "cpt", code);
    }

    const act = pw.url(form.action, res.url)?.href ?? res.url;
    const post = await pw.post(act, form.fields, { headers: { Referer: res.url } });
    c.checkStatus(post);
    if (capPath && />\s*Captcha authentication failed/i.test(post.text)) throw pw.error("Wrong CAPTCHA");
    if (pass && (pw.forms(post.text).some(f => f.action && /dl2\.pl/i.test(f.action)) || />\s*キーワードが正しくありません|>\s*入力されたキーワードが設定されたキーワードと相違しています/.test(post.text))) {
      throw pw.password();
    }

    const cont = post.text.match(/a href="([^"]+)"[^>]*>\s*＜\s*Download/)?.[1];
    if (!cont) throw pw.error("AXFC did not give a download link");
    const dlPage = await pw.get(pw.url(cont, post.url)?.href, { headers: { Referer: post.url } });
    c.checkStatus(dlPage);
    const dllink = dlPage.text.match(/<a href="([^"]+)"[^>]*>\s*To start download/)?.[1];
    if (!dllink) throw pw.error("AXFC did not give a download link");
    return { url: pw.url(dllink, dlPage.url)?.href ?? dllink, headers: { Referer: dlPage.url }, connections: 1, name };
  },
});
