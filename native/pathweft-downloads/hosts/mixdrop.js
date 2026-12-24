// MixDrop. After JDownloader's hoster/MixdropCo.java (https://jdownloader.org).
const c = use("filehosts1-common");

const DEAD = new Set(["mixdrop.co", "md3b0j6hj.com", "mixdroop.bz", "mixdroop.co", "mixdrop.bz", "mixdrop.ch", "mixdrop.gl", "mixdrop.sx", "mixdrop.to", "mixdrop.vc", "mixdrp.co", "mixdrp.to", "mixdrop.is", "mixdrop.ms"]);

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:f|e|emb)\/([a-z0-9]+)$/i)?.[1] ?? null;
}

function pageUrl(url) {
  const id = fid(url);
  const host = url.host.toLowerCase().replace(/^www\./, "");
  return `https://${DEAD.has(host) ? "mixdrop.ag" : host}/f/${id}`;
}

host({
  id: "mixdrop",
  name: "MixDrop",
  version: 1,
  domains: [
    "mixdrop.ag", "mixdrop.co", "mixdrop.to", "mixdrop.top", "mixdrop.club", "mixdrop.sx", "mixdrop.bz", "mixdroop.bz",
    "mixdrop.vc", "mdy48tn97.com", "mdbekjwqa.pw", "mdfx9dc8n.net", "mdzsmutpcvykb.net", "mixdrop.ms", "mixdrop.is",
    "mixdrop.si", "mixdrop.ps", "mixdrop.my", "mixdrop.sn", "mixdrop.cfd", "mixdrop.cv", "mixdrop23.net", "mxdrop.to",
    "m1xdrop.net", "m1xdrop.com", "m1xdrop.bz", "m1xdrop.click", "mixdrp.click", "miixdrop.net", "miiixdrop.net",
    "miiiixdrop.net", "miixdrop.com", "miixdrop.top", "mixdrop.vip", "mxdrop.sx", "mxdrop.top", "mxdrop.click",
  ],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(pageUrl(url));
    const gone = res.gone || /\/imgs\/illustration-notfound\.png/.test(res.text);
    const m = res.text.match(/imgs\/icon-file\.png"[^>]*\/> <span title="([^"]+)">[^<>]*<\/span>([^<>"]+)<\/div>/);
    return c.listRes(res, url.href, m?.[1], m?.[2], () => gone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    let res = await pw.get(pageUrl(url));
    c.checkRes(res, "mixdrop.ag", r => /\/imgs\/illustration-notfound\.png/.test(r.text));
    const m = res.text.match(/imgs\/icon-file\.png"[^>]*\/> <span title="([^"]+)">[^<>]*<\/span>([^<>"]+)<\/div>/);
    const name = c.clean(m?.[1]);
    const cont = res.text.match(/((?:\/\/[^/]+\/f\/[a-z0-9]+)?\?download)/i)?.[1];
    if (cont) res = await pw.get(pw.url(cont, res.url).href, { headers: { Referer: res.url } });
    const csrf = res.text.match(/name="csrf" content="([^<>"]+)"/)?.[1];
    if (!csrf && !name) throw pw.error("mixdrop.ag did not answer as expected");
    const tsKey = res.text.match(/data-cf-key="([^"]+)"/)?.[1];
    const tok = tsKey
      ? await pw.captcha({ kind: "turnstile", siteKey: tsKey, page: res.url })
      : await pw.captcha({ kind: "recaptcha2", siteKey: "6LetXaoUAAAAAB6axgg4WLG9oZ_6QLTsFXZj-5sd", page: res.url, invisible: true });
    const r2 = await pw.post(res.url, [["a", "genticket"], ["csrf", csrf ?? ""], ["token", tok]], {
      headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
    });
    const data = c.parseJson(r2.text, "mixdrop.ag");
    if (data?.url) return { url: String(data.url), headers: { Referer: res.url }, connections: 1, name };
    const msg = String(data?.msg ?? "");
    if (/Failed captcha verification/i.test(msg)) throw pw.error("Wrong CAPTCHA");
    if (/File not found/i.test(msg)) throw pw.gone();
    throw pw.error(msg || "mixdrop.ag did not give a download link");
  },
});
