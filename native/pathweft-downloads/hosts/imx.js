// IMX.to. After JDownloader's hoster/ImxTo.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  const p = url?.path ?? "";
  return (
    p.match(/^\/(?:u\/)?(?:i|t)\/\d+\/\d+\/\d+\/([a-z0-9]+)\.[a-z]+$/i)?.[1] ??
    p.match(/^\/(?:i\/|img-)([a-z0-9]+)$/i)?.[1] ??
    null
  );
}

function scanInfo(html, id) {
  let name = c.cleanName(
    html.match(/<title>\s*IMX\.to\s*\/\s*([^<>"]+)\s*<\/title>/i)?.[1] ??
    html.match(/class\s*=\s*"img-title"[^>]*>\s*(.*?)\s*<\//i)?.[1]
  );
  if (name && !/\.[a-z0-9]{2,5}$/i.test(name)) name += ".jpg";
  const sizeStr =
    html.match(/>\s*File size\s*<[^>]*>\s*([^<]+)\s*</i)?.[1] ??
    html.match(/FILESIZE\s*<span[^>]*>([^<]+)<\/span>/i)?.[1];
  return { name: name ?? `${id}.jpg`, size: sizeStr ? pw.size(sizeStr) : null };
}

function findDllink(html) {
  return html.match(/"(https?:\/\/[^/]+\/u\/i\/[^"]+)"\s/i)?.[1] ?? null;
}

host({
  id: "imx",
  name: "IMX.to",
  version: 1,
  domains: ["imx.to"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://imx.to/i/${id}`);
    if (res.gone || c.goneAddress(res, id)) return c.row(url, null, null, true);
    if (res.status >= 400 || !res.url.includes(id)) return c.row(url, null, null, false);
    const info = scanInfo(res.text, id);
    if (!findDllink(res.text) && !pw.forms(res.text).some(f => c.fieldValue(f, "imgContinue") !== null) && !info.size) {
      return c.row(url, null, null, false);
    }
    return c.row(url, info.name, info.size);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    let res = await pw.get(`https://imx.to/i/${id}`);
    if (res.gone || c.goneAddress(res, id)) throw pw.gone();
    c.checkStatus(res, "IMX.to");
    if (!res.url.includes(id)) throw pw.error("IMX.to did not answer as expected");
    const cont = pw.forms(res.text).find(f => c.fieldValue(f, "imgContinue") !== null);
    if (cont) {
      const action = cont.action ? c.absUrl(cont.action, res.url) : res.url;
      res = await pw.post(action, cont.fields, { headers: { Referer: res.url } });
      c.checkStatus(res, "IMX.to");
    }
    const info = scanInfo(res.text, id);
    const dllink = findDllink(res.text);
    if (!dllink) throw pw.error("IMX.to did not give a download link");
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name: info.name };
  },
});
