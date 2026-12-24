// More file hosts. After JDownloader's hoster plugins (https://jdownloader.org).
const { family } = use("family");
const rules1 = use("filehosts2-rules-1");

host(family({
  id: "filehosts2",
  name: "More file hosts",
  version: 1,
  create: site => site,
  rules: [rules1],
  sites: [
    ["hshop.erista.me", { connections: 1 }],
    ["fstore.biz", { old: "uploadfree.info 2speed.net", connections: 1 }],
    ["hostuje.net", { connections: 1 }],
    ["gigabaza.ru", { connections: 1 }],
    ["filehorse.com", { connections: 1 }],
  ],
}));
