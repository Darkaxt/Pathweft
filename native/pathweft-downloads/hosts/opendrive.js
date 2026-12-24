// opendrive.com / od.lk host script. After JDownloader's OpenDriveCom.java (https://jdownloader.org).

const c = use("filehosts1-common");

function fid(url) {
  if (url.host.endsWith("od.lk")) return url.path.match(/^\/(?:d|f)\/([A-Za-z0-9_-]+)$/)?.[1] ?? null;
  if (url.path === "/files") return url.href.match(/\?([A-Za-z0-9_-]+)$/)?.[1] ?? null;
  return null;
}

host({
  id: "opendrive",
  name: "OpenDrive",
  version: 1,
  domains: ["opendrive.com", "od.lk"],

  takes(url) { return !!fid(url); },

  async list(url) {
    const id = fid(url);
    if (!id) return c.row(url.href, null, null, true);
    const res = await pw.get(`https://web.opendrive.com/api/file/info.json/${id}`, {
      headers: { Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest" },
    });
    if (res.gone || res.status === 400) return c.row(url.href, null, null, true);
    if (res.status >= 500) return c.row(url.href, null, null, false);
    const data = (() => { try { return JSON.parse(res.text); } catch { return null; } })();
    const size = data?.Size != null && /^\d+$/.test(String(data.Size)) ? Number(data.Size) : null;
    return c.row(url.href, c.clean(data?.Name), size, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://web.opendrive.com/api/file/info.json/${id}`, {
      headers: { Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest" },
    });
    if (res.status === 400) throw pw.gone();
    c.checkRes(res, "opendrive.com");
    const data = c.parseJson(res.text, "opendrive.com");
    const name = c.clean(data?.Name);
    let dl = data?.DownloadLink ? String(data.DownloadLink) : null;
    if (dl && dl.toLowerCase() === "n/a") {
      const page = await pw.get(`https://od.lk/f/${id}`);
      c.checkRes(page, "opendrive.com", r => />\s*File not found<|>or access limited<|List file info failed|File was not found/i.test(r.text));
      if (/File is private and cannot be downloaded">Download<\/a>/.test(page.text)) {
        throw pw.error("File is private and cannot be downloaded");
      }
      dl = page.text.match(/"(https?:\/\/[^/]+\/api\/v\d+\/download\/file\.json\/[^<>"]+)"/)?.[1] ??
        page.text.match(/<a class="[^"]*download" href="(http[^<>"]*?|\/download\/[^"]+)"/)?.[1] ??
        page.text.match(/(\/download\/[A-Za-z0-9_-]+\?)/)?.[1] ?? null;
      if (dl) dl = pw.url(dl, page.url).href;
    }
    if (!dl) throw pw.error(name ? "opendrive.com did not give a download link" : "opendrive.com did not answer as expected");
    return { url: dl, headers: { Referer: `https://od.lk/f/${id}` }, connections: 1, name };
  },
});
