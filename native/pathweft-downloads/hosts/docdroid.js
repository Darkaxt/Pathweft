// docdroid.net host script. After JDownloader's DocdroidNet.java (https://jdownloader.org).

const c = use("filehosts1-common");

function fid(url) {
  const id = url.path.match(/^\/([A-Za-z0-9-]+)(?:\/[^/]+)?$/)?.[1] ?? null;
  return /^(?:about|account|api|blog|contact|dashboard|faq|features|help|login|plans|pricing|privacy|register|search|settings|signup|terms|upload)$/i.test(id ?? "") ? null : id;
}

function pickDllink(entries, html) {
  if (Array.isArray(entries?.links)) {
    for (const item of entries.links) {
      if (String(item?.rel ?? "").toLowerCase() === "download" && item?.uri) return String(item.uri);
    }
  }
  return html.match(/(https?:\/\/[^/"]+\/file\/download\/[^"']+)/)?.[1] ?? null;
}

host({
  id: "docdroid",
  name: "DocDroid",
  version: 2,
  domains: ["docdroid.net", "docdro.id"],

  takes(url) { return !!fid(url); },

  async list(url) {
    const id = fid(url);
    if (!id) return c.row(url.href, null, null, true);
    const res = await pw.get(`https://www.docdroid.net/api/document/${id}`);
    if (res.gone) return c.row(url.href, null, null, true);
    if (res.status === 403) {
      const page = await pw.get(url.href);
      const name = page.text.match(/<h1 class="text-center">([^<>"]+)<\/h1>/)?.[1] ??
        page.text.match(/<title>([^<>"]+) - DocDroid<\/title>/)?.[1];
      return c.listRes(page, url.href, name ?? id, null);
    }
    if (res.status >= 500) return c.row(url.href, null, null, false);
    const data = (() => { try { return JSON.parse(res.text)?.data; } catch { return null; } })();
    return c.row(url.href, c.clean(data?.filename) ?? id, null, false);
  },

  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    let res = await pw.get(`https://www.docdroid.net/api/document/${id}`);
    let entries = null;
    let name = null;
    if (res.status === 403) {
      res = await pw.get(url.href);
      c.checkRes(res, "docdroid.net");
      name = c.clean(res.text.match(/<h1 class="text-center">([^<>"]+)<\/h1>/)?.[1] ??
        res.text.match(/<title>([^<>"]+) - DocDroid<\/title>/)?.[1]);
    } else {
      c.checkRes(res, "docdroid.net");
      entries = c.parseJson(res.text, "docdroid.net")?.data ?? null;
      name = c.clean(entries?.filename);
      if (entries?.allow_download === false) throw pw.error("This document is not downloadable");
    }

    let dl = null;
    if (res.url.includes("/password")) {
      if (!password) throw pw.password();
      const csrf = res.text.match(/"csrfToken"\s*:\s*"([^"]+)"/)?.[1];
      if (!csrf) throw pw.error("docdroid.net did not give a download link");
      const r2 = await pw.post(res.url, null, {
        json: { password, errors: { errors: {} }, busy: true, successful: false },
        headers: { "x-requested-with": "XMLHttpRequest", "x-csrf-token": csrf, Origin: pw.url(res.url).origin, Referer: res.url },
      });
      if (/"error"\s*:\s*"[^"]+"/.test(r2.text) || r2.url.includes("/password")) throw pw.password();
      res = r2;
    } else {
      dl = pickDllink(entries, res.text);
    }
    if (!dl) {
      if (res.url.includes("/api/")) res = await pw.get(url.href);
      const raw = res.text.match(/json='(\{.*?\})'/s)?.[1];
      if (raw) entries = c.parseJson(raw, "docdroid.net");
      dl = pickDllink(entries, res.text);
    }
    if (!dl) throw pw.error(name ? "docdroid.net did not give a download link" : "docdroid.net did not answer as expected");
    return { url: dl, headers: { Referer: res.url }, connections: 2, name: name ?? id };
  },
});
