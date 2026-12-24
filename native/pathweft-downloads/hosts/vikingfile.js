// VikingFile. After JDownloader's hoster/VikingfileCom.java (https://jdownloader.org).

const DEAD = new Set(["vik1ngfile.site"]);

function fid(url) {
  return (url?.path ?? "").match(/^\/f\/([A-Za-z0-9]{10})(?![A-Za-z0-9])/i)?.[1] ?? null;
}

function pageUrl(url) {
  const host = url.host.toLowerCase().replace(/^www\./, "");
  return DEAD.has(host) ? `https://vikingfile.com${url.path}` : url.href;
}

host({
  id: "vikingfile",
  name: "VikingFile",
  version: 1,
  domains: ["vikingfile.com", "vik1ngf1le.online", "vikingf1le.us.to", "vik1ngfile.site"],

  takes(url) {
    return fid(url) !== null;
  },

  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.post("https://vikingfile.com/api/check-file", [["hash[]", id]]);
    let data = null;
    try { data = JSON.parse(res.text)?.[0]; } catch { /* a page instead of the answer */ }
    if (data?.exist !== true) {
      return { package: null, files: [{ page: url.href, name: null, size: null, folder: [], gone: res.gone || data?.exist === false }], folders: [], links: [] };
    }
    return {
      package: null,
      files: [{ page: url.href, name: data.name ? String(data.name) : null, size: typeof data.size === "number" ? data.size : null, folder: [], gone: false }],
      folders: [],
      links: [],
    };
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(pageUrl(url));
    if (res.gone) throw pw.gone();
    if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
    const name = res.text.match(/id="filename"[^>]*>([^<]+)</i)?.[1];
    const siteKey = res.text.match(/sitekey\s*:\s*'([^']+)'/i)?.[1];
    if (!siteKey) throw pw.error(name ? "VikingFile did not give a download link" : "VikingFile did not answer as expected");

    const token = await pw.captcha({ kind: "turnstile", siteKey, page: res.url });
    const postRes = await pw.post(res.url, [["cf-turnstile-response", token]], { headers: { Referer: res.url } });
    let data;
    try { data = JSON.parse(postRes.text); } catch { throw pw.error("VikingFile did not give a download link"); }
    const dllink = typeof data?.link === "string" && data.link ? data.link : null;
    if (!dllink) throw pw.error("VikingFile did not give a download link");
    return {
      url: dllink,
      headers: { Referer: res.url },
      connections: 8,
      name: name ? pw.unescape(name).trim() : null,
    };
  },
});
