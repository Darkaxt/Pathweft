// Google Photos. After JDownloader's hoster/GooglePhotos.java (https://jdownloader.org).
const c = use("filehosts3-common");

function matchUrl(url) {
  const m = (url?.path ?? "").match(/^\/share\/([A-Za-z0-9\-_]+)\/photo\/([A-Za-z0-9\-_]+)$/);
  if (!m || !url.query?.key) return null;
  return { shareKey: m[1], photoId: m[2], key: url.query.key };
}

function findPhotoUrl(html) {
  let dl = html.match(/2\][\t\n\r ]*?,"(https?:\/\/[^<>"]*?)"/i)?.[1];
  if (!dl) {
    dl = html.match(/"(https:\/\/[^<>"]+\/pw\/[^<>"]+)"/i)?.[1];
    if (dl) {
      const w = html.match(/data-width="(\d+)"/i)?.[1];
      const h = html.match(/data-height="(\d+)"/i)?.[1];
      if (w && h) dl += `=w${w}-h${h}-no?authuser=0`;
    }
  }
  return dl ?? html.match(/data-url="(https:\/\/[^"]+)"/i)?.[1] ?? null;
}

host({
  id: "googlephotos",
  name: "Google Photos",
  version: 1,
  domains: ["photos.google.com"],
  takes: url => matchUrl(url) !== null,
  async list(url) {
    const info = matchUrl(url);
    if (!info) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const isVideo = /data-isvideo="true"/i.test(res.text);
    const dl = isVideo
      ? (res.text.match(/(https?:\/\/video(?:-downloads)?\.googleusercontent\.com\/[A-Za-z0-9\-_]+)/i)?.[1] ?? "video")
      : findPhotoUrl(res.text);
    if (!dl) return c.row(url, null, null, false);
    const baseName = info.photoId.replace(/-/g, " ");
    return c.row(url, baseName + (isVideo ? ".mp4" : ".jpg"), null);
  },
  async direct(url) {
    const info = matchUrl(url);
    if (!info) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkStatus(res, "Google Photos");
    const isVideo = /data-isvideo="true"/i.test(res.text);
    const baseName = info.photoId.replace(/-/g, " ");
    let dllink = null;
    if (isVideo) {
      dllink =
        res.text.match(/(https?:\/\/video\.googleusercontent\.com\/[A-Za-z0-9\-_]+)/i)?.[1] ??
        res.text.match(/(https?:\/\/video-downloads\.googleusercontent\.com\/[A-Za-z0-9\-_]+)/i)?.[1];
      if (!dllink) {
        const batchUrl = `https://photos.google.com/_/PhotosUi/data/batchexecute?rpcids=pLFTfd&source-path=${url.path}&rt=c`;
        const freq = `[[["pLFTfd","[[\\"${info.photoId}\\"],null,\\"${info.key}\\"]",null,"generic"]]]`;
        const bres = await pw.post(batchUrl, [["f.req", freq]], { headers: { Origin: "https://photos.google.com", Referer: "https://photos.google.com/" } });
        dllink = bres.text.match(/(https:\/\/video-downloads[^\\"]+)/i)?.[1] ?? null;
      }
      if (!dllink) {
        const m = res.text.match(/u003d(https%3A%2F%2F[^"]*?mp4)[^",]*?(?:hd720|medium|small)(?:"|,)/i)?.[1];
        if (m) try { dllink = decodeURIComponent(m); } catch { dllink = m; }
      }
    } else {
      dllink = findPhotoUrl(res.text);
    }
    if (!dllink) throw pw.error("Google Photos did not give a download link");
    return { url: dllink, headers: { Referer: "https://photos.google.com/" }, connections: 1, name: baseName + (isVideo ? ".mp4" : ".jpg") };
  },
});
