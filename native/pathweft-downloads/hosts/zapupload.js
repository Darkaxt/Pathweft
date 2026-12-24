// Zapupload. After JDownloader's hoster/ZapuploadTop.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:[a-z]{2}\/)?([A-Za-z0-9]+)\/file$/i)?.[1] ?? null;
}

host({
  id: "zapupload",
  name: "Zapupload",
  version: 1,
  domains: ["zapupload.top"],
  takes: url => fid(url) !== null,
  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const name = c.cleanName(res.text.match(/class="text-break h3">([^<]+)</i)?.[1]);
    const size = pw.size(res.text.match(/<div class="col">\s*<span>\((\d+[^<]+)\)\s*<\/span>/i)?.[1]);
    if (!name && !size) return c.row(url, null, null, false);
    return c.row(url, name, size);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    let res = await pw.get(url.href);
    c.checkStatus(res, "Zapupload");
    const name = c.cleanName(res.text.match(/class="text-break h3">([^<]+)</i)?.[1]);
    const form1 = pw.forms(res.text).find(f => c.fieldValue(f, "method") !== null);
    if (!form1) throw pw.error("Zapupload did not give a download link");
    pw.setCookie(res.url, "adb", "1");
    res = await pw.post(form1.action ? c.absUrl(form1.action, res.url) : res.url, form1.fields, {
      headers: { Origin: `https://www.${url.host}`, Referer: res.url },
    });
    c.checkStatus(res, "Zapupload");
    const forms2 = pw.forms(res.text);
    const form2 = forms2.find(f => f.id === "down_2Form") ?? (forms2.length === 1 ? forms2[0] : null);
    if (!form2) throw pw.error("Zapupload did not give a download link");
    const cfgRaw = res.text.match(/const downloadConfig = (\{[\s\S]*?\})\s+/)?.[1];
    if (!cfgRaw) throw pw.error("Zapupload did not give a download link");
    const cfg = c.jsonParse(cfgRaw, "Zapupload");
    if (Number(cfg?.captcha) === 1) {
      if (String(cfg?.captcha_type ?? "").toLowerCase() === "minigame") {
        throw pw.error("Zapupload uses a check that Pathweft cannot show");
      }
      const ok = await c.handleCaptcha(res.text, form2, res.url, "Zapupload");
      if (!ok) throw pw.error("Zapupload uses a check that Pathweft cannot show");
    }
    res = await pw.post(form2.action ? c.absUrl(form2.action, res.url) : res.url, form2.fields, { headers: { Referer: res.url } });
    c.checkStatus(res, "Zapupload");
    const csrf = res.text.match(/name="csrf-token"\s+content="([^"]+)"/i)?.[1];
    if (!csrf) throw pw.error("Zapupload did not give a download link");
    pw.setCookie(res.url, "rqf", id);
    const gen = await pw.post(`${url.origin}/${id}/file/generate`, [], {
      headers: { Accept: "application/json, text/javascript, */*; q=0.01", "x-requested-with": "XMLHttpRequest", Origin: `https://www.${url.host}`, "x-csrf-token": csrf, Referer: res.url },
    });
    const j = c.jsonParse(gen.text, "Zapupload");
    if (!j?.download_link) {
      const msg = j?.message ?? j?.error;
      if (msg) throw pw.retry(300, String(msg));
      throw pw.error("Zapupload did not give a download link");
    }
    return { url: String(j.download_link), headers: { Referer: res.url }, connections: 1, name };
  },
});
