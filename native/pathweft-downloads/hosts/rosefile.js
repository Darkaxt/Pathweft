// Rosefile. After JDownloader's hoster/RosefileNet.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:d\/)?([a-z0-9]{10})(?:\/([^/]+)\.html)?$/i)?.[1] ?? null;
}

function isGone(res) {
  return /404 File does not exist|>\s*The file has been deleted|"No file for this condition was found/i.test(res.text);
}

function parseInfo(html) {
  const name = html.match(/<title>\s*(.*?)\s*-\s*RoseFile\s*<\/title>/i)?.[1] ??
    html.match(/<h3>([^<]+)<\/h3>/)?.[1];
  let size = html.match(/<span class="h4">(\d+[^<>"]+)<\/span>/)?.[1];
  if (size && !/b/i.test(size)) size += "b";
  return { name: c.clean(name), size };
}

host({
  id: "rosefile",
  name: "Rosefile",
  version: 1,
  domains: ["rosefile.net", "rsfile.cc"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href.replace(/\/d\//i, "/"));
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href.replace(/\/d\//i, "/"));
    c.checkRes(res, "rosefile.net", isGone);
    if (/>\s*This file is available for Premium Users only/i.test(res.text)) throw pw.error("rosefile.net requires a premium account for this file");
    const { name } = parseInfo(res.text);
    const internalId = res.text.match(/add_(?:ref|coun)\((\d+)\);/)?.[1];
    if (!internalId) throw pw.error(name ? "rosefile.net did not give a download link" : "rosefile.net did not answer as expected");

    const origin = pw.url(res.url).origin;
    const xhr = { "X-Requested-With": "XMLHttpRequest", Accept: "text/plain, */*; q=0.01", Origin: origin, Referer: res.url };
    const tRes = await pw.get(`${origin}/ajax.php?action=load_time`, { headers: xhr });
    const wait = Number(c.parseJson(tRes.text, "rosefile.net")?.waittime_s ?? 0);
    if (wait > 300) throw pw.retry(wait, "Download limit reached");
    if (wait > 0) await c.waitSeconds(wait + 1, "rosefile.net");

    const dRes = await pw.get(`${origin}/d/${id}/${encodeURIComponent(name ?? id)}.html`, { headers: { Referer: res.url } });
    const fields = [["file_id", internalId]];
    const capNet = dRes.text.match(/id="captchas\.net"[^>]*src="(https?:\/\/image\.[^"]+)/)?.[1];
    if (/g-recaptcha/.test(dRes.text)) {
      const key = c.siteKey(dRes.text, "recaptcha2");
      if (!key) throw pw.error("rosefile.net did not give a download link");
      const tok = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: dRes.url });
      fields.push(["action", /=check_recaptcha/.test(dRes.text) ? "check_recaptcha" : "check_captcha"], ["token", tok], ["type", "recaptcha"]);
    } else if (/h-captcha/.test(dRes.text)) {
      const key = c.siteKey(dRes.text, "hcaptcha");
      if (!key) throw pw.error("rosefile.net did not give a download link");
      const tok = await pw.captcha({ kind: "hcaptcha", siteKey: key, page: dRes.url });
      fields.push(["action", "check_hcaptcha"], ["token", tok]);
    } else if (capNet) {
      const img = c.clean(capNet);
      const rand = pw.url(img)?.query?.random;
      if (rand) fields.push(["random", rand]);
      const code = await pw.captcha({ kind: "image", image: img, page: dRes.url });
      fields.push(["captcha", code], ["action", "check_captcha"], ["type", "captchasnet"]);
    } else {
      const code = await pw.captcha({ kind: "image", image: `${origin}/imagecode.php?t=${Date.now()}`, page: dRes.url });
      fields.push(["action", "check_code"], ["code", code]);
    }
    const aRes = await pw.post(`${origin}/ajax.php`, fields, { headers: { ...xhr, Referer: dRes.url } });
    if (/^false$/i.test(aRes.text.trim()) || /Verification code is wrong/i.test(aRes.text)) throw pw.error("Wrong CAPTCHA");
    const dl = aRes.text.match(/true\|<a href="([^<>"]+)/)?.[1] ?? aRes.text.match(/true\|(http[^<>"]+)/)?.[1];
    if (!dl) throw pw.error("rosefile.net did not give a download link");
    return { url: dl, headers: { Referer: res.url }, connections: 1, name };
  },
});
