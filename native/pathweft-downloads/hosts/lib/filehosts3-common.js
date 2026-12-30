// Shared helpers for filehosts3, imagehosts and standalone hosts.
const { row, fieldValue, setField, isDirect, filenameFromDisposition, parseJson: jsonParse, solveWidgetCaptcha } = use("common");

function absUrl(href, base) {
  if (!href) return null;
  return pw.url(pw.unescape(String(href)).trim(), base)?.href ?? null;
}

function contentLength(res) {
  const len = res?.headers?.["content-length"];
  return len && /^\d+$/.test(len) ? Number(len) : null;
}

function checkStatus(res, name) {
  if (res.gone) throw pw.gone();
  if (res.status === 429) throw pw.retry(300, "Too many requests (429)");
  if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
  if (res.status >= 400) throw pw.error(`${name} did not answer as expected`);
}

function listFail(url, res, isGone) {
  if (isGone || res.gone) return row(url, null, null, true);
  return row(url, null, null, false);
}

function directFail(res, name, isGone) {
  if (isGone || res.gone) throw pw.gone();
  if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
  throw pw.error(`${name} did not answer as expected`);
}

async function handleCaptcha(html, form, pageUrl, name) {
  if (!form) throw pw.error(`${name} did not give a download link`);
  return solveWidgetCaptcha(html, form, pageUrl, { prefix: name, scopeSiteKey: true, fullTurnstile: true, fullHcaptcha: true, fullRecaptcha: true });
}

function cleanName(raw) {
  if (!raw) return null;
  const s = pw.unescape(String(raw)).replace(/[\r\n\t]+/g, " ").trim();
  return s || null;
}

// The site's own address for a missing file; any other page it leads to says nothing about the file (HOST-11).
function goneAddress(res, id) {
  return !res.url.includes(id) && /\/(?:404|410|error|not[-_]?found|deleted|removed)\b/i.test(res.url);
}

return {
  goneAddress,
  row,
  fieldValue,
  setField,
  absUrl,
  isDirect,
  filenameFromDisposition,
  contentLength,
  checkStatus,
  listFail,
  directFail,
  handleCaptcha,
  cleanName,
  jsonParse,
};
