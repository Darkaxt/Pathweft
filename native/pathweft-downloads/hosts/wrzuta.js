// Wrzuta.net. After JDownloader's hoster/WrzutaNet.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/file\/([A-Za-z0-9]{20})(?:\/([^/]+))?$/i)?.[1] ?? null;
}

host({
  id: "wrzuta",
  name: "Wrzuta.net",
  version: 1,
  domains: ["wrzuta.net"],
  takes: url => fid(url) !== null,
  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(`https://api.wrzuta.net/apiJD2/link.php?link=${encodeURIComponent(url.href)}`);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    let j;
    try { j = JSON.parse(res.text); } catch { return c.row(url, null, null, false); }
    if (String(j?.status ?? "").toLowerCase() !== "ok") return c.row(url, null, null, /not found/i.test(String(j?.status)));
    return c.row(url, c.cleanName(j.FileName), j.size ? pw.size(String(j.size)) : null);
  },
  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || />\s*Strona nie istnieje/i.test(res.text)) throw pw.gone();
    c.checkStatus(res, "Wrzuta.net");
    const name = c.cleanName(res.text.match(/>([^<]+)<\/h6>/i)?.[1]);
    const form = pw.forms(res.text).find(f => c.fieldValue(f, "download_file") !== null);
    if (!form) throw pw.error("Account required to download this file");
    const sk = form.html.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? res.text.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!sk) throw pw.error("Wrzuta.net uses a check that Pathweft cannot show");
    const token = await pw.captcha({ kind: "turnstile", siteKey: sk, page: res.url });
    c.setField(form, "cf-turnstile-response", token);
    const action = form.action ? c.absUrl(form.action, res.url) : res.url;
    const post = await pw.post(action, form.fields, { follow: false, headers: { Referer: res.url } });
    c.checkStatus(post, "Wrzuta.net");
    const dl = post.headers?.location ?? (c.isDirect(post) ? post.url : null);
    if (!dl) throw pw.error("Wrzuta.net did not give a download link");
    return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name };
  },
});
