// What single video sites on XFileSharing do differently, by their first domain. After JDownloader's hoster plugins (https://jdownloader.org).

const QUALITY = { l: 20, n: 40, h: 60, o: 80, x: 100 };

function cleanName(s) {
  const t = s ? pw.unescape(s).trim() : "";
  return t || null;
}

function rot13(s) {
  return s.replace(/[a-zA-Z]/g, c => {
    const base = c <= "Z" ? 65 : 97;
    return String.fromCharCode(((c.charCodeAt(0) - base + 13) % 26) + base);
  });
}

function b64Decode(s) {
  const chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
  const str = String(s).replace(/[^A-Za-z0-9+/]/g, "");
  let out = "", buf = 0, bits = 0;
  for (let i = 0; i < str.length; i++) {
    buf = (buf << 6) | chars.indexOf(str[i]);
    bits += 6;
    if (bits >= 8) { bits -= 8; out += String.fromCharCode((buf >> bits) & 255); }
  }
  return out;
}

return {
  "abstream.to": {
    scanInfo(html, url, id, base) {
      const m = html.match(/<h1[^<]*class="h5"[^>]*>([^<]+)<\/h1>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
  },

  "ani-stream.com": {
    embed: true,
    scanInfo(html, url, id, base) {
      const name = html.match(new RegExp(`${id}">([^<>"]+)</a>`, "i"))?.[1];
      const sz = html.match(/\((\d+ byte)\)/i)?.[1];
      return { name: cleanName(name) ?? base.name, size: sz ? pw.size(sz + "s") : base.size };
    },
    isOffline(res, base) {
      return />\s*File deleted|>\s*This file is not available anymore/i.test(res.text ?? "") || base(res);
    },
    videoLink(src) {
      const b64 = src.match(/src\s*=\s*"data:text\/javascript;base64,([^"]+)/i)?.[1];
      if (!b64) return null;
      try {
        const json = b64Decode(b64).match(/(\{[\s\S]+\})/)?.[1];
        const sources = JSON.parse(json)?.playlist?.[0]?.sources ?? [];
        let best = null, bestQ = -1, hls = null;
        for (const s of sources) {
          if (!s?.src) continue;
          if (/\.m3u8/i.test(s.src)) hls = s.src;
          else if (Number(s.res ?? 0) > bestQ) { bestQ = Number(s.res ?? 0); best = s.src; }
        }
        return best ?? hls;
      } catch { return null; }
    },
  },

  "bigwarp.pro": {
    isOffline(res, base) {
      const t = res.text ?? "";
      return />\s*File is no longer available/i.test(t) || /name="file_code" value=""/i.test(t) || base(res);
    },
    scanInfo(html, url, id, base) {
      const m = html.match(/<th colspan=2>Download ([^<]+)<\/th>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
  },

  "cloudvideo.tv": {
    embed: true,
    isOffline(res, base) {
      return /class="error-title">\s*404|>\s*You may have mistyped the address/i.test(res.text ?? "") || base(res);
    },
    checkErrors(res, base) {
      if (/>\s*Index page here/i.test(res.text ?? "")) throw pw.retry(300, "Video is still being encoded or broken");
      base(res);
    },
  },

  "darkibox.com": {
    scanInfo(html, url, id, base) {
      const m = html.match(/<h3 [^>]*>\s*Download\s*([^<]*?)\s*<\/h\d+>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
    checkErrors(res, base) {
      base(res);
      if (/>\s*You are not able to download Files/i.test(res.text ?? "")) throw pw.error("You are not able to download files");
    },
    regexWaittime(html, base) {
      return html.match(/>\s*(\d+)\s*<\/span>\s*seconds\s*<\/span>/i)?.[1] ?? base(html);
    },
  },

  "dood.re": {
    noReport: true,
    fuid(url) {
      return url.path.match(/^\/(?:e|d)\/([a-z0-9]+)$/i)?.[1] ?? null;
    },
    isOffline(res) {
      const t = res.text ?? "";
      if (res.gone) return true;
      if (/<iframe src="\/e\/"/i.test(t)) return !/minimalUserResponseInMiliseconds\s*=|'\/cptr\/.*?'/i.test(t);
      if (/<h1>\s*Oops! Sorry\s*<\/h1>\s*<p>\s*File you are looking for is not found/i.test(t)) return true;
      if (/<title>\s*Video not found\s*\|\s*DoodStream\s*<\/title>/i.test(t)) return true;
      if (/<h1>\s*Not Found\s*<\/h1>\s*<p>\s*video you are looking for is not found/i.test(t) && !/<\/video>/i.test(t)) return true;
      return false;
    },
    scanInfo(html, url, id, base) {
      let name = html.match(/<meta name\s*=\s*"og:title"[^>]*content\s*=\s*"([^<>"]+)"\s*>/i)?.[1]
        ?? html.match(/videoInfo\s*:\s*\{\s*title\s*:\s*"(.*?)"/i)?.[1]
        ?? html.match(/<title>\s*([^<>"]*?)<\/title>/i)?.[1]
        ?? base.name;
      if (name) name = cleanName(name)?.replace(/\s*-\s*DoodStream(?:\.com)?\s*$/i, "").replace(/ - PoopHD$/i, "") ?? null;
      const sz = html.match(/class\s*=\s*"size">.*?<\/i>\s*([^<>"]+)\s*</i)?.[1];
      return { name, size: sz ? pw.size(sz) : base.size };
    },
    async direct(url) {
      const id = url.path.match(/^\/(?:e|d)\/([a-z0-9]+)$/i)?.[1];
      if (!id) throw pw.gone();
      let res = await pw.get(url.href);
      if (this.isOffline(res)) throw pw.gone();
      const info = this.scanInfo(res.text, url, id, { name: null, size: null });
      if (/^\/d\//i.test(url.path)) {
        const iframe = res.text.match(/<iframe[^>]*src="(\/e\/[a-z0-9]+)"/i)?.[1];
        if (!iframe) throw pw.error("dood.re did not give a download link");
        res = await pw.get(pw.url(iframe, res.url).href, { headers: { Referer: res.url } });
      }
      const capUrl = res.text.match(/\$\.get\("(\/[^"]+op=validate&gc_response=)/i)?.[1];
      if (capUrl) {
        const siteKey = res.text.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
        if (!siteKey) throw pw.error("dood.re CAPTCHA site key not found");
        const token = await pw.captcha({ kind: "recaptcha2", siteKey, page: res.url });
        await pw.get(pw.url(capUrl + encodeURIComponent(token), res.url).href, { headers: { Referer: res.url } });
        res = await pw.get(res.url);
      }
      const pass = res.text.match(/'(\/pass_md5\/[^<>"']+)'/i)?.[1];
      const tok = res.text.match(/&token=([a-z0-9]+)/i)?.[1];
      if (!pass || !tok) throw pw.error("dood.re did not give a download link");
      const pr = await pw.get(pw.url(pass, res.url).href, { headers: { Referer: res.url, "X-Requested-With": "XMLHttpRequest" } });
      const baseUrl = String(pr.text ?? "").trim();
      if (!/^https?:\/\//i.test(baseUrl)) throw pw.error("dood.re did not give a download link");
      return { url: `${baseUrl}?token=${tok}&expiry=${Date.now()}`, headers: { Referer: res.url }, connections: 2, name: info.name };
    },
  },

  "filemoon.sx": {
    noReport: true,
    fuid(url) {
      return url.path.match(/^\/(?:e|d)\/([a-z0-9]+)/i)?.[1] ?? null;
    },
    isOffline(res, base) {
      return /<h1>\s*Page not found|class="error e404"/i.test(res.text ?? "") || base(res);
    },
    scanInfo(html, url, id, base) {
      const m = html.match(/<h3[^>]*>([^<]+)<\/h3>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
    checkErrors(res, base) {
      base(res);
      const t = res.text ?? "";
      if (/>\s*This video cannot be watched under this domain/i.test(t)) throw pw.error("Custom referer needed to download this item");
      if (/>\s*This video is not available in your country/i.test(t)) throw pw.error("GEO-blocked");
    },
    getDllink(html, currentUrl, base) {
      return html.match(/>\s*Your download link\s*<\/div>\s*<a href="(https?:\/\/[^"]+)/i)?.[1] ?? base(html);
    },
    async direct(url) {
      const id = this.fuid(url);
      if (!id) throw pw.gone();
      let res = await pw.get(url.href);
      if (this.isOffline(res, () => res.gone)) throw pw.gone();
      this.checkErrors(res, () => {});
      const info = this.scanInfo(res.text, url, id, { name: null, size: null });
      if (!res.url.includes(`/download/${id}`)) {
        if (!res.url.includes(`/d/${id}`)) res = await pw.get(`${url.origin}/d/${id}`, { headers: { Referer: res.url } });
        const step = res.text.match(new RegExp(`/download/${id}`, "i"))?.[0];
        if (!step) throw pw.error("Uploader has disabled downloads for this file and stream is DRM protected");
        res = await pw.get(`${url.origin}${step}`, { headers: { Referer: res.url } });
      }
      const token = await pw.captcha({ kind: "recaptcha2", siteKey: "6LdiBGAgAAAAAIQm_arJfGYrzjUNP_TCwkvPlv8k", page: res.url });
      res = await pw.post(res.url, [["b", "download"], ["file_code", id], ["g-recaptcha-response", token]], { headers: { Referer: res.url } });
      const dl = this.getDllink(res.text, res.url, () => null);
      if (!dl) throw pw.error("Uploader has disabled downloads for this file and stream is DRM protected");
      return { url: pw.unescape(dl), headers: { Referer: res.url }, connections: 8, name: info.name };
    },
  },

  "gamovideo.com": {
    noSize: true,
    fuid(url, base) {
      return url.path.match(/^\/(?:embed-)?([a-z0-9]{12,})(?:\/|$)/i)?.[1] ?? base(url);
    },
  },

  "gounlimited.to": {
    embed: true,
    noReport: true,
    scanInfo(html, url, id, base) {
      const m = html.match(/<h2 class="the_title mb-2">([^<>"]+)<\/h2>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
    isOffline(res, base) {
      return /<title>Watch 404 not found<\/title>|content="Watch video 404 not found"/i.test(res.text ?? "") || base(res);
    },
    checkErrors(res, base) {
      base(res);
      if (/No such file=/i.test(res.text ?? "")) throw pw.gone();
    },
  },

  "hdbestvd.online": { embed: true },

  "hotlink.cc": {
    noReport: true,
    officialWait: 2,
    regexWaittime(html, base) {
      return base(html) ?? html.match(/class="seconds[^"]*"><b>(\d+)<\/b>/i)?.[1] ?? null;
    },
    isPremiumOnly(res, base) {
      const t = res.text ?? "";
      return /This video.{1,6}is available for viewing and downloading.{1,6}only for premium users|>\s*This video is available for Premium users only|>\s*This is video preview, full video is available only for Premium/i.test(t) || base(res);
    },
    scanInfo(html, url, id, base) {
      const m = html.match(/<i class="glyphicon glyphicon-download"><\/i>([^<>"]+)<|class="glyphicon glyphicon-play-circle"[^>]*><\/i>([^<>"]+)/i);
      const name = cleanName(m?.[1] ?? m?.[2]);
      return name ? { name, size: base.size } : base;
    },
  },

  "larhu.website": {
    fuid(url, base) {
      if (url.path === "/play.php" && /^[a-z0-9]{12}$/i.test(url.query.id ?? "")) return url.query.id;
      return base(url);
    },
    address(url, id) {
      return `${url.origin}/embed-${id}.html`;
    },
    scanInfo(html, url, id, base) {
      const m = html.match(/<title>([^<]+)/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
  },

  "lulustream.com": {
    noReport: true,
    fuid(url, base) {
      return url.path.match(/^\/embed\/([a-z0-9]{12})/i)?.[1] ?? base(url);
    },
    isOffline(res, base) {
      return />\s*Oops! Page Not Found|>\s*Sorry, the page you're looking for doesn't exist|>\s*File is no longer available|>\s*No such file|>\s*File Not Found/i.test(res.text ?? "") || base(res);
    },
    scanInfo(html, url, id, base) {
      const m = html.match(/name="og:title" content="([^"]+)"/i)?.[1] ?? html.match(/<h1 class="h5">([^<]+)<\/h1>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
    getDllink(html, currentUrl, base) {
      const r = base(html);
      return r && /\.m3u8/i.test(r) ? null : r;
    },
  },

  "media.cm": {
    noReport: true,
    address(url, id) {
      return `${url.origin}/d/${id}`;
    },
    isOffline(res, base) {
      return /class="error-title">\s*404|>\s*You may have mistyped the address/i.test(res.text ?? "") || base(res);
    },
    checkErrors(res, base) {
      if (/>\s*Index page here/i.test(res.text ?? "")) throw pw.retry(300, "Video is still being encoded or broken");
      base(res);
    },
    scanInfo(html, url, id, base) {
      const m = html.match(/<Title>\s*Download ([^<]+)<\/Title>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
    getDllink(html, currentUrl, base) {
      return base(html) ?? html.match(/This download link will be available for your IP-address next[^<]*<\/div>\s*<a href="(https?:\/\/[^"]+)/i)?.[1] ?? null;
    },
    async officialVideo(res, url, id, site) {
      let best = null;
      for (const m of String(res.text ?? "").matchAll(/<a href="(https?:\/\/[^"]+)"[^>]*>\s*<i data-feather="download"><\/i>/gi)) {
        const q = m[1].match(/_([a-z])$/i)?.[1]?.toLowerCase();
        if (q && q in QUALITY && (!best || QUALITY[q] > QUALITY[best.q])) best = { q, href: m[1] };
      }
      if (!best) return null;
      let r = await pw.get(best.href, { headers: Object.assign({ Referer: res.url }, site.headers) });
      const f = pw.forms(r.text).find(x => x.fields.some(p => p[0] === "op" && p[1] === "download_orig"));
      if (f) {
        await site.captcha(r.text, f, r.url);
        r = await site.submit(f, r.url, site.headers);
      }
      const dl = site.getDllink(r.text, r.url);
      return dl ? { url: dl, headers: Object.assign({ Referer: r.url }, site.headers) } : null;
    },
  },

  "mp4upload.com": {
    embed: true,
    scanInfo(html, url, id, base) {
      return base.name === ".mp4" ? { name: id, size: base.size } : base;
    },
    regexWaittime(html, base) {
      return html.match(/class="seconds-num seconds"[^>]*>(\d+)/i)?.[1] ?? base(html);
    },
  },

  "myqloud.org": {
    noSize: true,
    isPremiumOnly(res, base) {
      return />\s*Only Premium users can download files/i.test(res.text ?? "") || base(res);
    },
    regexWaittime(html, base) {
      return base(html) ?? html.match(/id="[a-z0-9]+">(\d+)<\/span> seconds/i)?.[1] ?? null;
    },
    async officialVideo(res, url, id, site) {
      const html = String(res.text ?? "");
      let best = null;
      for (const m of html.matchAll(/data-vmode="\s*([a-z])\s*"[^>]*data-hash="\s*([^"\s]+)\s*"/gi)) {
        const q = m[1].toLowerCase();
        if (q in QUALITY && (!best || QUALITY[q] > QUALITY[best.q])) best = { q, hash: m[2] };
      }
      if (!best) return null;
      let r = await pw.get(`${url.origin}/dl?op=download_orig_pre&id=${id}&mode=${best.q}&hash=${best.hash}`, { headers: Object.assign({ Referer: res.url }, site.headers) });
      if (/>\s*Only Premium users can download files/i.test(r.text ?? "")) throw pw.error("Only Premium users can download files");
      const f = pw.forms(r.text).find(x => x.id === "generate-download-link" || x.fields.some(p => p[0] === "op" && p[1] === "download1"));
      if (f) {
        await site.captcha(r.text, f, r.url);
        r = await site.submit(f, r.url, site.headers);
      }
      const dl = site.getDllink(r.text, r.url);
      return dl ? { url: dl, headers: Object.assign({ Referer: r.url }, site.headers) } : null;
    },
  },

  "pornve.com": {
    scanInfo(html, url, id, base) {
      if (base.name) return base;
      const m = html.match(/property="og:title" content="([^<>"]+)"/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
  },

  "safestream.cc": {
    scanInfo(html, url, id, base) {
      const m = html.match(/<h4>([^<]+)<\/h4>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
  },

  "savefiles.com": {
    noSize: true,
    checkErrors(res, base) {
      base(res);
      const err = res.text?.match(/class="alert alert-danger">([^<]+)</i)?.[1];
      if (err) throw pw.error(pw.unescape(err).trim());
    },
    videoLink(src) {
      return src.match(/direct link will be available for your IP next[^<]*<br>\s*<br>\s*<a href="(https?:\/\/[^"]+)/i)?.[1] ?? null;
    },
    findFormDownload2(html, url, id, base) {
      const f = pw.forms(html).find(x => x.id === "F1");
      if (!f) return base(html, url, id);
      const fc = f.fields.find(p => p[0] === "file_code");
      if (fc) fc[1] = id;
      return f;
    },
  },

  "streamhide.to": {
    noReport: true,
    fuid(url, base) {
      return url.path.match(/^\/(?:d|e|v|w)\/([a-z0-9]{12})/i)?.[1] ?? base(url);
    },
    address(url, id) {
      return `${url.origin}/d/${id}`;
    },
    checkErrors(res, base) {
      base(res);
      if (/>\s*Video temporarily not available/i.test(res.text ?? "")) throw pw.retry(300, "Video temporarily not available");
    },
  },

  "streamhub.to": {
    noEmbedReferer: true,
    scanInfo(html, url, id, base) {
      const m = html.match(/<h4>([^<]+)<\/h4>/i)?.[1] ?? html.match(/<h2>([^<]+)<\/h2>/i)?.[1];
      return m ? { name: cleanName(m.replace(/^Download\s*/i, "")), size: base.size } : base;
    },
    getDllink(html, currentUrl, base) {
      return html.match(/btn-primary btn-go"[^>]*href="(http[^"]+)/i)?.[1] ?? base(html);
    },
  },

  "streamsb.com": {
    noReport: true,
    fuid(url, base) {
      return url.path.match(/^\/(?:d|e|c)\/([a-z0-9]{12})/i)?.[1] ?? base(url);
    },
    scanInfo(html, url, id, base) {
      const m = html.match(/<h3>\s*Download ([^<]+)<\/h3>/i)?.[1] ?? html.match(/<h1 class="h3 text-center mb-5"[^>]*>Download ([^<]+)<\/h1>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
    checkErrors(res, base) {
      base(res);
      const t = res.text ?? "";
      if (/>\s*File owner disabled downloads/i.test(t)) throw pw.error("File owner disabled downloads");
      if (/>\s*This video is not available for download/i.test(t)) throw pw.error("This video is not available for download");
    },
  },

  "streamvid.net": {
    noReport: true,
    isOffline(res, base) {
      return /class="not-found-text"/i.test(res.text ?? "") || (res.url ?? "").endsWith("/404.html") || base(res);
    },
  },

  "streamwish.com": {
    noSize: true,
    noReport: true,
    officialPrefix: "f",
    fuid(url, base) {
      return url.path.match(/^\/f\/([a-z0-9]{12})/i)?.[1] ?? base(url);
    },
    scanInfo(html, url, id, base) {
      let m = html.match(/<h1 class="h5 mb-3">([^<]+)<\/h1>/i)?.[1] ?? html.match(/<h3[^>]*>\s*Download ([^<]+)<\/h3>/i)?.[1];
      if (!m && /\/e\//i.test(url.path)) m = html.match(/<title>([^<]+)<\/title>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
    isOffline(res, base) {
      return /<div>\s*This video has been locked watch or does not exist/i.test(res.text ?? "") || base(res);
    },
    checkErrors(res, base) {
      const t = res.text ?? "";
      if (/>\s*Video temporarily not available/i.test(t)) throw pw.retry(300, "Video temporarily not available");
      base(res);
      const e1 = t.match(/class="icon icon-info icon-size-16 me-3"[^>]*><\/i>\s*<div>([^<]+)<\/div>/i)?.[1];
      if (e1) throw pw.error(pw.unescape(e1).trim());
      const e2 = t.match(/<div class="text-danger text-center[^"]*"[^>]*>([^<]+)<\/div>/i)?.[1];
      if (e2) throw pw.error(pw.unescape(e2).trim());
    },
    getDllink(html, currentUrl, base) {
      return base(html)
        ?? html.match(/href="(https?:\/\/[^"]+)" class="dwnl/i)?.[1]
        ?? html.match(/href="(https?:\/\/[^"]+)"[^>]*>\s*Download\s*</i)?.[1]
        ?? null;
    },
    videoLink(src) {
      return src.match(/"hls2":"(http[^"]+)/i)?.[1] ?? null;
    },
  },

  "supervideo.cc": {
    noSize: true,
    officialWait: 2,
    fuid(url, base) {
      return url.path.match(/^\/(?:d|e|v)\/([a-z0-9]{12})/i)?.[1] ?? base(url);
    },
    scanInfo(html, url, id, base) {
      const m = html.match(/<h1 class="download__title">([^<]+)<\/h1>/i)?.[1]
        ?? html.match(/<h5 class="text-white"[^>]*>([^<]+)<\/h5>/i)?.[1]
        ?? html.match(/<h3[^>]*>\s*Download ([^<]+)<\/h3>/i)?.[1];
      const sz = html.match(/<div class="col-auto"[^>]*>\s*(\d+[^<]+)<\/div>/i)?.[1];
      return { name: cleanName(m) ?? base.name, size: sz ? pw.size(sz) : base.size };
    },
    isOffline(res, base) {
      return /class="fake-signup"/i.test(res.text ?? "") || base(res);
    },
  },

  "upstream.to": {
    noSize: true,
    embed: true,
    isOffline(res, base) {
      return /\/image-404\.png"/i.test(res.text ?? "") || base(res);
    },
  },

  "uqload.vc": { embed: true, noSize: true },

  "vedbam.xyz": { embed: true },

  "vidmoly.me": {
    noSize: true,
    embed: true,
    noReport: true,
    fuid(url, base) {
      return url.path.match(/^\/(?:dl?|w|v)\/([a-z0-9]{12})/i)?.[1] ?? base(url);
    },
    scanInfo(html, url, id, base) {
      let m = html.match(/>([^>]+)<\/span><br>\s+<span style=/i)?.[1] ?? html.match(/<title>([^<]+)<\/title>/i)?.[1];
      if (m) m = m.replace(/ - Kino$/i, "");
      const sz = html.match(/>\((\d+[^<]+)\) Download\s*<\/a>/i)?.[1];
      return { name: cleanName(m) ?? base.name, size: sz ? pw.size(sz) : base.size };
    },
    isOffline(res, base) {
      return /\/notice\.php|<title>\s*Video not found/i.test(res.text ?? "") || base(res);
    },
    checkErrors(res, base) {
      base(res);
      if (/<title>\s*Please wait\s*<\/title>/i.test(res.text ?? "")) throw pw.retry(60, "Anti bot page says 'Please wait'");
    },
  },

  "vidnest.live": {
    isOffline(res, base) {
      const t = res.text ?? "";
      if (/>\s*Download video/i.test(t) && /<title>Watch\s*<\/title>/i.test(t) && !/\/d\/[a-z0-9]{12}/i.test(t)) return true;
      return base(res);
    },
    scanInfo(html, url, id, base) {
      const m = html.match(/colspan=2>Download ([^<]+)<\/th>/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
  },

  "vidoba.org": { embed: true, noSize: true },

  "vidoza.net": {
    embed: true,
    noReport: true,
    scanInfo(html, url, id, base) {
      const m = html.match(/curFileName\s*(?:=|:)\s*"([^"]+)"/i)?.[1];
      return m ? { name: cleanName(m), size: base.size } : base;
    },
    isOffline(res, base) {
      const t = res.text ?? "";
      if (/>\s*Conversion stage\s*:/i.test(t) && /<title>\s*Watch\s*<\/title>/i.test(t)) return true;
      if (/\/embed-\.html"|Reason for deletion:/i.test(t)) return true;
      return base(res);
    },
  },

  "voe.sx": {
    embed: true,
    noReport: true,
    scanInfo(html, url, id, base) {
      const m = html.match(/class="player-title"[^>]*>([^<]+)/i)?.[1] ?? html.match(/name="og:title" content="([^"]+)/i)?.[1];
      const name = cleanName(m)?.replace(/\s*-\s*VOE\s*\|\s*Content\s*Delivery\s*Network\s*\(CDN\)\s*&\s*Video\s*Cloud/i, "") ?? base.name;
      return { name, size: base.size };
    },
    checkErrors(res, base) {
      base(res);
      const t = res.text ?? "";
      if (/<title>\s*Maintenance Mode\s*<\/title>/i.test(t)) throw pw.retry(1800, "Server is under maintenance");
      if (/>\s*Server overloaded, download temporary disabled|The server of this file is currently over/i.test(t)) throw pw.retry(300, "Server overloaded");
      if (/>\s*Access to this file has been temporarily restricted/i.test(t)) throw pw.retry(300, "Access to this file has been temporarily restricted");
      const q = t.match(/>\s*(File is in the encoding queue\. Current position: #\d+)</i)?.[1];
      if (q) throw pw.retry(600, q);
      if (/>\s*Encoding in progress, please wait|class="progress-bar encoding-process"/i.test(t)) throw pw.retry(300, "Encoding in progress, please wait");
    },
    videoLink(src) {
      const mp4 = src.match(/(["'])mp4\1\s*:\s*(["'])(https?:\/\/[^"']+)/i)?.[3];
      if (mp4) return mp4;
      const hls = src.match(/(["'])hls\1\s*:\s*(["'])(https?:\/\/[^"']+)/i)?.[3] ?? src.match(/"(https?:\/\/[^/]+\/engine\/hls[^"]+)"/i)?.[1];
      if (hls) return hls;
      const b64 = src.match(/'hls'\s*:\s*'(aHR0[^']+)/)?.[1];
      if (b64) return b64Decode(b64);
      const alt = src.match(/(?:var|let|const)\s*wc0\s*=\s*'([^']+)/)?.[1] ?? src.match(/(?:var|let|const)\s*[^=]+\s*=\s*'(ey[^']+)/)?.[1];
      if (alt) {
        let dec = b64Decode(alt);
        if (dec.startsWith("}")) dec = [...dec].reverse().join("");
        if (/^https?:\/\//i.test(dec)) return dec;
        try { const o = JSON.parse(dec); return o.file ?? o.source ?? null; } catch { return null; }
      }
      return null;
    },
    async officialVideo(res, url, id, site) {
      const html = String(res.text ?? "");
      let cont = html.match(/["'](\/dl\?op=download_orig[^"']+)/i)?.[1] ?? html.match(/["']((?:https?:\/\/[^/]+)?\/[a-z0-9]{12}\/download)/i)?.[1];
      if (!cont) return null;
      if (html.includes("&embed=&adb=")) cont += "&embed=&adb=0";
      let r = await pw.get(pw.url(cont, res.url).href, { headers: Object.assign({ Referer: res.url }, site.headers) });
      const f = pw.forms(r.text).find(x => /\/download$/i.test(x.action ?? ""));
      if (f) {
        await site.captcha(r.text, f, r.url);
        r = await site.submit(f, r.url, site.headers);
      }
      const urls = [...String(r.text ?? "").matchAll(/"(https?:\/\/[^/]+\/engine\/download\/[^"]+)"/gi)].map(m => m[1]);
      if (!urls.length) return null;
      return { url: pw.unescape(urls[urls.length - 1]), headers: Object.assign({ Referer: r.url }, site.headers) };
    },
  },

  "wolfstream.tv": {
    embed: true,
    scanInfo(html, url, id, base) {
      const m = html.match(/CONTENT="Watch video ([^"]+)"/i)?.[1];
      const sz = !base.size ? html.match(/<span\s+class\s*=\s*"\s*uploadate\s*"\s*>\s*Size\s*:\s*([0-9.]+\s*[KMGTP]?B)/i)?.[1] : null;
      return { name: cleanName(m) ?? base.name, size: sz ? pw.size(sz) : base.size };
    },
  },

  "youwatch.org": {
    embed: true,
    scanInfo(html, url, id, base) {
      let m = html.match(/<h3 id="title">([^<>"]*?)<\/h3>/i)?.[1];
      if (!m) return base;
      m = m.replace(/<\/?b>|\.html/gi, "").trim();
      if (/\$\("#title"\)\.text\(\s*vrot\(\s*\$\("#title"\)/.test(html)) m = rot13(m);
      return { name: cleanName(m), size: base.size };
    },
    isOffline(res, base) {
      const id = res.url?.match(/\/(?:embed-)?([a-z0-9]{12})/i)?.[1];
      return (!id && !base(res)) ? true : base(res);
    },
  },
};
