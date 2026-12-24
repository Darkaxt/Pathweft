// Media hosts rules part 3. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts2-common");

return {
  // TvigleRu.java
  "tvigle.ru": {
    takes: url => (/^cloud\.tvigle\.ru$/i.test(url.host) && /^\/video\/\d+$/.test(url.path)) || /^\/video\/[a-z0-9-]+\/$/i.test(url.path),
    async list(url) {
      let vid = /^cloud\.tvigle\.ru$/i.test(url.host) ? url.path.match(/(\d+)$/)?.[1] : null;
      if (!vid) {
        const res = await pw.get(url.href);
        if (res.gone) return c.listRow(url.href, null, null, true);
        if (res.status >= 500) return c.listRow(url.href, null, null, false);
        vid = res.text.match(/var cloudId = '(\d+)';/)?.[1]
          ?? res.text.match(/cloud\.tvigle\.ru\/video\/(\d+)/)?.[1]
          ?? res.text.match(/"first_video_id":(\d+)/)?.[1];
        if (!vid) return c.listRow(url.href, null, null, false);
      }
      const tokRes = await pw.get("https://www.tvigle.ru/api/bff/updateAppToken");
      let tok; try { tok = JSON.parse(tokRes.text)?.token; } catch { return c.listRow(url.href, null, null, false); }
      const vRes = await pw.get(`https://www.tvigle.ru/api/video/${vid}/`, { headers: { Authorization: `Token ${tok}` } });
      if (vRes.gone) return c.listRow(url.href, null, null, true);
      let d; try { d = JSON.parse(vRes.text); } catch { return c.listRow(url.href, null, null, false); }
      const title = d?.name ? `${String(d.name).trim()}.mp4` : `${vid}.mp4`;
      return c.listRow(url.href, title, null, false);
    },
    async direct(url) {
      let vid = /^cloud\.tvigle\.ru$/i.test(url.host) ? url.path.match(/(\d+)$/)?.[1] : null;
      if (!vid) {
        const res = await pw.get(url.href);
        c.checkStatus(res);
        if (res.gone) throw pw.gone();
        vid = res.text.match(/var cloudId = '(\d+)';/)?.[1]
          ?? res.text.match(/cloud\.tvigle\.ru\/video\/(\d+)/)?.[1]
          ?? res.text.match(/"first_video_id":(\d+)/)?.[1];
        if (!vid) throw pw.error("Tvigle did not give a download link");
      }
      const tokRes = await pw.get("https://www.tvigle.ru/api/bff/updateAppToken");
      c.checkStatus(tokRes);
      let tok; try { tok = JSON.parse(tokRes.text)?.token; } catch { throw pw.error("Tvigle did not answer as expected"); }
      const vRes = await pw.get(`https://www.tvigle.ru/api/video/${vid}/`, { headers: { Authorization: `Token ${tok}` } });
      c.checkStatus(vRes);
      if (vRes.gone) throw pw.gone();
      let d; try { d = JSON.parse(vRes.text); } catch { throw pw.error("Tvigle did not answer as expected"); }
      const cid = d?.content_id;
      if (!cid) throw pw.error("Tvigle did not give a download link");
      const name = d?.name ? `${String(d.name).trim()}.mp4` : `${vid}.mp4`;
      const pRes = await pw.get(`https://cloud.tvigle.ru/api/play/video/${cid}/`);
      c.checkStatus(pRes);
      let pd; try { pd = JSON.parse(pRes.text); } catch { throw pw.error("Tvigle did not answer as expected"); }
      const item = pd?.playlist?.items?.[0];
      if (!item) throw pw.error("Tvigle did not give a download link");
      if (item.isGeoBlocked) throw pw.error(`GEO blocked: ${item.errorMessage ?? ""}`.trim());
      if (item.errorType === 1) throw pw.gone();
      if (item.errorType === 7) throw pw.error("Tvigle does not show this video in your country");
      const mp4 = item.videos?.mp4 ?? {};
      let dl = null;
      for (const q of ["1080p", "720p", "480p", "360p", "240p", "180p"]) {
        if (mp4[q]) { dl = String(mp4[q]); break; }
      }
      if (!dl) throw pw.error("Tvigle did not give a download link");
      return { url: dl, headers: { Referer: url.href }, connections: 1, name };
    },
  },

  // VideopressCom.java
  "videopress.com": {
    takes: url => /^\/(?:embed|v)\/([A-Za-z0-9]+)$/i.test(url.path),
    async list(url) {
      const id = url.path.match(/^\/(?:embed|v)\/([A-Za-z0-9]+)$/i)?.[1];
      const res = await pw.get(`https://public-api.wordpress.com/rest/v1.1/videos/${id}`);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      if (res.status === 401) return c.listRow(url.href, `${id}.mp4`, null, false);
      let d; try { d = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
      const title = d?.title ? pw.unescape(String(d.title)).trim() : id;
      return c.listRow(url.href, /\.mp4$/i.test(title) ? title : `${title}.mp4`, null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/(?:embed|v)\/([A-Za-z0-9]+)$/i)?.[1];
      const res = await pw.get(`https://public-api.wordpress.com/rest/v1.1/videos/${id}`);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      if (res.status === 401) throw pw.error("VideoPress keeps this video private");
      let d; try { d = JSON.parse(res.text); } catch { throw pw.error("VideoPress did not answer as expected"); }
      const dl = typeof d?.original === "string" && /^https?:\/\//i.test(d.original) ? pw.unescape(d.original) : null;
      if (!dl) throw pw.error("VideoPress did not give a download link");
      const title = d?.title ? pw.unescape(String(d.title)).trim() : id;
      return { url: dl, headers: {}, connections: 1, name: /\.mp4$/i.test(title) ? title : `${title}.mp4` };
    },
  },

  // VideosSapo.java
  "videos.sapo.pt": {
    takes: url => /^\/\w{20}$/.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || res.url.includes("/errorpage.html")) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const fn = res.text.match(/<div class="tit">([^<>"]*?)<\/div>/)?.[1]
        ?? res.text.match(/property="og:title" content="([^<>"]*?) - SAPO V&iacute;deos"/)?.[1];
      if (!fn) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(fn).trim()}.mp4`, null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || res.url.includes("/errorpage.html")) throw pw.gone();
      let fn = res.text.match(/<div class="tit">([^<>"]*?)<\/div>/)?.[1]
        ?? res.text.match(/property="og:title" content="([^<>"]*?) - SAPO V&iacute;deos"/)?.[1];
      if (/Est&aacute; a tentar aceder a um v&iacute;deo privado\./i.test(res.text)) throw pw.error("Videos.sapo keeps this video private");
      const rss = await pw.get(`${url.href}/rss2?hide_comments=true`, { headers: { Referer: res.url } });
      c.checkStatus(rss);
      if (!fn) fn = rss.text.match(/<item>[\s\S]*?<title>(.*?)<\/title>/)?.[1];
      const dl = rss.text.match(/<sapo:videoFile>(https?:\/\/[^<>"]*?)<\/sapo:videoFile>/)?.[1];
      if (!dl) throw pw.error("Videos.sapo did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: fn ? `${pw.unescape(fn).trim()}.mp4` : null };
    },
  },

  // VidsMySpaceCom.java
  "myspace.com": {
    takes: url => /^\/(?:[a-z0-9\-_.]+\/)?video\/[a-z0-9\-_]+\/\d+$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || res.url.includes("myspace.com/error")) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const fn = res.text.match(/<meta property="og:title" content="([^"]+) Video by[^"]+"/)?.[1];
      if (!fn) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(fn).trim()}.mp4`, null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || res.url.includes("myspace.com/error")) throw pw.gone();
      const fn = res.text.match(/<meta property="og:title" content="([^"]+) Video by[^"]+"/)?.[1];
      const dl = res.text.match(/"mp4StreamUrl"\s*:\s*"(https?[^<>"]*?)"/)?.[1];
      if (!dl) {
        if (/class="lock_16"|"isExplicit"\s*:\s*false/.test(res.text)) throw pw.error("Account required to download this video");
        throw pw.error("MySpace did not give a download link");
      }
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: fn ? `${pw.unescape(fn).trim()}.mp4` : null };
    },
  },

  // VidyardCom.java
  "vidyard.com": {
    takes: url => /^\/watch\/([A-Za-z0-9\-_]+)$/i.test(url.path),
    async list(url) {
      const id = url.path.match(/^\/watch\/([A-Za-z0-9\-_]+)$/i)?.[1];
      const res = await pw.get(`https://play.vidyard.com/player/${id}.json`);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      let d; try { d = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
      if (d?.type === "secure") return c.listRow(url.href, `${id}.mp4`, null, false);
      const ch = d?.payload?.chapters?.[0] ?? d?.payload?.vyContext?.chapterAttributes?.[0]?.video_data;
      if (!ch) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(String(ch.name ?? id)).trim()}.mp4`, null, false);
    },
    async direct(url, password) {
      const id = url.path.match(/^\/watch\/([A-Za-z0-9\-_]+)$/i)?.[1];
      let res = await pw.get(`https://play.vidyard.com/player/${id}.json`);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      let d; try { d = JSON.parse(res.text); } catch { throw pw.error("Vidyard did not answer as expected"); }
      if (d?.type === "secure") {
        if (!password) throw pw.password();
        const vRes = await pw.post("https://play.vidyard.com/secure/verify-access-code", null, { json: { uuid: id, token: password } });
        c.checkStatus(vRes);
        let vd; try { vd = JSON.parse(vRes.text); } catch { throw pw.error("Vidyard did not answer as expected"); }
        if (vd?.error) throw pw.password();
        res = await pw.get(`https://play.vidyard.com/player/${id}.json?vyac=${encodeURIComponent(password)}`);
        c.checkStatus(res);
        try { d = JSON.parse(res.text); } catch { throw pw.error("Vidyard did not answer as expected"); }
      }
      const v1 = d?.payload?.chapters?.[0];
      const v2 = d?.payload?.vyContext?.chapterAttributes?.[0];
      const title = v1?.name ?? v2?.video_data?.name ?? id;
      const list = v1?.sources?.mp4 ?? v2?.video_files ?? [];
      let dl = null, prof = null;
      for (const q of ["full_hd", "hd", "720p", "480p", "360p", "sd", "mp3"]) {
        const hit = list.find(x => x?.profile === q && (x.url || x.unsecure_url));
        if (hit) { dl = String(hit.url ?? hit.unsecure_url); prof = q; break; }
      }
      if (!dl) dl = d?.sd_url ?? d?.sd_unsecure_url ?? null;
      if (!dl) throw pw.error("Vidyard did not give a download link");
      const ext = prof === "mp3" ? ".mp3" : ".mp4";
      return { url: dl, headers: {}, connections: 1, name: `${pw.unescape(String(title)).trim()}${ext}` };
    },
  },

  // VizeyCo.java
  "vizey.co": {
    takes: url => /^\/e\/([A-Za-z0-9]{10,})$/.test(url.path),
    async list(url) {
      const id = url.path.match(/^\/e\/([A-Za-z0-9]{10,})$/)?.[1];
      const res = await pw.get(`https://vizey.co/api/videos/public?id=${id}&noCount=true`);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      let d; try { d = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
      if (d?.success === false) return c.listRow(url.href, null, null, true);
      const v = d?.video;
      if (!v) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, v.filename ? String(v.filename) : `${id}.mp4`, typeof v.size === "number" ? v.size : null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/e\/([A-Za-z0-9]{10,})$/)?.[1];
      const res = await pw.get(`https://vizey.co/api/videos/public?id=${id}&noCount=true`);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      let d; try { d = JSON.parse(res.text); } catch { throw pw.error("Vizey did not answer as expected"); }
      if (d?.success === false) throw pw.gone();
      const v = d?.video;
      if (!v?.url) throw pw.error("Vizey did not give a download link");
      return { url: String(v.url), headers: { Referer: url.href }, connections: 1, name: v.filename ? String(v.filename) : `${id}.mp4` };
    },
  },

  // WebmshareCom.java
  "webmshare.com": {
    takes: url => /^\/(?!(?:about|terms|privacy|login|signup|register|upload|explore|featured|contact|pricing|faq|help|api|dmca|top|new|random)$)[A-Za-z0-9]+$/i.test(url.path),
    async list(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(url.href);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      if (!res.text.includes(`report_id`) && !res.text.includes(`/play/${id}`)) return c.listRow(url.href, null, null, false);
      const t = res.text.match(/property="og:title" content="([^"]+) — webmshare"/)?.[1];
      return c.listRow(url.href, `${t ? pw.unescape(t).trim() : id}.webm`, null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      let res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const adult = pw.forms(res.text).find(f => f.id === "is_adult");
      if (adult) {
        res = await pw.post(pw.url(adult.action || res.url, res.url)?.href ?? res.url, adult.fields, { headers: { Referer: res.url } });
        c.checkStatus(res);
      }
      if (!res.text.includes(`report_id`) && !res.text.includes(`/play/${id}`)) throw pw.error("Webmshare did not answer as expected");
      const t = res.text.match(/property="og:title" content="([^"]+) — webmshare"/)?.[1];
      return { url: `https://webmshare.com/download-webm/${id}`, headers: { Referer: res.url }, connections: 1, name: `${t ? pw.unescape(t).trim() : id}.webm` };
    },
  },

  // WistiaCom.java
  "wistia.com": {
    takes: url => /\/(?:iframe|medias)\/([A-Za-z0-9]+)/i.test(url.path),
    async list(url) {
      const id = url.path.match(/\/(?:iframe|medias)\/([A-Za-z0-9]+)/i)?.[1];
      const res = await pw.get(`https://fast.wistia.com/embed/medias/${id}.jsonp`);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const raw = res.text.match(/(\{.+})\s*\)?\s*;/s)?.[1];
      if (!raw) return c.listRow(url.href, null, null, false);
      let d; try { d = JSON.parse(raw); } catch { return c.listRow(url.href, null, null, false); }
      if (d?.error === true) return c.listRow(url.href, null, null, true);
      const m = d?.media;
      if (!m?.assets) return c.listRow(url.href, null, null, false);
      let bestSize = 0;
      for (const a of m.assets) if (!String(a.type ?? "").includes("hls") && Number(a.size) > bestSize) bestSize = Number(a.size);
      const name = m.name ? `${pw.unescape(String(m.name)).trim()}.mp4` : `${id}.mp4`;
      return c.listRow(url.href, name, bestSize || null, false);
    },
    async direct(url) {
      const id = url.path.match(/\/(?:iframe|medias)\/([A-Za-z0-9]+)/i)?.[1];
      const res = await pw.get(`https://fast.wistia.com/embed/medias/${id}.jsonp`);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const raw = res.text.match(/(\{.+})\s*\)?\s*;/s)?.[1];
      if (!raw) throw pw.error("Wistia did not answer as expected");
      let d; try { d = JSON.parse(raw); } catch { throw pw.error("Wistia did not answer as expected"); }
      if (d?.error === true) throw pw.gone();
      const m = d?.media;
      let best = null, bestSize = 0;
      for (const a of (m?.assets ?? [])) {
        if (!String(a.type ?? "").includes("hls") && a.url && Number(a.size) > bestSize) {
          best = String(a.url);
          bestSize = Number(a.size);
        }
      }
      if (!best) throw pw.error("Wistia did not give a download link");
      const name = m?.name ? `${pw.unescape(String(m.name)).trim()}.mp4` : `${id}.mp4`;
      return { url: best, headers: {}, connections: 1, name };
    },
  },

  // YapfilesRu.java
  "yapfiles.ru": {
    takes: url => /^\/(?:show|files)\/(\d+)\/([a-f0-9]{32}\.(?:mp4|flv))(?:\.html)?$/i.test(url.path),
    async list(url) {
      const part = url.path.match(/(\/\d+\/[a-f0-9]{32}\.(?:mp4|flv))/i)?.[1];
      const res = await pw.get(`https://www.yapfiles.ru/show${part}.html?hq=1&adlt=1`);
      if (res.gone || /\/404\.gif"/.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const fn = res.text.match(/<title>ЯП файлы - ([^<>"]+)<\/title>/)?.[1]
        ?? res.text.match(/property="og:title" content="([^<>"]+)"/)?.[1];
      let fs = res.text.match(/размер:\s*([0-9]+(?:\.[0-9]{1,2})? [^<]+)/)?.[1];
      if (fs) fs = fs.replace(/Гб/g, "GB").replace(/М[Бб]/g, "MB").replace(/Кб/g, "KB");
      if (!fn && !fs) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, fn ? `${pw.unescape(fn).trim()}.${part.match(/\w+$/)[0].toLowerCase()}` : null, fs ? pw.size(fs) : null, false);
    },
    async direct(url) {
      const part = url.path.match(/(\/\d+\/[a-f0-9]{32}\.(?:mp4|flv))/i)?.[1];
      const res = await pw.get(`https://www.yapfiles.ru/show${part}.html?hq=1&adlt=1`);
      c.checkStatus(res);
      if (res.gone || /\/404\.gif"/.test(res.text)) throw pw.gone();
      const fn = res.text.match(/<title>ЯП файлы - ([^<>"]+)<\/title>/)?.[1]
        ?? res.text.match(/property="og:title" content="([^<>"]+)"/)?.[1];
      const tok = res.text.match(/token=([^"&]+)(?:"|&)/)?.[1];
      if (!fn && !tok) throw pw.error("Yapfiles did not answer as expected");
      const dl = `https://www.yapfiles.ru/files${part}?hq=1${tok ? "&token=" + tok : ""}`;
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: fn ? `${pw.unescape(fn).trim()}.${part.match(/\w+$/)[0].toLowerCase()}` : null };
    },
  },

  // ZaycevNet.java
  "zaycev.net": {
    takes: url => /^\/pages\/\d+\/(\d+)\.shtml$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href, { follow: false });
      if (res.gone || />Данная композиция заблокирована/i.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const fn = res.text.match(/alt="([^"]+)"[^>]*placeholder="\/track\.svg"/)?.[1]
        ?? res.text.match(/ТРЕК\s*<\/span>\s*<h1[^>]*>\s*(.*?)\s*</)?.[1];
      const fs = res.text.match(/content="([^"]+)"[^>]*itemProp="contentSize"/i)?.[1];
      if (!fn && !fs) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, fn ? `${pw.unescape(fn).trim()}.mp3` : null, fs ? pw.size(fs) : null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/pages\/\d+\/(\d+)\.shtml$/i)?.[1];
      const res = await pw.get(url.href, { follow: false });
      c.checkStatus(res);
      if (res.gone || />Данная композиция заблокирована/i.test(res.text)) throw pw.gone();
      const fn = res.text.match(/alt="([^"]+)"[^>]*placeholder="\/track\.svg"/)?.[1]
        ?? res.text.match(/ТРЕК\s*<\/span>\s*<h1[^>]*>\s*(.*?)\s*</)?.[1];
      const mRes = await pw.post(`${url.origin}/api/external/track/filezmeta/`, null, {
        json: { trackIds: [id], subscription: false },
        headers: { Referer: res.url },
      });
      c.checkStatus(mRes);
      let d; try { d = JSON.parse(mRes.text); } catch { throw pw.error("Zaycev.net did not answer as expected"); }
      const track = d?.tracks?.[0];
      if (!track) throw pw.error("Zaycev.net did not give a download link");
      if (typeof track.download !== "string") throw pw.error("Zaycev.net does not offer this track as a download");
      const dRes = await pw.get(`${url.origin}/api/external/track/download/${track.download}`, { headers: { Referer: res.url } });
      c.checkStatus(dRes);
      const dl = dRes.text.trim();
      if (!dl || !/^https?:\/\//i.test(dl)) throw pw.error("Zaycev.net did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: fn ? `${pw.unescape(fn).trim()}.mp3` : `${id}.mp3` };
    },
  },

  // AnimeggOrg.java
  "animegg.org": {
    takes: url => /^\/(?:embed\/\d+|[\w-]+episode-\d+)$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || /animegg-unavailable\.jpg|>\s*No\s+videos exist for this episode/i.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const fn = res.text.match(/<meta property="og:title" content="(.*?)"/)?.[1];
      if (!fn) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(fn).trim()}.mp4`, null, false);
    },
    async direct(url) {
      let res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || /animegg-unavailable\.jpg|>\s*No\s+videos exist for this episode/i.test(res.text)) throw pw.gone();
      const fn = res.text.match(/<meta property="og:title" content="(.*?)"/)?.[1];
      if (!/\/embed\/\d+/.test(res.url)) {
        const embeds = [...res.text.matchAll(/<iframe [^>]*src=(?:"|')([^"']*\/embed\/\d+)(?:"|')/gi)].map(m => m[1]);
        if (!embeds.length) throw pw.error("Animegg did not give a download link");
        for (const emb of embeds) {
          res = await pw.get(pw.url(emb, res.url)?.href, { headers: { Referer: res.url } });
          if (/videoSources\s*=\s*\[.+\];/is.test(res.text)) break;
        }
      }
      const raw = res.text.match(/videoSources\s*=\s*(\[.*?\]);/is)?.[1];
      if (!raw) throw pw.error("Animegg did not give a download link");
      let best = null, bestP = -1;
      for (const m of raw.matchAll(/\{[^}]+\}/g)) {
        const file = m[0].match(/"file"\s*:\s*"([^"]+)"/)?.[1];
        const p = Number(m[0].match(/"label"\s*:\s*"(\d+)p"/)?.[1] ?? -1);
        if (file && p > bestP) { bestP = p; best = pw.unescape(file.replace(/\\\//g, "/")); }
      }
      if (!best) throw pw.error("Animegg did not give a download link");
      return { url: pw.url(best, res.url)?.href ?? best, headers: { Referer: res.url }, connections: 1, name: fn ? `${pw.unescape(fn).trim()}.mp4` : null };
    },
  },
};
