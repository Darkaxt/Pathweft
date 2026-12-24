// 4share.vn. After JDownloader's hoster/FourShareVn.java (https://jdownloader.org).
const c = use("filehosts1-common");

function fid(url) {
  return (url?.path ?? "").match(/^\/f\/([a-z0-9]{16,})/i)?.[1] ?? null;
}

function isGone(res) {
  return />\s*FID Không hợp lệ!|file not found|file (?:này)? đã bị xóa|File không tồn tại|Error: FileLink da bi xoa|>Xin lỗi Bạn, file này không còn tồn tại|File suspended:|>\s*File đã xóa/i.test(res.text);
}

function parseInfo(html) {
  const name = html.match(/<title>\s*(?:Download|Tải)\s*([^<>"]+)\s*(?:\||-)\s*4share\.vn\s*<\/title>/)?.[1] ??
    html.match(/<h1[^>]*>\s*<strong>\s*([^<>"]+)\s*<\/strong>/)?.[1] ??
    html.match(/>\s*Tên File\s*:\s*<strong>([^<>"]*?)<\/strong>/)?.[1] ??
    html.match(/<h4 class="qqqq1111"[^>]*title="([^"]+)"/)?.[1];
  const size = html.match(/>\s*Dung lượng\s*:\s*<b>(.*?)\s*<\/b>/)?.[1] ??
    html.match(/>\s*Kích thước\s*:\s*<strong>\s*(\d+(?:\.\d+)?\s*(?:B(?:yte)?|KB|MB|GB))\s*<\/strong>/)?.[1] ??
    html.match(/<\/h1>\s*<strong>\s*([^<>"]+)\s*<\/strong>/)?.[1] ??
    html.match(/\/strong>\s*<\/h1>\s*(\d+[^<]+)<br\/>/)?.[1] ??
    html.match(/<\/h4>\s*<div>\s*(\d+[^<]+)<\/div>/)?.[1];
  return { name: c.clean(name), size };
}

host({
  id: "4sharevn",
  name: "4share.vn",
  version: 1,
  domains: ["4share.vn"],

  takes(url) { return fid(url) !== null; },

  async list(url) {
    if (!fid(url)) throw pw.gone();
    const target = url.href.replace(/up\.4share\.vn\//i, "4share.vn/");
    const res = await pw.get(target);
    const { name, size } = parseInfo(res.text);
    return c.listRes(res, url.href, name, size, isGone);
  },

  async direct(url) {
    if (!fid(url)) throw pw.gone();
    const target = url.href.replace(/up\.4share\.vn\//i, "4share.vn/");
    const res = await pw.get(target);
    c.checkRes(res, "4share.vn", isGone);
    if (/File này tạm dừng Download do yêu cầu của Người upload|Thông báo với Administrator!/i.test(res.text)) throw pw.retry(1800, "Server error");
    if (/chứa file này đang bảo dưỡng/i.test(res.text)) throw pw.retry(600, "Server is under maintenance");
    if (/>\s*Đăng nhập để tải file này/.test(res.text)) throw pw.error("4share.vn requires an account for this file");
    const { name } = parseInfo(res.text);
    const form = pw.forms(res.text).find(f => c.hasField(f, "free_download"));
    if (!form) throw pw.error(name ? "4share.vn requires an account for this file" : "4share.vn did not answer as expected");
    const key = c.siteKey(res.text, "recaptcha2");
    if (!key) throw pw.error("4share.vn did not give a download link");
    c.setField(form, "g-recaptcha-response", await c.captchaAndWait(res.text.match(/var counter=(\d+);/)?.[1] ?? 60, { kind: "recaptcha2", siteKey: key, page: res.url }, "4share.vn"));
    const r2 = await c.submitForm(form, res.url, { follow: false, headers: { Referer: res.url } });
    const loc = r2.headers.location ? pw.url(r2.headers.location, r2.url)?.href : null;
    if (!loc) throw pw.error("4share.vn did not give a download link");
    return { url: loc, headers: { Referer: res.url }, connections: 1, name };
  },
});
