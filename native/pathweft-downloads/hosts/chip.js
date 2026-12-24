// chip.de / chip.eu host script. After JDownloader's ChipDe.java (https://jdownloader.org).

const c = use("filehosts1-common");
const base64 = use("base64");

function isDeFile(url) {
  return /^\/(?:downloads\/[A-Za-z0-9_-]+_\d+|download\/[a-z0-9-]+\/[A-Za-z0-9_-]+_[a-f0-9-]+)\.html$/i.test(url.path);
}

function isEuFile(url) {
  return /^\/.{2}\/[A-Za-z0-9_-]+_\d+\.html$/i.test(url.path) && /^download\.chip\.(?:eu|asia)$/i.test(url.host);
}

function decodeBase64Urls(html) {
  const out = [];
  for (const m of html.matchAll(/data-cpx-submit="([^"]+)"/g)) {
    try {
      const raw = pw.unescape(m[1]);
      const dec = base64.decode(raw);
      if (dec) out.push(dec);
    } catch {}
  }
  return out;
}

host({
  id: "chip",
  name: "CHIP",
  version: 1,
  domains: ["chip.de", "chip.eu", "chip.asia"],

  takes(url) { return isDeFile(url) || isEuFile(url); },

  async list(url) {
    const res = await pw.get(url.href);
    const name = res.text.match(/<title>([^<]+?)(?:\s*-\s*(?:Download\s*-\s*)?CHIP)?<\/title>/i)?.[1];
    const size = res.text.match(/Dateigröße[^<]*<[^>]+>\s*([\d.,]+\s*(?:KB|MB|GB))/i)?.[1] ??
      res.text.match(/(\d+(?:\.\d+)?\s*(?:KB|MB|GB))/i)?.[1];
    return c.listRes(res, url.href, name, size);
  },

  async direct(url) {
    const res = await pw.get(url.href);
    c.checkRes(res, "chip.de");
    const name = c.clean(res.text.match(/<title>([^<]+?)(?:\s*-\s*(?:Download\s*-\s*)?CHIP)?<\/title>/i)?.[1]);
    if (isEuFile(url)) {
      const step = res.text.match(/"(\/.{2}\/download_getfile_[^<>"]*?)"/)?.[1] ??
        res.text.match(/href="([^<>"]*?)" rel="nofollow" class="dwnld"/)?.[1];
      if (!step) throw pw.error(name ? "chip.eu did not give a download link" : "chip.eu did not answer as expected");
      if (step.startsWith("http") && !step.includes("chip.eu/")) throw pw.error("External downloads are not supported");
      const r2 = await pw.get(pw.url(step, res.url).href, { headers: { Referer: res.url } });
      const dl = r2.text.match(/If not, please click <a href="(http[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error("chip.eu did not give a download link");
      return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
    }
    const decoded = decodeBase64Urls(res.text);
    for (const d of decoded) {
      const src = d.match(/[&?]a017=([^&"\\\s]+)/)?.[1];
      if (src && src.toLowerCase() !== "chip") throw pw.error("External downloads are not supported");
    }
    let getfile = null;
    for (const d of [...decoded, res.text]) {
      const m = d.match(/url=(https%3A%2F%2F(?:www\.)?chip\.de%2Fdownloads%2Fgetfile%2F[^"&\\]*deliver%3Dweb[^"&\\]*)/i);
      if (m) { try { getfile = decodeURIComponent(m[1]); } catch { getfile = m[1]; } break; }
    }
    if (!getfile) throw pw.error(name ? "chip.de did not give a download link" : "chip.de did not answer as expected");
    const r2 = await pw.get(getfile, { headers: { Referer: res.url } });
    const htmlDecoded = pw.unescape(r2.text);
    let dl = htmlDecoded.match(/"downloadUrl"\s*:\s*"(https?:[^"]*securedl[^"]*)"/)?.[1];
    if (dl) dl = dl.replace(/\\\//g, "/");
    if (!dl) throw pw.error("chip.de did not give a download link");
    return { url: dl, headers: { Referer: r2.url }, connections: 1, name };
  },
});
