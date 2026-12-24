// FurAffinity. After JDownloader's hoster/FuraffinityNet.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/view\/(\d+)\/?$/i)?.[1] ?? null;
}

function findDllink(html) {
  return (
    html.match(/class="download fullsize"><a href="([^"]+)"/i)?.[1] ??
    html.match(/data-fullview-src="([^"]+)"/i)?.[1] ??
    html.match(/"([^"]+\/download\/[^"]+)"/i)?.[1] ??
    null
  );
}

host({
  id: "furaffinity",
  name: "FurAffinity",
  version: 1,
  domains: ["furaffinity.net"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || /not in our database/i.test(res.text)) return c.row(url, null, null, true);
    if (res.status >= 400 || !res.url.includes(id)) return c.row(url, null, null, false);
    const dl = findDllink(res.text);
    if (!dl) return c.row(url, null, null, false);
    const full = c.absUrl(dl, res.url);
    const name = pw.url(full)?.parts?.at(-1) ?? `${id}.jpg`;
    return c.row(url, name, null);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.status === 503) throw pw.retry(300, "Server error 503 too many requests");
    if (res.gone || /not in our database/i.test(res.text)) throw pw.gone();
    c.checkStatus(res, "FurAffinity");
    if (!res.url.includes(id)) throw pw.error("FurAffinity did not answer as expected");
    if (/>\s*The owner of this page has elected to make it available to registered users only/i.test(res.text)) {
      throw pw.error("Account required to download this file");
    }
    if (/>\s*This submission contains Mature or Adult content|>\s*This content is rated Mature or Adult/i.test(res.text)) {
      throw pw.error("Account required for Mature or Adult content");
    }
    const dl = findDllink(res.text);
    if (!dl) throw pw.error("FurAffinity did not give a download link");
    const full = c.absUrl(dl, res.url);
    const name = pw.url(full)?.parts?.at(-1) ?? `${id}.jpg`;
    return { url: full, headers: { Referer: res.url }, connections: 1, name };
  },
});
