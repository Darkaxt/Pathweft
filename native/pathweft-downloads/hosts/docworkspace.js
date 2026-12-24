// Docworkspace / WPS. After JDownloader's hoster/DocworkspaceCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return /^[a-z]{2}\.(?:docworkspace\.com|docs\.wps\.com)$/i.test(url.host)
    ? ((url?.path ?? "").match(/^\/(?:d|l)\/([A-Za-z0-9]+)$/)?.[1] ?? null)
    : null;
}

function parseFile(html) {
  const raw = html.match(/(\{"file_info".*?\});\s+/s)?.[1];
  if (!raw) return null;
  try { return JSON.parse(raw)?.file_info?.file ?? null; } catch { return null; }
}

host({
  id: "docworkspace",
  name: "Docworkspace",
  version: 2,
  domains: ["docworkspace.com", "docs.wps.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.status >= 500) return c.row(url.href, null, null, false);
    const f = parseFile(res.text);
    if (!f) return c.row(url.href, null, null, false);
    return c.row(url.href, c.clean(f.name), typeof f.size === "number" ? f.size : null, false);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "docworkspace.com");
    const f = parseFile(res.text);
    if (!f || !f.group_id || !f.id) throw pw.error("docworkspace.com did not answer as expected");
    const r2 = await pw.get(`https://eu-drive.wps.com/api/v3/groups/${f.group_id}/files/${f.id}/download?isblocks=false`, {
      headers: { Accept: "application/json, text/plain, */*", Referer: res.url },
    });
    const data = c.parseJson(r2.text, "docworkspace.com");
    if (!data?.fileinfo) {
      if (String(data?.result ?? "").toLowerCase() === "usernotlogin") throw pw.error("docworkspace.com requires an account for this file");
      if (String(data?.result ?? "").toLowerCase() === "lightlinknotexist") throw pw.gone();
      throw pw.error(String(data?.msg ?? "docworkspace.com did not give a download link"));
    }
    const dl = typeof data.fileinfo.url === "string" && data.fileinfo.url ? data.fileinfo.url : null;
    if (!dl) throw pw.error("docworkspace.com did not give a download link");
    return { url: dl, headers: { Referer: res.url }, connections: 1, name: c.clean(f.name) };
  },
});
