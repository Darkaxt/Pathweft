// Shared KernelVideoSharing (KVS) handler. After JDownloader's KernelVideoSharingComV2.java.
const c = use("filehosts2-common");

const NON_VIDEO_HEAD = /^\/(?:categories|category|models|model|pornstars|pornstar|channels|channel|tags|tag|search|albums|album|playlists|playlist|members|member|community|login|signup|register|upload|contact|terms|privacy|dmca|about|faq|rss|feed|top-rated|most-popular|latest-updates|random|get_file|login-required|feedback|2257)\b/i;

const PATTERNS = {
  default: url => /^\/(?:embed\/\d+\/?|videos?\/\d+\/[a-z0-9\-_%]+\/?|videos\/[a-z0-9\-_%]+\/?)$/i.test(url.path),
  no_videos: url => /^\/(?:embed\/\d+\/?|\d+\/[a-z0-9\-_%]+\/?)$/i.test(url.path),
  no_id: url => /^\/(?:embed\/\d+\/?|videos?\/[a-z0-9\-_%]+\/?)$/i.test(url.path),
  no_videos_no_id: url => /^\/(?:embed\/\d+\/?|[a-z0-9][a-z0-9\-_%]{2,}\/?)$/i.test(url.path) && !NON_VIDEO_HEAD.test(url.path),
  numbers: url => /^\/(?:embed\/\d+\/?|\d+\/?)$/i.test(url.path),
  all: url => /^\/(?:embed\/\d+\/?|videos?\/\d+\/[a-z0-9\-_%]+\/?|videos?\/[a-z0-9\-_%]+\/?|\d+\/[a-z0-9\-_%]+\/?|\d+\/?)$/i.test(url.path),
};

const OFFLINE_RE = /location\.href\s*=\s*'\/404\.php'|>\s*(?:Sorry, this video was deleted per copyright owner request|Video has been removed due to a violation of the Terms and Conditions|Deleted by the owner request|This video has been removed|Video removed due to DMCA|Video is not found|DMCA Takedown, This video was deleted per|This video no longer exists|The video has been deleted|This Video Is No Longer Available|Video removed at request of the owner)/i;

const PRIVATE_PATTERNS = [
  "This video is a private video uploaded by",
  "Only active members can watch private videos",
  "This is a private video. You must be",
  "Das ist ein privates Video des Benutzers",
  "Zugang zu den privaten Videos haben nur registrierte Benutzer",
  "Es el video privado del usuario",
  "Este video privado e de usuario",
  "Seulement les utilisateurs enregistrés du site peuvent avoir",
  "So os usuarios registados no sitio podem ter acesso aos videos privados",
  "Questo è il video personale dell'utente",
  "Solo gli utenti iscritti al sito possono avere l'accesso ai video personali",
  "Cette vidéo est privée d'utilisateur",
  "Это личное видео пользователя",
  "Только зарегистрированные пользователи сайта могут иметь доступ к личным видео",
];

function safeDecode(s) {
  try { return decodeURIComponent(s); } catch { return s; }
}

function calcSeed(licenseCode, hashRange) {
  let fb = "";
  for (let i = 0; i < licenseCode.length; i++) {
    const ch = licenseCode[i];
    if (ch === "$") continue;
    const v = parseInt(ch, 10);
    if (isNaN(v)) return null;
    fb += v !== 0 ? ch : "1";
  }
  const j = Math.floor(fb.length / 2);
  const k = parseInt(fb.slice(0, j + 1), 10);
  const l = parseInt(fb.slice(j), 10);
  const fi = (Math.abs(l - k) + Math.abs(k - l)) * 2;
  const s = String(fi);
  const lim = Math.floor(hashRange / 2) + 2;
  let m = "";
  for (let g2 = 0; g2 < j + 1; g2++) {
    for (let h = 1; h <= 4; h++) {
      let n = parseInt(licenseCode[g2 + h], 10) + parseInt(s[g2], 10);
      if (isNaN(n)) return null;
      if (n >= lim) n -= lim;
      m += String(n);
    }
  }
  return m;
}

function decryptHash(videoUrl, licenseCode, hashRange = 16) {
  const parts = videoUrl.split("/");
  if (parts.length < 8) return null;
  const seg = parts[7];
  if (!seg || seg.length < 2 * hashRange) return null;
  let hash = seg.slice(0, 2 * hashRange).split("");
  const rest = seg.slice(2 * hashRange);
  const seed = calcSeed(licenseCode, hashRange);
  if (!seed) return null;
  for (let k = hash.length - 1; k >= 0; k--) {
    let l = k;
    for (let m = k; m < seed.length; m++) l += parseInt(seed[m], 10);
    while (l >= hash.length) l -= hash.length;
    const tmp = hash[k];
    hash[k] = hash[l];
    hash[l] = tmp;
  }
  parts[7] = hash.join("") + rest;
  let res = parts.slice(2).join("/");
  if (videoUrl.endsWith("/") && !res.endsWith("/")) res += "/";
  return res;
}

