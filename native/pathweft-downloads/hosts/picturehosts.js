// Picture sites. After JDownloader's hoster plugins (https://jdownloader.org).
const { family } = use("family");

host(family({
  id: "picturehosts",
  name: "Picture sites",
  version: 2,
  create: site => site,
  rules: [
    use("picturehosts-rules-1"),
    use("picturehosts-rules-2"),
    use("picturehosts-rules-3"),
  ],
  sites: [
    ["500px.com", { connections: 1 }],
    ["giphy.com", { connections: 1 }],
    ["huaban.com", { connections: 1 }],
    ["listal.com", { connections: 1 }],
    ["9gag.com", { connections: 1 }],
    ["1x.com", { connections: 1 }],
    ["fanfox.net mangahome.com", { connections: 1 }],
    ["mangatown.com", { connections: 1 }],
    ["novelcool.com", { connections: 1 }],
    ["photobucket.com", { connections: 1 }],
    ["picstate.com", { connections: 1 }],
    ["pimpandhost.com", { connections: 1 }],
    ["tookapic.com", { connections: 1 }],
    ["xkcd.com", { connections: 1 }],
    ["2bay.org", { connections: 1 }],
    ["byt.su", { connections: 1 }],
    ["fil.su", { connections: 1 }],
  ],
}));
