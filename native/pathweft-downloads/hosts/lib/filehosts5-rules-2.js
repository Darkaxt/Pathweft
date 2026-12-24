// Rules part 2 for filehosts5.js. After JDownloader's hoster plugins (https://jdownloader.org).

const c = use("filehosts1-common");

return {
  // ModTheSimsInfo.java
  "modthesims.info": {
    takes(url) { return url.path === "/getfile.php" && /^\d+$/.test(url.query?.file ?? ""); },
    async list(url) {
      const target = url.href.replace(url.host + "/", "modthesims.info/");
      const res = await pw.get(target, { headersOnly: true });
      const len = res.headers["content-length"] ? Number(res.headers["content-length"]) : null;
      const cd = res.headers["content-disposition"]?.match(/filename="?([^";]+)"?/i)?.[1];
      return c.listRes(res, url.href, cd, len);
    },
    async direct(url) {
      const target = url.href.replace(url.host + "/", "modthesims.info/");
      const res = await pw.get(target, { headersOnly: true });
      c.checkRes(res, "modthesims.info");
      if (!res.ok || /text\/html/i.test(res.headers["content-type"] ?? "")) throw pw.error("modthesims.info did not answer as expected");
      const cd = c.clean(res.headers["content-disposition"]?.match(/filename="?([^";]+)"?/i)?.[1]);
      return { url: target, headers: {}, connections: 5, name: cd };
    },
  },

  // StudfilesNet.java
  "studfiles.net": {
    takes(url) { return /^\/preview\/(\d+)\/?$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/var pageTitle\s*=\s*"([^<>"]+)";/)?.[1] ?? res.text.match(/property="og:title" content="([^"]+)"/)?.[1];
      let size = res.text.match(/>\s*Размер\s*:\s*<\/span>\s*<div class="details ">([^<>"]+)</i)?.[1];
      if (size) size = size.replace("Mб", "MB");
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const id = url.path.match(/^\/preview\/(\d+)\/?$/)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "studfiles.net");
      const name = c.clean(res.text.match(/var pageTitle\s*=\s*"([^<>"]+)";/)?.[1] ?? res.text.match(/property="og:title" content="([^"]+)"/)?.[1]);
      const r2 = await pw.get(`${pw.url(res.url).origin}/api/files.json.php?method=checkDownloadStatus&file_id=${id}`, { headers: { Referer: res.url } });
      const dl = c.parseJson(r2.text, "studfiles.net")?.download_url;
      if (!dl) throw pw.error(name ? "studfiles.net did not give a download link" : "studfiles.net did not answer as expected");
      return { url: String(dl), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // SubSceneCom.java
  "subscene.com": {
    takes(url) { return /^\/(?:subtitles\/[a-z0-9_-]+\/[a-z0-9_-]+\/\d+|[a-z0-9]+\/[a-z0-9-]+\/subtitle-\d+\.aspx)$/i.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || />Page Not Found</.test(res.text) || (/<li class="deleted">/.test(res.text) && !res.text.includes("mac"));
      let title = res.text.match(/<strong>Release info[^<>"]+<\/strong>([^"]*?)<\/li>/)?.[1] ?? res.text.match(/<span itemprop="name">([^<>"]*?)<\/span>/)?.[1];
      if (title) title = c.clean(title.replace(/<\/?div>/g, "").replace(/[\r\n\t]+/g, " ")) + ".zip";
      return c.listRes(res, url.href, title, null, () => gone);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "subscene.com", r => />Page Not Found</.test(r.text) || (/<li class="deleted">/.test(r.text) && !r.text.includes("mac")));
      let title = res.text.match(/<strong>Release info[^<>"]+<\/strong>([^"]*?)<\/li>/)?.[1] ?? res.text.match(/<span itemprop="name">([^<>"]*?)<\/span>/)?.[1];
      if (title) title = c.clean(title.replace(/<\/?div>/g, "").replace(/[\r\n\t]+/g, " ")) + ".zip";
      const dl = res.text.match(/"(\/subtitle\/download\?mac=[^<>"]*?)"/)?.[1] ??
        res.text.match(/class="download">\s*<a href="(\/subtitles?\/[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error(title ? "subscene.com did not give a download link" : "subscene.com did not answer as expected");
      return { url: pw.url(dl, res.url).href, headers: { Referer: res.url }, connections: 1, name: title };
    },
  },

  // SubsourceNet.java
  "subsource.net": {
    takes(url) { return /^\/subtitle\/[\w-]+\/[\w-]+\/\d+$/.test(url.path); },
    async list(url) {
      const m = url.path.match(/^\/subtitle\/([\w-]+)\/([\w-]+)\/(\d+)$/);
      const res = await pw.get(`https://api.subsource.net/v1/subtitle/${m[1]}/${m[2]}/${m[3]}`, {
        headers: { Origin: "https://subsource.net", Referer: "https://subsource.net/" },
      });
      if (res.gone || res.status === 404) return c.row(url.href, null, null, true);
      if (res.status >= 500 || res.status === 429) return c.row(url.href, null, null, false);
      const sub = (() => { try { return JSON.parse(res.text)?.subtitle; } catch { return null; } })();
      return c.row(url.href, `${m[1]}-${m[3]}.zip`, sub?.size > 0 ? Number(sub.size) : null, false);
    },
    async direct(url) {
      const m = url.path.match(/^\/subtitle\/([\w-]+)\/([\w-]+)\/(\d+)$/);
      const res = await pw.get(`https://api.subsource.net/v1/subtitle/${m[1]}/${m[2]}/${m[3]}`, {
        headers: { Origin: "https://subsource.net", Referer: "https://subsource.net/" },
      });
      if (res.status === 429) throw pw.retry(Number(res.headers["retry-after"] ?? 30), "Rate limit reached");
      c.checkRes(res, "subsource.net");
      const sub = c.parseJson(res.text, "subsource.net")?.subtitle;
      if (!sub?.download_token) throw pw.error("subsource.net did not give a download link");
      return { url: `https://api.subsource.net/v1/subtitle/download/${sub.download_token}`, headers: { Origin: "https://subsource.net", Referer: "https://subsource.net/" }, connections: 1, name: `${m[1]}-${m[3]}.zip` };
    },
  },

  // TurkcealtyaziOrg.java
  "turkcealtyazi.org": {
    takes(url) { return /^\/sub\/\d+\/[a-z0-9-]+\.html$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      let name = res.text.match(/<div class="portalust" id="altyazilar"><h5>([^<>"]*?)<\/h2>/)?.[1] ??
        res.text.match(/<div class="portalust">\s+<h1>([^<>"]*?)<span/)?.[1] ??
        url.path.match(/\/sub\/\d+\/([a-z0-9-]+)\.html$/)?.[1];
      if (name) name = c.clean(name) + ".rar";
      const size = res.text.match(/>Boyut:<\/div>\s+<div class="sub-right-container">([^<>"]*?)<\/div>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "turkcealtyazi.org");
      const form = pw.forms(res.text).find(f => (f.action ?? "").includes("/down.php"));
      if (!form) throw pw.error("turkcealtyazi.org did not answer as expected");
      const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
      const dl = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
      if (!dl) throw pw.error("turkcealtyazi.org did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 4, name: null };
    },
  },

  // VdiskWeiboCom.java
  "vdisk.weibo.com": {
    takes(url) { return /^\/s\/([A-Za-z0-9]+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const name = res.text.match(/id="page_down_filename" value="([^<>"]*?)"/)?.[1];
      const size = res.text.match(/class="btn_vdisk_size">([^<>"]*?)</)?.[1];
      return c.listRes(res, url.href, name, size ? size + "b" : null);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkRes(res, "vdisk.weibo.com");
      const raw = res.text.match(/fileDown\.init\((.*?)\);/s)?.[1];
      if (!raw) throw pw.error("vdisk.weibo.com did not answer as expected");
      const data = c.parseJson(raw, "vdisk.weibo.com");
      const dl = Array.isArray(data?.download_list) ? data.download_list[0] : null;
      if (!dl) throw pw.error("vdisk.weibo.com did not give a download link");
      const name = c.clean(res.text.match(/id="page_down_filename" value="([^<>"]*?)"/)?.[1] ?? data?.name);
      return { url: String(dl), headers: { Referer: res.url }, connections: 4, name };
    },
  },

  // XueqiupanCom.java
  "xueqiupan.com": {
    takes(url) { return /^\/file-(\d+)\.html$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href);
      const gone = res.gone || />\s*文件不存在或已删除/.test(res.text);
      const name = res.text.match(/<div class="span8">\s*<h1>([^<>"]+)<\/h1>/)?.[1];
      const size = res.text.match(/>文件大小：([^<>"]+)/)?.[1];
      return c.listRes(res, url.href, name, size ? size + "b" : null, () => gone);
    },
    async direct(url) {
      const id = url.path.match(/^\/file-(\d+)\.html$/)?.[1];
      const res = await pw.get(url.href);
      c.checkRes(res, "xueqiupan.com", r => />\s*文件不存在或已删除/.test(r.text));
      const name = c.clean(res.text.match(/<div class="span8">\s*<h1>([^<>"]+)<\/h1>/)?.[1]);
      const r2 = await pw.post(`${pw.url(res.url).origin}/ajax.php`, [["action", "load_down_addr1"], ["file_id", id]], {
        headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
      });
      const dl = r2.text.match(/"([^"]*dl\.php[^"]+)"/)?.[1] ??
        r2.text.match(/true\|<a href="([^<>"]+)/)?.[1] ??
        r2.text.match(/true\|(http[^<>"]+)/)?.[1];
      if (!dl) throw pw.error(name ? "xueqiupan.com did not give a download link" : "xueqiupan.com did not answer as expected");
      if (dl.includes("viptips.php")) throw pw.error("xueqiupan.com requires a VIP account for this file");
      return { url: pw.url(dl, res.url).href, headers: { Referer: res.url }, connections: 2, name };
    },
  },

  // ZopharNet.java
  "zophar.net": {
    takes(url) { return /^\/download_file\/(\d+)$/.test(url.path); },
    async list(url) {
      const res = await pw.get(url.href, { headersOnly: true });
      const len = res.headers["content-length"] ? Number(res.headers["content-length"]) : null;
      const cd = res.headers["content-disposition"]?.match(/filename="?([^";]+)"?/i)?.[1];
      return c.listRes(res, url.href, cd, len);
    },
    async direct(url) {
      const res = await pw.get(url.href, { headersOnly: true });
      c.checkRes(res, "zophar.net");
      if (!res.ok || /text\/html/i.test(res.headers["content-type"] ?? "")) throw pw.error("zophar.net did not answer as expected");
      const cd = c.clean(res.headers["content-disposition"]?.match(/filename="?([^";]+)"?/i)?.[1]);
      return { url: url.href, headers: {}, connections: 1, name: cd };
    },
  },

  // ResearchgateNet.java
  "researchgate.net": {
    takes(url) { return /^\/(?:publication\/\d+_[A-Za-z0-9_-]+|figure\/[A-Za-z0-9_-]+_\d+)$/.test(url.path); },
    async list(url) {
      const target = url.href.replace(/^http:\/\//i, "https://");
      const res = await pw.get(target);
      const name = res.text.match(/"fileName"\s*:\s*"([^"]+)"/)?.[1] ??
        res.text.match(/<title>\s*([^<>"].*?)\s*(?:\(PDF Download Available\)|\|\s*Download Scientific Diagram)?\s*<\/title>/)?.[1];
      const size = res.text.match(/"fileSize"\s*:\s*"([^"]+)"/)?.[1] ??
        res.text.match(/ile-list-item__meta-data-item"><span class="">(\d+[^<]+)<\/span>/)?.[1];
      return c.listRes(res, url.href, name, size);
    },
    async direct(url) {
      const target = url.href.replace(/^http:\/\//i, "https://");
      const res = await pw.get(target);
      if (res.status === 429) throw pw.retry(600, "Server error 429");
      c.checkRes(res, "researchgate.net");
      const isFig = /\/figure\//i.test(target);
      const dl = isFig
        ? res.text.match(/property\s*=\s*"og:image"\s*content\s*=\s*"(https?:\/\/.*?\.(?:png|jpe?g))"/)?.[1]
        : (res.text.match(/"downloadLink"\s*:\s*"([^"]+)"/)?.[1] ??
           res.text.match(/"citation_pdf_url"\s*content\s*=\s*"(https?:\/\/[^"]*?\.pdf)"/)?.[1] ??
           res.text.match(/js-lite-click" href="(https?:\/\/[^"]+)"/)?.[1]);
      if (!dl) {
        if (/=su_requestFulltext/.test(res.text)) throw pw.error("The full text has to be requested from the author");
        throw pw.error("researchgate.net did not answer as expected");
      }
      const name = c.clean(res.text.match(/"fileName"\s*:\s*"([^"]+)"/)?.[1]);
      return { url: dl.replace(/\\\//g, "/"), headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // MultCloudCom.java
  "multcloud.com": {
    takes(url) { return /^\/download\/[A-Z0-9-]+$/i.test(url.path) || url.path === "/action/share!downloadShare"; },
    async list(url) {
      if (url.path === "/action/share!downloadShare") {
        const name = url.query?.["drives.fileName"] ?? null;
        const size = url.query?.["drives.fileSize"] ?? null;
        return c.row(url.href, name, size ? pw.size(size) : null, false);
      }
      const fid = url.path.match(/^\/download\/(.+)$/)?.[1];
      const res = await pw.get(url.href.replace(/^http:\/\//i, "https://"));
      if (res.gone || /Sorry, the share has been canceled/.test(res.text)) return c.row(url.href, null, null, true);
      const r2 = await pw.post("https://multcloud.com/action/share!getRootDirectory", [["shareId", fid.toLowerCase()], ["sharePwd", ""]], {
        headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
      });
      if (r2.gone) return c.row(url.href, null, null, true);
      const data = (() => { try { return JSON.parse(r2.text); } catch { return null; } })();
      return c.row(url.href, c.clean(data?.name) ?? fid, null, false);
    },
    async direct(url) {
      if (url.path === "/action/share!downloadShare") {
        return { url: url.href.replace(/^http:\/\//i, "https://"), headers: {}, connections: 4, name: url.query?.["drives.fileName"] ?? null };
      }
      const fid = url.path.match(/^\/download\/(.+)$/)?.[1];
      const res = await pw.get(url.href.replace(/^http:\/\//i, "https://"));
      c.checkRes(res, "multcloud.com", r => /Sorry, the share has been canceled/.test(r.text));
      const r2 = await pw.post("https://multcloud.com/action/share!getRootDirectory", [["shareId", fid.toLowerCase()], ["sharePwd", ""]], {
        headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
      });
      c.checkRes(r2, "multcloud.com");
      const data = c.parseJson(r2.text, "multcloud.com");
      if (!data?.name || !data?.cloudType || !data?.tokenId || !data?.fileId) throw pw.error("multcloud.com did not give a download link");
      const dl = `https://multcloud.com/action/share!downloadShare?drives.cloudType=${encodeURIComponent(data.cloudType)}&drives.tokenId=${data.tokenId}&drives.fileId=${encodeURIComponent(data.fileId)}&drives.fileName=${encodeURIComponent(data.name)}&drives.fileSize=0&shareId=${fid.toLowerCase()}`;
      return { url: dl, headers: { Referer: res.url }, connections: 4, name: c.clean(data.name) };
    },
  },

  // TitulkyCom.java
  "titulky.com": {
    takes(url) { return url.path === "/idown.php" && /^\d+$/.test(url.query?.R ?? "") && /^\d+$/.test(url.query?.titulky ?? ""); },
    async list(url) {
      const id = url.query?.titulky;
      const res = await pw.get(url.href);
      return c.listRes(res, url.href, `${id}.srt`, null);
    },
    async direct(url) {
      const id = url.query?.titulky;
      const res = await pw.get(url.href);
      c.checkRes(res, "titulky.com");
      const form = pw.forms(res.text).find(f => f.name === "downform");
      const cap = res.text.match(/(\/captcha\/captcha\.php)/)?.[1];
      if (!form || !cap) throw pw.error("titulky.com did not answer as expected");
      const code = await pw.captcha({ kind: "image", image: pw.url(cap, res.url).href, page: res.url });
      c.setField(form, "downkod", code);
      const r2 = await c.submitForm(form, res.url, { headers: { Referer: res.url } });
      if (/\/captcha\/captcha\.php/.test(r2.text)) throw pw.error("Wrong CAPTCHA");
      if (/Tyto titulky jsou úplně nové/.test(r2.text)) throw pw.error("titulky.com requires a premium account for new subtitles");
      const dl = r2.text.match(/(\/idown\.php\?id=\d+)/)?.[1];
      if (!dl) throw pw.error("titulky.com did not give a download link");
      const wait = Number(r2.text.match(/CountDown\((\d{1,2})\)/)?.[1] ?? 0);
      if (wait > 0) await c.waitSeconds(wait, "titulky.com");
      return { url: pw.url(dl, r2.url).href, headers: { Referer: r2.url }, connections: 1, name: `${id}.srt` };
    },
  },
};
