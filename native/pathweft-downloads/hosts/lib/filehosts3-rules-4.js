// Rules part 4 for hosts/filehosts3.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts3-common");
const xfs = use("xfs");

function dropmeUaId(url) {
  return (url?.path ?? "").match(/^\/(?:[a-z]{2}\/\/?)?([A-Za-z0-9]{3,})$/i)?.[1] ?? null;
}

function boxcaId(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]{12})(?:\/([^/]+)\/?)?$/i)?.[1] ?? null;
}

function myfilesId(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]+)$/i)?.[1] ?? null;
}

function gfileId(url) {
  if (url.path !== "/" && url.path !== "") return null;
  if (url.query?.do !== "fD") return null;
  return /^[a-f0-9]{32}$/i.test(url.query?.fI ?? "") ? url.query.fI : null;
}

function filebigId(url) {
  return (url?.path ?? "").match(/^\/files\/([A-Za-z0-9]+)/i)?.[1] ?? null;
}

function gfileCheckErrors(html) {
  const m = html.match(/Te rug(?:&#259;|ă)m s(?:&#259;|ă) re(?:&#238;|î)ncerci peste <span[^>]*>\s*(\d+)\s*<\/span>\s*minute/i);
  if (m) throw pw.retry(Number(m[1]) * 60, `Rate limit: wait ${m[1]} minutes`);
}

function randomId(len) {
  const chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
  let out = "";
  for (let i = 0; i < len; i++) out += chars[Math.floor(Math.random() * chars.length)];
  return out;
}

const filesIm = xfs.create({ id: "filehosts3", name: "fi-les.com", version: 1, domains: ["fi-les.com", "files.im"], connections: 1 });

return {
  "dropmefiles.com.ua": {
    takes: url => dropmeUaId(url) !== null,
    async list(url) {
      const id = dropmeUaId(url);
      if (!id) throw pw.gone();
      pw.setCookie(url.href, "language", "en");
      const res = await pw.get(`https://${url.host}/en/${id}`);
      if (res.gone || /assets\/images\/404\.png/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(
        res.text.match(/"Download file ([^"]+)";/i)?.[1] ??
        res.text.match(/document\.title = "([^"]+)"/i)?.[1]
      );
      const size = pw.size(res.text.match(/\/div><\/td><td style="font-size:70%;">([^<>"]+)<\/td>/i)?.[1]);
      if (!name && !size && !/class="hidden-link"[^>]*data-link=/i.test(res.text)) return c.row(url, null, null, false);
      return c.row(url, name, size);
    },
    async direct(url) {
      const id = dropmeUaId(url);
      if (!id) throw pw.gone();
      pw.setCookie(url.href, "language", "en");
      const res = await pw.get(`https://${url.host}/en/${id}`);
      if (res.gone || /assets\/images\/404\.png/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "DropMeFiles.com.ua");
      if (pw.forms(res.text).some(f => c.fieldValue(f, "pass") !== null)) {
        throw pw.error("Password protected URLs are not supported");
      }
      const name = c.cleanName(
        res.text.match(/"Download file ([^"]+)";/i)?.[1] ??
        res.text.match(/document\.title = "([^"]+)"/i)?.[1]
      );
      const dl = res.text.match(/class="hidden-link"[^>]*data-link="(https?:\/\/[^"]+)"/i)?.[1];
      if (!dl) throw pw.error("DropMeFiles.com.ua did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "fi-les.com": {
    takes: url => filesIm.takes(url),
    list: (url, password) => filesIm.list(url, password),
    direct: (url, password) => filesIm.direct(url, password),
  },

  "boxca.com": {
    takes: url => boxcaId(url) !== null,
    async list(url) {
      const id = boxcaId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/<td class="detail-name">\s*<a href="[^"]+">([^<>"]+)<\/a>/i)?.[1]);
      const size = pw.size(res.text.match(/class="detail-size"><span>[^<>"]*<\/span>([^<>"]+)<\/td>/i)?.[1]);
      if (!name && !size) return c.row(url, null, null, false);
      return c.row(url, name ?? id, size);
    },
    async direct(url) {
      const id = boxcaId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "BoxCa");
      const name = c.cleanName(res.text.match(/<td class="detail-name">\s*<a href="[^"]+">([^<>"]+)<\/a>/i)?.[1]);
      if (!name && !/class="detail-size"/i.test(res.text)) throw pw.error("BoxCa did not answer as expected");
      const finalName = name ?? id;
      const dwid = randomId(12);
      const csrf = pw.cookie(res.url, "csrftoken") ?? "";
      const post = await pw.post(`${url.origin}/create_dw_link/`, [["dw_id", dwid], ["file_code", id]], {
        headers: { "X-Requested-With": "XMLHttpRequest", "X-Csrftoken": csrf, Origin: url.origin, Referer: res.url },
      });
      c.jsonParse(post.text, "BoxCa");
      return { url: `${url.origin}/download/${dwid}/${encodeURIComponent(finalName)}`, headers: { Referer: res.url }, connections: 1, name: finalName };
    },
  },

  "my-files.su": {
    takes: url => myfilesId(url) !== null,
    async list(url) {
      if (!myfilesId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || /Файл был удалён/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400 || !/FileProperties/i.test(res.text)) return c.row(url, null, null, false);
      const name = c.cleanName(res.text.match(/<h2 itemprop="name" class="breakword">([^<>"]+)<\/h2>/i)?.[1]);
      let sizeStr = res.text.match(/Размер файла\s*:\s*(\d+,\d{1,2} [^<>"']+)/i)?.[1];
      if (sizeStr) sizeStr = sizeStr.replace(/Мбайт/gi, "MB").replace(/Кбайт/gi, "KB").replace(/Гбайт/gi, "GB");
      return c.row(url, name, sizeStr ? pw.size(sizeStr) : null);
    },
    async direct(url) {
      if (!myfilesId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || /Файл был удалён/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "My-Files.su");
      if (!/FileProperties/i.test(res.text)) throw pw.error("My-Files.su did not answer as expected");
      const name = c.cleanName(res.text.match(/<h2 itemprop="name" class="breakword">([^<>"]+)<\/h2>/i)?.[1]);
      const dl =
        res.text.match(/"(https?:\/\/[^/]+\/Save\/[^<>"']+)"/i)?.[1] ??
        res.text.match(/itemprop="url"\s+href="(https?:[^<>"]+)"/i)?.[1];
      if (!dl) throw pw.error("My-Files.su did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "gfile.ro": {
    takes: url => gfileId(url) !== null,
    async list(url) {
      const id = gfileId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || /class="errorbox"/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400 || !res.text.includes(id)) return c.row(url, null, null, false);
      const name = c.cleanName(
        res.text.match(/'\d+'\);">([^<>"]+)<\/a>/i)?.[1] ??
        res.text.match(/<td align="center"[^>]+>([^<]+)<\/td>/i)?.[1]
      );
      return c.row(url, name ?? id, null);
    },
    async direct(url, password) {
      const id = gfileId(url);
      if (!id) throw pw.gone();
      let res = await pw.get(url.href);
      if (res.gone || /class="errorbox"/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "Gfile.ro");
      gfileCheckErrors(res.text);
      if (!res.text.includes(id)) throw pw.error("Gfile.ro did not answer as expected");
      const name = c.cleanName(
        res.text.match(/'\d+'\);">([^<>"]+)<\/a>/i)?.[1] ??
        res.text.match(/<td align="center"[^>]+>([^<]+)<\/td>/i)?.[1]
      ) ?? id;
      const pwForm = pw.forms(res.text).find(f => f.action && /file_download/i.test(f.action));
      if (pwForm) {
        if (!password) throw pw.password();
        c.setField(pwForm, "parola", password);
        res = await pw.post(c.absUrl(pwForm.action, res.url), pwForm.fields, { headers: { Referer: res.url } });
        gfileCheckErrors(res.text);
        if (pw.forms(res.text).some(f => f.action && /file_download/i.test(f.action))) throw pw.password();
      }
      const dl = res.text.match(/"(https?:\/\/[^/]+\/file\.php[^<>"]*?)"/i)?.[1];
      if (!dl) throw pw.error("Gfile.ro did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "filebig.net": {
    takes: url => filebigId(url) !== null,
    async list(url) {
      if (!filebigId(url)) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />File not found<|>File has been deleted/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const name = c.cleanName(
        res.text.match(/<p>File:\s*<strong>([^<>"]*?)<\/strong>/i)?.[1] ??
        res.text.match(/<title>Download ([^<>"]*?) file<\/title>/i)?.[1]
      );
      const bytes = res.text.match(/Size:\s*<strong>(\d+)<\/strong>\s*bytes<\/p>/i)?.[1];
      if (!name || !bytes) return c.row(url, null, null, false);
      return c.row(url, name, Number(bytes));
    },
    async direct(url) {
      const id = filebigId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />File not found<|>File has been deleted/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "FileBig");
      const name = c.cleanName(
        res.text.match(/<p>File:\s*<strong>([^<>"]*?)<\/strong>/i)?.[1] ??
        res.text.match(/<title>Download ([^<>"]*?) file<\/title>/i)?.[1]
      );
      const token = res.text.match(/type="hidden"\s+name="t"\s+value="([^<>"]*?)"/i)?.[1];
      if (!token) throw pw.error("FileBig did not give a download link");
      return { url: `http://www.filebig.net/files/${id}?t=${token}`, headers: { Referer: res.url }, connections: 1, name };
    },
  },
};
