// Image hosts. After JDownloader's image host plugins (https://jdownloader.org).
const { family } = use("family");

host(family({
  id: "imagehosts",
  name: "Image hosts",
  version: 1,
  create: site => site,
  rules: [use("imagehosts-rules-1")],
  sites: [
    ["fastpic.org fastpic.ru", { connections: 1 }],
    ["imagepond.net", { connections: 1 }],
    ["hotpic.cc hotpic.me", { connections: 1 }],
    ["imgbb.com ibb.co", { connections: 1 }],
    ["directupload.eu directupload.net", { connections: 1 }],
  ],
}));
