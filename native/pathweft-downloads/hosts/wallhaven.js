// Wallhaven. After JDownloader's hoster/WallhavenCc.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  const h = (url?.host ?? "").toLowerCase();
  const p = url?.path ?? "";
  if (h === "whvn.cc") return p.match(/^\/([a-z0-9]+)$/i)?.[1] ?? null;
  if (/^w\./i.test(h)) return p.match(/^\/full\/[^/]+\/wallhaven-([a-z0-9]+)\.[a-z]+$/i)?.[1] ?? null;
  if (/^th\./i.test(h)) return p.match(/^\/small\/[^/]+\/([a-z0-9]+)\.[a-z]+$/i)?.[1] ?? null;
  return p.match(/^\/w\/([a-z0-9]+)$/i)?.[1] ?? null;
}

host({
  id: "wallhaven",
  name: "Wallhaven",
  version: 1,
  domains: ["wallhaven.cc", "whvn.cc"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://wallhaven.cc/w/${id}`);
    if (res.gone || /<title>\s*404\s*-\s*Not Found Sorry!\s*-\s*wallhaven\.cc\s*</i.test(res.text)) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const dl = res.text.match(/(https?:\/\/[^/]+\/full\/[^"]+)/i)?.[1];
    const size = pw.size(res.text.match(/<dt>\s*Size\s*<\/dt><dd>(\d+[^<]+)<\/dd>/i)?.[1]);
    if (!dl && !size) return c.row(url, null, null, false);
    const ext = dl?.match(/(\.[a-z0-9]{2,4})$/i)?.[1] ?? ".jpg";
    return c.row(url, `${id}${ext}`, size);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://wallhaven.cc/w/${id}`);
    if (res.status === 429) throw pw.retry(30, "Rate limited");
    if (res.status === 403) throw pw.error("Account required to download adult content");
    if (res.gone || /<title>\s*404\s*-\s*Not Found Sorry!\s*-\s*wallhaven\.cc\s*</i.test(res.text)) throw pw.gone();
    c.checkStatus(res, "Wallhaven");
    const dl = res.text.match(/(https?:\/\/[^/]+\/full\/[^"]+)/i)?.[1];
    if (!dl) throw pw.error("Wallhaven did not give a download link");
    const ext = dl.match(/(\.[a-z0-9]{2,4})$/i)?.[1] ?? ".jpg";
    return { url: dl, headers: { Referer: res.url }, connections: 1, name: `${id}${ext}` };
  },
});
