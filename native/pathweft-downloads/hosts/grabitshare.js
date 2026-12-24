// GrabItShare. After JDownloader's hoster/GrabItShareCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function isGone(res) { return /Your requested file is not found|No file found/i.test(res.text); }

function checkErrors(res) {
  c.checkRes(res, "grabitshare.com", isGone);
  if (/>\s*Pristup ovom sadržaju imaju samo/.test(res.text)) throw pw.error("grabitshare.com requires a premium account for this file");
  if (/You have got max allowed bandwidth size per hour|You have got max allowed download sessions from the same IP|Dostigli ste download limit/.test(res.text)) {
    throw pw.retry(600, "Download limit reached");
  }
}

function parseInfo(html) {
  const name = html.match(/title="Click this to report (.*?)"/)?.[1] ??
    html.match(/<p align="center"><b><font size="4">(.*?)<\/font><font/)?.[1];
  const size = html.match(/<b>(?:File size|Filesize):<\/b><\/td>[\r\t\n ]+<td align=(?:[\r\t\n ]+|"?left"?)>(.*?)<\/td>/)?.[1] ??
    html.match(/<\/font><font size="5">&nbsp;<\/font>(.*?)&nbsp;&nbsp;/)?.[1];
  return { name: c.clean(name), size };
}

host({
  id: "grabitshare",
  name: "GrabItShare",
  version: 1,
  domains: ["grabitshare.com"],

  takes(url) {
    return (url.path === "/" && /^[A-Z0-9]+$/i.test(url.query.d ?? "")) ||
      (url.path === "/download.php" && /^[A-Z0-9]+$/i.test(url.query.id ?? "")) ||
      /^\/(?:[a-z]{2}\/)?file\/\d+\/?$/i.test(url.path);
  },

  async list(url) {
    const target = url.href.replace(/^https:\/\//i, "http://");
    pw.setCookie(target, "mfh_mylang", "en");
    pw.setCookie(target, "yab_mylang", "en");
    let res = await pw.get(target);
    const redir = res.text.match(/<p>The document has moved <a href="(.*?)">here<\/a>\.<\/p>/)?.[1];
    if (redir) res = await pw.get(pw.url(redir, res.url).href);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url, password) {
    const target = url.href.replace(/^https:\/\//i, "http://");
    pw.setCookie(target, "mfh_mylang", "en");
    pw.setCookie(target, "yab_mylang", "en");
    let res = await pw.get(target);
    const redir = res.text.match(/<p>The document has moved <a href="(.*?)">here<\/a>\.<\/p>/)?.[1];
    if (redir) res = await pw.get(pw.url(redir, res.url).href);
    checkErrors(res);
    const { name } = parseInfo(res.text);
    const form = pw.forms(res.text).find(f => ["myform", "validateform", "valideform", "verifyform"].includes(f.name));
    if (form) {
      if (/captcha\.php/.test(res.text)) {
        const code = await pw.captcha({ kind: "image", image: pw.url("/captcha.php", res.url).href, page: res.url });
        c.setField(form, "captchacode", code);
      }
      if (/class=textinput name=downloadpw/.test(res.text)) {
        if (!password) throw pw.password();
        c.setField(form, "downloadpw", password);
      }
      res = await c.submitForm(form, res.url, { headers: { Referer: res.url } });
      checkErrors(res);
      if (/Password Error/.test(res.text)) throw pw.password();
      if (/Captcha number error|captcha\.php/.test(res.text)) throw pw.error("Wrong CAPTCHA");
    }
    const dl = res.text.match(/(https?:\/\/[a-z0-9.-]{5,30}\/getfile\.php\?id=\d+[^<>"']*?)["']/)?.[1] ??
      res.text.match(/(https?:\/\/.{5,30}getfile\.php\?id=\d+&a=[a-z0-9]+&t=[a-z0-9]+.*?)['"]/)?.[1];
    if (!dl) throw pw.error(name ? "grabitshare.com did not give a download link" : "grabitshare.com did not answer as expected");
    return { url: c.clean(dl), headers: { Referer: res.url }, connections: 1, name };
  },
});
