// Rules part 3 for hosts/picturehosts.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts3-common");

function tookapicId(url) {
  return (url?.path ?? "").match(/^\/photos\/(\d+)$/i)?.[1] ?? null;
}

function xkcdId(url) {
  return (url?.path ?? "").match(/^\/(\d+)\/$/i)?.[1] ?? null;
}

function twobayId(url) {
  return (url?.path ?? "").match(/^\/(db\/\d+\/files\/[^/]+|[a-f0-9]{4,}|v\/[A-Za-z0-9]+)$/i)?.[1] ?? null;
}

function makeTwobayRule(siteName) {
  return {
    takes: url => twobayId(url) !== null,
    async list(url) {
      const id = twobayId(url);
      if (!id) throw pw.gone();
      let res = await pw.get(url.href);
      if (res.gone || />\s*File not available/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      if (/^\/v\/[A-Za-z0-9]+$/i.test(url.path)) {
        const real = res.text.match(/window\.document\.location="(https?:\/\/[^/]+\/[a-f0-9]+)"/i)?.[1];
        if (real) res = await pw.get(real);
      }
      const title = res.text.match(/<title>([^<>"]+)<\/title>/i)?.[1];
      const cleanTitle = title?.match(/(.*?) - [^:]{1,5}: .*/)?.[1];
      const name = c.cleanName(cleanTitle ?? res.text.match(/download\s*=\s*"([^<>"]+)"/i)?.[1]);
      const size = pw.size(res.text.match(/\[\s*(\d+(?:\.\d{2})? (?:MB|KB|GB))\s*\]/i)?.[1]);
      if (!name && !size && !/\/intersheel\.php\?id=/i.test(res.text)) return c.row(url, null, null, false);
      return c.row(url, name ?? id, size);
    },
    async direct(url) {
      const id = twobayId(url);
      if (!id) throw pw.gone();
      let res = await pw.get(url.href);
      if (res.gone || />\s*File not available/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, siteName);
      if (/^\/v\/[A-Za-z0-9]+$/i.test(url.path)) {
        const real = res.text.match(/window\.document\.location="(https?:\/\/[^/]+\/[a-f0-9]+)"/i)?.[1];
        if (real) res = await pw.get(real);
      }
      const title = res.text.match(/<title>([^<>"]+)<\/title>/i)?.[1];
      const cleanTitle = title?.match(/(.*?) - [^:]{1,5}: .*/)?.[1];
      const name = c.cleanName(cleanTitle ?? res.text.match(/download\s*=\s*"([^<>"]+)"/i)?.[1]) ?? id;
      const step = res.text.match(/(\/intersheel\.php\?id=[A-Za-z0-9]+)/i)?.[1];
      if (!step) throw pw.retry(120, "Free download is impossible at the moment");
      const res2 = await pw.get(c.absUrl(step, res.url), { headers: { Referer: res.url } });
      c.checkStatus(res2, siteName);
      const raw =
        res2.text.match(/name='urlfile' type='hidden' value="([^"]+)"/i)?.[1] ??
        res2.text.match(/(?:"|')([^/"']+\/db\/[^<>"']+)/i)?.[1];
      if (!raw) throw pw.error(`${siteName} did not give a download link`);
      const dllink = /^https?:\/\//i.test(raw) ? raw : `http://${raw}`;
      return { url: dllink, headers: { Referer: res2.url }, connections: 1, name };
    },
  };
}

return {
  "tookapic.com": {
    takes: url => tookapicId(url) !== null,
    async list(url) {
      const id = tookapicId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const dl = res.text.match(/zoom-in"\s+data-src="https?:[^<>|]*?\|(https?:[^<>"]*?)"/i)?.[1];
      if (!dl) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/<title>([^<"]+?)(?: - Tookapic)?<\/title>/i)?.[1]) ?? id;
      return c.row(url, `${name}.jpg`, null);
    },
    async direct(url) {
      const id = tookapicId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "Tookapic");
      const dl = res.text.match(/zoom-in"\s+data-src="https?:[^<>|]*?\|(https?:[^<>"]*?)"/i)?.[1];
      if (!dl) throw pw.error("Tookapic did not give a download link");
      const name = c.cleanName(res.text.match(/<title>([^<"]+?)(?: - Tookapic)?<\/title>/i)?.[1]) ?? id;
      return { url: pw.unescape(dl), headers: { Referer: res.url }, connections: 1, name: `${name}.jpg` };
    },
  },

  "xkcd.com": {
    takes: url => xkcdId(url) !== null,
    async list(url) {
      const id = xkcdId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const dl = res.text.match(/or hotlinking\/embedding.*?(https?:[^<>"']+)/i)?.[1];
      if (!dl || /\/comics\/$/i.test(dl)) return c.row(url, null, null, false);
      let name = c.cleanName(
        res.text.match(/id="ctitle">([^<>"]+)<\//i)?.[1] ??
        res.text.match(/<title>xkcd:\s*([^<>"]+)<\/title>/i)?.[1]
      ) ?? id;
      name = name.replace(/\.+$/, "");
      const ext = dl.match(/(\.[a-z0-9]{2,4})$/i)?.[1] ?? ".png";
      return c.row(url, `${name}${ext}`, null);
    },
    async direct(url) {
      const id = xkcdId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "xkcd");
      const dl = res.text.match(/or hotlinking\/embedding.*?(https?:[^<>"']+)/i)?.[1];
      if (!dl) throw pw.error("xkcd did not give a download link");
      if (/\/comics\/$/i.test(dl)) throw pw.error("Javascript entries are not supported");
      let name = c.cleanName(
        res.text.match(/id="ctitle">([^<>"]+)<\//i)?.[1] ??
        res.text.match(/<title>xkcd:\s*([^<>"]+)<\/title>/i)?.[1]
      ) ?? id;
      name = name.replace(/\.+$/, "");
      const ext = dl.match(/(\.[a-z0-9]{2,4})$/i)?.[1] ?? ".png";
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: `${name}${ext}` };
    },
  },

  "2bay.org": makeTwobayRule("2bay"),
  "byt.su": makeTwobayRule("byt.su"),
  "fil.su": makeTwobayRule("fil.su"),
};
