// Wikimedia Commons / Wikipedia. After JDownloader's hoster/CommonsWikimediaOrg.java (https://jdownloader.org).
const c = use("filehosts3-common");

function decode(text) {
  try { return decodeURIComponent(text); } catch { return text; }
}

// Only the pages of files: an article is an ordinary page.
function matchUrl(url) {
  const h = (url?.host ?? "").toLowerCase();
  const p = url?.path ?? "";
  if (/^commons\.(?:\w+\.)?wikimedia\.org$/i.test(h)) {
    const m = p.match(/^\/wiki\/(File:[^&]+)$/i);
    return m ? { host: h, title: decode(m[1]) } : null;
  }
  const wm = h.match(/^([a-z]{2})\.wikipedia\.org$/i);
  if (wm) {
    const m = p.match(/^\/wiki\/(?:[^/]+\/media\/([^/]+:.+)|([^/:]+:[^/]+\.[a-z0-9]{3,4}))$/i);
    return m ? { host: h, title: decode(m[1] ?? m[2]) } : null;
  }
  return null;
}

function apiUrl(info) {
  return `https://${info.host}/w/api.php?action=query&format=json&prop=imageinfo&titles=${encodeURIComponent(info.title)}&iiprop=timestamp%7Curl%7Csize%7Cmime%7Cmediatype`;
}

function parseApi(res, info) {
  if (res.gone || /"invalid"/i.test(res.text)) return { gone: true };
  if (res.status >= 400) return { unknown: true, status: res.status };
  let j;
  try { j = JSON.parse(res.text); } catch { return { unknown: true }; }
  const pages = j?.query?.pages;
  if (!pages || typeof pages !== "object") return { unknown: true };
  const page = Object.values(pages)[0];
  if (!page?.imageinfo?.length) return page && "missing" in page ? { gone: true } : { unknown: true };
  const fi = page.imageinfo[0];
  const name = info.title.includes(":") ? info.title.slice(info.title.indexOf(":") + 1) : info.title;
  const size = typeof fi.size === "number" ? fi.size : null;
  const dllink = fi.url ? String(fi.url) : null;
  return { gone: false, name: c.cleanName(name), size, dllink };
}

host({
  id: "wikimedia",
  name: "Wikimedia Commons",
  version: 1,
  domains: ["commons.wikimedia.org", "commons.m.wikimedia.org", "wikipedia.org"],
  takes: url => matchUrl(url) !== null,
  async list(url) {
    const info = matchUrl(url);
    if (!info) throw pw.gone();
    const res = await pw.get(apiUrl(info));
    const p = parseApi(res, info);
    if (p.gone) return c.row(url, null, null, true);
    if (p.unknown) return c.row(url, null, null, false);
    return c.row(url, p.name, p.size);
  },
  async direct(url) {
    const info = matchUrl(url);
    if (!info) throw pw.gone();
    const res = await pw.get(apiUrl(info));
    c.checkStatus(res, "Wikimedia");
    const p = parseApi(res, info);
    if (p.gone) throw pw.gone();
    if (p.unknown) throw pw.error("Wikimedia did not answer as expected");
    if (!p.dllink) throw pw.error("Wikimedia did not give a download link");
    return { url: p.dllink, headers: {}, connections: 1, name: p.name };
  },
});
