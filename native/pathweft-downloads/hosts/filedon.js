// Filedon.co. After JDownloader's hoster/FiledonCo.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:view|embed)\/([A-Za-z0-9]+)/i)?.[1] ?? null;
}

function inertiaPage(html) {
  const raw = html.match(/data-page="([^"]+)"/i)?.[1];
  if (!raw) return null;
  try { return JSON.parse(pw.unescape(raw)); } catch { return null; }
}

const GONE_COMPONENTS = new Set([
  "public/view-limit",
  "public/view-expired",
  "public/view-private",
  "public/view-quarantined",
  "public/account-blocked",
]);

function parsePage(page) {
  const comp = String(page?.component ?? "").toLowerCase();
  const props = page?.props ?? {};
  if (comp === "public/view-password") {
    return { password: true, name: c.cleanName(props.file_name), size: null };
  }
  if (comp === "public/maintenance") throw pw.retry(1800, "Maintenance");
  if (GONE_COMPONENTS.has(comp)) throw pw.gone();
  if (comp !== "public/view") throw pw.error("Filedon did not answer as expected");
  const file = props.sharing?.files ?? props.files;
  if (!file) throw pw.gone();
  if (file.status && String(file.status).toLowerCase() !== "active") throw pw.gone();
  const meta = props.sharing_meta ?? {};
  if (meta.is_expired || meta.limit_reached) throw pw.gone();
  return {
    password: false,
    name: c.cleanName(file.name),
    size: typeof file.size === "number" ? file.size : null,
    allowDownload: meta.allow_download !== false,
  };
}

host({
  id: "filedon",
  name: "Filedon",
  version: 1,
  domains: ["filedon.co"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://filedon.co/view/${id}`);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const page = inertiaPage(res.text);
    if (!page) return c.row(url, null, null, false);
    try {
      const info = parsePage(page);
      return c.row(url, info.name ?? id, info.size);
    } catch (e) {
      if (e.refusal?.kind === "gone") return c.row(url, null, null, true);
      return c.row(url, null, null, false);
    }
  },
  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const viewUrl = `https://filedon.co/view/${id}`;
    let res = await pw.get(viewUrl);
    c.checkStatus(res, "Filedon");
    let page = inertiaPage(res.text);
    if (!page) throw pw.error("Filedon did not answer as expected");
    let info = parsePage(page);
    if (info.password) {
      if (!password) throw pw.password();
      const csrf = res.text.match(/name="csrf-token"\s+content="([^"]+)"/i)?.[1];
      if (!csrf) throw pw.error("Filedon did not answer as expected");
      await pw.post(viewUrl, null, {
        follow: false,
        json: { password },
        headers: { "X-Requested-With": "XMLHttpRequest", "X-CSRF-TOKEN": csrf, Origin: "https://filedon.co", Referer: viewUrl },
      });
      res = await pw.get(viewUrl);
      c.checkStatus(res, "Filedon");
      page = inertiaPage(res.text);
      if (!page) throw pw.error("Filedon did not answer as expected");
      if (String(page.component ?? "").toLowerCase() === "public/view-password") throw pw.password();
      info = parsePage(page);
    }
    if (!info.allowDownload) throw pw.error("Uploader has disabled downloads for this file");
    const csrf = res.text.match(/name="csrf-token"\s+content="([^"]+)"/i)?.[1];
    if (!csrf) throw pw.error("Filedon did not give a download link");
    const post = await pw.post(`https://filedon.co/download/${id}`, null, {
      follow: false,
      json: {},
      headers: { "X-Requested-With": "XMLHttpRequest", "X-CSRF-TOKEN": csrf, Accept: "text/html, application/xhtml+xml", Origin: "https://filedon.co", Referer: viewUrl },
    });
    if (post.status === 429) throw pw.retry(60, "Too many requests");
    const res2 = await pw.get(viewUrl);
    c.checkStatus(res2, "Filedon");
    const page2 = inertiaPage(res2.text);
    const props2 = page2?.props ?? {};
    const dllink = props2.flash?.download_url;
    if (!dllink) {
      const err = props2.flash?.error ?? (props2.errors && Object.values(props2.errors)[0]);
      if (err) throw pw.retry(300, String(err));
      throw pw.error("Filedon did not give a download link");
    }
    return { url: String(dllink), headers: { Referer: viewUrl }, connections: 1, name: info.name ?? id };
  },
});
