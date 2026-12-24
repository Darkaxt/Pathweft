// CAPTCHA file hosts table. After JDownloader's hoster plugins (https://jdownloader.org).
const { family } = use("family");
const rules1 = use("filehosts1-rules-1");

host(family({
  id: "filehosts1",
  name: "CAPTCHA file hosts",
  version: 1,
  create: site => site,
  rules: [rules1],
  sites: [
    ["file-upload.net", { connections: 1 }],
    ["mods.to", { connections: 8 }],
    ["tenfiles.com", { old: "tenfiles.info", connections: 1 }],
    ["toplik.pl", { connections: 1 }],
    ["upload.city", { connections: 1 }],
    ["uploadcafe.com", { connections: 8 }],
    ["getuploader.com", { connections: 1 }],
    ["vexfile.com", { connections: 8 }],
    ["xup.in xup.to", { connections: 1 }],
    ["zerofs.link", { connections: 8 }],
    ["72dj.com", { http: true, connections: 8 }],
  ],
}));
