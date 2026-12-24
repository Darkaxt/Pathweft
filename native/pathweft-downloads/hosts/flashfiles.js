// FlashFiles. After JDownloader's hoster/FlashfilesCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9\-_]+)$/)?.[1] ?? null;
}

host({
  id: "flashfiles",
  name: "FlashFiles",
  version: 1,
  domains: ["flash-files.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const res = await pw.get(url.href);
    if (res.gone) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const fn = res.text.match(/>\s*Filename\s*:[^<]*<span[^>]*>([^<]+)<\/span>/i)?.[1]
      ?? res.text.match(/>\s*FileName\s*:\s*(?:&nbsp)?([^<>"]+)</i)?.[1];
    const fs = res.text.match(/>\s*FileSize\s*:[^<]*<span[^>]*>([^<]+)<\/span>/i)?.[1]
      ?? res.text.match(/>\s*FileSize\s*:([^<>"]+)</i)?.[1];
    if (!fn && !fs) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkStatus(res);
    if (res.gone) throw pw.gone();
    const fn = res.text.match(/>\s*Filename\s*:[^<]*<span[^>]*>([^<]+)<\/span>/i)?.[1]
      ?? res.text.match(/>\s*FileName\s*:\s*(?:&nbsp)?([^<>"]+)</i)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    const forms = pw.forms(res.text);
    const freeForm = forms.find(f => f.action && /freedownload\.php/i.test(f.action))
      ?? forms.find(f => f.action && /free(?:download)?\./i.test(f.action))
      ?? forms.find(f => /Free Download/i.test(f.html));
    if (!freeForm) throw pw.error("FlashFiles did not give a download link");

    const act1 = pw.url(freeForm.action || res.url, res.url)?.href ?? res.url;
    const res2 = await pw.post(act1, freeForm.fields, { headers: { Referer: res.url } });
    if (/\/ip-blocked/i.test(res2.url)) throw pw.retry(900, "IP blocked");
    c.checkStatus(res2);

    const waitSec = Number(res2.text.match(/counter\s*=\s*(\d+);/)?.[1] ?? 0);
    if (waitSec > 600) throw pw.retry(waitSec, "Download limit reached");

    let dlForm = pw.forms(res2.text).find(f => f.action && /download(?:file)?\.php/i.test(f.action))
      ?? pw.forms(res2.text).find(f => f.action && /linkgenerate\.php/i.test(f.action));
    if (!dlForm) throw pw.error("FlashFiles did not give a download link");

    const sk = c.siteKey(dlForm.html) ?? c.siteKey(res2.text);
    if (!sk && /g-recaptcha|recaptcha|h-captcha|cf-turnstile/i.test(dlForm.html)) {
      throw pw.error("FlashFiles uses a check that Pathweft cannot show");
    }
    const token = await c.waitAndCaptcha(waitSec, sk ? { kind: "recaptcha2", siteKey: sk, page: res2.url } : null, "FlashFiles free download wait");
    if (token) c.setField(dlForm, "g-recaptcha-response", token);

    let ref = res2.url;
    if (dlForm.action && /linkgenerate/i.test(dlForm.action)) {
      const genAct = pw.url(dlForm.action, ref)?.href ?? ref;
      const res3 = await pw.post(genAct, dlForm.fields, { headers: { Referer: ref } });
      c.checkStatus(res3);
      dlForm = pw.forms(res3.text).find(f => f.action && /download(?:file)?\.php/i.test(f.action));
      if (!dlForm) throw pw.error("FlashFiles did not give a download link");
      ref = res3.url;
    }

    const finalAct = pw.url(dlForm.action, ref)?.href ?? ref;
    const post = await pw.post(finalAct, dlForm.fields, { follow: false, headers: { Referer: ref } });
    c.checkStatus(post);
    const loc = post.headers.location ? pw.url(post.headers.location, post.url)?.href : null;
    if (!loc) throw pw.error("FlashFiles did not give a download link");
    return { url: loc, headers: { Referer: ref }, connections: 1, name };
  },
});
