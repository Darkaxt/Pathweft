// Doci.pl. After JDownloader's hoster/DociPl.java (https://jdownloader.org).
const c = use("filehosts2-common");

host({
  id: "doci",
  name: "Doci.pl",
  version: 1,
  domains: ["doci.pl"],

  takes(url) {
    return url.parts.length >= 1 && !/^(?:account|download|regulations-pl)$/i.test(url.parts[0]);
  },

  async list(url) {
    const res = await pw.get(url.href);
    if (res.gone) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    const fn = res.text.match(/class="content"\s*><section><h1>([^<>"]+)<\/h1>/)?.[1];
    const fs = res.text.match(/<td>\s*Rozmiar\s*:\s*<\/td>\s*<td>\s*([^<>"]+)\s*</)?.[1];
    if (!fn && !fs) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, fn ? pw.unescape(fn).trim() : null, fs ? pw.size(fs) : null, false);
  },

  async direct(url) {
    const res = await pw.get(url.href);
    c.checkStatus(res);
    if (res.gone) throw pw.gone();
    const fn = res.text.match(/class="content"\s*><section><h1>([^<>"]+)<\/h1>/)?.[1];
    const name = fn ? pw.unescape(fn).trim() : null;
    const fidStr = res.text.match(/data-file-id=(\d+)/)?.[1]
      ?? res.text.match(/data-item-id="(\d+)"/)?.[1]
      ?? res.text.match(/stream\.[^/]+\/pdf\/(\d+)/)?.[1];
    if (!fidStr) throw pw.error("Doci.pl did not give a download link");
    const fid = Number(fidStr);

    const post = await pw.post(`${url.origin}/download/payment_info`, null, {
      json: { code: "", download_from_dir: 0, file_id: fid, item_id: fid, item_type: 1, menu_visible: 0, no_headers: 1 },
      headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url },
    });
    c.checkStatus(post);
    let data; try { data = JSON.parse(post.text); } catch { throw pw.error("Doci.pl did not answer as expected"); }
    if (data?.success === false) throw pw.error("Account required to download bigger files");
    const dlData = data?.response?.download_data;
    const dlBase = dlData?.download_url ? String(dlData.download_url) : null;
    const time = dlData?.time != null ? String(dlData.time) : null;
    if (!dlBase || !time) throw pw.error("Doci.pl did not give a download link");
    return { url: `${dlBase}${fidStr}/${time}`, headers: { Referer: res.url }, connections: 1, name };
  },
});
