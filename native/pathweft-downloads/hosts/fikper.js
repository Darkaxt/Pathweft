// Fikper. After JDownloader's hoster/FikperCom.java (https://jdownloader.org).
const c = use("filehosts2-common");
const API = "https://sapi.fikper.com/";
const RECAPTCHA_KEY = "6Ley0XQeAAAAAK-H0p0T_zeun7NnUgMcLFQy0cU3";

function fid(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]+)(?:\/[^/]+(?:\.html)?)?$/)?.[1] ?? null;
}

function parseInfo(res) {
  let data;
  try { data = JSON.parse(res.text); } catch { return null; }
  if (!data || typeof data !== "object") return null;
  let name = data.name ? String(data.name) : null;
  let size = data.size != null && /^\d+$/.test(String(data.size)) ? Number(data.size) : null;
  if (!name && size === null && typeof data.message === "string" && data.message.startsWith("{")) {
    try {
      const inner = JSON.parse(data.message);
      name = inner?.data?.name ? String(inner.data.name) : null;
      size = inner?.data?.size != null && /^\d+$/.test(String(inner.data.size)) ? Number(inner.data.size) : null;
      data = Object.assign({ code: data.code }, inner);
    } catch {}
  }
  return { data, name, size };
}

host({
  id: "fikper",
  name: "Fikper",
  version: 1,
  domains: ["fikper.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const res = await pw.post(API, null, { json: { fileHashName: id } });
    if (res.gone) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const parsed = parseInfo(res);
    if (!parsed) return c.listRow(url.href, null, null, false);
    if (Number(parsed.data.code) === 404) return c.listRow(url.href, null, null, true);
    if (!parsed.name && parsed.size === null) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, parsed.name, parsed.size, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.post(API, null, { json: { fileHashName: id } });
    c.checkStatus(res);
    if (res.gone) throw pw.gone();
    const parsed = parseInfo(res);
    if (!parsed) throw pw.error("Fikper did not answer as expected");
    const { data, name, size } = parsed;
    if (Number(data.code) === 404) throw pw.gone();
    if (Number(data.code) === 403) throw pw.error(String(data.message ?? "Premium required"));
    if (data.password) throw pw.error("Password protected items are not supported");
    if (size != null && size >= 2 * 1024 ** 3) throw pw.error("You can download files up to 2GB in free mode");
    if (data.remainingDelay != null) throw pw.retry(Number(data.remainingDelay), "Download limit reached");
    if (!data.downloadToken) throw pw.error("Fikper did not give a download link");

    const token = await c.waitAndCaptcha(Number(data.delayTime ?? 0) / 1000, { kind: "recaptcha2", siteKey: RECAPTCHA_KEY, page: "https://fikper.com/" }, "Fikper free download wait");
    const dlRes = await pw.post(API, null, {
      json: {
        captchaType: "recaptcha2",
        captchaValue: token,
        fileHashName: id,
        downloadToken: String(data.downloadToken),
        referrer: "",
      },
    });
    c.checkStatus(dlRes);
    let dlData; try { dlData = JSON.parse(dlRes.text); } catch { throw pw.error("Fikper did not answer as expected"); }
    const dllink = typeof dlData?.directLink === "string" && /^https?:\/\//i.test(dlData.directLink) ? dlData.directLink : null;
    if (!dllink) throw pw.error(dlData?.message ? String(dlData.message) : "Fikper did not give a download link");
    return { url: dllink, headers: {}, connections: 1, name };
  },
});
