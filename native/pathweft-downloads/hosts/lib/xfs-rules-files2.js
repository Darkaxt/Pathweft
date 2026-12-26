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
  "nelion.me": {
    isOffline: (r, base) => /<font>\s*https:\/\/nelion\.me\/\/\s*<\/font>\s*\(0 MB\)/i.test(r.text ?? "") || base(r),
  },
  "novafile.org": {
    noSize: true,
    fuid: (u, base) => u.path.match(/^\/(?:embed-|file\/)?([a-z0-9]{8,})(?:\/|$)/i)?.[1] ?? base(u),
    scanInfo(h, u, id, b) {
      const n = h.match(/class="name">([^<>"]+)</i)?.[1];
      const sz = h.match(/class="size">([^<>"]+)</i)?.[1];
      return { name: cleanName(n) ?? b.name, size: (sz && pw.size(sz)) ?? b.size };
    },
    regexWaittime: (h, base) => h.match(/class="alert-success[^"]*">(\d+)<\/span>/i)?.[1] ?? base(h),
    isOffline: (r, base) => /id="file-not-found"/i.test(r.text ?? "") || base(r),
    checkErrors(r, base) {
      base(r);
      const t = r.text ?? "";
      if (/You have reached the daily download limit/i.test(t)) throw pw.retry(3600, "You have reached the daily download limit");
      if (/>\s*Wrong IP/i.test(t)) throw pw.retry(7200, "Server error: Wrong IP");
    },
  },
  "pandafiles.com": { noReport: true },
  "picbaron.com": imgNoSize,
  "pixroute.com": imgRule,
  "prefiles.com": {
    isPremiumOnly: (r, base) => />\s*The file owner does not allow FREE/i.test(r.text ?? "") || base(r),
    getDllink: (h, u, base) => base(h) ?? h.match(/href="(https?:\/\/[^"]+)"[^>]*>\s*Click here to Download/i)?.[1] ?? null,
    checkErrors(r, base) {
      base(r);
      const w = (r.text ?? "").match(/>\s*Your subsequent download will be started in([^<>]+)/i)?.[1];
      if (w) throw pw.retry(waitSec(w), "Download limit reached");
    },
  },
  "qtyfiles.com": {
    isPremiumOnly: (r, base) => base(r) || /class="err">\s*<input type="submit" name="method_premium"/i.test(r.text ?? ""),
  },
  "racaty.io": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const n = h.match(/<title>([^<>"]+) free download at Racaty\.[A-Za-z0-9]+<\/title>/i)?.[1] ?? h.match(/<h5>Identity<\/h5><p>([^<>"]+)<\/p>/i)?.[1];
      const sz = h.match(/b>Size:<\/b> (\d+(?:\.\d+)? .*?)\s+/i)?.[1] ?? h.match(/>Size\s*:([^<>"]+) \/ Uploaded:/i)?.[1];
      return { name: cleanName(n) ?? b.name, size: (sz && pw.size(sz)) ?? b.size };
    },
  },
  "rapidcloud.cc": {
    isPremiumOnly: (r, base) => />\s*You're attempting to download a|purchase an access to this file for just/i.test(r.text ?? "") || base(r),
  },
  "rapidx.cloud": {
    noSize: true,
    checkErrors(r, base) {
      base(r);
      const t = r.text ?? "";
      if (/>\s*Downloads are temporarily disabled due to site maintenance/i.test(t)) throw pw.retry(1800, "Downloads are temporarily disabled due to site maintenance");
      if (/>\s*We will be back shortly/i.test(t)) throw pw.retry(1800, "Website is under maintenance");
    },
  },
  "rarefile.net": {
    isOffline: (r, base) => />\s*(?:This server has crashed|No such file with this filename)/i.test(r.text ?? "") || base(r),
  },
  "rarlink.com": {
    isPremiumOnly: (r, base) => />\s*This file is available for[^<]*Premium Users only/i.test(r.text ?? "") || base(r),
  },
  "restfilee.com": {
    findFormDownload1(h, base) {
      const f = base(h);
      if (f) { xfs.removeField(f, "method_free"); xfs.setField(f, "method_free", "Free Download"); }
      return f;
    },
  },
  "safedock.io": {
    scanInfo: (h, u, id) => xfs.scanInfo(h.replace(/<div[^>]*id\s*=\s*"Prem_traffic"[^>]*>[\s\S]*?<\/div>/gi, ""), u, id),
  },
  "sama-share.com": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const n = !b.name && h.match(/<img id="img-preview"[^>]+alt="([^<>"]+)"/i)?.[1];
      const sz = !b.size && h.match(/<li>size : (\d+(?:[.,]\d+)? [A-Za-z]+)/i)?.[1];
      return { name: cleanName(n) ?? b.name, size: (sz && pw.size(sz)) ?? b.size };
    },
  },
  "sharebit-upload.com": {
    noSize: true,
    isOffline: (r, base) => />\s*Downloading this file, you break DMCA/i.test(r.text ?? "") || base(r),
  },
  "sharemods.com": {
    getDllink: (h, u, base) => h.match(/href="(https:\/\/[^"]+)"\s*id="downloadbtn"/i)?.[1] ?? base(h),
    async direct(url, password, base) {
      let res = await pw.get(url.href);
      if (xfs.isOffline(res)) throw pw.gone();
      const info = xfs.scanInfo(res.text, url, xfs.fuid(url));
      xfs.checkErrors(res, xfs.isPremiumOnly);
      const f1 = xfs.findFormDownload1(res.text);
      if (f1) { res = await pw.post(f1.action ? (pw.url(f1.action, res.url)?.href ?? res.url) : res.url, f1.fields, { headers: { Referer: res.url } }); xfs.checkErrors(res, xfs.isPremiumOnly); }
      const f2 = xfs.findFormDownload2(res.text);
      if (f2) { res = await pw.post(f2.action ? (pw.url(f2.action, res.url)?.href ?? res.url) : res.url, f2.fields, { headers: { Referer: res.url } }); xfs.checkErrors(res, xfs.isPremiumOnly); }
      const next = res.text.match(/href="(https:\/\/[^"]+)"[^>]*class="btn btn-primary"/i)?.[1];
      if (!next) return base();
      const step = await pw.get(next, { headers: { Referer: res.url } });
      const vf = pw.forms(step.text).find(f => f.id === "vform");
      if (!vf) return { url: step.url, headers: { Referer: res.url }, connections: 1, name: info.name };
      const key = (vf.html + step.text).match(/data-sitekey=["']([^"']+)["']/i)?.[1];
      if (!key) throw pw.error("sharemods.com did not give a CAPTCHA key");
      xfs.setField(vf, "cf-turnstile-response", await pw.captcha({ kind: "turnstile", siteKey: key, page: step.url }));
      const fin = await pw.post(vf.action ? (pw.url(vf.action, step.url)?.href ?? step.url) : step.url, vf.fields, { headers: { Referer: step.url }, follow: false });
      const loc = fin.headers?.location;
      if (!loc) throw pw.error("sharemods.com did not give a download link");
      return { url: pw.url(loc, step.url)?.href ?? loc, headers: { Referer: step.url }, connections: 1, name: info.name };
    },
  },
  "skyve.io": {
    getDllink: (h, u, base) => h.match(/<a href="(https?:\/\/[^"]+)" class="dButton"/i)?.[1] ?? base(h),
  },
  "storagely.com": { noSize: true },
  "streama2z.com": {
    checkErrors(r, base) {
      if (/>\s*Download disabled!/i.test(r.text ?? "")) throw pw.error("Uploader has disabled downloads for this file");
      base(r);
    },
    getDllink: (h, u, base) => h.match(/\('mp4link'\)\.value='(https?:\/\/[^'"]+)'/i)?.[1] ?? base(h),
  },
  "streambolt.tv": {
    async direct() { throw pw.error("streambolt.tv uses unsupported MTCaptcha"); },
  },
  "streamdav.com": {
    scanInfo(h, u, id, b) {
      const n = h.match(/>\s*Name\s*<\/th>\s*<td>([^<]+)<\/td>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    getDllink: (h, u, base) => h.match(/<source src="(https?:\/\/[^"]+)"[^>]*type="video\/mp4/i)?.[1] ?? base(h),
  },
  "subyshare.com": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const sz = h.match(/<span class="label label-warning"[^>]*>([^<]+)<\/span>/i)?.[1];
      return sz ? { name: b.name, size: pw.size(pw.unescape(sz)) ?? b.size } : b;
    },
    regexWaittime: (h, base) => h.match(/id="countdown"[^>]*>[^<]*<[^>]*>(\d+)<\/span>/i)?.[1] ?? base(h),
    isPremiumOnly: (r, base) => />\s*Please Upgrade to premium account to download this file/i.test(r.text ?? "") || base(r),
    isPasswordProtected: (h, f, base) => /placeholder\s*=\s*"Put File's Password"|<b>\s*(?:Password|密码|mot de passe|Mật khẩu|пароля)\s*<\/b>/i.test(h ?? "") || base(h, f),
    async handleCaptcha(h, f, u, base) {
      if (f && /\/captchas\//i.test(h ?? "")) {
        const raw = h.match(/(\/captchas\/[^<>"']*)/i)?.[1];
        if (raw) {
          const code = (await pw.captcha({ kind: "image", image: pw.url(raw, u)?.href ?? raw, page: u })).toLowerCase().replace(/0/g, "o");
          xfs.setField(f, "code", code);
          return true;
        }
      }
      return base(h, f, u);
    },
    checkErrors(r, base) {
      const t = r.text ?? "";
      if (/we do not support downloading from Dedicated servers|Please download from your PC without using any above services/i.test(t) || /\/\?op=payments/i.test(r.url ?? "")) {
        throw pw.retry(300, "VPN/Proxy/VPS blocked by subyshare.com");
      }
      if (/>\s*The owner of this file blocked you to download it/i.test(t)) throw pw.error("The owner of this file blocked you to download it");
      if (/>\s*You do no have enough traffic to download this file/i.test(t)) throw pw.retry(300, "Traffic limit reached");
      if (/>\s*You have reached downloads limit today for free type/i.test(t)) throw pw.retry(3600, "Daily free download limit reached");
      if (/<title>\s*Expired\s*<\/title>|>\s*Your download link is expired/i.test(t)) throw pw.retry(60, "Your download link is expired");
      base(r);
    },
  },
  "takefile.link": {
    isOffline(r, base) {
      if (/\/upgrade\b/i.test(r.url ?? "")) return true;
      return base(r);
    },
    checkErrors(r, base) {
      base(r);
      if (/class="price"/i.test(r.text ?? "")) throw pw.error("This file is only available for premium users");
    },
  },
  "terabytez.org": {
    fuid: (u, base) => u.path.match(/^\/([a-f0-9]{16})(?:\/|$)/i)?.[1] ?? base(u),
    scanInfo(h, u, id, b) {
      const sz = h.match(/<span>Size\s*<b>(\d+[^<]+)<\/b>/i)?.[1];
      const n = h.match(/class="name"[^>]*>\s*(?:<!--)?<h4>([^<]+)<\/h4>/i)?.[1];
      return { name: cleanName(n) ?? b.name, size: (sz && pw.size(sz)) ?? b.size };
    },
  },
  "thefileslocker.com": { noSize: true },
  "tiny-files.com": {
    fuid: u => u.path.match(/^\/([a-f0-9]+)/i)?.[1] ?? null,
    checkErrors(r, base) {
      base(r);
      if (/>\s*File not exists/i.test(r.text ?? "")) throw pw.retry(300, "Server error: File not exists");
    },
    async handleCaptcha(h, f, u, base) {
      const key = h.match(/grecaptcha\.execute\('([^<>"']+)'/)?.[1];
      if (f && /googletoken/i.test(f.html ?? "") && key) {
        xfs.setField(f, "googletoken", await pw.captcha({ kind: "recaptcha2", siteKey: key, page: u, invisible: true }));
        return true;
      }
      return base(h, f, u);
    },
  },
  "transfaze.com": { noSize: true },
  "turbovid.org": {
    checkErrors(r, base) {
      if (/Video no available at the moment\s*</i.test(r.text ?? "")) throw pw.retry(300, "Video not available at the moment");
      base(r);
    },
  },
  "ubiqfile.com": {
    scanInfo(h, u, id, b) {
      const n = b.name ?? cleanName(h.match(/class="paneld">([^<>"]+)\[\d+\.\d+ [A-Za-z]{2,5}\]<\/div>/i)?.[1] ?? h.match(/name=description content="Download File ([^<>"]+)"/i)?.[1]);
      const sz = h.match(/>\s*Size\s*:\s*(\d+[^<]+)<\/div>/i)?.[1];
      return { name: n, size: (sz && pw.size(sz)) ?? b.size };
    },
    isPremiumOnly: (r, base) => />\s*This file is not available for free download/i.test(r.text ?? "") || base(r),
    async handleCaptcha(h, f, u, base) {
      if (f && /\/captchas\//i.test(h ?? "")) {
        const raw = h.match(/https?:\/\/[^"'\s<>]+\/captchas\/[^"'\s<>]+/i)?.[0] ?? h.match(/(\/captchas\/[a-z0-9]+\.jpe?g)/i)?.[1];
        if (raw) {
          xfs.setField(f, "code", await pw.captcha({ kind: "image", image: pw.url(raw, u)?.href ?? raw, page: u }));
          return true;
        }
      }
      if (/\/\/\s*grecaptcha\.execute\(\);/.test(h ?? "")) return false;
      return base(h, f, u);
    },
  },
  "up-load.io": { noSize: true },
  "up4stream.com": {
    regexWaittime: (h, base) => h.match(/Wait\s*<span[^>]*>(\d+)<\/span>\s*seconds/i)?.[1] ?? base(h),
  },
  "upload-4ever.com": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const sz = !b.size && h.match(/You have requested <span class="text-info">[^<>"]+<\/span>\s*\((\d+(?:\.\d{1,2})? [A-Za-z]+)\)/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) } : b;
    },
  },
  "upload.tn": {
    noSize: true,
    checkErrors(r, base) {
      base(r);
      const w = (r.text ?? "").match(/<br>\s*Wait\s*<h2>([^<]*)<\/h2>\s*before the next download/i)?.[1];
      if (w) throw pw.retry(waitSec(w), "Download limit reached");
    },
  },
  "upload42.com": {
    scanInfo(h, u, id, b) {
      const n = !b.name && h.match(/<h2>File\s*:?\s*<font[^>]*>([^<>"]+)</i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
  },
  "uploadbank.com": {
    scanInfo(h, u, id, b) {
      const n = !b.name && h.match(/<b>Name\s*:([^<>"]+)<\/b>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
  },
  "uploadbox.io": {
    regexWaittime: (h, base) => base(h) ?? h.match(/<span[^>]*class="seconds count"[^>]*>\s*(\d+)/i)?.[1] ?? null,
    scanInfo(h, u, id, b) {
      const sz = h.match(/images_slide\/file_down\.png"[^>]*>[^<]+<br \/><span [^>]+>\(([^<]+)\)<\/span/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
  },
  "uploadboy.com": {
    fuid: u => u.path.match(/^\/(?:embed-|direct\/)?([a-z0-9]{12})(?:\/|$)/i)?.[1] ?? null,
    regexWaittime: (h, base) => base(h) ?? h.match(/class="count">\s*(\d+)\s*<\/span>/i)?.[1] ?? null,
    getDllink: (h, u, base) => h.match(/(https?:\/\/[^/]+\/d\/[a-z0-9]{12}\/[^<>"']+)/i)?.[1] ?? base(h),
    async handleCaptcha(h, f, u, base) {
      if (f && /grecaptcha\.render/i.test(f.html ?? "")) {
        const key = (f.html + h).match(/data-sitekey=["']([^"']+)["']|'sitekey'\s*:\s*'([^']+)'/i);
        if (key) { xfs.setField(f, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: key[1] ?? key[2], page: u })); return true; }
      }
      return base(h, f, u);
    },
  },
  "uploadcloud.pro": {
    isPremiumOnly: (r, base) => />\s*This file is available for/i.test(r.text ?? "") || base(r),
  },
  "uploadhub.ws": {
    checkErrors(r, base) {
      base(r);
      if (/Download & Install Our FREE Rapid Download Manager|Visit Your UploadHUB Download Link\s*</i.test(r.text ?? "")) {
        throw pw.error("File is only downloadable via UploadHUB download manager");
      }
    },
  },
  "uploadking.net": { noSize: true },
  "uploadmall.com": {
    scanInfo(h, u, id, b) {
      const n = h.match(/<h1 class=[^>]*>([^<]+)<\/h1>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
  },
  "uploadrar.com": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const sz = h.match(/<p>\s*size\s*:\s*([0-9.]+(?:\s+|&nbsp;)?(?:KB|MB|GB))/i)?.[1];
      return sz ? { name: b.name, size: pw.size(pw.unescape(sz)) ?? b.size } : b;
    },
    getDllink: (h, u, base) => (xfs.findFormDownload2(h) ? null : base(h)),
  },
  "uploady.io": {
    regexWaittime: (h, base) => h.match(/var\s*timeleft\s*=\s*(?:parseInt\(")?(\d+)/i)?.[1] ?? h.match(/id\s*=\s*"wait-time"[^>]*>\s*(\d+)/i)?.[1] ?? base(h),
    isPremiumOnly: (r, base) => /As a Guest user, you can download files up to|>\s*This file is only available to Premium users\./i.test(r.text ?? "") || base(r),
    checkErrors(r, base) {
      const t = r.text ?? "";
      const m = t.match(/Delay between downloads must not be less than (\d+) minutes?/i)?.[1];
      if (m) throw pw.retry(Number(m) * 60, "Download limit reached");
      const s = t.match(/id="secleft"[^<]*left="(\d+)/i)?.[1];
      if (s) throw pw.retry(Number(s), "Download limit reached");
      base(r);
    },
    async direct(url) {
      let res = await pw.get(url.href);
      if (xfs.isOffline(res)) throw pw.gone();
      const info = xfs.scanInfo(res.text, url, xfs.fuid(url));
      const f1 = xfs.findFormDownload1(res.text);
      if (!f1) throw pw.error("uploady.io did not give a download link");
      const cd = await pw.get(pw.url("?start_countdown=1", res.url).href, { headers: { Accept: "*/*", Referer: res.url } });
      const rand = xfs.json(cd, "uploady.io")?.rand;
      if (!rand) throw pw.error("uploady.io did not give a countdown token");
      xfs.setField(f1, "rand", String(rand));
      const w = Number(res.text.match(/var\s*timeleft\s*=\s*(?:parseInt\(")?(\d+)/i)?.[1] ?? res.text.match(/id\s*=\s*"wait-time"[^>]*>\s*(\d+)/i)?.[1] ?? xfs.regexWaittime(res.text) ?? 0);
      if (w > 0) await pw.wait(w, `uploady.io: ${w} s`);
      res = await pw.post(f1.action ? (pw.url(f1.action, res.url)?.href ?? res.url) : res.url, f1.fields, { headers: { Referer: res.url } });
      const f2 = xfs.findFormDownload2(res.text);
      if (!f2) throw pw.error("uploady.io did not give a download link");
      await xfs.handleCaptcha(res.text, f2, res.url);
      res = await pw.post(f2.action ? (pw.url(f2.action, res.url)?.href ?? res.url) : res.url, f2.fields, { headers: { Referer: res.url } });
      const dllink = xfs.getDllink(res.text, res.url, ["uploady.io", "uploady.to"]);
      if (!dllink) throw pw.error("uploady.io did not give a download link");
      return { url: dllink, headers: { Referer: res.url }, connections: 1, name: info.name };
    },
  },
  "uppit.com": { noSize: true },
  "userscloud.com": {
    scanInfo(h, u, id, b) {
      const sz = h.match(/File size:\s*([^<>"]+)</i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
    isPasswordProtected: (h, f, base) => base(h, f) || (/>\s*Password\s*Protected\s*</i.test(h ?? "") && f && xfs.fieldValue(f, "password") !== null),
    isOffline: (r, base) => />\s*(?:The file is no longer available|The file you are trying to download is no longer available)/i.test(r.text ?? "") || base(r),
  },
  "userupload.net": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const n = b.name ?? cleanName(h.match(/class="zmdi zmdi-file visible-xs"><\/i>([^<>"]+)</i)?.[1] ?? h.match(/class="name">\s*<h4>([^<>"]+)</i)?.[1]);
      const sz = !b.size && h.match(/<strong>Size:<\/strong>([^<>"]+)<\/li>/i)?.[1];
      return { name: n, size: (sz && pw.size(sz)) ?? b.size };
    },
  },
  "veev.to": {
    fuid: (u, base) => u.path.match(/^\/[de]\/([A-Za-z0-9]+)(?:\/|$)/i)?.[1] ?? base(u),
    scanInfo(h, u, id, b) {
      const n = h.match(/<h4>([^<]+)<\/h4>/i)?.[1];
      const sz = h.match(/<i class="fa-solid fa-floppy-disk[^"]*"><\/i>([^<]+)</i)?.[1];
      return { name: cleanName(n) ?? b.name, size: (sz && pw.size(sz)) ?? b.size };
    },
    isOffline: (r, base) => /<title>Watch video - Veev\.to<\/title>|>\s*File not found/i.test(r.text ?? "") || base(r),
    async direct(url) {
      const res = await pw.get(url.href);
      if (/<title>Watch video - Veev\.to<\/title>|>\s*File not found/i.test(res.text ?? "") || xfs.isOffline(res)) throw pw.gone();
      const info = xfs.scanInfo(res.text, url, xfs.fuid(url));
      const dlform = pw.forms(res.text).find(f => /\/dl\b/i.test(f.action ?? ""));
      if (!dlform) throw pw.error("Uploader has disabled downloads for this file");
      const key = res.text.match(/sitekey\s*:\s*"([^"]+)"/i)?.[1];
      const token = key ? await pw.captcha({ kind: "turnstile", siteKey: key, page: res.url }) : null;
      const pre = [["op", "ae"], ["cmd", "aet"], ["t", "1"], ["e", "1"], ["n", "propellerads"], ["wc", "0"], ["h", ""], ["u", "25"]];
      if (token) { pre.push(["cf-turnstile-response", token], ["g-recaptcha-response", token]); xfs.setField(dlform, "cf-turnstile-response", token); xfs.setField(dlform, "g-recaptcha-response", token); }
      const r1 = await pw.post(res.url, pre, { headers: { Referer: res.url } });
      if (xfs.json(r1, "veev.to")?.status !== "success") throw pw.error("Wrong CAPTCHA");
      const r2 = await pw.post(pw.url(dlform.action, res.url)?.href ?? res.url, dlform.fields, { headers: { Referer: res.url }, follow: false });
      const loc = r2.headers?.location;
      if (!loc) throw pw.error("veev.to did not give a download link");
      return { url: pw.url(loc, res.url)?.href ?? loc, headers: { Referer: res.url }, connections: 8, name: info.name };
    },
  },
  "vidello.net": {
    scanInfo(h, u, id, b) {
      const n = h.match(/[^>]*>Download ([^<]+)<\/th>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    getDllink: (h, u, base) => h.match(/href="(https?:\/\/[^"]+)" class="btn btn-light btn-lg d-inline-flex/i)?.[1] ?? base(h),
    async handleCaptcha(h, f, u, base) {
      if (f && /class="g-recaptcha btn btn-warning d-inline-flex align-items-center/i.test(f.html ?? "")) return false;
      return base(h, f, u);
    },
  },
  "vidhide.com": {
    fuid: (u, base) => u.path.match(/^\/(?:f|v|file|embed)\/([a-z0-9]{12})(?:\/|$)/i)?.[1] ?? base(u),
    scanInfo(h, u, id, b) {
      const n = h.match(/<h3[^>]*>\s*Download([^<]*)<\/h3>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    checkErrors(r, base) {
      base(r);
      const t = r.text ?? "";
      if (/>\s*Video embed restricted for this domain/i.test(t)) throw pw.error("Video embed restricted for this domain");
      const msg = t.match(/<div class="text-danger text-center[^"]*"[^>]*>([^<]+)<\/div>/i)?.[1];
      if (msg) throw pw.error(pw.unescape(msg).trim());
    },
  },
  "vinovo.to": {
    fuid: (u, base) => u.path.match(/\/([a-z0-9]{12,})(?:\/|$)/i)?.[1] ?? base(u),
    scanInfo(h, u, id, b) {
      const n = h.match(/<h3>([^<]+)<\/h3>/i)?.[1] ?? h.match(/<title>([^<]+) - VINOVO<\/title>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    isOffline: (r, base) => />\s*Video not found/i.test(r.text ?? "") || base(r),
    async direct(url) {
      const id = url.path.match(/\/([a-z0-9]{12,})(?:\/|$)/i)?.[1];
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (/>\s*Video not found/i.test(res.text ?? "") || xfs.isOffline(res)) throw pw.gone();
      const name = cleanName(res.text.match(/<h3>([^<]+)<\/h3>/i)?.[1] ?? res.text.match(/<title>([^<]+) - VINOVO<\/title>/i)?.[1]);
      const token = res.text.match(/name="token" content="([a-f0-9]{32})"/i)?.[1];
      if (!token) throw pw.error("vinovo.to did not give a download token");
      let cdn = res.text.match(/data-base="(http[^"]+)"/i)?.[1] ?? null;
      const key = res.text.match(/data-sitekey="(0x[^"]+)"/i)?.[1] ?? null;
      const hdrs = { Origin: url.origin, Referer: `${url.origin}/e/${id}`, "X-Requested-With": "XMLHttpRequest" };
      const r1 = await pw.post(`${url.origin}/api/file/url/${id}`, [["recaptcha", ""], ["token", token]], { headers: hdrs });
      const j1 = xfs.json(r1, "vinovo.to");
      if (String(j1?.status).toLowerCase() !== "ok") throw pw.error(j1?.message || "Failed to prepare download link");
      if (key) {
        if (!cdn) throw pw.error("vinovo.to did not give a CDN server");
        const cap = await pw.captcha({ kind: "turnstile", siteKey: key, page: res.url });
        const r2 = await pw.post(`${url.origin}/api/file/urldown/${id}`, [["captcha", cap], ["token", token]], { headers: hdrs });
        const j2 = xfs.json(r2, "vinovo.to");
        if (String(j2?.status).toLowerCase() !== "ok" || !j2?.url) throw pw.error(j2?.message || "Failed to generate download link");
        await pw.wait(3, "vinovo.to: 3 s");
        const dl = `${cdn}/download/${j2.url}`;
        return { url: dl.includes("?") ? dl : `${dl}?a=0&r=`, headers: { Referer: res.url }, connections: 8, name };
      }
      if (!cdn) {
        const emb = await pw.get(`${url.origin}/e/${id}`, { headers: { Referer: res.url } });
        cdn = emb.text.match(/data-base="(http[^"]+)"/i)?.[1] ?? null;
      }
      if (!cdn || !j1?.token) throw pw.error("vinovo.to did not give a stream link");
      return { url: `${cdn}/stream/${j1.token}`, headers: { Referer: `${url.origin}/e/${id}` }, connections: 8, name };
    },
  },
  "vipr.im": imgRule,
  "vtube.network": {
    noSize: true,
    scanInfo(h, u, id, b) {
      const n = h.match(/<h3 [^>]*>Watch ([^<]+)<\/h3>/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
    isOffline: (r, base) => /\/assets\/bge2\.jpg/i.test(r.text ?? "") || base(r),
  },
  "wayshare.cc": {
    getDllink(h, u, base) {
      const d = base(h) ?? h.match(/<a[^>]*href="(https?:\/\/[^"]+)"[^>]*><i[^>]*data-feather="download"/i)?.[1] ?? null;
      if (d && /\/video\.mp4/i.test(d) && (xfs.findFormDownload1(h) || xfs.findFormDownload2(h) || /<h3>\s*Preview video\s*<\/h3>/i.test(h))) return null;
      return d;
    },
  },
  "worldbytez.net": {
    noSize: true,
    fuid: (u, base) => (u.query.op === "login" && /^[a-z0-9]+$/i.test(u.query.redirect ?? "") ? u.query.redirect : base(u)),
    async direct(url, password, base) {
      try { return await base(); } catch (e) {
        if (e.refusal?.kind === "error" && /answered with a page without a download link/.test(e.refusal.text ?? "")) throw pw.error("This file is only available for premium users");
        throw e;
      }
    },
  },
  "wupfile.com": { noSize: true },
  "wyslij.net": {
    scanInfo(h, u, id, b) {
      const sz = h.match(/>\s*Rozmiar pliku\s*<\/span>\s*<\/div>\s*<div class="col-xl-8">\s*<p class="text-muted fs-14">([^<]+)<\/p>/i)?.[1];
      return sz ? { name: b.name, size: pw.size(sz) ?? b.size } : b;
    },
  },
  "ximagesharing.com": imgNoSize,
  "xtapes.porn": {
    scanInfo(h, u, id, b) {
      const n = h.match(/<h1>([^<]+)/i)?.[1] ?? h.match(/<h2>([^<]+)/i)?.[1];
      return n ? { name: cleanName(n), size: b.size } : b;
    },
  },
  "xxembed.com": {
    noReport: true,
    noSize: true,
    isOffline: (r, base) => /<h2>Download video<\/h2>/i.test(r.text ?? "") || base(r),
  },
  "youdbox.site": {
    fuid: (u, base) => u.path.match(/^\/mp3embed-([a-z0-9]{12})/i)?.[1] ?? base(u),
  },
};
