// Cloud drives, documents, software, ROM and subtitle hosts table.
// After JDownloader's hoster plugins (https://jdownloader.org).

const { family } = use("family");
const rules = Object.assign(
  {},
  use("filehosts5-rules-1"),
  use("filehosts5-rules-2"),
);

host(family({
  id: "filehosts5",
  name: "Software, ROM & document hosts",
  version: 1,
  create: site => site,
  sites: [
    ["apkmirror.com", rules["apkmirror.com"]],
    ["cnet.com", rules["cnet.com"]],
    ["coolrom.com coolrom.com.au", rules["coolrom.com"]],
    ["5mod-file.ru", rules["5mod-file.ru"]],
    ["forum.xda-developers.com", rules["forum.xda-developers.com"]],
    ["4players.de", rules["4players.de"]],
    ["freetp.org", rules["freetp.org"]],
    ["games.reveur.de", rules["games.reveur.de"]],
    ["groovesharing.com groovestreams.com 01files.me", rules["groovesharing.com"]],
    ["hyperfileshare.com", rules["hyperfileshare.com"]],
    ["issuu.com", rules["issuu.com"]],
    ["microsoft.com windowsupdate.com", rules["microsoft.com"]],
    ["modthesims.info modthesims.com modthesims2.info modthesims2.com", rules["modthesims.info"]],
    ["studfiles.net studfile.net studfiles.ru", rules["studfiles.net"]],
    ["subscene.com", rules["subscene.com"]],
    ["subsource.net", rules["subsource.net"]],
    ["turkcealtyazi.org", rules["turkcealtyazi.org"]],
    ["vdisk.weibo.com", rules["vdisk.weibo.com"]],
    ["xueqiupan.com", rules["xueqiupan.com"]],
    ["zophar.net", rules["zophar.net"]],
    ["researchgate.net", rules["researchgate.net"]],
    ["multcloud.com", rules["multcloud.com"]],
    ["titulky.com", rules["titulky.com"]],
  ],
}));
