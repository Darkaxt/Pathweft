// Rules for filehosts2 small sites (<10 KB Java sources).
const c = use("filehosts2-common");

return {
  // HshopEristaMe.java
  "hshop.erista.me": {
    takes(url) {
      return /^\/(?:landing(?:\.html)?$|t\/\d+$)/i.test(url.path) &&
        (/^\/t\/(\d+)$/i.test(url.path) || /^\d+$/.test(url.query.id ?? ""));
    },
    async list(url) {
      const fid = url.path.match(/^\/t\/(\d+)$/i)?.[1] ?? url.query.id;
      const res = await pw.get(url.href);
      if (res.gone || />\s*Failed loading Title|class="err-container"/i.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const sizeStr = res.text.match(/<p>\s*Size\s*:\s*<span[^>]*>\s*([0-9.TGMKBi ]+)/)?.[1];
      const titleId = res.text.match(/<p>\s*Title\s*ID\s*:\s*<span[^>]*>\s*(.*?)\s*</)?.[1];
      const titleName = res.text.match(/<div\s*class\s*=\s*"title-name"\s*>\s*<h2[^>]*>\s*(.*?)\s*</)?.[1];
      const name = titleName ? `${titleId ? titleId.trim() + " " : ""}${pw.unescape(titleName).trim()}.cia` : null;
      const size = sizeStr ? pw.size(sizeStr) : null;
      if (!name && !size) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, name ?? `${fid}.cia`, size, false);
    },
    async direct(url) {
      const fid = url.path.match(/^\/t\/(\d+)$/i)?.[1] ?? url.query.id;
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || />\s*Failed loading Title|class="err-container"/i.test(res.text)) throw pw.gone();
      const titleId = res.text.match(/<p>\s*Title\s*ID\s*:\s*<span[^>]*>\s*(.*?)\s*</)?.[1];
      const titleName = res.text.match(/<div\s*class\s*=\s*"title-name"\s*>\s*<h2[^>]*>\s*(.*?)\s*</)?.[1];
      const name = titleName ? `${titleId ? titleId.trim() + " " : ""}${pw.unescape(titleName).trim()}.cia` : `${fid}.cia`;
      let body = res.text;
      const sk = res.text.match(/data-sitekey="([^"]+)/)?.[1];
      if (sk) {
        const token = await pw.captcha({ kind: "hcaptcha", siteKey: sk, page: res.url });
        const w = await pw.get(`${url.origin}/t/${fid}/download-widget?captcha_token=${encodeURIComponent(token)}`, { headers: { Referer: res.url } });
        c.checkStatus(w);
        body = w.text;
      } else if (/h-captcha|hcaptcha|g-recaptcha|cf-turnstile/i.test(res.text)) {
        throw pw.error("hshop.erista.me uses a check that Pathweft cannot show");
      }
      const dllink = body.match(new RegExp(`href\\s*=\\s*"(https?://download\\d+\\.erista\\.me/content/${fid}\\?token=[a-f0-9]+)"\\s*>\\s*Direct Download`))?.[1];
      if (!dllink) throw pw.error("hshop.erista.me did not give a download link");
      return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // FstoreBiz.java
  "fstore.biz": {
    takes(url) { return /^\/file\/[A-Z0-9]{12}$/.test(url.path); },
    async list(url) {
      const fid = url.path.match(/^\/file\/([A-Z0-9]{12})$/)?.[1];
      const page = `https://fstore.biz/file/${fid}`;
      const res = await pw.get(page);
      if (res.gone || res.status === 444) return c.listRow(page, null, null, true);
      if (res.status >= 500) return c.listRow(page, null, null, false);
      const m = res.text.match(/<title>\s*Download File ([^<>"]+)\s*\((\d+[^)]+)\)\s*<\/title>/);
      if (!m) return c.listRow(page, null, null, false);
      return c.listRow(page, pw.unescape(m[1]).trim(), pw.size(m[2]), false);
    },
    async direct(url) {
      const fid = url.path.match(/^\/file\/([A-Z0-9]{12})$/)?.[1];
      const page = `https://fstore.biz/file/${fid}`;
      const res = await pw.get(page);
      c.checkStatus(res);
      if (res.gone || res.status === 444) throw pw.gone();
      const m = res.text.match(/<title>\s*Download File ([^<>"]+)\s*\((\d+[^)]+)\)\s*<\/title>/);
      const name = m ? pw.unescape(m[1]).trim() : null;
      const forms = pw.forms(res.text);
      const form = forms.find(f => f.name === "F1") ?? forms[0];
      if (!form) throw pw.error("fstore.biz did not give a download link");
      const sk = c.siteKey(form.html) ?? c.siteKey(res.text);
      if (sk) {
        const token = await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url });
        c.setField(form, "g-recaptcha-response", token);
      } else if (/g-recaptcha|recaptcha|h-captcha|cf-turnstile/i.test(form.html)) {
        throw pw.error("fstore.biz uses a check that Pathweft cannot show");
      }
      const action = pw.url(form.action || res.url, res.url)?.href ?? res.url;
      const res2 = await pw.post(action, form.fields, { headers: { Referer: res.url } });
      c.checkStatus(res2);
      const jsVars = res2.text.match(/file_download\(([^)]+)\)/)?.[1];
      if (!jsVars) throw pw.error("fstore.biz did not give a download link");
      const parts = jsVars.replace(/[ ']/g, "").split(",");
      const dltoken = parts[parts.length - 1];
      const res3 = await pw.post(res2.url, { type: "file_download", ref: "", token: dltoken }, {
        headers: { Referer: res2.url, Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest" },
      });
      c.checkStatus(res3);
      let data; try { data = JSON.parse(res3.text); } catch { throw pw.error("fstore.biz did not give a download link"); }
      const dllink = typeof data?.msg === "string" && /^https?:\/\//i.test(data.msg) ? data.msg : null;
      if (!dllink) throw pw.error("fstore.biz did not give a download link");
      return { url: dllink, headers: { Referer: res2.url }, connections: 1, name };
    },
  },

  // HostUjeNet.java
  "hostuje.net": {
    takes(url) { return /^\/file\.php$/i.test(url.path) && /^[a-zA-Z0-9]+$/.test(url.query.id ?? ""); },
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || />\s*Podany plik nie został odnaleziony|>Podany plik został skasowany z powodu naruszania praw autorskich|404 Nie odnaleziono pliku/i.test(res.text)) {
        return c.listRow(url.href, null, null, true);
      }
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const fn = res.text.match(/name="name" value="([^<>"]*?)"/)?.[1];
      const fs = res.text.match(/<b>\s*Rozmiar\s*:\s*<\/b>\s*([^<>"]*?)\s*<br>/)?.[1];
      if (!fn && !fs) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(pw.unescape(fs)) : null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || />\s*Podany plik nie został odnaleziony|>Podany plik został skasowany z powodu naruszania praw autorskich|404 Nie odnaleziono pliku/i.test(res.text)) {
        throw pw.gone();
      }
      const fn = res.text.match(/name="name" value="([^<>"]*?)"/)?.[1];
      const name = fn ? pw.unescape(fn).trim() : null;
      const form = pw.forms(res.text).find(f => f.action && /file\.php/i.test(f.action));
      if (!form) throw pw.error("hostuje.net did not give a download link");
      if (/recaptcha/i.test(form.html)) {
        const sk = c.siteKey(form.html) ?? c.siteKey(res.text);
        if (!sk) throw pw.error("hostuje.net did not give a download link");
        const token = await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url });
        c.setField(form, "g-recaptcha-response", token);
      }
      const action = pw.url(form.action, res.url)?.href ?? res.url;
      const post = await pw.post(action, form.fields, { follow: false, headers: { Referer: res.url } });
      c.checkStatus(post);
      const loc = post.headers.location ? pw.url(post.headers.location, post.url)?.href : null;
      if (!loc) throw pw.error("hostuje.net did not give a download link");
      return { url: loc, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // GigabazaRu.java
  "gigabaza.ru": {
    takes(url) { return /^\/download\/\d+\.html$/i.test(url.path); },
    async list(url) {
      const fid = url.path.match(/^\/download\/(\d+)\.html$/i)?.[1];
      const res = await pw.get(url.href);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const title = res.text.match(/<h2>Страница скачивания ([^<]+)<\/h2>/)?.[1];
      if (!title) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${fid}_${pw.unescape(title).trim()}.zip`, null, false);
    },
    async direct(url) {
      const fid = url.path.match(/^\/download\/(\d+)\.html$/i)?.[1];
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const title = res.text.match(/<h2>Страница скачивания ([^<]+)<\/h2>/)?.[1];
      const name = title ? `${fid}_${pw.unescape(title).trim()}.zip` : `${fid}.zip`;
      const forms = pw.forms(res.text);
      const form = forms.find(f => c.getField(f, "submit") === "Скачать") ?? forms[0];
      if (!form) throw pw.error("gigabaza.ru did not give a download link");
      if (c.getField(form, "submit") === null) c.setField(form, "submit", "Скачать");
      if (c.getField(form, "doc_type") === null && res.text.includes("doc_type")) c.setField(form, "doc_type", "docx");
      if (/g-recaptcha|recaptcha/i.test(form.html)) {
        const sk = c.siteKey(form.html) ?? c.siteKey(res.text);
        if (!sk) throw pw.error("gigabaza.ru uses a check that Pathweft cannot show");
        const token = await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url, invisible: true });
        c.setField(form, "g-recaptcha-response", token);
      }
      const action = pw.url(form.action || res.url, res.url)?.href ?? res.url;
      const post = await pw.post(action, form.fields, { follow: false, headers: { Referer: res.url } });
      c.checkStatus(post);
      if (/>\s*Ошибка скачивания по рекапче/.test(post.text)) throw pw.retry(60, "reCaptcha download error");
      const loc = post.headers.location ? pw.url(post.headers.location, post.url)?.href : null;
      if (!loc) throw pw.error("gigabaza.ru did not give a download link");
      return { url: loc, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // FileHorseCom.java
  "filehorse.com": {
    takes(url) { return /^\/download-[a-z0-9-]+\/(?:\d+\/)?$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || />404 Error - Page Not Found<|>Page Not Found/.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const fn = res.text.match(/<title>([^<>"]*?)<\/title>/)?.[1];
      let fs = res.text.match(/id="btn_file_size">\(([^<>"]*?)\)<\/span>/)?.[1]
        ?? res.text.match(/>File size \/ license:<\/p><p>(\d+(?:\.\d+)? [A-Za-z]{1,5})/)?.[1]
        ?? res.text.match(/Download<\/span><\/a><p>\(([^<>"]*?)\) Safe/)?.[1];
      if (!fs) {
        const side = res.text.match(/<div id="sidebar">([\s\S]*?)<!-- AddThis Button BEGIN -->/)?.[1];
        fs = side?.match(/(\d+(?:\.\d{1,2})? (?:B|b|MB|KB|GB))/)?.[1];
      }
      if (!fn && !res.text.includes('"main_down_link"')) return c.listRow(url.href, null, null, false);
      const slug = url.path.match(/^\/download-([a-z0-9-]+)\//i)?.[1];
      return c.listRow(url.href, `${pw.unescape((fn ?? slug).trim())}.exe`, fs ? pw.size(fs) : null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || />404 Error - Page Not Found<|>Page Not Found/.test(res.text)) throw pw.gone();
      const fn = res.text.match(/<title>([^<>"]*?)<\/title>/)?.[1];
      const name = fn ? `${pw.unescape(fn.trim())}.exe` : null;
      const dlPage = await pw.get(url.href.replace(/\/?$/, "/download/"), { headers: { Referer: res.url } });
      c.checkStatus(dlPage);
      let dllink = dlPage.text.match(/http-equiv="refresh" content="\d+; url=(https?:\/\/[^<>"]*?)"/i)?.[1]
        ?? dlPage.text.match(/"(https?:\/\/(?:www\.)?filehorse\.com\/download\/file\/[^<>"]*?)"/)?.[1]
        ?? dlPage.text.match(/If it doesn't\s*<a href="(https?:\/\/[^<>"]*?)"/)?.[1];
      if (!dllink) {
        const form = pw.forms(dlPage.text).find(f => f.fields.some(p => /Download Now/i.test(p[1])));
        if (form) {
          if (/google\.com\/recaptcha\//i.test(form.html)) {
            const sk = c.siteKey(form.html) ?? c.siteKey(dlPage.text);
            if (!sk) throw pw.error("filehorse.com uses a check that Pathweft cannot show");
            c.setField(form, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: dlPage.url }));
          }
          const action = pw.url(form.action || dlPage.url, dlPage.url)?.href ?? dlPage.url;
          const post = await pw.post(action, form.fields, { headers: { Referer: dlPage.url } });
          c.checkStatus(post);
          dllink = post.text.match(/<a href="(https?:\/\/(?:\w+\.)?filehorse\.com\/download\/file\/[^"]+)/)?.[1];
          if (!dllink && !post.text.includes('id="download_url"')) throw pw.error("Only downloadable via browser / external website");
        }
      }
      if (!dllink) throw pw.error("filehorse.com did not give a download link");
      return { url: pw.unescape(dllink.trim()), headers: { Referer: dlPage.url }, connections: 1, name };
    },
  },
};
