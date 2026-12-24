// FileBoom. After JDownloader's hoster/FileBoomMe.java and K2SApi.java (https://jdownloader.org).
const k2s = use("k2s");
host(k2s.create({
  id: "fileboom",
  name: "FileBoom",
  version: 1,
  domains: ["fboom.me", "fileboom.me"],
  apiDomain: "fboom.me",
}));
