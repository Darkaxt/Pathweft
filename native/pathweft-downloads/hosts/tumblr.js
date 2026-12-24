// Tumblr direct media. After JDownloader's hoster/TumblrCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function takesUrl(url) {
  const h = (url?.host ?? "").toLowerCase();
  if (/^[a-z0-9]+\.media\.tumblr\.com$/i.test(h) && url.path.length > 1) return true;
  if (h === "vtt.tumblr.com" && /^\/tumblr_[A-Za-z0-9]+\.mp4$/i.test(url.path)) return true;
  return false;
}

const ACCEPT = "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8";

host({
  id: "tumblr",
  name: "Tumblr",
  version: 1,
  domains: ["tumblr.com"],
  takes: takesUrl,
  async list(url) {
    if (!takesUrl(url)) throw pw.gone();
    const res = await pw.get(url.href, { headersOnly: true, headers: { Referer: url.href, Accept: ACCEPT } });
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400 || !c.isDirect(res)) return c.row(url, null, null, false);
    const name = c.filenameFromDisposition(res) ?? url.parts.at(-1) ?? null;
    return c.row(url, name, c.contentLength(res));
  },
  async direct(url) {
    if (!takesUrl(url)) throw pw.gone();
    const res = await pw.get(url.href, { headersOnly: true, headers: { Referer: url.href, Accept: ACCEPT } });
    c.checkStatus(res, "Tumblr");
    if (!c.isDirect(res)) throw pw.error("Tumblr did not give a download link");
    const name = c.filenameFromDisposition(res) ?? url.parts.at(-1) ?? null;
    return { url: url.href, headers: { Referer: url.href, Accept: ACCEPT }, connections: 1, name };
  },
});
