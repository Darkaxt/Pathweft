// softpedia.com host script. After JDownloader's SoftPediaCom.java (https://jdownloader.org).

const c = use("filehosts1-common");

function takesPath(path) {
  return !/index\d*\.s?html/i.test(path) && /^\/(?:get\/.+\/.+\.shtml|progDownload\/.+-download-\d+\.s?html)$/i.test(path);
}

function pageUrl(url) {
  const m = url.path.match(/^\/progDownload\/(.*?)-Download-\d+\.html$/i);
  return m ? `https://www.softpedia.com/get/Programming/${m[1]}.shtml` : url.href;
}

function parseName(html) {
  return c.clean(
    html.match(/FILENAME:.+?title="([^"]+)/)?.[1] ??
    html.match(/google_ad_section_start --><h1>(.*?)<br\/><h1></)?.[1] ??
    html.match(/property="og:title" content="(?:Download )?([^<>"]*?)(?: Download)?"/)?.[1] ??
    html.match(/<title>(?:(?:Free )?Download )?([^<>"]*?)(?: Free Download(?: - Softpedia)?)?<\/title>/)?.[1]
  );
}

host({
  id: "softpedia",
  name: "Softpedia",
  version: 1,
  domains: ["softpedia.com"],

  takes(url) { return takesPath(url.path); },

  async list(url) {
    const res = await pw.get(pageUrl(url));
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.text.length <= 100) return c.row(url.href, null, null, false);
    const name = parseName(res.text);
    const size = res.text.match(/([0-9.]+ (?:GB|MB|KB))/)?.[1];
    return c.listRes(res, url.href, name, size);
  },

  async direct(url) {
    const res = await pw.get(pageUrl(url));
    c.checkRes(res, "softpedia.com");
    if (res.text.length < 100) throw pw.retry(300, "Server error");
    const name = parseName(res.text);
    const fileId = res.text.match(/var spjs_prog_id=(\d+);/)?.[1];
    if (!fileId) throw pw.error(name ? "softpedia.com did not give a download link" : "softpedia.com did not answer as expected");
    const root = res.text.match(/var sp_xaja_root="([^"]+)/)?.[1] ?? "https://www.softpedia.com/";
    const r1 = await pw.post(pw.url("_xaja/dlinfo.php", root).href, [["t", "15"], ["id", fileId]], { headers: { Referer: res.url } });
    const mirror = r1.text.match(/'(https?:\/\/[^<>']*?dyn-postdownload\.php\/[^<>']*?)'/)?.[1] ??
      r1.text.match(/(\/dyn-postdownload\.php\?p=\d+&t=\d&i=\d)"/)?.[1];
    if (!mirror) throw pw.error("softpedia.com did not give a download link");
    const r2 = await pw.get(pw.url(mirror, res.url).href, { headers: { Referer: res.url } });
    const dl = r2.text.match(/<meta http-equiv="refresh" content="\d+; url=(https?:\/\/.*?)"/)?.[1] ??
      r2.text.match(/automatically in a few seconds\.\.\. If it doesn't, please <a href="(https?:\/\/.*?)"/)?.[1] ??
      r2.text.match(/"(https?:\/\/download.*?\.softpedia\.com\/dl\/[a-z0-9]+\/[a-z0-9]+\/\d+\/.*?)"/)?.[1];
    if (!dl) throw pw.error("softpedia.com did not give a download link");
    return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
  },
});
