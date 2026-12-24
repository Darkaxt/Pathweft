// Windfiles. After JDownloader's hoster/WindfilesCom.java (https://jdownloader.org).
const c = use("filehosts1-common"), base64 = use("base64");

function fid(url) {
  return (url?.path ?? "").match(/^\/share\/([a-z0-9]{14})$/i)?.[1] ??
    (/^\/share\/pwd\/?$/i.test(url?.path ?? "") && /^[a-z0-9]{14}$/i.test(url?.query?.shareId ?? "") ? url.query.shareId : null);
}

function isGone(res) { return />\s*分享不存在|>\s*Share does not exist/i.test(res.text); }

function decodeName(str) {
  const raw = str ? base64.decode(str) : null;
  return raw === null ? str || null : [...raw].map(ch => String.fromCharCode(ch.charCodeAt(0) - 3)).join("");
}

function parseInfo(html) {
  const rawName = html.match(/>\s*(?:文件名称|File Name)\s*<\/th>\s*<th class="encn"[^>]*>([^<]+)<\/th>/)?.[1];
  const size = html.match(/(?:文件大小|File Size)\s*<\/th>\s*<th>([^<]+)<\/th>/)?.[1];
  return { name: rawName ? decodeName(c.clean(rawName)) : null, size };
}

host({
  id: "windfiles",
  name: "Windfiles",
  version: 1,
  domains: ["windfiles.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = `https://windfiles.com/share/${id}`;
    pw.setCookie(target, "lang", "us_en");
    const res = await pw.get(target);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = `https://windfiles.com/share/${id}`;
    pw.setCookie(target, "lang", "us_en");
    let res = await pw.get(target);
    c.checkRes(res, "windfiles.com", isGone);
    const { name } = parseInfo(res.text);
    const pwForm = pw.forms(res.text).find(f => f.action === `/share/pwd/?shareId=${id}`);
    if (pwForm) {
      if (!password) throw pw.password();
      c.setField(pwForm, "pwd", password);
      res = await c.submitForm(pwForm, res.url, { headers: { Referer: res.url } });
      if (/>\s*Please get the correct password/i.test(res.text)) throw pw.password();
    }
    const next = res.text.match(/"(\/download\/slow\/[^"]+)/)?.[1];
    if (!next) throw pw.error(name ? "windfiles.com did not give a download link" : "windfiles.com did not answer as expected");
    await c.waitSeconds(res.text.match(/const counterTime = (\d+);/)?.[1], "windfiles.com");
    const r2 = await pw.get(pw.url(next, res.url).href, { headers: { Referer: res.url } });
    const ipw = r2.text.match(/>\s*(\d+) Mins? (\d+) Second/);
    if (ipw) throw pw.retry(Number(ipw[1]) * 60 + Number(ipw[2]), "Download limit reached");
    const dlForm = pw.forms(r2.text).find(f => f.action && /\/download\/jump/.test(f.action));
    if (!dlForm) throw pw.error("windfiles.com did not give a download link");
    const r3 = await c.submitForm(dlForm, r2.url, { follow: false, headers: { Referer: r2.url } });
    const loc = r3.headers.location ? pw.url(r3.headers.location, r3.url)?.href : null;
    if (!loc) throw pw.error("windfiles.com did not give a download link");
    return { url: loc, headers: { Referer: r2.url }, connections: 8, name };
  },
});
