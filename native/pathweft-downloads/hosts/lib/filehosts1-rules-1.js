// Rules for filehosts1.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts1-common");

return {
  // FileUploadDotnet.java
  "file-upload.net": {
    takes(url) {
      return /^\/(?:member\/)?download-\d+\/.+\.html$/i.test(url.path) ||
        /^\/(?:view-\d+\/.+\.html|member\/view_\d+_.+\.html)$/i.test(url.path) ||
        /^\/member\/data3\.php$/i.test(url.path);
    },
    async list(url) {
      const target = url.href.replace(/^https?:\/\/(?:en\.)?file-upload\.net/i, "https://www.file-upload.net");
      const res = await pw.get(target);
      if (/^\/(?:view-\d+|member\/view_)/i.test(url.path)) {
        const gone = res.gone || !res.url.includes("view") || /Datei existiert nicht auf unserem Server/i.test(res.text);
        const name = res.text.match(/<h1>Bildeigenschaften von "(.*?)"<\/h1>/)?.[1];
        const kb = res.text.match(/e:<\/b>\s*(.*?)\s*Kbyte/)?.[1];
        const size = kb && !isNaN(Number(kb.trim())) ? Math.round(Number(kb.trim())) * 1024 : null;
        return c.listRes(res, url.href, name, size, () => gone);
      }
      const gone = res.gone || />\s*Datei existiert nicht/i.test(res.text);
      const name = res.text.match(/<title>File-Upload\.net - ([^<>"]*?)<\/title>/)?.[1] ??
        res.text.match(/<h1 class='dateiname'>([^<>"]*?)<\/h1>/)?.[1];
      const size = res.text.match(/label>Dateigröße:<\/label><span>([^<>"]+)/)?.[1] ??
        res.text.match(/(\d+(?:\.\d+)? ?(?:B(?:ytes)?|KB|MB|GB))/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const target = url.href.replace(/^https?:\/\/(?:en\.)?file-upload\.net/i, "https://www.file-upload.net");
      const res = await pw.get(target);
      if (/^\/(?:view-\d+|member\/view_)/i.test(url.path)) {
        c.checkRes(res, "file-upload.net", r => !r.url.includes("view") || /Datei existiert nicht auf unserem Server/i.test(r.text));
        const name = c.clean(res.text.match(/<h1>Bildeigenschaften von "(.*?)"<\/h1>/)?.[1]);
        const dl = res.text.match(/<center>\s*<a href="(.*?)" rel="lightbox"/)?.[1];
        if (!dl) throw pw.error("file-upload.net did not give a download link");
        return { url: pw.url(dl, res.url)?.href ?? dl, headers: { Referer: res.url }, connections: 1, name };
      }
      c.checkRes(res, "file-upload.net", r => />\s*Datei existiert nicht/i.test(r.text));
      const name = c.clean(res.text.match(/<title>File-Upload\.net - ([^<>"]*?)<\/title>/)?.[1] ??
        res.text.match(/<h1 class='dateiname'>([^<>"]*?)<\/h1>/)?.[1]);
      let page = res;
      const dlbutton = res.text.match(/['"](\/downloadbutton\.php\?name=.*?)['"]/)?.[1];
      if (dlbutton) {
        page = await pw.get(pw.url(dlbutton, res.url).href, { headers: { Accept: "*/*", "X-Requested-With": "XMLHttpRequest", Referer: res.url } });
      }
      const form = pw.forms(page.text).find(f => f.action && /^https?:\/\/\w+\.file-upload\.net\/download(?:\d+)?\.php\?/i.test(f.action));
      if (!form) throw pw.error(name ? "file-upload.net did not give a download link" : "file-upload.net did not answer as expected");
      if (/g-recaptcha/.test(form.html)) {
        const key = form.html.match(/data-sitekey="([^<>"]+)"/)?.[1];
        if (!key) throw pw.error("file-upload.net uses a check that Pathweft cannot show");
        const tok = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: page.url, invisible: true });
        c.setField(form, "g-recaptcha-response", tok);
      }
      const r2 = await c.submitForm(form, page.url, { follow: false, headers: { Referer: page.url } });
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!loc) throw pw.error("file-upload.net did not give a download link");
      return { url: loc, headers: { Referer: page.url }, connections: 1, name };
    },
  },

  // ModsTo.java
  "mods.to": {
    takes(url) { return /^\/([A-Za-z0-9]{10,})$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/<h1 class="title-5"[^>]*>([^<]+)</)?.[1] ?? res.text.match(/<title>([^<]+)/)?.[1];
      const size = res.text.match(/<span class="text-1"[^>]*>([^<]+)<\/span>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const fid = url.path.match(/^\/([A-Za-z0-9]{10,})$/)?.[1];
      if (!fid) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkRes(res, "mods.to");
      const name = c.clean(res.text.match(/<h1 class="title-5"[^>]*>([^<]+)</)?.[1] ?? res.text.match(/<title>([^<]+)/)?.[1]);
      let hash = res.text.match(/name="hash" value="([^"]+)/)?.[1];
      if (!hash) throw pw.error(name ? "mods.to did not give a download link" : "mods.to did not answer as expected");
      const key = c.siteKey(res.text, "turnstile");
      if (!key) throw pw.error("mods.to did not give a download link");
      const tok = await pw.captcha({ kind: "turnstile", siteKey: key, page: res.url });
      let r = await pw.get(`${url.origin}/file/${fid}?cf-turnstile-response=${encodeURIComponent(tok)}&hash=${encodeURIComponent(hash)}`, { headers: { Referer: res.url } });
      hash = c.clean(r.text.match(/name="hash" value="([^"]+)/)?.[1]);
      if (!hash) throw pw.error("mods.to did not give a download link");
      r = await pw.get(`${url.origin}/file-download/${fid}?hash=${encodeURIComponent(hash)}`, { headers: { Referer: r.url } });
      hash = c.clean(r.text.match(/name="hash" value="([^"]+)/)?.[1]);
      if (!hash) throw pw.error("mods.to did not give a download link");
      r = await pw.get(`${url.origin}/start/${fid}?hash=${encodeURIComponent(hash)}`, { headers: { Referer: r.url } });
      const dl = c.clean(r.text.match(/<a\s*id="download-link"[^>]*href="(https:\/\/[^"]+)/)?.[1]);
      if (!dl) throw pw.error("mods.to did not give a download link");
      return { url: dl, headers: { Referer: r.url }, connections: 8, name };
    },
  },

  // TenFilesCom.java
  "tenfiles.com": {
    takes(url) { return /^\/file\/([a-z0-9]+)$/i.test(url.path); },
    async list(url) {
      pw.setCookie(url.href, "lang", "us");
      const res = await pw.get(url.href);
      const gone = res.gone || />404<|Attention! This file was removed|This file has been deleted from our server by user who uploaded it on the server/i.test(res.text);
      const name = res.text.match(/alt="file" \/>-->([^<>"]+)<\/td>/)?.[1];
      const size = res.text.match(/Size\s*<\/th>\s*<td>([^<>"]+)<\/td>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      pw.setCookie(url.href, "lang", "us");
      const res = await pw.get(url.href);
      c.checkRes(res, "tenfiles.com", r => />404<|Attention! This file was removed|This file has been deleted from our server by user who uploaded it on the server/i.test(r.text));
      const name = c.clean(res.text.match(/alt="file" \/>-->([^<>"]+)<\/td>/)?.[1]);
      if (!name && !/captcha/i.test(res.text)) throw pw.error("tenfiles.com did not answer as expected");
      const captchaKey = String(Math.floor(Math.random() * 100000000));
      const code = await pw.captcha({ kind: "image", image: `http://tenfiles.com/img/captcha.gif?x=${captchaKey}`, page: res.url });
      const r2 = await pw.post(res.url, [["download", ""], ["captcha_key", captchaKey], ["captcha", code]], { follow: false, headers: { Referer: res.url } });
      if (/All threads for IP/i.test(r2.text)) throw pw.retry(300, "Your IP is already downloading a file");
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!loc) throw pw.error("Wrong CAPTCHA");
      return { url: loc, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // ToplikPl.java
  "toplik.pl": {
    takes(url) { return /^\/([a-f0-9]{8})(?:\/([^/#?]+))?$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*Plik nie istnieje/i.test(res.text);
      const name = res.text.match(/<h4[^>]*>\s*([^<]+?)\s*<\/h4>/)?.[1];
      const size = res.text.match(/Rozmiar<\/span>\s*<span[^>]*>([^<]+)<\/span>/)?.[1]?.replace(",", ".");
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "toplik.pl", r => />\s*Plik nie istnieje/i.test(r.text));
      const name = c.clean(res.text.match(/<h4[^>]*>\s*([^<]+?)\s*<\/h4>/)?.[1]);
      const stream = res.text.match(/<source src="(https?:\/\/[^"]+)" type="video\/mp4"/)?.[1];
      if (stream) {
        return { url: stream.replace("?preview=1", "").replace("&preview=1", ""), headers: { Referer: res.url }, connections: 1, name };
      }
      const form = pw.forms(res.text).find(f => c.hasField(f, "csrf_token"));
      const key = res.text.match(/class="cf-turnstile"\s+data-sitekey="([^"]+)"/)?.[1];
      if (!form || !key) throw pw.error(name ? "toplik.pl did not give a download link" : "toplik.pl did not answer as expected");
      const tok = await pw.captcha({ kind: "turnstile", siteKey: key, page: res.url });
      c.setField(form, "cf-turnstile-response", tok);
      const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
      if (r2.status === 403 || r2.status === 404) throw pw.retry(3600, `Server error ${r2.status}`);
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!loc) throw pw.error("toplik.pl did not give a download link");
      return { url: loc, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // UploadCity.java
  "upload.city": {
    takes(url) { return /^\/([A-Za-z0-9]{10,})\/(?:file|preview)$/i.test(url.path); },
    async list(url) {
      pw.setCookie(url.href, "adb", "0");
      const target = url.href.replace(/\/preview$/i, "/file");
      const res = await pw.get(target);
      const name = res.text.match(/<span class="text-break h3">([^<]+)<\/span>/)?.[1];
      const size = res.text.match(/<span>\((\d+[^<]+)\)\s*<\/span>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const fid = url.path.match(/^\/([A-Za-z0-9]{10,})\/(?:file|preview)$/i)?.[1];
      if (!fid) throw pw.gone();
      pw.setCookie(url.href, "adb", "0");
      const target = url.href.replace(/\/preview$/i, "/file");
      const res = await pw.get(target);
      c.checkRes(res, "upload.city");
      const name = c.clean(res.text.match(/<span class="text-break h3">([^<]+)<\/span>/)?.[1]);
      const f1 = pw.forms(res.text).find(f => f.fields.some(([k, v]) => k === "method" && v === "free"));
      if (!f1) throw pw.error(name ? "upload.city did not give a download link" : "upload.city did not answer as expected");
      const r1 = await c.submitForm(f1, res.url, { headers: { Origin: url.origin, Referer: res.url } });
      const f2 = pw.forms(r1.text).find(f => f.id === "down_2Form");
      if (!f2) throw pw.error("upload.city did not give a download link");
      const key = c.siteKey(r1.text, "turnstile");
      if (key) {
        const tok = await pw.captcha({ kind: "turnstile", siteKey: key, page: r1.url });
        c.setField(f2, "cf-turnstile-response", tok);
      } else if (/cf-turnstile/i.test(r1.text)) {
        throw pw.error("upload.city uses a check that Pathweft cannot show");
      }
      const r2 = await c.submitForm(f2, r1.url, { headers: { Origin: url.origin, Referer: r1.url } });
      const csrf = r2.text.match(/name="csrf-token" content="([^"]+)"/)?.[1];
      if (!csrf) throw pw.error("upload.city did not give a download link");
      pw.setCookie(r2.url, "rqf", fid);
      const r3 = await pw.post(`${url.origin}/${fid}/file/generate`, [], {
        headers: { Origin: url.origin, "X-Csrf-Token": csrf, Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest", Referer: r2.url },
      });
      const data = c.parseJson(r3.text, "upload.city");
      if (data.error) throw pw.error(String(data.error));
      if (!data.download_link) throw pw.error("upload.city did not give a download link");
      return { url: String(data.download_link), headers: { Referer: r2.url }, connections: 1, name };
    },
  },

  // UploadcafeCom.java
  "uploadcafe.com": {
    takes(url) { return /^\/(?:download\/)?([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      pw.setCookie(url.href, "adb", "0");
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*File Not Found/i.test(res.text);
      if (gone || !/const fileId = (\d+);/.test(res.text)) return c.listRes(res, url.href, null, null, () => gone);
      const name = res.text.match(/File Name<\/div>\s*<div[^>]*title="([^"]+)/)?.[1] ??
        res.text.match(/<title>Uploadcafe - Download ([^<]+)<\/title>/)?.[1];
      const size = res.text.match(/Size<\/div>\s*<div[^>]*>([^<]+)<\/div>/)?.[1];
      return c.listRes(res, url.href, name, size, () => false);
    },
    async direct(url) {
      const fid = url.path.match(/^\/(?:download\/)?([A-Za-z0-9]+)$/)?.[1];
      if (!fid) throw pw.gone();
      pw.setCookie(url.href, "adb", "0");
      const res = await pw.get(url.href);
      c.checkRes(res, "uploadcafe.com", r => />\s*File Not Found/i.test(r.text));
      if (!/const fileId = (\d+);/.test(res.text)) throw pw.error("uploadcafe.com did not answer as expected");
      const name = c.clean(res.text.match(/File Name<\/div>\s*<div[^>]*title="([^"]+)/)?.[1] ??
        res.text.match(/<title>Uploadcafe - Download ([^<]+)<\/title>/)?.[1]);
      const csrf = res.text.match(/const csrfToken = "([^"]+)/)?.[1];
      const key = c.siteKey(res.text, "recaptcha2");
      if (!csrf || !key) throw pw.error("uploadcafe.com did not give a download link");
      const tok = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: res.url });
      const vr = await pw.post(`${url.origin}/download/${fid}/verify`, null, {
        json: { "cf-turnstile-response": tok, "g-recaptcha-response": tok, "h-captcha-response": tok },
        headers: { "x-csrf-token": csrf, Referer: res.url },
      });
      const vdata = c.parseJson(vr.text, "uploadcafe.com");
      if (vdata.success !== true) throw pw.error(vdata.message ? String(vdata.message) : "uploadcafe.com did not give a download link");
      const pr = await pw.get(`${url.origin}/download/${fid}/prepare`, { headers: { Referer: res.url } });
      const form = pw.forms(pr.text).find(f => f.id === "download-form");
      if (!form) throw pw.error("uploadcafe.com did not give a download link");
      const r2 = await c.submitForm(form, pr.url, { follow: false, headers: { Referer: pr.url } });
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!loc) throw pw.error("uploadcafe.com did not give a download link");
      return { url: loc, headers: { Referer: pr.url }, connections: 8, name };
    },
  },

  // UploaderJp.java
  "getuploader.com": {
    takes(url) { return /^u[a-z0-9]\.getuploader\.com$/i.test(url.host) && /^\/([a-z0-9\-_]+)\/download\/(\d+)$/i.test(url.path); },
    async list(url) {
      let res = await pw.get(url.href);
      const age = pw.forms(res.text).find(f => f.fields.some(([k, v]) => k === "q" && v === "age_confirmation"));
      if (age) res = await c.submitForm(age, res.url);
      const gone = res.gone || /404 File Not found<|Page not found/i.test(res.text);
      const name = res.text.match(/>\s*オリジナル<\/span><span class="right">([^<>"]*?)<\/span>/i)?.[1] ??
        res.text.match(/<th>オリジナル<\/th>[\t\n\r ]+<td>([^<>"]*?)<\/td>/)?.[1];
      const size = res.text.match(/>\s*ファイル<\/span><span class="right">download \(([^<>"]*?)\)<\/span>/i)?.[1] ??
        res.text.match(/<th>\s*容量<\/th>[\t\n\r ]+<td>([^<>"]*?)<\/td>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url, password) {
      let res = await pw.get(url.href);
      const age = pw.forms(res.text).find(f => f.fields.some(([k, v]) => k === "q" && v === "age_confirmation"));
      if (age) res = await c.submitForm(age, res.url);
      c.checkRes(res, "getuploader.com", r => /404 File Not found<|Page not found/i.test(r.text));
      const name = c.clean(res.text.match(/>\s*オリジナル<\/span><span class="right">([^<>"]*?)<\/span>/i)?.[1] ??
        res.text.match(/<th>オリジナル<\/th>[\t\n\r ]+<td>([^<>"]*?)<\/td>/)?.[1]);
      const pick = html => { const fs = pw.forms(html); return fs.find(f => f.name === "agree") ?? (fs.length === 1 ? fs[0] : null); };
      let form = pick(res.text);
      if (!form) throw pw.error(name ? "getuploader.com did not give a download link" : "getuploader.com did not answer as expected");
      if (c.hasField(form, "password")) {
        if (!password) throw pw.password();
        c.setField(form, "password", password);
        if (/g-recaptcha/.test(form.html)) {
          const key = c.siteKey(res.text, "recaptcha2");
          if (!key) throw pw.error("getuploader.com uses a check that Pathweft cannot show");
          c.setField(form, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: key, page: res.url }));
        }
        res = await c.submitForm(form, res.url, { headers: { Referer: res.url } });
        form = pick(res.text);
        if (form && c.hasField(form, "password")) throw pw.password();
        if (form) res = await c.submitForm(form, res.url, { headers: { Referer: res.url } });
      } else {
        if (/g-recaptcha/.test(form.html)) {
          const key = c.siteKey(res.text, "recaptcha2");
          if (!key) throw pw.error("getuploader.com uses a check that Pathweft cannot show");
          c.setField(form, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: key, page: res.url }));
        }
        res = await c.submitForm(form, res.url, { headers: { Referer: res.url } });
      }
      const dl = c.clean(res.text.match(/"(https?:\/\/d(?:ownload|l)(?:x|\d+)\.getuploader\.com\/[^<>"]*?)"/)?.[1]);
      if (!dl) throw pw.error("getuploader.com did not give a download link");
      await pw.wait(6, "getuploader.com");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // VexfileCom.java
  "vexfile.com": {
    takes(url) { return /^\/download\/([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/class="card-dt"[^>]*>\s*<h4>([^<]+)<\/h4>/)?.[1] ?? res.text.match(/title:\s*'([^'"]+)/)?.[1];
      const size = res.text.match(/class="file-size"[^>]*>\s*<[^>]*>\s*<\/i>([^<]+)/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "vexfile.com");
      const name = c.clean(res.text.match(/class="card-dt"[^>]*>\s*<h4>([^<]+)<\/h4>/)?.[1] ?? res.text.match(/title:\s*'([^'"]+)/)?.[1]);
      const cont = res.text.match(/href="([^"]+)"[^>]*class="generate-link blocked"/)?.[1];
      const fileId = res.text.match(/id="file_id" value="(\d+)"/)?.[1];
      const csrf = res.text.match(/'X-CSRF-TOKEN':\s*'([^"']+)/)?.[1];
      const key = c.siteKey(res.text, "turnstile");
      if (!cont || !fileId || !csrf || !key) throw pw.error(name ? "vexfile.com did not give a download link" : "vexfile.com did not answer as expected");
      const tok = await pw.captcha({ kind: "turnstile", siteKey: key, page: res.url });
      const vr = await pw.post(`${url.origin}/verify-cf-captcha`, null, {
        json: { file_id: fileId, token: tok },
        headers: { "X-CSRF-TOKEN": csrf, Referer: res.url },
      });
      const vdata = c.parseJson(vr.text, "vexfile.com");
      if (vdata.success === false) throw pw.error("Wrong CAPTCHA");
      const r2 = await pw.get(pw.url(cont, res.url).href, { headers: { Referer: res.url } });
      const dl = r2.text.match(/"(\/[^"]+)"[^>]*class="generate-link"/)?.[1];
      if (!dl) throw pw.error("vexfile.com did not give a download link");
      return { url: pw.url(dl, r2.url).href, headers: { Referer: r2.url }, connections: 8, name };
    },
  },

  // XupIn.java
  "xup.in": {
    takes(url) { return /^\/dl,(\d+)(?:\/([^/]+)\/?)?$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /Datei existiert nicht/i.test(res.text);
      const name = res.text.match(/<legend>.*?<.*?>Download:(.*?)<\/.*?>/)?.[1];
      const size = res.text.match(/File Size:(.*?)<\/li>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url, password) {
      const res = await pw.get(url.href);
      c.checkRes(res, "xup.in", r => /Datei existiert nicht/i.test(r.text));
      const name = c.clean(res.text.match(/<legend>.*?<.*?>Download:(.*?)<\/.*?>/)?.[1]);
      const form = pw.forms(res.text)[0];
      if (!form) throw pw.error(name ? "xup.in did not give a download link" : "xup.in did not answer as expected");
      if (c.hasField(form, "vpass")) {
        if (!password) throw pw.password();
        c.setField(form, "vpass", password);
      }
      if (c.hasField(form, "vchep")) {
        const host = url.host.replace(/^www\./i, "");
        const code = await pw.captcha({ kind: "image", image: `https://www0.${host}/captcha.php`, page: res.url });
        c.setField(form, "vchep", code);
      }
      const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (loc) return { url: loc, headers: { Referer: res.url }, connections: 1, name };
      if (r2.text.includes("richtige Passwort erneut ein")) throw pw.password();
      if (/>\s*Die Sicherheitsfrage wurde falsch eingegeben|\/captcha\.php"/.test(r2.text)) throw pw.error("Wrong CAPTCHA");
      throw pw.error("xup.in did not give a download link");
    },
  },

  // ZerofsLink.java
  "zerofs.link": {
    takes(url) { return /^\/f\/([a-zA-Z0-9]{16,})\/?$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/Name:\s*<\/b><\/span>([^<]+)</)?.[1];
      const size = res.text.match(/Size:\s*<\/b>\s*<\/span>([^<]+)<li>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "zerofs.link");
      const name = c.clean(res.text.match(/Name:\s*<\/b><\/span>([^<]+)</)?.[1]);
      const csrf = res.text.match(/"X-CSRFToken":\s*"([^"]+)/)?.[1];
      const key = c.siteKey(res.text, "turnstile");
      if (!csrf || !key) throw pw.error(name ? "zerofs.link did not give a download link" : "zerofs.link did not answer as expected");
      const tok = await pw.captcha({ kind: "turnstile", siteKey: key, page: res.url });
      const target = pw.url("download", res.url).href;
      const r2 = await pw.post(target, [["csrfmiddlewaretoken", csrf], ["cf-turnstile-response", tok], ["turnstile_token", tok]], {
        headers: { "x-csrftoken": csrf, "x-user-token": "", Referer: res.url },
      });
      const dl = r2.text.trim();
      if (!/^https?:\/\//i.test(dl)) throw pw.error("zerofs.link did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 8, name };
    },
  },

  // SevenTwoDjCom.java
  "72dj.com": {
    takes(url) { return /^\/(?:down|play)\/(\d+)\.htm$/i.test(url.path); },
    async list(url) {
      const fid = url.path.match(/^\/(?:down|play)\/(\d+)\.htm$/i)?.[1];
      if (!fid) throw pw.gone();
      let res = await pw.get(`http://www.72dj.com/play/${fid}.htm`);
      const secret = pw.cookie(res.url, "secret"), token = pw.cookie(res.url, "token");
      if (secret && /^\d+$/.test(secret) && token) {
        pw.setCookie(res.url, "r", String(Number(secret) - 100));
        pw.setCookie(res.url, "t", token);
        res = await pw.get(res.url);
      }
      const gone = res.gone || /<TITLE>\s*无法找到该页\s*<\/TITLE>/i.test(res.text);
      let title = res.text.match(/var p_n="([^"]+)/)?.[1] ??
        res.text.match(/<TITLE>下载湛江Dj小帅-([^<>"]*?)<\/TITLE>/i)?.[1] ??
        res.text.match(/<TITLE>([^<]*?)<\/TITLE>/i)?.[1];
      if (title) title = c.clean(title).replace(" - 72DJ舞曲网 www.72dj.com", "") + ".mp3";
      return c.listRes(res, url.href, title, null, () => gone);
    },
    async direct(url) {
      const fid = url.path.match(/^\/(?:down|play)\/(\d+)\.htm$/i)?.[1];
      if (!fid) throw pw.gone();
      let res = await pw.get(`http://www.72dj.com/play/${fid}.htm`);
      const secret = pw.cookie(res.url, "secret"), token = pw.cookie(res.url, "token");
      if (secret && /^\d+$/.test(secret) && token) {
        pw.setCookie(res.url, "r", String(Number(secret) - 100));
        pw.setCookie(res.url, "t", token);
        res = await pw.get(res.url);
      }
      c.checkRes(res, "72dj.com", r => /<TITLE>\s*无法找到该页\s*<\/TITLE>/i.test(r.text));
      let title = res.text.match(/var p_n="([^"]+)/)?.[1] ??
        res.text.match(/<TITLE>下载湛江Dj小帅-([^<>"]*?)<\/TITLE>/i)?.[1] ??
        res.text.match(/<TITLE>([^<]*?)<\/TITLE>/i)?.[1];
      const name = title ? c.clean(title).replace(" - 72DJ舞曲网 www.72dj.com", "") + ".mp3" : null;
      const streamPath = res.text.match(/danceFilePath="([^"]+)"/)?.[1];
      const streamUrl = streamPath ? `https://mp372dj.lianzhixiu.com:37373/m4adj/${streamPath}.m4a` : null;
      const d = await pw.get(`http://www.72dj.com/down/${fid}.htm`, { headers: { Referer: res.url } });
      let dl = d.text.match(/"(http:\/\/[^<>"]*?down_mp3[^<>"]*?)"/)?.[1];
      if (!dl) {
        const th = d.text.match(/var thunder_url= ""\+durl\+"([^<>"]*?)"/)?.[1];
        if (th) {
          pw.setCookie("http://72dj.com", "uuauth", "ok");
          const a = await pw.get("http://data.72dj.com/getuuauthcode/");
          const code = a.text.match(/UUAuthCode="(.*?)"/)?.[1];
          dl = `http://data.72dj.com/mp3/${c.clean(th)}${code ? "?" + code : ""}`;
        } else if (streamUrl) {
          dl = streamUrl;
        } else {
          throw pw.error(name ? "72dj.com requires an account for this file" : "72dj.com did not answer as expected");
        }
      }
      return { url: dl, headers: { Referer: d.url }, connections: 8, name };
    },
  },
};
