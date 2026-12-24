// Chomikuj.pl. After JDownloader's hoster/ChoMikujPl.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/,(\d+)(?:\.[a-z0-9]+)?$/i)?.[1] ?? null;
}

function findToken(html) {
  return html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/i)?.[1]
    ?? html.match(/value="([^"]+)"[^>]*name="__RequestVerificationToken"/i)?.[1]
    ?? null;
}

host({
  id: "chomikuj",
  name: "Chomikuj.pl",
  version: 1,
  domains: ["chomikuj.pl"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const res = await pw.get(url.href);
    if (res.gone) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const fn = res.text.match(/property="og:title" content="([^<>"]*?)"/)?.[1];
    const fs = res.text.match(/<p class="fileSize">([^<>"]*?)<\/p>/)?.[1];
    if (!fn && !fs) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs.replace(",", ".")) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkStatus(res);
    if (res.gone) throw pw.gone();
    const token = findToken(res.text);
    if (!token) throw pw.error("Chomikuj.pl did not give a download link");

    pw.setCookie(res.url, "cookiesAccepted", "1");
    const xhr = { Accept: "*/*", "X-Requested-With": "XMLHttpRequest", Referer: res.url };
    const postCtx = async (path, fields) => {
      const r = await pw.post(`${url.origin}${path}`, fields, { headers: xhr });
      c.checkStatus(r);
      let d; try { d = JSON.parse(r.text); } catch { throw pw.error("Chomikuj.pl did not answer as expected"); }
      return d;
    };

    let data = await postCtx("/action/License/DownloadContext", { FileId: id, __RequestVerificationToken: token });
    let content = String(data.Content ?? "");
    const accessDenied = "Nie masz w tej chwili uprawnień do tego pliku";
    if (content.includes(accessDenied)) throw pw.gone();
    const fn = content.match(/<div class="windowFileName"[^>]*>([^<]+)<\/div>/)?.[1]
      ?? res.text.match(/property="og:title" content="([^<>"]*?)"/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;

    const warnForm = pw.forms(content).find(f => f.action && /\/action\/License\/DownloadWarningAccept/i.test(f.action));
    if (warnForm) {
      c.setField(warnForm, "__RequestVerificationToken", token);
      data = await postCtx(warnForm.action, warnForm.fields);
      content = String(data.Content ?? "");
    }

    const capForm = pw.forms(content).find(f => f.action && /\/action\/License\/DownloadNotLoggedCaptchaEntered/i.test(f.action));
    const dlForm = pw.forms(content).find(f => f.action && /\/action\/License\/Download$/i.test(f.action));
    if (capForm) {
      c.setField(capForm, "__RequestVerificationToken", token);
      const sk = content.match(/'sitekey':\s*'([^']+)'/)?.[1] ?? c.siteKey(content);
      if (!sk) throw pw.error("Chomikuj.pl did not give a download link");
      const capTok = await pw.captcha({ kind: "recaptcha2", siteKey: sk, page: res.url });
      c.setField(capForm, "g-recaptcha-response", capTok);
      data = await postCtx(capForm.action, capForm.fields);
      content = String(data.Content ?? "");
    } else if (dlForm) {
      c.setField(dlForm, "__RequestVerificationToken", token);
      data = await postCtx(dlForm.action, dlForm.fields);
      content = String(data.Content ?? "");
    }

    if (/Aby pobrać ten plik, musisz być zalogowany|wymaga opłacenia kosztów transferu/i.test(content)) {
      throw pw.error("Account required to download this file");
    }
    if (content.includes(accessDenied)) throw pw.gone();

    const dllink = typeof data.redirectUrl === "string" && /^https?:\/\//i.test(data.redirectUrl) ? data.redirectUrl : null;
    if (!dllink) throw pw.error("Chomikuj.pl did not give a download link");
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name };
  },
});
