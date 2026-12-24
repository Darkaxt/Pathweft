// epubbooks.com host script. After JDownloader's EpubbooksCom.java (https://jdownloader.org).

const c = use("filehosts1-common");

function fid(url) {
  return url.path.match(/^\/downloads\/(\d+)$/)?.[1] ?? null;
}

host({
  id: "epubbooks",
  name: "epubBooks",
  version: 1,
  domains: ["epubbooks.com"],

  takes(url) { return !!fid(url); },

  async list(url) {
    const id = fid(url);
    if (!id) return c.row(url.href, null, null, true);
    return c.row(url.href, `${id}.epub`, null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.post("https://www.epubbooks.com/downloads", null, {
      json: { id: Number(id) },
      headers: { "X-Requested-With": "XMLHttpRequest", Referer: "https://www.epubbooks.com/" },
    });
    c.checkRes(res, "epubbooks.com");
    if (/You have reached your \d+-hour download limit/i.test(res.text)) {
      throw pw.retry(300, "Download limit reached");
    }
    const data = c.parseJson(res.text, "epubbooks.com");
    if (!data?.id) throw pw.error("epubbooks.com did not give a download link");
    const dl = `https://www.epubbooks.com/downloads/${data.id}/file`;
    return { url: dl, headers: { Referer: "https://www.epubbooks.com/" }, connections: 1, name: null };
  },
});
