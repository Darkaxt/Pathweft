// Mvpdj (dj1234.com). After JDownloader's hoster/MvpdjCom.java (https://jdownloader.org).
const c = use("filehosts2-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:music\/info-|song\/player\/)(\d+)/i)?.[1] ?? null;
}

function parseInfo(html, id) {
  const title = html.match(new RegExp(`/info-${id}">([^<]+)</a>`))?.[1];
  const fs = html.match(/class="iconfont icon-file [^"]+"><\/i>([^<]+)<\/span>/)?.[1];
  const dl = html.match(/"url"\s*:\s*"([^"]+)"/)?.[1]
    ?? html.match(/<audio[^<]*src="([^"]+)/)?.[1];
  const name = title ? `${pw.unescape(title).trim()}.mp3` : null;
  return { name, size: fs ? pw.size(fs) : null, dl };
}

host({
  id: "mvpdj",
  name: "Mvpdj",
  version: 1,
  domains: ["dj1234.com", "mvpdj.com", "mvpdj.cn"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) return c.listRow(url.href, null, null, true);
    const page = `https://www.dj1234.com/music/info-${id}`;
    const res = await pw.get(page);
    if (res.gone) return c.listRow(page, null, null, true);
    if (res.status >= 500) return c.listRow(page, null, null, false);
    const { name, size, dl } = parseInfo(res.text, id);
    if (!name && size === null && !dl) return c.listRow(page, null, null, false);
    return c.listRow(page, name ?? `${id}.mp3`, size, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const page = `https://www.dj1234.com/music/info-${id}`;
    const res = await pw.get(page);
    c.checkStatus(res);
    if (res.gone) throw pw.gone();
    const { name, dl } = parseInfo(res.text, id);
    if (!dl) throw pw.error("Mvpdj did not give a download link");
    const dllink = pw.url(dl.replace(/\\\//g, "/"), res.url)?.href;
    if (!dllink) throw pw.error("Mvpdj did not give a download link");
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name: name ?? `${id}.mp3` };
  },
});
