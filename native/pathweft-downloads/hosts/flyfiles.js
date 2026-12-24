// FlyFiles. After JDownloader's hoster/FlyFilesNet.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/([a-z0-9]{10})$/i)?.[1] ?? null;
}

function isGone(res) { return />\s*File not found!/i.test(res.text); }

host({
  id: "flyfiles",
  name: "FlyFiles",
  version: 1,
  domains: ["flyfiles.net"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = `http://flyfiles.net/${id}`;
    pw.setCookie(target, "lang", "english");
    const res = await pw.get(target);
    const m = res.text.match(/id="file_det"[^>]*>\s+(.+) - ([\d.]+ (?:KB|MB|GB|TB))<br>/);
    return c.listRes(res, url.href, m?.[1], m?.[2], isGone);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = `http://flyfiles.net/${id}`;
    pw.setCookie(target, "lang", "english");
    const res = await pw.get(target);
    c.checkRes(res, "flyfiles.net", isGone);
    const m = res.text.match(/id="file_det"[^>]*>\s+(.+) - ([\d.]+ (?:KB|MB|GB|TB))<br>/);
    const name = c.clean(m?.[1]);
    if (/This file available for downloading only for premium users/i.test(res.text)) {
      throw pw.error("flyfiles.net requires a premium account for this file");
    }
    const wait = Number(res.text.match(/var\s+timeWait\s+=\s+(\d+);/)?.[1] ?? 0);
    if (wait > 0) throw pw.retry(wait, "Download limit reached");
    const fields = [["getDownLink", id], ["human", "1"]];
    const capImg = res.text.match(/"(\/captcha\/[^<>"]*?)"/)?.[1];
    const key = res.text.match(/'sitekey'\s*:\s*'([^']+)'/)?.[1];
    if (capImg) {
      fields.push(["captcha_value", await pw.captcha({ kind: "image", image: pw.url(capImg, res.url).href, page: res.url })]);
    } else if (/ReCaptchaDownload/.test(res.text)) {
      if (!key) throw pw.error("flyfiles.net uses a check that Pathweft cannot show");
      fields.push(["g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: key, page: res.url })]);
    } else if (/Hu?CaptchaDownload/.test(res.text)) {
      if (!key) throw pw.error("flyfiles.net uses a check that Pathweft cannot show");
      fields.push(["h-captcha-response", await pw.captcha({ kind: "hcaptcha", siteKey: key, page: res.url })]);
    } else if (!name) {
      throw pw.error("flyfiles.net did not answer as expected");
    }
    const r2 = await pw.post("https://flyfiles.net/", fields, { headers: { Referer: res.url } });
    if (/#downlinkCaptcha\|0/.test(r2.text)) throw pw.error("Wrong CAPTCHA");
    if (/#downlink\|#/.test(r2.text)) throw pw.retry(600, "Connection limit reached");
    const dl = r2.text.match(/#downlink\|(https?:\/\/\w+\.flyfiles\.net\/\w+\/.+)/)?.[1] ??
      r2.text.match(/(https?:\/\/[^\s"'<>]+)/)?.[1];
    if (!dl) throw pw.error("flyfiles.net requires a premium account for this file");
    return { url: dl, headers: { Referer: res.url }, connections: 1, name };
  },
});
