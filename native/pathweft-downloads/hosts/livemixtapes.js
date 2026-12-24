// LiveMixtapes. After JDownloader's LiveMixTapesCom.java (svn_trunk r54312).
const c = use("filehosts2-common");

const PATH_RE = /^\/(?:download(?:\/mp3)?\/(\d+)\/([a-z0-9\-]+)\.html|mixtape\/([^/]+)|play\/(\d+))$/i;
const DIRECT_RE = /^https?:\/\/club\.livemixtapes\.com\/play\/(\d+)/i;
const ALBUM_OR_MIXTAPE_RE = /^\/(?:download\/\d+|mixtape\/[^/]+)/i;

function getFid(url) {
  const m = url.path.match(/\/(\d+)(?:\/[a-z0-9\-]+\.html)?$/i) || url.path.match(/\/mixtape\/([^/]+)/i);
  return m ? m[1] : "mixtape";
}

async function parsePage(url, solveCaptcha) {
  if (DIRECT_RE.test(url.href)) {
    return { direct: url.href, name: `${getFid(url)}.mp3`, isDirect: true };
  }
  let res = await pw.get(url.href);
  if (res.gone) return { gone: true };
  c.checkStatus(res);
  if (res.url && res.url.includes("verify-user.php")) {
    if (!solveCaptcha) return { uncheckable: true };
    const forms = pw.forms(res.text);
    const form = forms.find(f => c.getField(f, "submit") === "Submit") || forms[0];
    if (!form) throw pw.error("LiveMixtapes captcha form not found");
    const key = c.siteKey(res.text, "recaptcha");
    if (!key) throw pw.error("LiveMixtapes uses a check that Pathweft cannot show");
    const token = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: res.url });
    c.setField(form, "g-recaptcha-response", token);
    const action = form.action ? (form.action.startsWith("http") ? form.action : pw.url(form.action, res.url)?.href) : res.url;
    res = await pw.post(action, form.fields, { headers: { Referer: res.url } });
    if (res.gone) return { gone: true };
    c.checkStatus(res);
  }
  const html = res.text;
  if (/>Not Found<\/|The page you requested could not be found\.|<[^>]*>This mixtape is no longer available for download\.</i.test(html)) {
    return { gone: true };
  }
  let name = html.match(/<title>\s*(.*?)\s*(?:Mixtape\s*(?:Hosted by.+))?\s*</i)?.[1] || getFid(url);
  name = pw.unescape(name).trim();
  if (!/\.(mp3|zip)$/i.test(name)) {
    name += ALBUM_OR_MIXTAPE_RE.test(url.path) ? ".zip" : ".mp3";
  }
  return { html, name, isDirect: false };
}

host({
  id: "livemixtapes",
  name: "LiveMixtapes",
  version: 1,
  domains: ["livemixtapes.com"],
  takes: url => PATH_RE.test(url.path),
  async list(url) {
    const info = await parsePage(url, false);
    if (info.gone) return c.listRow(url.href, null, null, true);
    if (info.uncheckable) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name, null, false);
  },
  async direct(url) {
    const info = await parsePage(url, true);
    if (info.gone) throw pw.gone();
    if (info.isDirect) return { url: info.direct, name: info.name };
    const html = info.html;
    if (!/>\s*NO SIGN UP\s*\/\s*LOGIN REQUIRED/i.test(html) && /class="download-member-only"/i.test(html)) {
      throw pw.error("LiveMixtapes requires an account for this download");
    }
    const dlId = html.match(/\/images\/share\/(\d+)/)?.[1];
    if (!dlId) throw pw.error("LiveMixtapes page did not contain a download id");
    const apiRes = await pw.post(`https://api.livemixtapes.com/v3/mixtapes/${dlId}/download`, "", {
      headers: { "X-Api-Key": "CUZD8nfMwMnjzzADA5U2acZPQW806lX9" },
    });
    c.checkStatus(apiRes);
    let data;
    try { data = JSON.parse(apiRes.text); } catch { throw pw.error("LiveMixtapes did not answer as expected"); }
    const dllink = data?.download_url;
    if (!dllink) {
      if (data?.message === "Unauthorized") throw pw.error("LiveMixtapes requires an account");
      throw pw.error(data?.message || "LiveMixtapes did not give a download link");
    }
    return { url: dllink, name: info.name, connections: 1 };
  },
});
