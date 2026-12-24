// dl.free.fr. After JDownloader's hoster/DlFreeFr.java (https://jdownloader.org).
const c = use("filehosts2-common");

host({
  id: "dlfree",
  name: "dl.free.fr",
  version: 1,
  domains: ["dl.free.fr"],

  takes(url) {
    return /^\/getfile\.pl$/i.test(url.path) && /^\/\w+$/.test(url.query.file ?? "")
      || /^\/\w+\/?$/.test(url.path);
  },

  async list(url) {
    const res = await pw.get(url.href);
    if (res.gone) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const fn = res.text.match(/Fichier<\/span>\s*(.*?)\s*</)?.[1];
    const fs = res.text.match(/Taille<\/span>\s*(.*?)\s*</)?.[1];
    if (!fn) return c.listRow(url.href, null, null, false);
    const normFs = fs ? fs.replace(/Go/g, "GB").replace(/Mo/g, "MB").replace(/Ko/g, "KB").replace(/o\b/g, "B") : null;
    return c.listRow(url.href, pw.unescape(fn).trim(), normFs ? pw.size(normFs) : null, false);
  },

  async direct(url, password) {
    const res = await pw.get(url.href);
    c.checkStatus(res);
    if (res.gone) throw pw.gone();
    if (/Trop de slots utilis/i.test(res.text)) throw pw.retry(600, "Too many slots used");
    const fn = res.text.match(/Fichier<\/span>\s*(.*?)\s*</)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;
    const file = res.text.match(/type="hidden" name="file" value="([^<>"]*?)"/)?.[1];
    if (!file) throw pw.error("dl.free.fr did not give a download link");

    const post = await pw.post(`${url.origin}/getfile.pl`, { file }, { follow: false, headers: { Referer: res.url } });
    c.checkStatus(post);
    const loc = post.headers.location ? pw.url(post.headers.location, post.url)?.href : null;
    if (!loc) throw pw.error("dl.free.fr did not give a download link");
    if (/overload/i.test(loc)) throw pw.retry(3600, "Server overloaded");
    const headers = { Referer: res.url };
    if (password) headers.Authorization = "Basic " + use("base64").encode(":" + password);
    return { url: loc, headers, connections: 1, name };
  },
});
