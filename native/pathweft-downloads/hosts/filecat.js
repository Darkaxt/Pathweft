// Filecat. After JDownloader's hoster/FilecatNet.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/f\/([A-Za-z0-9_-]+)$/)?.[1] ?? null;
}

function checkApi(res) {
  if (res.gone || res.status === 400) throw pw.gone();
  if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
  const data = c.parseJson(res.text, "filecat.net");
  if (data?.reject_reason) {
    throw pw.retry(900, String(data.reject_msg ?? data.reject_reason));
  }
  return data;
}

host({
  id: "filecat",
  name: "Filecat",
  version: 1,
  domains: ["filecat.net"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://api.filecat.net/file/${id}`);
    if (res.gone || res.status === 400) return c.row(url.href, null, null, true);
    if (res.status >= 500) return c.row(url.href, null, null, false);
    let data;
    try { data = JSON.parse(res.text); } catch { return c.row(url.href, null, null, false); }
    return c.row(url.href, data?.name ? String(data.name) : null, typeof data?.size === "number" ? data.size : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const infoRes = await pw.get(`https://api.filecat.net/file/${id}`);
    const info = checkApi(infoRes);
    if (!info?.name && info?.size == null) throw pw.error("filecat.net did not answer as expected");
    if (info.premonly === true) throw pw.error("filecat.net requires a premium account for this file");

    const hdr = { Accept: "application/json, text/plain, */*", "X-URL": url.href, Referer: url.href };
    await pw.get("https://api.filecat.net/app", { headers: hdr });
    let r = await pw.post("https://api.filecat.net/dwnldreq", null, { json: { id: null, file_uid: id, captcha_token: null }, headers: hdr });
    let data = checkApi(r);
    const wait = Number(data.wait_sec ?? 0);
    if (data.captcha_needed === true) {
      if (wait > 90) await c.waitSeconds(wait, "filecat.net");
      const since = Date.now();
      const tok = await pw.captcha({ kind: "recaptcha2", siteKey: "6LfFS28UAAAAAIaK3SXWYWZ_iPK-zfOr-NmZaY0f", page: "https://filecat.net/" });
      if (wait > 0 && wait <= 90) await c.waitSeconds(wait, "filecat.net", since);
      r = await pw.post("https://api.filecat.net/dwnldreq", null, { json: { id: data.id, file_uid: id, captcha_token: tok }, headers: hdr });
      data = checkApi(r);
    } else if (wait > 0) {
      await c.waitSeconds(wait, "filecat.net");
    }
    let dl = typeof data.link === "string" && data.link ? data.link : null;
    if (!dl) throw pw.error("filecat.net did not give a download link");
    if (!/^https?:\/\//i.test(dl)) dl = "https://" + dl;
    return { url: dl, headers: { Referer: url.href }, connections: 8, name: info.name ? String(info.name) : null };
  },
});
