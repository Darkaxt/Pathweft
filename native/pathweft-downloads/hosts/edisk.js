// eDisk. After JDownloader's hoster/EdiskCz.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:[a-z]{2}\/)?(?:stahni|download|stiahni)\/(\d+)\/.+\.html$/i)?.[1] ?? null;
}

function contentUrl(url) {
  const part = url.path.match(/^\/(?:[a-z]{2}\/)?[^/]+\/(.+)$/)?.[1];
  return `https://www.edisk.cz/download/${part}`;
}

function isGone(res) {
  return /id="error_msg"|>Tento soubor již neexistuje|>This file does not exist/i.test(res.text);
}

function parseInfo(html) {
  const m = html.match(/<h1>([^<>"]+) \((\d+[^<>"]+)\)<\/h1>/);
  const name = m?.[1] ?? html.match(/\/filetypes\/[a-z0-9]+\.png" alt="([^<>"]+)"/)?.[1];
  return { name: c.clean(name), size: m?.[2] ? c.clean(m[2]) : null };
}

host({
  id: "edisk",
  name: "eDisk",
  version: 1,
  domains: ["edisk.cz", "edisk.sk", "edisk.eu"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(contentUrl(url), { headers: { "Accept-Language": "en-us;q=0.7,en;q=0.3" } });
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(contentUrl(url), { headers: { "Accept-Language": "en-us;q=0.7,en;q=0.3" } });
    c.checkRes(res, "edisk.cz", isGone);
    const { name } = parseInfo(res.text);
    const id = res.text.match(/data\.filesId\s*=\s*(\d+);/)?.[1];
    if (!id) throw pw.error(name ? "edisk.cz did not give a download link" : "edisk.cz did not answer as expected");
    const origin = pw.url(res.url).origin;
    const hdr = { Accept: "application/json, text/plain, */*", "Requested-With-AngularJS": "true", Referer: res.url };
    const cr = await pw.post(`${origin}/ajax/generatecaptcha`, null, { json: { url: `/files/downloadslow/${id}/` }, headers: hdr });
    const capUrl = c.parseJson(cr.text, "edisk.cz")?.captcha;
    if (!capUrl) throw pw.error("edisk.cz did not give a download link");
    const code = await pw.captcha({ kind: "image", image: pw.url(String(capUrl), res.url).href, page: res.url });
    const r2 = await pw.post(res.url, null, { json: { triplussest: "devět", captcha_id: `/files/downloadslow/${id}/`, captcha: code }, headers: hdr });
    const data = c.parseJson(r2.text, "edisk.cz");
    if (!data?.redirect && data?.msg) throw pw.error("Wrong CAPTCHA");
    if (!data?.redirect) throw pw.error("edisk.cz did not give a download link");
    const dl = pw.url(String(data.redirect), res.url)?.href;
    if (!dl) throw pw.error("edisk.cz did not give a download link");
    return { url: dl, headers: { Referer: res.url }, connections: 2, name };
  },
});
