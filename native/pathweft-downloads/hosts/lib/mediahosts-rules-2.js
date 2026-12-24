// Media hosts rules part 2. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts2-common");

return {
  // MixUploadOrg.java
  "mixupload.org": {
    takes: url => /^\/(?:[a-z]{2}\/)?track\/([\w-]+)-(\d+)$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || res.status === 451 || />Page not found<|\/img\/404-img\.png|\/img\/forbidden\.png/i.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const tid = res.text.match(/id="pl_track(\d+)"/)?.[1]
        ?? res.text.match(/p\.playTrackId\((\d+)\)/)?.[1]
        ?? res.text.match(/p\.playTrackIdPart\((\d+)/)?.[1]
        ?? res.text.match(/var page_id = '(\d+)';/)?.[1];
      if (!tid) return c.listRow(url.href, null, null, false);
      const infoRes = await pw.get(`http://${url.host}/player/getTrackInfo/${tid}`);
      if (infoRes.text.trim() === "[]") return c.listRow(url.href, null, null, true);
      let d; try { d = JSON.parse(infoRes.text); } catch { return c.listRow(url.href, null, null, false); }
      if (!d?.artist || !d?.title) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(String(d.artist)).trim()} - ${pw.unescape(String(d.title)).trim()}.mp3`, null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || res.status === 451 || />Page not found<|\/img\/404-img\.png|\/img\/forbidden\.png/i.test(res.text)) throw pw.gone();
      const tid = res.text.match(/id="pl_track(\d+)"/)?.[1]
        ?? res.text.match(/p\.playTrackId\((\d+)\)/)?.[1]
        ?? res.text.match(/p\.playTrackIdPart\((\d+)/)?.[1]
        ?? res.text.match(/var page_id = '(\d+)';/)?.[1];
      if (!tid) throw pw.error("MixUpload did not give a download link");
      const infoRes = await pw.get(`http://${url.host}/player/getTrackInfo/${tid}`);
      c.checkStatus(infoRes);
      if (infoRes.text.trim() === "[]") throw pw.gone();
      let d; try { d = JSON.parse(infoRes.text); } catch { throw pw.error("MixUpload did not answer as expected"); }
      const name = d?.artist && d?.title ? `${pw.unescape(String(d.artist)).trim()} - ${pw.unescape(String(d.title)).trim()}.mp3` : `${tid}.mp3`;
      return { url: `http://${url.host}/player/play/${tid}/0/track.mp3`, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // MojeVideoSk.java
  "mojevideo.sk": {
    takes: url => /^\/video\/[a-z0-9]+\/[_a-z]+\.html$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const t = res.text.match(/<title>(.*?)<\/title>/i)?.[1]?.trim();
      const rvid = res.text.match(/rvid=(\d+)/)?.[1];
      if (!t || !rvid) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(t)}.mp4`, null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const t = res.text.match(/<title>(.*?)<\/title>/i)?.[1]?.trim();
      const rvid = res.text.match(/rvid=(\d+)/)?.[1];
      const hash = res.text.match(/vHash=\['([^']+)'/)?.[1];
      const exp = res.text.match(/vEx='(\d+)'/)?.[1];
      if (!rvid || !hash || !exp) throw pw.error("MojeVideo did not give a download link");
      const dl = `https://cache01.mojevideo.sk/securevideos69/${rvid}.mp4?md5=${hash}&expires=${exp}`;
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: t ? `${pw.unescape(t)}.mp4` : `${rvid}.mp4` };
    },
  },

  // PrimeMusicRu.java
  "primemusic.ru": {
    takes: url => /^\/Media-page-\d+\.html$/i.test(url.path),
    async list(url) {
      const target = /^www\./i.test(url.host) ? url.href : `https://www.${url.host}${url.path}`;
      const res = await pw.get(target);
      if (res.gone || res.status === 451 || /<h1 class="radio_title">Композиция не найдена<\/h1>|>Композиция удалена/i.test(res.text)) {
        return c.listRow(url.href, null, null, true);
      }
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const fn = res.text.match(/<h2[^<>]*>Слушать\s*([^<>"]*?)\s*(?:\.mp3|онлайн)<\/h2>/i)?.[1]
        ?? res.text.match(/<div class="caption">[\t\n\r ]+<h\d+[^<>]*>([^<>"]*?)\s*(?:скачать песню)?<\/h\d+>/i)?.[1];
      const fs = res.text.match(/<b>Размер:?<\/b>:?([^<>"]*?)<\/span>/i)?.[1];
      if (!fn && !fs) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, fn ? `${pw.unescape(fn).trim()}.mp3` : null, fs ? pw.size(fs.replace(",", ".")) : null, false);
    },
    async direct(url) {
      const target = /^www\./i.test(url.host) ? url.href : `https://www.${url.host}${url.path}`;
      const res = await pw.get(target);
      c.checkStatus(res);
      if (res.gone || res.status === 451 || /<h1 class="radio_title">Композиция не найдена<\/h1>|>Композиция удалена/i.test(res.text)) {
        throw pw.gone();
      }
      const fn = res.text.match(/<h2[^<>]*>Слушать\s*([^<>"]*?)\s*(?:\.mp3|онлайн)<\/h2>/i)?.[1]
        ?? res.text.match(/<div class="caption">[\t\n\r ]+<h\d+[^<>]*>([^<>"]*?)\s*(?:скачать песню)?<\/h\d+>/i)?.[1];
      const dlRes = await pw.get(res.url.replace(/\/Media-page-/i, "/Media-download-"), { follow: false, headers: { Referer: res.url } });
      c.checkStatus(dlRes);
      const dl = dlRes.headers.location
        ?? dlRes.text.match(/class="download_link" href="(https?:\/\/[^<>"]*?)"/)?.[1]
        ?? dlRes.text.match(/"(https?:\/\/[a-z0-9]+\.(?:primemusic\.ru|prime-music\.net|primemusic\.cc|primemusic\.me|freshmusic\.club|newhit\.me)\/dl\d+\/[^<>"]*?)"/)?.[1];
      if (!dl) throw pw.error("PrimeMusic did not give a download link");
      return { url: dl, headers: { Referer: dlRes.url }, connections: 1, name: fn ? `${pw.unescape(fn).trim()}.mp3` : null };
    },
  },

  // Puls4Com.java
  "puls4.com": {
    takes: url => /\d{5,}$|\/videos?\//i.test(url.path),
    async list(url) {
      let id = url.path.match(/(\d{5,})$/)?.[1];
      if (!id) {
        const pRes = await pw.get(`https://www.puls4.com/api/json-fe/page${url.path}`);
        if (pRes.gone) return c.listRow(url.href, null, null, true);
        id = pRes.text.replace(/\\/g, "").match(/\/video-grid\/(\d+)/)?.[1];
        if (!id) return c.listRow(url.href, null, null, false);
      }
      const res = await pw.get(`https://www.puls4.com/api/video/single/${id}?version=v4`, { headers: { Accept: "application/json", "X-Requested-With": "XMLHttpRequest" } });
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      let d; try { d = JSON.parse(res.text); } catch { return c.listRow(url.href, null, null, false); }
      if (!d?.files) return c.listRow(url.href, null, null, false);
      const t = d.title ? `${d.broadcast_date ? d.broadcast_date + "_puls4_" : ""}${pw.unescape(String(d.title)).trim()}.mp4` : `${id}.mp4`;
      return c.listRow(url.href, t, null, false);
    },
    async direct(url) {
      let id = url.path.match(/(\d{5,})$/)?.[1];
      if (!id) {
        const pRes = await pw.get(`https://www.puls4.com/api/json-fe/page${url.path}`);
        c.checkStatus(pRes);
        if (pRes.gone) throw pw.gone();
        id = pRes.text.replace(/\\/g, "").match(/\/video-grid\/(\d+)/)?.[1];
        if (!id) throw pw.error("Puls4 did not give a download link");
      }
      const res = await pw.get(`https://www.puls4.com/api/video/single/${id}?version=v4`, { headers: { Accept: "application/json", "X-Requested-With": "XMLHttpRequest" } });
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      let d; try { d = JSON.parse(res.text); } catch { throw pw.error("Puls4 did not answer as expected"); }
      if (!d?.files) throw pw.error("Puls4 does not offer this video here");
      let dl = null;
      for (const q of ["h3", "h1", "h2", "h4"]) {
        if (d.files[q]?.url) { dl = String(d.files[q].url); break; }
      }
      if (!dl) throw pw.error("Puls4 did not give a download link");
      const name = d.title ? `${d.broadcast_date ? d.broadcast_date + "_puls4_" : ""}${pw.unescape(String(d.title)).trim()}.mp4` : `${id}.mp4`;
      return { url: dl, headers: { Referer: url.href }, connections: 1, name };
    },
  },

  // RTLCms.java
  "rtl.de": {
    takes: url => /^\/(?=.*video)[a-z0-9\-\/]+(?:\.html)?$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const mp4 = res.text.match(/"mp4url"\s*:\s*"(https?:\/\/[^"]+)"/)?.[1];
      if (!mp4) return c.listRow(url.href, null, null, false);
      const h1 = res.text.match(/"headline1"\s*:\s*"([^"]+)"/)?.[1];
      const h2 = res.text.match(/"headline2"\s*:\s*"([^"]+)"/)?.[1];
      const fn = [h1, h2].filter(x => x && x !== "null").map(x => pw.unescape(x).trim()).join(" - ") || "video";
      return c.listRow(url.href, /\.mp4$/i.test(fn) ? fn : `${fn}.mp4`, null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const mp4 = res.text.match(/"mp4url"\s*:\s*"(https?:\/\/[^"]+)"/)?.[1];
      if (!mp4) throw pw.error("RTL did not give a download link");
      const h1 = res.text.match(/"headline1"\s*:\s*"([^"]+)"/)?.[1];
      const h2 = res.text.match(/"headline2"\s*:\s*"([^"]+)"/)?.[1];
      const fn = [h1, h2].filter(x => x && x !== "null").map(x => pw.unescape(x).trim()).join(" - ") || "video";
      return { url: pw.unescape(mp4.replace(/\\\//g, "/")), headers: { Referer: res.url }, connections: 1, name: /\.mp4$/i.test(fn) ? fn : `${fn}.mp4` };
    },
  },

  // ReverBnationComHoster.java
  "reverbnation.com": {
    takes: url => /^\/[^/]+\/song\/\d+-[a-z0-9-]+$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const raw = res.text.match(/var config\s*=\s*(\{.*?\});/s)?.[1];
      if (!raw) return c.listRow(url.href, null, null, false);
      let song; try { song = JSON.parse(raw)?.PRIMARY_SONG; } catch { return c.listRow(url.href, null, null, false); }
      if (!song) return c.listRow(url.href, null, null, false);
      const name = `${song.artist?.name ?? ""}${song.name ?? "song"}.mp3`;
      const size = song.duration && song.bitrate ? Math.round((Number(song.duration) * Number(song.bitrate) * 1024) / 8) : null;
      return c.listRow(url.href, name, size, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const raw = res.text.match(/var config\s*=\s*(\{.*?\});/s)?.[1];
      if (!raw) throw pw.error("ReverbNation did not give a download link");
      let song; try { song = JSON.parse(raw)?.PRIMARY_SONG; } catch { throw pw.error("ReverbNation did not answer as expected"); }
      if (song?.access === "streaming_only") throw pw.error("The artist offers this song only for listening");
      const dl = typeof song?.url === "string" && /^https?:\/\//i.test(song.url) ? song.url : null;
      if (!dl) throw pw.error("ReverbNation did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: `${song.artist?.name ?? ""}${song.name ?? "song"}.mp3` };
    },
  },

  // SledujtetoCz.java
  "sledujteto.cz": {
    takes: url => /^\/file\/(\d+)\/([\w-]+)\.html\/?$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href);
      if (res.gone || />\s*Tento soubor již neexistuje/i.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      let fn = res.text.match(/property="og:title" content="([^"]+)"/)?.[1];
      if (!fn) return c.listRow(url.href, null, null, false);
      fn = pw.unescape(fn).trim();
      const fs = fn.match(/(\d+\.\d{1,2} [A-Za-z]{2,5})$/)?.[1];
      if (fs) fn = fn.replace(fs, "").trim();
      return c.listRow(url.href, /\.mp4$/i.test(fn) ? fn : `${fn}.mp4`, fs ? pw.size(fs) : null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone || />\s*Tento soubor již neexistuje/i.test(res.text)) throw pw.gone();
      let fn = res.text.match(/property="og:title" content="([^"]+)"/)?.[1];
      const name = fn ? (pw.unescape(fn).trim().replace(/\s*\d+\.\d{1,2} [A-Za-z]{2,5}$/, "").replace(/\.mp4$/i, "") + ".mp4") : null;
      const srv = res.text.match(/init\(\s*\d+\s*,\s*'(https?:\/\/[^/']+)/)?.[1];
      const fid = res.text.match(/init\(\s*(\d+)\s*,/)?.[1];
      if (!srv || !fid) throw pw.error("Sledujteto did not give a download link");
      const post = await pw.post(`${srv}/services/add-file-link`, null, { json: { params: { id: Number(fid) } }, headers: { Referer: res.url } });
      c.checkStatus(post);
      let d; try { d = JSON.parse(post.text); } catch { throw pw.error("Sledujteto did not answer as expected"); }
      if (!d?.hash) throw pw.error("Sledujteto did not give a download link");
      return { url: `${srv}/player/index/sledujteto/${d.hash}`, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  // SoundClickCom.java
  "soundclick.com": {
    takes: url => /^\/(?:bands\/page_songInfo|html5\/v4\/player|music\/songInfo)\.cfm$/i.test(url.path) && /^\d+$/.test(url.query.songID ?? ""),
    async list(url) {
      const id = url.query.songID;
      const res = await pw.get(`https://www.soundclick.com/music/songInfo.cfm?songID=${id}&popup=true`);
      if (res.gone || /<title>Error<\/title>/i.test(res.text)) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const t = res.text.match(/<div id="sclkArtist_songInfo_title"[^>]*>([^<]+)<\/div>/)?.[1];
      if (!t) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(t).trim()}.mp3`, null, false);
    },
    async direct(url) {
      const id = url.query.songID;
      const res = await pw.get(`https://www.soundclick.com/music/songInfo.cfm?songID=${id}&popup=true`);
      c.checkStatus(res);
      if (res.gone || /<title>Error<\/title>/i.test(res.text)) throw pw.gone();
      const t = res.text.match(/<div id="sclkArtist_songInfo_title"[^>]*>([^<]+)<\/div>/)?.[1];
      if (!t) throw pw.error("SoundClick did not answer as expected");
      return {
        url: `https://www.soundclick.com/utils_download/download_songDeliver.cfm?songID=${id}&ppID=0&selectLevel=160`,
        headers: { Referer: `https://www.soundclick.com/utils_download/download_song.cfm?ID=${id}` },
        connections: 1,
        name: `${pw.unescape(t).trim()}.mp3`,
      };
    },
  },

  // SunoCom.java
  "suno.com": {
    takes: url => /^\/song\/([a-f0-9-]{32,36})$/i.test(url.path),
    async list(url) {
      const id = url.path.match(/^\/song\/([a-f0-9-]{32,36})$/i)?.[1];
      const res = await pw.get(url.href);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const t = res.text.match(/<title>([^<]+)<\/title>/i)?.[1];
      if (!t) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(t).trim().replace(/ \| Suno\s*$/, "")}.mp3`, null, false);
    },
    async direct(url) {
      const id = url.path.match(/^\/song\/([a-f0-9-]{32,36})$/i)?.[1];
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const t = res.text.match(/<title>([^<]+)<\/title>/i)?.[1];
      const dl = res.text.match(/property="og:audio" content="(https?:\/\/[^"]+\.mp3)"/)?.[1];
      if (!dl) throw pw.error("Suno did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: t ? `${pw.unescape(t).trim().replace(/ \| Suno\s*$/, "")}.mp3` : `${id}.mp3` };
    },
  },

  // TmzCom.java
  "tmz.com": {
    takes: url => /^\/videos\/([A-Za-z0-9\-_]+)$/i.test(url.path),
    async list(url) {
      const res = await pw.get(url.href.replace("m.tmz.com/", "www.tmz.com/"));
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const t = res.text.match(/property="og:title" content="([^<>"]*?)"/)?.[1]
        ?? res.text.match(/class="main-title video-title" itemprop="name">([^<>"]*?)</)?.[1];
      if (!t) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(t).trim()}.mp4`, null, false);
    },
    async direct(url) {
      const res = await pw.get(url.href.replace("m.tmz.com/", "www.tmz.com/"));
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const t = res.text.match(/property="og:title" content="([^<>"]*?)"/)?.[1]
        ?? res.text.match(/class="main-title video-title" itemprop="name">([^<>"]*?)</)?.[1];
      const dl = res.text.match(/name="VideoURL" content="(https?:\/\/[^<"]*?)"/)?.[1]
        ?? res.text.match(/"contentUrl"\s*:\s*"(https?:\/\/[^"]+)"/)?.[1];
      if (!dl) throw pw.error("TMZ did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: t ? `${pw.unescape(t).trim()}.mp4` : null };
    },
  },

  // TokyvideoCom.java
  "tokyvideo.com": {
    takes: url => /^\/(?:video\/[\w-]+|embed\/\d+)$/i.test(url.path),
    async list(url) {
      pw.setCookie(url.href, "lang", "en_US");
      const res = await pw.get(url.href);
      if (res.gone) return c.listRow(url.href, null, null, true);
      if (res.status >= 500) return c.listRow(url.href, null, null, false);
      const t = res.text.match(/property="og:title"\s+content="([^"]+)"/i)?.[1]
        ?? res.text.match(/global_tokyvideo_endcard_title\s*=\s*"([^"]+)";/)?.[1];
      if (!t) return c.listRow(url.href, null, null, false);
      return c.listRow(url.href, `${pw.unescape(t).trim()}.mp4`, null, false);
    },
    async direct(url) {
      pw.setCookie(url.href, "lang", "en_US");
      const res = await pw.get(url.href);
      c.checkStatus(res);
      if (res.gone) throw pw.gone();
      const t = res.text.match(/property="og:title"\s+content="([^"]+)"/i)?.[1]
        ?? res.text.match(/global_tokyvideo_endcard_title\s*=\s*"([^"]+)";/)?.[1];
      const dl = res.text.match(/<source src="(https:\/\/[^"]+)"[^>]*type="video\/mp4">/)?.[1];
      if (!dl) throw pw.error("Tokyvideo did not give a download link");
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: t ? `${pw.unescape(t).trim()}.mp4` : null };
    },
  },
};
