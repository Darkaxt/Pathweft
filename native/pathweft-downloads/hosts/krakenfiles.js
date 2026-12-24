// KrakenFiles. After JDownloader's hoster/KrakenfilesCom.java (https://jdownloader.org).

function fid(url) {
  return (url?.path ?? "").match(/^\/view\/([a-z0-9]+)\/file\.html$/i)?.[1] ?? null;
}

function parseJson(text) {
  let data;
  try { data = JSON.parse(text); } catch { throw pw.retry(300, "Bad API response"); }
  if (data && typeof data === "object" && !Array.isArray(data) && String(data.status ?? "").toLowerCase() === "error") {
    const msg = String(data.msg ?? "Unknown error");
    if (/^captcha not valid$/i.test(msg)) throw pw.error("Wrong CAPTCHA");
    throw pw.retry(300, msg);
  }
  return data;
}

/** An answer about this file; for a file that is not there the site gives an empty list. */
function isFile(data, id) {
  return !!data && !Array.isArray(data) && String(data.hash ?? "").toLowerCase() === id.toLowerCase();
}

host({
  id: "krakenfiles",
  name: "KrakenFiles",
  version: 1,
  domains: ["krakenfiles.com"],

  takes(url) {
    return fid(url) !== null;
  },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://krakenfiles.com/json/${id}`);
    if (res.gone) {
      return { package: null, files: [{ page: url.href, name: null, size: null, folder: [], gone: true }], folders: [], links: [] };
    }
    const data = parseJson(res.text);
    if (!isFile(data, id)) {
      return { package: null, files: [{ page: url.href, name: null, size: null, folder: [], gone: Array.isArray(data) }], folders: [], links: [] };
    }
    const name = data.title ? pw.unescape(String(data.title)).trim() : null;
    const size = data.size ? pw.size(String(data.size)) : null;
    return { package: null, files: [{ page: url.href, name, size, folder: [], gone: false }], folders: [], links: [] };
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const infoRes = await pw.get(`https://krakenfiles.com/json/${id}`);
    if (infoRes.gone) throw pw.gone();
    const info = parseJson(infoRes.text);
    if (Array.isArray(info)) throw pw.gone();
    if (!isFile(info, id)) throw pw.error("KrakenFiles did not answer as expected");
    const name = info.title ? pw.unescape(String(info.title)).trim() : null;

    const pageRes = await pw.get(url.href);
    if (pageRes.gone) throw pw.gone();
    const form = pw.forms(pageRes.text).find(f => f.action && /download\//i.test(f.action));
    if (!form) throw pw.error("KrakenFiles did not give a download link");

    const siteKey =
      form.html.match(/data-sitekey=["']([^"']+)["']/i)?.[1] ??
      pageRes.text.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
    if (siteKey) {
      const token = await pw.captcha({ kind: "turnstile", siteKey, page: pageRes.url });
      const idx = form.fields.findIndex(f => f[0] === "cf-turnstile-response");
      if (idx >= 0) form.fields[idx][1] = token;
      else form.fields.push(["cf-turnstile-response", token]);
    }

    const action = pw.url(form.action, pageRes.url)?.href ?? pageRes.url;
    const postRes = await pw.post(action, form.fields, { headers: { Referer: pageRes.url } });
    const data = parseJson(postRes.text);
    const dllink = typeof data?.url === "string" && /^https?:\/\//i.test(data.url) ? data.url : null;
    if (!dllink) throw pw.error("KrakenFiles did not give a download link");
    return { url: dllink, headers: { Referer: pageRes.url }, connections: 1, name };
  },
});
