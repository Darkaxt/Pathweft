// Rules for hosts/imagehosts.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts3-common");

function fastpicId(url) {
  const m = (url?.path ?? "").match(/^\/(?:(?:full)?view\/.*?_?([^<>"\/]+)\.html|big\/[^/]+\/[^/]+\/[^/]+\/_?([a-f0-9]{32}\.[A-Za-z]+[^"]*))/i);
  return m ? (m[1] ?? m[2]) : null;
}

function fastpicDllink(res) {
  if (c.isDirect(res)) return res.url;
  const html = res.text ?? "";
  return (
    html.match(/<span class="text-muted d-lg-none">нажмите для увеличения<\/span>\s*<img src="(https:\/\/[^"]+)"/i)?.[1] ??
    html.match(/"(https?:\/\/[a-z0-9]+\.[^/]+\/big\/[^/]+\/[^/]+\/[^/]+\/_?[a-f0-9]{32}\.[A-Za-z]+[^"]*)"/i)?.[1] ??
    null
  );
}

function imagepondId(url) {
  return (url?.path ?? "").match(/^\/(?:i|image|videos?)\/([\w\-.]+)/i)?.[1] ?? null;
}

function imagepondPage(url) {
  const m = (url?.path ?? "").match(/^\/videos\/([\w\-.]+)/i);
  return m ? `https://www.imagepond.net/i/${m[1]}` : url.href;
}

function hotpicId(url) {
  return (url?.path ?? "").match(/^\/i\/([A-Za-z0-9]+)/)?.[1] ?? null;
}

function imgbbId(url) {
  return (url?.path ?? "").match(/^\/(?!album\b)([A-Za-z0-9]+)(?:\/.*)?$/)?.[1] ?? null;
}

function directUploadMatch(url) {
  return (url?.path ?? "").match(/^\/file\/d\/(\d+)\/([A-Za-z0-9\-_]+)\.htm/i);
}

