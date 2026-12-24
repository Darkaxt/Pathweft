// Rules part 3 for hosts/filehosts3.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts3-common");

function filetransferId(url) {
  return (url?.path ?? "").match(/^\/data-package\/([A-Za-z0-9]+)/i)?.[1] ?? null;
}

function dosyaTakes(url) {
  return /^\/(?!index).+\.html$/i.test(url?.path ?? "");
}

function getsharedId(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]{8})$/i)?.[1] ?? null;
}

function megafileId(url) {
  return (url?.path ?? "").match(/^\/d\/([A-Z0-9]+)\/([a-z0-9-]+)/i);
}

function nippyId(url) {
  return (url?.path ?? "").match(/^\/v\/([a-z0-9]+)/i)?.[1] ?? null;
}

function filehostRoId(url) {
  return (url?.path ?? "").match(/^\/(\d+)/)?.[1] ?? null;
}

function downloadGgId(url) {
  return (url?.path ?? "").match(/^\/(?:analyz|file|iframe)-(\d+_[a-f0-9]{16})/i)?.[1] ?? null;
}

function dropmefilesId(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]{3,})$/)?.[1] ?? null;
}

function makeNippyRule(siteName) {
  return {
    takes: url => nippyId(url) !== null,
    async list(url) {
      const id = nippyId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || c.goneAddress(res, id)) return c.row(url, null, null, true);
      if (res.status >= 400 || !res.url.includes(id)) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/li>Name:\s*([^<>"]*?)<\/li>/i)?.[1]);
      const size = pw.size(res.text.match(/li>Size:\s*([^<>"]*?)<\/li>/i)?.[1]);
      if (!name && !size && !/\/d\/[a-z0-9]+\/[a-z0-9]+/i.test(res.text)) return c.row(url, null, null, false);
      return c.row(url, name ?? id, size);
    },
    async direct(url) {
      const id = nippyId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || c.goneAddress(res, id)) throw pw.gone();
      c.checkStatus(res, siteName);
      if (!res.url.includes(id)) throw pw.error(`${siteName} did not answer as expected`);
      const name = c.cleanName(res.text.match(/li>Name:\s*([^<>"]*?)<\/li>/i)?.[1]) ?? id;
      const dl = res.text.match(/(\/d\/[a-z0-9]+\/[a-z0-9]+)/i)?.[1];
      if (!dl) {
        if (/>\s*Download is temporarily unavailable/i.test(res.text)) throw pw.retry(300, "Download is temporarily unavailable");
        throw pw.error(`${siteName} did not give a download link`);
      }
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  };
}

function dropmeExtract(html) {
  const src = html.match(/download_btn dragout start_dl_btn.+?data-downloadurl="([^"]+)"/i)?.[1];
  if (!src || !src.includes(":")) return { name: null, dllink: null };
  const parts = src.split(":");
  const name = parts.length >= 3 ? c.cleanName(parts[1]) : null;
  const dllink = src.match(/(https?:.+)/i)?.[1] ?? null;
  return { name, dllink };
}

return {
  "filetransfer.io": {
    takes: url => filetransferId(url) !== null,
    async list(url) {
      const id = filetransferId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || c.goneAddress(res, id)) return c.row(url, null, null, true);
      if (res.status >= 400 || !res.url.includes(id)) return c.row(url, null, null, false);
      let title = c.cleanName(res.text.match(/<title>([^<>"]+)\s*-\s*FileTransfer\.io<\/title>/i)?.[1]);
      if (title && /^Data package deleted$/i.test(title)) return c.row(url, null, null, true);
      if (/>\s*(?:The data package cannot be downloaded anymore, it was deleted from the server|This data package cannot be downloaded anymore because)/i.test(res.text)) {
        return c.row(url, null, null, true);
      }
      const bytes = res.text.match(/data-bytes="(\d+)"/i)?.[1];
      const sizeStr = res.text.match(/Size:\s*<span[^>]*>([^<>"]+)<\/span>/i)?.[1];
      const size = bytes ? Number(bytes) : (sizeStr ? pw.size(sizeStr) : null);
      if (!title && !size) return c.row(url, null, null, false);
      if (title && (title.endsWith(".") || !title.includes("."))) title += ".zip";
      return c.row(url, title ?? `${id}.zip`, size);
    },
    async direct(url) {
      const id = filetransferId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || c.goneAddress(res, id)) throw pw.gone();
      c.checkStatus(res, "FileTransfer");
      if (!res.url.includes(id)) throw pw.error("FileTransfer did not answer as expected");
      let title = c.cleanName(res.text.match(/<title>([^<>"]+)\s*-\s*FileTransfer\.io<\/title>/i)?.[1]);
      if (title && /^Data package deleted$/i.test(title)) throw pw.gone();
      if (/>\s*(?:The data package cannot be downloaded anymore, it was deleted from the server|This data package cannot be downloaded anymore because)/i.test(res.text)) throw pw.gone();
      if (!title && !/data-bytes="|Size:\s*<span/i.test(res.text)) throw pw.error("FileTransfer did not answer as expected");
      if (title && (title.endsWith(".") || !title.includes("."))) title += ".zip";
      return { url: `${url.origin}/data-package/${id}/download`, headers: { Referer: res.url }, connections: 1, name: title ?? `${id}.zip` };
    },
  },

  "dosya.tc": {
    takes: dosyaTakes,
    async list(url) {
      if (!dosyaTakes(url)) throw pw.gone();
      const res = await pw.get(url.href);
      const gone = res.gone || />Dosya bulunamad[ıiý]/i.test(res.text) || /dosya\.tc\/?$/i.test(res.url);
      if (gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(
        res.text.match(/<td><b>Dosya Adı(?:\/File Name)?<\/b><\/td>[\t\n\r ]+<td><b>([^<>"]*?)<\/b><\/td>/i)?.[1] ??
        res.text.match(/<b>Dosya Adi\/File Name<\/b><\/td>\s*<td><b>([^<>"]*?)<\/b><\/td>/i)?.[1] ??
        res.text.match(/Dosya Adı\s*:\s*<span>([^<>"]*?)<\/span>/i)?.[1]
      );
      const sizeStr =
        res.text.match(/<td><b>Dosya Boyutu(?:\/File Size)?<\/b><\/td>[\t\n\r ]+<td><b>([^<>"]*?)<\/b><\/td>/i)?.[1] ??
        res.text.match(/Dosya Boyutu\s*:\s*<span>([^<>"]*?)<\/span>/i)?.[1];
      if (!name || !sizeStr) return c.row(url, null, null, false);
      return c.row(url, name, pw.size(sizeStr));
    },
    async direct(url) {
      if (!dosyaTakes(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />Dosya bulunamad[ıiý]/i.test(res.text) || /dosya\.tc\/?$/i.test(res.url)) throw pw.gone();
      c.checkStatus(res, "Dosya.tc");
      const name = c.cleanName(
        res.text.match(/<td><b>Dosya Adı(?:\/File Name)?<\/b><\/td>[\t\n\r ]+<td><b>([^<>"]*?)<\/b><\/td>/i)?.[1] ??
        res.text.match(/<b>Dosya Adi\/File Name<\/b><\/td>\s*<td><b>([^<>"]*?)<\/b><\/td>/i)?.[1] ??
        res.text.match(/Dosya Adı\s*:\s*<span>([^<>"]*?)<\/span>/i)?.[1]
      );
      const dl =
        res.text.match(/window\.open\("(https?:\/\/[^"]*dosya[^"]*)"/i)?.[1] ??
        res.text.match(/<a href="([^"]+)"\s+id="download"/i)?.[1];
      if (!dl) throw pw.error("Dosya.tc did not give a download link");
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "getshared.com": {
    takes: url => getsharedId(url) !== null,
    async list(url) {
      const id = getsharedId(url);
      if (!id) throw pw.gone();
      pw.setCookie(url.href, "cookie_consent_user_accepted", "true");
      const res = await pw.get(url.href);
      if (res.gone || />\s*Upload not found/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const hasForm = pw.forms(res.text).some(f => f.action && /handler\/(?:password|download)/i.test(f.action));
      const size = pw.size(res.text.match(/>([^<]+)<\/b>\s*<br>\s*Total size/i)?.[1]);
      if (!hasForm && !size) return c.row(url, null, null, false);
      const total = res.text.match(/id="stats-total"[^>]*>(\d+)</i)?.[1];
      let name = `file-${id}.zip`;
      if (total === "1") {
        const first = c.cleanName(res.text.match(/class="name"[^>]*>([^<]+)</i)?.[1]);
        if (first) name = /\.zip$/i.test(first) ? first : `${first}.zip`;
      }
      return c.row(url, name, size);
    },
    async direct(url, password) {
      const id = getsharedId(url);
      if (!id) throw pw.gone();
      pw.setCookie(url.href, "cookie_consent_user_accepted", "true");
      let res = await pw.get(url.href);
      if (res.gone || />\s*Upload not found/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "GetShared");
      const pwForm = pw.forms(res.text).find(f => f.action && /handler\/password/i.test(f.action));
      if (pwForm) {
        if (!password) throw pw.password();
        c.setField(pwForm, "password", password);
        res = await pw.post(c.absUrl(pwForm.action, res.url), pwForm.fields, { headers: { Referer: res.url } });
        if (/"Invalid password/i.test(res.text) || pw.forms(res.text).some(f => f.action && /handler\/password/i.test(f.action))) {
          throw pw.password();
        }
      }
      const dlForm = pw.forms(res.text).find(f => f.action && /handler\/download/i.test(f.action));
      if (!dlForm) throw pw.error("GetShared did not give a download link");
      const post = await pw.post(c.absUrl(dlForm.action, res.url), dlForm.fields, { follow: false, headers: { Referer: res.url } });
      const dl = post.headers?.location ?? (c.isDirect(post) ? post.url : null);
      if (!dl) throw pw.error("GetShared did not give a download link");
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name: `file-${id}.zip` };
    },
  },

  "megafiles.io": {
    takes: url => megafileId(url) !== null,
    async list(url) {
      const m = megafileId(url);
      if (!m) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/<h2 class="text-center"[^>]*>([^<>"]+)<\/h2>/i)?.[1]);
      const size = pw.size(res.text.match(/Download\s*\((\d+[^<>"]+)\)\s*</i)?.[1]);
      if (!name && !size && !/"[^"]+\/download"/i.test(res.text)) return c.row(url, null, null, false);
      return c.row(url, name ?? (m[1] + m[2]), size);
    },
    async direct(url) {
      const m = megafileId(url);
      if (!m) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "MegaFiles");
      const name = c.cleanName(res.text.match(/<h2 class="text-center"[^>]*>([^<>"]+)<\/h2>/i)?.[1]) ?? (m[1] + m[2]);
      const dl = res.text.match(/"([^"]+\/download)"/i)?.[1];
      if (!dl) throw pw.error("MegaFiles did not give a download link");
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "nippyshare.com": makeNippyRule("NippyShare"),
  "nippyspace.com": makeNippyRule("NippySpace"),
  "nippyfile.com": makeNippyRule("NippyFile"),
  "yolobit.com": makeNippyRule("Yolobit"),

  "filehost.ro": {
    takes: url => filehostRoId(url) !== null,
    async list(url) {
      const id = filehostRoId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />Acest fisier nu exista in baza de date/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(
        res.text.match(/<title>Download ([^<>"]*?)<\/title>/i)?.[1] ??
        res.text.match(/color=blue size=2>([^<>"]*?)</i)?.[1]
      );
      const size = pw.size(res.text.match(/<br>([^<>"]*?), \d+ download-uri/i)?.[1]);
      if (!name && !size) return c.row(url, null, null, false);
      return c.row(url, name ?? id, size);
    },
    async direct(url) {
      const id = filehostRoId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />Acest fisier nu exista in baza de date/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "Filehost.ro");
      if (/>\s*Pentru a putea downloada va rugam sa va autentificati/i.test(res.text)) {
        throw pw.error("Account required to download this file");
      }
      const name = c.cleanName(
        res.text.match(/<title>Download ([^<>"]*?)<\/title>/i)?.[1] ??
        res.text.match(/color=blue size=2>([^<>"]*?)</i)?.[1]
      ) ?? id;
      const dl = res.text.match(/"(https?:\/\/[^/]+\.filehost\.ro\/download\/[^<>"]*?)"/i)?.[1];
      if (!dl) throw pw.error("Filehost.ro did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "download.gg": {
    takes: url => downloadGgId(url) !== null,
    async list(url) {
      const id = downloadGgId(url);
      if (!id) throw pw.gone();
      let res = await pw.get(`https://download.gg/file-${id}`);
      if (res.gone) return c.row(url, null, null, true);
      if (res.url.includes("/analyz-")) res = await pw.get(`https://download.gg/file-${id}`);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/class="name">([^<>"]+)<\/div>/i)?.[1]);
      const sizeStr = res.text.match(/class="file-size">([^<>"]+)</i)?.[1]?.replace(/o/gi, "b");
      if (!name && !sizeStr) return c.row(url, null, null, false);
      return c.row(url, name ?? id, sizeStr ? pw.size(sizeStr) : null);
    },
    async direct(url) {
      const id = downloadGgId(url);
      if (!id) throw pw.gone();
      let res = await pw.get(`https://download.gg/file-${id}`);
      c.checkStatus(res, "Download.gg");
      if (res.url.includes("/analyz-")) {
        res = await pw.get(`https://download.gg/file-${id}`);
        c.checkStatus(res, "Download.gg");
      }
      const name = c.cleanName(res.text.match(/class="name">([^<>"]+)<\/div>/i)?.[1]) ?? id;
      const form = pw.forms(res.text).find(f => f.action && /download\/.+/i.test(f.action));
      if (!form) throw pw.error("Download.gg did not give a download link");
      const post = await pw.post(c.absUrl(form.action, res.url), form.fields, { follow: false, headers: { Referer: res.url } });
      const dl = post.headers?.location ?? (c.isDirect(post) ? post.url : null);
      if (!dl) throw pw.error("Download.gg did not give a download link");
      return { url: c.absUrl(dl, res.url), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "dropmefiles.com": {
    takes: url => dropmefilesId(url) !== null,
    async list(url) {
      if (!dropmefilesId(url)) throw pw.gone();
      pw.setCookie(url.href, "language", "en");
      const res = await pw.get(url.href);
      const gone = res.gone || /due to ending of the share period|due to exceeding the limit|class="fileCount">0<\/div>|>\s*Files were<br \/>deleted</i.test(res.text);
      if (gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const { name } = dropmeExtract(res.text);
      const size = pw.size(res.text.match(/class="fileSize">([^<>"]*?)</i)?.[1]);
      if (!name && !size && !pw.forms(res.text).some(f => c.fieldValue(f, "password") !== null && c.fieldValue(f, "username") === null)) {
        return c.row(url, null, null, false);
      }
      return c.row(url, name, size);
    },
    async direct(url, password) {
      const id = dropmefilesId(url);
      if (!id) throw pw.gone();
      pw.setCookie(url.href, "language", "en");
      let res = await pw.get(url.href);
      if (res.gone || /due to ending of the share period|due to exceeding the limit|class="fileCount">0<\/div>|>\s*Files were<br \/>deleted</i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "DropMeFiles");
      const pwForm = pw.forms(res.text).find(f => c.fieldValue(f, "password") !== null && c.fieldValue(f, "username") === null);
      if (pwForm) {
        if (!password) throw pw.password();
        c.setField(pwForm, "password", password);
        c.setField(pwForm, "uid", id);
        const pwRes = await pw.post(`${url.origin}/s1/checkPassword`, pwForm.fields, { headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url } });
        if (!/"result"\s*:\s*"ok"/i.test(pwRes.text)) throw pw.password();
        res = await pw.get(url.href);
      }
      const { name, dllink } = dropmeExtract(res.text);
      if (!dllink) {
        if (/download when uploaded/i.test(res.text)) throw pw.retry(120, "Wait until the file is uploaded");
        throw pw.error("DropMeFiles did not give a download link");
      }
      return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
    },
  },
};
