// emuparadise.me host script. After JDownloader's EmuParadiseMe.java (https://jdownloader.org).

const c = use("filehosts1-common");

function isRomUrl(url) {
  return /^\/[^/]+\/[^/]+\/\d+(?:-download)?$/i.test(url.path);
}

function parseInfo(html, urlStr) {
  let name = null;
  let size = null;
  if (/-download$/i.test(urlStr)) {
    const m = html.match(/>\s*Download\s*(.*?)<\/a><font[^>]+>\s*-\s*File Size:\s*(\d+(?:\.\d+)?[KMG]B?)<\/font>/i);
    name = m?.[1] ?? null;
    size = m?.[2] ?? null;
  } else {
    name = html.match(/Download:\s*<a[^>]*>([^<]+)<\/a>/i)?.[1] ?? null;
    size = html.match(/>Size:\s*(\d+[^<]+)</i)?.[1] ??
      html.match(/\s*title="Download.*?\((\d+(?:\.\d+)?[KMG]B?)\)/i)?.[1] ?? null;
  }
  if (size && /[KMG]$/i.test(size.trim())) size = size.trim() + "B";
  return { name: c.clean(name), size };
}

host({
  id: "emuparadise",
  name: "EmuParadise",
  version: 1,
  domains: ["emuparadise.me"],

  takes(url) { return isRomUrl(url); },

  async list(url) {
    const res = await pw.get(url.href);
    const gone = res.gone || />\s*Unforunately this file has been removed/i.test(res.text);
    const { name, size } = parseInfo(res.text, res.url);
    return c.listRes(res, url.href, name, size, () => gone);
  },

  async direct(url) {
    let res = await pw.get(url.href);
    c.checkRes(res, "emuparadise.me", r => />\s*Unforunately this file has been removed/i.test(r.text));
    const { name } = parseInfo(res.text, res.url);
    let dl = res.text.match(/>\s*Download:?\s*<a href="(\/[^"]+)"/i)?.[1];
    if (!dl) {
      const romId = url.path.match(/\/(\d+)(?:-download)?$/)?.[1];
      if (!/-download$/i.test(res.url) && romId && res.text.includes(`${romId}-download"`)) {
        res = await pw.get(`${res.url}-download`, { headers: { Referer: res.url } });
      }
      dl = res.text.match(/"(\/roms\/get-download\.php[^"]+)"/)?.[1];
      if (!dl && />\s*This game is unavailable/i.test(res.text)) throw pw.error("This game is unavailable");
    }
    if (!dl) throw pw.error(name ? "emuparadise.me did not give a download link" : "emuparadise.me did not answer as expected");
    return { url: pw.url(c.clean(dl), res.url).href, headers: { Referer: res.url }, connections: 1, name };
  },
});
