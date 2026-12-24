// FileFactory. After JDownloader's hoster/FileFactory.java (https://jdownloader.org).
const c = use("filehosts3-common");

function fid(url) {
  const p = url?.path ?? "";
  return (
    p.match(/^\/(?:file|image|preview|stream)\/([a-z0-9]+)(?:\/([^/]+))?$/i)?.[1] ??
    p.match(/^\/trafficshare\/[a-f0-9]{32}\/([a-z0-9]+)\/?$/i)?.[1] ??
    null
  );
}

function getJsonStr(html, key) {
  const m = html.match(new RegExp(`"${key}(?:\\\\)?"\\s*:\\s*(?:\\\\)?"(.*?)(?:\\\\)?"`));
  if (!m) return null;
  try { return JSON.parse(`"${m[1]}"`); } catch { return m[1]; }
}

function getJsonNum(html, key) {
  const m = html.match(new RegExp(`"${key}(?:\\\\)?"\\s*:\\s*(\\d+)`));
  return m ? Number(m[1]) : null;
}

function getJsonBool(html, key) {
  const m = html.match(new RegExp(`"${key}(?:\\\\)?"\\s*:\\s*(true|false)`));
  return m ? m[1] === "true" : null;
}

function setCookies(href) {
  pw.setCookie(href, "ff_relaunch_message_seen", "true");
  pw.setCookie(href, "filefactory_stream", "seen");
  pw.setCookie(href, "cookieConsent", "accepted");
  pw.setCookie(href, "locale", "en_US.utf8");
}

function checkPageErrors(res) {
  const html = res.text ?? "";
  if (res.gone || /data-testid="dead-link/i.test(html) || /\\?"file\\?"\s*:\s*null/.test(html)) throw pw.gone();
  const u = pw.url(res.url);
  const code = u?.query?.code ?? html.match(/"errorCode(?:\\)?":(?:\\)?"([^"\\]+)(?:\\)?"/)?.[1] ?? null;
  if (getJsonBool(html, "requiresPremium") === true) throw pw.error("This file requires a Premium account");
  if (code) {
    if (["251", "252", "300", "325", "FILE_NOT_FOUND"].includes(code)) throw pw.gone();
    if (code === "258") throw pw.error("This file is restricted to Premium accounts");
    if (code === "257") throw pw.retry(300, "Server load too high");
    if (code === "266") throw pw.retry(300, "Free users must wait between downloads");
    throw pw.error(`FileFactory error ${code}`);
  }
  if (u?.query?.type === "rate_limit") {
    const mins = /^\d+$/.test(u.query.minutesLeft ?? "") ? Number(u.query.minutesLeft) : 30;
    throw pw.retry(mins * 60, "Rate limit reached");
  }
}

host({
  id: "filefactory",
  name: "FileFactory",
  version: 1,
  domains: ["filefactory.com"],
  takes: url => fid(url) !== null,
  async list(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = `https://www.filefactory.com/file/${id}`;
    setCookies(target);
    const res = await pw.get(target);
    if (c.isDirect(res)) return c.row(url, c.filenameFromDisposition(res) ?? id, c.contentLength(res));
    try { checkPageErrors(res); } catch (e) {
      if (e.refusal?.kind === "gone") return c.row(url, null, null, true);
      return c.row(url, null, null, false);
    }
    if (res.status >= 400) return c.row(url, null, null, false);
    const name = c.cleanName(getJsonStr(res.text, "disp_filename"));
    const size = getJsonNum(res.text, "size");
    if (!name && size === null) return c.row(url, null, null, false);
    return c.row(url, name ?? id, size);
  },
  async direct(url) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const target = `https://www.filefactory.com/file/${id}`;
    setCookies(target);
    const res = await pw.get(target);
    if (c.isDirect(res)) return { url: res.url, headers: { Referer: target }, connections: 1, name: c.filenameFromDisposition(res) ?? id };
    checkPageErrors(res);
    c.checkStatus(res, "FileFactory");
    if (getJsonBool(res.text, "requiresPassword") === true) throw pw.error("Password protected links are not supported");
    const name = c.cleanName(getJsonStr(res.text, "disp_filename")) ?? id;
    const reqToken = getJsonStr(res.text, "requestToken");
    const body = { hash: id, type: "free" };
    if (reqToken) body.token = reqToken;

    let post = await pw.post("https://www.filefactory.com/api/download/initiate", null, { json: body, headers: { Referer: res.url } });
    let j = c.jsonParse(post.text, "FileFactory");
    if (j?.error && !j?.waitTicket) {
      if (j.code === "ERR_DL_001") throw pw.gone();
      throw pw.retry(300, String(j.error));
    }
    if (j?.waitTicket) {
      const waitSec = Math.max(0, Number(j.waitSeconds ?? 0));
      if (waitSec > 600) throw pw.retry(waitSec, `FileFactory: wait ${waitSec} s`);
      if (waitSec > 0) await pw.wait(waitSec, `FileFactory: ${waitSec} s`);
      body.waitTicket = j.waitTicket;
      post = await pw.post("https://www.filefactory.com/api/download/initiate", null, { json: body, headers: { Referer: res.url } });
      j = c.jsonParse(post.text, "FileFactory");
      if (j?.error) {
        if (j.code === "ERR_DL_001") throw pw.gone();
        throw pw.retry(300, String(j.error));
      }
    }
    const dllink = j?.url ?? j?.downloadUrl;
    if (!dllink) throw pw.error("FileFactory did not give a download link");
    return { url: String(dllink), headers: { Referer: res.url }, connections: 1, name: c.cleanName(j?.filename) ?? name };
  },
});
