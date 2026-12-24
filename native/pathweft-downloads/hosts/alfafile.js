// Alfafile. After JDownloader's hoster/AlfafileNet.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/file\/([A-Za-z0-9]+)$/)?.[1] ?? null;
}

function parseInfo(html) {
  const name = html.match(/id="st_file_name" title="([^<>"]*?)"/)?.[1];
  let size = html.match(/<span class="size">([^<>"]*?)<\/span>/)?.[1];
  if (size && size.includes(".") && size.includes(",")) size = size.replace(",", "");
  return { name: c.clean(name), size };
}

host({
  id: "alfafile",
  name: "Alfafile",
  version: 1,
  domains: ["alfafile.net"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    pw.setCookie(url.href, "lang", "en");
    const res = await pw.get(url.href);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    pw.setCookie(url.href, "lang", "en");
    const res = await pw.get(url.href);
    c.checkRes(res, "alfafile.net");
    const { name } = parseInfo(res.text);
    if (!name) throw pw.error("alfafile.net did not answer as expected");

    const tRes = await pw.get(`${url.origin}/download/start_timer/${id}`, {
      headers: { Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest", Referer: res.url },
    });
    const tData = c.parseJson(tRes.text, "alfafile.net");
    const html = String(tData.html ?? "");
    if (/>\s*This file can be downloaded by premium users only|>You can download files up to/.test(html)) {
      throw pw.error("alfafile.net requires a premium account for this file");
    }
    const rwait = html.match(/Try again in (\d+) minutes/)?.[1];
    if (rwait) throw pw.retry(Number(rwait) * 60, "Download limit reached");
    if (/You can't download not more than \d+ file at a time/.test(html)) throw pw.retry(1200, "Too many simultaneous downloads");
    if (/You have reached your daily downloads limit/.test(html)) throw pw.retry(10800, "Daily download limit reached");
    const redir = tData.redirect_url ? String(tData.redirect_url) : null;
    if (!redir) throw pw.error("alfafile.net did not give a download link");
    const wait = Number(tData.timer ?? html.match(/>(\d+)\s*<span>\s*s/)?.[1] ?? 0);
    if (wait > 0) await c.waitSeconds(wait, "alfafile.net");

    const r2 = await pw.get(pw.url(redir, res.url).href, { headers: { Referer: res.url } });
    if (r2.status === 404) throw pw.retry(300, "Server error 404");
    const form = pw.forms(r2.text).find(f => f.fields.some(([, v]) => v === "send")) ?? pw.forms(r2.text)[0];
    if (!form) throw pw.error("alfafile.net did not give a download link");
    if (/g-recaptcha/.test(r2.text)) {
      const key = c.siteKey(r2.text, "recaptcha2");
      if (!key) throw pw.error("alfafile.net did not give a download link");
      c.setField(form, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: key, page: r2.url }));
    } else if (/cf-turnstile/.test(r2.text)) {
      const key = c.siteKey(r2.text, "turnstile");
      if (!key) throw pw.error("alfafile.net did not give a download link");
      c.setField(form, "cf-turnstile-response", await pw.captcha({ kind: "turnstile", siteKey: key, page: r2.url }));
    }
    const r3 = await c.submitForm(form, r2.url, { headers: { Referer: r2.url } });
    if (/g-recaptcha|cf-turnstile/.test(r3.text)) throw pw.error("Wrong CAPTCHA");
    const dl = r3.text.match(/href="(https:\/\/[^<>"]*?)" class="big_button"><span>\s*Download<\/span>/)?.[1] ??
      r3.text.match(/"(https?:\/\/[a-z0-9-]+\.alfafile\.net\/dl\/[^<>"]*?)"/)?.[1] ??
      r3.text.match(/"(https?:\/\/[a-z0-9-]+\.alfafile\.[a-z]+\/download\/[^<>"]*?)"/)?.[1];
    if (!dl) throw pw.error("alfafile.net did not give a download link");
    return { url: dl, headers: { Referer: r3.url }, connections: 1, name };
  },
});
