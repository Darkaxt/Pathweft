// Filer.net. After JDownloader's hoster/FilerNet.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:app\.php\/)?(?:get|dl)\/([a-z0-9]{16,})$/i)?.[1] ?? null;
}

function checkApi(res) {
  if (res.gone) throw pw.gone();
  if (res.status >= 500 && res.status !== 503 && res.status !== 505) throw pw.retry(300, `Server error ${res.status}`);
  const data = c.parseJson(res.text, "filer.net");
  const code = String(data?.code ?? "");
  const status = String(data?.status ?? "").toLowerCase();
  if (code === "505" || status === "file not found") throw pw.gone();
  if (code === "503" || status === "premium required") throw pw.error("filer.net requires a premium account for this file");
  if (code === "429" || status === "concurrent download limit reached") throw pw.retry(900, "Parallel download slots are full");
  if (status === "no download server available") throw pw.retry(900, "No download server available");
  if (data?.error) throw pw.error(String(data.error));
  return data;
}

host({
  id: "filernet",
  name: "Filer.net",
  version: 1,
  domains: ["filer.net"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://filer.net/api/status/${id}.json`);
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.status >= 500 && res.status !== 505) return c.row(url.href, null, null, false);
    let data;
    try { data = JSON.parse(res.text); } catch { return c.row(url.href, null, null, false); }
    if (String(data?.code ?? "") === "505" || String(data?.status ?? "").toLowerCase() === "file not found") {
      return c.row(url.href, null, null, true);
    }
    const info = data?.data;
    if (!info || String(info.file_hash ?? "") !== id) return c.row(url.href, null, null, false);
    return c.row(url.href, info.file_name ? String(info.file_name) : null, typeof info.file_size === "number" ? info.file_size : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const infoRes = await pw.get(`https://filer.net/api/file/${id}`);
    const info = checkApi(infoRes);
    if (info.premiumOnly === true || info.data?.premium_only === true) {
      throw pw.error("filer.net requires a premium account for this file");
    }
    const name = info.file_name ?? info.data?.file_name ?? info.name ?? null;
    if (!name && !info.file_hash && !info.id && !info.hash) {
      throw pw.error("filer.net did not answer as expected");
    }
    const token = await pw.captcha({ kind: "hcaptcha", siteKey: "45623a98-7b08-43ae-b758-c21c13024e2a", page: `https://filer.net/get/${id}` });
    const reqRes = await pw.get(`https://filer.net/api/file/request/${id}?hCaptchaToken=${encodeURIComponent(token)}`);
    const reqData = checkApi(reqRes);
    const ticket = reqData.t ? String(reqData.t) : null;
    if (!ticket) throw pw.error("filer.net did not give a download link");
    const wt = Number(reqData.wt ?? 0);
    if (wt > 0) await c.waitSeconds(wt + 10, "filer.net");
    const dlRes = await pw.post("https://filer.net/api/file/download", null, { json: { ticket } });
    const dlData = checkApi(dlRes);
    const dllink = typeof dlData.downloadUrl === "string" && dlData.downloadUrl ? dlData.downloadUrl : null;
    if (!dllink) throw pw.error("filer.net did not give a download link");
    return { url: dllink, headers: { Referer: `https://filer.net/get/${id}` }, connections: 1, name: name ? String(name) : null };
  },
});
