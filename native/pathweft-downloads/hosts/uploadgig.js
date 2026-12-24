// Uploadgig. After JDownloader's hoster/UploadgigCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/file\/download\/([A-Za-z0-9]+)(?:\/[A-Za-z0-9%.\-_]+)?$/)?.[1] ?? null;
}

function evalCalc(expr) {
  const clean = String(expr ?? "").trim();
  if (!/^[0-9+\-*/()\s]+$/.test(clean)) return null;
  try {
    const val = new Function(`return (${clean})`)();
    return Number.isFinite(val) ? Math.trunc(val) : null;
  } catch { return null; }
}

host({
  id: "uploadgig",
  name: "Uploadgig",
  version: 2,
  domains: ["uploadgig.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const page = url.href.replace(/^http:\/\//i, "https://");
    const res = await pw.get(page, { headers: { Direct: "1" } });
    if (res.gone || /File not found/i.test(res.text)) return c.listRow(page, null, null, true);
    if (res.status >= 500) return c.listRow(page, null, null, false);
    const fn = res.text.match(/class="filename">([^<>"]+)</)?.[1]
      ?? res.text.match(/id="pg_title">Download "([^<>"]+)"/)?.[1];
    const fs = res.text.match(/class="filesize">\[([^<]+)\]</)?.[1];
    if (!fn && !fs) return c.listRow(page, null, null, false);
    return c.listRow(page, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const page = url.href.replace(/^http:\/\//i, "https://");
    const res = await pw.get(page, { headers: { Direct: "1" } });
    c.checkStatus(res);
    if (res.gone || /File not found/i.test(res.text)) throw pw.gone();
    if (/>\s*This file can be downloaded by Premium Member only/i.test(res.text)) {
      throw pw.error("This file can be downloaded by Premium Member only");
    }
    const fn = res.text.match(/class="filename">([^<>"]+)</)?.[1]
      ?? res.text.match(/id="pg_title">Download "([^<>"]+)"/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    let csrf = pw.cookie(res.url, "firewall");
    if (!csrf) {
      csrf = res.text.match(/name="csrf_tester"\s*value="([^<>"]+)"/)?.[1] ?? null;
      if (csrf) pw.setCookie(res.url, "firewall", csrf);
    }
    pw.setCookie(res.url, "last_file_code", id);

    const sk = c.siteKey(res.text);
    if (!sk) throw pw.error("Uploadgig did not give a download link");
    const token = await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url });

    const form = { file_id: id, "g-recaptcha-response": token };
    if (csrf) form.csrf_tester = csrf;
    const post = await pw.post("https://uploadgig.com/file/free_dl", form, {
      headers: { Direct: "1", Accept: "*/*", "X-Requested-With": "XMLHttpRequest", Referer: res.url },
    });
    c.checkStatus(post);
    const body = post.text.trim();
    if (body === "b") throw pw.retry(3600, "Proxy/VPN blocked");
    if (body === "m") throw pw.retry(3600, "Reached the download limit for the hour");
    if (body === "0") throw pw.retry(300, "Server error");
    if (/^(?:fl|rfd)$/i.test(body)) throw pw.error("This file requires a Premium account");

    let data; try { data = JSON.parse(body); } catch { throw pw.error("Uploadgig did not give a download link"); }
    const waitSec = Number(data.cd);
    const rawId = Number(data.id);
    const sp = typeof data.sp === "string" ? data.sp : null;
    const q = typeof data.q === "string" ? data.q : null;
    if (!sp || !q || !Number.isFinite(rawId) || !Number.isFinite(waitSec)) {
      throw pw.error("Uploadgig did not give a download link");
    }
    const calcExpr = res.text.match(/<script>\s*window\[[^<>]*\]\s*=\s*(.*?)\s*;\s*<\/script>/s)?.[1];
    const sub = evalCalc(calcExpr);
    if (sub === null) throw pw.error("Uploadgig did not give a download link");

    if (waitSec > 600) throw pw.retry(waitSec, "Download limit reached");
    if (waitSec > 0) await pw.wait(waitSec, "Uploadgig free download wait");
    return { url: `${sp}id=${rawId - sub}&${q}`, headers: { Referer: res.url }, connections: 1, name };
  },
});
