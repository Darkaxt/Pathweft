// CopyCase. After JDownloader's hoster/CopyCaseCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function apiPath(url) {
  const folder = url.path.match(/^\/folder\/([a-zA-Z0-9]+)\/file\/([a-zA-Z0-9]{16})$/);
  if (folder) return `/file-folders/${folder[1]}/file/${folder[2]}`;
  const file = url.path.match(/^\/(?:file|download)\/([a-zA-Z0-9]{16})(?:\/[^/]+)?$/);
  if (file) return `/files/${file[1]}`;
  return null;
}

host({
  id: "copycase",
  name: "CopyCase",
  version: 1,
  domains: ["copycase.com", "uxlo.com"],

  takes(url) { return apiPath(url) !== null; },

  async list(url) {
    const p = apiPath(url);
    if (!p) throw pw.gone();
    const res = await pw.get(`${url.origin}/api/v1${p}`, { headers: { Accept: "application/json" } });
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.status >= 500) return c.row(url.href, null, null, false);
    let data;
    try { data = JSON.parse(res.text); } catch { return c.row(url.href, null, null, false); }
    const info = data?.data;
    if (!info) return c.row(url.href, null, null, false);
    const gone = String(info.status ?? "").toLowerCase() === "deleted";
    return c.row(url.href, info.name ? String(info.name) : null, typeof info.size === "number" ? info.size : null, gone);
  },

  async direct(url, password) {
    const p = apiPath(url);
    if (!p) throw pw.gone();
    const res = await pw.get(`${url.origin}/api/v1${p}`, { headers: { Accept: "application/json" } });
    if (res.status === 429) throw pw.retry(30, "Rate limit reached");
    if (res.status === 403) throw pw.retry(3600, "This network is blocked");
    c.checkRes(res, "copycase.com");
    const meta = c.parseJson(res.text, "copycase.com");
    const info = meta?.data;
    if (!info) throw pw.error("copycase.com did not answer as expected");
    if (String(info.status ?? "").toLowerCase() === "deleted") throw pw.gone();
    if (String(meta.error ?? "").toLowerCase() === "password_required" && !password) throw pw.password();

    const r2 = await pw.post(`${url.origin}/api/v1${p}/download`, null, {
      json: { password: password ?? null },
      headers: { Accept: "application/json", Referer: url.href },
    });
    if (r2.status === 429) throw pw.retry(30, "Rate limit reached");
    if (r2.status === 403) throw pw.password();
    c.checkRes(r2, "copycase.com");
    const data = c.parseJson(r2.text, "copycase.com");
    if (data?.error_info) {
      const id = String(data.error_info.id ?? "");
      if (id.toLowerCase() === "time") throw pw.retry(Number(data.error_info.data?.time ?? 60), "Download limit reached");
      if (id.toLowerCase() === "max_filesize_exceeded") throw pw.error("copycase.com requires a paid account for files of this size");
      throw pw.error(id || "copycase.com did not give a download link");
    }
    const dl = typeof data?.redirect === "string" && data.redirect ? data.redirect : null;
    if (!dl) throw pw.error("copycase.com did not give a download link");
    return { url: dl, headers: { Referer: url.href }, connections: 1, name: info.name ? String(info.name) : null };
  },
});
