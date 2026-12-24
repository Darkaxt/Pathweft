// Pixabay. After JDownloader's hoster/PixaBayCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:en\/)?(?:(?:photos|gifs|illustrations|vectors|images\/download)\/)?([a-z0-9-]+)-(\d+)\/?$/i)?.[2] ?? null;
}

function extract(html, id) {
  const dl =
    html.match(/id="media_container"\s+class="init"[^>]*>\s*<img src="(https?:\/\/[^"]+)"/i)?.[1] ??
    html.match(/(https?:\/\/cdn[^<>"\s]+)\s*1\.333x/i)?.[1] ??
    html.match(/(https?:\/\/cdn[^<>"\s]+)\s*1x/i)?.[1] ??
    null;
  const title = c.cleanName(html.match(/<title>\s*([^<>]*?)\s*(?:-\s*Free \w+ on Pixabay)?\s*<\/title>/i)?.[1]) ?? id;
  const ext = dl?.match(/(\.[a-z0-9]{2,4})(?:\?|$)/i)?.[1] ?? ".jpg";
  return { name: /\.[a-z0-9]{2,5}$/i.test(title) ? title : `${title}${ext}`, dllink: dl };
}

host({
  id: "pixabay",
  name: "Pixabay",
  version: 1,
  domains: ["pixabay.com"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = /\/images\/download\//i.test(url.path) ? `https://pixabay.com/dummy-${id}` : url.href;
    const res = await pw.get(target);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400 || res.url.includes("?")) return c.row(url, null, null, false);
    const ex = extract(res.text, id);
    if (!ex.dllink) return c.row(url, null, null, false);
    return c.row(url, ex.name, null);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = /\/images\/download\//i.test(url.path) ? `https://pixabay.com/dummy-${id}` : url.href;
    const res = await pw.get(target);
    if (res.gone) throw pw.gone();
    c.checkStatus(res, "Pixabay");
    if (res.url.includes("?")) throw pw.error("Pixabay did not answer as expected");
    const ex = extract(res.text, id);
    if (!ex.dllink) throw pw.error("Pixabay did not give a download link");
    return { url: ex.dllink, headers: { Referer: res.url }, connections: 1, name: ex.name };
  },
});
