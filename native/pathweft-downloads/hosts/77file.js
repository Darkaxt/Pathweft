// 77file. After JDownloader's hoster/SeventySevenFileCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/(?:(?:s|down)\/([A-Za-z0-9]+)|(?:file|down)\/([^/]+)\.html)$/i)?.[1] ??
    (url?.path ?? "").match(/^\/(?:file|down)\/([^/]+)\.html$/i)?.[1] ?? null;
}

function isGone(res) {
  return /<span id="file_size"><\/span>|>\s*此文件已被用户删除|>\s*此文件已被删除/i.test(res.text) || /\/s\/$/.test(res.url);
}

function parseInfo(html) {
  const name = html.match(/<div class="fs-5"[^>]*>([^<]+)<\/div>/)?.[1];
  let size = html.match(/文件大小：\s*<\/b><span class="text-primary fw-bold">([^<]+)<\/span>/)?.[1]?.trim();
  if (size && !/b$/i.test(size)) size += "b";
  return { name: c.clean(name), size };
}

host({
  id: "77file",
  name: "77file",
  version: 1,
  domains: ["77file.com", "77disk.com"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    let res = await pw.get(url.href.replace("/down/", "/s/"));
    const rf = pw.forms(res.text).find(f => c.hasField(f, "file_pwd"));
    if (rf) res = await c.submitForm(rf, res.url);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    let res = await pw.get(url.href.replace("/down/", "/s/"));
    const rf = pw.forms(res.text).find(f => c.hasField(f, "file_pwd"));
    if (rf) res = await c.submitForm(rf, res.url);
    c.checkRes(res, "77file.com", isGone);
    const { name } = parseInfo(res.text);
    const fileId2 = res.text.match(/file_id=(\d+)/)?.[1] ?? res.text.match(/load_down_addr1\('(\d+)'\)/)?.[1];
    if (!fileId2) throw pw.error(name ? "77file.com did not give a download link" : "77file.com did not answer as expected");
    const origin = pw.url(res.url).origin;
    const xhr = { "X-Requested-With": "XMLHttpRequest", Referer: res.url };
    const wait = c.parseJson((await pw.get(`${origin}/ajax_new.php?a=1`, { headers: xhr })).text, "77file.com").waittime;
    if (!(Number(wait) >= 0)) throw pw.error("77file.com did not give a download link");
    if (Number(wait) > 75) throw pw.retry(Number(wait), "Download limit reached");
    const code = await c.captchaAndWait(wait, { kind: "image", image: `${origin}/imagecode.php`, page: res.url }, "77file.com");
    const chk = await pw.post(`${origin}/ajax.php`, [["action", "check_code"], ["code", code]], { headers: xhr });
    if (chk.text.trim() === "false") throw pw.error("Wrong CAPTCHA");
    const r2 = await pw.post(`${origin}/ajax.php`, [["action", "load_down_addr1"], ["file_id", fileId2], ["code", code]], { headers: xhr });
    const dl = r2.text.match(/true\|.*<a href="([^<>"]+)/)?.[1] ?? r2.text.match(/"(https?:\/\/(?:down|dl\d+)\.[^<>"]+)"/)?.[1];
    if (!dl) throw pw.error("77file.com did not give a download link");
    return { url: dl, headers: { Referer: res.url }, connections: 1, name };
  },
});
