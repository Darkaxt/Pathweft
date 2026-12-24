// ArtStation. After JDownloader's hoster/ArtstationCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function takesUrl(url) {
  return /^[a-z0-9-.]+\.artstation\.com$/i.test(url?.host ?? "") && /^\/p\/assets\/.+/i.test(url?.path ?? "");
}

host({
  id: "artstation",
  name: "ArtStation",
  version: 1,
  domains: ["artstation.com"],
  takes: takesUrl,
  async list(url) {
    if (!takesUrl(url)) throw pw.gone();
    const res = await pw.get(url.href, { headersOnly: true, headers: { "Accept-Encoding": "identity" } });
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400 || !c.isDirect(res)) return c.row(url, null, null, false);
    const name = c.filenameFromDisposition(res) ?? url.parts.at(-1) ?? null;
    return c.row(url, name, c.contentLength(res));
  },
  async direct(url) {
    if (!takesUrl(url)) throw pw.gone();
    const res = await pw.get(url.href, { headersOnly: true, headers: { "Accept-Encoding": "identity" } });
    c.checkStatus(res, "ArtStation");
    if (!c.isDirect(res)) throw pw.error("ArtStation did not give a download link");
    const name = c.filenameFromDisposition(res) ?? url.parts.at(-1) ?? null;
    return { url: url.href, headers: { "Accept-Encoding": "identity" }, connections: 1, name };
  },
});
