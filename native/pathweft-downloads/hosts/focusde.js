// Focus.de. After JDownloader's FocusDe.java (svn_trunk r52202).
const c = use("filehosts2-common");

async function parsePage(url) {
  const res = await pw.get(url.href);
  if (res.gone) return { gone: true };
  c.checkStatus(res);
  const html = res.text;
  const licenseKey = html.match(/videoplayer\.focus\.de\/p\/(?:abtest|player)\/latest\/tfa\.js\?key=([a-f0-9]+)/i)?.[1];
  const vmsId = html.match(/"vms_id"\s*:\s*"([^"]+)"/)?.[1] || html.match(/contentId\s*:\s*'([^']+)'/)?.[1];
  let title = html.match(/customizeHeadlinesType\('(.*?)',/)?.[1] || html.match(/<title>([^<>"]*?)<\/title>/i)?.[1];
  let dllink = null;
  let size = null;

  if (licenseKey && vmsId) {
    const apiRes = await pw.get(`https://media-api-prod.delight-vr.com/api/v1/content/${vmsId}`, {
      headers: {
        Accept: "*/*",
        Origin: "https://www.focus.de",
        Referer: "https://www.focus.de/",
        "X-Dl8-Licensekey": licenseKey,
      },
    });
    if (apiRes.gone) return { gone: true };
    c.checkStatus(apiRes);
    let data = null;
    try { data = JSON.parse(apiRes.text); } catch {}
    const result = data?.result;
    if (result) {
      if (result.isLiveVideo === true) return { streamOnly: true };
      if (result.title) title = String(result.title);
      const renditions = Array.isArray(result.videoRenditions) ? result.videoRenditions : [];
      let bestScore = -1;
      for (const r of renditions) {
        if (!r?.src) continue;
        const score = typeof r.size === "number"
          ? r.size
          : (String(r.name || "").toUpperCase() === "HD" ? 10000 : (String(r.name || "").toUpperCase() === "SD" ? 1000 : 100));
        if (!dllink || score > bestScore) {
          bestScore = score;
          dllink = String(r.src);
          if (typeof r.size === "number" && r.size > 0) size = r.size;
        }
      }
    }
  }

  if (!dllink) {
    for (const m of html.matchAll(/<script[^>]*>([\s\S]*?)<\/script>/gi)) {
      try {
        const j = JSON.parse(m[1].trim());
        if (j?.video?.contentUrl) { dllink = String(j.video.contentUrl); break; }
      } catch {}
    }
  }
  if (!dllink) {
    dllink = html.match(/hdurl[\t\n\r ]+=[\t\n\r ]+"(http[^<>"]*?)"/)?.[1]
      || html.match(/sdurl[\t\n\r ]+=[\t\n\r ]+"(http[^<>"]*?)"/)?.[1]
      || html.match(/videourl"\s*:\s*"(http[^<>"]*?)"/)?.[1]
      || html.match(/videoUrl'\s*:\s*'([^<>"]*?)'/)?.[1];
  }
  if (!dllink) return { unknown: true };
  if (/^rtmp/i.test(dllink)) return { streamOnly: true };
  const name = (title ? pw.unescape(title).trim() : "focus-video") + ".mp4";
  return { name, size, dllink };
}

host({
  id: "focusde",
  name: "Focus.de",
  version: 1,
  domains: ["focus.de"],
  takes: url => /_(?:vid|id)_\d+\.html$|\/videos?\//i.test(url.path),
  async list(url) {
    const info = await parsePage(url);
    if (info.gone) return c.listRow(url.href, null, null, true);
    if (info.unknown || info.streamOnly) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name, info.size, false);
  },
  async direct(url) {
    const info = await parsePage(url);
    if (info.gone) throw pw.gone();
    if (info.streamOnly) throw pw.error("Focus.de only streams this live video");
    if (info.unknown) throw pw.error("Focus.de did not give a download link");
    return {
      url: info.dllink,
      name: info.name,
      size: info.size,
      headers: {
        Referer: "https://videoplayer.focus.de/",
        "Accept-Encoding": "identity;q=1, *;q=0",
      },
    };
  },
});
