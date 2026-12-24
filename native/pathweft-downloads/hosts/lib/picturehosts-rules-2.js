// Rules part 2 for hosts/picturehosts.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts3-common");

function mangafoxMatch(url) {
  return (url?.path ?? "").match(/^\/(manga\/[^/]+\/(?:v[A-Za-z0-9]+\/)?c[\d.]+)\/(\d+)\.html$/i);
}

function mangafoxDecode(s, baseUrl) {
  const m = s.match(/'(.*?[^\\])',(\d+),(\d+),'(.*?)'/);
  if (!m) return null;
  let p = m[1].replace(/\\/g, "");
  const a = Number(m[2]);
  let cnt = Number(m[3]);
  const k = m[4].split("|");
  while (cnt--) {
    if (k[cnt]) p = p.replace(new RegExp(`\\b${cnt.toString(a)}\\b`, "g"), k[cnt]);
  }
  const part1 = p.match(/var pix="((?:https?:)?\/\/[^"]+)"/i)?.[1];
  const part2 = p.match(/var pvalue=\["([^"]+)"/i)?.[1];
  return part1 && part2 ? c.absUrl(part1 + part2, baseUrl) : null;
}

function mangatownId(url) {
  return (url?.path ?? "").match(/^\/manga\/([^/]+\/c\d+\/\d+)\.html$/i)?.[1] ?? null;
}

function novelcoolMatch(url) {
  return (url?.path ?? "").match(/^\/chapter\/[A-Za-z0-9-]+\/(\d+)-(\d+)\.html$/i);
}

function photobucketTakes(url) {
  return /^(?:i\d+|hosting)\.photobucket\.com$/i.test(url?.host ?? "") && /^\/albums\/\w+\/\w+\/[^/]+\.(?:jpg|png|gif|webp)$/i.test(url?.path ?? "");
}

function picstateId(url) {
  return (url?.path ?? "").match(/^\/view\/full\/([A-Za-z0-9\-_]+)$/i)?.[1] ?? null;
}

function pimpId(url) {
  const p = url?.path ?? "";
  return (
    p.match(/^\/image\/(\d+)$/i)?.[1] ??
    p.match(/^\/image\/show\/id\/(\d+)$/i)?.[1] ??
    p.match(/^\/index\.php\/image\/(\d+)-[a-z]+\.html$/i)?.[1] ??
    null
  );
}

