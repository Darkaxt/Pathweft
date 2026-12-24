// WuShare. After JDownloader's hoster/WuShareCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/file\/([A-Za-z0-9]+)$/)?.[1] ?? null;
}

function isGone(res) { return />\s*Page not found/i.test(res.text); }

function parseInfo(html) {
  const m = html.match(/<span class="fn">([^<>"]*?)<\/span> \(<span class="cb">(\d+)<\/span>\)/);
  return { name: c.clean(m?.[1]), size: m?.[2] ? Number(m[2]) : null };
}

host({
  id: "wushare",
  name: "WuShare",
  version: 1,
  domains: ["wushare.com"],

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
    c.checkRes(res, "wushare.com", isGone);
    const { name } = parseInfo(res.text);
    if (!name) throw pw.error("wushare.com did not answer as expected");
    const xhr = { "X-Requested-With": "XMLHttpRequest", Accept: "application/json, text/javascript, */*; q=0.01", Referer: res.url };
    const r1 = await pw.post(res.url, [["action", "free_download"]], { headers: xhr });
    if (/"status"\s*:\s*"oversize"/.test(r1.text)) throw pw.error("wushare.com requires a premium account for this file");
    const code = await pw.captcha({ kind: "image", image: `${pw.url(res.url).origin}/captcha`, page: res.url });
    const r2 = await pw.post(res.url, [["action", "get_download_link"], ["captcha_response_field", code]], { headers: xhr });
    if (/"error_captcha"/.test(r2.text)) throw pw.error("Wrong CAPTCHA");
    const wait = r2.text.match(/"status"\s*:\s*"waiting"\s*,\s*"time"\s*:\s*(\d+)/)?.[1];
    if (wait) throw pw.retry(Number(wait), "Download limit reached");
    const dl = r2.text.match(/"link"\s*:\s*"(https?:\/\/[^<>"]*?)"/)?.[1];
    if (!dl) throw pw.error("wushare.com did not give a download link");
    return { url: dl, headers: { Referer: res.url }, connections: 1, name };
  },
});
