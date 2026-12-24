// ModsFire. After JDownloader's hoster/ModsfireCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/([A-Za-z0-9]+)$/)?.[1] ?? null;
}

function parseInfo(html) {
  const m = html.match(/class="name-file">([^<>"]+) - (\d+(?:\.\d{1,2})? [A-Za-z]+)<\/div>/);
  const name = html.match(/<title>Download file ([^<>"]+) - First Step - ModsFire\.com<\/title>/)?.[1] ?? m?.[1];
  return { name: c.clean(name), size: m?.[2] };
}

host({
  id: "modsfire",
  name: "ModsFire",
  version: 1,
  domains: ["modsfire.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.status >= 500 || !res.text.includes(`/download/${id}`)) return c.row(url.href, null, null, false);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, () => false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "modsfire.com");
    if (!res.text.includes(`/download/${id}`)) throw pw.error("modsfire.com did not answer as expected");
    const { name } = parseInfo(res.text);
    return { url: `${url.origin}/d/${id}`, headers: { Referer: res.url }, connections: 1, name };
  },
});