return {
  "fanfox.net": {
    takes: url => mangafoxMatch(url) !== null,
    async list(url) {
      const m = mangafoxMatch(url);
      if (!m) throw pw.gone();
      pw.setCookie(url.href, "isAdult", "1");
      const res = await pw.get(url.href);
      if (res.gone || /cannot be found|not available yet/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const cid = res.text.match(/var chapter_?id\s*=\s*(\d+);/i)?.[1];
      if (!cid) return c.row(url, null, null, false);
      return c.row(url, `${m[1].replace(/\//g, "_")}_${m[2]}.jpg`, null);
    },
    async direct(url) {
      const m = mangafoxMatch(url);
      if (!m) throw pw.gone();
      pw.setCookie(url.href, "isAdult", "1");
      const res = await pw.get(url.href);
      if (res.gone || /cannot be found|not available yet/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "Mangafox");
      const cid = res.text.match(/var chapter_?id\s*=\s*(\d+);/i)?.[1];
      if (!cid) throw pw.error("Mangafox did not give a download link");
      const fun = await pw.get(`${url.origin}/${m[1]}/chapterfun.ashx?cid=${cid}&page=${m[2]}&key=`, {
        headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
      });
      c.checkStatus(fun, "Mangafox");
      const dllink = mangafoxDecode(fun.text, res.url);
      if (!dllink) throw pw.error("Mangafox did not give a download link");
      return { url: dllink, headers: { Referer: res.url }, connections: 1, name: `${m[1].replace(/\//g, "_")}_${m[2]}.jpg` };
    },
  },

  "mangatown.com": {
    takes: url => mangatownId(url) !== null,
    async list(url) {
      const id = mangatownId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const dl =
        res.text.match(/src="([^"]+)"[^>]*id="image"/i)?.[1] ??
        res.text.match(/([^/"']+\.[^/]+\/store\/manga\/[^<>"']+)/i)?.[1];
      if (!dl) return c.row(url, null, null, false);
      return c.row(url, `${id.replace(/\//g, "_")}.jpg`, null);
    },
    async direct(url) {
      const id = mangatownId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "MangaTown");
      const dl =
        res.text.match(/src="([^"]+)"[^>]*id="image"/i)?.[1] ??
        res.text.match(/([^/"']+\.[^/]+\/store\/manga\/[^<>"']+)/i)?.[1];
      if (!dl) throw pw.error("MangaTown did not give a download link");
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name: `${id.replace(/\//g, "_")}.jpg` };
    },
  },

  "novelcool.com": {
    takes: url => novelcoolMatch(url) !== null,
    async list(url) {
      const m = novelcoolMatch(url);
      if (!m) throw pw.gone();
      const res = await pw.get(url.href, { headers: { "Accept-Language": "en" } });
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const dl = res.text.match(/id="manga_picid_1"[^>]*src="(https?:\/\/[^"]+)"/i)?.[1];
      if (!dl) return c.row(url, null, null, false);
      const series = c.cleanName(res.text.match(/class="ifont-arrow-left ifont-white ifont-small"><\/span>([^<]+)<\/a>/i)?.[1]);
      const name = series ? `${series} - ${m[1]} - ${m[2]}.webp` : `${m[1]} - ${m[2]}.webp`;
      return c.row(url, name, null);
    },
    async direct(url) {
      const m = novelcoolMatch(url);
      if (!m) throw pw.gone();
      const res = await pw.get(url.href, { headers: { "Accept-Language": "en" } });
      c.checkStatus(res, "NovelCool");
      const dl = res.text.match(/id="manga_picid_1"[^>]*src="(https?:\/\/[^"]+)"/i)?.[1];
      if (!dl) throw pw.error("NovelCool did not give a download link");
      const series = c.cleanName(res.text.match(/class="ifont-arrow-left ifont-white ifont-small"><\/span>([^<]+)<\/a>/i)?.[1]);
      const name = series ? `${series} - ${m[1]} - ${m[2]}.webp` : `${m[1]} - ${m[2]}.webp`;
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "photobucket.com": {
    takes: photobucketTakes,
    async list(url) {
      if (!photobucketTakes(url)) throw pw.gone();
      const res = await pw.get(url.href, { headersOnly: true, headers: { Referer: url.href } });
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400 || !c.isDirect(res)) return c.row(url, null, null, false);
      return c.row(url, url.parts.at(-1) ?? null, c.contentLength(res));
    },
    async direct(url) {
      if (!photobucketTakes(url)) throw pw.gone();
      const res = await pw.get(url.href, { headersOnly: true, headers: { Referer: url.href } });
      if (res.status === 403) throw pw.retry(300, "Server error 403: Image is currently unavailable");
      c.checkStatus(res, "Photobucket");
      if (!c.isDirect(res)) throw pw.error("Photobucket did not give a download link");
      return { url: url.href, headers: { Referer: url.href }, connections: 1, name: url.parts.at(-1) ?? null };
    },
  },

  "picstate.com": {
    takes: url => picstateId(url) !== null,
    async list(url) {
      const id = picstateId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400 || !res.url.includes("/view") || !/image_container/i.test(res.text)) return c.row(url, null, null, false);
      const info = res.text.match(/<img src="(https?:[^"]+)"\s+alt="([^"]+)"\s*\/>/i);
      const dl = res.text.match(/"(https?:\/\/[^/]+\/files\/[A-Za-z0-9\-_]+\/[^"]+)"/i)?.[1] ?? info?.[1];
      if (!dl) return c.row(url, null, null, false);
      const name = c.cleanName(info?.[2]) ?? id;
      return c.row(url, /\.[a-z0-9]{2,5}$/i.test(name) ? name : `${name}.jpg`, null);
    },
    async direct(url) {
      const id = picstateId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "Picstate");
      if (!res.url.includes("/view") || !/image_container/i.test(res.text)) throw pw.error("Picstate did not answer as expected");
      const info = res.text.match(/<img src="(https?:[^"]+)"\s+alt="([^"]+)"\s*\/>/i);
      const dl = res.text.match(/"(https?:\/\/[^/]+\/files\/[A-Za-z0-9\-_]+\/[^"]+)"/i)?.[1] ?? info?.[1];
      if (!dl) throw pw.error("Picstate did not give a download link");
      const name = c.cleanName(info?.[2]) ?? id;
      return { url: pw.unescape(dl), headers: { Referer: res.url }, connections: 1, name: /\.[a-z0-9]{2,5}$/i.test(name) ? name : `${name}.jpg` };
    },
  },

  "pimpandhost.com": {
    takes: url => pimpId(url) !== null,
    async list(url) {
      const id = pimpId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />\s*Image not found/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const dl =
        res.text.match(/data-src="([^"]+)"/i)?.[1] ??
        res.text.match(/<img[^>]*class="normal"[^>]*src="((?:https?:)?\/\/[^<>"]+)"/i)?.[1];
      if (!dl) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/data-filename="([^"]+)"/i)?.[1]) ?? `${id}.jpg`;
      const size = pw.size(res.text.match(/&gt;Size:\s*([^&]+)&/i)?.[1]);
      return c.row(url, name, size);
    },
    async direct(url) {
      const id = pimpId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />\s*Image not found/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "PimpAndHost");
      if (/<h4>\s*Album\s*'.*?'\s*is protected with password\s*<\/h4>/i.test(res.text)) {
        throw pw.error("Password protected items are not supported");
      }
      const dl =
        res.text.match(/data-src="([^"]+)"/i)?.[1] ??
        res.text.match(/<img[^>]*class="normal"[^>]*src="((?:https?:)?\/\/[^<>"]+)"/i)?.[1];
      if (!dl) throw pw.error("PimpAndHost did not give a download link");
      const name = c.cleanName(res.text.match(/data-filename="([^"]+)"/i)?.[1]) ?? `${id}.jpg`;
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },
};
