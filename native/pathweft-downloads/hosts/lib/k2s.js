// Shared K2S API v2 library. After JDownloader's hoster/K2SApi.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:file|preview)\/(?:info\/)?([a-z0-9_-]+)/i)?.[1] ?? null;
}

function parseJson(res, name) {
  c.checkStatus(res);
  if (res.status === 429) throw pw.retry(180, "Too many requests");
  let data;
  try { data = JSON.parse(res.text); } catch { throw pw.error(`${name} did not answer as expected`); }
  return data;
}

function checkApiError(data, res, name) {
  if (!data || typeof data !== "object") throw pw.error(`${name} did not answer as expected`);
  if (data.status === "success" || data.code === 200) return data;
  let code = Number(data.errorCode ?? data.code ?? 0);
  let msg = String(data.message ?? "");
  let timeRem = null;
  if ((code === 21 || code === 22 || code === 42) && Array.isArray(data.errors) && data.errors.length) {
    const sub = data.errors[0];
    if (sub.code != null) code = Number(sub.code);
    if (sub.message) msg = String(sub.message);
    if (sub.timeRemaining != null) timeRem = Number(sub.timeRemaining);
  }
  if (/^file not available$/i.test(msg) || code === 20 || code === 23) throw pw.gone();
  if (code === 3 || code === 7 || code === 9 || code === 11 || code === 42) {
    throw pw.error(msg || "This download is available only for premium users");
  }
  if (code === 4 || code === 8) throw pw.error(msg || "Access denied");
  if (code === 1 || code === 2 || code === 6) throw pw.retry(3600, msg || "Download limit reached");
  if (code === 5) throw pw.retry(timeRem > 0 ? Math.ceil(timeRem) : 900, msg || "Please wait to download this file");
  if (code === 31) throw pw.error("Wrong CAPTCHA");
  if (code === 21 || code === 22) throw pw.retry(300, msg || "File temporarily unavailable");
  if (res.status === 400) throw pw.retry(300, "Server error 400");
  throw pw.error(msg || `${name} did not answer as expected`);
}

function create({ id, name, version = 1, domains, apiDomain }) {
  const api = `https://${apiDomain}/api/v2`;
  const postApi = async (path, body) => {
    const res = await pw.post(api + path, null, { json: body });
    const data = parseJson(res, name);
    return checkApiError(data, res, name);
  };

  async function fetchInfo(url) {
    const idStr = fid(url);
    if (!idStr) return { gone: true };
    const res = await pw.post(`${api}/getfilesinfo`, null, { json: { ids: [idStr], extended_info: true } });
    if (res.status >= 500) return { unknown: true, status: res.status };
    let data;
    try { data = JSON.parse(res.text); } catch { return { unknown: true }; }
    if (res.status === 400 && data?.message === "Invalid request params") return { gone: true };
    if (!Array.isArray(data?.files)) return { unknown: true };
    const info = data.files.find(f => f && (String(f.id) === idStr || String(f.requested_id) === idStr));
    if (!info || info.is_available === false || info.isDeleted === true || info.is_folder === true) return { gone: true };
    return {
      gone: false,
      id: String(info.id ?? idStr),
      name: info.name ? String(info.name) : null,
      size: typeof info.size === "number" ? info.size : null,
      access: String(info.access ?? "").toLowerCase(),
    };
  }

  return {
    id, name, version, domains,
    takes(url) { return fid(url) !== null; },

    async list(url) {
      const info = await fetchInfo(url);
      if (info.gone) return c.listRow(url.href, null, null, true);
      if (info.unknown) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, info.name, info.size, false);
    },

    async direct(url) {
      const info = await fetchInfo(url);
      if (info.gone) throw pw.gone();
      if (info.unknown) {
        if (info.status >= 500) throw pw.retry(300, `Server error ${info.status}`);
        throw pw.error(`${name} did not answer as expected`);
      }
      if (info.access === "premium") throw pw.error("This download is available only for premium users");
      if (info.access === "private") throw pw.error("This is a private file");

      const cap = await postApi("/requestcaptcha", {});
      let capUrl = String(cap.captcha_url ?? "");
      if (!cap.challenge || !capUrl) throw pw.error(`${name} did not give a download link`);
      if (/^http:\/\//i.test(capUrl)) capUrl = capUrl.replace(/^http:\/\//i, "https://");
      const code = await pw.captcha({ kind: "image", image: capUrl, page: url.href });

      const body = { file_id: info.id, captcha_challenge: cap.challenge, captcha_response: code };
      if (url.query.site) body.url_referrer = url.query.site;
      let res = await postApi("/geturl", body);

      if (res.free_download_key) {
        for (let i = 0; i <= 4; i++) {
          const waitSec = Number(res.time_wait ?? 0);
          if (!waitSec) break;
          if (waitSec > 180 || i === 4) throw pw.retry(waitSec, "Download limit reached");
          await pw.wait(waitSec, `${name} free download wait`);
          const nextBody = { file_id: info.id, free_download_key: res.free_download_key };
          if (url.query.site) nextBody.url_referrer = url.query.site;
          res = await postApi("/geturl", nextBody);
        }
      }

      const dllink = typeof res.url === "string" && /^https?:\/\//i.test(res.url) ? res.url : null;
      if (!dllink) throw pw.error(`${name} did not give a download link`);
      return { url: dllink, headers: {}, connections: 1, name: info.name };
    },
  };
}

return { create };
