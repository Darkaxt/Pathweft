// DLUpload. After JDownloader's hoster/DluploadCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:Download\/)?file(?:Detail)?\/([A-Za-z0-9]+)$/i)?.[1] ?? null;
}

function isOffline(res) {
  return res.gone || />\s*Sorry, there's nothing at this address/i.test(res.text);
}

host({
  id: "dlupload",
  name: "DLUpload",
  version: 1,
  domains: ["dlupload.com", "dlsharefile.com", "khabarbabal.online"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const page = `https://dlupload.com/FileDetail/${id}`;
    const res = await pw.get(page);
    if (isOffline(res)) return c.listRow(page, null, null, true);
    if (res.status >= 500) return c.listRow(page, null, null, false);
    const fn = res.text.match(/<title>\s*DLUpload -(.*?)<\/title>/)?.[1]?.trim() || null;
    const fs = res.text.match(/>File Size\s*<\/td>\s*<td[^>]*>([^<>"]+)<\/td>/)?.[1];
    if (!fn && /<h4[^>]*>File Information<\/h4>/i.test(res.text)) return c.listRow(page, null, null, true);
    if (!fn && !fs) return c.listRow(page, null, null, false);
    return c.listRow(page, fn ? pw.unescape(fn) : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const page = `https://dlupload.com/FileDetail/${id}`;
    const res = await pw.get(page);
    c.checkStatus(res);
    if (isOffline(res)) throw pw.gone();
    const fn = res.text.match(/<title>\s*DLUpload -(.*?)<\/title>/)?.[1]?.trim() || null;
    if (!fn && /<h4[^>]*>File Information<\/h4>/i.test(res.text)) throw pw.gone();
    const name = fn ? pw.unescape(fn) : null;

    pw.setCookie(res.url, "RedirectCookies", "FilePage2");
    const page2 = await pw.get(`https://dlupload.com/FilePage2/${id}`, { headers: { Referer: res.url } });
    c.checkStatus(page2);
    const form = pw.forms(page2.text).find(f => f.action && /\/Download\//i.test(f.action));
    if (!form) throw pw.error("DLUpload did not give a download link");
    c.setField(form, "ContinentName", "");
    c.setField(form, "CountryName", "");
    c.setField(form, "CityName", "");
    const sk = c.siteKey(form.html) ?? c.siteKey(page2.text);
    if (sk) {
      const token = await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: page2.url });
      c.setField(form, "g-recaptcha-response", token);
    } else if (/g-recaptcha|recaptcha|h-captcha|cf-turnstile/i.test(form.html)) {
      throw pw.error("DLUpload uses a check that Pathweft cannot show");
    }
    pw.setCookie(page2.url, "RedirectCookies", "FilePage3");
    const action = pw.url(form.action, page2.url)?.href ?? page2.url;
    const post = await pw.post(action, form.fields, { follow: false, headers: { Referer: page2.url } });
    c.checkStatus(post);
    const loc = post.headers.location ? pw.url(post.headers.location, post.url)?.href : null;
    if (loc && /\/user\/login/i.test(loc)) throw pw.error("Login required to download this file");
    if (!loc) throw pw.error("DLUpload did not give a download link");
    return { url: loc, headers: { Referer: page2.url }, connections: 1, name };
  },
});
