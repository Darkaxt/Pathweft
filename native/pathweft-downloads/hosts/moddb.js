// ModDB. After JDownloader's hoster/ModDbCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function takesUrl(url) {
  return /^\/(?:games|mods|engines|groups)\/.+?\/(?:addons|downloads)\/[0-9a-z-]+/i.test(url?.path ?? "");
}

const GONE_RE = /An error has occured|The download requested could not be found/i;

function scanInfo(html) {
  const name = c.cleanName(html.match(/<h5>Filename<\/h5>[\s\S]*?<span class="summary">([\s\S]*?)<\/span>/i)?.[1]);
  const sizeStr =
    html.match(/<h5>Size<\/h5>[\s\S]*?<span class="summary">[\s\S]*?\(([^)]*bytes)\)<\/span>/i)?.[1] ??
    html.match(/<h5>Size<\/h5>[\s\S]*?<span class="summary">([^(]+)\(/i)?.[1];
  return { name, size: sizeStr ? pw.size(sizeStr.replace(/,/g, "")) : null };
}

function findMirror(html) {
  const patterns = [
    /Mirror provided by FDCCDN[\s\S]*?<a href="([^"]+)"/i,
    /Mirror provided by Mod DB[\s\S]*?<a href="([^"]+)"/i,
    /Click to <a href="([^"]+)"/i,
    /"(\/downloads\/mirror\/[^<>"]*?)"/i,
  ];
  for (const re of patterns) {
    const m = html.match(re)?.[1];
    if (m && !m.includes("members/register")) return m;
  }
  return null;
}

host({
  id: "moddb",
  name: "ModDB",
  version: 1,
  domains: ["moddb.com"],
  takes: takesUrl,
  async list(url) {
    if (!takesUrl(url)) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || GONE_RE.test(res.text)) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const info = scanInfo(res.text);
    if (!info.name && !info.size) return c.row(url, null, null, false);
    return c.row(url, info.name, info.size);
  },
  async direct(url) {
    if (!takesUrl(url)) throw pw.gone();
    let res = await pw.get(url.href);
    if (res.gone || GONE_RE.test(res.text)) throw pw.gone();
    c.checkStatus(res, "ModDB");
    const info = scanInfo(res.text);
    const mirrorId =
      res.text.match(/id="downloads(\d+)report"/i)?.[1] ??
      res.text.match(/siteareaid=(\d+)"/i)?.[1] ??
      res.text.match(/start\/(\d+)/i)?.[1];
    if (mirrorId) {
      res = await pw.get(`https://www.moddb.com/downloads/start/${mirrorId}/all`, { headers: { Referer: res.url } });
      c.checkStatus(res, "ModDB");
    }
    const dl = findMirror(res.text);
    if (!dl) throw pw.error("ModDB did not give a download link");
    return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name: info.name };
  },
});
