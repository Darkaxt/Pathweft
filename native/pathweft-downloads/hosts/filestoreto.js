// Filestore.to. After JDownloader's hoster/FilestoreTo.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  if (url.path !== "/" && url.path !== "") return null;
  return /^[A-Z0-9]+$/i.test(url.query?.d ?? "") ? url.query.d : null;
}

const GONE_RE = />\s*Datei nicht gefunden|>\s*DIE DATEI EXISTIERT LEIDER NICHT MEHR|>\s*Datei gesperrt|Entweder wurde die Datei von unseren Servern entfernt oder der Download-Link war|>\s*Für diese Datei ist eine Take Down-Meldung eingegangen/i;

function checkErrors(res) {
  const html = res.text ?? "";
  if (res.gone || GONE_RE.test(html)) throw pw.gone();
  if (/Derzeit haben wir leider keinen freien Downloadslots frei|>\s*Leider sind aktuell keine freien Downloadslots/i.test(html)) {
    throw pw.retry(600, "No free slots available");
  }
  if (/\/error\/limit/i.test(res.url)) throw pw.retry(300, "Wait before starting new downloads");
  if (/Derzeit haben wir Serverprobleme und arbeiten daran/i.test(html)) throw pw.retry(900, "Server issues");
  if (/>\s*Es steht aktuell kein Server zum Download zur Verfügung/i.test(html)) throw pw.retry(600, "No server available");
  if (/>\s*503 - Service Temporarily Unavailable\s*</i.test(html)) throw pw.retry(300, "Server error 503");
  const err =
    html.match(/class="alert alert-danger page-alert mb-2"[^>]*>\s*<strong>Download-Fehler<\/strong>\s*<br>([^<]+)</i)?.[1] ??
    html.match(/class="alert alert-danger page-alert mb-2">\s*<strong>([^>]+)<\/strong>/i)?.[1];
  if (err) {
    if (/^Datei noch nicht bereit$/i.test(err.trim())) throw pw.retry(300, err.trim());
    throw pw.error(err.trim());
  }
}

function scanInfo(html) {
  const clean = html.replace(/[\r\n\t]+/g, " ").replace(/&nbsp;/gi, " ");
  const name = c.cleanName(clean.match(/class="file">\s*(.*?)\s*<\//i)?.[1]);
  const sizeStr =
    clean.match(/<small>\s*(?:Dateigröße|Filesize)\s*<\/small>\s*<div\s+class\s*=\s*"size"\s*>\s*(\d+[^<]+)</i)?.[1] ??
    clean.match(/class="size">\s*(\d+[^<]+)</i)?.[1];
  return { name, size: sizeStr ? pw.size(sizeStr.replace(/,/g, ".")) : null };
}

host({
  id: "filestoreto",
  name: "Filestore.to",
  version: 1,
  domains: ["filestore.to"],
  takes: url => fid(url) !== null,
  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    if (res.gone || GONE_RE.test(res.text)) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const info = scanInfo(res.text);
    if (!info.name && !info.size) return c.row(url, null, null, false);
    return c.row(url, info.name, info.size);
  },
  async direct(url) {
    if (!fid(url)) throw pw.gone();
    let res = await pw.get(url.href);
    checkErrors(res);
    c.checkStatus(res, "Filestore.to");
    const info = scanInfo(res.text);
    let form1 = pw.forms(res.text).find(f => />\s*Download\s*<\/button>/i.test(f.html));
    if (form1) {
      res = await pw.post(form1.action ? c.absUrl(form1.action, res.url) : res.url, form1.fields, { headers: { Referer: res.url } });
      checkErrors(res);
    }
    let form2 = pw.forms(res.text).find(f => />\s*Download starten\s*<\/button>/i.test(f.html));
    if (form2) {
      const waitStr = res.text.match(/data-wait="(\d+)"/i)?.[1];
      const sec = waitStr ? Number(waitStr) : 10;
      if (sec > 600) throw pw.retry(sec, `Filestore.to: wait ${sec} s`);
      if (sec > 0) await pw.wait(sec, `Filestore.to: ${sec} s`);
      res = await pw.post(form2.action ? c.absUrl(form2.action, res.url) : res.url, form2.fields, { headers: { Referer: res.url } });
      checkErrors(res);
    }
    const dllink =
      res.text.match(/<a href\s*=\s*(["'])([^>]*)\1>hier<\/a>/i)?.[2] ??
      res.text.match(/<iframe class\s*=\s*"downframe" src\s*=\s*"([^"]+)"/i)?.[1];
    if (!dllink) throw pw.error("Filestore.to did not give a download link");
    return { url: c.absUrl(dllink, res.url), headers: { Referer: res.url }, connections: 1, name: info.name };
  },
});
