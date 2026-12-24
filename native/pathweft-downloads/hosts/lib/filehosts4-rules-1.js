// Rules 1 for filehosts4.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts1-common");

return {
  // AdriveCom.java
  "adrive.com": {
    takes(url) { return /^\/public\//i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /The file you are trying to access is no longer available publicly|non-valid ADrive/i.test(res.text) || res.url === "https://www.adrive.com/login";
      const dl = res.text.match(/"(https?:\/\/[^"]+\/public\/view\/[^<>"]+)/)?.[1];
      return c.listRes(res, url.href, dl ? decodeURIComponent(dl.split("/").pop()) : null, null, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "adrive.com", r => /The file you are trying to access is no longer available publicly|non-valid ADrive/i.test(r.text) || r.url === "https://www.adrive.com/login");
      const dl = res.text.match(/"(https?:\/\/[^"]+\/public\/view\/[^<>"]+)/)?.[1];
      if (!dl) throw pw.error("adrive.com did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 8, name: null };
    },
  },

  // AnonymNinja.java
  "anonym.ninja": {
    takes(url) { return /^\/download\/([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/\/images\/icons\/[a-z0-9]+\.png" alt="([^"]+)"/)?.[1];
      const size = res.text.match(/Download File \((\d+[^"]+)\)/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const id = url.path.match(/^\/download\/([A-Za-z0-9]+)$/)?.[1];
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkRes(res, "anonym.ninja");
      const name = c.clean(res.text.match(/\/images\/icons\/[a-z0-9]+\.png" alt="([^"]+)"/)?.[1]);
      if (!name && !/Download File \(/i.test(res.text)) throw pw.error("anonym.ninja did not answer as expected");
      return { url: `${url.origin}/download/file/request/${id}`, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // BaseShareCom.java
  "baseshare.com": {
    takes(url) { return /^\/(?:songs\/embed\/id\/\d+|[^/]+\/songs\/[^/]+\/\d+\/?)$/i.test(url.path); },
    async list(url) {
      let res = await pw.get(url.href);
      if (/^\/songs\/embed\/id\/\d+/i.test(url.path)) {
        const norm = res.text.match(/https?:\/\/[^/]+\/[^/]+\/songs\/[^/]+\/\d+\/?/)?.[0];
        if (!norm) return c.row(url.href, null, null, res.gone);
        res = await pw.get(norm);
      }
      const artist = c.clean(res.text.match(/<h1>([^<>]*?)<\/h1>/)?.[1]);
      const title = c.clean(res.text.match(/<h2>([^<>]*?)<\/h2>/)?.[1]);
      const name = artist && title ? `${artist} - ${title}.mp3` : null;
      return c.listRes(res, url.href, name, null);
    },
    async direct(url) {
      let res = await pw.get(url.href);
      c.checkRes(res, "baseshare.com");
      if (/^\/songs\/embed\/id\/\d+/i.test(url.path)) {
        const norm = res.text.match(/https?:\/\/[^/]+\/[^/]+\/songs\/[^/]+\/\d+\/?/)?.[0];
        if (!norm) throw pw.error("baseshare.com did not answer as expected");
        res = await pw.get(norm);
        c.checkRes(res, "baseshare.com");
      }
      const artist = c.clean(res.text.match(/<h1>([^<>]*?)<\/h1>/)?.[1]);
      const title = c.clean(res.text.match(/<h2>([^<>]*?)<\/h2>/)?.[1]);
      const dl = res.text.match(/(\/uploads\/(?:songs|zips)\/[^<>"]*?\.mp3)"/)?.[1];
      if (!dl) throw pw.error(artist ? "baseshare.com did not give a download link" : "baseshare.com did not answer as expected");
      return { url: pw.url(dl, res.url).href, headers: { Referer: res.url }, connections: 8, name: artist && title ? `${artist} - ${title}.mp3` : null };
    },
  },

  // CloudUpCom.java
  "cloudup.com": {
    takes(url) { return /^\/(i[a-zA-Z0-9_-]{10})$/.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/(i[a-zA-Z0-9_-]{10})$/)?.[1];
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url.href, null, null, true);
      if (res.status >= 500 || !/JSON\.parse\(decodeURIComponent/.test(res.text)) return c.row(url.href, null, null, false);
      const a = await pw.get(`${url.origin}/files/${id}?mydb=1`, { headers: { Accept: "*/*", Referer: res.url } });
      let data; try { data = JSON.parse(a.text); } catch { return c.row(url.href, null, null, false); }
      if (data?.type !== "file" || data?.removed === true) return c.row(url.href, data?.filename ?? null, data?.size ?? null, true);
      return c.row(url.href, data.filename ?? null, typeof data.size === "number" ? data.size : null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/(i[a-zA-Z0-9_-]{10})$/)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "cloudup.com");
      if (!/JSON\.parse\(decodeURIComponent/.test(res.text)) throw pw.error("cloudup.com did not answer as expected");
      const a = await pw.get(`${url.origin}/files/${id}?mydb=1`, { headers: { Accept: "*/*", Referer: res.url } });
      const data = c.parseJson(a.text, "cloudup.com");
      if (data?.type !== "file" || data?.removed === true) throw pw.gone();
      return { url: `https://cloudup.com/files/${id}/download`, headers: { Referer: res.url }, connections: 8, name: data.filename ? String(data.filename) : null };
    },
  },

  // DbreeOrg.java
  "dbree.org": {
    takes(url) { return /^\/v\/([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/<li>Name\s*:([^<>"]+)</)?.[1];
      const size = res.text.match(/<li>Size\s*:([^<>"]+)</)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "dbree.org");
      const name = c.clean(res.text.match(/<li>Name\s*:([^<>"]+)</)?.[1]);
      const dl = res.text.match(/(\/d\/[^<>"']+)'/)?.[1];
      if (!dl) throw pw.error(name ? "dbree.org did not give a download link" : "dbree.org did not answer as expected");
      return { url: pw.url(dl, res.url).href, headers: { Referer: res.url }, connections: 8, name };
    },
  },

  // DnbShareCom.java
  "dnbshare.com": {
    takes(url) { return /^\/download\/[^<>"]+(?:\.mp3|\.html)$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /not found\.|was deleted due to low activity|was deleted due to reported infringement/i.test(res.text);
      const name = res.text.match(/name="file" value="([^<>"]*?)"/)?.[1] ?? res.text.match(/<em>Filename<\/em>:([^<>"]*?)</)?.[1];
      const size = res.text.match(/<em>Filesize<\/em>: (.*?)<\/li>/)?.[1]?.replace(/,/g, ".");
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "dnbshare.com", r => /not found\.|was deleted due to low activity|was deleted due to reported infringement/i.test(r.text));
      const name = c.clean(res.text.match(/name="file" value="([^<>"]*?)"/)?.[1] ?? res.text.match(/<em>Filename<\/em>:([^<>"]*?)</)?.[1]);
      const form = pw.forms(res.text).find(f => f.id === "dlform");
      if (!form) throw pw.error(name ? "dnbshare.com did not give a download link" : "dnbshare.com did not answer as expected");
      form.fields = form.fields.map(([k, v]) => [k.replace(/^dlform-/, ""), v]);
      const wait = Number(res.text.match(/var c = (\d+);/)?.[1] ?? 10);
      if (wait > 0) await c.waitSeconds(wait, "dnbshare.com");
      const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
      let dl = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!dl) throw pw.error("dnbshare.com did not give a download link");
      dl = dl.replace("play=1", "play=0");
      return { url: dl, headers: { Referer: res.url }, connections: 2, name };
    },
  },

  // EspafilesCom.java
  "espafiles.com": {
    takes(url) { return /^\/f\/([A-Za-z0-9_-]+)$/.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/f\/([A-Za-z0-9_-]+)$/)?.[1];
      const res = await pw.get(`http://espafiles.com/f/${id}`);
      const name = res.text.match(/<span>Nombre\s*:\s*<\/span>([^<>"]+)</)?.[1];
      const size = res.text.match(/<span>Size\s*:\s*<\/span>([^<>"]+)<\/li>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const id = url.path.match(/^\/f\/([A-Za-z0-9_-]+)$/)?.[1];
      const res = await pw.get(`http://espafiles.com/f/${id}`);
      c.checkRes(res, "espafiles.com");
      const name = c.clean(res.text.match(/<span>Nombre\s*:\s*<\/span>([^<>"]+)</)?.[1]);
      if (!name) throw pw.error("espafiles.com did not answer as expected");
      return { url: `http://espafiles.com/get/${id}`, headers: { Referer: res.url }, connections: 2, name };
    },
  },

  // FileHorstDe.java
  "filehorst.de": {
    takes(url) { return /^\/d\/([A-Za-z0-9]+)$/.test(url.path) || (url.path === "/download.php" && /^[A-Za-z0-9]+$/.test(url.query.file ?? "")); },
    async list(url) {
      const id = url.path.match(/^\/d\/([A-Za-z0-9]+)$/)?.[1] ?? url.query.file;
      const res = await pw.get(`https://filehorst.de/download.php?file=${id}`);
      const gone = res.gone || /Fehler:\s*Die angegebene Datei wurde nicht gefunden/i.test(res.text);
      const name = res.text.match(/<td>\s*Dateiname:\s*<\/td><td>([^<]*?)</)?.[1];
      const size = res.text.match(/<td>\s*Dateigröße:\s*<\/td><td>([^<>"]*?)</)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/d\/([A-Za-z0-9]+)$/)?.[1] ?? url.query.file;
      const res = await pw.get(`https://filehorst.de/download.php?file=${id}`);
      c.checkRes(res, "filehorst.de", r => /Fehler:\s*Die angegebene Datei wurde nicht gefunden/i.test(r.text));
      const name = c.clean(res.text.match(/<td>\s*Dateiname:\s*<\/td><td>([^<]*?)</)?.[1]);
      const m = res.text.match(/>\s*downloadWait\((\d+), "([^"]+)/);
      if (!m) throw pw.error(name ? "filehorst.de did not give a download link" : "filehorst.de did not answer as expected");
      await c.waitSeconds(Number(m[1]), "filehorst.de");
      const r2 = await pw.get(`https://filehorst.de/downloadQueue.php?file=${id}&fhuid=${m[2]}`, { headers: { Referer: res.url } });
      if (/>\s*Bitte versuche es nochmal/i.test(r2.text)) throw pw.retry(300, "Server error");
      const dl = r2.text.match(/"(downloadNow[^<>"]*?)"/)?.[1]?.replace(/&amp;/g, "&");
      if (!dl) throw pw.error("filehorst.de did not give a download link");
      return { url: pw.url(dl, r2.url).href, headers: { Referer: r2.url }, connections: 1, name };
    },
  },

  // FileKareliaRu.java
  "file.karelia.ru": {
    takes(url) { return /^\/([a-z0-9]+)\/?$/i.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/([a-z0-9]+)\/?$/i)?.[1];
      const res = await pw.get(url.href);
      let size = res.text.match(/общим размером <strong id="totalSize">([^<>"]*?)<\/strong>/)?.[1] ??
        res.text.match(/class="totalSize">\d+ файл <strong>\(([^<>"]+)\)</)?.[1];
      if (size) size = size.replace("Гбайта", "GB").replace(/Мбайта?/g, "MB").replace("Кбайта", "kb");
      return c.listRes(res, url.href, size ? `${id}.zip` : null, size);
    },
    async direct(url) {
      const id = url.path.match(/^\/([a-z0-9]+)\/?$/i)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "file.karelia.ru");
      const dl = res.text.match(/<span>Скачать архивом:<\/span>[\t\n\r ]+<a class="zip_button sel" href="(https?:\/\/[^<>"]*?)"/)?.[1] ??
        res.text.match(/<a title="Скачать файл"[^<>]*?href="(https?:\/\/[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error("file.karelia.ru did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: `${id}.zip` };
    },
  },

  // FileshareRo.java
  "fileshare.ro": {
    takes(url) { return /^\/(e\d+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*Acest fisier nu exista/i.test(res.text);
      const name = res.text.match(/<title>FileShare Download ([^<>"]*?)<\/title>/)?.[1] ?? res.text.match(/<H3>([^<>"]*?)<\/H3>/)?.[1];
      const size = res.text.match(/<br>([^<>"]*?), \d+ download-uri/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "fileshare.ro", r => />\s*Acest fisier nu exista/i.test(r.text));
      const name = c.clean(res.text.match(/<title>FileShare Download ([^<>"]*?)<\/title>/)?.[1] ?? res.text.match(/<H3>([^<>"]*?)<\/H3>/)?.[1]);
      const dl = res.text.match(/(\/download\/[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error(name ? "fileshare.ro did not give a download link" : "fileshare.ro did not answer as expected");
      return { url: pw.url(dl, res.url).href, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // FourSyncCom.java
  "4sync.com": {
    takes(url) { return /^\/(?:file|rar|video|web\/directDownload)\/([A-Za-z0-9_-]+)/.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/(?:file|rar|video|web\/directDownload)\/([A-Za-z0-9_-]+)/)?.[1];
      const target = `https://www.4sync.com/file/${id}`;
      pw.setCookie(target, "4langcookie", "en");
      const res = await pw.get(target);
      const gone = res.gone || />4Sync - Page not found<|>The webpage you've requested wasn't found/i.test(res.text);
      const name = res.text.match(/<span id="fileNameTextSpan">([^<>"]*?)<\/span>/)?.[1] ?? res.text.match(/property="og:title" content="([^<>"]*?)"/)?.[1];
      const size = res.text.match(/title="Size: ([^<>"]*?)">/)?.[1] ?? res.text.match(/class="fileInfoBlock">\s*<span>([^<>"]+)</)?.[1];
      return c.listRes(res, url.href, name, size ? size.replace(",", "") : null, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/(?:file|rar|video|web\/directDownload)\/([A-Za-z0-9_-]+)/)?.[1];
      const target = `https://www.4sync.com/file/${id}`;
      pw.setCookie(target, "4langcookie", "en");
      const res = await pw.get(target);
      c.checkRes(res, "4sync.com", r => />4Sync - Page not found<|>The webpage you've requested wasn't found/i.test(r.text));
      if (res.url.includes("errorMaxSessions=MAX_IP")) throw pw.retry(300, "Wait before starting new downloads");
      const name = c.clean(res.text.match(/<span id="fileNameTextSpan">([^<>"]*?)<\/span>/)?.[1] ?? res.text.match(/property="og:title" content="([^<>"]*?)"/)?.[1]);
      const dl = res.text.match(/"(https?:\/\/[a-z0-9]+\.4sync\.com\/download\/[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error(name ? "4sync.com did not give a download link" : "4sync.com did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // GirlShareRo.java
  "girlshare.ro": {
    takes(url) { return /^\/([0-9.]+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /<b>Acest fisier nu exista\.<\/b>|<title>GirlShare - Acest fisier nu exista\.<\/title>/i.test(res.text);
      const name = res.text.match(/title = "(.*?)";/)?.[1] ?? res.text.match(/<title>GirlShare - Download (.*?)<\/title>/)?.[1];
      const size = res.text.match(/<\/H3>\s*<br>(.*?) , /)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "girlshare.ro", r => /<b>Acest fisier nu exista\.<\/b>|<title>GirlShare - Acest fisier nu exista\.<\/title>/i.test(r.text));
      const name = c.clean(res.text.match(/title = "(.*?)";/)?.[1] ?? res.text.match(/<title>GirlShare - Download (.*?)<\/title>/)?.[1]);
      const fNew = pw.forms(res.text).find(f => f.action && /fpa\//.test(f.action));
      if (fNew) {
        const u = fNew.fields.find(([k]) => k === "url")?.[1];
        const plain = u ? use("base64").decode(u) : null;
        if (plain) return { url: plain, headers: { Referer: res.url }, connections: 1, name };
      }
      const form = pw.forms(res.text)[0];
      if (!form) throw pw.error(name ? "girlshare.ro did not give a download link" : "girlshare.ro did not answer as expected");
      const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!loc) throw pw.error("girlshare.ro did not give a download link");
      return { url: loc, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // GlobalFilesNet.java
  "global-files.net": {
    takes(url) { return /^\/([a-z0-9]+)$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*The file was deleted/i.test(res.text);
      if (gone || !res.text.includes("#FileProperties")) return c.listRes(res, url.href, null, null, () => gone);
      const m = res.text.match(/Download file <strong>([^<>"]+)<\/strong> \(([^<>"]+)\)\s+/);
      const name = res.text.match(/data-yashareTitle="([^<>"]+) - Global-Files\.NET"/)?.[1] ?? m?.[1];
      const size = res.text.match(/File size: ([^<>"]+)\s+/)?.[1] ?? m?.[2];
      return c.listRes(res, url.href, name, size, () => false);
    },
    async direct(url) {
      const id = url.path.match(/^\/([a-z0-9]+)$/i)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "global-files.net", r => />\s*The file was deleted/i.test(r.text));
      if (!res.text.includes("#FileProperties")) throw pw.error("global-files.net did not answer as expected");
      const name = c.clean(res.text.match(/data-yashareTitle="([^<>"]+) - Global-Files\.NET"/)?.[1] ?? res.text.match(/Download file <strong>([^<>"]+)<\/strong>/)?.[1]);
      return { url: `${url.origin}/Save/${id}`, headers: { Referer: res.url }, connections: 8, name };
    },
  },

  // HundredTwentySixDiskCom.java
  "126disk.com": {
    takes(url) { return /^\/(?:file|rf)view_(\d+)\.html$/i.test(url.path); },
    async list(url) {
      const target = url.href.replace("rfview_", "fileview_");
      const res = await pw.get(target);
      const gone = res.gone || res.status === 403 || res.url.endsWith("/error.php") || />你访问的文件不存在|你访问的文件包含违规内容/i.test(res.text);
      const name = res.text.match(/<h1[^<>]+>([^<>]*?)<\/h1>/)?.[1];
      const size = res.text.match(/大小：<[^<>]+>([^<>]*?)(?: \([^<>])?</)?.[1] ?? res.text.match(/文件大小：([^<>"]*?)<\/td>/)?.[1];
      return c.listRes(res, url.href, name, size ? size + "b" : null, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/(?:file|rf)view_(\d+)\.html$/i)?.[1];
      const res = await pw.get(url.href.replace("rfview_", "fileview_"));
      c.checkRes(res, "126disk.com", r => r.status === 403 || r.url.endsWith("/error.php") || />你访问的文件不存在|你访问的文件包含违规内容/i.test(r.text));
      const name = c.clean(res.text.match(/<h1[^<>]+>([^<>]*?)<\/h1>/)?.[1]);
      if (!name) throw pw.error("126disk.com did not answer as expected");
      const r2 = await pw.get(`${url.origin}/download.php?id=${id}&share=0&type=wt`, { headers: { Referer: res.url } });
      if (r2.status === 404) throw pw.retry(300, "Server error 404");
      const dl = r2.text.match(/"(http:\/\/[a-z0-9]+\.126(?:disk|xy)\.com\/[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error("126disk.com did not give a download link");
      return { url: c.clean(dl), headers: { Referer: r2.url }, connections: 1, name };
    },
  },

  // ImgbankCz.java
  "imgbank.cz": {
    takes(url) { return /^\/image\/([a-z0-9]+)$/i.test(url.path); },
    async list(url) {
      pw.setCookie(url.href, "USER_SELECTED_LANG", "en");
      const res = await pw.get(url.href);
      const dl = res.text.match(/rel="image_src" href="(https?[^"]+)/)?.[1];
      const name = dl ? decodeURIComponent(dl.split("/").pop()) : null;
      return c.listRes(res, url.href, name, null);
    },
    async direct(url) {
      pw.setCookie(url.href, "USER_SELECTED_LANG", "en");
      const res = await pw.get(url.href);
      c.checkRes(res, "imgbank.cz");
      const dl = res.text.match(/rel="image_src" href="(https?[^"]+)/)?.[1];
      if (!dl) throw pw.error("imgbank.cz did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: decodeURIComponent(dl.split("/").pop()) };
    },
  },

  // InboxLv.java
  "inbox.lv": {
    takes(url) { return /^(?:www\.)?files\.inbox\.lv$/i.test(url.host) && /^\/(?:ticket|shared\/file)\/([a-f0-9]+)$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*File has been deleted or is no longer shared/i.test(res.text);
      const name = res.text.match(/<title>([^<>"]+) - Inbox\.lv Files<\/title>/)?.[1];
      const size = res.text.match(/>\s*(\d+(?:\.\d{1,2})? [GKMT])\s*</)?.[1];
      return c.listRes(res, url.href, name, size ? size + "b" : null, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "inbox.lv", r => />\s*File has been deleted or is no longer shared/i.test(r.text));
      const name = c.clean(res.text.match(/<title>([^<>"]+) - Inbox\.lv Files<\/title>/)?.[1]);
      const dl = res.text.match(/"([^"]*\/download\/[^"]+)"/)?.[1];
      if (!dl) throw pw.error(name ? "inbox.lv did not give a download link" : "inbox.lv did not answer as expected");
      return { url: pw.url(dl, res.url).href, headers: { Referer: res.url }, connections: 2, name };
    },
  },

  // LocalHostrCom.java
  "hostr.co": {
    takes(url) { return /^\/([A-Za-z0-9]+)$/.test(url.path) && !/^\/(?:apps|pricing|privacy|signin|signup|terms)$/i.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(`https://hostr.co/${id}`);
      const gone = res.gone || />404<|>File not found|>We can't find the file you're looking for/i.test(res.text);
      const name = res.text.match(/<title>(?:Download\s*)?([^<>"]*?) - Hostr[^<]*<\/title>/)?.[1] ?? res.text.match(/<span class="filename">(.*?)<\/span>/)?.[1];
      const size = res.text.match(/<span class="filesize">(.*?)<\/span>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(`https://hostr.co/${id}`);
      c.checkRes(res, "hostr.co", r => />404<|>File not found|>We can't find the file you're looking for/i.test(r.text));
      const name = c.clean(res.text.match(/<title>(?:Download\s*)?([^<>"]*?) - Hostr[^<]*<\/title>/)?.[1] ?? res.text.match(/<span class="filename">(.*?)<\/span>/)?.[1]);
      const dl = res.text.match(/"(\/file\/[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error(name ? "hostr.co did not give a download link" : "hostr.co did not answer as expected");
      return { url: pw.url(dl + "?warning=on", res.url).href, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // LulacloudCom.java
  "lulacloud.com": {
    takes(url) { return /^\/d\/([A-Za-z0-9]+)-([^/#?]+)?$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/lass="fn-name">\s*<h1>([^<]+)<\/h1>/)?.[1];
      const size = res.text.match(/class="fi-basic-value"[^>]*>(\d+(?:\.\d{1,2})?[A-Za-z]+)<\/div>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "lulacloud.com");
      const name = c.clean(res.text.match(/lass="fn-name">\s*<h1>([^<]+)<\/h1>/)?.[1]);
      if (!name) throw pw.error("lulacloud.com did not answer as expected");
      const r2 = await pw.post(res.url, [], { follow: false, headers: { Referer: res.url } });
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!loc) throw pw.error("lulacloud.com did not give a download link");
      return { url: loc, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // MegaDpUa.java
  "mega.dp.ua": {
    takes(url) { return /^\/(?:[a-z]{2}\/)?f\/(\d+)\/([a-f0-9]{32})$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /(?:>\s*|")Файл не найден/i.test(res.text);
      const name = res.text.match(/class="urlfile"[^>]*>([^<>"]+)<\/div>/)?.[1];
      return c.listRes(res, url.href, name, null, () => gone);
    },
    async direct(url, password) {
      let res = await pw.get(url.href);
      c.checkRes(res, "mega.dp.ua", r => /(?:>\s*|")Файл не найден/i.test(r.text));
      const pwForm = pw.forms(res.text).find(f => c.hasField(f, "pass"));
      if (pwForm) {
        if (!password) throw pw.password();
        c.setField(pwForm, "pass", password);
        res = await c.submitForm(pwForm, res.url, { headers: { Referer: res.url } });
        if (pw.forms(res.text).some(f => c.hasField(f, "pass"))) throw pw.password();
      }
      const name = c.clean(res.text.match(/class="urlfile"[^>]*>([^<>"]+)<\/div>/)?.[1]);
      const dl = res.text.match(/class="hidden-link"[^>]*data-link="(https:\/\/[^<>"]+)/)?.[1];
      if (!dl) throw pw.error(name ? "mega.dp.ua did not give a download link" : "mega.dp.ua did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },
};
