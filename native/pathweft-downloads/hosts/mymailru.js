// My.mail.ru. After JDownloader's MyMailRu.java (svn_trunk r51944).
const c = use("filehosts2-common");

const URL_RE = /^https?:\/\/(?:my\.mail\.ru\/[^<>"]*?video\/(?:top#video=\/[a-z0-9\-_]+\/[a-z0-9\-_]+\/[a-z0-9\-_]+\/\d+|[^<>"]*?\/\d+\.html)|(?:videoapi\.my|api\.video)\.mail\.ru\/videos\/embed\/[^/]+\/[^/]+\/[a-z0-9\-_]+\/\d+\.html|my\.mail\.ru\/[^/]+\/[^/]+\/video\/embed\/[a-z0-9\-_]+\/\d+|my\.mail\.ru\/video\/embed\/-?\d+)/i;
const EMBED_3_RE = /^https?:\/\/(?:videoapi\.my|api\.video)\.mail\.ru\/videos\/embed\/([^/]+\/[^/]+)\/([a-z0-9\-_]+\/\d+)\.html/i;
const EMBED_4_RE = /^https?:\/\/[^/]+\/([^/]+\/[^/]+)\/video\/embed\/([a-z0-9\-_]+\/\d+)$/i;

function normalizeUrl(href) {
  const m3 = href.match(EMBED_3_RE);
  if (m3) return `https://my.mail.ru/${m3[1]}/video/${m3[2]}.html`;
  const m4 = href.match(EMBED_4_RE);
  if (m4) return `https://my.mail.ru/${m4[1]}/video/${m4[2]}.html`;
  return href;
}

async function fetchVideo(url) {
  let target = normalizeUrl(url.href);
  let res = await pw.get(target);
  if (res.gone) return { gone: true };
  c.checkStatus(res);

  if (/my\.mail\.ru\/video\/embed\/-?\d+/i.test(target)) {
    const movieSrc = res.text.match(/"movieSrc"\s*:\s*"([^"]+)"/)?.[1];
    if (!movieSrc) return { unknown: true };
    const mm = movieSrc.match(/([^/]+\/[^/]+)\/([^/]+\/\d+)/);
    if (!mm) return { unknown: true };
    target = `https://my.mail.ru/${mm[1]}/video/${mm[2]}.html`;
    res = await pw.get(target);
    if (res.gone) return { gone: true };
    c.checkStatus(res);
  }

  const videoId = target.match(/(\d+)\.html$/)?.[1];
  const part = (res.url || target).match(/my\.mail\.ru\/([^<>"]*?)\/video\//i)?.[1];
  if (!videoId || !part) return { unknown: true };

  const ajaxRes = await pw.get(
    `https://my.mail.ru/${part}/ajax?ajax_call=1&func_name=video.get_item&mna=&mnb=&arg_id=${videoId}`,
    { headers: { Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest" } },
  );
  if (ajaxRes.gone) return { gone: true };
  c.checkStatus(ajaxRes);
  const body = ajaxRes.text.replace(/\\/g, "");
  if (/>Access to video denied</i.test(body)) return { denied: true };
  if (/b-video__layer-error/i.test(body)) return { gone: true };

  const signUrl = body.match(/"signVideoUrl"\s*:\s*"([^<>"]*?)"/)?.[1];
  const title = body.match(/"videoTitle"\s*:\s*"([^<>"]*?)"/)?.[1];
  if (!signUrl || !title) return { unknown: true };

  const metaRes = await pw.get(signUrl.startsWith("//") ? "https:" + signUrl : signUrl);
  if (metaRes.gone) return { gone: true };
  c.checkStatus(metaRes);
  let meta;
  try { meta = JSON.parse(metaRes.text); } catch { return { unknown: true }; }
  const videos = Array.isArray(meta?.videos) ? meta.videos : [];
  let dllink = null;
  for (const v of videos) {
    if (v?.url && v?.key) {
      dllink = v.url.startsWith("//") ? "https:" + v.url : v.url;
      break;
    }
  }
  if (!dllink) return { unknown: true };
  const name = pw.unescape(title).trim().replace(/\.mp4$/i, "") + ".mp4";
  return { name, dllink };
}

host({
  id: "mymailru",
  name: "My.mail.ru",
  version: 1,
  domains: ["my.mail.ru", "videoapi.my.mail.ru", "api.video.mail.ru"],
  takes: url => URL_RE.test(url.href),
  async list(url) {
    const info = await fetchVideo(url);
    if (info.gone) return c.listRow(url.href, null, null, true);
    if (info.denied || info.unknown) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name, null, false);
  },
  async direct(url) {
    const info = await fetchVideo(url);
    if (info.gone) throw pw.gone();
    if (info.denied) throw pw.error("My.mail.ru keeps this video private");
    if (info.unknown) throw pw.error("My.mail.ru did not give a download link");
    return { url: info.dllink, name: info.name };
  },
});
