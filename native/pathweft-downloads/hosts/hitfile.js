// HitFile. After JDownloader's hoster/HitFileNet.java and TurbobitCore.java (https://jdownloader.org).
const tb = use("turbobit");
host(tb.create({
  id: "hitfile",
  name: "HitFile",
  version: 1,
  mainDomain: "hitfile.net",
  needHtmlEnding: false,
  domains: ["hitfile.net"],
  takesPath(p) {
    return /^\/(download\/free\/[a-z0-9]+|download\/redirect\/[A-Za-z0-9]+\/[a-z0-9]+|(?!abuse|faq|files|impressum|linkchecker|premium|reseller|rules|rulesdownload|favicon|locale|login|reg|upload)[A-Za-z0-9]+)$/i.test(p);
  },
}));
