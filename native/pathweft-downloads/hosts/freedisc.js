// FreeDisc.pl. After JDownloader's hoster/FreeDiscPl.java (https://jdownloader.org).
const c = use("filehosts1-common");

function parseUrl(url) {
  const f = (url?.path ?? "").match(/^\/([A-Za-z0-9_-]+),f-(\d+)(?:,([\w-]+))?$/);
  if (f) return { user: f[1], id: f[2], embed: null };
  const e = (url?.path ?? "").match(/^\/embed\/(audio|video)\/(\d+)$/i);
  if (e) return { user: null, id: e[2], embed: e[1].toLowerCase() };
  return null;
}

host({
  id: "freedisc",
  name: "FreeDisc.pl",
  version: 1,
  domains: ["freedisc.pl"],

  takes(url) { return parseUrl(url) !== null; },

  async list(url) {
    const p = parseUrl(url);
    if (!p) throw pw.gone();
    if (p.user) {
      const res = await pw.get(`https://freedisc.pl/file/file_data/get/${p.user}/${p.id}`, {
        headers: { Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest" },
      });
      if (res.gone) return c.row(url.href, null, null, true);
      if (res.status >= 500) return c.row(url.href, null, null, false);
      let data;
      try { data = JSON.parse(res.text)?.response?.data; } catch { return c.row(url.href, null, null, false); }
      if (!data) return c.row(url.href, null, null, false);
      if (data.file_exists === false || data.file_abused === true) return c.row(url.href, null, null, true);
      const fd = data.file_data ?? {};
      const name = fd.fileName ? (fd.fileExtension ? `${fd.fileName}.${fd.fileExtension}` : String(fd.fileName)) : null;
      const size = fd.fileSize != null ? Number(fd.fileSize) : null;
      return c.row(url.href, name, isNaN(size) ? null : size, false);
    }
    const res = await pw.get(url.href);
    const gone = res.gone || /Ten plik został usunięty|Użytkownik nie posiada takiego pliku|<title>404 error/i.test(res.text);
    return c.listRes(res, url.href, `${p.id}.${p.embed === "audio" ? "mp3" : "mp4"}`, null, () => gone);
  },

  async direct(url) {
    const p = parseUrl(url);
    if (!p) throw pw.gone();
    let name = null, streamUrl = null;
    if (p.user) {
      const res = await pw.get(`https://freedisc.pl/file/file_data/get/${p.user}/${p.id}`, {
        headers: { Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest" },
      });
      c.checkRes(res, "freedisc.pl");
      const data = c.parseJson(res.text, "freedisc.pl")?.response?.data;
      if (!data) throw pw.error("freedisc.pl did not answer as expected");
      if (data.file_exists === false || data.file_abused === true) throw pw.gone();
      const fd = data.file_data ?? {};
      name = fd.fileName ? (fd.fileExtension ? `${fd.fileName}.${fd.fileExtension}` : String(fd.fileName)) : null;
      if (String(fd.inTrash ?? "") === "1") throw pw.error("freedisc.pl requires an account for this file");
      const cl = data.file_interface_data?.content_link ?? "";
      if (/\/embed\/audio\/\d+/i.test(cl)) streamUrl = `https://freedisc.pl/embed/audio/${p.id}`;
      else if (/\/embed\/video\/\d+/i.test(cl)) streamUrl = `https://freedisc.pl/embed/video/${p.id}`;
    } else {
      streamUrl = `https://freedisc.pl/embed/${p.embed}/${p.id}`;
    }

    const pr = await pw.post("https://freedisc.pl/download/payment_info", null, {
      json: { item_id: p.id, item_type: 1, code: "", file_id: Number(p.id), no_headers: 1, menu_visible: 0 },
      headers: { Accept: "application/json, text/javascript, */*; q=0.01", "X-Requested-With": "XMLHttpRequest", Referer: url.href },
    });
    const resp = c.parseJson(pr.text, "freedisc.pl")?.response ?? {};
    const dd = resp.download_data;
    if (dd?.download_url && dd?.item_id && dd?.time) {
      return { url: `${dd.download_url}${dd.item_id}/${dd.time}`, headers: { Referer: url.href }, connections: 1, name };
    }
    if (streamUrl) {
      const sr = await pw.get(streamUrl, { headers: { Referer: url.href } });
      const dl = sr.text.match(/data-video-url="(https?:\/\/[^<>"]*?)"/)?.[1] ??
        sr.text.match(/(https?:\/\/stream\.[^/]+\/(?:audio|video)\/\d+\/[^/"]+)/)?.[1];
      if (dl) return { url: dl, headers: { Referer: sr.url }, connections: 8, name };
    }
    const html = String(resp.html ?? "");
    if (/Pobranie plików większych jak/i.test(html)) throw pw.error("freedisc.pl requires an account for this file");
    if (/Wykorzystałeś limit \d+ darmowych pobrań/i.test(html)) throw pw.retry(300, "Daily download limit reached");
    throw pw.error("freedisc.pl did not give a download link");
  },
});
