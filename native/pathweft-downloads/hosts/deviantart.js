// DeviantArt. After JDownloader's hoster/DeviantArtCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

const RE_PATH = /^\/(?:[\w-]+\/)?(?:art\/[\w-]+-(\d+)|stash\/([a-z0-9]+))/i;

function getFid(url) {
  const m = RE_PATH.exec(url?.path ?? "");
  return m ? (m[1] || m[2] || null) : null;
}

function takesUrl(url) {
  return /^(?:www\.)?deviantart\.com$/i.test(url?.host ?? "") && RE_PATH.test(url?.path ?? "");
}

function findInitialState(html) {
  const marker = 'window.__INITIAL_STATE__ = JSON.parse("';
  const start = html.indexOf(marker);
  if (start === -1) return null;
  let i = start + marker.length;
  while (i < html.length) {
    const ch = html.charAt(i);
    if (ch === "\\") { i += 2; continue; }
    if (ch === '"') {
      const raw = html.slice(start + marker.length, i);
      try { return JSON.parse(JSON.parse('"' + raw + '"')); } catch { return null; }
    }
    i++;
  }
  return null;
}

function bestMediaUrl(art) {
  const m = art?.media;
  if (!m) return null;
  const base = m.baseUri || "";
  const tok = m.token?.[0] || "";
  if (Array.isArray(m.types)) {
    for (const t of m.types) {
      if (t?.t === "fullview" && t.c && base) {
        return base + t.c.replace("<prettyName>", m.prettyName || "") + (tok ? "?token=" + tok : "");
      }
      if (t?.t === "video" && t.b) return t.b;
    }
  }
  return base ? base + (tok ? "?token=" + tok : "") : null;
}

async function fetchDeviation(url) {
  const fid = getFid(url);
  if (!fid) throw pw.gone();
  const res = await pw.get(url.href);
  if (res.gone) throw pw.gone();
  c.checkStatus(res, "DeviantArt");
  const html = res.text || "";
  if (/\/error-title-oops\.png\)/.test(html)) throw pw.gone();

  if (/\/stash\/[a-z0-9]+/i.test(url.path)) {
    const tm = /<title>([^<]+)<\/title>/i.exec(html);
    const title = tm ? c.cleanName(tm[1].replace(/\s+on DeviantArt$/i, "")) : ("stash_" + fid);
    const dm = /"(https?:\/\/[^/]+\/download[^"]+)"/.exec(html);
    if (!dm) throw pw.error("DeviantArt stash requires an account");
    return { name: title, size: null, url: dm[1].replace(/&amp;/g, "&") };
  }

  const state = findInitialState(html);
  let title = null, username = null, dlUrl = null, size = null;
  const entities = state?.["@@entities"];
  if (entities) {
    const devs = entities.deviation || {};
    let art = devs[fid], altKey = null;
    if (!art) {
      altKey = Object.keys(devs).find((k) => new RegExp("^\\d+-" + fid + "$").test(k)) || null;
      if (altKey) art = devs[altKey];
    }
    if (art) {
      if (String(art.tierAccess || "").toLowerCase() === "locked") {
        throw pw.error("DeviantArt requires an account for this paid deviation");
      }
      if (Array.isArray(art.blockReasons) && art.blockReasons.some((r) => /mature_loggedout|mature_filter/i.test(r))) {
        throw pw.error("DeviantArt requires an account for mature content");
      }
      if (art.title) title = c.cleanName(art.title);
      if (entities.user && art.author != null) username = entities.user[String(art.author)]?.username || null;
      const extMap = entities.deviationExtended || {};
      const ext = extMap[fid] || (altKey ? extMap[altKey] : null);
      if (ext?.download?.url) {
        dlUrl = ext.download.url;
        if (typeof ext.download.filesize === "number") size = ext.download.filesize;
      } else if (typeof ext?.originalFile?.filesize === "number") {
        size = ext.originalFile.filesize;
      }
      if (!dlUrl) dlUrl = bestMediaUrl(art);
    }
  }

  if (!title) {
    const ogT = /<meta[^>]+property=["']og:title["'][^>]+content=["']([^"']+)["']/i.exec(html);
    if (ogT) title = c.cleanName(ogT[1]);
  }
  if (!dlUrl) {
    const ogI = /<meta[^>]+property=["']og:image["'][^>]+content=["']([^"']+)["']/i.exec(html);
    if (ogI) dlUrl = ogI[1].replace(/&amp;/g, "&");
  }
  if (!dlUrl || /\/blur_\d+/i.test(dlUrl)) {
    throw pw.error("DeviantArt did not give a download link");
  }

  const extMatch = /\.([a-z0-9]{2,5})(?:[?#]|$)/i.exec(dlUrl);
  const extStr = extMatch ? ("." + extMatch[1].toLowerCase()) : ".jpg";
  let name = title ? (username ? `${title} by ${username}_${fid}` : `${title}_${fid}`) : `deviantart_${fid}`;
  if (!/\.[a-z0-9]{2,5}$/i.test(name)) name += extStr;
  return { name, size, url: dlUrl };
}

host({
  id: "deviantart",
  name: "DeviantArt",
  version: 1,
  domains: ["deviantart.com"],
  takes: takesUrl,
  async list(url) {
    if (!takesUrl(url)) throw pw.gone();
    try {
      const info = await fetchDeviation(url);
      return c.row(url, info.name, info.size);
    } catch (e) {
      if (!e.refusal) throw e;
      return c.row(url, null, null, e.refusal.kind === "gone");
    }
  },
  async direct(url) {
    if (!takesUrl(url)) throw pw.gone();
    const info = await fetchDeviation(url);
    return { url: info.url, headers: { Referer: url.href, "Accept-Encoding": "identity" }, connections: 1, name: info.name };
  },
});
