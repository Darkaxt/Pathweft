// Jumploads. After JDownloader's hoster/JumploadsCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/file\/([A-Za-z0-9_-]+)(?:\/[^/]+)?$/i)?.[1] ?? null;
}

function pageUrl(url) {
  const host = url.host.toLowerCase().replace(/^www\./, "");
  return host === "goloady.com" ? `https://jumploads.com${url.path}` : url.href;
}

function isGone(res) {
  return />\s*The file you are trying to download is no longer available|>\s*This could be due to the following reasons>\s*The file has been removed because of/i.test(res.text);
}

function parseInfo(html) {
  const name = html.match(/filename[^"]*"[^>]*>([^<]+)<\/h2>/)?.[1];
  const size = html.match(/filesize[^"]*"[^>]*>([^<]+)<\/h2>/)?.[1];
  return { name: c.clean(name), size };
}

host({
  id: "jumploads",
  name: "Jumploads",
  version: 1,
  domains: ["jumploads.com", "goloady.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(pageUrl(url));
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(pageUrl(url));
    c.checkRes(res, "jumploads.com", isGone);
    if (/class="passwordLockedFile"/.test(res.text)) throw pw.error("Password protected files are not supported on jumploads.com");
    if (/>\s*Content you have requested is Private/i.test(res.text)) throw pw.error("jumploads.com says this file is private");
    const { name } = parseInfo(res.text);
    const direct = res.text.match(/href="((?:https?:\/\/[^/]+)?\/dl\/[^"]+)"/)?.[1];
    if (direct) return { url: pw.url(direct, res.url).href, headers: { Referer: res.url }, connections: 1, name };
    let srv = res.text.match(/(?:freeaccess|data-srv)\s*=\s*"([^"]+)"/)?.[1];
    const tok = res.text.match(/(?:freetoken|data-dl)\s*=\s*"([^"]+)"/)?.[1];
    if (srv && srv.toLowerCase() === "dlsize") throw pw.error("jumploads.com requires a premium account for files of this size");
    if (!srv || !tok) throw pw.error(name ? "jumploads.com did not give a download link" : "jumploads.com did not answer as expected");
    const origin = pw.url(res.url).origin;
    const code = await c.captchaAndWait(res.text.match(/id="freetimer"[^>]*>(\d+)</)?.[1] ?? 45, { kind: "image", image: `${origin}/captcha/php/captcha.php`, page: res.url }, "jumploads.com");
    const checked = await pw.post(`${origin}/captcha/php/check_captcha.php`, [["captcha_code", code], ["token", tok]], { headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url } });
    if (/^not_match$/i.test(checked.text.trim())) throw pw.error("Wrong CAPTCHA");
    if (!/^code_match$/i.test(checked.text.trim())) throw pw.error("jumploads.com did not give a download link");
    try { srv = decodeURIComponent(srv); } catch { /* leave as-is */ }
    return { url: `${srv}download.php?accesstoken=${tok}`, headers: { Referer: res.url }, connections: 1, name };
  },
});
