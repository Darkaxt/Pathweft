// Ufile. After JDownloader's hoster/UfileIo.java (https://jdownloader.org).

function fid(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]{2,})$/)?.[1] ?? null;
}

function isOffline(res) {
  if (res.gone) return true;
  return />\s*File no longer available|>\s*That file has now been permanently removed/i.test(res.text ?? "");
}

function parseInfo(html) {
  const name = html.match(/class="file-name">([^<>"]+)</i)?.[1];
  const sizeStr = html.match(/File Size\s*:([^<>"]+)/i)?.[1];
  return {
    name: name ? pw.unescape(name).trim() : null,
    size: sizeStr ? pw.size(pw.unescape(sizeStr).trim()) : null,
  };
}

host({
  id: "ufile",
  name: "Ufile",
  version: 1,
  domains: ["ufile.io", "uploadfiles.io"],

  takes(url) {
    return fid(url) !== null;
  },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (isOffline(res)) {
      return { package: null, files: [{ page: url.href, name: null, size: null, folder: [], gone: true }], folders: [], links: [] };
    }
    const info = parseInfo(res.text);
    if (!info.name && !info.size && !/class="download"/i.test(res.text)) {
      return { package: null, files: [{ page: url.href, name: null, size: null, folder: [], gone: true }], folders: [], links: [] };
    }
    return { package: null, files: [{ page: url.href, name: info.name, size: info.size, folder: [], gone: false }], folders: [], links: [] };
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (isOffline(res)) throw pw.gone();
    const info = parseInfo(res.text);
    if (!info.name && !info.size && !/class="download"/i.test(res.text)) throw pw.gone();

    if (/>\s*Premium Access Only/i.test(res.text)) {
      if (/The hosting period for this file has now expired,\s*only paid users can download it/i.test(res.text)) {
        throw pw.error("The hosting period for this file has now expired. Only paid users can download it.");
      }
      throw pw.error("This file is only available for premium users");
    }

    const csrf =
      res.text.match(/name="csrf_test_name" value="([a-f0-9]+)"/i)?.[1] ??
      pw.cookie(res.url, "csrf_cookie_name");
    if (!csrf) throw pw.error("Ufile did not give a download link");

    const siteKey = res.text.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (!siteKey) throw pw.error("Ufile reCAPTCHA site key not found");
    const token = await pw.captcha({ kind: "recaptcha2", siteKey, page: res.url, invisible: true });

    const genUrl = pw.url("/ajax/generate_download/", res.url)?.href ?? `${url.origin}/ajax/generate_download/`;
    const postRes = await pw.post(
      genUrl,
      [["csrf_test_name", csrf], ["slug", id], ["token", token]],
      { headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url } }
    );
    let dllink = null;
    if (postRes.text.trim().startsWith('"http')) {
      try { dllink = JSON.parse(postRes.text); } catch { /* ignore */ }
    }
    if (!dllink) throw pw.error("Ufile did not give a download link");
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name: info.name };
  },
});