return {
  "fastpic.org": {
    takes: url => fastpicId(url) !== null,
    async list(url) {
      const id = fastpicId(url);
      if (!id) throw pw.gone();
      let res = await pw.get(url.href);
      if (res.gone || res.url.includes("/not_found.gif")) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const cont = !c.isDirect(res) && res.text.match(/href\s*=\s*"([^"]+)"[^>]*>\s*Continue to image\s*</i)?.[1];
      if (cont) {
        res = await pw.get(c.absUrl(cont, res.url));
        if (res.gone || res.url.includes("/not_found.gif")) return c.row(url, null, null, true);
      }
      const dllink = fastpicDllink(res);
      if (!dllink) return c.row(url, null, null, false);
      const name = /\.[a-z0-9]{2,5}$/i.test(id) ? id : `${id}.jpg`;
      return c.row(url, c.cleanName(name), c.isDirect(res) ? c.contentLength(res) : null);
    },
    async direct(url) {
      const id = fastpicId(url);
      if (!id) throw pw.gone();
      let res = await pw.get(url.href);
      if (res.gone || res.url.includes("/not_found.gif")) throw pw.gone();
      c.checkStatus(res, "FastPic");
      const cont = !c.isDirect(res) && res.text.match(/href\s*=\s*"([^"]+)"[^>]*>\s*Continue to image\s*</i)?.[1];
      if (cont) {
        res = await pw.get(c.absUrl(cont, res.url), { headers: { Referer: res.url } });
        if (res.gone || res.url.includes("/not_found.gif")) throw pw.gone();
        c.checkStatus(res, "FastPic");
      }
      const dllink = fastpicDllink(res);
      if (!dllink) throw pw.error("FastPic did not give a download link");
      const name = /\.[a-z0-9]{2,5}$/i.test(id) ? id : `${id}.jpg`;
      return { url: c.absUrl(dllink, res.url), headers: { Referer: res.url }, connections: 1, name: c.cleanName(name) };
    },
  },

  "imagepond.net": {
    takes: url => imagepondId(url) !== null,
    async list(url) {
      if (!imagepondId(url)) throw pw.gone();
      const res = await pw.get(imagepondPage(url));
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/property="og:title"\s+content="([^"]+)"/i)?.[1]);
      const size = pw.size(res.text.match(/\d+×\d+<\/span>\s*<span>([^<]+)<\/span>/i)?.[1]);
      if (!name && !/\/i\/\w+\/download/i.test(res.text)) return c.row(url, null, null, false);
      return c.row(url, name, size);
    },
    async direct(url) {
      if (!imagepondId(url)) throw pw.gone();
      const res = await pw.get(imagepondPage(url));
      c.checkStatus(res, "Imagepond");
      const name = c.cleanName(res.text.match(/property="og:title"\s+content="([^"]+)"/i)?.[1]);
      const dl = res.text.match(/\/i\/\w+\/download/i)?.[0];
      if (!dl) {
        if (/>\s*Private Content\s*<|>\s*This content is private and can only be viewed by its owner\.?\s*</i.test(res.text)) {
          throw pw.error("This content is private and can only be viewed by its owner");
        }
        throw pw.error("Imagepond did not give a download link");
      }
      return { url: c.absUrl(`${dl}/file`, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "hotpic.cc": {
    takes: url => hotpicId(url) !== null,
    async list(url) {
      if (!hotpicId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      const gone = res.gone || /File Not Found\s*<\/h1>/i.test(res.text) || (pw.url(res.url)?.path ?? "").toLowerCase() === "/404/";
      if (gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const dllink =
        res.text.match(/id="download-button"[^>]*data-media="(https?:\/\/[^"]+)"/i)?.[1] ??
        res.text.match(/id="main-image"[^>]*src="(https?:\/\/[^"]+)"/i)?.[1] ??
        res.text.match(/"contentUrl"\s*:\s*"(https?:\/\/[^"]+)"/i)?.[1];
      if (!dllink) return c.row(url, null, null, false);
      const name = c.cleanName(
        res.text.match(/property=(['"])og:title\1\s*content=(['"])([^"']+)\2/i)?.[3] ??
        res.text.match(/<title>([^<]+)<\/title>/i)?.[1]
      );
      return c.row(url, name, null);
    },
    async direct(url) {
      if (!hotpicId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || /File Not Found\s*<\/h1>/i.test(res.text) || (pw.url(res.url)?.path ?? "").toLowerCase() === "/404/") throw pw.gone();
      c.checkStatus(res, "Hotpic");
      const dllink =
        res.text.match(/id="download-button"[^>]*data-media="(https?:\/\/[^"]+)"/i)?.[1] ??
        res.text.match(/id="main-image"[^>]*src="(https?:\/\/[^"]+)"/i)?.[1] ??
        res.text.match(/"contentUrl"\s*:\s*"(https?:\/\/[^"]+)"/i)?.[1];
      if (!dllink) throw pw.error("Hotpic did not give a download link");
      const name = c.cleanName(
        res.text.match(/property=(['"])og:title\1\s*content=(['"])([^"']+)\2/i)?.[3] ??
        res.text.match(/<title>([^<]+)<\/title>/i)?.[1]
      );
      return { url: c.absUrl(dllink, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "imgbb.com": {
    takes: url => imgbbId(url) !== null,
    async list(url) {
      const id = imgbbId(url);
      if (!id) throw pw.gone();
      if (url.host.toLowerCase() === "i.ibb.co") {
        const target = /\.(png|jpe?g|gif)$/i.test(url.href) ? url.href : `https://i.ibb.co/${id}/${id}.png`;
        const res = await pw.get(target, { headersOnly: true });
        if (res.gone) return c.row(url, null, null, true);
        if (res.status >= 400) return c.row(url, null, null, false);
        return c.row(url, c.filenameFromDisposition(res) ?? `${id}.jpg`, c.contentLength(res));
      }
      const res = await pw.get(url.href);
      if (res.gone || />\s*Diese Seite existiert nicht\s*</i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/download="([^"]+)"/i)?.[1]);
      const finfo = res.text.match(/class="btn btn-download default"[^>]*title="\d+ x \d+ - ([A-Za-z]+) (\d+[^"]+)"/i);
      const size = finfo ? pw.size(finfo[2]) : null;
      if (!name && !size && !res.text.includes(id)) return c.row(url, null, null, false);
      return c.row(url, name, size);
    },
    async direct(url) {
      const id = imgbbId(url);
      if (!id) throw pw.gone();
      if (url.host.toLowerCase() === "i.ibb.co") {
        const target = /\.(png|jpe?g|gif)$/i.test(url.href) ? url.href : `https://i.ibb.co/${id}/${id}.png`;
        return { url: target, headers: {}, connections: 1, name: `${id}.jpg` };
      }
      const res = await pw.get(url.href);
      if (res.gone || />\s*Diese Seite existiert nicht\s*</i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "ImgBB");
      const name = c.cleanName(res.text.match(/download="([^"]+)"/i)?.[1]);
      const dllink = res.text.match(/href\s*=\s*"(https?:\/\/[^"]+)"[^>]*download\s*=/i)?.[1];
      if (!dllink) throw pw.error("ImgBB did not give a download link");
      return { url: c.absUrl(dllink, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "directupload.eu": {
    takes: url => directUploadMatch(url) !== null,
    async list(url) {
      const m = directUploadMatch(url);
      if (!m) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || /hochgeladen am {2}\|/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(
        res.text.match(/<img\s+id="ImgFrame"[^>]*alt="([^<>"]*?)"/i)?.[1] ??
        res.text.match(/property="og:description"\s+content="([^"]+)"/i)?.[1]
      );
      const size = pw.size(res.text.match(/Dateigröße:\s*([^<>"]*?)\s*\|/i)?.[1]);
      if (!name && !size) return c.row(url, null, null, false);
      return c.row(url, name ?? m[2].replace(/_/g, "."), size);
    },
    async direct(url) {
      const m = directUploadMatch(url);
      if (!m) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || /hochgeladen am {2}\|/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "DirectUpload");
      const name = c.cleanName(
        res.text.match(/<img\s+id="ImgFrame"[^>]*alt="([^<>"]*?)"/i)?.[1] ??
        res.text.match(/property="og:description"\s+content="([^"]+)"/i)?.[1]
      );
      const size = res.text.match(/Dateigröße:\s*([^<>"]*?)\s*\|/i)?.[1];
      if (!name && !size) throw pw.error("DirectUpload did not answer as expected");
      return { url: res.url.replace(/\/file\//i, "/down/"), headers: { Referer: res.url }, connections: 1, name: name ?? m[2].replace(/_/g, ".") };
    },
  },
};
