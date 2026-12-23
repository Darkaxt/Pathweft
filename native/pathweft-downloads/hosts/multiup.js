// MultiUp. After JDownloader's decrypter/MultiupOrgCrawler.java (https://jdownloader.org).

const DOMAINS = ["multiup.io", "multiup.eu", "multiup.org", "goflix.sbs"];
const MAIN_DOMAIN = "multiup.io";
const DEAD_DOMAINS = ["multiup.org"];

function normalizeUrl(raw) {
  let u = raw.replace(/^http:\/\//i, "https://").replace(/\/(?:en|fr)\//i, "/en/");
  const parsed = pw.url(u);
  if (parsed && DEAD_DOMAINS.includes(parsed.host.replace(/^www\./i, "").toLowerCase())) {
    u = u.replace(new RegExp(parsed.host.replace(/[.*+?^${}()|[\]\\]/g, "\\$&") + "/", "i"), MAIN_DOMAIN + "/");
  }
  return u;
}

function projectId(url) {
  const m = url.path.match(/^\/(?:(?:en|fr)\/)?project\/([a-f0-9]{32})\/?$/i);
  return m ? m[1] : null;
}

function getFuid(href) {
  const m = href.match(/(?:_|\/|\?lien=)([a-f0-9]{32})(?:$|\/|_|&|\?)/i);
  return m ? m[1] : null;
}

function getFilenameFromUrl(href) {
  const m = href.match(/\/[0-9a-f]{32}(?:\/|_)([^/?#]+)/i);
  return m ? decodeURIComponent(m[1]) : null;
}

function getWebsiteFileName(html) {
  const m = html.match(/<title>\s*Download\s*(.*?)\s*-\s*Mirror/i) ||
    html.match(/<meta\s+name="description"\s+content="Download\s*(.*?)\s*\(/i) ||
    html.match(/<title>\s*Mirror list\s*(.*?)\s*-\s*Mirror/i);
  return m ? pw.unescape(m[1]).trim() : null;
}

async function getPage(address) {
  let res = await pw.get(address);
  if (/<title>\s*Redirect\s*<\/title>/i.test(res.text)) {
    const opener = res.text.match(/window\.opener\.location\s*=\s*'([^']+)'\s*;/i)?.[1];
    if (opener) {
      res = await pw.get(/multinews\.me/i.test(opener) ? address : opener);
    } else {
      const refresh = res.text.match(/http-equiv="refresh"\s+content="\d+;\s*url\s*=\s*([^<>"]+)"/i)?.[1];
      if (refresh) {
        if (/multinews\.me/i.test(refresh)) {
          res = await pw.get(address);
        } else if (!address.toLowerCase().endsWith(refresh.toLowerCase())) {
          res = await pw.get(pw.url(refresh, res.url)?.href || refresh);
        } else {
          throw pw.error("MultiUp redirect loop");
        }
      }
    }
  }
  return res;
}

async function resolveRedirectToHost(mirrorUrl) {
  let current = mirrorUrl;
  let retried = false;
  for (let i = 0; i < 6; i++) {
    const res = await pw.get(current, { follow: false });
    let loc = res.headers.location || null;
    if (loc) return pw.url(loc, res.url)?.href || loc;
    loc = res.text.match(/http-equiv\s*=\s*"refresh"\s+content\s*=\s*"[^"]*url\s*=\s*([^"]+)"/i)?.[1] || null;
    if (!loc) return null;
    if (!retried && /multinews\.me/i.test(loc)) {
      retried = true;
      continue;
    }
    if (!/\/redirect-to-host\//i.test(loc) && /^https?:\/\//i.test(loc)) {
      return loc.trim();
    }
    if (/^.+?\/\d+$/.test(loc)) loc = loc.slice(0, -2);
    current = pw.url(loc, res.url)?.href || loc;
  }
  return null;
}

function extractMirrorCandidates(html) {
  const out = [];
  // Prefer tags with explicit link="..." attribute, skipping mirrors marked invalid.
  for (const m of html.matchAll(/<[^>]*\slink\s*=\s*"((?:https?:\/\/)?[^"]+)"[^>]*>/gi)) {
    const tag = m[0];
    if (/\b(?:data-)?validity\s*=\s*["']?invalid\b/i.test(tag)) continue;
    out.push(m[1]);
  }
  if (out.length) return out;
  for (const m of html.matchAll(/<a\b[^>]*\shref\s*=\s*"([^"]+)"[^>]*>/gi)) {
    const tag = m[0];
    if (/\b(?:data-)?validity\s*=\s*["']?invalid\b/i.test(tag)) continue;
    if (/^https?:\/\/|\/redirect-to-host\//i.test(m[1])) out.push(m[1]);
  }
  return out;
}

async function crawlFile(rawUrl) {
  let contentUrl = normalizeUrl(rawUrl);
  let uid = getFuid(contentUrl);
  let filename = getFilenameFromUrl(contentUrl);
  const parsed = pw.url(contentUrl);
  const alreadyMirror = parsed && /\/mirror\//i.test(parsed.path);

  if (!alreadyMirror && uid && filename) {
    contentUrl = `${parsed.origin}/download/${uid}/${filename}`;
  }

  let res = await getPage(contentUrl);
  if (res.gone) throw pw.gone();

  if (!uid) {
    uid = getFuid(res.url);
    if (!uid) throw pw.gone();
  }

  let mirrorRes = res;
  if (!alreadyMirror) {
    const csrf = res.text.match(/_csrf_token"\s*value\s*=\s*"([^"]*)"/i)?.[1] ?? null;
    const mirrorUrl = /\/download\//i.test(contentUrl)
      ? contentUrl.replace(/\/en\/download\//i, "/en/mirror/").replace(/\/download\//i, "/en/mirror/")
      : `${pw.url(res.url).origin}/en/mirror/${uid}`;
    mirrorRes = csrf !== null
      ? await pw.post(mirrorUrl, { _csrf_token: csrf })
      : await getPage(mirrorUrl);
  }

  const webName = getWebsiteFileName(mirrorRes.text) || getWebsiteFileName(res.text);
  if (webName) filename = webName;

  if (mirrorRes.gone ||
      /The file does not exist any more\.<|<h1>\s*The server returned a "404 Not Found"\.<\/h2>|<h1>\s*Oops! An Error Occurred\s*<\/h1>|>\s*File not found|>\s*No link currently available/i.test(mirrorRes.text)) {
    throw pw.gone();
  }

  if (/cf-turnstile|h-captcha|g-recaptcha/i.test(mirrorRes.text)) {
    throw pw.error("MultiUp requires a CAPTCHA to list mirrors");
  }

  const candidates = extractMirrorCandidates(mirrorRes.text);
  if (!candidates.length) {
    throw pw.error("MultiUp did not list any mirrors");
  }

  const links = [];
  for (const raw of candidates) {
    let finalUrl = null;
    if (/\/redirect-to-host\//i.test(raw)) {
      const target = pw.url(raw, mirrorRes.url)?.href || raw;
      finalUrl = await resolveRedirectToHost(target);
    } else if (/^https?:\/\//i.test(raw)) {
      finalUrl = raw.trim().replace(/:\/+/, "://");
    }
    if (finalUrl && !links.includes(finalUrl)) links.push(finalUrl);
  }

  if (!links.length) {
    throw pw.error("MultiUp did not list any valid mirrors");
  }
  return { filename, links };
}

host({
  id: "multiup",
  name: "MultiUp",
  version: 1,
  domains: DOMAINS,

  takes(url) {
    if (projectId(url)) return true;
    if (url.query.lien && /^[a-z0-9]{32}_/i.test(url.query.lien)) return true;
    return /^\/(?:en\/|fr\/)?(?:fichiers\/download\/[a-z0-9]{32}_[^<> "'&%]+|(?:[a-z]{2}\/)?(?:download|mirror)\/[a-z0-9]{32}(?:\/[^<> "'&%]+)?|[a-f0-9]{32})\/?$/i.test(url.path);
  },

  async list(url) {
    const pid = projectId(url);
    if (pid) {
      const projectUrl = normalizeUrl(url.href);
      const res = await getPage(projectUrl);
      if (res.gone) throw pw.gone();

      const seen = new Set();
      const fileUrls = [];
      for (const m of res.text.matchAll(/(\/[a-f0-9]{32})\b/gi)) {
        const resolved = pw.url(m[1], res.url)?.href;
        if (resolved && !seen.has(resolved)) {
          seen.add(resolved);
          fileUrls.push(resolved);
        }
      }
      if (!fileUrls.length) throw pw.error("MultiUp project did not list any files");

      const titleMatch = res.text.match(/name="description"[^>]*content="Show files in the project ([^"]+)"/i);
      const pkg = titleMatch ? pw.unescape(titleMatch[1]).trim().replace(` (${pid})`, "") : pid;

      const links = [];
      for (const fileUrl of fileUrls) {
        try {
          const { links: fileLinks } = await crawlFile(fileUrl);
          for (const l of fileLinks) if (!links.includes(l)) links.push(l);
        } catch (e) {
          if (e.refusal?.kind === "gone") continue;
          throw e;
        }
      }
      if (!links.length) throw pw.gone();
      return { package: pkg, files: [], folders: [], links };
    }

    const { filename, links } = await crawlFile(url.href);
    return { package: filename || null, files: [], folders: [], links };
  },
});
