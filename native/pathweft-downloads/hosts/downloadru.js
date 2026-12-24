// Download.ru. After JDownloader's hoster/DownloadRu.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/files\/([A-Za-z0-9]{8})$/i)?.[1] ?? null;
}

host({
  id: "downloadru",
  name: "Download.ru",
  version: 1,
  domains: ["download.ru"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    pw.setCookie(url.href, "locale", "en");
    const res = await pw.get(`https://download.ru/files/${id}.json`, { headers: { Referer: url.href, Accept: "application/json, text/plain, */*" } });
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    let obj;
    try { obj = JSON.parse(res.text)?.object; } catch { return c.row(url, null, null, false); }
    if (!obj) return c.row(url, null, null, false);
    if (obj.is_dir) return c.row(url, null, null, true);
    return c.row(url, c.cleanName(obj.name) ?? id, typeof obj.size === "number" ? obj.size : null);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    pw.setCookie(url.href, "locale", "en");
    const res = await pw.get(`https://download.ru/files/${id}.json`, { headers: { Referer: url.href, Accept: "application/json, text/plain, */*" } });
    if (res.status === 403) throw pw.error("Account required to download this file");
    c.checkStatus(res, "Download.ru");
    const obj = c.jsonParse(res.text, "Download.ru")?.object;
    if (!obj) throw pw.error("Download.ru did not answer as expected");
    if (obj.is_dir) throw pw.gone();
    if (!obj.secure_url) throw pw.error("Download.ru did not give a download link");
    const inline = Boolean(obj.inline);
    return { url: `${obj.secure_url}?inline=${inline}`, headers: { Referer: url.href }, connections: 1, name: c.cleanName(obj.name) ?? id };
  },
});
