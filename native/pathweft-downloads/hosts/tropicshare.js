// TropicShare. After JDownloader's hoster/TropicShareCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/files\/(\d+)$/)?.[1] ?? null;
}

function isGone(res) { return />\s*File size: <\/span>/i.test(res.text); }

function parseInfo(html) {
  const m = html.match(/<h2>([^<>"]*?)<span style="float: right;font-size: 12px;">\s*File size: ([^<>"]*?)<\/span>/i);
  return { name: c.clean(m?.[1]), size: m?.[2] };
}

host({
  id: "tropicshare",
  name: "TropicShare",
  version: 1,
  domains: ["tropicshare.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "tropicshare.com", isGone);
    const { name } = parseInfo(res.text);
    const id = res.text.match(/fileid="(\d+)"/)?.[1];
    if (!id) throw pw.error(name ? "tropicshare.com did not give a download link" : "tropicshare.com did not answer as expected");
    const capReq = /\/captcha\.php\?download_uid=[a-z0-9]+/i.test(res.text);
    const wait = Number(res.text.match(/<count>\s*(\d+)\s*<\/count/)?.[1] ?? 60);
    const origin = pw.url(res.url).origin;
    const tr = await pw.post(`${origin}/files/time/`, [["id", id]], {
      headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
    });
    const data = c.parseJson(tr.text, "tropicshare.com");
    const status = String(data?.response?.status ?? "");
    if (status.toLowerCase() !== "success") {
      if (status.toLowerCase() === "please wait, while downloading") throw pw.retry(300, status);
      throw pw.retry(300, status || "Download not ready");
    }
    const uid = String(data.uid ?? "");
    const qs = [];
    const since = Date.now();
    if (capReq) {
      const code = (await pw.captcha({ kind: "image", image: `${origin}/captcha.php?download_uid=${encodeURIComponent(uid)}`, page: res.url })).trim().toUpperCase();
      qs.push(`download-captcha=${encodeURIComponent(code)}`);
    }
    qs.push(`uid=${encodeURIComponent(uid)}`);
    if (wait > 0) await c.waitSeconds(wait, "tropicshare.com", since);
    return { url: `${origin}/files/download/?${qs.join("&")}`, headers: { Referer: res.url }, connections: 1, name };
  },
});
