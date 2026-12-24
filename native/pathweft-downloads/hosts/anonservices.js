// Anon.services. After JDownloader's hoster/AnonServices.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  const m = (url?.path ?? "").match(/^\/(?:download|file)\/([A-Fa-f0-9-]{32,})/i)?.[1];
  if (!m) return null;
  const low = m.toLowerCase();
  return /^[a-f0-9]{32}$/.test(low.replace(/-/g, "")) ? low : null;
}

host({
  id: "anonservices",
  name: "Anon.services",
  version: 1,
  domains: ["anon.services"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://anon.services/api/files/${id}`);
    if (res.gone) return c.row(url, null, null, true);
    if (res.status === 403) return c.row(url, id, null, false);
    if (res.status >= 400) return c.row(url, null, null, false);
    let j;
    try { j = JSON.parse(res.text); } catch { return c.row(url, null, null, false); }
    if (j?.banned || j?.deleted) return c.row(url, null, null, true);
    if (j?.msg || !j?.filename) return c.row(url, null, null, false);
    return c.row(url, c.cleanName(j.filename), typeof j.size === "number" ? j.size : null);
  },
  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(`https://anon.services/api/files/${id}`);
    let name = id;
    let pwProtected = false;
    if (res.status === 403) {
      pwProtected = true;
    } else {
      c.checkStatus(res, "Anon.services");
      const j = c.jsonParse(res.text, "Anon.services");
      if (j?.banned || j?.deleted) throw pw.gone();
      if (j?.msg) throw pw.error(String(j.msg));
      if (!j?.filename) throw pw.error("Anon.services did not answer as expected");
      name = c.cleanName(j.filename) ?? id;
    }
    const pass = url.query?.file_pw ?? password;
    if (pwProtected && !pass) throw pw.password();
    let dllink = `https://anon.services/download/${id}`;
    if (pass) dllink += `?file_pw=${encodeURIComponent(pass)}`;
    return { url: dllink, headers: {}, connections: 1, name };
  },
});
