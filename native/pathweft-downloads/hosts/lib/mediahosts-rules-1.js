// Media hosts rules part 1. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts2-common");

return {
  // BitchuteCom.java
  "bitchute.com": {
    takes: url => /^\/video\/([A-Za-z0-9\-_]+)$/i.test(url.path),
    async list(url) {
      const id = url.path.match(/^\/video\/([A-Za-z0-9\-_]+)$/i)?.[1];
      const res = await pw.post("https://api.bitchute.com/api/beta9/video", null, { json: { video_id: id } });
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      let d; try { d = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
      const title = d?.video_name ? String(d.video_name).trim() : null;
      if (!title) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, /\.mp4$/i.test(title) ? title : `${title}.mp4`, null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/video\/([A-Za-z0-9\-_]+)$/i)?.[1];
      const res = await pw.post("https://api.bitchute.com/api/beta9/video", null, { json: { video_id: id } });
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      if (res.status === 403) throw pw.error("BitChute does not show this video in your country");
      let d; try { d = JSON.parse(res.text); } catch { throw pw.error("BitChute did not answer as expected"); }
      const title = d?.video_name ? String(d.video_name).trim() : id;
      const name = /\.mp4$/i.test(title) ? title : `${title}.mp4`;
      const mRes = await pw.post("https://api.bitchute.com/api/beta/video/media", null, {
        json: { video_id: id },
        headers: { Origin: "https://www.bitchute.com", Referer: "https://www.bitchute.com/" },
      });
      c.checkStatus(mRes);
      let md; try { md = JSON.parse(mRes.text); } catch { throw pw.error("BitChute did not answer as expected"); }
      const dl = typeof md?.media_url === "string" && /^https?:\/\//i.test(md.media_url) ? md.media_url : null;
      if (!dl) throw pw.error("BitChute did not give a download link");
      return { url: dl, headers: { Referer: "https://www.bitchute.com/" }, connections: 1, name };
    },
  },

  // ClypIt.java
  "clyp.it": {
    takes: url => /^\/(?!(?:about|terms|privacy|login|signup|register|upload|explore|featured|contact|pricing|faq|help|api|dmca|top|new|random)$)[A-Za-z0-9]+$/i.test(url.path),
    async list(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(`https://api.clyp.it/${id}/playlist`);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      let d; try { d = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
      const item = d?.AudioFiles?.[0];
      if (!item) return c.listRow(url.href, null, null, false);
      const title = item.Title ? pw.unescape(String(item.Title)).trim() : id;
      return c.listRow(url.href, /\.mp3$/i.test(title) ? title : `${title}.mp3`, null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/([A-Za-z0-9]+)$/)?.[1];
      const res = await pw.get(`https://api.clyp.it/${id}/playlist`);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      let d; try { d = JSON.parse(res.text); } catch { throw pw.error("Clyp.it did not answer as expected"); }
      const item = d?.AudioFiles?.[0];
      if (!item) throw pw.error("Clyp.it did not give a download link");
      const title = item.Title ? pw.unescape(String(item.Title)).trim() : id;
      const dl = item.SecureMp3Url ?? item.Mp3Url ?? `https://a.clyp.it/${id}.mp3`;
      return { url: pw.unescape(String(dl)), headers: { Referer: url.href }, connections: 1, name: /\.mp3$/i.test(title) ? title : `${title}.mp3` };
    },
  },

  // CoubCom.java
  "coub.com": {
    takes: url => /^\/(?:view|embed)\/([A-Za-z0-9]+)$/i.test(url.path),
    async list(url) {
      const id = url.path.match(/^\/(?:view|embed)\/([A-Za-z0-9]+)$/i)?.[1];
      const res = await pw.get(`https://coub.com/api/v2/coubs/${id}`);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      let d; try { d = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
      const title = d?.raw_video_title || d?.title;
      if (!title) return c.listRow(url.href, null, null, false);
      const date = String(d.created_at ?? "").match(/(\d{4}-\d{2}-\d{2})/)?.[1];
      const fn = /\.mp4$/i.test(title) ? title : `${title}.mp4`;
      return c.listRow(url.href, date ? `${date}_${fn}` : fn, null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/(?:view|embed)\/([A-Za-z0-9]+)$/i)?.[1];
      const res = await pw.get(`https://coub.com/api/v2/coubs/${id}`);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      if (res.status === 403) throw pw.error("Coub keeps this video private");
      let d; try { d = JSON.parse(res.text); } catch { throw pw.error("Coub did not answer as expected"); }
      const title = d?.raw_video_title || d?.title || id;
      const date = String(d.created_at ?? "").match(/(\d{4}-\d{2}-\d{2})/)?.[1];
      const fn = /\.mp4$/i.test(title) ? title : `${title}.mp4`;
      const name = date ? `${date}_${fn}` : fn;
      let dl = d?.file_versions?.share?.default;
      if (dl) {
        dl = String(dl).replace("%{type}", "mp4").replace("%{version}", "big");
      } else {
        const sRes = await pw.get(`https://coub.com/api/v2/coubs/${id}/share_video_status`, { headers: { Referer: url.href } });
        c.checkStatus(sRes);
        let sd; try { sd = JSON.parse(sRes.text); } catch { throw pw.error("Coub did not answer as expected"); }
        if (sd?.url) dl = String(sd.url);
        else if (/^(?:queued|working)$/i.test(String(sd?.status ?? ""))) throw pw.retry(60, "Waiting for download link generation");
        else throw pw.error("Coub did not give a download link");
      }
      return { url: dl, headers: { Referer: url.href }, connections: 1, name };
    },
  },

  // CrackedCom.java
  "cracked.com": {
    takes: url => /^\/video_(\d+)_[a-z0-9-]+\.html$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || /<title> - Funny Videos \| Cracked\.com<\/title>/i.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const title = res.text.match(/<meta name=og:name content="([^"]+)"/i)?.[1];
      const dl = res.text.match(/<video src=(?:"|'|)(https?:\/\/[^"'\s>]+)/i)?.[1];
      if (!title && !dl) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, title ? `${pw.unescape(title).trim()}.mp4` : null, null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || /<title> - Funny Videos \| Cracked\.com<\/title>/i.test(res.text)) throw pw.gone();
      const title = res.text.match(/<meta name=og:name content="([^"]+)"/i)?.[1];
      const dl = res.text.match(/<video src=(?:"|'|)(https?:\/\/[^"'\s>]+)/i)?.[1];
      if (!dl) throw pw.error("Cracked did not give a download link");
      return { url: pw.unescape(dl), headers: { Referer: res.url }, connections: 1, name: title ? `${pw.unescape(title).trim()}.mp4` : null };
    },
  },

  // FilmBildDe.java
  "bild.de": {
    takes: url => /^\/video\/[^<>"]+\d{5,8}[^<>"]*\.bild\.html$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      if (!res.text.includes("window._videoJSON")) return c.listRow(url.href, null, null, false);
      const t = res.text.match(/"title"\s*:\s*"([^<>"]*?)"/)?.[1];
      const sub = res.text.match(/"headline"\s*:\s*"([^<>"]*?)"/)?.[1];
      if (!t) return c.listRow(url.href, null, null, false);
      const name = (sub ? `${pw.unescape(t).trim()} - ${pw.unescape(sub).trim()}` : pw.unescape(t).trim()) + ".mp4";
      return c.listRow(url.href, name, null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const t = res.text.match(/"title"\s*:\s*"([^<>"]*?)"/)?.[1];
      const sub = res.text.match(/"headline"\s*:\s*"([^<>"]*?)"/)?.[1];
      const name = t ? ((sub ? `${pw.unescape(t).trim()} - ${pw.unescape(sub).trim()}` : pw.unescape(t).trim()) + ".mp4") : null;
      const dl = res.text.match(/"src"\s*:\s*"(https?:\/\/[^"]*\.mp4)"\s*,\s*"type"\s*:\s*"video\/mp4"/)?.[1];
      if (!dl) throw pw.error("Bild.de did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // GaskrankTv.java
  "gaskrank.tv": {
    takes: url => /^\/tv\/[A-Za-z0-9\-_]+\/([A-Za-z0-9\-_]+)\.htm$/i.test(url.path),
    async list(url) {
      const slug = url.path.match(/^\/tv\/[A-Za-z0-9\-_]+\/([A-Za-z0-9\-_]+)\.htm$/i)?.[1];
      const res = await pw.get(url.href);
      if (res.gone || res.url.includes("/404.php")) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const dl = res.text.match(/"(https?:\/\/movies\.gaskrank\.tv\/[^<>"]+\.mp4)"/)?.[1]
        ?? res.text.match(/src:"(https?[^<>"]+)"[^<>]+quality:/i)?.[1];
      if (!dl) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${slug.replace(/-/g, " ").trim()}.mp4`, null, false);
    },
    async direct(url) {
      const slug = url.path.match(/^\/tv\/[A-Za-z0-9\-_]+\/([A-Za-z0-9\-_]+)\.htm$/i)?.[1];
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || res.url.includes("/404.php")) throw pw.gone();
      let dl = null;
      for (const q of ["hd1080p", "1080p", "hd720p", "720p", "480p", "medium"]) {
        dl = res.text.match(new RegExp(`src:"(https?[^<>"]+)"[^<>]+quality:[\\t\\n\\r ]*?"${q}"`))?.[1]
          ?? res.text.match(new RegExp(`source\\s*src\\s*=\\s*"(https?://[^"]*?\\.mp4)"[^>]*${q}`))?.[1];
        if (dl) break;
      }
      if (!dl) dl = res.text.match(/"(https?:\/\/movies\.gaskrank\.tv\/[^<>"]+\.mp4)"/)?.[1];
      if (!dl) throw pw.error("Gaskrank.tv did not give a download link");
      return { url: pw.unescape(dl), headers: { Referer: res.url }, connections: 1, name: `${slug.replace(/-/g, " ").trim()}.mp4` };
    },
  },

  // IvooxCom.java
  "ivoox.com": {
    takes: url => /^\/(?:[a-z]{2}\/)?[a-z0-9-]+audios-mp3_rf_(\d+)_\d+\.html$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const t = res.text.match(/property="og:title"\s+content="([^"]+)"/i)?.[1];
      if (!t) return c.listRow(url.href, null, null, false);
      const name = pw.unescape(t).trim().replace(/\s*en iVoox$/i, "") + ".mp3";
      return c.listRow(url.href, name, null, false);
    },
    async direct(url) {
      const id = url.path.match(/audios-mp3_rf_(\d+)_\d+\.html$/i)?.[1];
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const t = res.text.match(/property="og:title"\s+content="([^"]+)"/i)?.[1];
      const name = t ? pw.unescape(t).trim().replace(/\s*en iVoox$/i, "") + ".mp3" : `${id}.mp3`;
      let dl = null;
      const off = res.text.match(/downloadlink'\)\.load\('([^<>"']+)'\)/)?.[1];
      if (off) {
        const offRes = await pw.get(pw.url(off, res.url)?.href, { headers: { Referer: res.url } });
        c.checkStatus(offRes);
        dl = offRes.text.match(/downloadFollow\(event,'(https[^<>"]+)'\)/)?.[1];
      } else {
        dl = res.text.match(new RegExp(`(listen[^"']*${id}[^"']*\\.mp3)`))?.[1];
        if (dl) dl = pw.url(dl, res.url)?.href;
      }
      if (!dl) throw pw.error("iVoox did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // LikeeVideo.java
  "likee.video": {
    takes: url => /^\/@[^/]+\/video\/\d+$/.test(url.path) || (url.path === "/trending" && /^\d+$/.test(url.query.postId ?? "")) || (/^l\./i.test(url.host) && /^\/v\/[A-Za-z0-9]+$/.test(url.path)),
    async list(url) {
      let id = url.path.match(/^\/@[^/]+\/video\/(\d+)$/)?.[1] ?? url.query.postId;
      if (!id) {
        const r = await pw.get(url.href);
        if (r.gone) return c.listRow(url.href, null, null, true);
        id = pw.url(r.url)?.query?.postId;
        if (!id) return c.listRow(url.href, null, null, false);
      }
      const res = await pw.post("https://api.like-video.com/likee-activity-flow-micro/videoApi/getVideoInfo", null, {
        json: { postIds: id },
        headers: { Origin: "https://likee.video", Referer: "https://likee.video/" },
      });
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      let d; try { d = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
      const v = d?.data?.videoList?.[0];
      if (!v?.videoUrl) return c.listRow(url.href, null, null, false);
      const name = `${v.nickname ? "@" + v.nickname + " - " : ""}${v.title || id}.mp4`;
      return c.listRow(url.href, name, null, false);
    },
    async direct(url) {
      let id = url.path.match(/^\/@[^/]+\/video\/(\d+)$/)?.[1] ?? url.query.postId;
      if (!id) {
        const r = await pw.get(url.href);
        c.checkStatus(r);
        if (r.gone) throw pw.gone();
        id = pw.url(r.url)?.query?.postId;
        if (!id) throw pw.error("Likee did not answer as expected");
      }
      const res = await pw.post("https://api.like-video.com/likee-activity-flow-micro/videoApi/getVideoInfo", null, {
        json: { postIds: id },
        headers: { Origin: "https://likee.video", Referer: "https://likee.video/" },
      });
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      let d; try { d = JSON.parse(res.text); } catch { throw pw.error("Likee did not answer as expected"); }
      const v = d?.data?.videoList?.[0];
      if (!v?.videoUrl) throw pw.error("Likee did not give a download link");
      const dl = String(v.videoUrl).replace(/_4\.mp4/, ".mp4");
      const name = `${v.nickname ? "@" + v.nickname + " - " : ""}${v.title || id}.mp4`;
      return { url: dl, headers: { Referer: "https://likee.video/" }, connections: 1, name };
    },
  },

  // LololyricsCom.java
  "lololyrics.com": {
    takes: url => /^\/free-(\d+)$/i.test(url.path) || (url.path === "/ftdownload.php" && /^\d+$/.test(url.query.id ?? "")),
    async list(url) {
      const id = url.path.match(/^\/free-(\d+)$/i)?.[1] ?? url.query.id;
      const res = await pw.get(`https://www.lololyrics.com/free-${id}`);
      if (res.gone || /class="head_error"/.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const fn = res.text.match(/property="og:title" content="(?:Free )?([^<>"]*?)(?: \(Download\))?"/)?.[1];
      if (!fn) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(fn).trim()}.mp3`, null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/free-(\d+)$/i)?.[1] ?? url.query.id;
      const res = await pw.get(`https://www.lololyrics.com/free-${id}`);
      c.checkStatus(res);
      if (res.gone || /class="head_error"/.test(res.text)) throw pw.gone();
      const fn = res.text.match(/property="og:title" content="(?:Free )?([^<>"]*?)(?: \(Download\))?"/)?.[1];
      const dl = res.text.match(/"(\/ftdownload\.php\?download&id=\d+[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error("Lololyrics did not give a download link");
      return { url: pw.url(pw.unescape(dl), res.url)?.href, headers: { Referer: res.url }, connections: 1, name: fn ? `${pw.unescape(fn).trim()}.mp3` : `${id}.mp3` };
    },
  },

};
