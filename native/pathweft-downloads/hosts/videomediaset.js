// Video Mediaset. After JDownloader's VideoMediasetIt.java (svn_trunk r49070).
const c = use("filehosts2-common");

const URL_RE = /^https?:\/\/(?:www\.)?video\.mediaset\.it\/(?:video\/.*?\.html|player\/playerIFrame\.shtml\?id=\d+)/i;

function getStreamId(href) {
  return href.match(/video\.mediaset\.it\/video\/[^<>"]*?\/[^<>"]*?\/(\d+)\//i)?.[1]
    || href.match(/(\d+)\.html$/i)?.[1]
    || href.match(/id=(\d+)/i)?.[1]
    || null;
}

function fmtDate(input) {
  if (!input) return null;
  const m = input.match(/^(\d{2})\/(\d{2})\/(\d{4})$/);
  return m ? `${m[3]}-${m[2]}-${m[1]}` : input;
}

async function fetchVideo(url) {
  const streamId = getStreamId(url.href);
  if (!streamId) return { unknown: true };
  const metaRes = await pw.get(`http://plr.video.mediaset.it/html/metainfo.sjson?id=${streamId}`);
  if (metaRes.gone || /^\s*\{\s*\}\s*$/.test(metaRes.text)) return { gone: true };
  c.checkStatus(metaRes);
  const title = metaRes.text.match(/"title"\s*:\s*"([^"]+)"/)?.[1];
  const prodDate = metaRes.text.match(/"production-date"\s*:\s*"([^"]+)"/)?.[1];
  if (!title) return { unknown: true };

  let name = pw.unescape(title).trim();
  const df = fmtDate(prodDate);
  if (df) name = `${df}_video_mediaset_it_${name}`;

  const cfgRes = await pw.get("http://www.video.mediaset.it/player/js/mediaset/Configuration.js");
  const cdnVar = cfgRes.text.match(/var CDN_SELECTOR_URL\s*=\s*(.*?);/)?.[1] || "";
  const cdnUrl = cdnVar.includes("mediaset.net")
    ? `http://cdnsel01.mediaset.net/GetCdn.aspx?format=json&streamid=${streamId}`
    : `http://cdnselector.xuniplay.fdnames.com/GetCDN.aspx?format=json&streamid=${streamId}`;
  const cdnRes = await pw.get(cdnUrl);
  if (cdnRes.gone) return { gone: true };
  c.checkStatus(cdnRes);
  const videoList = cdnRes.text.match(/"videoList"\s*:\s*\[([^\]]*)\]/)?.[1];
  if (!videoList) return { unknown: true };
  const links = [...videoList.matchAll(/"(http:\/\/[^<>"]*?)"/g)].map(m => m[1]);
  if (links.length === 0) return { unknown: true };
  const dllink = pw.unescape(links.length >= 3 ? links[2] : (links.length >= 2 ? links[1] : links[0]));
  if (dllink.includes("Error400") || /\/Cartello_NotAvailable\.wmv/i.test(cdnRes.text) || dllink.includes("error/Not_Available.mp4")) {
    return { geoBlocked: true, name: `${name}.mp4` };
  }
  const em = dllink.match(/\.(mp4|wmv|flv|webm)(?:[?#]|$)/i);
  const ext = em ? "." + em[1].toLowerCase() : ".mp4";
  return { name: name + ext, dllink };
}

host({
  id: "videomediaset",
  name: "Video Mediaset",
  version: 1,
  domains: ["video.mediaset.it"],
  takes: url => URL_RE.test(url.href),
  async list(url) {
    const info = await fetchVideo(url);
    if (info.gone) return c.listRow(url.href, null, null, true);
    if (info.unknown) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name, null, false);
  },
  async direct(url) {
    const info = await fetchVideo(url);
    if (info.gone) throw pw.gone();
    if (info.geoBlocked) throw pw.error("Video Mediaset content is geo-blocked or DRM protected");
    if (info.unknown) throw pw.error("Video Mediaset did not give a download link");
    return { url: info.dllink, name: info.name };
  },
});
