// Easyupload. After JDownloader's hoster/EasyuploadIo.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9\-_]+)$/)?.[1] ?? null;
}

function genToken() {
  const chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
  let out = "";
  for (let i = 0; i < 32; i++) out += chars[Math.floor(Math.random() * chars.length)];
  return out;
}

function isOffline(res) {
  return res.gone || /File not found|File has expired|This file does not exist/i.test(res.text);
}

host({
  id: "easyupload",
  name: "Easyupload",
  version: 1,
  domains: ["easyupload.io"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const res = await pw.get(url.href);
    if (isOffline(res)) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const fn = res.text.match(/<h4[^>]*>([^<>"]+)<\/h4>/)?.[1];
    const fs = res.text.match(/\s*Size:\s*(\d+(?:\.\d+)? [^ "|]+)/i)?.[1];
    if (!fn && !fs) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkStatus(res);
    if (isOffline(res)) throw pw.gone();
    const fn = res.text.match(/<h4[^>]*>([^<>"]+)<\/h4>/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    const action = res.text.match(/url\s*:\s*"(https?:\/\/[^"]+action\.php)"/)?.[1];
    if (!action) throw pw.error("Easyupload did not give a download link");

    let pass = "";
    if (/\|\s*Password Protected/i.test(res.text)) {
      if (!password) throw pw.password();
      const maxLen = Number(res.text.match(/<input id="password"[^>]*maxlength="(\d+)"[^>]*>/)?.[1] ?? 20);
      pass = password.slice(0, maxLen);
    }

    const sk = c.siteKey(res.text);
    const capToken = sk
      ? await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url })
      : genToken();

    const post = await pw.post(action, {
      type: "download-token",
      url: id,
      value: pass,
      method: "regular",
      captchatoken: capToken,
    }, { headers: { Referer: res.url } });
    c.checkStatus(post);
    if (/Invalid file password/i.test(post.text)) throw pw.password();
    let data; try { data = JSON.parse(post.text); } catch { throw pw.error("Easyupload did not give a download link"); }
    const dllink = typeof data?.download_link === "string" && /^https?:\/\//i.test(data.download_link) ? data.download_link : null;
    if (!dllink) throw pw.error("Easyupload did not give a download link");
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
  },
});
