// Douyin. After JDownloader's DouyinCom.java (svn_trunk r48194).
const c = use("filehosts2-common");

const PATH_RE = /^\/(?:share\/)?video\/(\d+)$/i;

function findAwemeMap(o) {
  if (!o || typeof o !== "object") return null;
  if (Array.isArray(o)) {
    for (const item of o) {
      const found = findAwemeMap(item);
      if (found) return found;
    }
    return null;
  }
  if ("statusCode" in o && "detail" in o) return o;
  for (const k of Object.keys(o)) {
    const found = findAwemeMap(o[k]);
    if (found) return found;
  }
  return null;
}

function fmtDate(sec) {
  const d = new Date(sec * 1000);
  return `${d.getUTCFullYear()}-${String(d.getUTCMonth() + 1).padStart(2, "0")}-${String(d.getUTCDate()).padStart(2, "0")}`;
}

async function fetchVideo(url) {
  const fid = url.path.match(PATH_RE)?.[1];
  const res = await pw.get(`https://www.douyin.com/video/${fid}`);
  if (res.gone) return { gone: true };
  c.checkStatus(res);
  const html = res.text;
  if (/window\.TTGCaptcha\.init|error magic number/i.test(html)) {
    return { check: true };
  }
  const raw = html.match(/<script id="RENDER_DATA" type="application\/json">([^<]+)</)?.[1];
  if (raw) {
    let entries = null;
    const text = pw.unescape(raw);
    try { entries = JSON.parse(text.startsWith("%") ? decodeURIComponent(text) : text); } catch {}
    const aweme = entries ? findAwemeMap(entries) : null;
    if (aweme?.detail) {
      const detail = aweme.detail;
      const username = detail.authorInfo?.nickname || "douyin";
      const dateStr = detail.createTime ? fmtDate(Number(detail.createTime)) : "";
      const name = (dateStr ? `${dateStr}_` : "") + `${username}_${fid}.mp4`;
      const dllink = detail.video?.playApi;
      if (dllink) return { name, dllink };
    }
  }
  return { unknown: true };
}

host({
  id: "douyin",
  name: "Douyin",
  version: 1,
  domains: ["douyin.com", "iesdouyin.com"],
  takes: url => PATH_RE.test(url.path),
  async list(url) {
    const info = await fetchVideo(url);
    if (info.gone) return c.listRow(url.href, null, null, true);
    if (info.check || info.unknown) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name, null, false);
  },
  async direct(url) {
    const info = await fetchVideo(url);
    if (info.gone) throw pw.gone();
    if (info.check) throw pw.error("Douyin uses a check that Pathweft cannot show");
    if (info.unknown) throw pw.error("Douyin did not give a download link");
    return { url: info.dllink, name: info.name, connections: 1 };
  },
});
