// Bandcamp. After JDownloader's BandCampCom.java (svn_trunk r53400).
const c = use("filehosts2-common");

const PATH_RE = /^\/track\/([a-z0-9\-_]+)$/i;

async function parsePage(url) {
  const res = await pw.get(url.href);
  if (res.gone) return { gone: true };
  c.checkStatus(res);
  const html = res.text;
  if (/>\s*Sorry\s*,\s*that something isn['’]t here|>\s*start at the beginning\s*<\/a>\s*and you'll certainly find what/i.test(html)) {
    return { gone: true };
  }
  const trackId = html.match(/<!-- track id (\d+) -->/)?.[1];
  const rawJson = html.match(/data-tralbum="([^"]+)"/)?.[1];
  if (!rawJson) return { unknown: true };
  let tralbum;
  try { tralbum = JSON.parse(pw.unescape(rawJson)); } catch { return { unknown: true }; }
  const list = Array.isArray(tralbum.trackinfo) ? tralbum.trackinfo : [];
  const item = trackId ? list.find(t => String(t.id) === trackId) : (list.length === 1 ? list[0] : null);
  if (!item) return { unknown: true };

  const artist = pw.unescape(String(item.artist || tralbum.artist || "")).trim();
  const title = pw.unescape(String(item.title || "")).trim();
  const cleanTitle = artist && title.startsWith(artist + " - ") ? title.slice(artist.length + 3) : title;
  const name = (artist && cleanTitle ? `${artist} - ${cleanTitle}` : (title || "track")) + ".mp3";
  const dur = Number(item.duration);
  const size = dur > 0 ? Math.floor((128 * 1024 / 8) * dur) : null;
  const direct = item.file?.["mp3-128"];
  return { name, size, direct: typeof direct === "string" && /^https?:\/\//i.test(direct) ? direct : null };
}

host({
  id: "bandcamp",
  name: "Bandcamp",
  version: 1,
  domains: ["bandcamp.com"],
  takes: url => PATH_RE.test(url.path),
  async list(url) {
    const info = await parsePage(url);
    if (info.gone) return c.listRow(url.href, null, null, true);
    if (info.unknown) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name, info.size, false);
  },
  async direct(url) {
    const info = await parsePage(url);
    if (info.gone) throw pw.gone();
    if (info.unknown) throw pw.error("Bandcamp did not answer as expected");
    if (!info.direct) throw pw.error("Bandcamp requires purchasing this track");
    return { url: info.direct, name: info.name, size: info.size, connections: 1 };
  },
});
