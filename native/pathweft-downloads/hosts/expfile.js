// Expfile. After JDownloader's hoster/ExpfileCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:file|down2?)-(\d+)\.html$/i)?.[1] ?? null;
}

host({
  id: "expfile",
  name: "Expfile",
  version: 1,
  domains: ["expfile.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    let res = await pw.get(url.href);
    if (res.text.match(/window\.location='down2-\d+\.html/)) {
      res = await pw.get(`${url.origin}/down2-${id}.html`, { headers: { Referer: res.url } });
    }
    if (res.gone) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const fn = res.text.match(/<h2>\s*文件名：([^<]+)<\/h2>/i)?.[1];
    const fs = res.text.match(/文件大小：<\/span><span class="rightnone">([^<>]+)</i)?.[1];
    if (!fn && !fs) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    let res = await pw.get(url.href);
    c.checkStatus(res);
    if (res.text.match(/window\.location='down2-\d+\.html/)) {
      res = await pw.get(`${url.origin}/down2-${id}.html`, { headers: { Referer: res.url } });
      c.checkStatus(res);
    }
    if (res.gone) throw pw.gone();
    const fn = res.text.match(/<h2>\s*文件名：([^<]+)<\/h2>/i)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    // The page's own steps for a visitor: the wait, the picture, then the address
    const xhr = { "X-Requested-With": "XMLHttpRequest", Referer: res.url };
    let time; try { time = JSON.parse((await pw.get(`${url.origin}/ajax.php?action=load_time`, { headers: xhr })).text).waittime; } catch {}
    if (!(Number(time) >= 0)) throw pw.error(name ? "Expfile did not give a download link" : "Expfile did not answer as expected");
    if (Number(time) >= 180) throw pw.retry(Number(time), "Download limit reached");
    if (Number(time) > 0) await pw.wait(Number(time), "Expfile free download wait");
    const code = await pw.captcha({ kind: "image", image: `${url.origin}/imagecode.php`, page: res.url });
    const checked = await pw.post(`${url.origin}/ajax.php`, { action: "check_code", code }, { headers: xhr });
    if (/^false$/i.test(checked.text.trim())) throw pw.error("Wrong CAPTCHA");
    const ajax = await pw.post(`${url.origin}/ajax.php`, { action: "load_down_addr1", file_id: id }, { headers: xhr });
    c.checkStatus(ajax);
    let dllink = ajax.text.match(/(cd\.php[^"']+)/)?.[1]
      ?? ajax.text.match(/true\|(https?:\/\/[^<>"]+)/)?.[1];
    if (!dllink) throw pw.error("Expfile did not give a download link");
    if (dllink.includes("account.php")) throw pw.error("Account required to download this file");
    dllink = pw.url(dllink, ajax.url)?.href ?? dllink;
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
  },
});
