// 1Fichier. After JDownloader's hoster/OneFichierCom.java and decrypter/OneFichierComFolder.java (https://jdownloader.org).

const DOMAINS = [
  "1fichier.com", "alterupload.com", "cjoint.net", "desfichiers.net",
  "desfichiers.com", "dfichiers.com", "megadl.fr", "mesfichiers.org",
  "piecejointe.net", "pjointe.com", "tenvoi.com", "dl4free.com",
];

function fileId(url) {
  const m = url.href.match(/^https?:\/\/(?:www\.)?[^/]+\/\?([a-z0-9]{5,20})(?:&|$|#)/i);
  return m ? m[1] : null;
}

function folderId(url) {
  const m = url.path.match(/^\/(?:[a-z]{2}\/)?dir\/([a-z0-9]+)\/?$/i);
  return m ? m[1] : null;
}

function hasPasswordForm(html) {
  return pw.forms(html).some(f => f.fields.some(([k]) => k === "pass"));
}

function checkWebsiteErrors(res) {
  const html = res.text || "";
  if (/>\s*File not found/i.test(html)) throw pw.gone();
  if (/>\s*Software error:?\s*</i.test(html)) throw pw.retry(600, "1Fichier returned a server error");
  if (/>\s*Connexion à la base de données impossible<|>Can't connect DB/i.test(html) || res.url.includes("/?c=DB")) {
    throw pw.retry(300, "1Fichier database error");
  }
  if (/not possible to free unregistered users/i.test(html) ||
      />\s*The owner of this file has reserved access to the subscribers of our services/i.test(html)) {
    throw pw.error("1Fichier requires a paid account for this file");
  }
  if (/>\s*Access to this file is protected|>\s*This file is protected/i.test(html)) {
    throw pw.error("1Fichier restricts access to this file by country or owner settings");
  }
  if (/Your account will be unlock/i.test(html)) {
    throw pw.retry(3600, "1Fichier blocked this IP address temporarily");
  }
  if (/>\s*Your requests are too fast/i.test(html)) {
    throw pw.retry(30, "1Fichier rate limit reached");
  }
  if ((res.status === 403 && (
        />\s*Premium status must not be used on professional services/i.test(html) ||
        />\s*Premium status is only allowed to be used on residential private and dedicated/i.test(html))) ||
      />\s*Usage of professional services is restricted and requires usage of CDN credits/i.test(html) ||
      /professional infrastructure detected/i.test(html) ||
      /This IP address has been identified as belonging to a server, proxy, VPN, relay network/i.test(html)) {
    throw pw.error("1Fichier blocks VPN, proxy and data-centre IP addresses");
  }
  if (res.status === 403) throw pw.retry(900, "1Fichier returned HTTP 403");
  if (res.status === 503 && />\s*Our services are in maintenance\.\s*Please come back after/i.test(html)) {
    throw pw.retry(1200, "1Fichier is in maintenance mode");
  }
  if (/>?\s*The free offer is intended to/i.test(html) && (
        />?\s*You already downloaded for free more than/i.test(html) ||
        />\s*It is not designed for intensive or continuous use/i.test(html) ||
        />\s*These limitations are necessary to/i.test(html))) {
    throw pw.retry(3600, "1Fichier daily free download limit reached");
  }
  if (/>\s*Free downloads are limited|>\s*Free download is temporarily limited due to high demand|>\s*all free guest slots are currently in use|>\s*all free download slots are currently in use/i.test(html)) {
    throw pw.retry(300, "1Fichier has no free download slots right now");
  }
  if (/>\s*Internal error\s*[^<]*<br\/?>\s*Please try again later or contact the support/i.test(html)) {
    throw pw.retry(300, "1Fichier returned an internal error");
  }

  let minutes = null;
  const m1 = html.match(/you must wait (?:at least|up to)\s*(\d+)\s*minutes between each downloads/i);
  const m2 = html.match(/>\s*You must wait\s*(\d+)\s*minutes/i);
  const m3 = html.match(/>\s*Vous devez attendre encore\s*(\d+)\s*minutes/i);
  if (m1) minutes = Number(m1[1]);
  else if (m2) minutes = Number(m2[1]);
  else if (m3) minutes = Number(m3[1]);
  else if (/>\s*IP Locked|>\s*Will be unlocked within 1h\./i.test(html)) minutes = 60;

  const ipBlocked = minutes !== null ||
    /\/>\s*Téléchargements en cours/i.test(html) ||
    /En téléchargement standard, vous ne pouvez télécharger qu'un seul fichier/i.test(html) ||
    />\s*veuillez patienter avant de télécharger un autre fichier/i.test(html) ||
    />\s*You already downloading (?:some|a) file/i.test(html) ||
    />\s*You can download only one file at a time/i.test(html) ||
    />\s*Please wait a few seconds before downloading new ones/i.test(html) ||
    />\s*You must wait for another download/i.test(html) ||
    /Without premium status, you can download only one file at a time/i.test(html) ||
    /Without Premium, you can only download one file at a time/i.test(html) ||
    /Without Premium, you must wait between downloads/i.test(html) ||
    /Without subscription, you can only download one file at/i.test(html) ||
    />\s*Votre adresse IP ouvre trop de connexions vers le serveur/i.test(html);

  if (ipBlocked) {
    const mins = minutes !== null ? minutes : 5;
    throw pw.retry(mins * 60, `1Fichier requires waiting ${mins} minutes between free downloads`);
  }
}

function parseFolderJson(text) {
  const items = JSON.parse(text);
  const files = [];
  for (const item of items) {
    if (!item || !item.link) continue;
    files.push({
      page: item.link,
      name: item.filename ? pw.unescape(item.filename) : null,
      size: typeof item.size === "number" ? item.size : null,
      folder: [],
      gone: false,
    });
  }
  return files;
}

function parseFolderHtml(html, baseUrl) {
  const files = [];
  const folders = [];
  const fileRe = /<a\s+href=("|')(https?:\/\/(?:www\.)?[^"']+\/\?[a-z0-9]{5,20}[^"']*)\1[^>]*>([^<\r\n\t]+)<\/a>\s*<\/td>\s*<td[^>]*>([^<\r\n\t]+)<\/td>/gi;
  for (const m of html.matchAll(fileRe)) {
    files.push({
      page: m[2],
      name: pw.unescape(m[3]).trim(),
      size: pw.size(m[4]),
      folder: [],
      gone: false,
    });
  }
  const dirRe = /<a\s+href=("|')([^"']*\/(?:[a-z]{2}\/)?dir\/[a-z0-9]+[^"']*)\1[^>]*>([^<\r\n\t]+)<\/a>/gi;
  for (const m of html.matchAll(dirRe)) {
    const resolved = pw.url(m[2], baseUrl);
    if (resolved) folders.push([resolved.href, pw.unescape(m[3]).trim()]);
  }
  return { files, folders };
}

