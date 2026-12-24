// TezFiles. After JDownloader's hoster/TezFilesCom.java and K2SApi.java (https://jdownloader.org).
const k2s = use("k2s");
host(k2s.create({
  id: "tezfiles",
  name: "TezFiles",
  version: 1,
  domains: ["tezfiles.com", "publish2.me"],
  apiDomain: "tezfiles.com",
}));
