// What single file sites on XFileSharing do differently, by their first domain. After JDownloader's hoster plugins (https://jdownloader.org).
const xfs = use("xfs");

function b64(s) {
  const chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
  let out = "", buf = 0, bits = 0;
  for (const ch of String(s).replace(/=+$/, "")) {
    const v = chars.indexOf(ch);
    if (v < 0) continue;
    buf = (buf << 6) | v; bits += 6;
    if (bits >= 8) { bits -= 8; out += String.fromCharCode((buf >> bits) & 255); }
  }
  return out;
}

function waitSec(text) {
  const d = Number(text.match(/(\d+)\s*days?/i)?.[1] ?? 0);
  const h = Number(text.match(/(\d+)\s*hours?/i)?.[1] ?? 0);
  const m = Number(text.match(/(\d+)\s*minutes?/i)?.[1] ?? 0);
  const s = Number(text.match(/(\d+)\s*seconds?/i)?.[1] ?? 0);
  return d || h || m || s ? d * 86400 + h * 3600 + m * 60 + s + 1 : 3600;
}

function imageDllink(html, url) {
  const counts = new Map();
  for (const re of [/(?:https?:\/\/[^"'<>[\]\s]+)?\/img\/(?:[a-z0-9]+\/)?[^"'<>[\]\s]+/gi, /(?:https?:\/\/[^"'<>[\]\s]+)?\/i\/\d+\/[^"'<>[\]\s]+/gi]) {
    for (const [u] of String(html ?? "").matchAll(re)) {
      if (/_t\.[a-z]{3,4}$/i.test(u) || /\/th\/\d+/i.test(u)) continue;
      counts.set(u, (counts.get(u) ?? 0) + 1);
    }
  }
  const best = [...counts.entries()].sort((a, b) => b[1] - a[1])[0]?.[0];
  return best ? (pw.url(best, url)?.href ?? best) : null;
}

const imgRule = { getDllink: (h, u, base) => imageDllink(h, u) ?? base(h) };
const imgNoSize = { noSize: true, getDllink: imgRule.getDllink };
const cleanName = s => (s ? pw.unescape(s).trim() : null);
const uuid = () => "xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx".replace(/[xy]/g, c => {
  const r = Math.random() * 16 | 0;
  return (c === "x" ? r : (r & 3 | 8)).toString(16);
});

return {
  "10gb.vn": {
    scanInfo(h, u, id, b) {
      const sz = h.match(/class="text-danger"[^>]*>https?:\/\/[^<]*<\/span>\s*\((\d+[^<]+)\)<\/font>/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
  },
  "1dl.net": { noSize: true },
  "ausfile.com": {
    regexWaittime(h, base) {
      const w = base(h) ?? h.match(/class="count">(\d+)<\/span>/i)?.[1];
      return w && Number(w) > 0 ? String(Math.floor(Number(w) / 10)) : w;
    },
    isPremiumOnly: (r, base) => base(r) || /available for direct purchases only|purchase an access to this file/i.test(r.text ?? ""),
  },
  "beatexs.com": {
    scanInfo(h, u, id, b) {
      const n = !b.name && h.match(/script>document\.write\("([^<>"]+)"\);<\/script>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
  },
  "bit-shares.com": {
    noSize: true,
    isOffline: (r, base) => base(r) || />\s*Downloading this file, you break/i.test(r.text ?? ""),
  },
  "brupload.net": { noSize: true },
  "centfile.com": {
    findFormDownload1(h, base) {
      const f = base(h);
      if (!f) return null;
      const mfs = f.fields.filter(p => p[0] === "method_free");
      if (mfs.length > 1) {
        const real = mfs.find(p => p[1] !== "fast")?.[1];
        if (real) { xfs.removeField(f, "method_free"); xfs.setField(f, "method_free", real); }
      }
      return f;
    },
  },
  "chedrives.com": { noSize: true },
  "clicknupload.click": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const sz = h.match(/>\s*size\s*<\/span>\s*<span>([^<]+)<\/span>/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
  },
  "cloubix.com": { noSize: true },
  "cloudghost.net": { noSize: true },
  "cosmobox.org": {
    regexWaittime: (h, base) => h.match(/class="seconds[^"]*"[^>]*>(\d+)<\/span>/i)?.[1] ?? base(h),
    checkErrors(r, base) {
      const hrs = (r.text ?? "").match(/You have downloaded \d+ files? per (\d+) hours?|>\s*You have reached your download limit \d+ files? for (\d+) hours?/i);
      if (hrs) throw pw.retry(Number(hrs[1] ?? hrs[2]) * 3600, "Download limit reached");
      base(r);
    },
  },
  "dailyuploads.vip": {
    noSize: true,
    getDllink(h, u, base) {
      const d = base(h);
      return d && /adskeeper.+\.\d+\.js/i.test(d) ? null : d;
    },
  },
  "daofile.com": {
    scanInfo(h, u, id, b) {
      const sz = h.match(/style="[^"]+"[^>]*>[^<]*<\/b>\s*\[<b [^>]*>(\d+ [^<]*)<\/b>\]/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
  },
  "ddownload.com": {
    noReport: true,
    noSize: true,
    scanInfo(h, u, id, b) {
      const n = h.match(/class="[^"]*dk-dl-name"[^>]*>\s*([^<]+)\s*<\//i)?.[1]
        ?? h.match(/<h1[^>]*class="file-info-name"[^>]*>([^<]+)<\/h1>/i)?.[1]
        ?? h.match(/class="[^"]*filename"[^>]*>\s*([^<]+)\s*<\//i)?.[1]
        ?? h.match(/class="[^"]*dl-file-name"[^>]*>\s*([^<]+)\s*<\//i)?.[1];
      const sz = h.match(/class="[^"]*dk-dl-size"[^>]*>\s*([^<]+)\s*<\//i)?.[1]
        ?? h.match(/class="(?:dl-)?file-size">([^<>"]+)</i)?.[1]
        ?? h.match(/\[<font[^>]*>(\d+[^<>"]+)<\/font>\]/i)?.[1]
        ?? h.match(/class="[^"]*filesize"[^>]*>\s*([^<]+)\s*<\//i)?.[1];
      return { name: cleanName(n) ?? b.name, size: (sz && pw.size(sz)) ?? b.size };
    },
    regexWaittime: (h, base) => h.match(/id="dk2CountdownNum"[^>]*>\s*(\d{1,2})/i)?.[1] ?? base(h),
    isOffline: (r, base) => />\s*This file was banned by copyright/i.test(r.text ?? "") || base(r),
    isPasswordProtected: (h, f, base) => /class="dk-dl-password"|class="dk-pw-header"|>\s*Password Protected/i.test(h ?? "") || base(h, f),
    checkErrors(r, base) {
      if (r.status === 429) throw pw.retry(60, "Too many requests");
      if (r.status === 500) throw pw.retry(60, "Server error 500");
      base(r);
    },
  },
  "depic.me": {
    noReport: true,
    getDllink: (h, u, base) => imageDllink(h, u) ?? h.match(/src\s*=\s*"(https?:\/\/[^"]+)"[^>]*class\s*=\s*"pic/i)?.[1] ?? base(h),
  },
  "digitalsilo.com": {
    fuid: u => u.path.match(/^\/storage\/([a-z0-9]{12})(?:\/|$)/i)?.[1] ?? null,
  },
  "drop.download": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const sz = !b.size && h.match(/\(\s*(\d+(?:\.\d+)?(?:\s|&nbsp;)?(?:KB|MB|GB|B))/i)?.[1];
      return sz ? { name: b.name, size: pw.size(pw.unescape(sz)) } : b;
    },
    isOffline: (r, base) => />\s*Not allowed/i.test(r.text ?? "") || base(r),
  },
  "dropload.io": {
    fuid: (u, base) => base(u) ?? u.path.match(/^\/(?:v|g)\/([a-z0-9]{12})(?:\/|$)/i)?.[1] ?? null,
    scanInfo(h, u, id, b) {
      const n = h.match(/<h1>([^<]+)<\/h1>\s*<div class="videoplayer-controlbar">/i)?.[1]
        ?? h.match(/<h5 class="text-white"[^>]*>([^<]+)<\/h5>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
  },
  "embedrise.com": {
    fuid: (u, base) => base(u) ?? u.path.match(/^\/v\/([a-z0-9]{12})(?:\/|$)/i)?.[1] ?? null,
    scanInfo(h, u, id, b) {
      const n = h.match(/<title>([^<]+) - Embedrise<\/title>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
  },
  "europeup.com": {
    regexWaittime: (h, base) => h.match(/class="seconds"[^>]*><b>(\d+)<\/b>/i)?.[1] ?? base(h),
  },
  "ex-load.com": {
    fuid: (u, base) => (u.path === "/dl" && u.query.op === "download1" && /^[a-z0-9]{12}$/i.test(u.query.id ?? "") ? u.query.id : base(u)),
    regexWaittime: (h, base) => base(h) ?? h.match(/<span id="[a-z0-9]+">(\d+)<\/span>\s*<\/div>/i)?.[1] ?? null,
  },
  "fappic.com": {
    fuid: (u, base) => u.path.match(/\/i\/\d+\/([a-z0-9]{12})_t\.jpg/i)?.[1] ?? base(u),
    getDllink: imgRule.getDllink,
  },
  "fastbit.cc": {
    isPremiumOnly: (r, base) => />\s*Online viewing is available/i.test(r.text ?? "") || base(r),
  },
  "fastfile.cc": {
    getDllink(h, u, base) { const d = base(h); return d ? d.replace(/^http:\/\//i, "https://") : null; },
    checkErrors(r, base) {
      base(r);
      if (/>\s*Your IP was banned by administrator/i.test(r.text ?? "")) throw pw.error("Your IP was banned by administrator");
    },
    scanInfo: (h, u, id) => xfs.scanInfo(h.replace(/<div\s*class\s*=\s*"UserHead"[\s\S]*?<\/div>/gi, ""), u, id),
  },
  "file-upload.io": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const sz = h.match(/You have requested[\s\S]*?https?:\/\/(?:www\.)?[^/]+\/\s*[a-z0-9]{12}<\/span>\s*\((\d+(?:\.\d{1,2})? [A-Za-z]{2,5})\)<\/p>/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
    regexWaittime: (h, base) => h.match(/<span id="countdown">[^<>]*?<span class="label label-danger seconds">(\d+)<\/span>/i)?.[1] ?? base(h),
    async handleCaptcha(h, f, u, base) {
      if (f && /name='g-recaptcha-response'/i.test(f.html ?? "")) {
        const key = (f.html + h).match(/data-sitekey=["']([^"']+)["']/i)?.[1];
        if (key) { xfs.setField(f, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: key, page: u })); return true; }
      }
      return base(h, f, u);
    },
  },
  "fileaxa.com": {
    scanInfo(h, u, id, b) {
      const sz = h.match(/>\s*File Size\s*:\s*(\d+[^<]+)</i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
    isPremiumOnly: (r, base) => />\s*This file is\s*available for[^<]*Premium Users only/i.test(r.text ?? "") || base(r),
  },
  "filedd.com": {
    scanInfo(h, u, id, b) {
      const sz = h.match(/\(([^<)]+)\)\s*<\/b><\/span> /i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
    checkErrors(r, base) {
      if (/>\s*Free Members can download files no bigger than/i.test(r.text ?? "")) throw pw.error("This file is only available for premium users");
      base(r);
    },
  },
  "filedot.sc": {
    noSize: true,
    isPremiumOnly: (r, base) => /file which is available for direct purchases only/i.test(r.text ?? "") || base(r),
    findFormDownload2(h, u, id, base) {
      const f = base(h);
      if (f && (xfs.fieldValue(f, "adblock_ok") === "" || xfs.fieldValue(f, "adblock_ok") === "0")) xfs.setField(f, "adblock_ok", "1");
      return f;
    },
  },
  "filefox.cc": {
    scanInfo(h, u, id, b) {
      const n = !b.name && h.match(/<p>([^<>"]+)<\/p>\s*<p class="file-size"/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    regexWaittime: (h, base) => base(h) ?? h.match(/class\s*=\s*["']time-remain["']\s*>\s*(\d+)\s*<\//i)?.[1] ?? null,
    getDllink: (h, u, base) => base(h) ?? h.match(/class\s*=\s*"btn btn-default"\s*href\s*=\s*"(https?[^"]+)"/i)?.[1] ?? null,
    checkErrors(r, base) {
      base(r);
      const t = r.text ?? "";
      if (/You have reached the daily download limit/i.test(t)) throw pw.retry(3600, "You have reached the daily download limit");
      if (/class\s*=\s*["']paid-only["']/i.test(t)) throw pw.error("This file is only available for premium users");
      const w = t.match(/Wait\s*([^<>"]+)\s*or\s*<a href\s*=\s*["'][^"']*["']\s*id\s*=\s*["']tariff-scroll["']\s*>\s*buy Premium/i)?.[1];
      if (w) throw pw.retry(waitSec(w), "Download limit reached");
      if (/>\s*(?:Premium Account Required for VPS\/VPN\/Proxy|Free users are not allowed to download using VPS|Upgrade to Premium to keep usage of your VPN)/i.test(t)) throw pw.error("Free users are not allowed to download using VPS/VPN/Proxy");
    },
  },
  "fileland.io": {
    noSize: true,
    isPremiumOnly: (r, base) => /<span>\s*You're attempting to download a/i.test(r.text ?? "") || base(r),
  },
  "filelions.to": {
    noReport: true,
    fuid: (u, base) => base(u) ?? u.path.match(/^\/v\/([a-z0-9]{12})(?:\/|$)/i)?.[1] ?? null,
    isOffline: (r, base) => />\s*File is no longer available/i.test(r.text ?? "") || base(r),
    checkErrors(r, base) {
      base(r);
      if (/>\s*Video temporarily not available/i.test(r.text ?? "")) throw pw.retry(300, "Video temporarily not available");
    },
  },
  "filenext.com": {
    scanInfo(h, u, id, b) {
      const sz = h.match(/class="fLeft"[^>]+><b>([^<>"]+)<\/b>/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
  },
  "fileserve.com": {
    scanInfo(h, u, id, b) {
      const sz = h.match(/>\s*(\d+[^<]+)\s*<\/span>\s*\|\s*Uploaded on/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
  },
  "filespace.com": {
    isOffline: (r, base) => />\s*File not found/i.test(r.text ?? "") || base(r),
    regexWaittime: (h, base) => base(h) ?? h.match(/Please wait <span id="[a-z0-9]+"[^>]*>(\d+)<\/span>/i)?.[1] ?? null,
    findFormDownload1: (h, base) => pw.forms(h).find(f => f.id === "frm_free") ?? base(h),
    findFormDownload2(h, u, id, base) {
      const f = base(h);
      if (f && f.action && /accounttype=free/i.test(h) && !f.action.includes("accounttype=free")) f.action += "?accounttype=free";
      return f;
    },
    checkErrors(r, base) {
      base(r);
      const t = r.text ?? "";
      if (/>\s*You, or someone with the same IP address, are downloading/i.test(t)) throw pw.retry(600, "Too many simultaneous downloads");
      if (/>\s*Bandwidth overload detected/i.test(t)) throw pw.retry(300, "Bandwidth overload detected");
    },
  },
  "filespayout.com": { noSize: true },
  "filestore.me": {
    noSize: true,
    getDllink(h, u, base) { const d = base(h); return d && !/embedded=true/i.test(d) ? d : null; },
    scanInfo(h, u, id, b) {
      const sz = h.match(/<span>Size ([^<]+)<\/span>/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
  },
  "filextras.com": { noSize: true },
  "filezz.cloud": {
    scanInfo(h, u, id, b) {
      const n = h.match(/class="fas fa-file me-2"[^>]*><\/i>([^<]+)<\/a>/i)?.[1] ?? h.match(/<title>\s*Download\s*([^<]+)\s*<\/title>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    isPremiumOnly: (r, base) => /You don't have sufficient funds in your account to cover this file price/i.test(r.text ?? "") || base(r),
  },
  "florenfile.com": {
    getDllink: (h, u, base) => (xfs.findFormDownload1(h) ? null : base(h)),
    checkErrors(r, base) {
      base(r);
      const t = r.text ?? "";
      if (/>\s*There is not enough traffic available to download this file/i.test(t)) throw pw.retry(300, "Download limit reached");
      const day = t.match(/>\s*(You can download \d+ files per day only)/i)?.[1];
      if (day) throw pw.retry(300, day);
      const w = t.match(/((?:You have reached download[- ]limit|You have to wait)[^<>]+)/i)?.[1];
      if (w) throw pw.retry(waitSec(w), pw.unescape(w).trim());
    },
  },
  "freedl.ink": {
    findFormDownload1(h, base) {
      const f = base(h);
      if (f) xfs.setField(f, "download_free", "1");
      return f;
    },
    findFormDownload2(h, u, id, base) {
      const f = pw.forms(h).find(x => x.name === "FREE1") ?? base(h);
      if (!f) return null;
      if (xfs.fieldValue(f, "adblock_detected") === "") xfs.setField(f, "adblock_detected", "0");
      xfs.setField(f, "download_free", "1");
      return f;
    },
    regexWaittime: (h, base) => h.match(/seconds\.html\(\s*(\d+)\s*\)/i)?.[1] ?? h.match(/var sec = (\d+);/i)?.[1] ?? base(h),
    isOffline: (r, base) => /\/404\.html/i.test(r.url ?? "") || base(r),
  },
  "fsvid.lol": {
    scanInfo(h, u, id, b) {
      const n = h.match(/>\s*Informations sur votre fichier : ([^<]+)<\/th>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    getDllink: (h, u, base) => h.match(/id="customDownloadSpan"[^>]*>\s*<a href="(https:\/\/[^"]+)/i)?.[1] ?? base(h),
  },
  "gett.su": {
    fuid: (u, base) => u.path.match(/^\/file\/([a-z0-9]{12})\//i)?.[1] ?? base(u),
    scanInfo(h, u, id, b) {
      const sz = h.match(/class="fad fa-save fa-lg"[^>]*>\s*<\/i>([^<]+)</i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
    getDllink(h, u, base) {
      if (h.trimStart().startsWith("{")) {
        try { const d = JSON.parse(h)?.result?.url; if (d) return d; } catch {}
      }
      return base(h);
    },
  },
  "hexload.com": {
    getDllink(h, u, base) {
      if (h.trimStart().startsWith("{")) {
        try { const d = JSON.parse(h)?.link; if (d) return b64(d); } catch {}
      }
      const d = base(h);
      if (d) return d;
      const enc = h.match(/(?:start_worker|ldl\.ld)\('(aHR0c[^']*)'/)?.[1];
      return enc ? b64(enc) : null;
    },
    findFormDownload1(h, base) {
      const f = base(h);
      if (f && /type:\s*'POST',\s*url:\s*'https?:\/\/[^/]+\/download'/i.test(h)) {
        xfs.setField(f, "ajax", "1"); xfs.setField(f, "method_free", "1"); xfs.setField(f, "dataType", "json");
      }
      return f;
    },
  },
  "hot4share.com": {
    scanInfo: (h, u, id) => xfs.scanInfo(h.replace(/<div[^>]*class\s*=\s*"premiumPlan"[^>]*>[\s\S]*?<\/div>/gi, ""), u, id),
  },
  "hxfile.co": {
    getDllink: (h, u, base) => h.match(/class="btn btn-dow" href="(https?[^"]+)/i)?.[1] ?? base(h),
    checkErrors(r, base) {
      if (/>\s*Maintenance for servers migration to new servers/i.test(r.text ?? "")) throw pw.retry(1800, "Server is under maintenance");
      base(r);
    },
  },
  "imagetwist.com": {
    noSize: true,
    fuid: (u, base) => u.path.match(/\/(?:i|th)\/\d+\/([a-z0-9]{12})/i)?.[1] ?? base(u),
    getDllink: (h, u, base) => imageDllink(h, u) ?? h.match(/src\s*=\s*"(https?:\/\/[^"]+)"[^>]*class\s*=\s*"pic/i)?.[1] ?? base(h),
  },
  "imgclick.net": imgRule,
  "imgnova.cc": imgRule,
  "imgpv.com": imgRule,
  "imgspice.com": imgRule,
  "indishare.org": {
    scanInfo(h, u, id, b) {
      const n = h.match(/class="download-title[^"]*">([^<]+)<\/h1>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    findFormDownload1(h, base) {
      const a = h.match(/<a href="(https?:\/\/techmyntra\.net\/[a-z0-9]{12})"/i)?.[1]
        ?? h.match(/<a href="https?:\/\/href\.li\/\?(https?:\/\/techmyntra\.net\/[^"]+)"/i)?.[1];
      return a ? { action: a, method: "GET", fields: [], html: "" } : base(h);
    },
  },
  "isra.cloud": {
    scanInfo(h, u, id, b) {
      const n = !b.name && h.match(/class="desc"[^>]*>\s*<span>([^<>"]+)</i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    isPremiumOnly: (r, base) => />\s*This file is available.{1,8}for Premium Users only/i.test(r.text ?? "") || base(r),
  },
  "katfile.com": {
    findFormDownload1(h, base) {
      const f = base(h);
      if (f) return f;
      const id = h.match(/var\s+FILE_ID\s*=\s*"([^"]+)"/)?.[1];
      if (!id) return null;
      const fname = h.match(/var\s+FNAME\s*=\s*"([^"]*)"/)?.[1] ?? "";
      const ref = h.match(/var\s+REFERER\s*=\s*"([^"]*)"/)?.[1] ?? "";
      const usr = h.match(/var\s+USR_LOGIN\s*=\s*"([^"]*)"/)?.[1] ?? "";
      return { action: "", method: "POST", fields: [["op", "download1"], ["usr_login", usr], ["id", id], ["fname", fname], ["referer", ref], ["method_free", "1"]], html: "" };
    },
    findFormDownload2(h, u, id, base) {
      const f = base(h);
      if (f && xfs.fieldValue(f, "device_id") === null) xfs.setField(f, "device_id", uuid());
      return f;
    },
    isOffline: (r, base) => /\/404-remove|>\s*The file expired|>\s*The file was deleted by its owner/i.test(r.text ?? "") || base(r),
    isPremiumOnly: (r, base) => />\s*This file is available for Premium/i.test(r.text ?? "") || /\/\?op=registration&redirect=/i.test(r.url ?? "") || base(r),
    regexWaittime(h, base) {
      const w = h.match(/var estimated_time = (\d+)/)?.[1];
      return w ? String(Math.floor(Number(w) / 10)) : base(h);
    },
  },
  "kenfiles.com": {
    getDllink: (h, u, base) => h.match(/href="(https?:\/\/[^"]+)" target="_blank" title="Download file/i)?.[1] ?? base(h),
    findFormDownload2(h, u, id, base) {
      const f = base(h);
      if (f && xfs.fieldValue(f, "method_premium") !== null) { xfs.removeField(f, "method_premium"); xfs.setField(f, "method_premium", ""); }
      return f;
    },
    regexWaittime: (h, base) => h.match(/>(\d+)<\/span>\s*seconds\s*</i)?.[1] ?? base(h),
  },
  "loadstar.club": { noSize: true },
  "mega4upload.net": {
    findFormDownload1(h, base) { const f = base(h); if (f) xfs.removeField(f, "mega_premium"); return f; },
  },
  "mexa.sh": {
    scanInfo(h, u, id, b) {
      const n = h.match(/>\s*You have requested the file[^<>]+<a[^>]+>([^<>"]+)</i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    checkErrors(r, base) {
      const t = r.text ?? "";
      const w = t.match(/(you can download this file after\s*:\s*<\/a><br>\s*<br><br>\s*<a[\s\S]*?)<\/a>/i)?.[1];
      if (w) throw pw.retry(waitSec(w), "Download limit reached");
      if (/>\s*You have consumed your daily download volume/i.test(t)) throw pw.retry(1800, "You have consumed your daily download volume");
      if (/>\s*The site is currently under maintenance/i.test(t)) throw pw.retry(1800, "Website is under maintenance");
      base(r);
    },
  },
  "micloudfiles.com": { noSize: true },
};
