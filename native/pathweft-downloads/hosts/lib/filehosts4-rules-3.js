// Rules 3 for filehosts4.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts1-common");

// An API's error means a missing file only in its own words (HOST-11): a limit or maintenance answers with an error too.
function missing(...words) {
  return words.some(w => /not[ _-]?found|does not exist|no longer|deleted|removed|expired/i.test(String(w ?? "")));
}

return {
  // TransfilesRu.java
  "transfiles.ru": {
    takes(url) { return /^\/([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(url.href);
      const gone = res.gone || /id="browse_btn"|class="files_deleted"/.test(res.text);
      const size = res.text.match(/The total size: <span>([^<>"]+)<\/span>/)?.[1];
      return c.listRes(res, url.href, size ? `${id}.zip` : null, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "transfiles.ru", r => /id="browse_btn"|class="files_deleted"/.test(r.text));
      const srv = res.text.match(/var DIP = '(http[^<>"']+)';/)?.[1];
      const up = res.text.match(/var UP_URL = '(\d+)';/)?.[1];
      if (!srv || !up) throw pw.error("transfiles.ru did not answer as expected");
      return { url: `${srv}/getFiles/${up}`, headers: { Referer: res.url }, connections: 1, name: `${id}.zip` };
    },
  },

  // TwoSharedCom.java
  "2shared.com": {
    takes(url) { return /^\/(?:audio|file|video|photo|document)\/[^/]+\/[\w.-]+$/i.test(url.path); },
    async list(url) {
      const target = url.href.replace(/\/(?:audio|video|photo|document)\//i, "/file/");
      const res = await pw.get(target);
      const gone = res.gone || /The file link that you requested is not valid|var msg = '|\/linkerror\.jsp/.test(res.text);
      const name = res.text.match(/<h1>(.*?)<\/h1>\s?download/)?.[1] ??
        res.text.match(/<h2>(.*?)\sdownload<\/h2>/)?.[1] ??
        res.text.match(/<title>(.*?)\s2shared\s-\sdownload<\/title>/)?.[1];
      const size = res.text.match(/<span class=.*?>File size:<\/span>(.*?)&nbsp; &nbsp;/is)?.[1];
      return c.listRes(res, url.href, name, size ? size.trim().replace(/[,.]/g, "") : null, () => gone);
    },
    async direct(url, password) {
      const target = url.href.replace(/\/(?:audio|video|photo|document)\//i, "/file/");
      let res = await pw.get(target);
      c.checkRes(res, "2shared.com", r => /The file link that you requested is not valid|var msg = '|\/linkerror\.jsp/.test(r.text));
      const pwForm = pw.forms(res.text)[0];
      if (pwForm && /password/i.test(pwForm.html) && !(pwForm.action ?? "").includes("paypal")) {
        if (!password) throw pw.password();
        c.setField(pwForm, "userPass2", password);
        res = await c.submitForm(pwForm, res.url, { headers: { Referer: res.url } });
        if (/The password you have entered is not valid/i.test(res.text)) throw pw.password();
      }
      if (/Your free download limit is over/i.test(res.text)) {
        const min = res.text.match(/wait <span>(\d+) minutes<\/span>\./)?.[1];
        throw pw.retry(min ? Number(min) * 60 : 600, "Free download limit reached");
      }
      const name = c.clean(res.text.match(/<h1>(.*?)<\/h1>\s?download/)?.[1] ?? res.text.match(/<h2>(.*?)\sdownload<\/h2>/)?.[1]);
      const uid = res.url.match(/\.com\/(?:audio|file|video|photo|document)\/([^/]+)/i)?.[1];
      const dl = (uid ? res.text.match(new RegExp(`['"](http://[0-9a-z]+\\.2shared\\.com/download/${uid}/.*?\\?tsid=[\\w-]+)['"]`))?.[1] : null) ??
        res.text.match(/<div style="display:none" id="\w+">(.*?)<\/div>/)?.[1] ??
        res.text.match(/window\.location ='(.*?)';/)?.[1];
      if (!dl) throw pw.error(name ? "2shared.com did not give a download link" : "2shared.com did not answer as expected");
      return { url: dl.trim(), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // UaFileCom.java
  "uafile.com": {
    takes(url) { return /^\/(\d+)$/.test(url.path); },
    async list(url) {
      pw.setCookie(url.href, "mfh_mylang", "en");
      pw.setCookie(url.href, "yab_mylang", "en");
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*Неверный линк/i.test(res.text);
      const name = res.text.match(/>\s*Имя файла:\s*<\/b><[^>]*>([^<]+)</i)?.[1];
      const size = res.text.match(/<b>\s*Размер:\s*<\/b>([^<]+)/i)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      pw.setCookie(url.href, "mfh_mylang", "en");
      pw.setCookie(url.href, "yab_mylang", "en");
      const res = await pw.get(url.href);
      c.checkRes(res, "uafile.com", r => />\s*Неверный линк/i.test(r.text));
      const name = c.clean(res.text.match(/>\s*Имя файла:\s*<\/b><[^>]*>([^<]+)</i)?.[1]);
      const dl = res.text.match(/(\/download2\.php[^<>"'\\]+)/)?.[1];
      if (!dl) throw pw.error(name ? "uafile.com did not give a download link" : "uafile.com did not answer as expected");
      return { url: pw.url(dl, res.url).href, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // Up2shaRe.java
  "up2sha.re": {
    takes(url) { return url.path === "/file" && /^[A-Za-z0-9]+$/.test(url.query.f ?? ""); },
    async list(url) {
      const res = await pw.get(url.href);
      let name = res.text.match(/<meta name="twitter:title" content="([^<>"]+)">/)?.[1] ??
        res.text.match(/data-toggle="truncate" data-length="\d+">([^<>"]+)<\/h1>/)?.[1];
      const ext = res.text.match(/Extension\s*<\/td>\s*<td>([^<]+)<\/td>/)?.[1]?.trim();
      if (name && ext && !name.toLowerCase().endsWith(ext.toLowerCase())) name = name.trim() + (ext.startsWith(".") ? ext : "." + ext);
      const size = res.text.match(/Size\s*<\/td>\s*<td>\s*<span>([^<>"]+)<\/span>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      let res = await pw.get(url.href);
      c.checkRes(res, "up2sha.re");
      const name = c.clean(res.text.match(/<meta name="twitter:title" content="([^<>"]+)">/)?.[1] ??
        res.text.match(/data-toggle="truncate" data-length="\d+">([^<>"]+)<\/h1>/)?.[1]);
      const cont = res.text.match(/(\/files\/[^/]+\/download\?token=[^"']+)/)?.[1];
      if (cont) res = await pw.get(pw.url(cont, res.url).href, { headers: { Referer: res.url } });
      const dl = res.text.match(/"(\/files\/[^/]+\/download\/send[^"]+)"/)?.[1];
      if (!dl) throw pw.error(name ? "up2sha.re did not give a download link" : "up2sha.re did not answer as expected");
      return { url: pw.url(c.clean(dl), res.url).href, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // UpcloudsTo.java
  "upclouds.to": {
    takes(url) { return /^\/s\/([a-z0-9-]+-[a-f0-9]{6,})$/.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/s\/([a-z0-9-]+-[a-f0-9]{6,})$/)?.[1];
      const res = await pw.get(`https://upclouds.to/backend/public/api/v1/s/${id}`);
      if (res.gone) return c.row(url.href, null, null, true);
      if (res.status >= 500) return c.row(url.href, null, null, false);
      let data; try { data = JSON.parse(res.text); } catch { return c.row(url.href, null, null, false); }
      if (data?.error) return c.row(url.href, null, null, missing(data.error.code, data.message));
      return c.row(url.href, data?.data?.original_name ?? null, typeof data?.data?.size_bytes === "number" ? data.data.size_bytes : null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/s\/([a-z0-9-]+-[a-f0-9]{6,})$/)?.[1];
      const res = await pw.get(`https://upclouds.to/backend/public/api/v1/s/${id}`);
      c.checkRes(res, "upclouds.to");
      const meta = c.parseJson(res.text, "upclouds.to");
      if (meta?.error && missing(meta.error.code, meta.message)) throw pw.gone();
      const name = meta?.data?.original_name ?? null;
      if (!name) throw pw.error("upclouds.to did not answer as expected");
      const r2 = await pw.get(`https://upclouds.to/backend/public/api/v1/s/${id}/download`, { headers: { Referer: url.href } });
      const d = c.parseJson(r2.text, "upclouds.to");
      if (d?.error) throw pw.error(String(d.error.code ?? "upclouds.to did not give a download link"));
      const dl = d?.data?.download_url;
      if (!dl) throw pw.error("upclouds.to did not give a download link");
      return { url: String(dl), headers: { Referer: url.href }, connections: 8, name };
    },
  },

  // UploadEe.java
  "upload.ee": {
    takes(url) { return /^\/files\/(\d+)\/([^/]+)\.html$/i.test(url.path); },
    async list(url) {
      const target = url.href.replace(/s?:\/\/upload\./i, "://www.upload.");
      pw.setCookie(target, "lng", "eng");
      const res = await pw.get(target);
      const gone = res.gone || />\s*There is no such file\.|<title>UPLOAD\.EE - File does not exist<\/title>|File was deleted|does not exist on disk/i.test(res.text);
      const name = res.text.match(/(?:File|Файл): <b>(.*?)<\/b>/i)?.[1] ?? res.text.match(/<title>UPLOAD\.EE\s+-\s+(?:Download|Закачать)?\s*(.*?)\s*-\s*(?:Download|Закачать)\s*<\/title>/i)?.[1];
      const size = res.text.match(/(?:Size|Размер): (.*?)<br \/>/i)?.[1]?.replace(",", "");
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/files\/(\d+)\//i)?.[1];
      const target = url.href.replace(/s?:\/\/upload\./i, "://www.upload.");
      pw.setCookie(target, "lng", "eng");
      const res = await pw.get(target);
      c.checkRes(res, "upload.ee", r => />\s*There is no such file\.|<title>UPLOAD\.EE - File does not exist<\/title>|File was deleted|does not exist on disk/i.test(r.text));
      const name = c.clean(res.text.match(/(?:File|Файл): <b>(.*?)<\/b>/i)?.[1]);
      const dl = res.text.match(new RegExp(`"(https?://[\\w.-]+upload\\.ee/download/${id}/\\w+/[^"> ]+)"`, "i"))?.[1];
      if (!dl) throw pw.error(name ? "upload.ee did not give a download link" : "upload.ee did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 8, name };
    },
  },

  // UploadsRu.java
  "uploads.ru": {
    takes(url) { return /^\/[A-Za-z0-9]+\.[a-z]{3,4}$/i.test(url.path) || (url.path === "/" && /^[A-Za-z0-9]+\.[a-z]{3,4}$/i.test(url.query.v ?? "")); },
    async list(url) {
      const res = await pw.get(url.href);
      const dl = res.text.match(/id="viewing">Просмотр <a href="(http:\/\/[^<>"]*?)"/)?.[1] ??
        res.text.match(/"(http:\/\/(?:www\.)?uploads\.ru\/i\/[^<>"]*?)"/)?.[1] ??
        res.text.match(/"(http:\/\/s\d+\.uploads\.ru\/[^<>"]*?)"/)?.[1];
      return c.listRes(res, url.href, dl ? c.decode(dl.split("/").pop()) : null, null);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "uploads.ru");
      const dl = res.text.match(/id="viewing">Просмотр <a href="(http:\/\/[^<>"]*?)"/)?.[1] ??
        res.text.match(/"(http:\/\/(?:www\.)?uploads\.ru\/i\/[^<>"]*?)"/)?.[1] ??
        res.text.match(/"(http:\/\/s\d+\.uploads\.ru\/[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error("uploads.ru did not answer as expected");
      return { url: c.clean(dl), headers: { Referer: res.url }, connections: 1, name: c.decode(dl.split("/").pop()) };
    },
  },

  // UplodashCom.java
  "uplodash.com": {
    takes(url) { return /^\/([A-Za-z0-9]{4,})$/.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]{4,})$/)?.[1];
      const r1 = await pw.get(`https://uplodash.com/token/${id}`);
      if (r1.gone) return c.row(url.href, null, null, true);
      if (r1.status >= 500) return c.row(url.href, null, null, false);
      let d1; try { d1 = JSON.parse(r1.text); } catch { return c.row(url.href, null, null, false); }
      if (d1?.message || !d1?.token) return c.row(url.href, null, null, missing(d1?.message));
      const r2 = await pw.get(`https://uplodash.com/d/${id}?token=${encodeURIComponent(d1.token)}`);
      let d2; try { d2 = JSON.parse(r2.text); } catch { return c.row(url.href, null, null, false); }
      return c.row(url.href, d2?.name ?? null, d2?.size != null ? Number(d2.size) : null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]{4,})$/)?.[1];
      const r1 = await pw.get(`https://uplodash.com/token/${id}`);
      c.checkRes(r1, "uplodash.com");
      const d1 = c.parseJson(r1.text, "uplodash.com");
      if (missing(d1?.message)) throw pw.gone();
      if (!d1?.token) throw pw.error("uplodash.com did not answer as expected");
      const r2 = await pw.get(`https://uplodash.com/d/${id}?token=${encodeURIComponent(d1.token)}`);
      const d2 = c.parseJson(r2.text, "uplodash.com");
      if (!d2?.directToken) throw pw.error("uplodash.com did not give a download link");
      return { url: `https://dl1.uplodash.com/download/${d2.directToken}`, headers: { Referer: url.href }, connections: 8, name: d2.name ? String(d2.name) : null };
    },
  },

  // UuploadIr.java
  "uupload.ir": {
    takes(url) { return /^\/view\/([^/]+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /class="message_box"|<h1>\s*پیام سیستم/i.test(res.text);
      let name = res.text.match(/<h1><b>([^<>"]+)<\/b><\/h1>/)?.[1];
      if (name) name = c.clean(name).replace("دانلود ", "");
      const size = res.text.match(/File Size:<br> ([^<>"]+)</)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "uupload.ir", r => /class="message_box"|<h1>\s*پیام سیستم/i.test(r.text));
      let name = res.text.match(/<h1><b>([^<>"]+)<\/b><\/h1>/)?.[1];
      if (name) name = c.clean(name).replace("دانلود ", "");
      const fv = res.text.match(/'filename'\s*:\s*'([^<>"']+)/)?.[1];
      if (!fv) throw pw.error(name ? "uupload.ir did not give a download link" : "uupload.ir did not answer as expected");
      const r2 = await pw.post("https://uupload.ir/linkbuild.php", [["filename", fv]], {
        headers: { Origin: "https://uupload.ir", "X-Requested-With": "XMLHttpRequest", Referer: res.url },
      });
      const dl = r2.text.match(/(https?:\/\/[^/]+\/filelink\/[^<>"']+)/)?.[1];
      if (!dl) throw pw.error("uupload.ir did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 8, name };
    },
  },

  // VdiskCn.java
  "vdisk.cn": {
    takes(url) { return /^\/(?:down\/index\/[A-Z0-9]+|[a-zA-Z0-9]+\/.*\.html)$/i.test(url.path); },
    async list(url) {
      pw.setCookie("http://vdisk.cn/", "lang", "en");
      const res = await pw.get(url.href);
      const gone = res.gone || /文件已删除,无法下载\.|>此文件涉嫌有害信息不允许下载!<>|>找不到您需要的页面!<|>\s*该文件已不提供下载/i.test(res.text);
      const name = res.text.match(/文件名称: <b>(.*?)<\/b><br>/i)?.[1] ?? res.text.match(/<title>([^<>"]+) - 威盘网vdisk\.cn<\/title>/)?.[1];
      const size = res.text.match(/文件大小: ([\d.]+ ?(?:GB|MB|KB|B))/i)?.[1] ?? res.text.match(/>大小：(\d+ [^<]+)<\/div>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      pw.setCookie("http://vdisk.cn/", "lang", "en");
      const res = await pw.get(url.href);
      c.checkRes(res, "vdisk.cn", r => /文件已删除,无法下载\.|>此文件涉嫌有害信息不允许下载!<|>找不到您需要的页面!<|>\s*该文件已不提供下载/i.test(r.text));
      const name = c.clean(res.text.match(/文件名称: <b>(.*?)<\/b><br>/i)?.[1] ?? res.text.match(/<title>([^<>"]+) - 威盘网vdisk\.cn<\/title>/)?.[1]);
      const dl = res.text.match(/(http:\/\/[\w.]+?vdisk\.cn\/[^/]+\/[0-9A-Z]{2}\/[A-Z0-9]{32}\?key=[a-z0-9]{32}[^">]*)/)?.[1];
      if (!dl) throw pw.error(name ? "vdisk.cn did not give a download link" : "vdisk.cn did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 4, name };
    },
  },

  // VidbleCom.java
  "vidble.com": {
    takes(url) { return /^\/(?:show|explore)\/([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      const id = url.path.match(/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(`https://www.vidble.com/show/${id}`);
      const gone = res.gone || /It appears that was deleted/i.test(res.text);
      const dl = res.text.match(/property="og:image" content="(http[^<>"]+)"/)?.[1];
      return c.listRes(res, url.href, dl ? `${id}.png` : null, null, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(`https://www.vidble.com/show/${id}`);
      c.checkRes(res, "vidble.com", r => /It appears that was deleted/i.test(r.text));
      const dl = res.text.match(/property="og:image" content="(http[^<>"]+)"/)?.[1];
      if (!dl) throw pw.error("vidble.com did not answer as expected");
      return { url: c.clean(dl), headers: { Referer: res.url }, connections: 1, name: `${id}.png` };
    },
  },

  // VideqCom.java
  "videq.com": {
    takes(url) { return /^\/(?:d|e)\/([a-z0-9]{12})$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href.replace("/e/", "/d/"));
      let name = res.text.match(/<title>([^<]+)<\/title>/)?.[1];
      if (name && !/\.mp4$/i.test(name.trim())) name = name.trim() + ".mp4";
      const size = res.text.match(/d="M14 4l0 4l-6 0l0 -4"[^>]*\/><\/svg>([^<]+)<\/div>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const res = await pw.get(url.href.replace("/e/", "/d/"));
      c.checkRes(res, "videq.com");
      let name = c.clean(res.text.match(/<title>([^<]+)<\/title>/)?.[1]);
      if (name && !/\.mp4$/i.test(name)) name += ".mp4";
      const p1 = res.text.match(/'videq_iframe',\s*'(https:\/\/[^']+)'/)?.[1];
      const p2 = res.text.match(/'length',\s*'([a-f0-9]+)'/)?.[1];
      if (!p1 || !p2) throw pw.error(name ? "videq.com did not give a download link" : "videq.com did not answer as expected");
      const r1 = await pw.get(p1 + p2, { headers: { "sec-fetch-dest": "iframe", Referer: res.url } });
      const base = r1.text.match(/var baseURL\s*=\s*"(https:\/\/[^"]+)"/)?.[1];
      const path = r1.text.match(/var playerPath\s*=\s*'([^']+)';/)?.[1];
      if (!base || !path) throw pw.error("videq.com did not give a download link");
      const r2 = await pw.get(base + path, { headers: { Referer: r1.url } });
      let dl = r2.text.match(/"l",\s*"(https?:\/[^"]+)/)?.[1];
      if (!dl) {
        const key = r2.text.match(/objectKey: "([^"]+)/)?.[1];
        if (key) dl = `https://img.video-src.com/${key}`;
      }
      if (!dl) throw pw.error("videq.com did not give a download link");
      return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
    },
  },

  // VocarooCom.java
  "vocaroo.com": {
    takes(url) { return /^\/([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const dl = `https://media1.vocaroo.com/mp3/${id}`;
      const res = await pw.get(dl, { headersOnly: true, headers: { Referer: "https://vocaroo.com" } });
      const len = res.headers["content-length"] ? Number(res.headers["content-length"]) : null;
      return c.listRes(res, url.href, res.ok ? `${id}.mp3` : null, len);
    },
    async direct(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const dl = `https://media1.vocaroo.com/mp3/${id}`;
      const res = await pw.get(dl, { headersOnly: true, headers: { Referer: "https://vocaroo.com" } });
      c.checkRes(res, "vocaroo.com");
      if (!res.ok) throw pw.error("vocaroo.com did not answer as expected");
      return { url: dl, headers: { Referer: "https://vocaroo.com" }, connections: 1, name: `${id}.mp3` };
    },
  },

  // VolafileIo.java
  "volafile.org": {
    takes(url) { return /^\/(?:redir\/)?(?:get|download)\/[A-Za-z0-9_-]+\/[^/]+$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/<title>Download ([^<>"]+) - Volafile\.org Live Filesharing & Chat<\/title>/)?.[1] ??
        c.decode(url.path.split("/").pop());
      return c.listRes(res, url.href, name, null);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "volafile.org");
      const name = c.clean(res.text.match(/<title>Download ([^<>"]+) - Volafile\.org Live Filesharing & Chat<\/title>/)?.[1]);
      if (!name) throw pw.error("volafile.org did not answer as expected");
      pw.setCookie(res.url, "allow-download", "1");
      return { url: url.href, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // WikiFortioCom.java
  "wikifortio.com": {
    takes(url) { return /^\/(\d+)\/$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /doesn't exist or has expired and is no longer available<|>We are sorry but file '/i.test(res.text);
      const name = res.text.match(/class="filename">File name: <strong>([^<>"]*?)<\/strong>/)?.[1] ??
        res.text.match(/<input type="hidden" name="fileName" value="([^<>"]*?)"\/>/)?.[1];
      const size = res.text.match(/<td>Size:<\/td>[\t\n\r ]+<td>([^<>"]*?)&nbsp;<\/td>/)?.[1]?.replace(",", ".");
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/(\d+)\/$/)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "wikifortio.com", r => /doesn't exist or has expired and is no longer available<|>We are sorry but file '/i.test(r.text));
      if (/>Enter password/i.test(res.text)) throw pw.error("Password protected files are not supported on wikifortio.com");
      const name = c.clean(res.text.match(/class="filename">File name: <strong>([^<>"]*?)<\/strong>/)?.[1] ??
        res.text.match(/<input type="hidden" name="fileName" value="([^<>"]*?)"\/>/)?.[1]);
      if (!name) throw pw.error("wikifortio.com did not answer as expected");
      const r2 = await pw.post(res.url, [["act", "download"], ["fid", id], ["fileName", name]], { follow: false, headers: { Referer: res.url } });
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!loc) throw pw.error("wikifortio.com did not give a download link");
      return { url: loc, headers: { Referer: res.url }, connections: 2, name };
    },
  },

  // WyslijPlikPl.java
  "uploadfile.pl": {
    takes(url) { return /^\/pokaz\/(\d+)[^/]+\.html$/i.test(url.path); },
    async list(url) {
      pw.setCookie(url.href, "agreeCookies", "yes");
      pw.setCookie(url.href, "lang", "en");
      const res = await pw.get(url.href);
      const gone = res.gone || /class="error"|>\s*Nie ma takiej podstrony w serwisie/i.test(res.text);
      const name = res.text.match(/property="og:title" content="([^<>"]+)"/)?.[1] ?? res.text.match(/<h2>([^<>"]+)<\/h2>/)?.[1];
      const size = res.text.match(/>\s*(?:Rozmiar pliku|File size)\s*:\s*<\/div><div class="right">([^<>"]+)</i)?.[1] ??
        res.text.match(/(?:Rozmiar pliku|File size):\s*<\/td>\s*<td>([^<]+)<\/td>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      pw.setCookie(url.href, "agreeCookies", "yes");
      pw.setCookie(url.href, "lang", "en");
      let res = await pw.get(url.href);
      c.checkRes(res, "uploadfile.pl", r => /class="error"|>\s*Nie ma takiej podstrony w serwisie/i.test(r.text));
      const name = c.clean(res.text.match(/property="og:title" content="([^<>"]+)"/)?.[1] ?? res.text.match(/<h2>([^<>"]+)<\/h2>/)?.[1]);
      if (!name) throw pw.error("uploadfile.pl did not answer as expected");
      const form = pw.forms(res.text).find(f => c.hasField(f, "down_id"));
      if (form) res = await c.submitForm(form, res.url, { headers: { Referer: res.url } });
      return { url: res.url.replace("/pokaz/", "/pobierz/"), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // YourUploadCom.java
  "yourupload.com": {
    takes(url) {
      return /^\/(?:embed|watch)\/([A-Za-z0-9]+)$/i.test(url.path) ||
        (url.path.toLowerCase() === "/download" && /^\d+$/.test(url.query.file ?? ""));
    },
    async list(url) {
      const isFile = url.path.toLowerCase() === "/download";
      const id = isFile ? url.query.file : url.path.match(/^\/(?:embed|watch)\/([A-Za-z0-9]+)$/i)?.[1];
      const res = await pw.get(isFile ? url.href : `https://www.yourupload.com/watch/${id}`);
      const name = isFile
        ? res.text.match(/<h1>Download ([^<>"]+)<\/h1>/)?.[1]
        : res.text.match(/class="container"[^>]*>\s*<h1>([^<]+)<\/h1>/)?.[1];
      const size = res.text.match(/Size\s*<\/td>\s*<td>([^<]+)<\/td>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const isFile = url.path.toLowerCase() === "/download";
      const id = isFile ? url.query.file : url.path.match(/^\/(?:embed|watch)\/([A-Za-z0-9]+)$/i)?.[1];
      let res = await pw.get(isFile ? url.href : `https://www.yourupload.com/watch/${id}`);
      c.checkRes(res, "yourupload.com");
      const name = c.clean(isFile
        ? res.text.match(/<h1>Download ([^<>"]+)<\/h1>/)?.[1]
        : res.text.match(/class="container"[^>]*>\s*<h1>([^<]+)<\/h1>/)?.[1]);
      if (!isFile) {
        const next = res.text.match(/(\/download\?file=\d+)/)?.[1];
        if (!next) throw pw.error(name ? "yourupload.com did not give a download link" : "yourupload.com did not answer as expected");
        res = await pw.get(pw.url(next, res.url).href, { headers: { Referer: res.url } });
      }
      const dl = res.text.match(/data-url="(\/download\?[^"]+)/)?.[1];
      if (!dl) throw pw.error(name ? "yourupload.com did not give a download link" : "yourupload.com did not answer as expected");
      return { url: pw.url(c.clean(dl), res.url).href, headers: { Referer: res.url }, connections: 8, name };
    },
  },
};
