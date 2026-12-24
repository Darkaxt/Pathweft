// Rules part 1 for hosts/picturehosts.js. After JDownloader's hoster plugins (https://jdownloader.org).
const c = use("filehosts3-common");

function px500Id(url) {
  return (url?.path ?? "").match(/^\/photo\/(\d+)(?:\/[^/]+)?$/i)?.[1] ?? null;
}

function giphyMatch(url) {
  const p = url?.path ?? "";
  const m1 = p.match(/^\/gifs\/(?:[A-Za-z0-9-]+-)?([A-Za-z0-9]+)$/i);
  if (m1) return { id: m1[1], media: false };
  const m2 = p.match(/^\/media\/([A-Za-z0-9]+)/i);
  if (m2) return { id: m2[1], media: true };
  return null;
}

function huabanId(url) {
  return (url?.path ?? "").match(/^\/pins\/(\d+)$/i)?.[1] ?? null;
}

function listalId(url) {
  return (url?.path ?? "").match(/^\/viewimage\/(\d+)$/i)?.[1] ?? null;
}

function ninegagId(url) {
  return (url?.path ?? "").match(/^\/gag\/([A-Za-z0-9]+)$/)?.[1] ?? null;
}

function onexId(url) {
  return (url?.path ?? "").match(/^\/photo\/(\d+)$/i)?.[1] ?? null;
}

function px500Extract(text, id) {
  let j;
  try { j = JSON.parse(text); } catch { return null; }
  if (!j?.photos) return null;
  const photo = j.photos[id];
  if (!photo) return { gone: true };
  let dllink = null, maxS = -1;
  if (Array.isArray(photo.images)) {
    for (const img of photo.images) {
      const s = Number(img?.size ?? -1);
      if (s > maxS) {
        maxS = s;
        dllink = img.https_url ?? img.url ?? null;
      }
    }
  }
  const user = photo.user?.username ?? "";
  const pName = photo.name ? String(photo.name) : "";
  const name = `${user}${pName ? " - " + pName : ""} - ${id}.jpg`.replace(/^ - /, "");
  return { gone: false, name: c.cleanName(name), dllink: dllink ? pw.unescape(dllink) : null };
}

function ninegagExtract(html, id) {
  let title = null, dllink = null, video = false;
  const raw = html.match(/window\._config\s*=\s*JSON\.parse\((.*?)\)\s*;\s*<\/script/is)?.[1];
  if (raw) {
    try {
      const parsed = JSON.parse(JSON.parse(raw));
      let post = null;
      const posts = parsed?.data?.posts;
      if (Array.isArray(posts)) post = posts.find(p => String(p?.id) === id) ?? null;
      if (!post) post = parsed?.data?.post ?? null;
      if (post) {
        if (post.images?.image460sv?.url) {
          video = true;
          dllink = String(post.images.image460sv.url);
        }
        if (post.title) title = String(post.title);
      }
    } catch { /* ignore */ }
  }
  if (!dllink) dllink = html.match(/rel\s*=\s*"image_src"\s*href\s*=\s*"(https?:[^<>"]*?)"/i)?.[1] ?? null;
  const baseName = c.cleanName(title) ?? id;
  const ext = video ? ".mp4" : ".jpg";
  const name = /\.[a-z0-9]{2,5}$/i.test(baseName) ? baseName : baseName + ext;
  return { name, dllink };
}

