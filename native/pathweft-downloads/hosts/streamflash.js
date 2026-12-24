// Streamflash. After JDownloader's StreamflashSx.java (svn_trunk r52741).
const c = use("filehosts2-common");

const URL_RE = /^https?:\/\/(?:www\.)?(?:streamflash\.sx|turbostream\.tv)\/(?:watch\.php\?(?:id|v)=|download_page\.php\?video_id=)([a-zA-Z0-9]+)/i;

async function parsePage(url) {
  const fid = url.href.match(URL_RE)?.[1];
  const watchUrl = `https://streamflash.sx/watch.php?v=${fid}`;
  const res = await pw.get(watchUrl);
  if (res.gone) return { gone: true };
  c.checkStatus(res);
  const html = res.text;
  if (/>\s*This video was deleted|>\s*This video is no longer available/i.test(html)) {
    return { gone: true };
  }
  let name = html.match(/<h5 style="color: #e0e0e0; font-weight: 500;"[^>]*>([^<]+)<\/h5>/i)?.[1];
  name = name ? pw.unescape(name).trim() : `Video #${fid}`;
  if (!/\.mp4$/i.test(name)) name += ".mp4";
  return { fid, html, name };
}

host({
  id: "streamflash",
  name: "Streamflash",
  version: 1,
  domains: ["streamflash.sx", "turbostream.tv"],
  takes: url => URL_RE.test(url.href),
  async list(url) {
    const info = await parsePage(url);
    if (info.gone) return c.listRow(url.href, null, null, true);
    return c.listRow(url.href, info.name, null, false);
  },
  async direct(url) {
    const info = await parsePage(url);
    if (info.gone) throw pw.gone();
    const { fid, html, name } = info;
    const official = html.match(new RegExp(`"(download_page\\.php\\?v(?:ideo_id)?=${fid})"`))?.[1];
    if (official) {
      const dRes = await pw.get(`https://streamflash.sx/${official}`);
      if (dRes.status === 403) throw pw.error("Downloads are not allowed for this video");
      c.checkStatus(dRes);
      const forms = pw.forms(dRes.text);
      const form = forms.find(f => c.getField(f, "video_id") !== null || c.getField(f, "v") !== null);
      if (!form) throw pw.error("Streamflash download form not found");
      const action = form.action ? (form.action.startsWith("http") ? form.action : `https://streamflash.sx/${form.action.replace(/^\//, "")}`) : `https://streamflash.sx/${official}`;
      // The service asks the file's address with GET: only an address the form leads to can be downloaded
      const sent = await pw.post(action, form.fields, { follow: false, headersOnly: true, headers: { Referer: dRes.url } });
      if (sent.status === 403) throw pw.error("Downloads are not allowed for this video");
      c.checkStatus(sent);
      const to = sent.headers.location ? pw.url(sent.headers.location, sent.url)?.href : null;
      if (!to) throw pw.error("Streamflash did not give a download link");
      return { url: to, name, headers: { Referer: dRes.url }, connections: 1 };
    }
    throw pw.error("The uploader does not offer this video as a download");
  },
});
