// Sendspace. After JDownloader's hoster/SendspaceCom.java (https://jdownloader.org).

const UA = "Mozilla/5.0 (Windows NT 6.1; WOW64; rv:16.0) Gecko/20100101 Firefox/16.0";

function isFileUrl(url) {
  return /^\/(?:file|pro\/dl)\/[0-9a-zA-Z]+/.test(url?.path ?? "");
}

function contentUrl(url) {
  return `https://www.sendspace.com${url.path}`;
}

function isOfflineHtml(html) {
  return (
    /The page you are looking for is\s+not available\. It has either been moved/i.test(html) ||
    /the file you requested is not available/i.test(html)
  );
}

function findSecurityForm(html) {
  if (!/>\s*Please complete the form below/i.test(html)) return null;
  return pw.forms(html).find(f => /class="g-recaptcha"/i.test(f.html)) ?? null;
}

function parseInfo(html) {
  const m =
    html.match(/<b>Name:<\/b>(.*?)<br><b>Size:<\/b>(.*?)<br>/i) ??
    html.match(/Download: <strong>(.*?)<\/strong> \((.*?)\)</i) ??
    html.match(/Download <b>(.*?)<\/b>[\s\S]*?File Size: (.*?)</i);
  if (m) {
    return {
      name: pw.unescape(m[1]).trim() || null,
      size: pw.size(pw.unescape(m[2]).trim().replace(/,/g, ".")),
    };
  }
  const name =
    html.match(/<title>Download ([^<>/"']*?) from Sendspace\.com - send big files the easy way<\/title>/i)?.[1] ??
    html.match(/<h2 class="bgray"><b>(.*?)<\/b><\/h2>/i)?.[1] ??
    html.match(/title="download (.*?)">Click here to start/i)?.[1] ??
    null;
  const sizeStr = html.match(/<b>File Size:<\/b> (.*?)<\/div>/i)?.[1] ?? null;
  return {
    name: name ? pw.unescape(name).trim() : null,
    size: sizeStr ? pw.size(pw.unescape(sizeStr).trim().replace(/,/g, ".")) : null,
  };
}

function checkErrors(html) {
  if (/You have reached your daily download limit/i.test(html)) {
    const wm = html.match(/again in\s*(\d+)h.*?(\d+)m/i);
    const wait = wm ? Number(wm[1]) * 3600 + Number(wm[2]) * 60 + 1 : 3600;
    throw pw.retry(wait, "You have reached your daily download limit");
  }
  const err = html.match(/<div class="errorbox-bad"[^>]*>([\s\S]*?)<\/div>/i)?.[1];
  if (err) {
    if (/You cannot download more than one file at a time/i.test(err)) throw pw.retry(600, "A download is still in progress");
    if (/You may now download the file/i.test(err)) throw pw.retry(30, pw.unescape(err).trim());
    if (/full capacity/i.test(err)) throw pw.retry(300, "Free service capacity full");
    if (/this connection has reached the/i.test(err)) throw pw.retry(3600, "Connection limit reached");
    if (/reached (?:your )?daily download/i.test(err)) {
      const wm = html.match(/again in (\d+)h:(\d+)m/i);
      const wait = wm ? (Number(wm[1]) * 60 + Number(wm[2])) * 60 : 3600;
      throw pw.retry(wait, "You have reached your daily download limit");
    }
  }
  if (/>The file is not currently available|Our support staff have been notified and we hope to resolve the problem shortly/i.test(html)) {
    throw pw.retry(300, "This file is not available at the moment");
  }
  if (/has reached the 300MB hourly download/i.test(html)) {
    throw pw.retry(3600, "Hourly download limit reached");
  }
}

host({
  id: "sendspace",
  name: "Sendspace",
  version: 1,
  domains: ["sendspace.com"],

  takes(url) {
    return isFileUrl(url);
  },

  async list(url) {
    if (!isFileUrl(url)) throw pw.gone();
    const target = contentUrl(url);
    if (url.path.startsWith("/pro/dl/")) {
      const res = await pw.get(target, { headers: { "User-Agent": UA }, headersOnly: true });
      const cd = res.headers?.["content-disposition"] ?? "";
      const ct = (res.headers?.["content-type"] ?? "").toLowerCase();
      if (res.gone || (!/attachment/i.test(cd) && ct.includes("text/html"))) {
        return { package: null, files: [{ page: url.href, name: null, size: null, folder: [], gone: true }], folders: [], links: [] };
      }
      const m = cd.match(/filename\*?=(?:UTF-8''|"?)([^";]+)/i);
      const len = res.headers?.["content-length"];
      return {
        package: null,
        files: [{ page: url.href, name: m ? pw.unescape(m[1]).trim() : null, size: len && /^\d+$/.test(len) ? Number(len) : null, folder: [], gone: false }],
        folders: [],
        links: [],
      };
    }
    const res = await pw.get(target, { headers: { "User-Agent": UA } });
    if (res.gone || isOfflineHtml(res.text)) {
      return { package: null, files: [{ page: url.href, name: null, size: null, folder: [], gone: true }], folders: [], links: [] };
    }
    if (findSecurityForm(res.text)) {
      return { package: null, files: [{ page: url.href, name: null, size: null, folder: [], gone: false }], folders: [], links: [] };
    }
    const info = parseInfo(res.text);
    if (!info.name) {
      return { package: null, files: [{ page: url.href, name: null, size: null, folder: [], gone: true }], folders: [], links: [] };
    }
    return { package: null, files: [{ page: url.href, name: info.name, size: info.size, folder: [], gone: false }], folders: [], links: [] };
  },

  async direct(url, password) {
    if (!isFileUrl(url)) throw pw.gone();
    const target = contentUrl(url);
    if (url.path.startsWith("/pro/dl/")) {
      return { url: target, headers: { "User-Agent": UA }, connections: 8, name: null };
    }
    let res = await pw.get(target, { headers: { "User-Agent": UA } });
    if (res.gone || isOfflineHtml(res.text)) throw pw.gone();

    const secForm = findSecurityForm(res.text);
    if (secForm) {
      const siteKey = secForm.html.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ?? res.text.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
      if (!siteKey) throw pw.error("Sendspace reCAPTCHA site key not found");
      const token = await pw.captcha({ kind: "recaptcha2", siteKey, page: res.url });
      secForm.fields.push(["g-recaptcha-response", token]);
      const action = secForm.action ? (pw.url(secForm.action, res.url)?.href ?? res.url) : res.url;
      res = await pw.post(action, secForm.fields, { headers: { "User-Agent": UA, Referer: res.url } });
      if (findSecurityForm(res.text)) throw pw.retry(60, "Failed to pass anti-bot CAPTCHA");
    }

    const info = parseInfo(res.text);
    checkErrors(res.text);

    if (/name="filepassword"/i.test(res.text)) {
      if (!password) throw pw.password();
      const pwForm = pw.forms(res.text).find(f => f.fields.some(x => x[0] === "filepassword")) ?? pw.forms(res.text)[0];
      if (!pwForm) throw pw.error("Sendspace did not give a download link");
      const idx = pwForm.fields.findIndex(f => f[0] === "filepassword");
      if (idx >= 0) pwForm.fields[idx][1] = password;
      else pwForm.fields.push(["filepassword", password]);
      const action = pwForm.action ? (pw.url(pwForm.action, res.url)?.href ?? res.url) : res.url;
      res = await pw.post(action, pwForm.fields, { headers: { "User-Agent": UA, Referer: res.url } });
      if (/name="filepassword"|Incorrect Password/i.test(res.text)) throw pw.password();
    }

    checkErrors(res.text);
    const dllink =
      res.text.match(/<a id="download_button" href="(https?:\/\/[^"]+)"/i)?.[1] ??
      res.text.match(/"(https?:\/\/fs\d+n\d+\.sendspace\.com\/dl\/[a-z0-9]+\/[a-z0-9]+\/[a-z0-9]+\/[^"]+)"/i)?.[1] ??
      null;
    if (!dllink) throw pw.error("Sendspace did not give a download link");
    return { url: pw.unescape(dllink), headers: { "User-Agent": UA, Referer: res.url }, connections: 1, name: info.name };
  },
});
