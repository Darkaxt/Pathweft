// Shared helpers for filehosts2 and standalone hosts.
const { row: listRow, fieldValue: getField, setField, siteKey, waitAndCaptcha: _waitAndCaptcha } = use("common");

function checkStatus(res) {
  if (res.status >= 500) throw pw.retry(300, `Server error ${res.status}`);
}

function waitAndCaptcha(waitSec, captchaOpts, why) {
  return _waitAndCaptcha(waitSec, captchaOpts, why, "Download limit reached");
}

return { checkStatus, listRow, setField, getField, siteKey, waitAndCaptcha };
