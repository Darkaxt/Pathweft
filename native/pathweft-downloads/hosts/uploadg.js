// Uploadg. After JDownloader's hoster/UploadgCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/drive\/s\/([a-zA-Z0-9]{30})$/)?.[1] ?? null;
}

function parseBootstrap(html) {
  const raw = html.match(/window\.bootstrapData = (\{.*?\});/s)?.[1];
  if (!raw) return null;
  try { return JSON.parse(raw); } catch { return null; }
}

host({
  id: "uploadg",
  name: "Uploadg",
  version: 2,
  domains: ["uploadg.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.status >= 500) return c.row(url.href, null, null, false);
    const data = parseBootstrap(res.text);
    const entry = data?.loaders?.shareableLinkPage?.link?.entry;
    if (!entry) return c.row(url.href, null, null, false);
    if (entry.deleted_at != null) return c.row(url.href, entry.name ?? null, entry.file_size ?? null, true);
    return c.row(url.href, entry.name ? String(entry.name) : null, typeof entry.file_size === "number" ? entry.file_size : null, false);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "uploadg.com");
    const data = parseBootstrap(res.text);
    const link = data?.loaders?.shareableLinkPage?.link;
    const entry = link?.entry;
    if (!entry) throw pw.error("uploadg.com did not answer as expected");
    if (entry.deleted_at != null) throw pw.gone();
    const key = data?.settings?.ads?.turnstile_site_key;
    const xsrf = pw.cookie(res.url, "XSRF-TOKEN");
    if (!key || !xsrf || !link?.id || !entry?.hash) throw pw.error("uploadg.com did not give a download link");
    const since = Date.now();
    const tok = await pw.captcha({ kind: "turnstile", siteKey: String(key), page: res.url });
    const wait = Number(data?.settings?.ads?.download_countdown_seconds ?? 0);
    if (wait > 0) await c.waitSeconds(wait, "uploadg.com", since);
    const vr = await pw.post(`${url.origin}/api/v1/turnstile/verify`, null, {
      json: { token: tok },
      headers: { Accept: "application/json", "x-xsrf-token": xsrf, Referer: res.url },
    });
    const vdata = c.parseJson(vr.text, "uploadg.com");
    if (vdata?.success !== true) throw pw.error("Wrong CAPTCHA");
    return {
      url: `${url.origin}/api/v1/file-entries/download/${entry.hash}?shareable_link=${link.id}&password=null`,
      headers: { Referer: `${url.origin}/` },
      connections: 8,
      name: entry.name ? String(entry.name) : null,
    };
  },
});