function decryptUrl(raw, licenseCode) {
  if (!raw) return null;
  if (raw.startsWith("function/0/")) {
    return licenseCode ? decryptHash(raw, licenseCode, 16) : null;
  }
  return raw;
}

function parseQuality(str) {
  if (!str) return -1;
  const m = String(str).match(/^(\d{3,4})p?/i);
  if (m) return parseInt(m[1], 10);
  const u = String(str).toUpperCase();
  if (u === "4K") return 2160;
  if (u === "2K") return 1440;
  if (u === "FHD" || u === "HD") return 1080;
  if (u === "HQ") return 720;
  return -1;
}

function qualityFromUrl(u) {
  const m = String(u).match(/_(\d{3,4})p?\.(?:mp4|flv|webm)/i) || String(u).match(/(\d{3,4})p/i);
  return m ? parseInt(m[1], 10) : -1;
}

function getPrivateMessage(html) {
  for (const t of PRIVATE_PATTERNS) {
    if (html.indexOf(t) !== -1) return t;
  }
  if (/class="sponsor"/.test(html) && />\s*VISIT OFFICIAL SITE/i.test(html)) {
    return "Sponsored content or unavailable video";
  }
  return null;
}

function isExcludedUrl(u, html) {
  if (/_preview(?:_big)?\.mp4|_trailer\.mp4|jpg\/$|\/embed\//i.test(u)) return true;
  const esc = u.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  if (new RegExp(`(?:preview_url|event_reporting)[a-z0-9_]*\\s*:\\s*['"]${esc}`, "i").test(html)) return true;
  return false;
}

function cleanTitle(raw, siteName) {
  if (!raw) return null;
  let t = pw.unescape(raw).trim();
  if (!t || /^related videos$/i.test(t)) return null;
  const base = siteName.replace(/\.[a-z]{2,}$/i, "").replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  const full = siteName.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  t = t.replace(new RegExp(`\\s*(?:-|\\\||/)\\s*(?:${full}|${base})\\s*$`, "i"), "").trim();
  if (!t || /^related videos$/i.test(t)) return null;
  return /\.(mp4|flv|webm)$/i.test(t) ? t : `${t}.mp4`;
}

function extractTitle(html, url, siteName) {
  const candidates = [
    html.match(/<meta\s+property="og:title"\s+content="([^"]+)"/i)?.[1],
    html.match(/<h1[^>]*>([^<]+)<\/h1>/i)?.[1],
    html.match(/<title>([^<]+)<\/title>/i)?.[1],
  ];
  for (const raw of candidates) {
    const t = cleanTitle(raw, siteName);
    if (t) return t;
  }
  const slug = url.path.replace(/\/$/, "").split("/").pop();
  if (slug && slug !== "embed") {
    return `${safeDecode(slug).replace(/-/g, " ").trim()}.mp4`;
  }
  return "video.mp4";
}

// A list of pieces, not a file, wherever the address says so.
const isStream = address => /\.m3u8/i.test(address);

