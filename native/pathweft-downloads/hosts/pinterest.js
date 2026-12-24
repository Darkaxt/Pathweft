// Pinterest. After JDownloader's hoster/PinterestCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function pinId(url) {
  return (url?.path ?? "").match(/^\/pin\/([A-Za-z0-9\-_]+)\/?$/i)?.[1] ?? null;
}

function extract(html, id) {
  const title = c.cleanName(html.match(/<title>\s*([^<]+)\s*<\/title>/i)?.[1]) ?? id;
  let dl =
    html.match(/"v720P"\s*:\s*\{[^}]*"url"\s*:\s*"(https?:\/\/[^"]+\.mp4[^"]*)"/i)?.[1] ??
    html.match(/fetchpriority="high"\s+href="(https:\/\/[^"]+)"/i)?.[1] ??
    null;
  if (dl) dl = dl.replace(/\\\//g, "/");
  const ext = dl?.match(/(\.[a-z0-9]{2,4})(?:\?|$)/i)?.[1] ?? ".jpg";
  return { name: /\.[a-z0-9]{2,5}$/i.test(title) ? title : `${title}${ext}`, dllink: dl };
}

host({
  id: "pinterest",
  name: "Pinterest",
  version: 1,
  domains: ["pinterest.com", "pinterest.at", "pinterest.de", "pinterest.fr", "pinterest.it", "pinterest.es", "pinterest.co.uk", "pinterest.se"],
  takes: url => pinId(url) !== null,
  async list(url) {
    const id = pinId(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || /"status":"not_found"|Pin not found/i.test(res.text)) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const ex = extract(res.text, id);
    if (!ex.dllink) return c.row(url, null, null, false);
    return c.row(url, ex.name, null);
  },
  async direct(url) {
    const id = pinId(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || /"status":"not_found"|Pin not found/i.test(res.text)) throw pw.gone();
    c.checkStatus(res, "Pinterest");
    const ex = extract(res.text, id);
    if (!ex.dllink) {
      if (/\.m3u8/i.test(res.text)) throw pw.error("Pinterest only streams this file");
      throw pw.error("Pinterest did not give a download link");
    }
    return { url: ex.dllink, headers: { Referer: res.url }, connections: 1, name: ex.name };
  },
});
