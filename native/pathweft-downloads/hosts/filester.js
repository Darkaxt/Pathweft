// Filester.me. After JDownloader's hoster/FilesterMe.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/d\/([A-Za-z0-9]{2,})/i)?.[1] ?? null;
}

host({
  id: "filester",
  name: "Filester",
  version: 1,
  domains: ["filester.me", "filester.si", "filester.sh", "filester.gg"],
  takes: url => fid(url) !== null,
  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const rawName = res.text.match(/window\.fileName\s*=\s*"([^"]+)"/i)?.[1];
    let name = null;
    if (rawName) { try { name = JSON.parse(`"${rawName}"`); } catch { name = rawName; } }
    const size = pw.size(res.text.match(/Size\s*<\/span[^>]*>\s*<span[^>]*>([^<]+)<\/span/i)?.[1]);
    if (!name && !size) return c.row(url, null, null, false);
    return c.row(url, c.cleanName(name), size);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkStatus(res, "Filester");
    const rawName = res.text.match(/window\.fileName\s*=\s*"([^"]+)"/i)?.[1];
    let name = null;
    if (rawName) { try { name = JSON.parse(`"${rawName}"`); } catch { name = rawName; } }
    const post = await pw.post(`${url.origin}/v2/api/public/download`, null, { json: { file_slug: id }, headers: { Referer: res.url } });
    if (post.status === 429) throw pw.retry(60, "Too many requests (429)");
    c.checkStatus(post, "Filester");
    const j = c.jsonParse(post.text, "Filester");
    if (j?.success === false) throw pw.error(`Error ${j.error ?? ""} ${j.message ?? ""}`.trim());
    if (!j?.server || !j?.file || !j?.token) throw pw.error("Filester did not give a download link");
    const dlName = j.name ?? name ?? id;
    const dllink = `${j.server}/v2/${j.file}?token=${j.token}&download=true&n=${dlName}`;
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name: c.cleanName(dlName) };
  },
});
