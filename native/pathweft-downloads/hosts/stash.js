// Sta.sh. After JDownloader's hoster/StaSh.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  const m = (url?.path ?? "").match(/^\/(?:zip\/)?([a-z0-9]+)$/i);
  if (!m || /^(?:muro|writer|login)$/i.test(m[1])) return null;
  return m[1];
}

function extract(html, id) {
  const name = c.cleanName(html.match(/(?:name|property)="og:title"[^>]*content="([^<>"]*?)"/i)?.[1]) ?? id;
  const sizeStr =
    html.match(/<label>\s*Image Size:\s*<\/label>([^<>"]*?)<br>/i)?.[1] ??
    html.match(/<dt>\s*Image Size\s*<\/dt><dd>([^<>"]*?)<\/dd>/i)?.[1] ??
    html.match(/<label>\s*File Size:\s*<\/label>([^<>"]*?)<br\/>/i)?.[1];
  const dl =
    html.match(/"(https?:\/\/[^/]+\/_api\/download\/file[^"]+)"/i)?.[1] ??
    html.match(/"src":"(https?:[^<>"]*?mp4)"/i)?.[1] ??
    html.match(/"(https?:\/\/(?:www\.)?sta\.sh\/download\/[^<>"]*?)"/i)?.[1] ??
    html.match(/(?:name|property)="og:image"\s+content="(https?:\/\/[^<>"]*?)"/i)?.[1] ??
    null;
  return { name, size: sizeStr ? pw.size(sizeStr.replace(/,/g, "")) : null, dllink: dl ? pw.unescape(dl.replace(/\\\//g, "/")) : null };
}

host({
  id: "stash",
  name: "Sta.sh",
  version: 1,
  domains: ["sta.sh"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    const gone = res.gone || /\/error-title-oops\.png\)|The page you wanted to visit doesn't exist|,target: 'motionbooks\//i.test(res.text);
    if (gone) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const ex = extract(res.text, id);
    if (!ex.dllink && !ex.size) return c.row(url, null, null, false);
    return c.row(url, ex.name, ex.size);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || /\/error-title-oops\.png\)|The page you wanted to visit doesn't exist|,target: 'motionbooks\//i.test(res.text)) throw pw.gone();
    c.checkStatus(res, "Sta.sh");
    if (/>Mature Content Filter</i.test(res.text)) throw pw.error("Account required to download Mature content");
    const ex = extract(res.text, id);
    if (!ex.dllink) throw pw.error("Sta.sh did not give a download link");
    return { url: ex.dllink, headers: { Referer: res.url }, connections: 1, name: ex.name };
  },
});