async function listFolder(fid, password) {
  pw.setCookie("https://1fichier.com/", "LG", "en");
  const jsonUrl = `https://1fichier.com/dir/${fid}?json=1`;
  const webUrl = `https://1fichier.com/dir/${fid}?lg=en`;

  const jsonRes = await pw.get(jsonUrl);
  if (jsonRes.gone) throw pw.gone();

  const pageRes = await pw.get(webUrl);
  if (pageRes.gone) throw pw.gone();

  const titleMatch = pageRes.text.match(/>(?:Shared folder|Dossier partag[eé])\s*([^<]*)</i);
  const pkg = titleMatch ? pw.unescape(titleMatch[1]).trim() || null : null;

  const ct = (jsonRes.headers["content-type"] || "").toLowerCase();
  if (ct.includes("application/json") && jsonRes.text.trim().startsWith("[")) {
    const files = parseFolderJson(jsonRes.text);
    const { folders } = parseFolderHtml(pageRes.text, pageRes.url);
    return { package: pkg, files, folders, links: [] };
  }

  let html = pageRes.text;
  let baseUrl = pageRes.url;
  if (hasPasswordForm(html)) {
    if (!password) throw pw.password();
    const unlockRes = await pw.post(webUrl + "?json=1", { pass: password });
    if (hasPasswordForm(unlockRes.text)) throw pw.password();
    const uct = (unlockRes.headers["content-type"] || "").toLowerCase();
    if (uct.includes("application/json") && unlockRes.text.trim().startsWith("[")) {
      return { package: pkg, files: parseFolderJson(unlockRes.text), folders: [], links: [] };
    }
    html = unlockRes.text;
    baseUrl = unlockRes.url;
  }

  const { files, folders } = parseFolderHtml(html, baseUrl);
  if (!files.length && !folders.length) {
    throw pw.error("1Fichier did not list any files in this folder");
  }
  return { package: pkg, files, folders, links: [] };
}

async function listFile(url, fid) {
  // Keep original domain: uploaders can bind files to a specific alias domain.
  const contentUrl = `https://${url.host}/?${fid}`;
  const res = await pw.post("https://1fichier.com/check_links.pl", [["links[]", contentUrl]]);
  if (res.gone) throw pw.gone();

  const line = res.text.split(/\r?\n/).find(l => l.startsWith(fid + ";") || l.includes("?" + fid + ";"));
  if (!line) throw pw.gone();

  const parts = line.split(";");
  if (parts.length === 3) {
    const bytes = Number(parts[2].trim());
    return {
      package: null,
      files: [{
        page: contentUrl,
        name: pw.unescape(parts[1]),
        size: Number.isFinite(bytes) ? bytes : null,
        folder: [],
        gone: false,
      }],
      folders: [],
      links: [],
    };
  }
  if (parts.length === 4) {
    const status = parts[3].trim().toUpperCase();
    if (status === "NOT FOUND" || status === "BAD LINK") throw pw.gone();
    if (status === "PRIVATE") {
      return {
        package: null,
        files: [{ page: contentUrl, name: null, size: null, folder: [], gone: false }],
        folders: [],
        links: [],
      };
    }
    throw pw.error(`1Fichier returned an unexpected status: ${status}`);
  }
  throw pw.error("1Fichier did not return file information");
}

