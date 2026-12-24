// 567yun (567file). After JDownloader's hoster/FiveSixSevenFileCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:file|down2?)-(\d+)\.html$/i)?.[1] ?? null;
}

function isOffline(res) {
  return res.gone || />\s*文件不存在或已删除/.test(res.text);
}

host({
  id: "567yun",
  name: "567yun",
  version: 1,
  domains: ["567yun.cn", "567file.com", "567pan.cn"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const res = await pw.get(url.href);
    if (isOffline(res)) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const fn = res.text.match(/<h1>([^<]+)<\/h1>/)?.[1];
    const fs = res.text.match(/>\s*文件大小：([^>]*?)&nbsp;/)?.[1];
    if (!fn && !fs) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(`${fs}b`) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    let res = await pw.get(url.href);
    c.checkStatus(res);
    if (isOffline(res)) throw pw.gone();
    const fn = res.text.match(/<h1>([^<]+)<\/h1>/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    if (res.text.includes(`down2-${id}`)) {
      await pw.get(`${url.origin}/down2-${id}.html`, { headers: { Referer: res.url } });
      res = await pw.get(`${url.origin}/down-${id}.html`, { headers: { Referer: `${url.origin}/down2-${id}.html` } });
      c.checkStatus(res);
    }
    const sign = res.text.match(/sign=([a-f0-9]+)/)?.[1];
    const xhr = { "X-Requested-With": "XMLHttpRequest", Referer: res.url };
    let time; try { time = JSON.parse((await pw.get(`${url.origin}/ajax.php?action=load_time`, { headers: xhr })).text).waittime; } catch {}
    if (!(Number(time) >= 0)) throw pw.error("567yun did not give a download link");
    if (Number(time) >= 180) throw pw.retry(Number(time), "Download limit reached");
    if (Number(time) > 0) await pw.wait(Number(time), "567yun free download wait");
    const code = await pw.captcha({ kind: "image", image: `${url.origin}/imagecode.php`, page: res.url });
    const checked = await pw.post(`${url.origin}/ajax.php`, { action: "check_code", code }, { headers: xhr });
    if (/^false$/i.test(checked.text.trim())) throw pw.error("Wrong CAPTCHA");
    const form = { action: "load_down_addr10", file_id: id };
    if (sign) form.sign = sign;
    const ajax = await pw.post(`${url.origin}/ajax.php`, form, {
      headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
    });
    c.checkStatus(ajax);
    let dllink = ajax.text.match(/((?:https?:\/\/[^/]+)?\/dl\.php[^"']+)/)?.[1]
      ?? ajax.text.match(/true\|(https?:\/\/[^<>"]+)/)?.[1];
    if (!dllink) {
      if (/vip\.php/.test(res.text)) throw pw.retry(300, "Free download is temporarily unavailable");
      throw pw.error("567yun did not give a download link");
    }
    if (/account\.php|vip\.php/.test(dllink)) throw pw.error("Account required to download this file");
    dllink = pw.url(dllink, ajax.url)?.href ?? dllink;
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
  },
});
