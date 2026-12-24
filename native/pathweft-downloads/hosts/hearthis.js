// Hearthis.at. After JDownloader's hoster/HearthisAt.java (https://jdownloader.org).
const c = use("filehosts3-common");

function matchUrl(url) {
  const m = (url?.path ?? "").match(/^\/(?!(?:categories|_|data:image)\/)(?!.*(?:^|\/)(?:hc|podcast)\/)([^/]+)\/(?!(?:live|0)\/?$)([A-Za-z0-9.-]+)\/?$/i);
  return m ? { user: m[1], slug: m[2] } : null;
}

function extract(html, info) {
  let title = c.cleanName(html.match(/<title>\s*([^<>]*?)\s*\|[^<>]+<\/title>/i)?.[1]) ?? `${info.user} - ${info.slug}`;
  const btn = html.match(/(<(?:a|button)\s(?:[^>"]|"[^"]*")*?data-player-action="download"(?:[^>"]|"[^"]*")*>)/i)?.[1] ?? null;
  const locked = Boolean(btn && /data-lock=/i.test(btn));
  const sizeStr = btn ? btn.match(/aria-label="[^"]*\(\s*([^)"]+?)\s*\)"/i)?.[1] : null;
  let dllink = btn && !locked ? btn.match(/\shref="(https?:\/\/[^"]+)"/i)?.[1] : null;
  if (!dllink) {
    let stream = html.match(/<meta[^>]+property=["']og:audio["'][^>]+content=["']([^"']+)["']/i)?.[1];
    if (!stream) {
      for (const m of html.matchAll(/data-(?:mp3|src)\s*=\s*"(https?:[^<>"]*?)"/gi)) {
        if (!m[1].includes("/untitled/")) { stream = m[1]; break; }
      }
    }
    if (stream) dllink = pw.unescape(stream);
  }
  return { name: title + ".mp3", size: sizeStr ? pw.size(sizeStr) : null, dllink };
}

host({
  id: "hearthis",
  name: "Hearthis.at",
  version: 1,
  domains: ["hearthis.at"],
  takes: url => matchUrl(url) !== null,
  async list(url) {
    const info = matchUrl(url);
    if (!info) throw pw.gone();
    const res = await pw.get(url.href, { headers: { "Accept-Language": "en-gb, en;q=0.9" } });
    if (res.gone || /\/search\//i.test(res.url)) return c.row(url, null, null, true);
    if (res.status >= 400) return c.row(url, null, null, false);
    const ex = extract(res.text, info);
    if (!ex.dllink && !ex.size) return c.row(url, null, null, false);
    return c.row(url, ex.name, ex.size);
  },
  async direct(url) {
    const info = matchUrl(url);
    if (!info) throw pw.gone();
    const res = await pw.get(url.href, { headers: { "Accept-Language": "en-gb, en;q=0.9" } });
    if (res.gone || /\/search\//i.test(res.url)) throw pw.gone();
    c.checkStatus(res, "Hearthis.at");
    const ex = extract(res.text, info);
    if (!ex.dllink) throw pw.error("Hearthis.at did not give a download link");
    return { url: ex.dllink, headers: { Referer: "https://hearthis.at/" }, connections: 1, name: ex.name };
  },
});
