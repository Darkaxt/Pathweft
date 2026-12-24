// TurboBit. After JDownloader's hoster/TurboBitNet.java and TurbobitCore.java (https://jdownloader.org).
const tb = use("turbobit");
host(tb.create({
  id: "turbobit",
  name: "TurboBit",
  version: 1,
  mainDomain: "turbobit.net",
  needHtmlEnding: true,
  domains: [
    "turbobit.net", "ifolder.com.ua", "turo-bit.net", "depositfiles.com.ua", "dlbit.net",
    "hotshare.biz", "sibit.net", "turbobit.ru", "xrfiles.ru", "turbabit.net",
    "filedeluxe.com", "filemaster.ru", "turboot.ru", "kilofile.com", "twobit.ru",
    "forum.flacmania.ru", "filhost.ru", "fayloobmennik.com", "rapidfile.tk", "turbo.to",
    "cccy.su", "turbo-bit.net", "turbobit.cc", "turbobit.pw", "turb.to", "turbo-bit.pw",
    "turbobit.cloud", "turbobit.online", "turbobit.live", "wayupload.com", "turb.cc",
    "turbobit5.net", "turbobith.net", "turbobi.pw", "turbobbit.com", "turbobyt.com",
    "trubobit.com", "turboget.net", "turbobiyt.net", "turbobif.com", "turbobite.net",
    "tourbobit.com", "turbobitn.com", "turbobeet.net", "turbobita.net", "turboobit.com",
    "turbobitt.net", "turbobyte.net", "trbt.cc", "torbobit.net",
  ],
  takesPath(p) {
    return /^\/([A-Za-z0-9]+(?:\/[^<>"]*?)?\.html|download\/free\/[a-z0-9]+|download\/redirect\/[A-Za-z0-9]+\/[a-z0-9]+)$/i.test(p);
  },
}));
