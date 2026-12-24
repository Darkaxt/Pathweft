// Pixhost. After JDownloader's hoster/PixhostTo.java (https://jdownloader.org).
const c = use("filehosts1-common");

function parse(url) {
  const m = (url?.path ?? "").match(/^\/(?:show|thumbs|images)\/(\d+)\/(\d+)_([^/<>#]+)$/);
  return m ? { dir: m[1], id: m[2], file: m[3] } : null;
}

function showUrl(url) {
  const p = parse(url);
  const host = url.host.toLowerCase().replace(/^[^.]+\.(?=(?:pixhost\.|pixho\.|workingproxy\.))/, "");
  const dom = host === "pixhost.to" ? "pixhost.cc" : host;
  return `https://${dom}/show/${p.dir}/${p.id}_${p.file}`;
}

function isGone(res) { return />\s*Picture doesn't exist/i.test(res.text); }

host({
  id: "pixhost",
  name: "Pixhost",
  version: 1,
  domains: ["pixhost.cc", "pixhost.to", "pixho.st", "workingproxy.link"],

  takes(url) { return parse(url) !== null; },

  async list(url) {
    const p = parse(url);
    if (!p) throw pw.gone();
    const res = await pw.get(showUrl(url));
    const name = `${p.id}_${p.file}`;
    return c.listRes(res, url.href, isGone(res) ? null : name, null, isGone);
  },

  async direct(url) {
    const p = parse(url);
    if (!p) throw pw.gone();
    const res = await pw.get(showUrl(url));
    c.checkRes(res, "pixhost.cc", isGone);
    const dl = res.text.match(/(https?:\/\/[^/]+\/images\/[^<>"']+)/)?.[1];
    if (!dl) throw pw.error("pixhost.cc did not answer as expected");
    return { url: c.clean(dl), headers: { Referer: res.url }, connections: 1, name: `${p.id}_${p.file}` };
  },
});
