// Rules part 2 for hosts/filehosts3.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts3-common");

function loadmeId(url) {
  return (url?.path ?? "").match(/^\/file\/([a-f0-9]{20})\/?$/i)?.[1] ?? null;
}

function bigshareId(url) {
  return (url?.path ?? "").match(/^\/watch\/(\d+)/i)?.[1] ?? null;
}

function f2hId(url) {
  return (url?.path ?? "").match(/^\/((?:he\/)?[a-z0-9]+|\d+)$/i)?.[1] ?? null;
}

function bestfileId(url) {
  return (url?.path ?? "").match(/^\/(?:[a-z]{2}\/)?([A-Za-z0-9]+)\/file$/i)?.[1] ?? null;
}

function filehippoId(url) {
  return (url?.path ?? "").match(/^(?:\/[a-z]{2})?\/download_([\w-]+)/i)?.[1] ?? null;
}

function fileskachatId(url) {
  return (url?.path ?? "").match(/^\/file\/(\d+_[A-Fa-f0-9]{32})\.html$/i)?.[1] ?? null;
}

function makeBestfileRule(siteName) {
  return {
    takes: url => bestfileId(url) !== null,
    async list(url) {
      if (!bestfileId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/class="filebox-title mb-1">([^<]+)</i)?.[1]);
      const size = pw.size(res.text.match(/File size(?:\s*:)?\s*<\/strong>([^<]+)</i)?.[1]);
      if (!name && !size) return c.row(url, null, null, false);
      return c.row(url, name, size);
    },
    async direct(url) {
      const id = bestfileId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, siteName);
      const name = c.cleanName(res.text.match(/class="filebox-title mb-1">([^<]+)</i)?.[1]);
      const csrf = res.text.match(/name="csrf-token"\s+content="([^"]+)"/i)?.[1];
      if (!csrf) throw pw.error(`${siteName} did not give a download link`);
      const post = await pw.post(`${url.origin}/${id}/download/create`, [], {
        headers: { Origin: url.origin, "X-Csrf-Token": csrf, "X-Requested-With": "XMLHttpRequest", Referer: res.url },
      });
      const j = c.jsonParse(post.text, siteName);
      if (!j?.download_link) throw pw.error(`${siteName} did not give a download link`);
      return { url: String(j.download_link), headers: { Referer: res.url }, connections: 1, name };
    },
  };
}

