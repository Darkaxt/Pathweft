// Keep2Share. After JDownloader's hoster/Keep2ShareCc.java and K2SApi.java (https://jdownloader.org).
const k2s = use("k2s");
host(k2s.create({
  id: "keep2share",
  name: "Keep2Share",
  version: 1,
  domains: ["k2s.cc", "keep2share.cc", "keep2s.cc", "k2share.cc", "keep2.cc"],
  apiDomain: "k2s.cc",
}));
