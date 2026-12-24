// GigaPeta. After JDownloader's hoster/GigaPetaCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/dl\/(\w+)$/)?.[1] ?? null;
}

function isOffline(res) {
  return res.gone || /class="big_error">\s*404\s*</.test(res.text)
    || (/<div id="page_error">/.test(res.text) && !/To download this file please /.test(res.text));
}

host({
  id: "gigapeta",
  name: "GigaPeta",
  version: 1,
  domains: ["gigapeta.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const page = `http://gigapeta.com/dl/${id}`;
    pw.setCookie(page, "lang", "us");
    const res = await pw.get(page);
    if (isOffline(res)) return c.listRow(page, null, null, true);
    if (res.status >= 500) return c.listRow(page, null, null, false);
    const m = res.text.match(/<img src="[^"]*" alt="file" \/>-->(.*?)<\/td>[\s\S]*?<\/tr>[\s\S]*?<tr>[\s\S]*?<th>[\s\S]*?<\/th>[\s\S]*?<td>(.*?)<\/td>/);
    if (!m) return c.listRow(page, null, null, false);
    return c.listRow(page, pw.unescape(m[1]).trim(), pw.size(m[2].trim()), false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const page = `http://gigapeta.com/dl/${id}`;
    pw.setCookie(page, "lang", "us");
    const res = await pw.get(page);
    c.checkStatus(res);
    if (isOffline(res)) throw pw.gone();
    if (/All threads for IP/.test(res.text)) throw pw.retry(300, "Your IP is already downloading a file");
    if (/Due to technical reasons, file is temporarily not available/.test(res.text)) throw pw.retry(300, "File is temporarily not available");
    if (/To download this file please/.test(res.text)) throw pw.error("Account required to download this file");
    const m = res.text.match(/<img src="[^"]*" alt="file" \/>-->(.*?)<\/td>[\s\S]*?<\/tr>[\s\S]*?<tr>[\s\S]*?<th>[\s\S]*?<\/th>[\s\S]*?<td>(.*?)<\/td>/);
    const name = m ? pw.unescape(m[1]).trim() : null;

    const form = pw.forms(res.text).find(f => f.action && /dl\//.test(f.action));
    if (!form) throw pw.error("GigaPeta did not give a download link");
    const capKey = String(Math.floor(Math.random() * 100000000));
    const capUrl = `http://gigapeta.com/img/captcha.gif?x=${capKey}`;
    const code = await pw.captcha({ kind: "image", image: capUrl, page: res.url });
    c.setField(form, "captcha_key", capKey);
    c.setField(form, "captcha", code);
    c.setField(form, "download", "Download");

    const act = pw.url(form.action, res.url)?.href ?? res.url;
    const post = await pw.post(act, form.fields, { follow: false, headers: { Referer: res.url } });
    c.checkStatus(post);
    const loc = post.headers.location ? pw.url(post.headers.location, post.url)?.href : null;
    if (loc) return { url: loc, headers: { Referer: res.url }, connections: 1, name };

    const waitStr = post.text.match(/You will get ability to download next file after.*?\.\s*<\/b>/i)?.[0];
    if (waitStr) {
      const hr = Number(waitStr.match(/(\d+)\s*hr\./)?.[1] ?? 0);
      const min = Number(waitStr.match(/(\d+)\s*min\./)?.[1] ?? 0);
      const sec = Number(waitStr.match(/(\d+)\s*sec\./)?.[1] ?? 0);
      throw pw.retry(hr * 3600 + min * 60 + sec || 600, "Download limit reached");
    }
    throw pw.error("GigaPeta did not give a download link");
  },
});
