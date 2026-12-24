// 10drives. After JDownloader's hoster/TendrivesCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/b\/([A-Za-z0-9]{10,})$/)?.[1] ?? null;
}

function isGone(res) {
  return res.text.trim() === "404" || /<div>\s*File Not Found/i.test(res.text);
}

function parseInfo(html) {
  let name = null, size = null;
  for (const [, tbl] of html.matchAll(/<table class="table">([\s\S]*?)<\/table>/g)) {
    if (!tbl.includes("<th>Filename")) continue;
    const rows = [...tbl.matchAll(/<td>([^<]+)/g)].map(m => m[1]);
    if (rows.length >= 2) { name = rows[0]; size = rows[1]; break; }
  }
  name ??= html.match(/style="font-size: 24px; display: block; color: #1a1a1a; margin-bottom: 10px;">([^<]+)<\/strong>/)?.[1];
  size ??= html.match(/>\s*File Size:([^<]+)<\/span>/)?.[1];
  return { name: c.clean(name), size };
}

host({
  id: "10drives",
  name: "10drives",
  version: 1,
  domains: ["10drives.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "10drives.com", isGone);
    const { name } = parseInfo(res.text);
    const cont = res.text.match(/href="(https:\/\/[^"]+)"[^>]*>\s*Continue/)?.[1];
    if (!cont) throw pw.error(name ? "10drives.com did not give a download link" : "10drives.com did not answer as expected");
    const r2 = await pw.get(cont, { headers: { Referer: res.url } });
    const dl = r2.text.match(/id="lsdwnbtn" href="(https?:\/\/[^"]+)/)?.[1];
    if (!dl) throw pw.error("10drives.com did not give a download link");
    return { url: dl, headers: { Referer: r2.url }, connections: 8, name };
  },
});