function findCaptcha(html, pageUrl) {
  const cf = html.match(/cf-turnstile[^>]*data-sitekey="([^"]+)"/i) || html.match(/data-sitekey="([^"]+)"[^>]*cf-turnstile/i);
  if (cf) return { kind: "turnstile", siteKey: cf[1], page: pageUrl };
  const hc = html.match(/h-captcha[^>]*data-sitekey="([^"]+)"/i) || html.match(/data-sitekey="([^"]+)"[^>]*h-captcha/i);
  if (hc) return { kind: "hcaptcha", siteKey: hc[1], page: pageUrl };
  const rc = html.match(/g-recaptcha[^>]*data-sitekey="([^"]+)"/i) || html.match(/data-sitekey="([^"]+)"[^>]*g-recaptcha/i);
  if (rc) return { kind: "recaptcha2", siteKey: rc[1], page: pageUrl };
  return null;
}

host({
  id: "1fichier",
  name: "1Fichier",
  version: 1,
  domains: DOMAINS,

  takes(url) {
    return Boolean(fileId(url) || folderId(url));
  },

  async list(url, password) {
    const dir = folderId(url);
    if (dir) return listFolder(dir, password);
    const fid = fileId(url);
    if (!fid) throw pw.error("1Fichier link is not a file or folder");
    return listFile(url, fid);
  },

  async direct(url, password) {
    const fid = fileId(url);
    if (!fid) throw pw.error("1Fichier link is not a file");

    pw.setCookie(`https://${url.host}/`, "LG", "en");
    const pageUrl = `https://${url.host}/?${fid}&lg=en`;
    const res = await pw.get(pageUrl, { headersOnly: true }); // a page is read whole; of a file only its headers
    if (res.gone) throw pw.gone();
    // A file whose owner pays for its traffic is answered at once, without a page.
    const isFile = /attachment/i.test(res.headers["content-disposition"] || "") || (res.ok && !/^(text\/|$)/i.test(res.headers["content-type"] || ""));
    if (isFile) return { url: res.url, headers: {}, connections: 1, name: null };
    checkWebsiteErrors(res);

    const form = pw.forms(res.text)[0];
    if (!form) throw pw.error("1Fichier did not show a download form");

    const needsPass = form.fields.some(([k]) => k === "pass");
    if (needsPass && !password) throw pw.password();

    const waitMatch = res.text.match(/(?:var\s+count|countdown|ct_warn)[^0-9]{0,40}(\d{1,3})\s*(?:;|s\b|sec)/i);
    if (waitMatch) {
      const secs = Number(waitMatch[1]);
      if (secs > 0 && secs <= 600) await pw.wait(secs, "1Fichier countdown");
    }

    const cap = findCaptcha(form.html, res.url) || findCaptcha(res.text, res.url);
    let capToken = null;
    if (cap) capToken = await pw.captcha(cap);

    const fields = form.fields.filter(([k]) => k !== "save" && k !== "did" && k !== "pass");
    fields.push(["did", "1"]);
    if (needsPass) fields.push(["pass", password]);
    if (cap && capToken) {
      if (cap.kind === "turnstile") fields.push(["cf-turnstile-response", capToken]);
      else if (cap.kind === "hcaptcha") {
        fields.push(["h-captcha-response", capToken]);
        fields.push(["g-recaptcha-response", capToken]);
      } else {
        fields.push(["g-recaptcha-response", capToken]);
      }
    }

    const action = pw.url(form.action || "", res.url)?.href || res.url;
    const postRes = await pw.post(action, fields, { headers: { Referer: res.url } });
    if (postRes.gone) throw pw.gone();

    if (hasPasswordForm(postRes.text)) throw pw.password();
    checkWebsiteErrors(postRes);

    let dllink = postRes.text.match(/<a\s+href="([^"]+)"[^>]*>\s*(?:Click here to|Start your) download/i)?.[1] || null;
    if (!dllink) {
      dllink = postRes.text.match(/align:middle">\s+<a\s+href=("|')(https?:\/\/[a-zA-Z0-9_-]+\.(?:1fichier|desfichiers)\.com\/[a-zA-Z0-9]+.*?)\1/i)?.[2] || null;
    }
    if (!dllink) throw pw.error("1Fichier did not give a download link");

    return {
      url: dllink,
      headers: { Referer: postRes.url },
      connections: 1,
      name: null,
    };
  },
});
