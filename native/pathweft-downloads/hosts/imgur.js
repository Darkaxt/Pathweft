// Imgur. After JDownloader's hoster/ImgurComHoster.java (https://jdownloader.org).
const c = use("filehosts3-common");

const RE_PATH = /^\/(?:download\/)?(?!(?:about|login|privacy|emerald|account|gallery|upload)\/?$)([A-Za-z0-9]{7}|[A-Za-z0-9]{5})\/?$/;

function takesUrl(url) {
  return /^(?:www\.)?imgur\.com$/i.test(url?.host ?? "") && RE_PATH.test(url?.path ?? "");
}

async function fetchImgur(url) {
  const m = RE_PATH.exec(url?.path ?? "");
  if (!m) throw pw.gone();
  const fid = m[1];
  const res = await pw.get("https://imgur.com/" + fid);
  if (res.status === 502) throw pw.retry(60, "Imgur is temporarily overloaded");
  if (res.gone) throw pw.gone();
  c.checkStatus(res, "Imgur");
  const html = res.text || "";

  let dlUrl = null, title = null, size = null;
  const jm = /window\.postDataJSON="((?:\\.|[^"\\])*)"<\/script>/.exec(html);
  if (jm) {
    try {
      const data = JSON.parse(JSON.parse('"' + jm[1] + '"'));
      if (Array.isArray(data?.media) && data.media.length === 1) {
        const mi = data.media[0];
        if (mi.url) dlUrl = mi.url;
        if (mi.metadata?.title) title = c.cleanName(mi.metadata.title);
        if (typeof mi.size === "number") size = mi.size;
      }
    } catch {}
  }

  if (!dlUrl) {
    if (new RegExp("i\\.imgur\\.com/" + fid + "\\.gifv", "i").test(html)) {
      dlUrl = `https://i.imgur.com/${fid}.mp4`;
    } else {
      const ogI = /<meta[^>]+property=["']og:image["'][^>]+content=["'](https:\/\/[^"']+)["']/i.exec(html);
      const image = ogI?.[1].split("?")[0];
      if (image && (image.includes(fid) || /\/removed\.png/i.test(image))) dlUrl = image;
    }
  }
  if (!dlUrl || /\/removed\.png/i.test(dlUrl)) {
    if (dlUrl) throw pw.gone();
    throw pw.error("Imgur did not give a download link");
  }

  if (!title) {
    const tm = /link rel="alternate" type="application\/json\+oembed"[^>]*title="([^"]*?)(?: - Imgur)?"/i.exec(html);
    if (tm && tm[1] && !/Imgur: The magic of the Internet|^imgur\.com$/i.test(tm[1])) {
      title = c.cleanName(tm[1].replace(/ - [A-Za-z0-9]+ on Imgur$/, ""));
    }
  }

  const extMatch = /\.([a-z0-9]{2,5})(?:[?#]|$)/i.exec(dlUrl);
  const extStr = extMatch ? ("." + extMatch[1].toLowerCase()) : ".jpg";
  let name = title ? `${title}_${fid}` : fid;
  if (!/\.[a-z0-9]{2,5}$/i.test(name)) name += extStr;
  return { name, size, url: dlUrl };
}

host({
  id: "imgur",
  name: "Imgur",
  version: 1,
  domains: ["imgur.com"],
  takes: takesUrl,
  async list(url) {
    if (!takesUrl(url)) throw pw.gone();
    try {
      const info = await fetchImgur(url);
      return c.row(url, info.name, info.size);
    } catch (e) {
      if (!e.refusal) throw e;
      return c.row(url, null, null, e.refusal.kind === "gone");
    }
  },
  async direct(url) {
    if (!takesUrl(url)) throw pw.gone();
    const info = await fetchImgur(url);
    return { url: info.url, headers: { Referer: "https://imgur.com/" }, connections: 1, name: info.name };
  },
});
