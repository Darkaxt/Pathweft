// Kshared. After JDownloader's hoster/KsharedCom.java (https://jdownloader.org).
const c = use("filehosts2-common");
const DEFAULT_RC_KEY = "6LfdKAYaAAAAACFOmDNWJX4MeGSAEpbRJsbBXkbi";

function fid(url) {
  return (url?.path ?? "").match(/^\/file\/([A-Za-z0-9]+)(?:\/[^/]+)?$/)?.[1] ?? null;
}

function parseKsharedJson(res, name) {
  c.checkStatus(res);
  const raw = res.text.replace(/\}\{/g, ",");
  let data;
  try { data = JSON.parse(raw); } catch { throw pw.error(`${name} did not answer as expected`); }
  if (data?.error) {
    const reason = String(data.reason ?? "");
    if (/^notfound$/i.test(reason)) throw pw.gone();
    if (/^dlreached$/i.test(reason)) throw pw.retry(3600, "You have reached your download limit");
    if (/^bandwidth$/i.test(reason)) throw pw.retry(300, "Bandwidth limit reached");
    throw pw.error(reason ? `Kshared error: ${reason}` : `${name} did not answer as expected`);
  }
  return data;
}

function findBearer(html) {
  return html.match(/hash\s*:\s*"([^"]+)"/)?.[1]
    ?? html.match(/window\.___ha="(ey[^"]+)/)?.[1]
    ?? null;
}

host({
  id: "kshared",
  name: "Kshared",
  version: 1,
  domains: ["kshared.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const pageRes = await pw.get(url.href);
    if (pageRes.gone) return c.listRow(url.href, null, null, true);
    if (pageRes.status >= 500) return c.listRow(url.href, null, null, false);
    const bearer = findBearer(pageRes.text);
    if (!bearer) return c.listRow(url.href, null, null, false);
    const apiRes = await pw.post("https://www.kshared.com/v1/drive/get_download", null, {
      json: { fileid: id },
      headers: { Authorization: `Bearer ${bearer}`, Referer: pageRes.url },
    });
    if (apiRes.status >= 500) return c.listRow(url.href, null, null, false);
    let data;
    try { data = JSON.parse(apiRes.text.replace(/\}\{/g, ",")); } catch { return c.listRow(url.href, null, null, false); }
    if (data?.error && /^notfound$/i.test(String(data.reason ?? ""))) return c.listRow(url.href, null, null, true);
    const info = data?.file;
    if (!info) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name ? pw.unescape(String(info.name)).trim() : null, typeof info.size === "number" ? info.size : null, false);
  },

  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const pageRes = await pw.get(url.href);
    c.checkStatus(pageRes);
    if (pageRes.gone) throw pw.gone();
    const bearer = findBearer(pageRes.text);
    if (!bearer) throw pw.error("Kshared did not answer as expected");
    const authHeaders = { Authorization: `Bearer ${bearer}`, Referer: pageRes.url };
    const infoRes = await pw.post("https://www.kshared.com/v1/drive/get_download", null, {
      json: { fileid: id },
      headers: authHeaders,
    });
    const infoData = parseKsharedJson(infoRes, "Kshared");
    const info = infoData?.file;
    if (!info) throw pw.error("Kshared did not answer as expected");
    if (/^premium$/i.test(String(info.locked ?? ""))) throw pw.error("This file is available for Premium users only");
    if (info.hasPassword && !password) throw pw.password();
    const name = info.name ? pw.unescape(String(info.name)).trim() : null;

    const jsRes = await pw.get("https://www.kshared.com/zuz-assets/themes/drive/js/bct.js", { headers: { Referer: pageRes.url } });
    const rcKey = jsRes.text.match(/sitekey:"([^"]+)"/)?.[1] ?? DEFAULT_RC_KEY;
    const token = await pw.captcha({ kind: "recaptcha2", siteKey: rcKey, page: pageRes.url });

    const dlRes = await pw.post("https://www.kshared.com/v1/drive/get_download_link", null, {
      json: { passw: password ?? null, fileid: id, captcha: token },
      headers: authHeaders,
    });
    const dlData = parseKsharedJson(dlRes, "Kshared");
    const dllink = typeof dlData?.link === "string" && /^https?:\/\//i.test(dlData.link) ? dlData.link : null;
    if (!dllink) throw pw.error("Kshared did not give a download link");
    return { url: dllink, headers: { Referer: pageRes.url }, connections: 1, name };
  },
});
