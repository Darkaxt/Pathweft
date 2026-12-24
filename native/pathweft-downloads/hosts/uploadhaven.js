// UploadHaven. After JDownloader's hoster/UploadhavenCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/download\/([a-f0-9]{32})$/i)?.[1] ?? null;
}

function scanInfo(html) {
  const name = c.cleanName(
    html.match(/File\s*:\s*([^<>"]+)<br>/i)?.[1] ??
    html.match(/>\s*Download file - ([^<>"]+)\s*?</i)?.[1]
  );
  const size = pw.size(html.match(/Size\s*:\s+([^\r\n<]+?)\s{2,}/i)?.[1]);
  return { name, size };
}

host({
  id: "uploadhaven",
  name: "UploadHaven",
  version: 1,
  domains: ["uploadhaven.com"],
  takes: url => fid(url) !== null,
  async list(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const headers = password && /^https?:\/\//i.test(password) ? { Referer: password } : {};
    const res = await pw.get(url.href, { headers });
    if (res.gone || c.goneAddress(res, id)) return c.row(url, null, null, true);
    if (res.status >= 400 || !res.url.includes(id)) return c.row(url, null, null, false);
    if (/>\s*Hotlink protection active/i.test(res.text)) return c.row(url, id, null, false);
    const info = scanInfo(res.text);
    if (!info.name && !info.size && !pw.forms(res.text).some(f => f.id === "form-join" || f.id === "form-download")) {
      return c.row(url, null, null, false);
    }
    return c.row(url, info.name ?? id, info.size);
  },
  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    let referer = password ? password.trim() : null;
    if (referer && !/^https?:\/\//i.test(referer)) referer = `https://${referer.replace(/^\/+/, "")}`;
    const headers = referer ? { Referer: referer } : {};
    let res = await pw.get(url.href, { headers });
    if (res.gone || c.goneAddress(res, id)) throw pw.gone();
    c.checkStatus(res, "UploadHaven");
    if (!res.url.includes(id)) throw pw.error("UploadHaven did not answer as expected");
    if (/>\s*Hotlink protection active/i.test(res.text)) throw pw.password();
    const info = scanInfo(res.text);
    const form = pw.forms(res.text).find(f => f.id === "form-join" || f.id === "form-download");
    if (!form) throw pw.error("UploadHaven did not give a download link");
    const waitStr =
      res.text.match(/var\s*seconds\s*=\s*(\d+)\s*;/i)?.[1] ??
      res.text.match(/class\s*=\s*"download-timer-seconds[^"]*"\s*>\s*(\d+)/i)?.[1];
    const waitSec = (waitStr ? Number(waitStr) : 5) + 3;
    if (waitSec > 600) throw pw.retry(waitSec, `UploadHaven: wait ${waitSec} s`);
    await pw.wait(waitSec, `UploadHaven: ${waitSec} s`);
    const action = form.action ? c.absUrl(form.action, res.url) : res.url;
    res = await pw.post(action, form.fields, { headers: { Referer: res.url } });
    c.checkStatus(res, "UploadHaven");
    const dllink =
      res.text.match(/downloadFile"\)\.attr\("src",\s*"(https?:[^">]+)/i)?.[1] ??
      res.text.match(/(https?:\/\/[A-Za-z0-9-]+\.uploadhaven\.com\/[^"]+key=[^"]+)/i)?.[1];
    if (!dllink) throw pw.error("UploadHaven did not give a download link");
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name: info.name ?? id };
  },
});
