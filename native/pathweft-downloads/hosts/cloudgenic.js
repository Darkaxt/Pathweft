// Cloudgenic. After JDownloader's hoster/CloudgenicNet.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/file\/([a-f0-9]{32})(?:\/[^/]+)?$/i)?.[1] ?? null;
}

function isGone(res) { return /class="fa fa-exclamation"/.test(res.text); }

host({
  id: "cloudgenic",
  name: "Cloudgenic",
  version: 1,
  domains: ["cloudgenic.net"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    const name = res.text.match(/title>\s*Download([^<]+)<\/title>/)?.[1];
    return c.listRes(res, url.href, name, null, isGone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "cloudgenic.net", isGone);
    const status = res.text.match(/<b>Status:?\s*<\/b>([^<]+)</)?.[1];
    if (status && /only for/i.test(status)) throw pw.error(status.trim());
    const name = c.clean(res.text.match(/title>\s*Download([^<]+)<\/title>/)?.[1]);
    const dl = res.text.match(/window\.location\.href\s*=\s*"(https?:\/\/[^"]+)/)?.[1];
    if (!dl) throw pw.error(name ? "cloudgenic.net did not give a download link" : "cloudgenic.net did not answer as expected");
    return { url: dl, headers: { Referer: res.url }, connections: 1, name };
  },
});
