// MountFile. After JDownloader's hoster/MountFileNet.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?!d\/)([A-Za-z0-9]+)$/)?.[1] ?? null;
}

function isGone(res) {
  return />\s*File not found\s*<|File was deleted by owner or due to a violation of service rules/i.test(res.text);
}

function checkErrors(res) {
  c.checkRes(res, "mountfile.net", isGone);
  if (/Unfortunately, it can be downloaded only with premium/i.test(res.text)) throw pw.error("mountfile.net requires a premium account for this file");
  if (/Sorry, you have reached a download limit for today/i.test(res.text)) throw pw.retry(3600, "Daily download limit reached");
  if (/All slots for the slow download are in use now/i.test(res.text)) throw pw.retry(1800, "All slow download slots are in use");
  const w = res.text.match(/(?:You should wait|Please wait) (\d+) minutes before downloading next file/i)?.[1];
  if (w) throw pw.retry(Number(w) * 60, "Download limit reached");
}

function parseInfo(html) {
  const m = html.match(/<h2\s*style\s*=\s*"margin:0"\s*>\s*([^<>"]*?)\s*<\/h2>\s*<div\s*class\s*=\s*"comment"\s*>\s*([0-9.,\sTGKBM]+)/);
  return { name: c.clean(m?.[1]), size: m?.[2] };
}

host({
  id: "mountfile",
  name: "MountFile",
  version: 2,
  domains: ["mountfile.net"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    checkErrors(res);
    const { name } = parseInfo(res.text);
    if (!name && !/downloadPageTableV2/.test(res.text)) throw pw.error("mountfile.net did not answer as expected");
    let r2 = await pw.post(res.url, [["free", "Slow download"], ["hash", id]], { headers: { Referer: res.url } });
    checkErrors(r2);
    const wait = Number(r2.text.match(/var sec = (\d+)/)?.[1] ?? 60);
    if (wait > 90) await c.waitSeconds(wait, "mountfile.net");
    if (/<div id="(\w+)".+grecaptcha\.render\(\s*'\1',/s.test(r2.text) || /g-recaptcha/.test(r2.text)) {
      const key = c.siteKey(r2.text, "recaptcha2");
      if (!key) throw pw.error("mountfile.net did not give a download link");
      const since = Date.now();
      const tok = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: r2.url });
      if (wait > 0 && wait <= 90) await c.waitSeconds(wait, "mountfile.net", since);
      r2 = await pw.post(r2.url, [["free", "Get download link"], ["hash", id], ["g-recaptcha-response", tok]], { headers: { Referer: r2.url } });
    } else if (/h-captcha|hcaptcha\.com/i.test(r2.text)) {
      const key = c.siteKey(r2.text, "hcaptcha");
      if (!key) throw pw.error("mountfile.net did not give a download link");
      const since = Date.now();
      const tok = await pw.captcha({ kind: "hcaptcha", siteKey: key, page: r2.url });
      if (wait > 0 && wait <= 90) await c.waitSeconds(wait, "mountfile.net", since);
      r2 = await pw.post(r2.url, [["free", "Get download link"], ["hash", id], ["g-recaptcha-response", tok], ["h-captcha-response", tok]], { headers: { Referer: r2.url } });
    } else {
      throw pw.error("mountfile.net did not give a download link");
    }
    checkErrors(r2);
    const dl = r2.text.match(/"(https?:\/\/d\d+\.mountfile\.net\/[^<>"]*?)"/)?.[1] ??
      r2.text.match(/<div style="margin: 10px auto 20px" class="center">[\t\n\r ]+<a href="(https?:\/\/[^<>"]*?)"/)?.[1];
    if (!dl) throw pw.error("mountfile.net did not give a download link");
    return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
  },
});
