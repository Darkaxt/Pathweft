// Degoo. After JDownloader's hoster/DegooCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function parse(url) {
  if (!/^cloud\.degoo\.com$/i.test(url.host)) return null;
  const hash = url.path.match(/^\/share\/([A-Za-z0-9_-]+)$/)?.[1];
  const id = /^\d+$/.test(url.query.ID ?? "") ? url.query.ID : null;
  return hash && id ? { hash, id } : null;
}

host({
  id: "degoo",
  name: "Degoo",
  version: 1,
  domains: ["degoo.com"],

  takes(url) { return parse(url) !== null; },

  async list(url) {
    const p = parse(url);
    if (!p) throw pw.gone();
    const res = await pw.post("https://rest-api.degoo.com/overlay", null, { json: { HashValue: p.hash, FileID: p.id } });
    if (res.gone || res.status === 400) return c.row(url.href, null, null, true);
    if (res.status >= 500) return c.row(url.href, null, null, false);
    let data;
    try { data = JSON.parse(res.text); } catch { return c.row(url.href, null, null, false); }
    return c.row(url.href, data?.Name ? String(data.Name) : null, typeof data?.Size === "number" ? data.Size : null, false);
  },

  async direct(url) {
    const p = parse(url);
    if (!p) throw pw.gone();
    const res = await pw.post("https://rest-api.degoo.com/overlay", null, { json: { HashValue: p.hash, FileID: p.id } });
    if (res.gone || res.status === 400) throw pw.gone();
    c.checkRes(res, "degoo.com");
    const data = c.parseJson(res.text, "degoo.com");
    const dl = typeof data?.URL === "string" && data.URL ? data.URL : null;
    if (!dl) throw pw.error(data?.Name ? "degoo.com did not give a download link" : "degoo.com did not answer as expected");
    return { url: dl, headers: { Referer: url.href }, connections: 1, name: data.Name ? String(data.Name) : null };
  },
});
