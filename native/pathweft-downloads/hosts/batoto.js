// Bato.to. After JDownloader's hoster/BatoTo.java (https://jdownloader.org).
const c = use("filehosts3-common");

function takesUrl(url) {
  return url.path === "/areader" && /^[a-z0-9]+$/i.test(url.query?.id ?? "") && /^\d+$/.test(url.query?.p ?? "");
}

function extract(html, url) {
  const m =
    html.match(/src="(https?:\/\/img\.(?:batoto\.net|bato\.to)\/comics\/\d{4}\/\d{1,2}\/\d{1,2}\/[a-z0-9]\/read[^/]+\/[^"]+(\.[a-z]+))"/i) ??
    html.match(/<img[^>]+src="(https?:\/\/\w+\.(?:batoto\.net|bato\.to)\/comics\/(?:[^/]+\/)+read[^/]+\/[^"]+(\.[a-z]+))"/i);
  const title = c.cleanName(html.match(/document\.title = '([^<>"]*?) \| Batoto!';/i)?.[1]) ?? `${url.query.id}_${url.query.p}`;
  return { dllink: m?.[1] ?? null, name: m ? `${title}${m[2]}` : null };
}

host({
  id: "batoto",
  name: "Bato.to",
  version: 1,
  domains: [
    "bato.to", "battwo.com", "batotoo.com", "dto.to", "hto.to", "mangatoto.to", "mto.to", "wto.to",
    "comiko.net", "batocomic.com", "batocomic.net", "batocomic.org", "comiko.org", "mangatoto.com",
    "mangatoto.net", "mangatoto.org", "readtoto.com", "readtoto.net", "readtoto.org", "xbato.com",
    "xbato.net", "xbato.org", "zbato.com", "zbato.net", "zbato.org", "ato.to", "bato.ac", "bato.bz",
    "bato.cc", "bato.cx", "bato.day", "bato.id", "bato.pw", "bato.red", "bato.run", "bato.sh",
    "bato.vc", "batoto.in", "batoto.tv", "batotwo.com", "batpub.com", "batread.com", "jto.to",
    "kuku.to", "lto.to", "nto.to", "okok.to", "ruru.to", "vba.to", "vto.to", "wba.to", "xba.to",
    "xdxd.to", "xto.to", "yba.to", "yto.to", "zba.to",
  ],
  takes: takesUrl,
  async list(url) {
    if (!takesUrl(url)) throw pw.gone();
    const res = await pw.get(url.href, { headers: { "X-Requested-With": "XMLHttpRequest", Referer: `http://${url.host}/reader` } });
    if (res.gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const ex = extract(res.text, url);
    if (!ex.dllink) return c.row(url, null, null, false);
    return c.row(url, ex.name, null);
  },
  async direct(url) {
    if (!takesUrl(url)) throw pw.gone();
    const res = await pw.get(url.href, { headers: { "X-Requested-With": "XMLHttpRequest", Referer: `http://${url.host}/reader` } });
    if (res.status === 503) throw pw.retry(60, "Server error 503 too many connections");
    c.checkStatus(res, "Bato.to");
    const ex = extract(res.text, url);
    if (!ex.dllink) throw pw.error("Bato.to did not give a download link");
    return { url: ex.dllink, headers: { Referer: res.url }, connections: 1, name: ex.name };
  },
});
