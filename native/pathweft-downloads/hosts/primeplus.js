// Primeplus.pro. After JDownloader's hoster/PrimeplusPro.java (https://jdownloader.org).
const c = use("filehosts2-common");
const API = "https://api.primeplus.pro/v1";
const RC_KEY = "6LcsvPkhAAAAAIDzB5oGnzO5v7ucUxcabuRg907j";

function fid(url) {
  return (url?.path ?? "").match(/^\/file\/([a-f0-9]{13})(?:\/[^/]*)?$/i)?.[1] ?? null;
}

async function authAndInfo(id) {
  const auth = await pw.post(`${API}/auth/token`, null, {
    json: { grant_type: "client_credentials", client_id: "pp_web_app", client_secret: "bNAujASUlxCGB4J39mwBZneM734FHwOn" },
  });
  c.checkStatus(auth);
  let tok; try { tok = JSON.parse(auth.text); } catch { return { unknown: true }; }
  if (tok.access_token) pw.setCookie(API, "accessToken", String(tok.access_token));
  if (tok.refresh_token) pw.setCookie(API, "refreshToken", String(tok.refresh_token));
  const res = await pw.get(`${API}/files/${id}`);
  if (res.gone) return { gone: true };
  if (res.status >= 500) return { unknown: true, status: res.status };
  let data; try { data = JSON.parse(res.text); } catch { return { unknown: true }; }
  if (data.isDeleted === true) return { gone: true };
  return {
    gone: false,
    name: data.name ? String(data.name) : null,
    size: typeof data.size === "number" ? data.size : null,
    free: data.isAvailableForFree === true,
  };
}

host({
  id: "primeplus",
  name: "Primeplus",
  version: 1,
  domains: ["primeplus.pro"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const info = await authAndInfo(id);
    if (info.gone) return c.listRow(url.href, null, null, true);
    if (info.unknown) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name, info.size, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const info = await authAndInfo(id);
    if (info.gone) throw pw.gone();
    if (info.unknown) {
      if (info.status >= 500) throw pw.retry(300, `Server error ${info.status}`);
      throw pw.error("Primeplus did not answer as expected");
    }
    if (!info.free) throw pw.error("Only users with premium access can download this file");

    const token = await pw.captcha({ kind: "recaptcha2", siteKey: RC_KEY, page: url.href, invisible: true });
    const q = `captchaType=invisibleReCaptcha&captchaValue=${encodeURIComponent(token)}&guestSpeed=false&referer=&days=90`;
    let dlRes = await pw.get(`${API}/files/${id}/download?${q}`);
    c.checkStatus(dlRes);
    let data; try { data = JSON.parse(dlRes.text); } catch { throw pw.error("Primeplus did not answer as expected"); }
    if (typeof data.timeRemain === "number") {
      if (data.timeRemain >= 180) throw pw.retry(data.timeRemain, "Download limit reached");
      if (data.timeRemain > 0) await pw.wait(data.timeRemain, "Primeplus free download wait");
      dlRes = await pw.get(`${API}/files/${id}/download?referer=&days=90`);
      c.checkStatus(dlRes);
      try { data = JSON.parse(dlRes.text); } catch { throw pw.error("Primeplus did not answer as expected"); }
    }
    const dllink = typeof data?.downloadUrl === "string" && /^https?:\/\//i.test(data.downloadUrl) ? data.downloadUrl : null;
    if (!dllink) throw pw.error("Primeplus did not give a download link");
    return { url: dllink, headers: {}, connections: 1, name: info.name };
  },
});
