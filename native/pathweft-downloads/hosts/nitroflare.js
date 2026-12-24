// NitroFlare. After JDownloader's hoster/NitroFlareCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:view|watch)\/([A-Z0-9]+)/i)?.[1] ?? null;
}

host({
  id: "nitroflare",
  name: "NitroFlare",
  version: 1,
  domains: ["nitroflare.com", "nitroflare.net", "nitro.download"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://nitroflare.com/api/v2/getFileInfo?files=${encodeURIComponent(id)}`);
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.status >= 500 || /upgrading the site system/i.test(res.text)) return c.row(url.href, null, null, false);
    let data;
    try { data = JSON.parse(res.text); } catch { return c.row(url.href, null, null, false); }
    const info = data?.result?.files?.[id];
    if (!info) return c.row(url.href, null, null, Array.isArray(data?.result?.files));
    const gone = String(info.status ?? "").toLowerCase() !== "online";
    return c.row(url.href, info.name ? String(info.name) : null, info.size != null ? Number(info.size) : null, gone);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const origin = url.origin;
    const res = await pw.get(`${origin}/view/${id}`);
    c.checkRes(res, "nitroflare.com", r => />\s*This file has been removed|>\s*File doesn't exist<|This file has been removed due/i.test(r.text));
    const name = c.clean(res.text.match(/<b>File\s*Name\s*:\s*<\/b><span title="([^<>"]*?)"/)?.[1] ??
      res.text.match(/alt="" \/><span title="([^<>"]*?)">/)?.[1]);
    if (!name && !/goToFreePage|CountDownTimer/i.test(res.text)) throw pw.error("nitroflare.com did not answer as expected");

    const xhr = { "X-Requested-With": "XMLHttpRequest", Referer: res.url };
    await pw.post(`${origin}/ajax/setCookie.php`, [["fileId", id]], { headers: xhr });
    const freeRes = await pw.post(res.url, [["goToFreePage", ""]], { headers: { Referer: res.url } });
    const start = await pw.post(`${origin}/ajax/freeDownload.php`, [["method", "startTimer"], ["fileId", id]], { headers: xhr });
    if (/only for premium/i.test(start.text)) throw pw.error("nitroflare.com requires a premium account for this file");
    if (!/^\s*1\s*$/.test(start.text)) throw pw.error("nitroflare.com did not give a download link");

    const wait = Number(freeRes.text.match(/<div id="CountDownTimer" data-timer="(\d+)"/)?.[1] ?? 60);
    const fields = [["method", "fetchDownload"]];
    if (/plugins\/cool-captcha\/captcha\.php/.test(freeRes.text)) {
      const since = Date.now();
      const code = await pw.captcha({ kind: "image", image: `${origin}/plugins/cool-captcha/captcha.php`, page: freeRes.url });
      if (wait > 0) await c.waitSeconds(wait, "nitroflare.com", since);
      fields.push(["captcha", code]);
    } else if (/h-captcha|hcaptcha/i.test(freeRes.text)) {
      const key = c.siteKey(freeRes.text, "hcaptcha");
      if (!key) throw pw.error("nitroflare.com did not give a download link");
      if (wait > 90) await c.waitSeconds(wait, "nitroflare.com");
      const since = Date.now();
      const tok = await pw.captcha({ kind: "hcaptcha", siteKey: key, page: freeRes.url });
      if (wait > 0 && wait <= 90) await c.waitSeconds(wait, "nitroflare.com", since);
      fields.push(["g-recaptcha-response", tok], ["h-captcha-response", tok]);
    } else {
      const key = c.siteKey(freeRes.text, "recaptcha2");
      if (!key) throw pw.error("nitroflare.com did not give a download link");
      if (wait > 90) await c.waitSeconds(wait, "nitroflare.com");
      const since = Date.now();
      const tok = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: freeRes.url });
      if (wait > 0 && wait <= 90) await c.waitSeconds(wait, "nitroflare.com", since);
      fields.push(["captcha", tok], ["g-recaptcha-response", tok]);
    }

    const r2 = await pw.post(`${origin}/ajax/freeDownload.php`, fields, { headers: xhr });
    if (/The captcha wasn't entered correctly|You have to fill the captcha/i.test(r2.text)) throw pw.error("Wrong CAPTCHA");
    const dl = r2.text.match(/"(https?:\/\/[a-z0-9-_]+\.(?:nitroflare\.com|nitroflare\.net|nitro\.download)\/[^"]+)"/i)?.[1] ??
      r2.text.match(/href="(https?:\/\/[^"]+)"[^>]*>Click here to download/i)?.[1];
    if (!dl) throw pw.error("nitroflare.com did not give a download link");
    return { url: dl, headers: { Referer: freeRes.url }, connections: 1, name };
  },
});
