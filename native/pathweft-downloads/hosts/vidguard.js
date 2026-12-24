// Vidguard. After JDownloader's hoster/VidguardTo.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:d|e|v)\/([A-Za-z0-9]+)$/i)?.[1] ?? null;
}

host({
  id: "vidguard",
  name: "Vidguard",
  version: 1,
  domains: ["vidguard.to", "vid-guard.com", "vgfplay.com", "vgembed.com", "v6embed.xyz", "vembed.net", "bembed.net", "listeamed.net", "moflix-stream.day"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    let name = res.text.match(/<h4>(?:Download )?([^<]+)<\/h4>/)?.[1] ??
      res.text.match(/name="twitter:title" content="([^"]+)/)?.[1] ??
      res.text.match(/<title>([^<]+)<\/title>/)?.[1];
    if (name && !/\.mp4$/i.test(name.trim())) name = name.trim() + ".mp4";
    const size = res.text.match(/Download\s*<br \/>([^<]+)/)?.[1];
    return c.listRes(res, url.href, name, size);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "vidguard.to");
    throw pw.error("vidguard.to uses a check that Pathweft cannot show");
  },
});