function extractDirect(html, baseUrl, siteName) {
  const licenseCode = html.match(/license_code\s*:\s*'([^']+)'/)?.[1] || null;
  let sawHls = false;
  let bestUrl = null;
  let bestQ = -2;

  const consider = (raw, qHint) => {
    if (!raw) return;
    const dec = decryptUrl(pw.unescape(raw).replace(/\\\//g, "/").trim(), licenseCode);
    if (!dec || isExcludedUrl(dec, html)) return;
    if (isStream(dec)) { sawHls = true; return; }
    const abs = dec.startsWith("http") ? dec : pw.url(dec, baseUrl)?.href;
    if (!abs || !/^https?:\/\//i.test(abs)) return;
    const q = qHint > 0 ? qHint : qualityFromUrl(abs);
    if (!bestUrl || q > bestQ) { bestUrl = abs; bestQ = q; }
  };

  // 1. sources: [...]
  const srcBlock = html.match(/sources\s*:\s*(\[[\s\S]*?\])/)?.[1];
  if (srcBlock) {
    for (const m of srcBlock.matchAll(/'file'\s*:\s*'(https?:\/\/[^<>'"]+)'/g)) consider(m[1], -1);
  }

  // 2. Named quality pairs: video_url_text: '720p' + video_url: '...'
  for (const m of html.matchAll(/([a-z0-9_]+)_text\s*:\s*'(\d+p?(?:\s*(?:HD|FHD|HQ|2K|4K))?|(?:HD|FHD|HQ|2K|4K))'/gi)) {
    const varName = m[1];
    const q = parseQuality(m[2]);
    const u = html.match(new RegExp(varName + "\\s*:\\s*'((?:http|/|function/0/)[^<>\"']*?)'"))?.[1];
    if (u) consider(u, q);
  }

  // 3. Direct video_url / video_alt_url* (single quotes, double quotes .mp4, or JSON)
  if (!bestUrl) {
    for (const m of html.matchAll(/video(?:_alt)?_url\d*\s*:\s*'((?:http|\/|function\/0\/)[^<>'"]+)'/g)) consider(m[1], -1);
    for (const m of html.matchAll(/"video_url"\s*:\s*"((?:https?:\\?\/\\?\/)[^"]+)"/g)) consider(m[1], -1);
    for (const m of html.matchAll(/video_url\s*:\s*"(https?:\/\/[^"]+\.mp4[^"]*)"/g)) consider(m[1], -1);
  }

  // 4. function/0/ get_file
  if (!bestUrl) {
    for (const m of html.matchAll(/(function\/0\/https?:\/\/[A-Za-z0-9.\-/]+\/get_file\/[^<>'"]+?)(?:&amp|'|"|\s)/g)) {
      consider(m[1], -1);
    }
  }

  // 5. Uncrypted /get_file/ or <source src="...">
  if (!bestUrl) {
    for (const m of html.matchAll(/((?:https?:\/\/[A-Za-z0-9.\-/]+)?\/get_file\/[^<>'"]+?)(?:'|")/g)) consider(m[1], -1);
    for (const m of html.matchAll(/<source[^>]*?src="(https?:\/\/[^<>"]+)"[^>]*?type=["']video\/[a-z0-9]+["']/gi)) consider(m[1], -1);
  }

  if (bestUrl) return { url: bestUrl };
  if (sawHls) return { hlsOnly: true, msg: `${siteName} only streams this video` };
  return { unknown: true };
}

function isStartPage(resUrl) {
  const p = pw.url(resUrl)?.path;
  return !p || p === "/";
}

// Some sites send a removed video's address on to another video.
function movedElsewhere(site, url, resUrl) {
  if (!site.sameSlug) return false;
  const slug = url.path.replace(/\/+$/, "").split("/").pop();
  return !(pw.url(resUrl)?.path || "").includes(slug);
}

// The site's own player page, when the video's page only frames it.
function ownEmbed(html, baseUrl) {
  const src = html.match(/<iframe[^>]*src\s*=\s*"(https?:\/\/[^"]+\/embed\/[^"]+)"/i)?.[1];
  const embed = src && pw.url(pw.unescape(src));
  const page = pw.url(baseUrl);
  return embed && page && embed.host === page.host && embed.path !== page.path ? embed.href : null;
}

function createKvsSite(site) {
  const patternKey = site.pattern || "default";
  const matchFn = typeof site.takes === "function" ? site.takes : (PATTERNS[patternKey] || PATTERNS.default);
  const siteName = site.name || site.host || "Video site";
  const connections = site.connections ?? 1;

  const findLink = (html, baseUrl) => {
    if (typeof site.extract === "function") {
      const custom = site.extract(html, baseUrl, siteName);
      if (custom?.url && isStream(custom.url)) return { hlsOnly: true, msg: `${siteName} only streams this video` };
      if (custom) return custom;
    }
    return extractDirect(html, baseUrl, siteName);
  };

  return {
    takes: url => !NON_VIDEO_HEAD.test(url.path) && matchFn(url),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || /\/4(?:04|10)\.php/i.test(pw.url(res.url)?.path || "") || OFFLINE_RE.test(res.text)) {
        return c.listRow(url.href, null, null, true);
      }
      if (res.status >= 500 || res.status === 403 || isStartPage(res.url) || movedElsewhere(site, url, res.url)) return c.listRow(url.href, null, null, false);
      if (getPrivateMessage(res.text)) return c.listRow(url.href, extractTitle(res.text, url, siteName), null, false);
      const found = findLink(res.text, res.url || url.href);
      if (found.unknown && !ownEmbed(res.text, res.url || url.href)) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, extractTitle(res.text, url, siteName), null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      if (res.gone || /\/4(?:04|10)\.php/i.test(pw.url(res.url)?.path || "") || OFFLINE_RE.test(res.text)) {
        throw pw.gone();
      }
      if (res.status === 403) throw pw.error(`${siteName} refused the request (403)`);
      c.checkStatus(res);
      if (isStartPage(res.url) || movedElsewhere(site, url, res.url)) throw pw.error(`${siteName} did not answer as expected`);
      const priv = getPrivateMessage(res.text);
      if (priv) throw pw.error(priv);
      let found = findLink(res.text, res.url || url.href);
      const embed = found.unknown ? ownEmbed(res.text, res.url || url.href) : null;
      if (embed) {
        const player = await pw.get(embed, { headers: { Referer: res.url || url.href } });
        c.checkStatus(player);
        found = findLink(player.text, player.url || embed);
      }
      if (found.hlsOnly) throw pw.error(found.msg);
      if (found.unknown) throw pw.error(`${siteName} did not give a download link`);
      return { url: found.url, name: extractTitle(res.text, url, siteName), headers: { Referer: res.url || url.href }, connections };
    },
  };
}

return { createKvsSite, decryptHash, calcSeed };
