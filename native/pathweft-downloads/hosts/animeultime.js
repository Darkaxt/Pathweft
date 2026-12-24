// Anime-Ultime. After JDownloader's AnimeUltimeNet.java (svn_trunk r48620).
const c = use("filehosts2-common");

const PATH_RE = /^\/(?:info-0-1\/(\d+)(?:\/([^/#]+))?|ddl\/(\d+)\/orig\/([^/#]+))$/i;

function getFid(url) {
  const m = url.path.match(PATH_RE);
  return m ? (m[1] || m[3]) : null;
}

async function parsePage(url) {
  const fid = getFid(url);
  const res = await pw.get(`https://www.anime-ultime.net/info-0-1/${fid}`);
  if (res.gone) return { gone: true };
  c.checkStatus(res);
  const html = res.text;
  if (/>\s*0 vostfr streaming\s*</i.test(html)) return { gone: true };

  const sizeRaw = html.match(/Taille\s*:\s*([^<>"]*?)<br \/>/i)?.[1];
  let size = null;
  if (sizeRaw !== undefined) {
    const enSize = sizeRaw.replace(/Ko/gi, "Kb").replace(/Mo/gi, "Mb").replace(/Go/gi, "Gb");
    size = pw.size(enSize);
  }
  const title = html.match(/<h1>([^<>"]*?)<\/h1>/i)?.[1];
  const ext = (html.match(/Conteneur\s*:\s*([A-Za-z0-9]+)/i)?.[1] || "mp4").trim();
  const name = title ? `${pw.unescape(title).trim()}.${ext}` : null;
  return { fid, html, name, size };
}

host({
  id: "animeultime",
  name: "Anime-Ultime",
  version: 1,
  domains: ["anime-ultime.net"],
  takes: url => PATH_RE.test(url.path),
  async list(url) {
    const info = await parsePage(url);
    if (info.gone) return c.listRow(url.href, null, null, true);
    return c.listRow(url.href, info.name, info.size, false);
  },
  async direct(url) {
    const info = await parsePage(url);
    if (info.gone) throw pw.gone();
    const { fid, html, name, size } = info;
    const direct = html.match(new RegExp(`(/ddl/${fid}/orig/[^/#"]+)"`))?.[1];
    if (direct) {
      return { url: `https://www.anime-ultime.net${direct}`, name: name || `${fid}.mp4`, size, connections: 1 };
    }
    const headers = {
      Accept: "application/json, text/javascript, */*; q=0.01",
      "X-Requested-With": "XMLHttpRequest",
    };
    const body = { idfile: fid, type: "orig" };
    const r1 = await pw.post("https://www.anime-ultime.net/ddl/authorized_download.php", body, { headers });
    c.checkStatus(r1);
    let d1;
    try { d1 = JSON.parse(r1.text); } catch { throw pw.error("Anime-Ultime did not answer as expected"); }
    let dllink = d1?.link;
    if (!dllink) {
      const waitSec = Number(d1?.wait) || 0;
      await c.waitAndCaptcha(waitSec, null, "Anime-Ultime makes free downloads wait");
      const r2 = await pw.post("https://www.anime-ultime.net/ddl/authorized_download.php", body, { headers });
      c.checkStatus(r2);
      let d2;
      try { d2 = JSON.parse(r2.text); } catch { throw pw.error("Anime-Ultime did not answer as expected"); }
      dllink = d2?.link;
      if (!dllink) throw pw.retry(60, "Anime-Ultime says the wait was too short");
    }
    return { url: dllink, name: name || `${fid}.mp4`, size, connections: 1 };
  },
});
