// FastShare. After JDownloader's hoster/FastShareCz.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(\d+|[a-f0-9]{32,})(?:\/[^<>"#/]+)?$/i)?.[1] ?? null;
}

function isGone(res) {
  return /<title>\s*FastShare\.[a-z]+\s*<\/title>|>\s*Tento soubor byl smazán|>\s*Soubor byl smazán/i.test(res.text);
}

function parseInfo(html) {
  const name = html.match(/<h1\s*title\s*=\s*"(.*?)\s*"/)?.[1] ??
    html.match(/<h2><b><span style=color:black;>([^<>"]*?)<\/b><\/h2>/)?.[1] ??
    html.match(/<title>([^<>"]*?)\s*\|\s*FastShare\.[a-z]+\s*<\/title>/)?.[1];
  const size = html.match(/<tr><td>\s*(?:Velikost|Size): <\/td><td style=font-weight:bold>([^<>"]*?)<\/td><\/tr>/i)?.[1] ??
    html.match(/(?:Velikost|Size): ([0-9]+ .*?),/)?.[1] ??
    html.match(/<strong>\s*(?:Velikost|Size) :<\/strong>([^<>"]*?)</i)?.[1] ??
    html.match(/class\s*=\s*"footer-video-size"\s*>\s*(?:<i.*?<\/i>\s*)?([0-9.,]+\s*(?:&nbsp;)?[MBTKG]+)\s*</)?.[1];
  return { name: c.clean(name), size: size ? c.clean(size) : null };
}

host({
  id: "fastshare",
  name: "FastShare",
  version: 1,
  domains: ["fastshare.cloud", "fastshare.live", "fastshare.cz", "fastshare.pl", "netshare.cz", "dinoshare.cz"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const target = url.href.replace(/^http:\/\//i, "https://");
    pw.setCookie(target, "lang", "cs");
    const res = await pw.get(target);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const target = url.href.replace(/^http:\/\//i, "https://");
    pw.setCookie(target, "lang", "cs");
    const res = await pw.get(target);
    c.checkRes(res, "fastshare.cloud", isGone);
    const { name } = parseInfo(res.text);
    const action = res.text.match(/=\s*"(\/free\/[^"]*?)"/)?.[1];
    if (!action) throw pw.error(name ? "fastshare.cloud did not give a download link" : "fastshare.cloud did not answer as expected");
    const cap = res.text.match(/"(\/securimage_show\.php\?sid=[a-z0-9]+)"/)?.[1];
    const fields = [];
    if (cap) {
      const code = await pw.captcha({ kind: "image", image: pw.url(cap, res.url).href, page: res.url });
      fields.push(["code", code]);
    }
    const r2 = await pw.post(pw.url(action, res.url).href, fields, { follow: false, headers: { Referer: res.url } });
    if (/Špatně zadaný kód\. Zkuste to znovu/.test(r2.text)) throw pw.error("Wrong CAPTCHA");
    const loc = r2.headers.location ?? r2.text.match(/<script>\s*top\.location\.href\s*=\s*'(.*?)'\s*;/)?.[1];
    if (!loc) throw pw.error("fastshare.cloud did not give a download link");
    return { url: pw.url(loc, r2.url).href, headers: { Referer: res.url }, connections: 1, name };
  },
});
