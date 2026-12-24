// Subclass-specific KVS link extractors for videosites.js.
return {
  xfreehd(html) {
    const hd = html.match(/src="(https?:\/\/[^"]+)"\s+title="HD"\s+[^>]*\/>/i)?.[1];
    if (hd) return { url: pw.unescape(hd) };
    const sd = html.match(/src="(https?:\/\/[^"]+)"\s+title="SD"\s+[^>]*\/>/i)?.[1];
    if (sd) return { url: pw.unescape(sd) };
    return null;
  },
  pervclips(html) {
    const dl = html.match(/"(https?:\/\/[^"]+\.mp4\?download=1[^"]*)"/i)?.[1];
    if (dl) return { url: pw.unescape(dl) };
    const stream = html.match(/video_url:\s*'(https?:\/\/[^'"]+)'/)?.[1];
    if (stream) return { url: pw.unescape(stream) };
    return null;
  },
  milffox(html) {
    const alt = html.match(/video_alt_url\s*:\s*'(https?:\/\/[^<>'"]+)'/)?.[1];
    if (alt && /video_alt_url_hd\s*:\s*'1'/.test(html)) return { url: pw.unescape(alt) };
    return null;
  },
  xbabe(html) {
    let best = null, bestQ = -1;
    for (const m of html.matchAll(/<source[^>]*src="(https?:\/\/[^"]+)"[^>]*type="video\/mp4"[^>]*>/gi)) {
      const tag = m[0], u = m[1];
      let q = parseInt(tag.match(/title="(\d+)p"/i)?.[1] || u.match(/(\d+)p\.mp4/i)?.[1] || "-1", 10);
      if (q < 0 && tag.includes("data-fluid-hd")) q = 720;
      if (!best || q > bestQ) { best = u; bestQ = q; }
    }
    return best ? { url: pw.unescape(best) } : null;
  },
  theyarehuge(html) {
    const dl = html.match(/"(https?:\/\/[^"]+\.mp4[^"]*\?download=true[^"]*720p[^"]*)"/i)?.[1];
    return dl ? { url: pw.unescape(dl) } : null;
  },
};
