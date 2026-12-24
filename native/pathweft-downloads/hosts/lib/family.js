// Many sites of one shared script as one host (HOST-08).
//
// sites: [["main.com other.com", { old: "gone.com", www: true, http: true, connections: 8, ...rules }], ...]
//   The first domain names the site. A link on an `old` domain is asked on the first one. Every other member goes to `create`.
// rules: [{ "main.com": { ... } }, ...]  what a site does differently, by its first domain (hosts/lib/<family>-rules-*.js).
function family({ id, name, version, create, sites, rules = [] }) {
  const at = new Map(), names = {};
  const extra = {};
  for (const file of rules) {
    for (const d of Object.keys(file)) {
      if (extra[d]) throw new Error(`two files have rules for ${d}`);
      extra[d] = file[d];
    }
  }
  for (const [list, options = {}] of sites) {
    const domains = list.split(" "), old = options.old ? options.old.split(" ") : [];
    const site = { main: domains[0], domains, old, options: Object.assign({}, options, extra[domains[0]]) };
    for (const d of [...domains, ...old]) {
      if (at.has(d)) throw new Error(`duplicate domain ${d} in ${at.get(d).main} and ${site.main}`);
      at.set(d, site); names[d] = site.main;
    }
  }
  for (const d of Object.keys(extra)) if (names[d] !== d) throw new Error(`rules for ${d}, which is not the first domain of a site`);

  function siteOf(url) {
    for (let host = url.host.toLowerCase(); host; host = host.includes(".") ? host.slice(host.indexOf(".") + 1) : "") {
      const site = at.get(host);
      if (site) return { site, domain: host };
    }
    return null;
  }
  function open(url) {
    const { site, domain } = siteOf(url) ?? {};
    if (!site) throw pw.error("This site is not in the list");
    site.host ??= create(Object.assign({}, site.options, { id, name: site.main, version, domains: [...site.domains, ...site.old] }));
    let host = site.old.includes(domain) ? site.main : url.host;
    if (site.options.www && !host.startsWith("www.") && site.domains.includes(host)) host = "www." + host;
    const href = (site.options.http ? "http://" : "https://") + host + url.href.slice(url.href.indexOf("/", url.href.indexOf("//") + 2)); // without a user name or a port
    return { host: site.host, url: href === url.href ? url : pw.url(href) };
  }
  return {
    id, name, version, names,
    domains: Object.keys(names),
    takes(url) { const o = open(url); return o.host.takes(o.url); },
    async list(url, password) { const o = open(url); return o.host.list(o.url, password); },
    async direct(url, password) { const o = open(url); return o.host.direct(o.url, password); },
  };
}
return { family };
