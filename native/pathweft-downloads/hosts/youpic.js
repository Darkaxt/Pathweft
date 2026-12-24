// YouPic. After JDownloader's hoster/YoupicCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  const p = url?.path ?? "";
  return (
    p.match(/^\/[\w-]+\/\d{15,}\/(\d{15,})$/i)?.[1] ??
    p.match(/^\/image\/(\d+)(?:\/[\w-]+)?$/i)?.[1] ??
    null
  );
}

function extract(html, id) {
  let title = c.cleanName(
    html.match(/<meta[^>]+property=["']og:title["'][^>]+content=["']([^"']+)["']/i)?.[1] ??
    html.match(/<title>([^<]+)<\/title>/i)?.[1]
  );
  if (title) {
    title = title.replace(/\s*on YouPic$/i, "").replace(/ — YouPic$/i, "").replace(/ by .+$/, "").trim();
  }
  const name = title ? (/\.[a-z0-9]{2,5}$/i.test(title) ? title : `${title}.jpg`) : `${id}.jpg`;
  let dl =
    html.match(/"(https?:\/\/cdn\.[^/]+\/large\/[^"]+)"/i)?.[1] ??
    html.match(/(\/card\/message\/\d+\/\d+)/i)?.[1] ??
    null;
  if (dl) dl = dl.replace(/\/large\//i, "/huge/");
  return { name, dllink: dl };
}

host({
  id: "youpic",
  name: "YouPic",
  version: 1,
  domains: ["youpic.com"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const ex = extract(res.text, id);
    if (!ex.dllink) return c.row(url, null, null, false);
    return c.row(url, ex.name, null);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkStatus(res, "YouPic");
    const ex = extract(res.text, id);
    if (!ex.dllink) throw pw.error("YouPic did not give a download link");
    return { url: c.absUrl(ex.dllink, res.url), headers: { Referer: res.url }, connections: 1, name: ex.name };
  },
});
