// Dropnshare.me. After JDownloader's hoster/DropnshareMe.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  if (url.path !== "/" && url.path !== "") return null;
  return /^[A-Z0-9]{10,}$/i.test(url.query?.d ?? "") ? url.query.d : null;
}

const GONE_RE = />\s*Datei nicht gefunden|>\s*DIE DATEI EXISTIERT LEIDER NICHT MEHR|>\s*Datei gesperrt|Entweder wurde die Datei von unseren Servern entfernt oder der Download-Link war|>\s*Für diese Datei ist eine Take Down-Meldung eingegangen/i;

function checkErrors(res) {
  const html = res.text ?? "";
  if (res.gone || GONE_RE.test(html)) throw pw.gone();
  if (/Derzeit haben wir leider keinen freien Downloadslots frei|>\s*Leider sind aktuell keine freien Downloadslots/i.test(html)) {
    throw pw.retry(600, "No free slots available");
  }
  if (/\/error\/limit/i.test(res.url)) throw pw.retry(300, "Wait before starting new downloads");
  if (/Derzeit haben wir Serverprobleme/i.test(html)) throw pw.retry(900, "Server issues");
  if (/>\s*Es steht aktuell kein Server zum Download zur Verfügung/i.test(html)) throw pw.retry(600, "No server available");
}

function scanInfo(html) {
  const name = c.cleanName(
    html.match(/Dateiname\s*<br \/>\s*<strong[^>]*>([^<]+)<\/strong>/i)?.[1] ??
    html.match(/\/free\/([^/"]+)/i)?.[1]
  );
  const bytes = html.match(/Dateigröße:?\s*<br \/>\s*(\d+)/i)?.[1];
  return { name, size: bytes ? Number(bytes) : null };
}

host({
  id: "dropnshare",
  name: "Dropnshare",
  version: 1,
  domains: ["dropnshare.me"],
  takes: url => fid(url) !== null,
  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || GONE_RE.test(res.text)) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const info = scanInfo(res.text);
    if (!info.name && info.size === null) return c.row(url, null, null, false);
    return c.row(url, info.name, info.size);
  },
  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    checkErrors(res);
    c.checkStatus(res, "Dropnshare");
    const info = scanInfo(res.text);
    const dllink = res.text.match(/href="(https?:\/\/[^"]+)"[^>]*>\s*DOWNLOAD\s*<\/a>/i)?.[1];
    if (!dllink) throw pw.error("Dropnshare did not give a download link");
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name: info.name };
  },
});
