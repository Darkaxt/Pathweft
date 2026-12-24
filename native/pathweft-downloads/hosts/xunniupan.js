// Xunniupan (xunniuyun.com). After JDownloader's hoster/XunniupanCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:file|down2?)-([a-z0-9]+)\.html$/i)?.[1] ?? null;
}

function isOffline(res) {
  return res.gone || />文件资源若被删除，可能的原因有|内容涉及不良信息。/.test(res.text);
}

host({
  id: "xunniupan",
  name: "Xunniupan",
  version: 1,
  domains: [
    "xunniuyun.com", "xunniufxpan.com", "xunniuwp.com", "xunniufxp.com",
    "xunniu-pan.com", "xunniufile.com", "xunniupan.co", "xunniupan.com", "xun-niu.com",
  ],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const page = `http://www.xunniuyun.com/file-${id}.html`;
    const res = await pw.get(page);
    if (isOffline(res)) return c.listRow(page, null, null, true);
    if (res.status >= 500) return c.listRow(page, null, null, false);
    const fn = res.text.match(/<div class="span\d+">\s*<h1>([^<>"]+)<\/h1>/)?.[1];
    const fs = res.text.match(/>\s*文件大小\s*：([^<>"]+)</i)?.[1];
    if (!fn && !fs) return c.listRow(page, null, null, false);
    return c.listRow(page, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(`${pw.unescape(fs)}b`) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const page = `http://www.xunniuyun.com/file-${id}.html`;
    let res = await pw.get(page);
    c.checkStatus(res);
    if (isOffline(res)) throw pw.gone();
    const fn = res.text.match(/<div class="span\d+">\s*<h1>([^<>"]+)<\/h1>/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    const waitSec = Number(res.text.match(/var\s*secs\s*=\s*(\d+);/)?.[1] ?? 0);
    if (waitSec > 180) throw pw.retry(waitSec, "Download limit reached");
    if (waitSec > 0) await pw.wait(waitSec, "Xunniupan free download wait");

    if (res.text.includes(`/down2-${id}`)) {
      res = await pw.get(`http://www.xunniuyun.com/down2-${id}.html`, { headers: { Referer: res.url } });
      c.checkStatus(res);
    }
    if (res.text.includes(`/down-${id}`)) {
      res = await pw.get(`http://www.xunniuyun.com/down-${id}.html`, { headers: { Referer: res.url } });
      c.checkStatus(res);
    }

    let action = res.text.match(/url\s*:\s*'([^']+)'/)?.[1] ?? "ajax.php";
    if (!action.startsWith("/")) action = "/" + action;
    const ajaxUrl = `http://www.xunniuyun.com${action}`;
    const xhr = { "X-Requested-With": "XMLHttpRequest", Referer: res.url };

    const code = await pw.captcha({ kind: "image", image: "http://www.xunniuyun.com/imagecode.php", page: res.url });
    const chk = await pw.post(ajaxUrl, { action: "check_code", code }, { headers: xhr });
    c.checkStatus(chk);
    if (chk.text.trim() === "false") throw pw.error("Wrong CAPTCHA");

    const dlRes = await pw.post(ajaxUrl, { action: "load_down_addr1", file_id: id }, { headers: xhr });
    c.checkStatus(dlRes);
    let dllink = dlRes.text.match(/"([^"]*dl2\.php[^"]+)"/)?.[1]
      ?? dlRes.text.match(/true\|<a href="([^<>"]+)/)?.[1]
      ?? dlRes.text.match(/true\|(https?:\/\/[^<>"]+)/)?.[1];
    if (!dllink) throw pw.error("Xunniupan did not give a download link");
    if (/^vip\.php/i.test(dllink)) throw pw.error("This file is available for Premium users only");
    dllink = pw.url(dllink, dlRes.url)?.href ?? dllink;
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
  },
});
