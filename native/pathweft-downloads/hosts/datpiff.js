// DatPiff. After JDownloader's hoster/DatPiffCom.java (https://jdownloader.org).
const c = use("filehosts2-common");
const SONG_RE = /^\/pop-download-track\.php$/i;
const ALBUM_RE = /^\/pop-mixtape-download\.php$/i;
const MIX_RE = /^\/(?:mixtapes-detail\.php|[^<>"]*?-mixtape\.\d+\.html)$/i;

function isOffline(res) {
  return res.gone || />\s*A zip file has not yet been generated\s*<|>\s*Mixtape Not Found\s*<|has been removed<|>\s*The uploader has disabled downloads|>\s*Download Unavailable\s*</i.test(res.text);
}

host({
  id: "datpiff",
  name: "DatPiff",
  version: 1,
  domains: ["datpiff.com"],

  takes(url) {
    return (SONG_RE.test(url.path) && /^\d+$/.test(url.query.id ?? ""))
      || (ALBUM_RE.test(url.path) && /^[a-z0-9]+$/i.test(url.query.id ?? ""))
      || MIX_RE.test(url.path);
  },

  async list(url) {
    const res = await pw.get(url.href);
    if (isOffline(res)) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    if (SONG_RE.test(url.path)) {
      const t = res.text.match(/<span>Download Track<em>([^<>"]+)<\/em>/)?.[1];
      if (!t) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(t).trim()}.mp3`, null, false);
    }
    const fn = res.text.match(/<title>Download Mixtape &quot;(.*?)&quot;<\/title>/)?.[1]
      ?? res.text.match(/<span>Download Mixtape<em>(.*?)<\/em><\/span>/)?.[1]
      ?? res.text.match(/name="title" content="([^<>"]*?)"/)?.[1];
    if (!fn) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, `${pw.unescape(fn).trim()}.zip`, null, false);
  },

  async direct(url) {
    let res = await pw.get(url.href);
    c.checkStatus(res);
    if (isOffline(res)) throw pw.gone();
    if (/>\s*you must be logged in to download mixtapes</i.test(res.text)) throw pw.error("Account required to download this mixtape");
    if (/>\s*This is most likely because the uploader is currently making changes/i.test(res.text)) throw pw.retry(3600, "Currently unavailable");

    if (SONG_RE.test(url.path)) {
      if (/>\s*This track contains commercially-available content/i.test(res.text)) throw pw.error("This track is not downloadable");
      const t = res.text.match(/<span>Download Track<em>([^<>"]+)<\/em>/)?.[1];
      const name = t ? `${pw.unescape(t).trim()}.mp3` : null;
      const form = pw.forms(res.text).find(f => f.id === "loginform");
      if (!form) throw pw.error("DatPiff did not give a download link");
      const sk = c.siteKey(form.html) ?? c.siteKey(res.text);
      if (sk) c.setField(form, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url }));
      else if (/g-recaptcha|recaptcha|h-captcha|cf-turnstile/i.test(form.html)) throw pw.error("DatPiff uses a check that Pathweft cannot show");
      const post = await pw.post(pw.url(form.action || res.url, res.url)?.href ?? res.url, form.fields, { follow: false, headers: { Referer: res.url } });
      c.checkStatus(post);
      const loc = post.headers.location ? pw.url(post.headers.location, post.url)?.href : null;
      if (!loc) throw pw.error("DatPiff did not give a download link");
      return { url: loc, headers: { Referer: res.url }, connections: 1, name };
    }

    const fn = res.text.match(/<title>Download Mixtape &quot;(.*?)&quot;<\/title>/)?.[1]
      ?? res.text.match(/<span>Download Mixtape<em>(.*?)<\/em><\/span>/)?.[1]
      ?? res.text.match(/name="title" content="([^<>"]*?)"/)?.[1];
    const name = fn ? `${pw.unescape(fn).trim()}.zip` : null;

    if (!ALBUM_RE.test(url.path)) {
      const dlId = res.text.match(/openDownload\(\s*'([^<>"']+)/)?.[1];
      if (!dlId) throw pw.error("DatPiff did not give a download link");
      res = await pw.get(`${url.origin}/pop-mixtape-download.php?id=${encodeURIComponent(dlId)}`, { headers: { Referer: res.url } });
      c.checkStatus(res);
    }

    const form = pw.forms(res.text)[0];
    if (!form) throw pw.error("DatPiff did not give a download link");
    if (/g-recaptcha|recaptcha/i.test(form.html)) {
      const sk = c.siteKey(form.html) ?? c.siteKey(res.text);
      if (!sk) throw pw.error("DatPiff uses a check that Pathweft cannot show");
      c.setField(form, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url }));
    }
    const post = await pw.post(pw.url(form.action || res.url, res.url)?.href ?? res.url, form.fields, { follow: false, headers: { Referer: res.url } });
    c.checkStatus(post);
    const loc = post.headers.location ? pw.url(post.headers.location, post.url)?.href : null;
    if (!loc || /pop-mixtape-download\.php\?id=/i.test(loc)) throw pw.error("DatPiff did not give a download link");
    return { url: loc, headers: { Referer: res.url }, connections: 1, name };
  },
});
