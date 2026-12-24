// Shared Turbobit/HitFile Website V2 library. After JDownloader's TurbobitCore.java (https://jdownloader.org).
const c = use("filehosts2-common");

function create({ id, name, version = 1, domains, mainDomain, needHtmlEnding = true, takesPath }) {
  const apiBase = `https://app.${mainDomain}`;
  const jsonHeaders = { Accept: "application/json, text/plain, */*" };

  function fid(url) {
    const p = url?.path ?? "";
    const m = p.match(/^\/download\/redirect\/[A-Za-z0-9]+\/([a-z0-9]+)$/i)
      ?? p.match(/^\/download\/free\/([A-Za-z0-9]+)$/i)
      ?? p.match(/^\/([A-Za-z0-9]+)(?:\/[^/]+)?(?:\.html)?$/i);
    return m ? m[1] : null;
  }

  function contentUrl(idStr) {
    return `https://${mainDomain}/${idStr}${needHtmlEnding ? ".html" : ""}`;
  }

  function checkV2(res) {
    c.checkStatus(res);
    let data;
    try { data = JSON.parse(res.text); } catch { throw pw.error(`${name} did not answer as expected`); }
    if (Array.isArray(data)) {
      if (data.length === 0) return {};
      throw pw.error(`${name} did not answer as expected`);
    }
    if (!data || typeof data !== "object") throw pw.error(`${name} did not answer as expected`);
    const errKey = data.error_name ? String(data.error_name) : null;
    const msg = data.message ? String(data.message) : null;
    if (!errKey && !msg) return data;
    if (/^file_is_not_available_for_download$/i.test(errKey ?? "")) throw pw.gone();
    if (/^invalid_captcha$/i.test(errKey ?? "")) throw pw.error("Wrong CAPTCHA");
    if (/^File size is greater than allowed$/i.test(msg ?? "")) throw pw.error(msg);
    throw pw.error(msg || errKey || `${name} did not answer as expected`);
  }

  return {
    id, name, version, domains,
    takes(url) {
      return takesPath ? takesPath(url.path) : fid(url) !== null;
    },

    async list(url) {
      const idStr = fid(url);
      if (!idStr) return c.listRow(url.href, null, null, true);
      const res = await pw.post(`${apiBase}/api/download/info`, null, {
        json: { fileId: idStr, referrer: null, site: null, shortDomain: "" },
        headers: jsonHeaders,
      });
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      let data;
      try { data = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
      if (/^file_is_not_available_for_download$/i.test(String(data?.error_name ?? ""))) {
        return c.listRow(url.href, null, null, true);
      }
      if (!data?.file || typeof data.file !== "object") return c.listRow(url.href, null, null, false);
      const fname = data.file.name ? String(data.file.name) : null;
      const fsize = typeof data.file.size === "number" ? data.file.size : null;
      return c.listRow(url.href, fname, fsize, false);
    },

    async direct(url) {
      const idStr = fid(url);
      if (!idStr) throw pw.gone();
      const infoRes = await pw.post(`${apiBase}/api/download/info`, null, {
        json: { fileId: idStr, referrer: null, site: null, shortDomain: "" },
        headers: jsonHeaders,
      });
      const info = checkV2(infoRes);
      if (!info.file) throw pw.error(`${name} did not answer as expected`);
      const fname = info.file.name ? String(info.file.name) : null;
      const fsize = Number(info.file.size ?? 0);
      if (info.premiumOnlyDownload) throw pw.error("Only downloadable for premium users");
      if (info.freeDownloadSize != null && fsize > Number(info.freeDownloadSize)) {
        throw pw.error("File size is greater than allowed for free download");
      }

      const initRes = await pw.post(`${apiBase}/api/download/free/init`, null, {
        json: { fileId: idStr },
        headers: jsonHeaders,
      });
      const init = checkV2(initRes);
      if (init.ipBan?.delay) throw pw.retry(Number(init.ipBan.delay), "Download limit reached");

      const capRes = await pw.get(`${apiBase}/api/captcha`, { headers: jsonHeaders });
      const cap = checkV2(capRes);
      const driver = String(cap.driver ?? "").toLowerCase();
      const siteKey = cap.publicKey ? String(cap.publicKey) : null;
      const pageUrl = contentUrl(idStr);
      let token;
      if (driver.startsWith("recaptcha") && siteKey) {
        token = await pw.captcha({ kind: "recaptcha2", siteKey, page: pageUrl });
      } else if (driver.startsWith("turnstile") && siteKey) {
        token = await pw.captcha({ kind: "turnstile", siteKey, page: pageUrl });
      } else {
        throw pw.error(`${name} uses a CAPTCHA that Pathweft cannot show`);
      }

      const capPost = await pw.post(`${apiBase}/api/download/free/captcha`, null, {
        json: { fileId: idStr, captchaResponse: token, captchaIndex: cap.index },
        headers: jsonHeaders,
      });
      const delayMap = checkV2(capPost);
      const waitSec = Number(delayMap.delay ?? 0);
      if (waitSec > 600) throw pw.retry(waitSec, "Download limit reached");
      if (waitSec > 0) await pw.wait(waitSec, `${name} free download wait`);

      const prepRes = await pw.post(`${apiBase}/api/download/free/prepare`, null, {
        json: { fileId: idStr },
        headers: jsonHeaders,
      });
      checkV2(prepRes);

      const startRes = await pw.post(`${apiBase}/api/download/free/start`, null, {
        json: { fileId: idStr },
        headers: { ...jsonHeaders, Referer: `https://new.${mainDomain}/download/started/${idStr}` },
      });
      const dlMap = checkV2(startRes);
      const rawUrl = typeof dlMap.downloadUrl === "string" && /^https?:\/\//i.test(dlMap.downloadUrl) ? dlMap.downloadUrl : null;
      if (!rawUrl) throw pw.error(`${name} did not give a download link`);
      return { url: rawUrl.replace(/%/g, "%25"), headers: {}, connections: 1, name: fname };
    },
  };
}

return { create };
