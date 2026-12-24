// FilesMonster. After JDownloader's hoster/FilesMonsterCom.java (https://jdownloader.org).
const c = use("filehosts1-common");

function isGone(res) {
  return />File was deleted by owner or it was deleted for violation of copyrights<|>File not found<|>The link could not be decoded<|the file can be accessed at the|>can be accessed at the/i.test(res.text) ||
    (res.headers.location && res.headers.location.includes("DL_FileNotFound"));
}

function checkErrors(res) {
  c.checkRes(res, "filesmonster.com", isGone);
  if (/Download not available at the moment/i.test(res.text)) throw pw.retry(7200, "Download not available at the moment");
  const w = res.text.match(/(?:You can wait for the start of downloading|is already in use|You can start new download in|will be available for (?:free )?download in|Next (?:free )?download will be available in)\s+(\d+)/i)?.[1];
  if (w) throw pw.retry(Number(w) * 60, "Download limit reached");
  if (/Minimum interval between free downloads is 45 minutes/i.test(res.text)) throw pw.retry(2700, "Download limit reached");
  if (/You need Premium membership to download files/i.test(res.text)) throw pw.error("filesmonster.com requires a premium account for this file");
}

function parseInfo(html) {
  const name = html.match(/<a class="link premium" href="[^"]+">\s*<span class="filename">\s*([^<>"]+)\s*<\//)?.[1] ??
    html.match(/>\s*File\s*name\s*:\s*<\/td>\s*<td[^>]*>\s*([^<>"]+)\s*<\//)?.[1];
  const size = html.match(/<span class="size">\s*([^<>"]+)\s*<\/span>/)?.[1] ??
    html.match(/>\s*File\s*size\s*:\s*<\/td>\s*<td[^>]+>\s*([^<>"]+)\s*<\//)?.[1];
  return { name: c.clean(name), size };
}

host({
  id: "filesmonster",
  name: "FilesMonster",
  version: 1,
  domains: ["filesmonster.com"],

  takes(url) { return /^\/(?:download\.php$|dl\/.+\/free\/2\/)/i.test(url.path) && (url.path !== "/download.php" || !!url.query.id); },

  async list(url) {
    pw.setCookie("https://filesmonster.com/", "yab_ulanguage", "en");
    const res = await pw.get(url.href, { follow: false });
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    pw.setCookie("https://filesmonster.com/", "yab_ulanguage", "en");
    let res = await pw.get(url.href);
    checkErrors(res);
    const { name } = parseInfo(res.text);
    const postThat = res.text.match(/"((?:https?:\/\/(?:www\.)?filesmonster\.com)?\/dl\/.*?\/free\/.*?)"/)?.[1];
    if (!postThat && !res.url.includes("/free/2/")) {
      throw pw.error(name ? "filesmonster.com did not give a download link" : "filesmonster.com did not answer as expected");
    }
    if (!res.url.includes("/free/2/")) {
      res = await pw.post(pw.url(postThat, res.url).href, [], { headers: { Referer: res.url } });
      checkErrors(res);
      if (/Free download links:/.test(res.text)) throw pw.error("filesmonster.com requires a premium account for this file");
    }
    if (/g-recaptcha/.test(res.text)) {
      const form = pw.forms(res.text).find(f => c.hasField(f, "submitbtn"));
      const key = c.siteKey(res.text, "recaptcha2");
      if (!form || !key) throw pw.error("filesmonster.com did not give a download link");
      c.setField(form, "g-recaptcha-response", await pw.captcha({ kind: "recaptcha2", siteKey: key, page: res.url }));
      res = await c.submitForm(form, res.url, { headers: { Referer: res.url } });
    }
    if (!res.url.includes("/free/2/")) {
      const ticketPath = res.text.match(/reserve_ticket\('(\/dl\/.*?)'\)/)?.[1];
      if (!ticketPath) throw pw.error("filesmonster.com did not give a download link");
      const tr = await pw.get(pw.url(ticketPath, res.url).href, { headers: { Referer: res.url } });
      const dlcode = tr.text.match(/dlcode":"(.*?)"/)?.[1];
      const base = postThat.match(/(https?:\/\/filesmonster\.com\/dl\/.*?\/free\/)/)?.[1] ?? (pw.url(postThat, res.url).href.match(/(https?:\/\/[^/]+\/dl\/.*?\/free\/)/)?.[1]);
      if (!dlcode || !base) throw pw.error("filesmonster.com did not give a download link");
      res = await pw.get(`${base}2/${dlcode}/`, { headers: { Referer: res.url } });
    }
    const overview = res.text.match(/get_link\('(\/dl\/.*?)'\)/)?.[1];
    if (!overview) throw pw.error("filesmonster.com did not give a download link");
    const wait = Number(res.text.match(/id='sec'>(\d+)<\/span>/)?.[1] ?? 45);
    if (wait > 0) await c.waitSeconds(wait, "filesmonster.com");
    const jr = await pw.get(pw.url(overview, res.url).href, { headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url } });
    const data = c.parseJson(jr.text, "filesmonster.com");
    if (!data?.url) { checkErrors(jr); throw pw.error("filesmonster.com did not give a download link"); }
    return { url: String(data.url), headers: { Referer: res.url }, connections: 1, name };
  },
});
