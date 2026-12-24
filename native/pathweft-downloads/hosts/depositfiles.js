// DepositFiles. After JDownloader's hoster/DepositFiles.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^(?:\/\w{1,3})?\/files\/(\w+)/i)?.[1] ?? null;
}

function pageUrl(url) {
  const id = fid(url);
  const host = url.host.toLowerCase().replace(/^www\./, "");
  const dom = host === "dfiles.ru" ? "depositfiles.com" : host;
  return `https://${dom}/de/files/${id}`;
}

function isGone(res) {
  return /class="no_download_msg"|html_download_api-not_exists|Zugang zur folgenden Datei ist begrenzt oder Datei wurde entfernt|This file does not exist, the access to the following file is limited|Entweder existiert diese Datei nicht oder sie wurde aufgrund von/i.test(res.text);
}

function checkErrors(res) {
  c.checkRes(res, "depositfiles.com", isGone);
  if (/Leider, sind alle Slots f/i.test(res.text)) throw pw.retry(1200, "No free download slots");
  if (/html_download_api-temporary_unavailable|The site is temporarily unavailable/i.test(res.text)) throw pw.retry(1800, "Under maintenance");
  if (/Entschuldigung aber im Moment koennen Sie nur diesen Downloadmodus/i.test(res.text)) throw pw.retry(1200, "Download not available at the moment");
  if (/but all downloading slots for your country/i.test(res.text)) throw pw.retry(60, "All download slots for your country are busy");
  if (/Von Ihren IP-Addresse werden schon einige|You cannot download more than one file in parallel/i.test(res.text)) throw pw.retry(300, "Already downloading a file");
  if (/Sie haben ein Limit fuer Downloaden ausgeschoepft|You used up your limit|Please try in|You have reached your download time limit|Anschlusslimit|Bitte versuchen Sie in|Sie haben Ihre Download Zeitfrist erreicht\.</i.test(res.text)) {
    const sec = res.text.match(/html_download_api-limit_interval">(\d+)<\/span>|>Try in (\d+) seconds|versuchen Sie in.*?(\d+) Seku/i);
    const min = res.text.match(/>Try in (\d+) minutes|versuchen Sie in.*?(\d+) minu/i);
    if (sec) throw pw.retry(Number(sec[1] || sec[2] || sec[3]), "Download limit reached");
    if (min) throw pw.retry((Number(min[1] || min[2]) + 1) * 60, "Download limit reached");
    throw pw.retry(1800, "Download limit reached");
  }
}

function parseInfo(html) {
  let name = html.match(/Dateiname:\s*<b title\s*=\s*"(.*?)">/is)?.[1];
  const size = html.match(/>\s*Datei Gr.*?sse: <b>\s*([^<]+)\s*<\/b>/i)?.[1];
  if (name && name.includes("?")) name = name.split("?")[0];
  return { name: c.clean(name), size };
}

host({
  id: "depositfiles",
  name: "DepositFiles",
  version: 1,
  domains: ["depositfiles.com", "depositfiles.org", "dfiles.eu", "dfiles.com", "dfiles.ru"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const target = pageUrl(url);
    pw.setCookie(target, "lang_current", "de");
    const res = await pw.get(target);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url, password) {
    if (!fid(url)) throw pw.gone();
    const target = pageUrl(url);
    pw.setCookie(target, "lang_current", "de");
    let res = await pw.get(target);
    checkErrors(res);
    const { name } = parseInfo(res.text);
    let dl = res.text.match(/class="download_url">[\t\n\r ]+<a href="(https?:\/\/[^<>"]*?)"/)?.[1] ??
      res.text.match(/"(https?:\/\/[a-z0-9-]+\.dfiles\.eu\/auth[^<>"]*?)"/)?.[1];
    if (dl) return { url: dl, headers: { Referer: res.url }, connections: 1, name };

    res = await pw.post(res.url, [["gateway_result", "1"], ["asm", "0"]], { headers: { Referer: res.url } });
    if (/"file_password"/.test(res.text)) {
      if (!password) throw pw.password();
      res = await pw.post(res.url, [["file_password", password]], { headers: { Referer: res.url } });
      if (/The file's password is incorrect|"file_password"/.test(res.text)) throw pw.password();
    }
    checkErrors(res);
    const dfid = res.text.match(/var\s*fid\s*=\s*'(.*?)'/)?.[1] ?? res.text.match(/php\?fid=([a-z0-9A-Z]+)/)?.[1];
    if (!dfid) throw pw.error(name ? "depositfiles.com did not give a download link" : "depositfiles.com did not answer as expected");
    const wait = Number(res.text.match(/setTimeout\('show_url\((\d+)/)?.[1] ?? 0);
    if (wait > 120) throw pw.retry(wait, "Download limit reached");
    if (wait > 90) await c.waitSeconds(wait, "depositfiles.com");
    const since = Date.now();
    const tok = await pw.captcha({ kind: "turnstile", siteKey: "0x4AAAAAABpm3gTLyzhq7c8b", page: res.url });
    if (wait > 0 && wait <= 90) await c.waitSeconds(wait, "depositfiles.com", since);
    const origin = pw.url(res.url).origin;
    const a1 = await pw.get(`${origin}/get_file.php?abspeed=0&fid=${encodeURIComponent(dfid)}`, { headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url } });
    if (/But currently no free download slots for/i.test(a1.text)) throw pw.retry(300, "No free slots available");
    const a2 = await pw.get(`${origin}/get_file.php?fid=${encodeURIComponent(dfid)}&g-recaptcha-response=null&cf-turnstile-response=${encodeURIComponent(tok)}`, { headers: { "X-Requested-With": "XMLHttpRequest", Referer: res.url } });
    if (/onclick="check_recaptcha|load_recaptcha|g-recaptcha/.test(a2.text)) throw pw.error("Wrong CAPTCHA");
    dl = a2.text.match(/"((?:https?:)?\/\/fileshare\d+\.[^/]+\/auth.*?)"/)?.[1] ??
      a2.text.match(/<form [^>]*action="((?:https?:)?\/\/.*?)"/)?.[1];
    if (!dl) throw pw.error("depositfiles.com did not give a download link");
    if (dl.startsWith("//")) dl = "https:" + dl;
    return { url: dl, headers: { Referer: res.url }, connections: 1, name };
  },
});
