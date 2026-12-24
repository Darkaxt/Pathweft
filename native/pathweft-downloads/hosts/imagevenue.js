// ImageVenue. After JDownloader's hoster/ImageVenueCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function takesUrl(url) {
  const h = (url?.host ?? "").toLowerCase();
  const p = url?.path ?? "";
  if (/^img\d+\.imagevenue\.com$/i.test(h) && p === "/img.php" && url.query?.image) return true;
  if (/^img\d+\.imagevenue\.com$/i.test(h) && /^\/loc\d+\/th_\d+[^/]+$/i.test(p)) return true;
  if (/^cdn-thumbs\.imagevenue\.com$/i.test(h) && /^\/[^/]+\/[^/]+\/[^/]+\/[A-Z0-9]+_t\.jpg$/i.test(p)) return true;
  if (/^cdn-images\.imagevenue\.com$/i.test(h) && /^\/[^/]+\/[^/]+\/[^/]+\/[A-Za-z0-9]+[^/?]*\.(?:png|jpe?g)$/i.test(p)) return true;
  if (/^cdno-data\.imagevenue\.com$/i.test(h) && /^\/html\.[^/]+\/upload\d+\/loc\d+\/[^/]+\.(?:png|jpe?g)$/i.test(p)) return true;
  if (/^(?:www\.)?imagevenue\.com$/i.test(h) && p === "/view/o/" && url.query?.i && url.query?.h) return true;
  if (/^(?:www\.)?imagevenue\.com$/i.test(h) && /^\/(?!GA)[A-Za-z0-9]+$/.test(p)) return true;
  return false;
}

function contentUrl(url) {
  const href = url.href;
  const cdnImg = href.match(/^https?:\/\/cdn-images\.[^/]+\/[^/]+\/[^/]+\/[^/]+\/([A-Za-z0-9]+)/i)?.[1];
  if (cdnImg) return `https://www.imagevenue.com/${cdnImg}`;
  const thOld = href.match(/^https?:\/\/(img\d+)\.[^/]+\/loc\d+\/th_(\d+[^/]+)/i);
  if (thOld) return `https://www.imagevenue.com/view/o/?i=${thOld[2]}&h=${thOld[1]}`;
  const thNew = href.match(/^https?:\/\/cdn-thumbs\.[^/]+\/[^/]+\/[^/]+\/[^/]+\/([A-Z0-9]+)_t\.jpg/i)?.[1];
  if (thNew) return `https://www.imagevenue.com/${thNew}`;
  const cdno = href.match(/^https?:\/\/cdno-data\.[^/]+\/html\.([^/]+)\/upload\d+\/loc\d+\/([^/]+\.(?:png|jpe?g))/i);
  if (cdno) return `https://www.imagevenue.com/view/o/?i=${cdno[2]}&h=${cdno[1]}`;
  return href;
}

const GONE_RE = /This image does not exist on this server|<title>404 Not Found<\/title>|>The requested URL \/img\.php was not found on this server\.</i;

function extract(html) {
  const dllink =
    html.match(/data-toggle="full">\s*<img src="(https?:\/\/[^<>"]+)"/i)?.[1] ??
    html.match(/<img src="(https?:\/\/[^"]+)"[^>]*id="main-image"/i)?.[1] ??
    null;
  const name = c.cleanName(
    html.match(/<title>\s*(?:ImageVenue\.com\s*-)?\s*(.*?)\s*<\/title>/i)?.[1] ??
    html.match(/src="https?:\/\/[^"]+"[^>]*alt="([^<>"]+)"/i)?.[1]
  );
  return { dllink, name };
}

host({
  id: "imagevenue",
  name: "ImageVenue",
  version: 1,
  domains: ["imagevenue.com"],
  takes: takesUrl,
  async list(url) {
    if (!takesUrl(url)) throw pw.gone();
    const target = contentUrl(url);
    let res = await pw.get(target);
    if (res.gone || GONE_RE.test(res.text)) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    if (/Continue to your image|Continue to ImageVenue/i.test(res.text)) res = await pw.get(target);
    const { dllink, name } = extract(res.text);
    if (!dllink) return c.row(url, null, null, /tempval\.focus\(\)/i.test(res.text));
    return c.row(url, name, null);
  },
  async direct(url) {
    if (!takesUrl(url)) throw pw.gone();
    const target = contentUrl(url);
    let res = await pw.get(target);
    if (res.gone || GONE_RE.test(res.text)) throw pw.gone();
    c.checkStatus(res, "ImageVenue");
    if (/Continue to your image|Continue to ImageVenue/i.test(res.text)) {
      res = await pw.get(target, { headers: { Referer: res.url } });
      c.checkStatus(res, "ImageVenue");
    }
    const { dllink, name } = extract(res.text);
    if (!dllink) {
      if (/tempval\.focus\(\)/i.test(res.text)) throw pw.gone();
      throw pw.error("ImageVenue did not give a download link");
    }
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
  },
});
