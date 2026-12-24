// Rules 2 for filehosts4.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts1-common");

return {
  // MegawrzutaPl.java
  "megawrzuta.pl": {
    takes(url) { return /^\/(?:download\/[a-f0-9]{32}\.html|(?:[a-z]{2}\/)?[a-z0-9]{8,})$/i.test(url.path); },
    async list(url) {
      pw.setCookie(url.href, "popupConsent1", "true");
      const res = await pw.get(url.href);
      const gone = res.gone || /class="title-download-bold wow fadeIn"|>\s*Wrzuta, której szukasz, wygasła lub została usunięta/i.test(res.text);
      const name = res.text.match(/<span class="ml-2"[^>]*>([^<]+)<\/span>/)?.[1] ?? res.text.match(/<h1 class="h3">Pobierz - ([^<]+)<\/h1>/)?.[1];
      const size = res.text.match(/<span class="text-muted"[^>]*>(\d+[^<]+)<\/span>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      pw.setCookie(url.href, "popupConsent1", "true");
      const res = await pw.get(url.href);
      c.checkRes(res, "megawrzuta.pl", r => /class="title-download-bold wow fadeIn"|>\s*Wrzuta, której szukasz, wygasła lub została usunięta/i.test(r.text));
      const name = c.clean(res.text.match(/<span class="ml-2"[^>]*>([^<]+)<\/span>/)?.[1] ?? res.text.match(/<h1 class="h3">Pobierz - ([^<]+)<\/h1>/)?.[1]);
      const form = pw.forms(res.text)[0];
      if (!form) throw pw.error(name ? "megawrzuta.pl did not give a download link" : "megawrzuta.pl did not answer as expected");
      const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!loc) throw pw.error("megawrzuta.pl did not give a download link");
      return { url: loc, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // MoguwpCom.java
  "moguwp.com": {
    takes(url) { return /^\/file\/([a-zA-Z0-9-]+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /<title>PHPDisk 403<\/title>|document\.location\.href = '\.\/'/i.test(res.text);
      const name = res.text.match(/id="filename"[^>]*>([^<]+)</)?.[1];
      let size = res.text.match(/文件大小<\/span>\s*([^<]+)</)?.[1]?.trim();
      if (size && /[gkm]$/i.test(size)) size += "b";
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "moguwp.com", r => /<title>PHPDisk 403<\/title>|document\.location\.href = '\.\/'/i.test(r.text));
      const name = c.clean(res.text.match(/id="filename"[^>]*>([^<]+)</)?.[1]);
      const dl = res.text.match(/comm_link\s*:\s*'(http[^']+)'/)?.[1];
      if (!dl) throw pw.error(name ? "moguwp.com did not give a download link" : "moguwp.com did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // PichostBiz.java
  "pichost.biz": {
    takes(url) { return url.path === "/viewer.php" && !!url.query.id; },
    async list(url) {
      const res = await pw.get(url.href);
      const dl = res.text.match(/(\/img\/[^<>"']+)'/)?.[1];
      return c.listRes(res, url.href, dl ? url.query.id : null, null);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "pichost.biz");
      const dl = res.text.match(/(\/img\/[^<>"']+)'/)?.[1];
      if (!dl) throw pw.error("pichost.biz did not answer as expected");
      return { url: pw.url(c.clean(dl), res.url).href, headers: { Referer: res.url }, connections: 1, name: url.query.id };
    },
  },

  // PostimagesOrg.java
  "postimages.org": {
    takes(url) { return /^\/(?!gallery$)([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || res.status === 405) return c.row(url.href, null, null, true);
      let name = res.text.match(/class="imagename">([^<>"]+)<\//)?.[1];
      const info = res.text.match(/id="download"[^>]*title="\d+ x \d+ - ([A-Za-z]+) (\d+(?:\.\d{1,2})? [^"]+)"/);
      if (name && info?.[1] && !name.toLowerCase().endsWith("." + info[1].toLowerCase())) name += "." + info[1].toLowerCase();
      return c.listRes(res, url.href, name, info?.[2]);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      if (res.status === 405) throw pw.gone();
      c.checkRes(res, "postimages.org");
      let name = c.clean(res.text.match(/class="imagename">([^<>"]+)<\//)?.[1]);
      const info = res.text.match(/id="download"[^>]*title="\d+ x \d+ - ([A-Za-z]+) (\d+(?:\.\d{1,2})? [^"]+)"/);
      if (name && info?.[1] && !name.toLowerCase().endsWith("." + info[1].toLowerCase())) name += "." + info[1].toLowerCase();
      const dl = res.text.match(/(https?:\/\/[^<>"]+\?dl=1)"/)?.[1];
      if (!dl) throw pw.error(name ? "postimages.org did not give a download link" : "postimages.org did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 8, name };
    },
  },

  // PrzeklejOrg.java
  "easypaste.org": {
    takes(url) { return /^\/file\/[A-Za-z0-9]+$/.test(url.path); },
    async list(url) {
      const target = `https://easypaste.org${url.path}?lang=en`;
      let res = await pw.get(target);
      const js = res.text.match(/<script>location\.href="(https?:\/\/(?:www\.)?(?:przeklej\.org|easypaste\.org)\/file\/[^<>"]*?)"<\/script>/)?.[1];
      if (js) res = await pw.get(js);
      const gone = res.gone || />\s*file was removed\s*<|>File does not exist</i.test(res.text);
      const name = res.text.match(/"name":\s*"(.*?)"[,}]/)?.[1] ?? res.text.match(/<title>\s*([^<>"]*?)\s*-\s*file on (?:przeklej\.org|easypaste\.org)\s*<\/title>/)?.[1];
      const size = res.text.match(/"contentSize":\s*"(\d+)"[,}]/)?.[1];
      return c.listRes(res, url.href, name, size ? Number(size) : null, () => gone);
    },
    async direct(url) {
      const target = `https://easypaste.org${url.path}?lang=en`;
      let res = await pw.get(target);
      const js = res.text.match(/<script>location\.href="(https?:\/\/(?:www\.)?(?:przeklej\.org|easypaste\.org)\/file\/[^<>"]*?)"<\/script>/)?.[1];
      if (js) res = await pw.get(js);
      c.checkRes(res, "easypaste.org", r => />\s*file was removed\s*<|>File does not exist</i.test(r.text));
      const name = c.clean(res.text.match(/"name":\s*"(.*?)"[,}]/)?.[1] ?? res.text.match(/<title>\s*([^<>"]*?)\s*-\s*file on (?:przeklej\.org|easypaste\.org)\s*<\/title>/)?.[1]);
      const dl = res.text.match(/"(\/file\/download\/\w+.*?)"/i)?.[1];
      if (!dl) {
        if (/If you want to download this file on high speed, please send SMS/.test(res.text)) throw pw.error("easypaste.org requires a paid download for this file");
        throw pw.error(name ? "easypaste.org did not give a download link" : "easypaste.org did not answer as expected");
      }
      return { url: pw.url(dl + "&code=free", res.url).href, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // RGhostNet.java
  "rghost.net": {
    takes(url) { return url.path.length > 1; },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || res.status === 409 || />File is deleted/i.test(res.text);
      const name = res.text.match(/<title>([^<>"]+) — RGhost — file sharing<\/title>/)?.[1];
      const size = res.text.match(/<i class="nowrap">\(([^<>"]+)\)</)?.[1] ?? res.text.match(/([\d.]+ ?(?:KB|MB|GB))/i)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url, password) {
      let res = await pw.get(url.href);
      if (res.status === 409) throw pw.gone();
      c.checkRes(res, "rghost.net", r => />File is deleted/i.test(r.text));
      const name = c.clean(res.text.match(/<title>([^<>"]+) — RGhost — file sharing<\/title>/)?.[1]);
      let dl = res.text.match(/"([^"]*\/download\/[^<>"]*?)"/)?.[1];
      if (!dl && /id="password_field"/.test(res.text)) {
        const form = pw.forms(res.text).find(f => c.hasField(f, "password"));
        if (!form) throw pw.error("rghost.net did not give a download link");
        if (!password) throw pw.password();
        c.setField(form, "password", password);
        c.setField(form, "commit", "Get link");
        c.setField(form, "utf8", "✓");
        res = await c.submitForm(form, res.url, { headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url } });
        const unesc = res.text.replace(/\\/g, "");
        dl = unesc.match(/"([^"]*\/download\/[^<>"]*?)"/)?.[1];
        if (!dl && /id="password_field"/.test(unesc)) throw pw.password();
      }
      if (!dl) throw pw.error(name ? "rghost.net did not give a download link" : "rghost.net did not answer as expected");
      return { url: pw.url(dl, res.url).href, headers: { Referer: res.url }, connections: 8, name };
    },
  },

  // RufoxRu.java
  "rufox.ru": {
    takes(url) {
      return (/^(?:www\.)?files\.rufox\.ru$/i.test(url.host) && /^[a-z0-9]+$/i.test(url.query.k ?? "")) ||
        (/^video\.rufox\.ru$/i.test(url.host) && /^\/play\/\d+$/.test(url.path));
    },
    async list(url) {
      const target = /files\.rufox\.ru/i.test(url.host) && !url.href.includes("Act=byCategory")
        ? url.href.replace("?k", "?Act=byCategory&k") : url.href;
      const res = await pw.get(target);
      const isFiles = /files\.rufox\.ru/i.test(url.host);
      const gone = res.gone || (!isFiles && res.url.includes("/error/notfound"));
      let name = isFiles
        ? (res.text.match(/<h2 class="fileName">([^<>"]*?)<\/h2>/)?.[1] ?? res.text.match(/<title>Файлы :: скачать ([^<>"]*?) - RuFox<\/title>/)?.[1])
        : res.text.match(/itemprop="name">([^<>"]+)</)?.[1];
      if (!isFiles && name) name = c.clean(name) + ".mp4";
      let size = isFiles
        ? res.text.match(/<tr class="info">[\t\n\r ]+<td>&nbsp;<\/td>[\t\n\r ]+<td>([^<>"]*?)<\/td>/)?.[1]
        : res.text.match(/class="size_video">([^<>"]+)</)?.[1];
      if (size) size = c.clean(size).replace("Г", "G").replace("М", "M").replace(/[кК]/g, "k").replace(/[Бб]/g, "B");
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const isFiles = /files\.rufox\.ru/i.test(url.host);
      const target = isFiles && !url.href.includes("Act=byCategory") ? url.href.replace("?k", "?Act=byCategory&k") : url.href;
      const res = await pw.get(target);
      c.checkRes(res, "rufox.ru", r => !isFiles && r.url.includes("/error/notfound"));
      if (isFiles) {
        const name = c.clean(res.text.match(/<h2 class="fileName">([^<>"]*?)<\/h2>/)?.[1]);
        const dl = res.text.match(/"(\/download\/[a-z0-9]{32})"/)?.[1];
        if (!dl) throw pw.error(name ? "rufox.ru did not give a download link" : "rufox.ru did not answer as expected");
        return { url: `http://files.rufox.ru${dl}`, headers: { Referer: res.url }, connections: 1, name };
      }
      const name = c.clean(res.text.match(/itemprop="name">([^<>"]+)</)?.[1]);
      const cont = res.text.match(/"(https?:\/\/videos?\.rufox\.ru\/code\/[^<>"]+)"/)?.[1];
      if (!cont) throw pw.error(name ? "rufox.ru did not give a download link" : "rufox.ru did not answer as expected");
      const r2 = await pw.get(cont, { headers: { Referer: res.url } });
      const vid = r2.text.match(/video_([A-Za-z0-9]+)/)?.[1];
      if (!vid) throw pw.error("rufox.ru did not give a download link");
      return { url: `https://videos.rufox.ru/video/video_${vid}.mp4`, headers: { Referer: r2.url }, connections: 1, name: name ? `${name}.mp4` : null };
    },
  },

  // SendFileSu.java
  "sendfile.su": {
    takes(url) { return /^\/(\d+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || res.url === "http://sendfile.su/msg.php?error" || /Файл не найден\./.test(res.text);
      const name = res.text.match(/<td>Название<\/td>[\t\n\r ]+<td>([^<>"]*?)<\/td>/)?.[1];
      const size = res.text.match(/\((\d+B)\)/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/(\d+)$/)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "sendfile.su", r => r.url === "http://sendfile.su/msg.php?error" || /Файл не найден\./.test(r.text));
      const name = c.clean(res.text.match(/<td>Название<\/td>[\t\n\r ]+<td>([^<>"]*?)<\/td>/)?.[1]);
      const srv = res.text.match(/var server_id = (\d+);/)?.[1];
      if (!srv) throw pw.error(name ? "sendfile.su did not give a download link" : "sendfile.su did not answer as expected");
      const r2 = await pw.post("http://sendfile.su/get_download_link.php", [["file_id", id]], {
        headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
      });
      const tok = r2.text.trim();
      if (!tok || tok.length > 500) throw pw.error("sendfile.su did not give a download link");
      return { url: `http://s${srv}.sendfile.su/download/${id}/${tok}`, headers: { Referer: res.url }, connections: 3, name };
    },
  },

  // SfileMobi.java
  "sfile.mobi": {
    takes(url) { return /^\/(?!loads$)([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url.href, null, null, true);
      if (res.status >= 500 || !res.text.includes(`/download/${id}`)) return c.row(url.href, null, null, false);
      const name = res.text.match(/title\s*:\s*'Download ([^<>"']+)'/)?.[1] ?? res.text.match(/property="og:title" content="([^<>"]+)"/)?.[1];
      const size = res.text.match(/>\s*Download File\s*\(([^<>"]+)\)</)?.[1];
      return c.listRes(res, url.href, name, size, () => false);
    },
    async direct(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "sfile.mobi");
      const pre = res.text.match(new RegExp(`(/download/${id}[^"]+)`))?.[1];
      if (!pre) throw pw.error("sfile.mobi did not answer as expected");
      const name = c.clean(res.text.match(/title\s*:\s*'Download ([^<>"']+)'/)?.[1] ?? res.text.match(/property="og:title" content="([^<>"]+)"/)?.[1]);
      const r2 = await pw.get(pw.url(pre, res.url).href, { headers: { Referer: res.url } });
      let dl = r2.text.match(/(\/download\/\d+\/[^"]+)/)?.[1];
      if (!dl) throw pw.error("sfile.mobi did not give a download link");
      const k = r2.text.match(/'&k='\+'([a-f0-9]+)'/)?.[1];
      if (k) dl += `&k=${k}`;
      return { url: pw.url(dl, r2.url).href, headers: { Referer: r2.url }, connections: 8, name };
    },
  },

  // ShareGadgetCom.java
  "sharegadget.com": {
    takes(url) { return /^\/(\d+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || res.status === 400 || /file does not exist/i.test(res.text);
      const name = res.text.match(/class='download-link'>([^<]+)<\/a>/)?.[1];
      const size = res.text.match(/File size: (.*?)<\/p>/i)?.[1]?.replace(/,/g, ".");
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      if (res.status === 400) throw pw.gone();
      c.checkRes(res, "sharegadget.com", r => /file does not exist/i.test(r.text));
      const name = c.clean(res.text.match(/class='download-link'>([^<]+)<\/a>/)?.[1]);
      const dl = res.text.match(/<a href='(\/[^']+)'[^>]*class='download-link'/)?.[1] ?? res.text.match(/(\/file\/[^<>"']+)/)?.[1];
      if (!dl) throw pw.error(name ? "sharegadget.com did not give a download link" : "sharegadget.com did not answer as expected");
      return { url: pw.url(dl, res.url).href, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // SimFileShareNet.java
  "simfileshare.net": {
    takes(url) { return /^\/(?:download\/)?(\d+)\/?$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /couldn't find that file/i.test(res.text);
      const m = res.text.match(/<h3.*?>\s*(.*?)\s*\((.*?)\)\s*</);
      return c.listRes(res, url.href, m?.[1], m?.[2], () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "simfileshare.net", r => /couldn't find that file/i.test(r.text));
      const m = res.text.match(/<h3.*?>\s*(.*?)\s*\((.*?)\)\s*</);
      if (!m) throw pw.error("simfileshare.net did not answer as expected");
      return { url: url.href, headers: { Referer: url.href }, connections: 1, name: c.clean(m[1]) };
    },
  },

  // SnipboardIo.java
  "snipboard.io": {
    takes(url) { return /^\/([A-Za-z0-9]+)\.jpg$/i.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)\.jpg$/i)?.[1];
      const dl = `https://i.snipboard.io/${id}.jpg`;
      const res = await pw.get(dl, { headersOnly: true });
      const gone = res.gone || res.status === 403;
      const len = res.headers["content-length"] ? Number(res.headers["content-length"]) : null;
      return c.listRes(res, url.href, gone ? null : `${id}.jpg`, len, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)\.jpg$/i)?.[1];
      const dl = `https://i.snipboard.io/${id}.jpg`;
      const res = await pw.get(dl, { headersOnly: true });
      if (res.status === 403) throw pw.gone();
      c.checkRes(res, "snipboard.io");
      if (!String(res.headers["content-type"] ?? "").includes("image")) throw pw.error("snipboard.io did not answer as expected");
      return { url: dl, headers: { Referer: "https://snipboard.io/" }, connections: 1, name: `${id}.jpg` };
    },
  },

  // SugarSyncCom.java
  "sugarsync.com": {
    takes(url) { return /^\/pf\/(D[\d_]+)$/.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/pf\/(D[\d_]+)$/)?.[1];
      pw.setCookie(url.href, "lang", "en");
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url.href, null, null, true);
      const jsid = pw.cookie(res.url, "JSESSIONID");
      const sv = res.text.match(/id="someValuesId" value="([^<>"]+)"/)?.[1] ?? "";
      if (!jsid) return c.row(url.href, null, null, false);
      const dwr = await pw.post("https://www.sugarsync.com/dwr/call/plaincall/publicLinkPage.landingPagePublicLink.dwr", [
        ["callCount", "1"], ["page", `/pf/${id}`], ["httpSessionId", jsid], ["scriptSessionId", ""],
        ["c0-scriptName", "publicLinkPage"], ["c0-methodName", "landingPagePublicLink"], ["c0-id", "0"],
        ["c0-param0", "boolean:false"], ["c0-param1", "boolean:false"],
        ["c0-param2", `string:https%3A%2F%2Fwww.sugarsync.com%2Fpf%2F${id}`], ["c0-param3", `string:${sv}`], ["batchId", "0"],
      ], { headers: { Referer: res.url } });
      const gone = dwr.gone || /error_no_public"|error_msg"/.test(dwr.text);
      const name = dwr.text.match(/"jsonPublicFileName"\s*:\s*"([^"]+)"/)?.[1];
      const size = dwr.text.match(/"publicFileSize"\s*:\s*"([^"]+)"/)?.[1];
      return c.listRes(dwr, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/pf\/(D[\d_]+)$/)?.[1];
      pw.setCookie(url.href, "lang", "en");
      const res = await pw.get(url.href);
      c.checkRes(res, "sugarsync.com");
      const jsid = pw.cookie(res.url, "JSESSIONID");
      const sv = res.text.match(/id="someValuesId" value="([^<>"]+)"/)?.[1] ?? "";
      if (!jsid) throw pw.error("sugarsync.com did not answer as expected");
      const dwr = await pw.post("https://www.sugarsync.com/dwr/call/plaincall/publicLinkPage.landingPagePublicLink.dwr", [
        ["callCount", "1"], ["page", `/pf/${id}`], ["httpSessionId", jsid], ["scriptSessionId", ""],
        ["c0-scriptName", "publicLinkPage"], ["c0-methodName", "landingPagePublicLink"], ["c0-id", "0"],
        ["c0-param0", "boolean:false"], ["c0-param1", "boolean:false"],
        ["c0-param2", `string:https%3A%2F%2Fwww.sugarsync.com%2Fpf%2F${id}`], ["c0-param3", `string:${sv}`], ["batchId", "0"],
      ], { headers: { Referer: res.url } });
      c.checkRes(dwr, "sugarsync.com", r => /error_no_public"|error_msg"/.test(r.text));
      const name = c.clean(dwr.text.match(/"jsonPublicFileName"\s*:\s*"([^"]+)"/)?.[1]);
      const tok = dwr.text.match(/"token"\s*:\s*"([^"]+)"/)?.[1];
      if (!tok) throw pw.error("sugarsync.com did not give a download link");
      return { url: `https://www.sugarsync.com/pf/${id}?token=${encodeURIComponent(tok)}&customData=${encodeURIComponent(tok)}`, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // TempSh.java
  "temp.sh": {
    takes(url) { return /^\/([A-Za-z0-9]+)\/([^/?#]+)$/.test(url.path); },
    async list(url) {
      const name = url.path.match(/^\/[A-Za-z0-9]+\/([^/?#]+)$/)?.[1];
      const res = await pw.get(url.href);
      const size = res.text.match(/th>\s*File Size\s*<\/th><td>([^<]+)<\/td>/i)?.[1];
      return c.listRes(res, url.href, size ? decodeURIComponent(name) : null, size);
    },
    async direct(url) {
      const name = decodeURIComponent(url.path.match(/^\/[A-Za-z0-9]+\/([^/?#]+)$/)?.[1] ?? "");
      const res = await pw.get(url.href);
      c.checkRes(res, "temp.sh");
      const form = pw.forms(res.text).find(f => /Click here to download/i.test(f.html));
      if (!form) throw pw.error("temp.sh did not answer as expected");
      const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
      const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!loc) throw pw.error("temp.sh did not give a download link");
      return { url: loc, headers: { Referer: res.url }, connections: 1, name: name || null };
    },
  },

  // ThreeADiskCom.java
  "3adisk.com": {
    takes(url) { return /^\/down_\d+\.shtml$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || res.url.includes("/error.htm");
      const name = res.text.match(/class="downtb" title="([^<>"]*?)"/)?.[1];
      const size = res.text.match(/class="downtb".*?>([^<>]*?B(?:yte)?s?)</)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "3adisk.com", r => r.url.includes("/error.htm"));
      const name = c.clean(res.text.match(/class="downtb" title="([^<>"]*?)"/)?.[1]);
      const dl = res.text.match(/"(http:\/\/(?:www\.)?3adisk\.com\/mypane\.aspx\?[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error(name ? "3adisk.com did not give a download link" : "3adisk.com did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // Top4topIo.java
  "top4top.io": {
    takes(url) { return /^\/downloadf-([a-z0-9-]+)\.html$/i.test(url.path); },
    async list(url) {
      const id = url.path.match(/^\/downloadf-([a-z0-9-]+)\.html$/i)?.[1];
      const res = await pw.get(`https://top4top.io/downloadf-${id}.html`);
      const gone = res.gone || />\s*لم نتمكن من إيجاد الملف/i.test(res.text);
      let name = res.text.match(/class="title_page">([^<>"]+) \| تحميل<\/h1>/)?.[1];
      if (name) {
        const ext = id.includes("-") ? id.slice(id.lastIndexOf("-") + 1) : "zip";
        name = `${c.clean(name)}.${ext}`;
      }
      const size = res.text.match(/>حجم الملف<\/td>\s*<td class="tddata">([^<>"]+)<\/td>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/downloadf-([a-z0-9-]+)\.html$/i)?.[1];
      const res = await pw.get(`https://top4top.io/downloadf-${id}.html`);
      c.checkRes(res, "top4top.io", r => />\s*لم نتمكن من إيجاد الملف/i.test(r.text));
      let name = res.text.match(/class="title_page">([^<>"]+) \| تحميل<\/h1>/)?.[1];
      if (name) {
        const ext = id.includes("-") ? id.slice(id.lastIndexOf("-") + 1) : "zip";
        name = `${c.clean(name)}.${ext}`;
      }
      const form = pw.forms(res.text).find(f => f.action && /\/process\//.test(f.action));
      if (!form) throw pw.error(name ? "top4top.io did not give a download link" : "top4top.io did not answer as expected");
      const r2 = await c.submitForm(form, res.url, { headers: { Referer: res.url } });
      const dl = r2.text.match(/(https?:\/\/[^/]+\/f_[^<>"']+)/)?.[1];
      if (!dl) throw pw.error("top4top.io did not give a download link");
      return { url: dl, headers: { Referer: r2.url }, connections: 8, name };
    },
  },

  // TrainbitCom.java
  "trainbit.com": {
    takes(url) { return /^\/files\/(\d+)\/([^/]+)$/.test(url.path); },
    async list(url) {
      const name = decodeURIComponent(url.path.match(/^\/files\/\d+\/([^/]+)$/)?.[1] ?? "");
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*Desired file is removed|Desired folder owner account is disabled/i.test(res.text);
      const size = res.text.match(/span class="badge badge-success\s*mb-3">([^<>"]+)<\/span>/)?.[1] ??
        res.text.match(/for="filesize"[^>]*>([^<]+)</)?.[1];
      return c.listRes(res, url.href, size ? name : null, size, () => gone);
    },
    async direct(url) {
      const name = decodeURIComponent(url.path.match(/^\/files\/\d+\/([^/]+)$/)?.[1] ?? "");
      const res = await pw.get(url.href);
      c.checkRes(res, "trainbit.com", r => />\s*Desired file is removed|Desired folder owner account is disabled/i.test(r.text));
      const form = pw.forms(res.text).find(f => f.id === "form1") ?? pw.forms(res.text)[0];
      if (!form) throw pw.error("trainbit.com did not answer as expected");
      const r2 = await c.submitForm(form, res.url, { headers: { Referer: res.url } });
      const dl = r2.text.match(/"(https?[^<>"]*?)" id="downloadlink"/)?.[1] ??
        r2.text.match(/href="(https?[^<>"]*?)">Download<\/a>/)?.[1] ??
        r2.text.match(/"(https?:\/\/[^/]+\/files\/\d+\/[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error("trainbit.com did not give a download link");
      return { url: dl, headers: { Referer: r2.url }, connections: 8, name: name || null };
    },
  },

  // TransferSh.java
  "transfer.sh": {
    takes(url) { return /^\/([A-Za-z0-9]{5,})\/([^/]+)$/.test(url.path); },
    async list(url) {
      const name = decodeURIComponent(url.path.match(/^\/[A-Za-z0-9]{5,}\/([^/]+)$/)?.[1] ?? "");
      const res = await pw.get(url.href);
      const size = res.text.match(/size\s*:\s*<b>([0-9,]+)<\/b>\s*bytes/)?.[1];
      return c.listRes(res, url.href, size ? name : null, size ? Number(size.replace(/,/g, "")) : null);
    },
    async direct(url) {
      const name = decodeURIComponent(url.path.match(/^\/[A-Za-z0-9]{5,}\/([^/]+)$/)?.[1] ?? "");
      const res = await pw.get(url.href);
      c.checkRes(res, "transfer.sh");
      const dl = res.text.match(/href="(https?:\/\/[^"]+)"[^>]*>\s*download/i)?.[1];
      if (!dl) throw pw.error("transfer.sh did not answer as expected");
      return { url: dl, headers: { Referer: res.url }, connections: 4, name: name || null };
    },
  },
};
