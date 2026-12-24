// File2btc. After JDownloader's hoster/File2btcCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/file\.([A-Za-z0-9]+)$/)?.[1] ?? null;
}

function isOffline(res) {
  return res.gone || /^File Not Found$/i.test(res.text.trim());
}

function parseInfo(html) {
  let fn = html.match(/<font size='3' color='grey'>([^<]+)<\/font><br>/)?.[1];
  if (!fn) {
    fn = html.match(/div style="height: 45px;">([^<]+)<\/div>/)?.[1]
      ?? html.match(/<title>([^<]+)<\/title>/)?.[1];
    if (fn && /type="video\/mp4"/.test(html) && !/\.mp4$/i.test(fn.trim())) fn = fn.trim() + ".mp4";
  }
  const fs = html.match(/>\s*Size:\s*<b>([^<]+)<\/b>/i)?.[1];
  return { name: fn ? pw.unescape(fn).trim() : null, size: fs ? pw.size(fs) : null };
}

host({
  id: "file2btc",
  name: "File2btc",
  version: 1,
  domains: ["file2btc.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const res = await pw.get(url.href);
    if (isOffline(res)) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const { name, size } = parseInfo(res.text);
    if (!name && size === null) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, name, size, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkStatus(res);
    if (isOffline(res)) throw pw.gone();
    const waitMin = res.text.match(/>\s?You have to wait\s*<b>(\d+)<\/b>\s*minutes?/i)?.[1];
    if (waitMin) throw pw.retry(Number(waitMin) * 60, `You have to wait ${waitMin} minutes`);
    if (/color='orange'><b>\s*Premium Only\s*<\/b>/.test(res.text)) throw pw.error("This file is available for Premium users only");
    const { name } = parseInfo(res.text);

    const base = res.text.match(/use <a href=.(https?:\/\/[^<>"']+=)/)?.[1];
    if (!base) throw pw.error("File2btc did not give a download link");
    const post = await pw.post(`${url.origin}/commands/download.php`, { hash: id }, { headers: { Referer: res.url } });
    c.checkStatus(post);
    await pw.wait(1, "File2btc download wait");
    const dllink = base + post.text.trim();
    if (!/^https?:\/\//i.test(dllink)) throw pw.error("File2btc did not give a download link");
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
  },
});
