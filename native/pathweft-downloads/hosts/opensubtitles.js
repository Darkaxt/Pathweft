// opensubtitles.org host script. After JDownloader's OpenSubtitlesOrg.java (https://jdownloader.org).

const c = use("filehosts1-common");

function fid(url) {
  return url.path.match(/^\/[a-z]{2}\/subtitles\/(\d+)(?:\/[\w-]+)?$/)?.[1] ?? null;
}

function pageUrl(url) {
  return url.href.replace(/\/[a-z]{2}\/subtitles/, "/subtitles");
}

function parseName(html, id) {
  const raw = html.match(/\/[a-z]{2}\/download\/sub\/\d+"><span itemprop="name">([^<>"]*?)<\/span>/)?.[1];
  return raw ? `${id}_${c.clean(raw).replace(/"/g, "'")}.zip` : null;
}

host({
  id: "opensubtitles",
  name: "OpenSubtitles",
  version: 1,
  domains: ["opensubtitles.org"],

  takes(url) { return !!fid(url); },

  async list(url) {
    const id = fid(url);
    if (!id) return c.row(url.href, null, null, true);
    pw.setCookie("https://www.opensubtitles.org/", "weblang", "en");
    const res = await pw.get(pageUrl(url));
    const gone = res.gone;
    const name = parseName(res.text, id);
    const size = res.text.match(/(\d+)\s*Bytes/)?.[1];
    return c.listRes(res, url.href, name, size ? Number(size) : null, () => gone);
  },

  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    pw.setCookie("https://www.opensubtitles.org/", "weblang", "en");
    const res = await pw.get(pageUrl(url));
    c.checkRes(res, "opensubtitles.org");
    if (!res.url.includes(id)) throw pw.error("opensubtitles.org did not answer as expected");
    const name = parseName(res.text, id);
    const dl = `https://dl.opensubtitles.org/en/download/sub/${id}`;
    const probe = await pw.get(dl, { headersOnly: true, headers: { Referer: res.url } });
    if (probe.url && /\/captcha\/redirect/i.test(probe.url)) {
      const capPage = await pw.get(probe.url, { headers: { Referer: res.url } });
      const form = pw.forms(capPage.text).find(f => f.name === "recaptcha2");
      const key = c.siteKey(capPage.text, "recaptcha2");
      if (!form || !key) throw pw.error("opensubtitles.org uses a check that Pathweft cannot show");
      const tok = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: url.href });
      c.setField(form, "g-recaptcha-response", tok);
      await c.submitForm(form, capPage.url, { headers: { Referer: capPage.url } });
    } else if (!probe.ok && probe.status >= 500) {
      throw pw.retry(300, `Server error ${probe.status}`);
    } else if (!name && !probe.ok) {
      throw pw.error("opensubtitles.org did not answer as expected");
    }
    return { url: dl, headers: { Referer: res.url }, connections: 1, name: name ?? `${id}.zip` };
  },
});
