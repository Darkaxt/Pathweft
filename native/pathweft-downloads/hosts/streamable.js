// Streamable. After JDownloader's hoster/StreamableCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9_-]+)$/)?.[1] ?? null;
}

function findObj(o, pred) {
  if (!o || typeof o !== "object") return null;
  if (!Array.isArray(o) && pred(o)) return o;
  for (const v of Array.isArray(o) ? o : Object.values(o)) {
    const r = findObj(v, pred);
    if (r) return r;
  }
  return null;
}

function extract(html, baseUrl) {
  let m1 = null, m2 = null;
  for (const [, raw] of html.matchAll(/<script>self\.__next_f\.push\((.*?)\)<\/script>/gs)) {
    let arr;
    try { arr = JSON.parse(raw); } catch { continue; }
    if (!Array.isArray(arr)) continue;
    for (const item of arr) {
      if (typeof item !== "string") continue;
      const s = item.replace(/^f:/, "");
      if (!s.startsWith("{") && !s.startsWith("[")) continue;
      let obj;
      try { obj = JSON.parse(s); } catch { continue; }
      m1 ??= findObj(obj, x => "@context" in x);
      m2 ??= findObj(obj, x => "shortcode" in x && "width" in x);
    }
  }
  if (!m1 && !m2) return null;
  let title = null, size = null, url = null, offline = false;
  if (m2) {
    title = m2.title ?? null;
    if (m2.files?.mp4) {
      size = typeof m2.files.mp4.size === "number" && m2.files.mp4.size > 0 ? m2.files.mp4.size : null;
      url = m2.files.mp4.url ? (pw.url(String(m2.files.mp4.url), baseUrl)?.href ?? String(m2.files.mp4.url)) : null;
    } else offline = true;
  } else {
    title = m1.name ?? null;
    url = m1.contentUrl ? (pw.url(String(m1.contentUrl), baseUrl)?.href ?? String(m1.contentUrl)) : null;
  }
  const name = title ? String(title).replace(/ \| Streamable$/i, "").trim() + ".mp4" : null;
  return { name, size, url, offline };
}

host({
  id: "streamable",
  name: "Streamable",
  version: 2,
  domains: ["streamable.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.status >= 500) return c.row(url.href, null, null, false);
    const info = extract(res.text, res.url);
    if (!info) return c.row(url.href, null, null, false);
    return c.row(url.href, info.name, info.size, !info.url && info.offline);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "streamable.com");
    const info = extract(res.text, res.url);
    if (!info) throw pw.error("streamable.com did not answer as expected");
    if (!info.url && info.offline) throw pw.gone();
    if (!info.url) throw pw.error("streamable.com did not give a download link");
    return { url: info.url, headers: { Referer: res.url }, connections: 8, name: info.name };
  },
});
