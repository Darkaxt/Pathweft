// Swiftuploads / Uploadzap / Akirabox / Filearn / Up4share. After JDownloader's hoster/SwiftuploadsCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]+)\/file$/i)?.[1] ?? null;
}

host({
  id: "swiftuploads",
  name: "Swiftuploads",
  version: 1,
  domains: ["swiftuploads.com", "uploadzap.com", "akirabox.com", "akirabox.to", "filearn.top", "up4share.org"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    pw.setCookie(url.href, "adb", "1");
    pw.setCookie(url.href, "gdpr_cookie", "1");
    if (url.host.toLowerCase().endsWith("akirabox.com")) {
      const res = await pw.get(`https://akirabox.com/api/files?url=${encodeURIComponent(url.href)}`);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      let j;
      try { j = JSON.parse(res.text); } catch { return c.row(url, null, null, false); }
      if (!j?.name) return c.row(url, null, null, false);
      return c.row(url, c.cleanName(j.name), j.size ? pw.size(String(j.size)) : null);
    }
    const res = await pw.get(url.href);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const name = c.cleanName(res.text.match(/span class="text-break h3"[^>]*>([^<]+)/i)?.[1]);
    const size = pw.size(res.text.match(/>\s*Size\s*:\s*<\/span>([^<]+)<\/p>/i)?.[1]);
    if (!name && !size) return c.row(url, null, null, false);
    return c.row(url, name ?? id, size);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    pw.setCookie(url.href, "adb", "1");
    pw.setCookie(url.href, "gdpr_cookie", "1");
    let res = await pw.get(url.href);
    c.checkStatus(res, "Swiftuploads");
    const name = c.cleanName(res.text.match(/span class="text-break h3"[^>]*>([^<]+)/i)?.[1]) ?? id;
    const form1 = pw.forms(res.text).find(f => c.fieldValue(f, "method") !== null);
    if (!form1) throw pw.error("Swiftuploads did not give a download link");
    res = await pw.post(form1.action ? c.absUrl(form1.action, res.url) : res.url, form1.fields, {
      headers: { Origin: `https://www.${url.host}`, Referer: res.url },
    });
    c.checkStatus(res, "Swiftuploads");
    const forms2 = pw.forms(res.text);
    const form2 = forms2.find(f => f.id === "down_2Form") ?? (forms2.length === 1 ? forms2[0] : null);
    if (!form2) throw pw.error("Swiftuploads did not give a download link");
    const cfgRaw = res.text.match(/const downloadConfig = (\{[\s\S]*?\})\s+/)?.[1];
    if (!cfgRaw) throw pw.error("Swiftuploads did not give a download link");
    const cfg = c.jsonParse(cfgRaw, "Swiftuploads");
    if (Number(cfg?.captcha) === 1) {
      const ok = await c.handleCaptcha(res.text, form2, res.url, "Swiftuploads");
      if (!ok) throw pw.error("Swiftuploads uses a check that Pathweft cannot show");
    }
    res = await pw.post(form2.action ? c.absUrl(form2.action, res.url) : res.url, form2.fields, { headers: { Referer: res.url } });
    c.checkStatus(res, "Swiftuploads");
    const csrf = res.text.match(/name="csrf-token"\s+content="([^"]+)"/i)?.[1];
    if (!csrf) throw pw.error("Swiftuploads did not give a download link");
    pw.setCookie(res.url, "rqf", id);
    const gen = await pw.post(`${url.origin}/${id}/file/generate`, [], {
      headers: { Accept: "application/json, text/javascript, */*; q=0.01", "x-requested-with": "XMLHttpRequest", Origin: `https://www.${url.host}`, "x-csrf-token": csrf, Referer: res.url },
    });
    const j = c.jsonParse(gen.text, "Swiftuploads");
    if (!j?.download_link) {
      const msg = j?.message ?? j?.error;
      if (msg) throw pw.retry(300, String(msg));
      throw pw.error("Swiftuploads did not give a download link");
    }
    return { url: String(j.download_link), headers: { Referer: res.url }, connections: 1, name };
  },
});