return {
  "500px.com": {
    takes: url => px500Id(url) !== null,
    async list(url) {
      const id = px500Id(url);
      if (!id) throw pw.gone();
      const api = `https://api.500px.com/v1/photos?ids=${id}&image_size%5B%5D=2048&image_size%5B%5D=4&expanded_user_info=true`;
      const res = await pw.get(api);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const ex = px500Extract(res.text, id);
      if (!ex) return c.row(url, null, null, false);
      if (ex.gone) return c.row(url, null, null, true);
      return c.row(url, ex.name, null);
    },
    async direct(url) {
      const id = px500Id(url);
      if (!id) throw pw.gone();
      const api = `https://api.500px.com/v1/photos?ids=${id}&image_size%5B%5D=2048&image_size%5B%5D=4&expanded_user_info=true`;
      const res = await pw.get(api);
      c.checkStatus(res, "500px");
      const ex = px500Extract(res.text, id);
      if (!ex) throw pw.error("500px did not answer as expected");
      if (ex.gone) throw pw.gone();
      if (!ex.dllink) throw pw.error("500px did not give a download link");
      return { url: ex.dllink, headers: {}, connections: 1, name: ex.name };
    },
  },

  "giphy.com": {
    takes: url => giphyMatch(url) !== null,
    async list(url) {
      const m = giphyMatch(url);
      if (!m) throw pw.gone();
      const target = m.media ? `https://giphy.com/gifs/${m.id}` : url.href;
      const res = await pw.get(`https://giphy.com/services/oembed?url=${encodeURIComponent(target)}`);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      let j;
      try { j = JSON.parse(res.text); } catch { return c.row(url, null, null, false); }
      if (!j?.url) return c.row(url, null, null, false);
      const title = c.cleanName(String(j.title ?? m.id).replace(/\s*-\s*Find\s*&\s*Share\s*on\s*GIPHY/gi, ""));
      return c.row(url, /\.[a-z0-9]{2,5}$/i.test(title) ? title : `${title}.gif`, null);
    },
    async direct(url) {
      const m = giphyMatch(url);
      if (!m) throw pw.gone();
      const target = m.media ? `https://giphy.com/gifs/${m.id}` : url.href;
      const res = await pw.get(`https://giphy.com/services/oembed?url=${encodeURIComponent(target)}`);
      c.checkStatus(res, "Giphy");
      const j = c.jsonParse(res.text, "Giphy");
      if (!j?.url) throw pw.error("Giphy did not give a download link");
      const title = c.cleanName(String(j.title ?? m.id).replace(/\s*-\s*Find\s*&\s*Share\s*on\s*GIPHY/gi, ""));
      return { url: pw.unescape(String(j.url)), headers: {}, connections: 1, name: /\.[a-z0-9]{2,5}$/i.test(title) ? title : `${title}.gif` };
    },
  },

  "huaban.com": {
    takes: url => huabanId(url) !== null,
    async list(url) {
      const id = huabanId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const cid = res.text.match(/data-content-id="(\d+)"/i)?.[1];
      if (cid && cid !== id) return c.row(url, null, null, true);
      const raw = res.text.match(/id="__NEXT_DATA__"\s+type="application\/json"\s*>(\{[\s\S]*?\})<\/script>/i)?.[1];
      if (!raw) return c.row(url, null, null, false);
      let key;
      try { key = JSON.parse(raw)?.props?.pageProps?.pin?.file?.key; } catch { return c.row(url, null, null, false); }
      if (!key) return c.row(url, null, null, false);
      return c.row(url, `${id}.jpg`, null);
    },
    async direct(url) {
      const id = huabanId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      c.checkStatus(res, "Huaban");
      const cid = res.text.match(/data-content-id="(\d+)"/i)?.[1];
      if (cid && cid !== id) throw pw.gone();
      const raw = res.text.match(/id="__NEXT_DATA__"\s+type="application\/json"\s*>(\{[\s\S]*?\})<\/script>/i)?.[1];
      if (!raw) throw pw.error("Huaban did not give a download link");
      const key = c.jsonParse(raw, "Huaban")?.props?.pageProps?.pin?.file?.key;
      if (!key) throw pw.error("Huaban did not give a download link");
      return { url: `https://hbimg.huaban.com/${key}`, headers: { Referer: res.url }, connections: 1, name: `${id}.jpg` };
    },
  },

  "listal.com": {
    takes: url => listalId(url) !== null,
    async list(url) {
      const id = listalId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />\s*Image not found\s*<\/h1>/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const dl = res.text.match(/<center>\s*<img src='(https?:[^']+)'/i)?.[1];
      if (!dl) return c.row(url, null, null, false);
      const name = pw.url(dl)?.parts?.at(-1) ?? `${id}.jpg`;
      return c.row(url, name, null);
    },
    async direct(url) {
      const id = listalId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />\s*Image not found\s*<\/h1>/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "Listal");
      const dl = res.text.match(/<center>\s*<img src='(https?:[^']+)'/i)?.[1];
      if (!dl) throw pw.error("Listal did not give a download link");
      const name = pw.url(dl)?.parts?.at(-1) ?? `${id}.jpg`;
      return { url: dl, headers: { Referer: res.url }, connections: 1, name };
    },
  },

  "9gag.com": {
    takes: url => ninegagId(url) !== null,
    async list(url) {
      const id = ninegagId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || res.url.includes("?post_removed=1")) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const ex = ninegagExtract(res.text, id);
      if (!ex.dllink) return c.row(url, null, null, false);
      return c.row(url, ex.name, null);
    },
    async direct(url) {
      const id = ninegagId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || res.url.includes("?post_removed=1")) throw pw.gone();
      c.checkStatus(res, "9GAG");
      const ex = ninegagExtract(res.text, id);
      if (!ex.dllink) throw pw.error("9GAG did not give a download link");
      return { url: ex.dllink, headers: { Referer: res.url }, connections: 1, name: ex.name };
    },
  },

  "1x.com": {
    takes: url => onexId(url) !== null,
    async list(url) {
      const id = onexId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />\s*We cannot find that|>\s*404\s*<\/div/i.test(res.text)) return c.row(url, null, null, true);
      if (res.status >= 400) return c.row(url, null, null, false);
      const dl = res.text.match(new RegExp(`id\\s*=\\s*"img-${id}"[^>]*src\\s*=\\s*"(https?:\\/\\/[^/]+\\/images[^"]+)"`, "i"))?.[1];
      if (!dl) return c.row(url, null, null, false);
      const title = c.cleanName(res.text.match(/<title>\s*(.*?)\s*<\/title>/i)?.[1]) ?? id;
      return c.row(url, /\.[a-z0-9]{2,5}$/i.test(title) ? title : `${title}.jpg`, null);
    },
    async direct(url) {
      const id = onexId(url);
      if (!id) throw pw.gone();
      const res = await pw.get(url.href);
      if (res.gone || />\s*We cannot find that|>\s*404\s*<\/div/i.test(res.text)) throw pw.gone();
      c.checkStatus(res, "1x.com");
      const dl = res.text.match(new RegExp(`id\\s*=\\s*"img-${id}"[^>]*src\\s*=\\s*"(https?:\\/\\/[^/]+\\/images[^"]+)"`, "i"))?.[1];
      if (!dl) throw pw.error("1x.com did not give a download link");
      const title = c.cleanName(res.text.match(/<title>\s*(.*?)\s*<\/title>/i)?.[1]) ?? id;
      return { url: dl, headers: { Referer: res.url }, connections: 1, name: /\.[a-z0-9]{2,5}$/i.test(title) ? title : `${title}.jpg` };
    },
  },
};
