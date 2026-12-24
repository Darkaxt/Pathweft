// old-games.com host script. After JDownloader's OldGamesCom.java (https://jdownloader.org).

const c = use("filehosts1-common");

function fid(url) {
  return url.path.match(/^\/(?:getfile|getfree)\/(\d+)$/)?.[1] ?? null;
}

function parseInfo(html, id) {
  let name = html.match(/<title>([^<>"]*?) \(Download, \d+(?:\.\d+)? ?(?:KB|MB|GB)\)<\/title>/)?.[1] ??
    html.match(/<title>(.*?)<\/title>/)?.[1];
  const size = html.match(/(\d+(?:\.\d+)? ?(?:KB|MB|GB))/)?.[1] ?? null;
  if (name && size) name = name.replace(", " + size, "");
  name = c.clean(name);
  return { name: name ? `${id}_${name}` : null, size };
}

host({
  id: "oldgames",
  name: "Old-Games.com",
  version: 1,
  domains: ["old-games.com"],

  takes(url) { return !!fid(url); },

  async list(url) {
    const id = fid(url);
    if (!id) return c.row(url.href, null, null, true);
    const res = await pw.get(`https://www.old-games.com/getfile/${id}`);
    const { name, size } = parseInfo(res.text, id);
    return c.listRes(res, url.href, name, size);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://www.old-games.com/getfile/${id}`);
    c.checkRes(res, "old-games.com");
    const { name } = parseInfo(res.text, id);
    const r2 = await pw.get(`https://www.old-games.com/getfree/${id}`, { headers: { Referer: res.url } });
    if (r2.status === 503 || /Download limit exceeded/i.test(r2.text)) {
      throw pw.retry(600, "Download limit exceeded");
    }
    c.checkRes(r2, "old-games.com");
    const dl = r2.text.match(/"(https?:\/\/[a-z0-9-]+\.old-games\.com\/[^<>"]*?)"/)?.[1] ??
      r2.text.match(/"(https?:\/\/[^<>"]*?)">DOWNLOAD/)?.[1];
    if (!dl) throw pw.error(name ? "old-games.com did not give a download link" : "old-games.com did not answer as expected");
    const wait = Number(r2.text.match(/var count = (\d+);/)?.[1] ?? 0);
    if (wait > 0) await c.waitSeconds(wait, "old-games.com");
    return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
  },
});
