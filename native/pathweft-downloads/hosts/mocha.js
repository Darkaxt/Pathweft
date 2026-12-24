// Mocha.my. After JDownloader's hoster/MochaMy.java (https://jdownloader.org).
const c = use("filehosts2-common");
const API = "https://api.mocha.my/api";
const TURNSTILE_KEY = "0x4AAAAAADvCUptk-JVN3aZp";
const PATH_RE = /^\/(?:dl|share)\/([A-Za-z0-9_-]+)(?:\/([a-f0-9-]{36}))?$/;

function parseIds(url) {
  const m = (url?.path ?? "").match(PATH_RE);
  return m ? { shareToken: m[1], fileId: m[2] ?? null } : null;
}

host({
  id: "mocha",
  name: "Mocha.my",
  version: 1,
  domains: ["mocha.my"],

  takes(url) { return parseIds(url) !== null; },

  async list(url) {
    const ids = parseIds(url);
    if (!ids) return c.listRow(url.href, null, null, true);
    const res = await pw.get(`${API}/shares/${ids.shareToken}`, { headers: { Accept: "application/json" } });
    if (res.gone) return c.listRow(url.href, null, null, true);
    if (res.status >= 500) return c.listRow(url.href, null, null, false);
    let data; try { data = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
    const share = data?.share;
    if (!share) return c.listRow(url.href, null, null, false);
    if (share.isActive !== true) return c.listRow(url.href, null, null, true);
    const name = share.originalName ? String(share.originalName) : null;
    const size = typeof share.fileSize === "number" ? share.fileSize : null;
    return c.listRow(url.href, name, size, false);
  },

  async direct(url, password) {
    const ids = parseIds(url);
    if (!ids) throw pw.gone();
    const hdr = { Accept: "application/json" };
    const res = await pw.get(`${API}/shares/${ids.shareToken}`, { headers: hdr });
    c.checkStatus(res);
    if (res.gone) throw pw.gone();
    if (res.status === 429) throw pw.retry(60, "Rate limit reached");
    let data; try { data = JSON.parse(res.text); } catch { throw pw.error("Mocha.my did not answer as expected"); }
    const share = data?.share;
    if (!share) throw pw.error("Mocha.my did not answer as expected");
    if (share.isActive !== true) throw pw.gone();
    const name = share.originalName ? String(share.originalName) : null;

    let accessToken = null;
    if (share.passwordProtected) {
      if (!password) throw pw.password();
      const pwRes = await pw.post(`${API}/shares/${ids.shareToken}/verify-password`, null, {
        json: { password },
        headers: hdr,
      });
      c.checkStatus(pwRes);
      if (pwRes.status === 429) throw pw.retry(60, "Rate limit reached");
      if (pwRes.status !== 200) throw pw.password();
      let pwData; try { pwData = JSON.parse(pwRes.text); } catch { throw pw.error("Mocha.my did not answer as expected"); }
      accessToken = pwData.accessToken ? String(pwData.accessToken) : null;
    }

    const token = await pw.captcha({ kind: "turnstile", siteKey: TURNSTILE_KEY, page: `https://mocha.my/share/${ids.shareToken}` });
    const verRes = await pw.post(`${API}/turnstile/verify`, null, {
      json: { token, shareToken: ids.shareToken },
      headers: hdr,
    });
    c.checkStatus(verRes);
    let verData; try { verData = JSON.parse(verRes.text); } catch { throw pw.error("Mocha.my did not answer as expected"); }
    if (!verData?.success || !verData.ticket) throw pw.error("Wrong CAPTCHA");

    const params = `ticket=${encodeURIComponent(verData.ticket)}` + (accessToken ? `&accessToken=${encodeURIComponent(accessToken)}` : "");
    const dlUrl = ids.fileId
      ? `${API}/shares/${ids.shareToken}/folder/download?fileId=${encodeURIComponent(ids.fileId)}&${params}`
      : `${API}/shares/${ids.shareToken}/download?${params}`;
    return { url: dlUrl, headers: { Referer: `https://mocha.my/share/${ids.shareToken}` }, connections: 1, name };
  },
});
