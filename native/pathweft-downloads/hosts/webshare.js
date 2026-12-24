// webshare.cz host script. After JDownloader's WebShareCz.java (https://jdownloader.org).

const c = use("filehosts1-common");

function fid(url) {
  const full = url.href;
  return full.match(/\/file\/([A-Za-z0-9]+)/i)?.[1] ??
    url.path.match(/^\/([A-Za-z0-9]{10})$/)?.[1] ??
    url.query?.fhash ?? null;
}

function xmlTag(xml, tag) {
  return xml.match(new RegExp(`<${tag}>([^<]*)</${tag}>`, "i"))?.[1] ?? null;
}

function checkXmlErrors(xml) {
  const status = xmlTag(xml, "status");
  const code = xmlTag(xml, "code");
  const msg = xmlTag(xml, "message");
  if (/^FATAL$/i.test(status ?? "") && code) {
    if (/^FILE_INFO_FATAL_1$/i.test(code)) throw pw.gone();
    if (/^FILE_LINK_FATAL_4$/i.test(code)) throw pw.retry(300, msg ?? "File temporarily unavailable");
    throw pw.error(msg ?? "webshare.cz did not give a download link");
  }
}

host({
  id: "webshare",
  name: "Webshare",
  version: 1,
  domains: ["webshare.cz"],

  takes(url) { return !!fid(url); },

  async list(url) {
    const id = fid(url);
    if (!id) return c.row(url.href, null, null, true);
    const res = await pw.post("https://webshare.cz/api/file_info/", [["ident", id], ["wst", ""]], {
      headers: { "X-Requested-With": "XMLHttpRequest" },
    });
    if (res.gone || /FILE_INFO_FATAL_1/i.test(res.text)) return c.row(url.href, null, null, true);
    if (res.status >= 500) return c.row(url.href, null, null, false);
    const name = xmlTag(res.text, "name");
    const size = xmlTag(res.text, "size");
    return c.row(url.href, c.clean(name), size ? (/^\d+$/.test(size) ? Number(size) : pw.size(size)) : null, false);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const hdr = { "X-Requested-With": "XMLHttpRequest" };
    const info = await pw.post("https://webshare.cz/api/file_info/", [["ident", id], ["wst", ""]], { headers: hdr });
    c.checkRes(info, "webshare.cz");
    if (/FILE_INFO_FATAL_2/i.test(info.text) || xmlTag(info.text, "password") === "1") {
      throw pw.error("webshare.cz password-protected files are not supported");
    }
    checkXmlErrors(info.text);
    const name = c.clean(xmlTag(info.text, "name"));
    const r2 = await pw.post("https://webshare.cz/api/file_link/", [["ident", id], ["wst", ""]], { headers: hdr });
    c.checkRes(r2, "webshare.cz");
    const dl = xmlTag(r2.text, "link");
    if (!dl) {
      checkXmlErrors(r2.text);
      throw pw.error(name ? "webshare.cz did not give a download link" : "webshare.cz did not answer as expected");
    }
    return { url: dl, headers: { Referer: "https://webshare.cz/" }, connections: 1, name };
  },
});
