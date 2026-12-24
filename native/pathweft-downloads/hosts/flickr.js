// Flickr. After JDownloader's hoster/FlickrCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

const RE_PATH = /^\/photos\/([^/]+)\/(\d+)(?:\/in\/album-\d+|\/in\/gallery-\d+@N\d+-\d+)?\/?$/i;

function takesUrl(url) {
  return /^(?:www\.)?flickr\.com$/i.test(url?.host ?? "") && RE_PATH.test(url?.path ?? "");
}

function extractModelExport(html) {
  const m = /modelExport\s*:\s*(\{[\s\S]*?\})\s*,\s*auth\s*:/i.exec(html) || /modelExport\s*:\s*(\{[^\n]+\})/i.exec(html);
  return m ? c.jsonParse(m[1]) : null;
}

async function fetchPhoto(url) {
  const m = RE_PATH.exec(url?.path ?? "");
  if (!m) throw pw.gone();
  const user = m[1], fid = m[2];
  const res = await pw.get(url.href);
  if (res.gone) throw pw.gone();
  if (res.status === 403) throw pw.error("Flickr requires an account for this photo");
  c.checkStatus(res, "Flickr");
  const html = res.text || "";
  if (/div class="Four04Case">|>\s*This member is no longer active on Flickr/i.test(html)) throw pw.gone();

  let title = null, dlUrl = null;
  const model = extractModelExport(html);
  const photo = (model?.main ?? model)?.["photo-models"]?.[0];
  if (photo?.mediaType === "video" || /class="videoplayer main-photo"/i.test(html)) throw pw.error("Flickr videos are not supported");
  if (photo) {
    if (photo.title) title = c.cleanName(photo.title);
    if (photo.sizes && typeof photo.sizes === "object") {
      let bestW = -1;
      for (const [k, sz] of Object.entries(photo.sizes)) {
        if (!sz?.url) continue;
        const w = k === "o" ? 1e9 : (Number(sz.width) || 0);
        if (w > bestW) {
          bestW = w;
          dlUrl = sz.url.startsWith("//") ? ("https:" + sz.url) : sz.url;
        }
      }
    }
  }
  if (!dlUrl) {
    const ogI = /<meta[^>]+property=["']og:image["'][^>]+content=["']([^"']+)["']/i.exec(html);
    if (ogI) dlUrl = ogI[1].replace(/&amp;/g, "&");
  }
  if (!dlUrl) throw pw.error("Flickr did not give a download link");

  if (!title) {
    const ogT = /<meta[^>]+property=["']og:title["'][^>]+content=["']([^"']+)["']/i.exec(html);
    if (ogT) title = c.cleanName(ogT[1]);
  }
  const extMatch = /\.([a-z0-9]{2,5})(?:[?#]|$)/i.exec(dlUrl);
  const extStr = extMatch ? ("." + extMatch[1].toLowerCase()) : ".jpg";
  let name = title ? `${title}_${fid}` : `${user}_${fid}`;
  if (!/\.[a-z0-9]{2,5}$/i.test(name)) name += extStr;
  return { name, size: null, url: dlUrl };
}

host({
  id: "flickr",
  name: "Flickr",
  version: 1,
  domains: ["flickr.com"],
  takes: takesUrl,
  async list(url) {
    if (!takesUrl(url)) throw pw.gone();
    try {
      const info = await fetchPhoto(url);
      return c.row(url, info.name, info.size);
    } catch (e) {
      if (!e.refusal) throw e;
      return c.row(url, null, null, e.refusal.kind === "gone");
    }
  },
  async direct(url) {
    if (!takesUrl(url)) throw pw.gone();
    const info = await fetchPhoto(url);
    return { url: info.url, headers: { Referer: url.href }, connections: 1, name: info.name };
  },
});
