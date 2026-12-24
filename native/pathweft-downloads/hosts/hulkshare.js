// HulkShare. After JDownloader's hoster/HulkShareCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:dl\/)?([a-z0-9]{12})$/i)?.[1] ?? null;
}

function isGone(res) {
  return res.url.includes("hulkshare.com/404.php") || /No such file|No such user exist|File not found|DMCA notice|<h1>404 Not Found<\/h1>/i.test(res.text);
}

function parseInfo(html) {
  let name = html.match(/fileName = "([^<>]*?)"/)?.[1] ??
    html.match(/fname" value="(.*?)"/)?.[1] ??
    html.match(/Filename:<\/b><\/td><td >(.*?)<\/td>/)?.[1] ??
    html.match(/class="jp-file-string">(.*?)<\/div>/)?.[1] ??
    html.match(/<title>Listen to (.*?) on Hulkshare.*<\/title>/)?.[1] ??
    html.match(/<meta property="og:title" content="([^"]+)"/)?.[1] ??
    html.match(/<title>(.*?) - Hulk Share -  Music Distribution Platform<\/title>/)?.[1];
  const size = html.match(/<small>\((.*?)\)<\/small>/)?.[1] ??
    html.match(/\(([0-9]+ bytes)\)/)?.[1] ??
    html.match(/<b>Size:<\/b> (.*?)<br \/>/)?.[1] ??
    html.match(/class="tsSize">(.*?)</)?.[1];
  if (name) {
    name = c.clean(name.replace(/(<\/b>|<b>|\.html)/g, ""));
    if (/hulkshare\.com\/socialplayer\/hsfbPlayer/.test(html) && !/\.mp3$/i.test(name)) name += ".mp3";
  }
  return { name, size };
}

function checkErrors(res) {
  c.checkRes(res, "hulkshare.com", isGone);
  if (/This server is in maintenance mode/.test(res.text)) throw pw.retry(7200, "Server is under maintenance");
  if (/You're using all download slots for IP/.test(res.text)) throw pw.retry(600, "All download slots for IP in use");
  if (/You have to wait|You have reached the download-limit/.test(res.text)) throw pw.retry(1800, "Download limit reached");
  if (/Upgrade your account to download|Please Buy Premium To download this file|This file reached max downloads limit/.test(res.text)) {
    throw pw.error("hulkshare.com requires a premium account for this file");
  }
  if (/class="nhsDisabledPlayerText"/.test(res.text)) throw pw.error("This file has been disabled for public access");
}

host({
  id: "hulkshare",
  name: "HulkShare",
  version: 2,
  domains: ["hulkshare.com", "hu.lk"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = `https://www.hulkshare.com/${id}`;
    pw.setCookie(target, "lang", "english");
    const res = await pw.get(target);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = `https://www.hulkshare.com/${id}`;
    pw.setCookie(target, "lang", "english");
    let res = await pw.get(target);
    checkErrors(res);
    const { name } = parseInfo(res.text);
    if (res.text.includes('"download1"')) {
      res = await pw.post(target, [["op", "download1"], ["usr_login", ""], ["id", id], ["fname", name ?? ""], ["referer", ""], ["method_free", "Free Download"]], { headers: { Referer: res.url } });
      checkErrors(res);
    }
    const form = pw.forms(res.text).find(f => f.name === "F1");
    if (!form) throw pw.error(name ? "hulkshare.com did not give a download link" : "hulkshare.com did not answer as expected");
    const since = Date.now();
    if (/;background:#ccc;text-align/.test(res.text)) {
      const digits = [...res.text.matchAll(/<span style=.position:absolute;padding-left:(\d+)px;padding-top:\d+px;.>(&#\d+;)<\/span>/gi)];
      if (!digits.length || digits.length > 16) throw pw.error("Could not read text CAPTCHA");
      digits.sort((a, b) => Number(a[1]) - Number(b[1]));
      const code = await pw.captcha({ kind: "text", text: digits.map(m => pw.unescape(m[2])).join(""), page: res.url });
      c.setField(form, "code", code);
    } else if (/\/captchas\//.test(res.text)) {
      const img = res.text.match(/(https?:\/\/[^"']+\/captchas\/[^"']+)/)?.[1];
      if (!img) throw pw.error("hulkshare.com uses a check that Pathweft cannot show");
      c.setField(form, "code", await pw.captcha({ kind: "image", image: img, page: res.url }));
    }
    if (/<br><b>Passwor[td]:<\/b> <input/.test(res.text)) {
      if (!password) throw pw.password();
      c.setField(form, "password", password);
    }
    const wait = res.text.match(/countdown">.*?(\d+).*?<\/span>/s)?.[1] ?? res.text.match(/id="countdown_str".*?<span id=".*?">.*?(\d+).*?<\/span/s)?.[1];
    await c.waitSeconds(wait, "hulkshare.com", since);
    const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
    if (r2.headers.location) return { url: pw.url(r2.headers.location, r2.url).href, headers: { Referer: res.url }, connections: 1, name };
    if (/Wrong password/.test(r2.text)) throw pw.password();
    if (/Wrong captcha/.test(r2.text)) throw pw.error("Wrong CAPTCHA");
    const dl = r2.text.match(/href="(https?:\/\/[^"]+\/d\/[^"]+)"/)?.[1];
    if (!dl) throw pw.error("hulkshare.com did not give a download link");
    return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
  },
});
