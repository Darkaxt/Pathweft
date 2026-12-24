// DataNodes. After JDownloader's hoster/DatanodesTo.java (https://jdownloader.org).
const xfs = use("xfs");

function findForm1(html, base) {
  const form = pw.forms(html).find(f => f.id === "downloadForm");
  if (form) {
    const mf = xfs.fieldValue(form, "method_free");
    if (!mf) {
      const val =
        form.html.match(/name="method_free"[^>]*?value="([^<>"]+)"/i)?.[1] ??
        form.html.match(/value="([^<>"]+)"[^>]*?name="method_free"/i)?.[1] ??
        "Free Download";
      xfs.setField(form, "method_free", pw.unescape(val));
    }
    return form;
  }
  return base(html);
}

function regexWait(html, base) {
  const wait = String(html ?? "").match(/countdown="(\d+)"/i)?.[1];
  return wait ?? base(html);
}

function findForm2(html, url, id, base) {
  const form = base(html);
  if (form) {
    xfs.setField(form, "g_captch__a", "1");
    return form;
  }
  const text = String(html ?? "");
  const wait = regexWait(text, xfs.regexWaittime);
  if (wait !== null) {
    const rand = text.match(/rand="([^"]+)"/i)?.[1] ?? "";
    const dlToken = text.match(/dl-token="([^"]+)"/i)?.[1] ?? null;
    const refererAttr = text.match(/<download-countdown[^>]*?\sreferer="([^"]*)"/i)?.[1];
    const freeMethodAttr = text.match(/<download-countdown[^>]*?\sfree-method="([^"]+)"/i)?.[1];
    const referer = refererAttr ? pw.unescape(refererAttr) : url;
    const freeMethod = freeMethodAttr ? pw.unescape(freeMethodAttr) : "Free Download >>";
    const captchaHtml = text.match(/captcha-html="([^"]*)"/i)?.[1];
    const fields = [
      ["op", "download2"],
      ["g_captch__a", "1"],
      ["id", id],
      ["rand", rand],
    ];
    if (dlToken !== null) fields.push(["dl_token", dlToken]);
    fields.push(
      ["referer", referer],
      ["method_free", freeMethod],
      ["method_premium", ""],
    );
    return {
      action: null,
      method: "POST",
      id: null,
      name: null,
      fields,
      html: captchaHtml ? pw.unescape(captchaHtml) : "",
    };
  }
  return null;
}

host(xfs.create({
  id: "datanodes",
  name: "DataNodes",
  version: 2,
  domains: ["datanodes.to"],

  // Bypasses DataNodes referer protection.
  headers() {
    return { Referer: "https://datanodes.to/users" };
  },

  scanInfo(html, url, id, base) {
    const better = String(html ?? "").match(/file-actions link="https?:\/\/[^/]+\/[a-z0-9]{12}\/([^/"]+)"/i)?.[1];
    if (better) {
      return { name: pw.unescape(better).trim(), size: base.size };
    }
    return base;
  },

  regexWaittime: regexWait,
  findFormDownload1: findForm1,
  findFormDownload2: findForm2,

  async handleCaptcha(html, form, pageUrl, base) {
    const text = String(html ?? "");
    if (form && /g-recaptcha-response/i.test(text)) {
      const siteKey =
        (form.html ?? "").match(/data-sitekey=["']([^"']+)["']/i)?.[1] ??
        text.match(/data-sitekey=["']([^"']+)["']/i)?.[1];
      if (!siteKey) throw pw.error("reCAPTCHA site key not found");
      const token = await pw.captcha({ kind: "recaptcha2", siteKey, page: pageUrl });
      xfs.setField(form, "g-recaptcha-response", token);
      return true;
    }
    if (await base(html, form, pageUrl)) return true;
    // Never sent without the check the page asks for.
    if (/has-captcha="true"/i.test(text)) throw pw.error("DataNodes uses a check that Pathweft cannot show");
    return false;
  },

  isPremiumOnly(res, base) {
    const text = res?.text ?? "";
    const f1 = findForm1(text, xfs.findFormDownload1);
    const f2 = findForm2(text, res?.url ?? "", xfs.fuid(res?.url ?? "") ?? "", xfs.findFormDownload2);
    if (/\/premium/i.test(text) && !f1 && !f2) return true;
    return base(res);
  },

  checkErrors(res, base) {
    if (/>\s*Not allowed from domain you/i.test(res?.text ?? "")) {
      throw pw.error("Not allowed from domain you're coming from");
    }
    base(res);
  },

  getDllink(html, currentUrl, base) {
    const trimmed = String(html ?? "").trim();
    if (trimmed.startsWith("{")) {
      try {
        const data = JSON.parse(trimmed);
        let url = data?.url;
        if (typeof url === "string" && url.length > 0) {
          if (/^https%3a%2f/i.test(url)) {
            url = decodeURIComponent(url);
          }
          return pw.unescape(url).replace(/[\r\n]/g, "");
        }
      } catch {
        // Fall through to standard XFS patterns.
      }
    }
    return base(html);
  },
}));
