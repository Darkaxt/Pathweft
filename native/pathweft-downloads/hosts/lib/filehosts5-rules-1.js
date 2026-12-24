// Rules part 1 for filehosts5.js. After JDownloader's hoster plugins (https://jdownloader.org).

const c = use("filehosts1-common");

return {
  // ApkmirrorCom.java
  "apkmirror.com": {
    takes(url) { return /^\/apk\/[^/]+\/[^/]+\/[^/]+\/[^/]+-download\/?$/.test(url.path); },
    async list(url) {
      const m = url.path.match(/^\/apk\/([^/]+\/[^/]+\/[^/]+\/[^/]+)-download\/?$/);
      const name = m ? m[1].replace(/-apk$/i, "").replace(/\//g, "_") + ".apk" : null;
      const res = await pw.get(url.href);
      const size = res.text.match(/\(([0-9,]+) bytes\)/)?.[1]?.replace(/,/g, "");
      return c.listRes(res, url.href, name, size ? Number(size) : null);
    },
    async direct(url) {
      const m = url.path.match(/^\/apk\/([^/]+\/[^/]+\/[^/]+\/[^/]+)-download\/?$/);
      const name = m ? m[1].replace(/-apk$/i, "").replace(/\//g, "_") + ".apk" : null;
      const res = await pw.get(url.href);
      c.checkRes(res, "apkmirror.com");
      const step1 = res.text.match(/"([^"]+\/download\/?\?key=[a-f0-9]+[^"]*)"/)?.[1];
      if (!step1) throw pw.error("apkmirror.com did not answer as expected");
      await c.waitSeconds(2, "apkmirror.com");
      const r2 = await pw.get(pw.url(step1, res.url).href, { headers: { Referer: res.url } });
      const dl = r2.text.match(/"([^"]+download\.php\?id=[^"]+)"/)?.[1];
      if (!dl) throw pw.error("apkmirror.com did not give a download link");
      return { url: pw.url(dl, r2.url).href, headers: { Referer: r2.url }, connections: 4, name };
    },
  },

  // CnetCom.java
  "cnet.com": {
    takes(url) { return /^download\.cnet\.com$/i.test(url.host) && /^\/[A-Za-z0-9_-]+\/[A-Za-z0-9_-]+-\d+\.html$/.test(url.path); },
    async list(url) {
      const m = url.path.match(/^\/([A-Za-z0-9_-]+)\/([A-Za-z0-9_-]+)-(\d+)\.html$/);
      const name = m ? `${m[1].replace(/-/g, " ").trim()} - ${m[2].replace(/-/g, " ").trim()}` : null;
      const res = await pw.get(url.href);
      const gone = res.gone || />Whoops! You broke the Internet!<|>No, really,\s+it looks like you clicked on a borked link/.test(res.text);
      return c.listRes(res, url.href, name, null, () => gone);
    },
    async direct(url) {
      let res = await pw.get(url.href);
      c.checkRes(res, "cnet.com", r => />Whoops! You broke the Internet!<|>No, really,\s+it looks like you clicked on a borked link/.test(r.text));
      const step1 = res.text.match(/(\/download\/[^/]+\/[\w-]+\.html)"/)?.[1];
      if (step1) res = await pw.get(pw.url(step1, res.url).href, { headers: { Referer: res.url } });
      const step2 = res.text.match(/https?:\/\/[^"'<> ]*internalDownload[^"'<> ]*/)?.[0];
      if (!step2) throw pw.error("cnet.com did not answer as expected");
      const r2 = await pw.get(step2, { headers: { Referer: res.url } });
      const dl = r2.text.match(/https?:\/\/[^"'<> ]*(?:internalDownload|download-launch)[^"'<> ]*token=[^"'<> ]*/i)?.[0];
      if (!dl) throw pw.error("cnet.com did not give a download link");
      return { url: dl, headers: { Referer: r2.url }, connections: 4, name: null };
    },
  },

  // CoolromCom.java
  "coolrom.com": {
    takes(url) { return /^\/roms\/[^/]+\/(\d+)\/[^/]+\.php$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || res.url.includes("removed.php");
      const name = res.text.match(/<b>\s*Dateiname:\s*<\/b>\s*([^<>"]+)<br>/)?.[1] ?? url.path.match(/\/([^/]+)\.php$/)?.[1];
      const size = res.text.match(/<b>\s*Dateigröße:\s*<\/b>([^<]+)</)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/roms\/[^/]+\/(\d+)\//)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "coolrom.com", r => r.url.includes("removed.php"));
      const name = c.clean(res.text.match(/<b>\s*Dateiname:\s*<\/b>\s*([^<>"]+)<br>/)?.[1] ?? url.path.match(/\/([^/]+)\.php$/)?.[1]);
      const r2 = await pw.get(`${pw.url(res.url).origin}/dlpop.php?id=${id}`, { headers: { Referer: res.url } });
      const dl = r2.text.match(/(https?:\/\/[^/]+\/dli?\/\d+\/[^<>"]+)/)?.[1];
      if (!dl) throw pw.error("coolrom.com did not answer as expected");
      return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
    },
  },

  // FivemodFileRu.java
  "5mod-file.ru": {
    takes(url) { return /^\/download\/file\/(\d+)\.php$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*Файл не найден/.test(res.text);
      const name = res.text.match(/href='[^']+\/([^/']+)' class='download'/)?.[1];
      const size = res.text.match(/download onclick="return about\(\);">Скачать[^<>]*?(\d+\.\d{1,2} [A-Za-z]{2,5})</)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "5mod-file.ru", r => />\s*Файл не найден/.test(r.text));
      const name = c.clean(res.text.match(/href='[^']+\/([^/']+)' class='download'/)?.[1]);
      const form = pw.forms(res.text).find(f => /\/index\.php/.test(f.action ?? "")) ?? pw.forms(res.text)[0];
      if (!form) throw pw.error(name ? "5mod-file.ru did not give a download link" : "5mod-file.ru did not answer as expected");
      const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
      const dl = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!dl) throw pw.error("5mod-file.ru did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // ForumXDADevelopersCom.java
  "forum.xda-developers.com": {
    takes(url) { return url.path === "/devdb/project/dl/" && /^\d+$/.test(url.query?.id ?? ""); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /This download file is not currently available/i.test(res.text);
      const name = res.text.match(/Filename\s*:\s*<\/label>\s*<div>\s*(.*?)\s*<\/div>/)?.[1];
      const size = res.text.match(/Size\s*:\s*<\/label>\s*<div>\s*([0-9.KBMTG]+)\s*<\/div>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      if (res.status === 403) throw pw.retry(600, "Download/Rate limit reached");
      c.checkRes(res, "forum.xda-developers.com", r => /This download file is not currently available/i.test(r.text));
      const name = c.clean(res.text.match(/Filename\s*:\s*<\/label>\s*<div>\s*(.*?)\s*<\/div>/)?.[1]);
      if (!name) throw pw.error("forum.xda-developers.com did not answer as expected");
      return { url: url.href + "&task=get", headers: { Referer: res.url, "Accept-Encoding": "identity" }, connections: 1, name };
    },
  },

  // FourPlayersDe.java
  "4players.de": {
    takes(url) { return /^\/4players\.php\/download_info\/Downloads\/Download\/(\d+)\/[^<>"]+\.html$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || /download_start\/Downloads\/Download\/\.html"/.test(res.text);
      const name = res.text.match(/class="infoval filename">([^<>"]*?)<\/div>/)?.[1];
      const size = res.text.match(/Dateigröße\s*:\s*<\/label>\s*<div[^>]*class="infoval"[^>]*>([^<>"]*?)<\/div>/i)?.[1]?.replace(",", ".");
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/\/Download\/(\d+)\//)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "4players.de", r => /download_start\/Downloads\/Download\/\.html"/.test(r.text));
      const name = c.clean(res.text.match(/class="infoval filename">([^<>"]*?)<\/div>/)?.[1]);
      if (!name) throw pw.error("4players.de did not answer as expected");
      return { url: `${pw.url(res.url).origin}/services/downloadmanager/download.php?action=start_now&DOWNLOADID=${id}`, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // FreetpOrg.java
  "freetp.org": {
    takes(url) { return /^\/getfile-(\d+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/Имя:<\/b><\/font>([^<>"]+)<br/)?.[1];
      const size = res.text.match(/Размер:<\/b><\/font>([^<>"]+)</)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const id = url.path.match(/^\/getfile-(\d+)$/)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "freetp.org");
      const name = c.clean(res.text.match(/Имя:<\/b><\/font>([^<>"]+)<br/)?.[1]);
      if (!name) throw pw.error("freetp.org did not answer as expected");
      return { url: `http://${pw.url(res.url).host}/engine/download.php?id=${id}&area=`, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // GamesReveurDe.java
  "games.reveur.de": {
    takes(url) { return /^\/(?:en|de)\/[A-Za-z0-9_/-]+\.html$/.test(url.path) && /\/single\/(\d+)\//i.test(url.path); },
    async list(url) {
      const id = url.path.match(/\/single\/(\d+)\//i)?.[1];
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*Download not available!\s*</.test(res.text);
      let name = res.text.match(/<div class="clear"><\/div>\s*<\/div>\s*<h2>([^<]+)<\/h2>/)?.[1] ??
        res.text.match(/<title>([^<>"]*?) zum Download<\/title>/)?.[1];
      if (name) name = `${c.clean(name)}_${id}.rar`;
      const size = res.text.match(/Downloadgröße: ([^<>"]*?)<\/td>/i)?.[1] ??
        res.text.match(/class="addon-info-right">\s*(\d+ (?:kB|mB|gB))\s*<\/div>/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/\/single\/(\d+)\//i)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "games.reveur.de", r => />\s*Download not available!\s*</.test(r.text));
      const dltype = res.text.match(/dlType = '([^<>"]*?)';/)?.[1];
      const gameid = res.text.match(/gameId = '(\d+)';/)?.[1];
      const gameshort = res.text.match(/gameShort = '([^<>"]*?)';/)?.[1];
      if (!dltype || !gameid || !gameshort) throw pw.error("games.reveur.de did not answer as expected");
      const hdr = { Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest", Referer: res.url };
      const origin = pw.url(res.url).origin;
      const vRes = await pw.post(`${origin}/includes/ajax/getDlValues.php`, "", { headers: hdr });
      const vData = c.parseJson(vRes.text, "games.reveur.de");
      if (vData?.value1 == null || vData?.value2 == null || !vData?.arithmethicSign) throw pw.error("games.reveur.de did not give a download link");
      const ans = await pw.captcha({ kind: "text", text: `${vData.value1} ${vData.arithmethicSign} ${vData.value2} = ?`, page: res.url });
      const cRes = await pw.post(`${origin}/includes/ajax/checkUserInput.php`, [["params", JSON.stringify({ val1: Number(vData.value1), val2: Number(vData.value2), result: ans })]], { headers: hdr });
      const ticket = c.parseJson(cRes.text, "games.reveur.de")?.ticket;
      if (!ticket) throw pw.error("Wrong CAPTCHA");
      const dl = `https://games.reveur.de/Download.php?intDlId=${id}&strDlType=${encodeURIComponent(dltype)}&strFileType=zip&intGameId=${gameid}&strGameShort=${encodeURIComponent(gameshort)}&strTicket=${encodeURIComponent(ticket)}`;
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: null };
    },
  },

  // GrooveSharingCom.java
  "groovesharing.com": {
    takes(url) { return url.path === "/" && /^[A-Z0-9]+$/i.test(url.query?.d ?? ""); },
    async list(url) {
      const target = url.href.replace("groovestreams.com/", "groovesharing.com/");
      const res = await pw.get(target);
      const gone = res.gone || res.url.includes("&code=DL_FileNotFound") || /Your requested file is not found|No file found/.test(res.text);
      const name = res.text.match(/class="remove-margin">([^<>"]*?)<\/h\d+>/)?.[1];
      const size = res.text.match(/\((\d+(?:\.\d+)? ?(?:KB|MB|GB))\)/)?.[1];
      return c.listRes(res, url.href, name, size, () => gone);
    },
    async direct(url) {
      const target = url.href.replace("groovestreams.com/", "groovesharing.com/");
      const res = await pw.get(target);
      c.checkRes(res, "groovesharing.com", r => r.url.includes("&code=DL_FileNotFound") || /Your requested file is not found|No file found/.test(r.text));
      const name = c.clean(res.text.match(/class="remove-margin">([^<>"]*?)<\/h\d+>/)?.[1]);
      if (!name) throw pw.error("groovesharing.com did not answer as expected");
      const r2 = await pw.post(target, [["downloadverify", "1"], ["d", "1"]], { headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url } });
      if (/Vous avez atteint la quantite maximum de bande passante permise|groovesharing\.com\/limitsfree\//.test(r2.text)) {
        throw pw.retry(600, "Bandwidth limit reached");
      }
      const dl = r2.text.match(/(https?:\/\/.{5,30}getfile\.php\?id=\d+[^<>"']*?)["']/)?.[1] ??
        r2.text.match(/(https?:\/\/[^/]+\/file\/[^<>"']+)["']/)?.[1];
      if (!dl) throw pw.error("groovesharing.com did not give a download link");
      const wait = Number(r2.text.match(/countdown\((\d+)\);/)?.[1] ?? 35);
      if (wait > 0) await c.waitSeconds(wait, "groovesharing.com");
      return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
    },
  },

  // HyperFileShareCom.java
  "hyperfileshare.com": {
    takes(url) { return /^\/d\/[a-f0-9]+$/i.test(url.path) || (url.path === "/download.php" && /^[a-f0-9]+$/i.test(url.query?.code ?? "")); },
    async list(url) {
      const res = await pw.get(url.href);
      if (/>\s*Servers Maintenance\s*</.test(res.text)) return c.row(url.href, null, null, false);
      const gone = res.gone || /Download URL is incorrect/.test(res.text);
      const name = res.text.match(/<title>Download (.*?)<\/title>/)?.[1] ?? res.text.match(/<span>Download(.*?)<\/span><\/div>/)?.[1];
      const size = res.text.match(/File size:.*?strong>(.*?)<\/strong>/)?.[1];
      return c.listRes(res, url.href, name, size ? size + "B" : null, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      if (/>\s*Servers Maintenance\s*</.test(res.text)) throw pw.retry(10800, "Server is in maintenance mode");
      c.checkRes(res, "hyperfileshare.com", r => /Download URL is incorrect/.test(r.text));
      const name = c.clean(res.text.match(/<title>Download (.*?)<\/title>/)?.[1] ?? res.text.match(/<span>Download(.*?)<\/span><\/div>/)?.[1]);
      const s1 = res.text.match(/href="(download\.php\?code=[a-f0-9]+&sid=[a-f0-9]+&s=\d)"/)?.[1];
      if (!s1) throw pw.error(name ? "hyperfileshare.com did not give a download link" : "hyperfileshare.com did not answer as expected");
      const r2 = await pw.get(`http://download.hyperfileshare.com/${s1}`, { headers: { Referer: res.url } });
      const s2 = r2.text.match(/href="(download\.php\?code=[a-f0-9]+&sid=[a-f0-9]+&s=\d)"/)?.[1];
      if (!s2) throw pw.error("hyperfileshare.com did not give a download link");
      return { url: `http://download.hyperfileshare.com/${s2}`, headers: { Referer: r2.url }, connections: 1, name };
    },
  },

  // IssuuCom.java
  "issuu.com": {
    takes(url) { return /^\/[a-z0-9_.-]+\/docs\/[a-z0-9_-]+$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(`https://issuu.com/oembed?format=json&url=${encodeURIComponent(url.href)}`);
      if (res.status !== 200) return c.row(url.href, null, null, res.gone || res.status === 404);
      const data = (() => { try { return JSON.parse(res.text); } catch { return null; } })();
      return c.row(url.href, data?.title ? `${c.clean(data.title)}.pdf` : null, null, false);
    },
    async direct(url) {
      const m = url.path.match(/^\/([a-z0-9_.-]+)\/docs\/([a-z0-9_-]+)$/i);
      const oembed = await pw.get(`https://issuu.com/oembed?format=json&url=${encodeURIComponent(url.href)}`);
      c.checkRes(oembed, "issuu.com");
      const meta = c.parseJson(oembed.text, "issuu.com");
      const name = meta?.title ? `${c.clean(meta.title)}.pdf` : null;
      const r2 = await pw.get(`https://issuu.com/call/document-page/document-download/${m[1]}/${m[2]}`, { headers: { Referer: url.href } });
      if (r2.status === 403) throw pw.error("Document is not downloadable");
      const data = c.parseJson(r2.text, "issuu.com");
      if (data?.message === "Download limit reached" || data?.code === 15) throw pw.retry(300, "Download limit reached");
      if (data?.message === "Document access denied") throw pw.error("This document is not downloadable");
      if (!data?.url) throw pw.error("issuu.com did not give a download link");
      await c.waitSeconds(3, "issuu.com");
      return { url: String(data.url), headers: { Referer: url.href }, connections: 4, name };
    },
  },

  // MicrosoftCom.java
  "microsoft.com": {
    takes(url) { return (/^download\.microsoft\.com$/i.test(url.host) && url.path.startsWith("/download/")) || /^download\.windowsupdate\.com$/i.test(url.host); },
    async list(url) {
      const res = await pw.get(url.href, { headersOnly: true });
      const len = res.headers["content-length"] ? Number(res.headers["content-length"]) : null;
      const name = decodeURIComponent(url.path.split("/").pop() || "");
      return c.listRes(res, url.href, res.ok ? name : null, len);
    },
    async direct(url) {
      const res = await pw.get(url.href, { headersOnly: true });
      c.checkRes(res, "microsoft.com");
      if (!res.ok || /text\/html/i.test(res.headers["content-type"] ?? "")) throw pw.error("microsoft.com did not answer as expected");
      return { url: url.href, headers: {}, connections: 4, name: decodeURIComponent(url.path.split("/").pop() || "") || null };
    },
  },
};
