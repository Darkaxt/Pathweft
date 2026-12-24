// Jioupload. After JDownloader's hoster/JiouploadXyz.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]{10,})$/)?.[1] ?? null;
}

function pageUrl(url) {
  const host = url.host.toLowerCase().replace(/^www\./, "");
  return host === "zoroly.lol" ? `https://jioupload.com${url.path}` : url.href;
}

function parseInfo(html) {
  const name = html.match(/File name:\s*<\/b>\s*<\/span>\s*<span class="detail-value"[^>]*>([^<]+)<\/span>/)?.[1] ??
    html.match(/<h5 class="text-secondary mb-3"[^>]*>\s*(?:About )?([^<]+)<\/h5>/)?.[1];
  const size = html.match(/File size:\s*<\/b>\s*<\/span>\s*<span class="detail-value"[^>]*>([^<]+)<\/span>/)?.[1];
  return { name: c.clean(name), size };
}

host({
  id: "jioupload",
  name: "Jioupload",
  version: 2,
  domains: ["jioupload.com", "jioupload.xyz", "zoroly.lol", "ajdown.space", "domesy.lol"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(pageUrl(url));
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(pageUrl(url));
    c.checkRes(res, "jioupload.com");
    const { name } = parseInfo(res.text);
    const f1 = pw.forms(res.text).find(f => c.hasField(f, "method"));
    if (!f1) throw pw.error(name ? "jioupload.com did not give a download link" : "jioupload.com did not answer as expected");
    const origin = pw.url(res.url).origin;
    pw.setCookie(res.url, "adb", "1");
    const r1 = await c.submitForm(f1, res.url, { headers: { Origin: origin, Referer: res.url } });
    const redir = r1.text.match(/window\.location\.href = "(https?:\/\/[^"]+)/)?.[1];
    const blog = redir ? pw.url(redir)?.query?.url : null;
    if (!blog || !/^https?:\/\//i.test(blog)) throw pw.error("jioupload.com did not give a download link");
    const r2 = await pw.get(res.url, { headers: { Referer: blog } });
    const forms = pw.forms(r2.text);
    const f2 = forms.find(f => f.id === "down_2Form") ?? (forms.length === 1 ? forms[0] : null);
    const cfgRaw = r2.text.match(/const downloadConfig = (\{.*?\})\s+/s)?.[1];
    if (!f2 || !cfgRaw) throw pw.error("jioupload.com did not give a download link");
    const cfg = c.parseJson(cfgRaw, "jioupload.com");
    if (Number(cfg.captcha) === 1) {
      if (/class="h-captcha"/.test(r2.text)) {
        const key = c.siteKey(r2.text, "hcaptcha");
        if (!key) throw pw.error("jioupload.com did not give a download link");
        const tok = await pw.captcha({ kind: "hcaptcha", siteKey: key, page: r2.url });
        c.setField(f2, "g-recaptcha-response", tok);
        c.setField(f2, "h-captcha-response", tok);
      } else {
        const key = c.siteKey(r2.text, "recaptcha2");
        if (!key) throw pw.error("jioupload.com did not give a download link");
        c.setField(f2, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: key, page: r2.url }));
      }
    }
    const r3 = await c.submitForm(f2, r2.url, { headers: { Origin: origin, Referer: r2.url } });
    const csrf = r3.text.match(/name="csrf-token" content="([^"]+)"/)?.[1];
    if (!csrf) throw pw.error("jioupload.com did not give a download link");
    pw.setCookie(r3.url, "rqf", id);
    const r4 = await pw.post(`${origin}/${id}/file/generate`, [], {
      headers: { Accept: "application/json, text/javascript, */*; q=0.01", "x-requested-with": "XMLHttpRequest", Origin: origin, "x-csrf-token": csrf, Referer: r3.url },
    });
    const data = c.parseJson(r4.text, "jioupload.com");
    if (!data?.download_link) throw pw.error(String(data?.message ?? data?.error ?? "jioupload.com did not give a download link"));
    return { url: String(data.download_link), headers: { Referer: r3.url }, connections: 8, name };
  },
});
