// Newgrounds. After JDownloader's NewgroundsCom.java (svn_trunk r54308).
const c = use("filehosts2-common");

const PATH_RE = /^\/(?:portal\/view\/|audio\/listen\/)(\d+)$/i;

async function parsePage(url) {
  const fid = url.path.match(PATH_RE)?.[1];
  const res = await pw.get(url.href);
  if (res.status === 429) return { retry: "Newgrounds rate limit (429)" };
  if (res.gone) return { gone: true };
  c.checkStatus(res);
  const html = res.text;
  if (/>\s*This entry was/i.test(html)) return { gone: true };
  if (/class\s*=\s*"adult-only-error"/i.test(html)) {
    return { fid, adultOnly: true, name: `${fid}.mp4`, dllink: null };
  }

  let title = html.match(/property="og:title"\s+content="([^"]+)"/i)?.[1]
    || html.match(/content="([^"]+)"\s+property="og:title"/i)?.[1];
  const artist = html.match(/<h4[^>]*>\s*<[^>]+>([^<]*)<\/a>[^~]*?<em>(?:Artist|Author|Programming)/i)?.[1];
  if (title) title = pw.unescape(title).trim();
  if (title && artist) title = `${title} by ${pw.unescape(artist).trim()}`;

  let dllink = null;
  let ext = null;
  const embedUrl = html.match(/embedController\s*\(\s*\[\s*\{\s*"url"\s*:\s*"(https?:[^"]+)"/)?.[1];
  if (/\/audio\/listen\//i.test(url.path)) {
    dllink = `https://www.newgrounds.com/audio/download/${fid}`;
    ext = ".mp3";
  } else if (embedUrl) {
    dllink = embedUrl.replace(/\\/g, "");
  } else {
    const vRes = await pw.get(`https://www.newgrounds.com/portal/video/${fid}`, {
      headers: { "x-requested-with": "XMLHttpRequest" },
    });
    if (vRes.status === 429) return { retry: "Newgrounds rate limit (429)" };
    if (vRes.gone) return { gone: true };
    c.checkStatus(vRes);
    let data;
    try { data = JSON.parse(vRes.text); } catch { return { unknown: true }; }
    if (data?.title) title = String(data.title);
    const sources = data?.sources || {};
    let bestQ = 0;
    for (const [key, arr] of Object.entries(sources)) {
      const src = Array.isArray(arr) && arr[0]?.src;
      if (!src) continue;
      let qStr = key;
      if (!/^\d+p$/i.test(qStr)) {
        const pm = src.match(/(\d{3,4})p\.mp4/i);
        if (pm) qStr = pm[1] + "p";
        else if (qStr === "4k") qStr = "2160p";
        else if (qStr === "2k") qStr = "1440p";
        else continue;
      }
      const q = parseInt(qStr, 10);
      if (q > bestQ) { bestQ = q; dllink = src; }
    }
  }
  if (!dllink) return { unknown: true };
  if (!ext) {
    const em = dllink.match(/\.(mp4|mp3|swf|webm|m4a|flv)(?:[?#]|$)/i);
    ext = em ? "." + em[1].toLowerCase() : ".mp4";
  }
  const base = title ? `${title}_${fid}` : fid;
  const name = base.toLowerCase().endsWith(ext) ? base : base + ext;
  return { fid, adultOnly: false, name, dllink };
}

host({
  id: "newgrounds",
  name: "Newgrounds",
  version: 1,
  domains: ["newgrounds.com"],
  takes: url => PATH_RE.test(url.path),
  async list(url) {
    const info = await parsePage(url);
    if (info.gone) return c.listRow(url.href, null, null, true);
    if (info.retry || info.unknown) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name, null, false);
  },
  async direct(url) {
    const info = await parsePage(url);
    if (info.gone) throw pw.gone();
    if (info.retry) throw pw.retry(120, info.retry);
    if (info.adultOnly) throw pw.error("Newgrounds requires an account for adult-only content");
    if (info.unknown) throw pw.error("Newgrounds did not give a download link");
    await pw.wait(30);
    return { url: info.dllink, name: info.name, connections: 1 };
  },
});
