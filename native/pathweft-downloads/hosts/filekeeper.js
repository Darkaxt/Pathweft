// FileKeeper. After JDownloader's hoster/FilekeeperNet.java (https://jdownloader.org).
const xfs = use("xfs");

host(xfs.create({
  id: "filekeeper",
  name: "FileKeeper",
  version: 1,
  // JDownloader only lists filekeeper.net; filekeeper.io is included as requested by the owner.
  domains: ["filekeeper.net", "filekeeper.io"],

  regexWaittime(html, base) {
    const wait = String(html ?? "").match(/data-countdown="(\d+)"/i)?.[1];
    return wait ?? base(html);
  },

  findFormDownload2(html, url, id, base) {
    const form = base(html);
    if (form) return form;
    const text = String(html ?? "");
    const code = text.match(/data-code="([a-z0-9]+)"/i)?.[1];
    if (text.includes("'op': 'download2'") && code) {
      return {
        action: null,
        method: "POST",
        id: null,
        name: null,
        fields: [
          ["op", "download2"],
          ["id", code],
          ["rand", ""],
          ["referer", ""],
          ["method_free", "Free download"],
          ["down_direct", "1"],
        ],
        html: text,
      };
    }
    return null;
  },

  scanInfo(html, url, id, base) {
    const better = String(html ?? "").match(/link="https?:\/\/[^/]+\/[a-z0-9]{12}\/([^"/]+)"/i)?.[1];
    if (better) {
      return { name: pw.unescape(better).trim(), size: base.size };
    }
    return base;
  },
}));
