// Xingyaodisk. After JDownloader's hoster/XingyaodiskCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:fs|down)\/([a-z0-9]+)$/i)?.[1] ?? null;
}

function isGone(res) {
  return /404 File does not exist|<title>\s*文件已经被删除/i.test(res.text);
}

function parseInfo(html) {
  let name = html.match(/>\s*文件下载\s*:([^<]+)</i)?.[1];
  if (name) {
    name = c.clean(name);
    const ext = html.match(/src='images\/filetype_\d+\/([a-z0-9]+)\.gif'/)?.[1];
    if (ext && !name.toLowerCase().endsWith("." + ext.toLowerCase())) name += "." + ext;
  }
  let size = html.match(/<span class="h4">(\d+[^<>"]+)<\/span>/)?.[1];
  if (size && !/b/i.test(size)) size += "b";
  return { name, size };
}

host({
  id: "xingyaodisk",
  name: "Xingyaodisk",
  version: 1,
  domains: ["xingyaodisk.com", "xingyaopan.com"],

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
    c.checkRes(res, "xingyaodisk.com", isGone);
    const { name } = parseInfo(res.text);
    const internalId = res.text.match(/add_ref\((\d+)\);/)?.[1];
    if (!internalId) throw pw.error(name ? "xingyaodisk.com did not give a download link" : "xingyaodisk.com did not answer as expected");
    const r2 = await pw.post(`${pw.url(res.url).origin}/ajax.php`, [["action", "load_down_addr5"], ["file_id", internalId]], {
      headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
    });
    const dl = r2.text.match(/true\|.*?a href="(https?:\/\/[^/]+\/dl2\.php[^"]+)/)?.[1] ??
      r2.text.match(/true\|<a href="([^<>"]+)/)?.[1] ??
      r2.text.match(/true\|(https?[^<>"]+)/)?.[1];
    if (!dl) throw pw.error("xingyaodisk.com did not give a download link");
    if (dl.startsWith("vip.php")) throw pw.error("xingyaodisk.com requires a premium account for this file");
    return { url: pw.url(dl, r2.url).href, headers: { Referer: res.url }, connections: 1, name };
  },
});