return {
  "loadme.cc": {
    takes: url => loadmeId(url) !== null,
    async list(url) {
      if (!loadmeId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/File name:?\s*<\/strong>([^<]+)<\/p>/i)?.[1]);
      const size = pw.size(res.text.match(/Size:?\s*<\/strong>([^<]+)<\/p>/i)?.[1]);
      if (!name && !size) return c.row(url, null, null, false);
      return c.row(url, name, size);
    },
    async direct(url) {
      if (!loadmeId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "Loadme");
      const name = c.cleanName(res.text.match(/File name:?\s*<\/strong>([^<]+)<\/p>/i)?.[1]);
      const dl = res.text.match(/(\/download\/[a-f0-9]{20})/i)?.[1];
      if (!dl) {
        const price =
          res.text.match(/File price:\s*<b>(\d+) USD<\/b>/i)?.[1] ??
          res.text.match(/Get access to this file for only\s*<b>(\d+) USD/i)?.[1] ??
          res.text.match(/Price:\s*<\/strong>\s*(\d+) USD/i)?.[1];
        if (price) throw pw.error(`Buy this file for ${price} USD`);
        if (/>\s*This file is available only for/i.test(res.text)) throw pw.error("This file requires an account");
        if (/>[^<]*This file is a part of a bundle/i.test(res.text)) throw pw.error("Extra required to download this file");
        throw pw.error("Loadme did not give a download link");
      }
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "bigshare.io": {
    takes: url => bigshareId(url) !== null,
    async list(url) {
      const id = bigshareId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(
        res.text.match(/<title>([^<]+\.mp4) watch on [^<]*<\/title>/i)?.[1] ??
        res.text.match(/"https?:\/\/[^/"]+\/thumbnails\/([^"]+\.mp4)\.jpg/i)?.[1]
      );
      if (!name && !/url:\s*'https?:\/\/[^"']+\.mp4'/i.test(res.text)) return c.row(url, null, null, false);
      return c.row(url, name ?? `${id}.mp4`, null);
    },
    async direct(url) {
      const id = bigshareId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "Bigshare");
      const name = c.cleanName(
        res.text.match(/<title>([^<]+\.mp4) watch on [^<]*<\/title>/i)?.[1] ??
        res.text.match(/"https?:\/\/[^/"]+\/thumbnails\/([^"]+\.mp4)\.jpg/i)?.[1]
      ) ?? `${id}.mp4`;
      const dl = res.text.match(/url:\s*'(https?:\/\/[^"']+\.mp4)'/i)?.[1];
      if (!dl) throw pw.error("Bigshare did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "f2h.io": {
    takes: url => f2hId(url) !== null,
    async list(url) {
      const id = f2hId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://f2h.io/${id}`);
      if (res.gone || /HTTP-EQUIV="Refresh"/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400 || !/class="fa fa-download"/i.test(res.text)) return c.row(url, null, null, false);
      const info = res.text.match(/<div itemprop="name">\s*([^<>"]*?)\s*<\/div>\s*<font dir="ltr"><br>\s*\(([^<>"]*?)\)\s*<\/font>/i);
      const name = c.cleanName(info?.[1] ?? res.text.match(/itemprop="name">([^<>"]+)</i)?.[1]);
      const sizeStr =
        info?.[2] ??
        res.text.match(/itemprop="contentSize"\s+content="([^<>"]+)"/i)?.[1] ??
        res.text.match(/<\/strong><\/h4>\s*<span>\( ([^<>"']+) \)<\/span>/i)?.[1];
      return c.row(url, name, sizeStr ? pw.size(sizeStr) : null);
    },
    async direct(url) {
      const id = f2hId(url);
      if (!id) throw pw.gone();
      let res = await pw.get(`https://f2h.io/${id}`);
      if (res.gone || /HTTP-EQUIV="Refresh"/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "F2H");
      if (!/class="fa fa-download"/i.test(res.text)) throw pw.error("F2H did not answer as expected");
      const info = res.text.match(/<div itemprop="name">\s*([^<>"]*?)\s*<\/div>\s*<font dir="ltr"><br>\s*\(([^<>"]*?)\)\s*<\/font>/i);
      const name = c.cleanName(info?.[1] ?? res.text.match(/itemprop="name">([^<>"]+)</i)?.[1]);
      const forms = pw.forms(res.text);
      const form = forms.find(f => f.action && /\/thanks\//i.test(f.action)) ?? forms[0];
      if (form) {
        const action = form.action ? c.absUrl(form.action, res.url) : res.url;
        res = await pw.post(action, form.fields, { headers: { Referer: res.url } });
      }
      const dl = res.text.match(/(['"])((?:(?:https?:)?\/\/[^/]+)?\/files\/[a-z0-9]+\|[^<>"']+)\1/i)?.[2];
      if (!dl) throw pw.error("F2H did not give a download link");
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "bestfile.io": makeBestfileRule("Bestfile"),
  "zippyshare.day": makeBestfileRule("Zippyshare.day"),

  "filehippo.com": {
    takes: url => filehippoId(url) !== null,
    async list(url) {
      if (!filehippoId(url)) throw pw.gone();
      pw.setCookie(url.href, "FH_PreferredCulture", "en-US");
      const res = await pw.get(url.href);
      const gone = res.gone || /<h1>404 Error<\/h1>|<b>Sorry the page you requested could not be found|Sorry an error occurred processing your request/i.test(res.text) || /^https?:\/\/[^/]+\/?$/i.test(res.url);
      if (gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      let name = c.cleanName(res.text.match(/Filename\s*<\/dt>\s*<dd[^>]*>([^<]+)<\/dd>/i)?.[1]);
      const ver = c.cleanName(res.text.match(/data-qa="program-version"[^>]*>([^<>"]+)<\/p>/i)?.[1]);
      if (name && ver) name += " " + ver;
      const sizeStr =
        res.text.match(/\(([0-9,]+ bytes)\)/i)?.[1]?.replace(/,/g, "") ??
        res.text.match(/Download This Version\s+<span class="normal">\(([^<>]*?)\)</i)?.[1];
      if (!name && !sizeStr && !/data-meta="download-(?:free|latest)-version"|data-dw-token=/i.test(res.text)) return c.row(url, null, null, false);
      return c.row(url, name, sizeStr ? pw.size(sizeStr) : null);
    },
    async direct(url) {
      if (!filehippoId(url)) throw pw.gone();
      pw.setCookie(url.href, "FH_PreferredCulture", "en-US");
      let res = await pw.get(url.href);
      if (res.gone || /<h1>404 Error<\/h1>|<b>Sorry the page you requested could not be found|Sorry an error occurred processing your request/i.test(res.text) || /^https?:\/\/[^/]+\/?$/i.test(res.url)) throw pw.gone();
      c.checkStatus(res, "FileHippo");
      let name = c.cleanName(res.text.match(/Filename\s*<\/dt>\s*<dd[^>]*>([^<]+)<\/dd>/i)?.[1]);
      const ver = c.cleanName(res.text.match(/data-qa="program-version"[^>]*>([^<>"]+)<\/p>/i)?.[1]);
      if (name && ver) name += " " + ver;
      const stepDl = res.text.match(/href="([^"]+\/download\/?)"[^>]*data-meta="download-(?:free|latest)-version"/i)?.[1];
      if (stepDl) res = await pw.get(c.absUrl(stepDl, res.url), { headers: { Referer: res.url } });
      const cont = res.text.match(/(\/download_[\w-]+\/post_download\/\?dt=internalDownload)/i)?.[1];
      if (cont) res = await pw.get(c.absUrl(cont, res.url), { headers: { Referer: res.url } });
      const token = res.text.match(/data-dw-type="internalDownload"\s+data-dw-token="([^"]+)"/i)?.[1];
      if (!token) {
        const dltype = res.text.match(/data-dw-type="([^"]+)"/i)?.[1];
        if (dltype && /^affiliateDownload$/i.test(dltype)) throw pw.error("Download points to external site");
        if (dltype && /^buyDownload$/i.test(dltype)) throw pw.error("This is a paid item");
        throw pw.error("FileHippo did not give a download link");
      }
      return { url: c.absUrl(`/download-launch/?token=${token}`, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "fileskachat.com": {
    takes: url => fileskachatId(url) !== null,
    async list(url) {
      if (!fileskachatId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/Файл:<\/td><td[^>]*>([^<>"]+)</i)?.[1]);
      let sizeStr = res.text.match(/Размер:\s*([^<>"]+)\./i)?.[1];
      if (sizeStr) sizeStr = sizeStr.replace(/Гбайта/gi, "GB").replace(/МБайт/gi, "MB").replace(/Кбайта/gi, "KB");
      if (!name && !sizeStr) return c.row(url, null, null, false);
      return c.row(url, name, sizeStr ? pw.size(sizeStr) : null);
    },
    async direct(url) {
      const id = fileskachatId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "Fileskachat");
      const name = c.cleanName(res.text.match(/Файл:<\/td><td[^>]*>([^<>"]+)</i)?.[1]);
      if (!name && !/Размер:/i.test(res.text)) throw pw.error("Fileskachat did not answer as expected");
      return { url: `${url.origin}/getfile/${id}`, headers: { Referer: res.url }, connections: 1, name };
    },
  },
};
