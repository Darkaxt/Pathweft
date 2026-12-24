// Streamtape. After JDownloader's hoster/StreamtapeCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:v|e)\/([A-Za-z0-9\-_]+)/i)?.[1] ?? null;
}

function scanInfo(html, id) {
  let name = null;
  const safe = html.match(/"showtitle":"([^"]+)"/i)?.[1];
  if (safe) {
    try { name = JSON.parse(`"${safe}"`); } catch { name = safe; }
  } else {
    name = c.cleanName(html.match(/name="og:title"\s+content="([^<>"]+)"/i)?.[1]);
  }
  if (name && !/\.[a-z0-9]{2,5}$/i.test(name)) name += ".mp4";
  let sizeStr = html.match(/<p class="subheading">([^<>"]+)<\/p>/i)?.[1];
  if (sizeStr) sizeStr = sizeStr.replace(/,/g, "");
  return { name: name ?? `${id}.mp4`, size: sizeStr ? pw.size(sizeStr) : null };
}

host({
  id: "streamtape",
  name: "Streamtape",
  version: 1,
  domains: [
    "streamtape.com", "streamtape.cc", "streamtape.net", "streamtape.to",
    "tapecontent.net", "strtape.tech", "strcloud.in", "strcloud.club",
    "strcloud.link", "shavetape.cash", "streamta.pe", "strtpe.link",
    "streamadblocker.xyz", "strtape.cloud", "tapeadvertisement.com",
    "streamta.site", "streamtape.xyz", "watchadsontape.com", "advtpe.com", "tpead.net",
  ],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || />\s*Video not found/i.test(res.text)) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const info = scanInfo(res.text, id);
    if (!/"showtitle":|name="og:title"|id=[^"'&]*&expires=/i.test(res.text)) return c.row(url, null, null, false);
    return c.row(url, info.name, info.size);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || />\s*Video not found/i.test(res.text)) throw pw.gone();
    c.checkStatus(res, "Streamtape");
    const info = scanInfo(res.text, id);
    const raw = res.text.match(/(id=[^"'&]*&expires=\d+&ip=[^"'&]*&token=[^"'&]*?)(?:'|"|<)/i)?.[1];
    if (!raw) throw pw.error("Streamtape did not give a download link");
    let queryStr = pw.unescape(raw) + "&stream=1";
    const corrected = res.text.match(/document\.getElementById[^<]*&token=([A-Z0-9\-_]+)/i)?.[1];
    if (corrected) queryStr = queryStr.replace(/token=[^&]*/i, `token=${corrected}`);
    return { url: `https://streamtape.com/get_video?${queryStr}`, headers: { Referer: res.url }, connections: 1, name: info.name };
  },
});
