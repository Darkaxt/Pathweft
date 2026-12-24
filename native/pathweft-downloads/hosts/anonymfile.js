// Anonymfile / Filefa.st / Anonfilesnew. After JDownloader's hoster/AnonymfileCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  const m = (url?.path ?? "").match(/^\/([A-Za-z0-9\-_]+)(?:\/([^/#?]+))?$/);
  if (!m) return null;
  if (m[1].toLowerCase() === m[1]) return null; // e.g. /about
  return m[1];
}

function apiBase(url) {
  return url.host.toLowerCase().endsWith("anonfilesnew.com")
    ? "https://api.anonfilesnew.com/v3"
    : "https://filefa.st/api/v1";
}

host({
  id: "anonymfile",
  name: "Anonymfile",
  version: 1,
  domains: ["anonfilesnew.com", "filefa.st", "anonymfile.com", "anonfiles.me"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`${apiBase(url)}/file/${id}/info`);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    let j;
    try { j = JSON.parse(res.text); } catch { return c.row(url, null, null, false); }
    const meta = j?.data?.file?.metadata;
    if (!meta) return c.row(url, null, null, j?.status === false);
    const size = meta.size?.bytes != null && /^\d+$/.test(String(meta.size.bytes)) ? Number(meta.size.bytes) : null;
    return c.row(url, c.cleanName(meta.name), size);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    const gone = res.gone || /<title>\s*File Not Found|>\s*Sorry, File does not exist on this server|>\s*Requested file might be deleted/i.test(res.text);
    if (gone) throw pw.gone();
    c.checkStatus(res, "Anonymfile");
    const name = c.cleanName(
      res.text.match(/download\s*=\s*"([^"]+)"/i)?.[1] ??
      res.text.match(/fileName\\?"\s*:\s*\\?"([^"\\]+)\\?"\s*,/i)?.[1]
    );
    const dllink =
      res.text.match(/"(https?:\/\/[^"]+)"\s*download\s*=/i)?.[1] ??
      res.text.match(/(\/f\/[a-f0-9-]+)/i)?.[1] ??
      res.text.match(/fileUrl\\?"\s*:\s*\\?"([^"\\]+)\\?"\s*,/i)?.[1];
    if (!dllink) throw pw.error("Anonymfile did not give a download link");
    return { url: c.absUrl(dllink, res.url), headers: { Referer: res.url }, connections: 1, name };
  },
});
