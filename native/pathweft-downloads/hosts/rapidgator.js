// RapidGator. After JDownloader's hoster/RapidGatorNet.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/file\/([a-z0-9]{32}|\d+)(?:\/[^/<>]+\.html)?$/i)?.[1] ?? null;
}

function isOffline(res) {
  return res.gone || />\s*404 File not found/i.test(res.text);
}

function checkErrors(res) {
  c.checkStatus(res);
  if (isOffline(res)) throw pw.gone();
  const text = res.text;
  if (/id="exceeded_storage"/.test(text)) throw pw.retry(3600, "Uploader storage is full");
  const delayMin = text.match(/Delay between downloads must be not less than (\d+) min[^<]*</)?.[1];
  if (delayMin) throw pw.retry(Number(delayMin) * 60, `Wait ${delayMin} minutes between downloads`);
  if (/>\s*Error\. Link expired\. You have reached your daily limit of downloads\./.test(text)) throw pw.retry(10800, "Daily download limit reached");
  if (/>\s*File is already downloading\s*</.test(text)) throw pw.retry(60, "File is already downloading");
  if (/File is temporarily (?:not available|unavailable), please try again later/.test(text)) throw pw.retry(300, "File is temporarily unavailable");
  if (/>\s*You have reached your (?:hourly|daily) downloads limit/.test(text)) throw pw.retry(3600, "Download limit reached");
  if (/You can`t download more than 1 file at a time in free mode|>\s*Wish to remove the restrictions\?/.test(text)) throw pw.retry(300, "Only 1 simultaneous free download allowed");
  if (/>\s*An unexpected error occurred\s*\.?\s*</.test(text)) throw pw.retry(900, "An unexpected error occurred");
  const freeLim = text.match(/'(You can download files up to [\d.]+ ?(?:MB|GB) in free mode)\s*</)?.[1];
  if (freeLim) throw pw.error(freeLim);
  if (/This file can be downloaded by premium only\s*<\/div>/.test(text)) throw pw.error("This file can be downloaded by premium only");
  if (/\/site\/PleaseLogin|\/subscription\/create/i.test(res.url) || /\/wallet\/BuyFile\/id\//.test(text)) {
    throw pw.error("This file is available for subscribers/premium only");
  }
}

host({
  id: "rapidgator",
  name: "RapidGator",
  version: 1,
  domains: ["rapidgator.net", "rapidgator.asia", "rg.to"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const page = `https://rapidgator.net/file/${id}`;
    const res = await pw.get(page);
    if (isOffline(res)) return c.listRow(page, null, null, true);
    if (res.status >= 500) return c.listRow(page, null, null, false);
    const fn = res.text.match(/Downloading\s*:\s*<\/strong>\s*<a href=""[^>]*>([^<>"]+)</)?.[1]
      ?? res.text.match(/<title>\s*Download file\s*([^<>"]+)<\/title>/)?.[1];
    const fs = res.text.match(/File size:\s*<strong>([^<>"]+)<\/strong>/)?.[1];
    if (!fn && !fs) return c.listRow(page, null, null, false);
    return c.listRow(page, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const page = `https://rapidgator.net/file/${id}`;
    const res = await pw.get(page);
    checkErrors(res);
    const fn = res.text.match(/Downloading\s*:\s*<\/strong>\s*<a href=""[^>]*>([^<>"]+)</)?.[1]
      ?? res.text.match(/<title>\s*Download file\s*([^<>"]+)<\/title>/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    const startTimerUrl = res.text.match(/var startTimerUrl = '([^']+)';/)?.[1];
    const numFid = res.text.match(/var fid = (\d+);/)?.[1];
    const secs = res.text.match(/var secs = (\d+);/)?.[1];
    if (!startTimerUrl || !numFid || !secs) throw pw.error("RapidGator did not give a download link");

    const xhr = { "X-Requested-With": "XMLHttpRequest", Accept: "application/json, text/javascript, */*; q=0.01", Referer: res.url };
    const startUrl = pw.url(`${startTimerUrl}?fid=${numFid}`, res.url)?.href;
    const tRes = await pw.get(startUrl, { headers: xhr });
    c.checkStatus(tRes);
    let tData; try { tData = JSON.parse(tRes.text); } catch { throw pw.error("RapidGator did not answer as expected"); }
    if (!/^started$/i.test(String(tData.state ?? "")) || !tData.sid) throw pw.retry(60, `Timer error: ${tData.state ?? "unknown"}`);

    const waitSec = Number(secs) + 1;
    if (waitSec > 600) throw pw.retry(waitSec, "Download limit reached");
    if (waitSec > 0) await pw.wait(waitSec, "RapidGator free download wait");

    const dlUrl = pw.url(`/download/AjaxGetDownloadLink?sid=${encodeURIComponent(tData.sid)}`, res.url)?.href;
    const aRes = await pw.get(dlUrl, { headers: xhr });
    c.checkStatus(aRes);
    let aData; try { aData = JSON.parse(aRes.text); } catch { throw pw.error("RapidGator did not answer as expected"); }
    if (!/^done$/i.test(String(aData.state ?? ""))) throw pw.retry(60, `Download prep error: ${aData.state ?? "unknown"}`);

    const capPage = await pw.get(pw.url("/download/captcha", res.url)?.href, { headers: { Referer: res.url } });
    checkErrors(capPage);
    let finalRes = capPage;
    const form = pw.forms(capPage.text).find(f => f.id === "captchaform");
    if (form) {
      const sk = c.siteKey(form.html) ?? c.siteKey(capPage.text);
      if (/cf-turnstile|challenges\.cloudflare\.com/i.test(capPage.text) && sk) {
        const tok = await pw.captcha({ kind: "turnstile", siteKey: sk, page: capPage.url });
        c.setField(form, "DownloadCaptchaForm[verifyCode]", tok);
        c.setField(form, "g-recaptcha-response", tok);
      } else if (/g-recaptcha|recaptcha/i.test(capPage.text) && sk) {
        const tok = await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: capPage.url });
        c.setField(form, "DownloadCaptchaForm[verifyCode]", tok);
        c.setField(form, "g-recaptcha-response", tok);
      } else if (/api\.adscaptcha\.com/i.test(capPage.text)) {
        throw pw.error("RapidGator uses a CAPTCHA that Pathweft cannot show");
      } else {
        throw pw.error("RapidGator did not give a download link");
      }
      const action = pw.url(form.action || capPage.url, capPage.url)?.href ?? capPage.url;
      finalRes = await pw.post(action, form.fields, { headers: { Referer: capPage.url } });
      checkErrors(finalRes);
      if (/>\s*Please fix the following input errors|>\s*The verification code is incorrect/.test(finalRes.text)) {
        throw pw.error("Wrong CAPTCHA");
      }
    }

    const dllink = finalRes.text.match(/'(https?:\/\/[A-Za-z0-9-_]+\.[^/]+\/\/\?r=download\/index&session_id=[A-Za-z0-9]+)'/)?.[1]
      ?? finalRes.text.match(/location\.href\s*=\s*'(https?:\/\/.*?)'/)?.[1]
      ?? finalRes.text.match(/(https?:\/\/[^/]+\/download\/[^<>"']+)/)?.[1];
    if (!dllink) throw pw.error("RapidGator did not give a download link");
    return { url: dllink, headers: { Referer: finalRes.url }, connections: 1, name };
  },
});
