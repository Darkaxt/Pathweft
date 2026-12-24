// Rules part 1 for hosts/filehosts3.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts3-common");

function cloudfamId(url) {
  if (url.path === "/preload.php" && /^[a-z0-9]{8,}$/i.test(url.query?.slug ?? "")) return url.query.slug;
  return (url?.path ?? "").match(/^\/([a-z0-9]{8,})$/i)?.[1] ?? null;
}

function cloudfamScan(html) {
  const name = c.cleanName(html.match(/title="([^"]+)"/i)?.[1]);
  const sizeStr =
    html.match(/File size\s*<\/p>\s*<p[^>]*>([^<]+)<\/p>/i)?.[1] ??
    html.match(/data-lucide="hard-drive"[^>]*><\/i>([^<]+)<\/span>/i)?.[1] ??
    html.match(/<span class="[^"]*text-ink[^"]*">\s*(\d[\d.,]*\s*(?:[KMGT]i?)?B)\s*<\/span>/i)?.[1];
  return { name, size: sizeStr ? pw.size(sizeStr.trim()) : null };
}

function bbuploadId(url) {
  if (!/^download\./i.test(url.host ?? "")) return null;
  if (url.path !== "/download") return null;
  const v = url.query?.v ?? "";
  return /^[A-Z0-9]{8}$/.test(v) ? v : null;
}

function afhId(url) {
  if (url.path !== "/" && url.path !== "") return null;
  return /^\d+$/.test(url.query?.fid ?? "") ? url.query.fid : null;
}

function gamemapsId(url) {
  return (url?.path ?? "").match(/^\/(?:details\/|mirrors\/|mirrors\/mirror\/(?:\d+\/)?)(\d+)/i)?.[1] ?? null;
}

function easyuploadId(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]{10,})\/(?:file|preview)$/i)?.[1] ?? null;
}

function firestreamId(url) {
  return (url?.path ?? "").match(/^\/e\/([A-Za-z0-9]+)/i)?.[1] ?? null;
}

function filemirageId(url) {
  return (url?.path ?? "").match(/^\/file\/([A-Za-z0-9]{8})/i)?.[1] ?? null;
}

