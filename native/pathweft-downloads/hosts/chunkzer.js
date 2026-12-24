// Chunkzer. After JDownloader's hoster/ChunkzerCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function matchUrl(url) {
  const m = (url?.path ?? "").match(/^\/([fve])\/([a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12})$/i);
  return m ? { type: m[1].toLowerCase(), id: m[2] } : null;
}

const API = "https://chunkzer.com/api/v1/downloads";
const HEADERS = { Accept: "application/json" };

function throwApiError(err) {
  const code = String(err.code ?? "");
  const msg = String(err.message ?? code);
  const retryAfter = typeof err.retryAfter === "number" ? err.retryAfter : null;
  if (code === "NOT_FOUND" || code === "REMOVED" || code === "UNSUPPORTED") throw pw.gone();
  if (code === "TOO_MANY_DOWNLOADS") throw pw.retry(retryAfter ?? 30, msg);
  if (code === "RATE_LIMITED") throw pw.retry(retryAfter ?? 60, msg);
  if (code === "MAINTENANCE" || code === "UNAVAILABLE") throw pw.retry(retryAfter ?? 300, msg);
  throw pw.error(msg);
}

host({
  id: "chunkzer",
  name: "Chunkzer",
  version: 1,
  domains: ["chunkzer.com"],
  takes: url => matchUrl(url) !== null,
  async list(url) {
    const m = matchUrl(url);
    if (!m || m.type !== "f") return c.row(url, null, null, true);
    const res = await pw.post(`${API}/check`, null, { json: { items: [m.id] }, headers: HEADERS });
    if (res.status !== 200) return c.row(url, null, null, false);
    let j;
    try { j = JSON.parse(res.text); } catch { return c.row(url, null, null, false); }
    if (j?.error) return c.row(url, null, null, ["NOT_FOUND", "REMOVED", "UNSUPPORTED"].includes(j.error.code));
    const item = j?.items?.[0];
    if (!item) return c.row(url, null, null, false);
    if (item.status === "online") {
      return c.row(url, c.cleanName(item.name), typeof item.size === "number" ? item.size : null);
    }
    if (item.status === "blocked") return c.row(url, null, null, false);
    return c.row(url, null, null, true);
  },
  async direct(url, password) {
    const m = matchUrl(url);
    if (!m || m.type !== "f") throw pw.gone();
    const chk = await pw.post(`${API}/check`, null, { json: { items: [m.id] }, headers: HEADERS });
    c.checkStatus(chk, "Chunkzer");
    const cj = c.jsonParse(chk.text, "Chunkzer");
    if (cj?.error) throwApiError(cj.error);
    const item = cj?.items?.[0];
    if (!item) throw pw.error("Chunkzer did not answer as expected");
    if (item.status !== "online" && item.status !== "blocked") throw pw.gone();
    const name = c.cleanName(item.name) ?? m.id;

    let ticket = null;
    for (let i = 0; i < 10; i++) {
      const body = { item: m.id };
      if (password) body.password = password;
      if (ticket) body.ticket = ticket;
      const res = await pw.post(`${API}/link`, null, { json: body, headers: HEADERS });
      c.checkStatus(res, "Chunkzer");
      const j = c.jsonParse(res.text, "Chunkzer");
      if (j?.error) {
        if (j.error.code === "PASSWORD_REQUIRED" || j.error.code === "WRONG_PASSWORD") throw pw.password();
        throwApiError(j.error);
      }
      if (j?.wait) {
        ticket = String(j.wait.ticket ?? "");
        const sec = Math.ceil(Number(j.wait.ms ?? 0) / 1000);
        if (sec > 600) throw pw.retry(sec, `Chunkzer: wait ${sec} s`);
        if (sec > 0) await pw.wait(sec, `Chunkzer: ${sec} s`);
        continue;
      }
      if (j?.url) {
        return { url: String(j.url), headers: {}, connections: Number(j.connections) || 1, name };
      }
      throw pw.error("Chunkzer did not give a download link");
    }
    throw pw.error("Chunkzer did not give a download link");
  },
});
