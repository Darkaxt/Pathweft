// Emload. After JDownloader's hoster/EmloadCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^(?:\/v2)?\/file\/([A-Za-z0-9_-]+)(?:\/[^/]+)?$/i)?.[1] ?? null;
}

function isGone(res) {
  return />\s*The file you are trying to download is no longer available|>\s*The file has been removed because/i.test(res.text);
}

function parseInfo(html) {
  const name = html.match(/filename wordwrap"[^>]*>([^<]+)</)?.[1];
  const size = html.match(/filesize"[^>]*>([^<]+)</)?.[1];
  return { name: c.clean(name), size };
}

host({
  id: "emload",
  name: "Emload",
  version: 1,
  domains: ["emload.com", "emload.al", "wdupload.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "emload.com", isGone);
    if (/"premium_only_files"\s*:\s*"[^"]+/.test(res.text)) throw pw.error("emload.com requires a premium account for this file");
    const { name } = parseInfo(res.text);
    const srv = res.text.match(/freeaccess="(http[^"]+)/)?.[1] ?? res.text.match(/data-srv="(http[^"]+)/)?.[1];
    const tok = res.text.match(/freetoken="([^"]+)/)?.[1] ?? res.text.match(/data-dl="([^"]+)/)?.[1];
    if (!srv || !tok) throw pw.error(name ? "emload.com did not give a download link" : "emload.com did not answer as expected");
    const uid = res.text.match(/uid\s*=\s*"(\d+)/)?.[1], key = c.siteKey(res.text, "recaptcha2");
    if (!uid || !key) throw pw.error("emload.com uses a check that Pathweft cannot show");
    const origin = pw.url(res.url).origin, xhr = { "X-Requested-With": "XMLHttpRequest", Referer: res.url };
    const delay = (await pw.get(`${origin}/api/${uid}/ddelay?userid=${uid}`, { headers: xhr })).text.match(/\d+/)?.[0];
    if (!delay) throw pw.error("emload.com did not give a download link");
    const answer = await c.captchaAndWait(delay, { kind: "recaptcha2", siteKey: key, page: res.url }, "emload.com");
    const checked = await pw.post(`${origin}/captcha/php/checkGoogleCaptcha.php`, [["response", answer]], { headers: xhr });
    if (checked.text.trim() !== "1") throw pw.error("Wrong CAPTCHA");
    return { url: `${c.clean(srv)}download.php?accesstoken=${c.clean(tok)}`, headers: { Referer: res.url }, connections: 1, name };
  },
});
