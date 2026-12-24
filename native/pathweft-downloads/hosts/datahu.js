// Data.hu. After JDownloader's hoster/DataHu.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/get\/(\d+)\/([^<>"/%]+)$/)?.[1] ?? null;
}

function contentUrl(url) {
  return url.href.replace(/^http:\/\//i, "https://").replace(/\.html$/i, "");
}

function isGone(res) {
  return /Az adott fájl nem létezik\.|Az adott fájl már nem elérhető\./i.test(res.text);
}

host({
  id: "datahu",
  name: "Data.hu",
  version: 1,
  domains: ["data.hu"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const target = contentUrl(url);
    const res = await pw.get(`https://data.hu/api.php?act=check_download_links&links=${encodeURIComponent(target)}%2C`);
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.status >= 500) return c.row(url.href, null, null, false);
    let data;
    try { data = JSON.parse(res.text); } catch { return c.row(url.href, null, null, false); }
    const info = data?.link_info?.[target];
    if (!info) return c.row(url.href, null, null, false);
    const gone = String(info.status ?? "").toLowerCase() !== "online";
    return c.row(url.href, info.filename ? String(info.filename) : null, info.filesize ? pw.size(String(info.filesize)) : null, gone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const target = contentUrl(url);
    const res = await pw.get(target);
    c.checkRes(res, "data.hu", isGone);
    if (/class='slow_dl_error_text'/.test(res.text)) throw pw.error("data.hu requires a premium account for this file");
    const form = pw.forms(res.text).find(f => f.id === "captcha_form");
    let dl = null;
    if (form) {
      const key = c.siteKey(res.text, "recaptcha2");
      if (!key) throw pw.error("data.hu did not give a download link");
      c.setField(form, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: key, page: res.url }));
      const r2 = await c.submitForm(form, res.url, { headers: { Accept: "*/*", "X-Requested-With": "XMLHttpRequest", Referer: res.url } });
      const data = c.parseJson(r2.text, "data.hu");
      dl = typeof data?.redirect === "string" && data.redirect ? data.redirect : null;
      if (!dl && data?.message) throw pw.error("Wrong CAPTCHA");
    } else {
      dl = res.text.match(/["'](https?:\/\/ddl\d+\.data\.hu\/get\/\d+\/\d+\/.*?)["']/)?.[1] ?? null;
    }
    if (!dl) throw pw.error("data.hu did not answer as expected");
    return { url: dl, headers: { Referer: res.url }, connections: 1, name: null };
  },
});
