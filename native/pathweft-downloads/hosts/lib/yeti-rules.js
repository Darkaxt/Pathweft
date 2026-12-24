// Site-specific overrides for YetiShare hosts (HOST-08), keyed by first domain.
const yeti = use("yeti");

function decodeSingleByteXORHex(hex) {
  if (!hex || hex.length < 2 || hex.length % 2 !== 0) return null;
  const bytes = [];
  for (let i = 0; i < hex.length; i += 2) {
    const b = parseInt(hex.slice(i, i + 2), 16);
    if (Number.isNaN(b)) return null;
    bytes.push(b);
  }
  const salt = bytes[0] ^ 0x68; // plaintext starts with 'h' ("https://...")
  return bytes.map(b => String.fromCharCode(b ^ salt)).join("");
}

function unwrapGoogleUrl(url) {
  if (!url) return null;
  const inner = pw.url(url)?.query?.url;
  return inner && inner.includes("download_token") ? inner : url;
}

return {
  "1cloudfile.com": {
    getContinueLink(html, url, base) {
      for (const m of String(html ?? "").matchAll(/"([a-f0-9]{40,})"/gi)) {
        const decoded = decodeSingleByteXORHex(m[1]);
        if (decoded && /^https?:\/\//i.test(decoded)) return decoded;
      }
      return base();
    },
    isOffline(res, cont, base) {
      if (/triggerFreeDownload|>\s*Direct URL/i.test(res?.text ?? "")) return false;
      return base(res, cont);
    },
  },
  "1filesharing.com": {
    getContinueLink(html, url, base) { return unwrapGoogleUrl(base()); },
  },
  "cnubis.com": {
    headers() {
      return { "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/103.0.0.0 Safari/537.36" };
    },
  },
  "fastupload.io": {
    scanInfo(html, url, id, base) {
      const m = String(html ?? "").match(/Filesize\s*<\/p>\s*<h5[^>]*>([^<]+)<\/h5>/i);
      return m ? { name: base.name, size: pw.size(pw.unescape(m[1])) } : base;
    },
  },
  "fireload.com": {
    infoPage: false,
    scanInfo(html, url, id, base) {
      const text = String(html ?? "");
      const sizeStr = text.match(/>\s*File Size:\s*<\/strong>([^<]+)<\/p>/i)?.[1] ?? text.match(/class='item-size'[^>]*>([^<]+)<span/i)?.[1];
      let name = base.name;
      if (!name) {
        const raw = text.match(/<title>([^<]+) \| Fireload<\/title>/i)?.[1] ?? text.match(/lass='fileApps'>\s*<p>([^<]+)<\/p><div/i)?.[1];
        if (raw) name = pw.unescape(raw).trim();
      }
      return { name, size: sizeStr ? pw.size(pw.unescape(sizeStr)) : base.size };
    },
    regexWaittime(html, base) {
      return String(html ?? "").match(/"dwait":\s*"?(\d+)/i)?.[1] ?? base(html);
    },
  },
  "games-database.com": {
    noReferer: true,
    scanInfo(html, url, id, base) {
      const m = String(html ?? "").match(/>Filesize\s*:\s*<p>([^<>"]+)<\/p>/i);
      return m ? { name: base.name, size: pw.size(pw.unescape(m[1])) } : base;
    },
  },
  "imgporn.to": {
    infoPage: false,
    fileDetailsPath: "/ajax/_account_file_details.ajax.php",
    getContinueLink(html, url, base) {
      const m = String(html ?? "").match(/triggerFileDownload\((\d+),\s*'([a-f0-9]{64})/i);
      if (m) return `/page/direct_download.php?fileId=${m[1]}&fileHash=${m[2]}`;
      return base();
    },
  },
  "letsupload.io": {
    infoPage: false,
    fuid(url, base) {
      if (url?.path === "/plugins/mediaplayer/site/_embed.php" && url.query?.u) return url.query.u;
      return base(url);
    },
  },
  "loadedfiles.net": {
    async postRequest(res, headers) {
      if (res.status === 403) {
        const redir = String(res.text ?? "").match(/<script>\s*window\.location\.href\s*="(\/[^"]+)";\s*<\/script>/i)?.[1];
        if (redir) {
          const next = pw.url(redir, res.url)?.href;
          if (next) return pw.get(next, { headers });
        }
      }
      return res;
    },
  },
  "mediafile.cc": {
    beforeCaptchaSubmit(html, form) {
      if (yeti.fieldValue(form, "adcopy_challenge") !== null && /g-recaptcha-response/i.test(html) && yeti.fieldValue(form, "g-recaptcha-response") === null) {
        yeti.setField(form, "g-recaptcha-response", "1");
      }
    },
  },
  "pobieraj.net": {
    fuid(url) {
      const m = (url?.path ?? "").match(/^\/([A-Za-z0-9-]+)(?:\/|$)/);
      if (!m || /^(?:folder|shared|account|upgrade|faq|register)$/i.test(m[1])) return null;
      return m[1];
    },
    async postRequest(res) {
      const text = String(res.text ?? "")
        .replaceAll("6Leb_JEkAAAAAJJco-pJGYa-Vwax_i95EcHsOLIS", "")
        .replaceAll("grecaptcha.enterprise", "");
      return Object.assign({}, res, { text });
    },
  },
  "rapidshare.io": {
    getContinueLink(html, url, base) { return unwrapGoogleUrl(base()); },
  },
  "sbupload.com": {
    getContinueLink(html, url, base) {
      const text = String(html ?? "");
      for (const m of text.matchAll(/https?:\/\/[^"'\s<>]+/gi)) {
        if (yeti.isDownloadlink(m[0])) return pw.unescape(m[0]);
      }
      const btn = text.match(/class="download-timer">\s*<a class='btn btn-free'[^>]*href='(https?:\/\/[^<>"']+)'>\s*DOWNLOAD NOW\s*<\/a>/i)?.[1];
      return btn ? pw.unescape(btn) : base();
    },
  },
  "shareplace.org": {
    checkErrors(res, base) {
      try { base(res); } catch (e) {
        if (e.refusal?.kind === "retry" && /Could not open file for reading/i.test(e.refusal.text ?? "")) {
          throw pw.retry(300, "Server error: Could not open file for reading");
        }
        throw e;
      }
    },
  },
  "sharing.wtf": {
    infoPage: false,
    scanInfo(html, url, id, base) {
      const text = String(html ?? "");
      const name = text.match(/class="text-muted small"[^>]*>([^<]+)/i)?.[1] ?? text.match(/<title>([^<]+) - sharing\.wtf<\/title>/i)?.[1];
      let sizeStr = text.match(/class="fa fa-file-o"[^>]*><\/i>([^<>"]+)<span/i)?.[1]?.trim() ?? null;
      if (sizeStr && !/b$/i.test(sizeStr)) sizeStr += "b";
      return { name: name ? pw.unescape(name).trim() : base.name, size: sizeStr ? pw.size(pw.unescape(sizeStr)) : base.size };
    },
    getContinueLink(html, url, base) {
      const text = String(html ?? "");
      let link = yeti.getDllink(text);
      if (link) {
        link = link.replace("/jd2", "/");
        const rep = text.match(/window\.open\(\$\(this\)\.data\("url"\)\.replace\('([^<>"']+)','\/'\)\)/i)?.[1];
        if (rep) link = link.replace(rep, "/");
        return link;
      }
      const m =
        text.match(/\$\('\.download-timer'\)\.html[\s\S]+\$\('\.download-timer'\)\.html\("[^)]+'(https:\/\/[^']+)/i)?.[1] ??
        text.match(/href='(https?:\/\/[^<>"']+)' target='_top'[^>]*>\s*Download\s*<\/a>/i)?.[1] ??
        text.match(/data-url="(https?:\/\/[^"]+)" data-fileserver/i)?.[1];
      return m ? pw.unescape(m) : base();
    },
    checkErrors(res, base) {
      const html = res?.text ?? "";
      const m =
        html.match(/>\s*(You must be a registered member account to[^<]+)/i)?.[1] ??
        html.match(/>\s*(You must be a premium member to download files more[^<]+)/i)?.[1];
      if (m) throw pw.error(pw.unescape(m).trim());
      if (/you need to be a registered user to download any files/i.test(html)) throw pw.error("You need to be a registered user to download any files");
      if (/>\s*You are now required to login in order to download/i.test(html)) throw pw.error("You are now required to login in order to download");
      if (/>\s*You need to be a member to download/i.test(html)) throw pw.error("You need to be a member to download");
      const daily = html.match(/>\s*(You have reached the daily download limit of \d+ files)/i)?.[1];
      if (daily) throw pw.retry(1800, pw.unescape(daily).trim());
      base(res);
    },
  },
  "way4share.com": {
    checkErrors(res, base) {
      const err = pw.url(res?.url)?.query?.e;
      if (err && /^You must be a paid user to download this file/i.test(err)) throw pw.error(err);
      base(res);
    },
  },
};
