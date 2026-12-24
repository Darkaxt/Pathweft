// Upfiles. After JDownloader's hoster/UpfilesIo.java (https://jdownloader.org).
const c = use("filehosts1-common");

const DEAD = new Set(["upfiles.io", "upfiles.app", "upfilesurls.com"]);

function fid(url) {
  const m = (url?.path ?? "").match(/^\/([A-Za-z0-9]{2,})$/)?.[1] ?? null;
  return m && m.toLowerCase() !== m ? m : null;
}

function pageUrl(url) {
  const host = url.host.toLowerCase().replace(/^www\./, "");
  return `https://${DEAD.has(host) ? "upfiles.com" : host}/${fid(url)}`;
}

function parseInfo(html) {
  const name = html.match(/class="file-title[^"]+"[^>]*>([^<]+)<\/div>/)?.[1];
  const size = html.match(/<h[0-9]>\s*Download(?:\s*:)? [^<]* \(([0-9.]+ [A-Za-z]{1,5})\)<\/h[0-9]>/)?.[1];
  return { name: c.clean(name), size };
}

host({
  id: "upfiles",
  name: "Upfiles",
  version: 2,
  domains: ["upfiles.com", "upfiles.app", "upfiles.io", "upfiles.download", "upfilesurls.com", "nexnoo.com", "upfion.com", "upfilesgo.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(pageUrl(url));
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(pageUrl(url));
    if (res.status === 403) throw pw.retry(300, "File is currently inaccessible");
    c.checkRes(res, "upfiles.com");
    const { name } = parseInfo(res.text);
    const csrf = res.text.match(/csrf-token" content="([^"]+)"/)?.[1];
    if (!csrf) throw pw.error(name ? "upfiles.com did not give a download link" : "upfiles.com did not answer as expected");
    const r1 = await pw.post(res.url, [["_token", csrf], ["download_type", "free"]], { headers: { Referer: res.url } });
    const cfgRaw = r1.text.match(/id="app-config">(\{.*?\})<\/script>/s)?.[1];
    const app = cfgRaw ? c.parseJson(cfgRaw, "upfiles.com") : {};
    const f2 = [];
    if (app.captchatype || app.captcha_download === true) {
      if (app.turnstile_site_key) {
        f2.push(["cf-turnstile-response", await pw.captcha({ kind: "turnstile", siteKey: String(app.turnstile_site_key), page: r1.url })]);
      } else if (String(app.captchatype ?? "").toLowerCase() === "recaptcha_v2_checkbox" && app.recaptcha_v2_checkbox_site_key) {
        f2.push(["g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: String(app.recaptcha_v2_checkbox_site_key), page: r1.url })]);
      } else if (app.hcaptcha_checkbox_site_key) {
        const tok = await pw.captcha({ kind: "hcaptcha", siteKey: String(app.hcaptcha_checkbox_site_key), page: r1.url });
        f2.push(["g-recaptcha-response", tok], ["h-captcha-response", tok]);
      } else {
        throw pw.error("upfiles.com uses a check that Pathweft cannot show");
      }
    }
    f2.push(["_token", csrf], ["action", "captcha"]);
    const r2 = await pw.post(r1.url, f2, { headers: { Referer: r1.url } });
    const vfd = r2.text.match(/view_form_data" value="([^"]+)"/)?.[1];
    if (!vfd) throw pw.error("upfiles.com did not give a download link");
    const wait = Number(r2.text.match(/class="timer-value"[^>]*>\s*(\d+)/)?.[1] ?? 0);
    if (wait > 0) await c.waitSeconds(wait, "upfiles.com");
    const r3 = await pw.post(`${pw.url(r2.url).origin}/file/go`, [["_token", csrf], ["view_form_data", vfd]], { follow: false, headers: { Referer: r2.url } });
    const loc = r3.headers.location ? pw.url(r3.headers.location, r3.url)?.href : null;
    if (!loc) throw pw.error("upfiles.com did not give a download link");
    return { url: loc, headers: { Referer: r2.url }, connections: 8, name };
  },
});
