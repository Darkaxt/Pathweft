// DuFile. After JDownloader's hoster/DuFileCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:file|down)\/([a-z0-9]+)\.html$/i)?.[1] ?? null;
}

function isOffline(res) {
  return res.gone || /404 Not Found/i.test(res.text);
}

host({
  id: "dufile",
  name: "DuFile",
  version: 1,
  domains: ["dufile.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const page = `${url.origin}/file/${id}.html`;
    const res = await pw.get(page);
    if (isOffline(res)) return c.listRow(page, null, null, true);
    if (res.status >= 500) return c.listRow(page, null, null, false);
    const fn = res.text.match(/class="title">([^<>"]*?)<\/h2>/)?.[1];
    const fs = res.text.match(/文件大小：<b>([^<>"]*?)<\/b>/i)?.[1];
    if (!fn && !fs) return c.listRow(page, null, null, false);
    return c.listRow(page, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const page = `${url.origin}/file/${id}.html`;
    const res = await pw.get(page);
    c.checkStatus(res);
    if (isOffline(res)) throw pw.gone();
    const fn = res.text.match(/class="title">([^<>"]*?)<\/h2>/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    const waitMin = res.text.match(/id="down_interval_tag"[^>]*>(\d+)<\/span>\s*分钟</i)?.[1];
    if (waitMin) throw pw.retry(Number(waitMin) * 60, `Wait ${waitMin} minutes before next download`);

    const waitSec = Number(res.text.match(/id="wait_input"[^>]*>(\d+)<\/span>/)?.[1] ?? 30);
    if (waitSec > 600) throw pw.retry(waitSec, "Download limit reached");
    if (waitSec > 0) await pw.wait(waitSec, "DuFile free download wait");

    const downRes = await pw.get(`${url.origin}/down/${id}.html`, { headers: { Referer: res.url } });
    c.checkStatus(downRes);
    const code = await pw.captcha({ kind: "image", image: `${url.origin}/down_code.php`, page: downRes.url });
    const chk = await pw.post(`${url.origin}/down_code.php`, { action: "yz", id, code }, {
      headers: { "X-Requested-With": "XMLHttpRequest", Referer: downRes.url },
    });
    c.checkStatus(chk);
    if (chk.text.trim() === "0") throw pw.error("Wrong CAPTCHA");

    const ddRes = await pw.get(`${url.origin}/dd.php?file_key=${id}&p=1`, { headers: { Referer: downRes.url } });
    c.checkStatus(ddRes);
    const dllink = ddRes.text.match(/<a id="downs" href="(https?:\/\/[^"]+)/)?.[1]
      ?? ddRes.text.match(/href="(https?:\/\/[^"]+\w+\.sufile\.net(?::\d+)?\/down\/[^"]+)/)?.[1];
    if (!dllink) throw pw.error("DuFile did not give a download link");
    return { url: dllink, headers: { Referer: ddRes.url }, connections: 1, name };
  },
});
