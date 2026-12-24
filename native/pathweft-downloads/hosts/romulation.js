// romulation.org host script. After JDownloader's RomulationOrg.java (https://jdownloader.org).

const c = use("filehosts1-common");

function isRom(url) {
  return /^\/rom\/[^/]+\/[^/]+$/.test(url.path);
}

host({
  id: "romulation",
  name: "RomUlation",
  version: 1,
  domains: ["romulation.org", "romulation.net"],

  takes(url) { return isRom(url); },

  async list(url) {
    const res = await pw.get(url.href);
    const name = res.text.match(/Full Name\s*<\/strong><\/td>\s*<td>([^<>"]+)<\/td>/)?.[1];
    const size = res.text.match(/Filesize\s*<\/strong><\/td>\s*<td>([^<>"]+)<\/td>/)?.[1];
    return c.listRes(res, url.href, name, size);
  },

  async direct(url) {
    const res = await pw.get(url.href);
    c.checkRes(res, "romulation.org");
    if (!isRom(pw.url(res.url))) throw pw.error("romulation.org did not answer as expected");
    const name = c.clean(res.text.match(/Full Name\s*<\/strong><\/td>\s*<td>([^<>"]+)<\/td>/)?.[1]);
    const step = res.text.match(/href="([^"]+)"[^>]*>\s*<span class="fas fa-download icon-download"/)?.[1] ??
      res.text.match(/"(\/roms\/newdownload\/[^/]+\/[^"]+)"/)?.[1] ??
      res.text.match(/lass="game-header_download">\s*<a href="(http[^<>"]*?)"/)?.[1] ??
      res.text.match(/"(\/roms\/download\/[^/]+\/[^"]+)"/)?.[1];
    if (!step) throw pw.error(name ? "romulation.org did not give a download link" : "romulation.org did not answer as expected");
    const r2 = await pw.get(pw.url(step, res.url).href, { headers: { Referer: res.url } });
    c.checkRes(r2, "romulation.org");
    if (/>\s*Guest download limit reached/.test(r2.text)) throw pw.retry(600, "Guest download limit reached");
    if (/File too big for guests/.test(r2.text)) throw pw.error("File too big for guests");
    if (/Sorry, this game is restricted/.test(r2.text)) throw pw.error("Sorry, this game is restricted");
    if (/>\s*Too many active connections/.test(r2.text)) throw pw.retry(600, "Only 1 concurrent connection is allowed for guests");
    const dl = r2.text.match(/"(https?:\/\/[^/]+\/files\/[^/]+\/[^"]+)"/)?.[1];
    if (!dl) {
      const msg = c.clean(r2.text.match(/<div class="alert alert-danger"[^>]*>\s*<ul[^>]*>\s*<li>([^<]+)/)?.[1]);
      throw pw.error(msg ?? "romulation.org did not give a download link");
    }
    return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
  },
});
