// The video sites of XFileSharing. After JDownloader's XFileSharingProBasic.java (https://jdownloader.org).

const QUALITY = { l: 20, n: 40, h: 60, o: 80, x: 100 };

function isStream(u) {
  return /\.(?:m3u8|mpd)(?:[?#]|$)|\/engine\/hls/i.test(String(u ?? ""));
}

function unpack(src) {
  const out = [];
  for (const m of String(src ?? "").matchAll(/p\}\(([\s\S]*?)\.split\('\|'\)/g)) {
    const p = m[1].match(/^\s*'([\s\S]*?[^\\])'\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*'([\s\S]*?)'/);
    if (!p) continue;
    let code = p[1].replace(/\\/g, "");
    const a = Number(p[2]);
    let c = Number(p[3]);
    const k = p[4].split("|");
    if (!(a >= 2 && a <= 36)) continue;
    while (c--) {
      if (c < k.length && k[c]) {
        code = code.replace(new RegExp(`\\b${c.toString(a)}\\b`, "g"), () => k[c]);
      }
    }
    out.push(code);
  }
  return out;
}

function parseSources(src) {
  const text = String(src ?? "");
  let raw = text.match(/"?sources"?\s*:\s*(\[[^\]]+\])/)?.[1] ?? null;
  if (!raw) {
    for (const m of text.matchAll(/:\s*(\[[^\]]+\])/g)) {
      if (/[a-z0-9]{60}\/v\.mp4/i.test(m[1])) { raw = m[1]; break; }
    }
  }
  if (!raw) return { url: null, streamOnly: false };

  let items = null;
  try {
    const json = raw
      .replace(/'([^'\\]*(?:\\.[^'\\]*)*)'/g, (_, s) => JSON.stringify(s.replace(/\\'/g, "'")))
      .replace(/([{,]\s*)([a-zA-Z_$][\w$]*)(\s*:)/g, '$1"$2"$3')
      .replace(/,\s*([}\]])/g, "$1");
    items = JSON.parse(json);
  } catch {
    items = null;
  }

  let bestUrl = null, bestQ = -1, sawStream = false;
  if (Array.isArray(items)) {
    for (const it of items) {
      if (typeof it === "string" && /^https?:\/\//i.test(it)) {
        if (isStream(it)) { sawStream = true; continue; }
        if (bestQ < 0) { bestUrl = it; bestQ = 0; }
        continue;
      }
      if (!it || typeof it !== "object") continue;
      const u = it.file ?? it.src ?? null;
      if (typeof u !== "string" || !u) continue;
      if (isStream(u)) { sawStream = true; continue; }
      const rawQ = it.label ?? it.res ?? null;
      const q = typeof rawQ === "number" ? rawQ : Number(String(rawQ ?? "").match(/(\d+)p?$/i)?.[1] ?? 0);
      if (q > bestQ) { bestQ = q; bestUrl = u; }
    }
  } else {
    for (const m of raw.matchAll(/(?:file|src)["']?\s*:\s*["'](https?:\/\/[^"']+)["']/gi)) {
      if (isStream(m[1])) { sawStream = true; continue; }
      if (!bestUrl) bestUrl = m[1];
    }
  }
  return { url: bestUrl ? pw.unescape(bestUrl) : null, streamOnly: !bestUrl && sawStream };
}

function regexStreamUrl(src) {
  const text = String(src ?? "");
  const m1 = text.match(/(https?:\/\/[^/]+[^"]+[a-z0-9]{60}\/v\.mp4)/i)?.[1];
  if (m1) return m1;
  const m2 = text.match(/"(https?:\/\/[^/]+\/[a-z0-9]{60}\/[^"]+)"/i)?.[1];
  if (m2) return m2;
  const m3 = text.match(/file\s*:\s*["'](https?[^"']+\.(?:mp4|flv|m3u8|mpd)[^"']*)["']/i)?.[1];
  if (m3 && !/\/images\//i.test(m3)) return m3;
  return null;
}

function extractPlayer(src, customFn, currentUrl) {
  let sawStream = false;
  if (customFn) {
    const u = customFn(src, currentUrl);
    if (u) {
      if (!isStream(u)) return { url: pw.unescape(u), streamOnly: false };
      sawStream = true;
    }
  }
  const s1 = parseSources(src);
  if (s1.url) return s1;
  if (s1.streamOnly) sawStream = true;

  const r1 = regexStreamUrl(src);
  if (r1) {
    if (!isStream(r1)) return { url: pw.unescape(r1), streamOnly: false };
    sawStream = true;
  }

  for (const decoded of unpack(src)) {
    const sd = parseSources(decoded);
    if (sd.url) return sd;
    if (sd.streamOnly) sawStream = true;

    const rd = regexStreamUrl(decoded) ?? decoded.match(/["'](https?:\/\/[^<>"']*?\.(?:avi|flv|mkv|mp4|m3u8|mpd)(?:\?[^<>"']*)?)["']/i)?.[1];
    if (rd) {
      if (!isStream(rd)) return { url: pw.unescape(rd), streamOnly: false };
      sawStream = true;
    }
  }
  return { url: null, streamOnly: sawStream };
}

async function officialDownload(res, url, id, site) {
  const html = String(res.text ?? "");
  const headers = Object.assign({ Referer: res.url }, site.headers);

  // Old style: download_video('id','q','hash')
  const oldMatches = [...html.matchAll(/download_video\(\s*'([a-z0-9]+)'\s*,\s*'([^<>"']*)'\s*,\s*'([^<>"']*)'/gi)];
  if (oldMatches.length) {
    let best = null;
    for (const m of oldMatches) {
      const q = m[2].toLowerCase();
      if (!(q in QUALITY) || !m[3]) continue;
      if (!best || QUALITY[q] > QUALITY[best.q]) best = { q, hash: m[3] };
    }
    if (best) {
      const extra = site.opts.officialWait ?? 5;
      if (extra > 0) await pw.wait(extra, `${site.opts.name}: ${extra} s`);
      let r = await pw.get(`${url.origin}/dl?op=download_orig&id=${id}&mode=${best.q}&hash=${best.hash}`, { headers });
      const f = pw.forms(r.text).find(x => x.fields.some(p => p[0] === "op" && (p[1] === "download1" || p[1] === "download_orig")));
      if (f) {
        await site.captcha(r.text, f, r.url);
        r = await site.submit(f, r.url, site.headers);
      }
      const dl = site.getDllink(r.text, r.url) ?? extractPlayer(r.text).url;
      if (dl && !isStream(dl)) return { url: dl, headers: Object.assign({ Referer: r.url }, site.headers) };
    }
    return null;
  }

  // New style: /d/<id>_<q> (or custom prefix like /f/)
  const pfx = site.opts.officialPrefix ?? "d";
  let cur = res;
  const overview = html.match(new RegExp(`(\\/${pfx}\\/${id})(?!_)`, "i"))?.[1];
  if (overview && !cur.url.includes(overview)) {
    cur = await pw.get(pw.url(overview, cur.url).href, { headers });
  }
  const re = new RegExp(`(\\/${pfx}\\/[a-z0-9]{12}_([a-z]))\\b`, "gi");
  let best = null;
  for (const m of String(cur.text ?? "").matchAll(re)) {
    const q = m[2].toLowerCase();
    if (!(q in QUALITY)) continue;
    if (!best || QUALITY[q] > QUALITY[best.q]) best = { q, path: m[1] };
  }
  if (!best) return null;

  let r = await pw.get(pw.url(best.path, cur.url).href, { headers: Object.assign({ Referer: cur.url }, site.headers) });
  const f = pw.forms(r.text).find(x => x.fields.some(p => p[0] === "op" && p[1] === "download_orig"));
  if (f) {
    await site.captcha(r.text, f, r.url);
    const extra = site.opts.officialWait ?? 5;
    if (extra > 0) await pw.wait(extra, `${site.opts.name}: ${extra} s`);
    r = await site.submit(f, r.url, site.headers);
  }
  const dl = site.getDllink(r.text, r.url) ?? extractPlayer(r.text).url;
  if (dl && !isStream(dl)) return { url: dl, headers: Object.assign({ Referer: r.url }, site.headers) };
  return null;
}

async function link(res, url, id, site) {
  const off = site.opts.officialVideo
    ? await site.opts.officialVideo(res, url, id, site)
    : await officialDownload(res, url, id, site);
  if (off) return off;

  let sawStream = false;
  const p1 = extractPlayer(res.text, site.opts.videoLink, res.url);
  if (p1.url) return { url: p1.url, headers: Object.assign({ Referer: res.url }, site.headers) };
  if (p1.streamOnly) sawStream = true;

  const onEmbed = /\/(?:embed-|e\/)/i.test(res.url);
  const hasEmbed = site.opts.embed || new RegExp(`\\/(?:embed-${id}|e\\/${id})`, "i").test(res.text ?? "");
  if (!onEmbed && hasEmbed) {
    const hdrs = site.opts.noEmbedReferer ? site.headers : Object.assign({ Referer: res.url }, site.headers);
    const er = await pw.get(`${url.origin}/embed-${id}.html`, { headers: hdrs });
    const dl = site.getDllink(er.text, er.url);
    if (dl && !isStream(dl)) return { url: dl, headers: Object.assign({ Referer: er.url }, site.headers) };
    const p2 = extractPlayer(er.text, site.opts.videoLink, er.url);
    if (p2.url) return { url: p2.url, headers: Object.assign({ Referer: er.url }, site.headers) };
    if (p2.streamOnly) sawStream = true;
  }

  if (sawStream) throw pw.error(`${site.opts.name} only streams this video`);
  return null;
}

return { link, unpack, extractPlayer, isStream };
