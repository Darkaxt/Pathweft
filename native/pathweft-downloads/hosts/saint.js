// Saint / Turbo.cr. After JDownloader's hoster/SaintTo.java (https://jdownloader.org).
const c = use("filehosts1-common");

function parse(url) {
  const p = url?.path ?? "";
  let m;
  if ((m = p.match(/^\/embed\/([A-Za-z0-9_-]+)$/i))) return { kind: "embed", id: m[1] };
  if ((m = p.match(/^\/v\/([A-Za-z0-9_-]+)$/i))) return { kind: "v", id: m[1] };
  if ((m = p.match(/^\/d\/([a-zA-Z0-9_/+=\-%]+)$/i))) return { kind: "d", id: m[1] };
  if (p.toLowerCase() === "/api/download.php" && url.query.file) return { kind: "direct", id: url.query.file };
  return null;
}

function isGone(res) {
  return /"(?:Video not found|Video has been removed)|File not found in the database/i.test(res.text);
}

function parseInfo(html, kind) {
  let name = null, size = null;
  if (kind === "embed") name = html.match(/property="og:title" content="([^"]+)"/)?.[1];
  else if (kind === "v") {
    name = html.match(/id="videoTitle"[^>]*>([^<]+)</)?.[1];
    size = html.match(/id="videoSize"[^>]*>(\d+[^<]+)<\/span>/)?.[1];
  } else if (kind === "d") {
    name = html.match(/id="fileName"[^>]*>([^<]+)<\/div>/)?.[1] ??
      html.match(/originalFilename:\s*"([^"]+)"/)?.[1] ??
      html.match(/filename:\s*"([^"]+)"/)?.[1];
    const bytes = html.match(/id="fileSizeBytes">\s*(\d+)/)?.[1];
    const vague = html.match(/>\s*Size\s*<\/dt>\s*<dd[^>]*>(\d+[^<]+)<\/dd>/)?.[1];
    const b = bytes ? Number(bytes) : 0, v = vague ? (pw.size(vague) ?? 0) : 0;
    size = b > v ? b : (v || null);
  }
  return { name: c.clean(name), size };
}

host({
  id: "saint",
  name: "Turbo.cr / Saint",
  version: 1,
  domains: ["turbo.cr", "turbovid.cr", "saint.to", "saint2.su", "saint2.cr"],

  takes(url) { return parse(url) !== null; },

  async list(url) {
    const p = parse(url);
    if (!p) throw pw.gone();
    if (p.kind === "direct") return c.row(url.href, p.id, null, false);
    const res = await pw.get(url.href);
    const { name, size } = parseInfo(res.text, p.kind);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    const p = parse(url);
    if (!p) throw pw.gone();
    if (p.kind === "direct") return { url: url.href, headers: { Referer: url.href }, connections: 8, name: p.id };
    const res = await pw.get(url.href);
    c.checkRes(res, "turbo.cr", isGone);
    let { name } = parseInfo(res.text, p.kind);
    let dl = res.text.match(/<source src\s*=\s*"(https?:\/\/[^"]+)" type="video\/mp4">/)?.[1] ??
      res.text.match(/<a href="(https?:\/\/[^"]+)"[^>]*>\s*Download Video/)?.[1];
    if (!dl) {
      const sr = await pw.get(`${pw.url(res.url).origin}/api/sign?v=${encodeURIComponent(p.id)}`, { headers: { Referer: res.url } });
      if (sr.gone) throw pw.gone();
      let data = null;
      try { data = JSON.parse(sr.text); } catch { /* not json */ }
      if (!data) throw pw.error(name ? "turbo.cr did not give a download link" : "turbo.cr did not answer as expected");
      if (data.success === false) throw pw.error(String(data.error ?? "turbo.cr did not give a download link"));
      dl = typeof data.url === "string" && data.url ? data.url : null;
      name = data.original_filename || data.filename || name;
    }
    if (!dl) throw pw.error(name ? "turbo.cr did not give a download link" : "turbo.cr did not answer as expected");
    return { url: dl, headers: { Referer: url.href }, connections: 8, name };
  },
});