return {
  "cloudfam.io": {
    takes: url => cloudfamId(url) !== null,
    async list(url) {
      const id = cloudfamId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://cloudfam.io/${id}`);
      if (res.gone || />\s*The file you are looking for does not exist/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const info = cloudfamScan(res.text);
      if (!info.name && !info.size && !/\/redirection\d*\.php\?slug=/i.test(res.text)) return c.row(url, null, null, false);
      return c.row(url, info.name ?? id, info.size);
    },
    async direct(url) {
      const id = cloudfamId(url);
      if (!id) throw pw.gone();
      let res = await pw.get(`https://cloudfam.io/${id}`);
      if (res.gone || />\s*The file you are looking for does not exist/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "Cloudfam");
      let info = cloudfamScan(res.text);
      const redirRe = /(?:"|')(\/redirection\d*\.php\?slug=[^"']+)/i;
      let next = res.text.match(redirRe)?.[1];
      if (!next) throw pw.error("Cloudfam did not give a download link");
      res = await pw.get(c.absUrl(next, res.url), { headers: { Referer: res.url } });
      for (let step = 0; step < 5; step++) {
        next = res.text.match(redirRe)?.[1];
        if (!next) break;
        res = await pw.get(c.absUrl(next, res.url), { headers: { Referer: res.url } });
      }
      const upsell = res.text.match(/(?:"|')(\/premium_upsell\.php\?slug=[^"']+)/i)?.[1];
      if (upsell) res = await pw.get(c.absUrl(upsell, res.url), { headers: { Referer: res.url } });
      const step2 = res.text.match(new RegExp(`"(/${id}\\?step=2[^"]*)`, "i"))?.[1];
      if (step2) res = await pw.get(c.absUrl(step2, res.url), { headers: { Referer: res.url } });
      const info2 = cloudfamScan(res.text);
      return { url: `https://cloudfam.io/download_handler.php?slug=${id}`, headers: { Referer: res.url }, connections: 1, name: info2.name ?? info.name ?? id };
    },
  },

  "bbupload.org": {
    takes: url => bbuploadId(url) !== null,
    async list(url) {
      const id = bbuploadId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://download.bbupload.org/ajax.php?action=getdownload&data=${id}`);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      let j;
      try { j = JSON.parse(res.text); } catch { return c.row(url, null, null, false); }
      const data = j?.data;
      if (!data || typeof data !== "object") return c.row(url, null, null, false);
      if (data.FileName === null) return c.row(url, null, null, true);
      const size = data.filesize != null && /^\d+$/.test(String(data.filesize)) ? Number(data.filesize) : null;
      return c.row(url, c.cleanName(data.FileName), size);
    },
    async direct(url) {
      const id = bbuploadId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://download.bbupload.org/ajax.php?action=getdownload&data=${id}`);
      c.checkStatus(res, "Bbupload");
      const j = c.jsonParse(res.text, "Bbupload");
      const data = j?.data;
      if (!data || typeof data !== "object") throw pw.error("Bbupload did not answer as expected");
      if (data.FileName === null) throw pw.gone();
      if (!data.downloadUrl) throw pw.error("Bbupload did not give a download link");
      return { url: String(data.downloadUrl), headers: { "Accept-Encoding": "identity" }, connections: 1, name: c.cleanName(data.FileName) };
    },
  },

  "androidfilehost.com": {
    takes: url => afhId(url) !== null,
    async list(url) {
      const id = afhId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://androidfilehost.com/?fid=${id}`);
      const gone = res.gone || />file not found|404 not found/i.test(res.text) || (/<h3>access denied<\/h3>/i.test(res.text) && /you don't have permission to access this folder\./i.test(res.text));
      if (gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/id="filename"\s+value="([^<>"]*?)"/i)?.[1]);
      const sizeStr = res.text.match(/name="file_size"\s+id="file_size"\s+value="(\d+)"/i)?.[1];
      if (!name || !sizeStr) return c.row(url, null, null, false);
      return c.row(url, name, Number(sizeStr));
    },
    async direct(url) {
      const id = afhId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://androidfilehost.com/?fid=${id}`);
      if (res.gone || />file not found|404 not found/i.test(res.text) || (/<h3>access denied<\/h3>/i.test(res.text) && /you don't have permission to access this folder\./i.test(res.text))) throw pw.gone();
      c.checkStatus(res, "AndroidFileHost");
      const name = c.cleanName(res.text.match(/id="filename"\s+value="([^<>"]*?)"/i)?.[1]);
      if (!name) throw pw.error("AndroidFileHost did not answer as expected");
      const xhr = { Accept: "*/*", "X-MOD-SBB-CTYPE": "xhr", "X-Requested-With": "XMLHttpRequest", Referer: res.url };
      await pw.post(`${url.origin}/libs/otf/checks.otf.php`, [["w", "waitingtime"]], { headers: xhr });
      const mres = await pw.post(`${url.origin}/libs/otf/mirrors.otf.php`, [["submit", "submit"], ["action", "getdownloadmirrors"], ["fid", id]], { headers: xhr });
      const mirrors = [...mres.text.matchAll(/"url":"(http[^<>"]*?)"/gi)].map(m => m[1].replace(/\\/g, ""));
      if (!mirrors.length) throw pw.retry(300, "No mirrors found");
      return { url: mirrors[0], headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "gamemaps.com": {
    takes: url => gamemapsId(url) !== null,
    async list(url) {
      if (!gamemapsId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/<p title="([^"]+)">/i)?.[1]);
      const size = pw.size(res.text.match(/\d{4}\s*<\/time>\s*\(([^)]+)/i)?.[1]);
      if (!name && !size && !pw.forms(res.text).some(f => f.action && /\/downloads\/download/i.test(f.action))) return c.row(url, null, null, false);
      return c.row(url, name, size);
    },
    async direct(url) {
      if (!gamemapsId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "GameMaps");
      const name = c.cleanName(res.text.match(/<p title="([^"]+)">/i)?.[1]);
      const form = pw.forms(res.text).find(f => f.action && /\/downloads\/download/i.test(f.action));
      if (!form) throw pw.error("GameMaps did not give a download link");
      const post = await pw.post(c.absUrl(form.action, res.url), form.fields, { follow: false, headers: { Referer: res.url } });
      const loc = post.headers?.location;
      if (!loc) throw pw.error("GameMaps did not give a download link");
      return { url: c.absUrl(loc, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "easyupload.us": {
    takes: url => easyuploadId(url) !== null,
    async list(url) {
      const id = easyuploadId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://easyupload.us/${id}/file`);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/class="filebox-title mb-1">\s*([^<]+)\s*<\/p>/i)?.[1]);
      const size = pw.size(res.text.match(/File size\s*(?::)?\s*<\/strong>\s*([^<]*?)\s*<\/p>/i)?.[1]);
      if (!name && !size) return c.row(url, null, null, false);
      return c.row(url, name, size);
    },
    async direct(url) {
      const id = easyuploadId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://easyupload.us/${id}/file`);
      c.checkStatus(res, "Easyupload");
      const name = c.cleanName(res.text.match(/class="filebox-title mb-1">\s*([^<]+)\s*<\/p>/i)?.[1]);
      let dllink = res.text.match(/class="download-link"[^>]*href="(https?:\/\/[^"]+)"/i)?.[1];
      if (!dllink) {
        const token = res.text.match(/csrf-token"\s*content\s*=\s*"([^"]+)"/i)?.[1];
        if (!token) throw pw.error("Easyupload did not give a download link");
        await pw.wait(5, "Easyupload: 5 s");
        const post = await pw.post(`https://easyupload.us/${id}/download/create`, [], { headers: { "X-CSRF-TOKEN": token, Referer: res.url } });
        const j = c.jsonParse(post.text, "Easyupload");
        if (j?.type !== "success" || !j?.download_link) throw pw.error("Easyupload did not give a download link");
        dllink = j.download_link;
      }
      return { url: c.absUrl(dllink, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "firestream.to": {
    takes: url => firestreamId(url) !== null,
    async list(url) {
      const id = firestreamId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://firestream.to/e/${id}`);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const raw = res.text.match(/<script id="video-data" type="application\/json">([\s\S]*?)<\/script>/i)?.[1];
      if (!raw) return c.row(url, null, null, false);
      let v;
      try { v = JSON.parse(raw)?.video; } catch { return c.row(url, null, null, false); }
      if (!v) return c.row(url, null, null, false);
      let name = c.cleanName(v.originalName || v.title || id);
      if (name && !/\.[a-z0-9]{2,5}$/i.test(name)) name += ".mp4";
      return c.row(url, name, null);
    },
    async direct(url) {
      const id = firestreamId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(`https://firestream.to/e/${id}`);
      c.checkStatus(res, "Firestream");
      const raw = res.text.match(/<script id="video-data" type="application\/json">([\s\S]*?)<\/script>/i)?.[1];
      if (!raw) throw pw.error("Firestream did not answer as expected");
      const v = c.jsonParse(raw, "Firestream")?.video;
      if (!v) throw pw.error("Firestream did not answer as expected");
      if (v.encodingStatus !== "completed") throw pw.retry(300, `Video is still being processed (${v.encodingStatus})`);
      let name = c.cleanName(v.originalName || v.title || id);
      if (name && !/\.[a-z0-9]{2,5}$/i.test(name)) name += ".mp4";
      const blob = res.text.match(/<script id="token-blob" type="text\/plain">([^<]*)<\/script>/i)?.[1]?.trim();
      if (!blob) throw pw.error("Firestream did not give a download link");
      const post = await pw.post(`https://firestream.to/api/videos/${encodeURIComponent(id)}/resolve`, null, { json: { blob }, headers: { Referer: res.url } });
      const j = c.jsonParse(post.text, "Firestream");
      if (!j?.signedVideoUrl) throw pw.error("Firestream did not give a download link");
      return { url: String(j.signedVideoUrl), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "filemirage.com": {
    takes: url => filemirageId(url) !== null,
    async list(url) {
      if (!filemirageId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/class="d-block"[^>]*>([^<]+)<\/span>/i)?.[1]);
      const size = pw.size(res.text.match(/class="d-block mt-4">\((\d+(?:\.\d+)? [^<]+)\)<\/span>/i)?.[1]);
      if (!name && !size) return c.row(url, null, null, false);
      return c.row(url, name, size);
    },
    async direct(url) {
      if (!filemirageId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "Filemirage");
      const name = c.cleanName(res.text.match(/class="d-block"[^>]*>([^<]+)<\/span>/i)?.[1]);
      const dl = res.text.match(/(\/file\/direct\/[a-f0-9-]+)/i)?.[1];
      if (!dl) throw pw.error("Filemirage did not give a download link");
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },
};
