// 4shared. After JDownloader's hoster/FourSharedCom.java (https://jdownloader.org).
const c = use("filehosts3-common");

function takesUrl(url) {
  const p = url?.path ?? "";
  return /^\/(?:account\/)?(?:download|get|file|document|embed|photo|video|audio|mp3|office|rar|zip|archive|music|mobile)\/[A-Za-z0-9\-_]+(?:\/.*)?$/i.test(p);
}

const GONE_RE = /The file link that you requested is not valid|This file is no longer available because of a claim|This file is no longer available because it is identical to a file banned because of a claim|This file was deleted\.</i;

function checkErrors(html) {
  if (GONE_RE.test(html)) throw pw.gone();
  if (/0759nousr|>You should log in to download this/i.test(html) || /In order to download files bigger that \d+MB you need to login at 4shared/i.test(html)) {
    throw pw.error("Account required to download this file");
  }
  if (/>The download limit has been reached/i.test(html)) throw pw.retry(3600, "The download limit has been reached");
  if (/Servers Upgrade|4shared servers are currently undergoing a short-time maintenance/i.test(html)) {
    throw pw.retry(3600, "4shared is undergoing maintenance");
  }
}

function scanInfo(html) {
  const name = c.cleanName(
    html.match(/data-cp-fileName="([^<>"]+)"/i)?.[1] ??
    html.match(/<h1 class="fileName light-blue lucida f24">([^<>"]*?)<\/h1>/i)?.[1] ??
    html.match(/id="fileNameTextSpan">([\s\S]*?)<\/span>/i)?.[1] ??
    html.match(/<h1 id="fileNameText">([^<>"]*?)<\/h1>/i)?.[1] ??
    html.match(/property="og:title"\s+content="([^<>"]*?)"/i)?.[1] ??
    html.match(/<title>(.*?) - 4shared\.com - online file sharing and storage - download<\/title>/i)?.[1]
  );
  const sizeStr =
    html.match(/<td class="finforight lgraybox"[^>]*>([0-9,]+ [a-zA-Z]+)<\/td>/i)?.[1] ??
    html.match(/<span title="Size:\s*([^"]+)">/i)?.[1] ??
    html.match(/fileInfo light-gray f11 floatLeft">([^<>"]*?) \|/i)?.[1];
  return { name, size: sizeStr ? pw.size(sizeStr.replace(/,/g, "")) : null };
}

function findDllink(html) {
  const d3 =
    html.match(/<div class="xxlarge bold">[\t\n\r ]+<a class="linkShowD3[^>]*href='(https?:\/\/[^<>']+)'/i)?.[1] ??
    html.match(/<a href="(https?:\/\/[^<>"]*?)" class="linkShowD3/i)?.[1] ??
    html.match(/js\s*=\s*"jsDirectDownloadLink"\s*value\s*=\s*"(https?:\/\/[^"]+)"/i)?.[1] ??
    html.match(/<a href="(https?:\/\/[^<>"']+)"\s+class="dbtn nt gaClick" data-element/i)?.[1] ??
    html.match(/value="(https?:\/\/dc\d+\.(?:4shared\.com|4s\.io)\/download\/[^<>"]+)/i)?.[1];
  return d3 ?? null;
}

host({
  id: "fourshared",
  name: "4shared",
  version: 1,
  domains: ["4shared.com", "4shared-china.com", "4s.io"],
  takes: takesUrl,
  async list(url) {
    if (!takesUrl(url)) throw pw.gone();
    pw.setCookie(url.href, "4langcookie", "en");
    const res = await pw.get(url.href, { headers: { "Accept-Language": "en-gb, en;q=0.8" } });
    if (c.isDirect(res)) return c.row(url, c.filenameFromDisposition(res), c.contentLength(res));
    if (res.gone || GONE_RE.test(res.text)) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const info = scanInfo(res.text);
    if (!info.name && !info.size) return c.row(url, null, null, false);
    return c.row(url, info.name, info.size);
  },
  async direct(url, password) {
    if (!takesUrl(url)) throw pw.gone();
    pw.setCookie(url.href, "4langcookie", "en");
    let res = await pw.get(url.href, { headers: { "Accept-Language": "en-gb, en;q=0.8" } });
    if (c.isDirect(res)) return { url: res.url, headers: { Referer: url.href }, connections: 1, name: c.filenameFromDisposition(res) };
    c.checkStatus(res, "4shared");
    checkErrors(res.text);
    if (/enter a password to access/i.test(res.text)) {
      const form = pw.forms(res.text).find(f => f.name === "theForm");
      if (!form) throw pw.error("4shared did not answer as expected");
      if (!password) throw pw.password();
      c.setField(form, "userPass2", password);
      const action = form.action ? c.absUrl(form.action, res.url) : res.url;
      res = await pw.post(action, form.fields, { headers: { Referer: res.url } });
      if (/enter a password to access/i.test(res.text)) throw pw.password();
      checkErrors(res.text);
    }
    const info = scanInfo(res.text);
    let dllink = res.text.match(/id="btnLink"\s+href="(https?:\/\/[^<>"]*?)"/i)?.[1];
    if (dllink && /\/get\/.+\.html$/i.test(dllink)) dllink = null;
    if (!dllink) {
      const cont =
        res.text.match(/<a href="(https?:\/\/(?:www\.)?(?:4shared(?:-china)?\.com|4s\.io)\/get[^;"]+)"\s+class="[^"]*dbtn[^"]*"\s+tabindex="1"/i)?.[1] ??
        res.text.match(/"(https?:\/\/(?:www\.)?(?:4shared(?:-china)?\.com|4s\.io)\/get\/[A-Za-z0-9\-_]+\/[^"]+)"/i)?.[1];
      if (cont) {
        res = await pw.get(cont, { headers: { Referer: res.url } });
        c.checkStatus(res, "4shared");
        checkErrors(res.text);
        dllink = findDllink(res.text);
        if (dllink) {
          if (/linkerror\.jsp/i.test(dllink)) throw pw.gone();
          const ttt =
            res.text.match(/ var c = (\d+);/i)?.[1] ??
            res.text.match(/id="downloadDelayTimeSec"\s+class="sec(?: alignCenter light-blue)?">(\d+)<\/div>/i)?.[1];
          const sec = ttt ? Number(ttt) : 20;
          if (sec > 600) throw pw.retry(sec, `4shared: wait ${sec} s`);
          if (sec > 0) await pw.wait(sec, `4shared: ${sec} s`);
        }
      } else {
        dllink = findDllink(res.text);
      }
    }
    if (!dllink) {
      if (/onclick="return authenticate\(event, \{returnTo:/i.test(res.text)) {
        throw pw.error("Account required to download this file");
      }
      throw pw.error("4shared did not give a download link");
    }
    return { url: dllink, headers: { Referer: res.url }, connections: 1, name: info.name };
  },
});
