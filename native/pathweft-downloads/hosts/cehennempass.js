// Cehennempass. After JDownloader's hoster/CehennempassPw.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/download\/([a-z0-9]{12,})$/i)?.[1] ?? null;
}

function checkLimits(res) {
  if (res.status === 403 && />\s*404 - Sayfa bulunamadı/i.test(res.text)) throw pw.error("cehennempass.pw is geo-blocked");
  c.checkRes(res, "cehennempass.pw");
  const lim = res.text.match(/İndirme yapmıyorsanız (\d+) dakika içinde normale dönecektir/)?.[1];
  if (lim) throw pw.retry(Number(lim) * 60, "Download limit reached");
  const exp = res.text.match(/const expires = new Date\("(\d+[^"]+)"\);/)?.[1];
  if (exp) {
    const ms = Date.parse(exp) - Date.now();
    throw pw.retry(Math.max(10, Math.ceil(ms / 1000)), "Download limit reached");
  }
}

host({
  id: "cehennempass",
  name: "Cehennempass",
  version: 1,
  domains: ["cehennempass.pw"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const res = await pw.get(url.href);
    const name = res.text.match(/<h5[^>]*>([^<]+)<\/h5>/)?.[1];
    const size = res.text.match(/\d+p \((\d+[^)]+)\)/)?.[1];
    return c.listRes(res, url.href, name, size);
  },

  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    let res = await pw.get(url.href);
    checkLimits(res);
    const pwForm = pw.forms(res.text).find(f => c.hasField(f, "password"));
    if (pwForm) {
      const pass = password ?? res.text.match(/ndirme şifresi:\s*<strong>([^<]+)<\/strong>/)?.[1];
      if (!pass) throw pw.password();
      c.setField(pwForm, "password", pass);
      res = await c.submitForm(pwForm, res.url, { headers: { Referer: res.url } });
      if (pw.forms(res.text).some(f => c.hasField(f, "password"))) throw pw.password();
    }
    if (/>\s*Lütfen biraz bekleyin, ardından tekrar deneyin/.test(res.text)) throw pw.retry(300, "Temporarily unavailable");
    const name = c.clean(res.text.match(/<h4[^>]*>([^<]+)<\/h4>/)?.[1] ?? res.text.match(/<h5[^>]*>([^<]+)<\/h5>/)?.[1]);
    let dl = res.text.match(/(\/download-redirect\/[^<>"']+)/)?.[1];
    if (!dl) {
      const q = res.text.match(/data-quality="([^"]+)/)?.[1];
      if (q) {
        const r2 = await pw.post(`${url.origin}/process_quality_selection.php`, [["video_id", id], ["selected_quality", q]], { headers: { Referer: res.url } });
        dl = c.parseJson(r2.text, "cehennempass.pw")?.download_link;
      }
    }
    if (!dl) throw pw.error(name ? "cehennempass.pw did not give a download link" : "cehennempass.pw did not answer as expected");
    return { url: pw.url(String(dl), res.url).href, headers: { Referer: res.url }, connections: 1, name };
  },
});
