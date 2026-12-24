// zoom.us / zoom.com host script. After JDownloader's ZoomUs.java (https://jdownloader.org).

const c = use("filehosts1-common");

function fid(url) {
  return url.path.match(/^\/rec\/(?:play|share)\/([A-Za-z0-9_.-]+)$/)?.[1] ?? null;
}

// The page's error text also covers a missing permission: only its words about the recording itself mean gone.
function isGone(res) {
  return res.gone || /class="error-message"[^>]*>[^<]*(?:does not exist|has been deleted|no longer exists)/i.test(res.text);
}

function checkApi(res) {
  const data = c.parseJson(res.text, "zoom.us");
  if (data?.status === false) {
    if (data.errorCode === 3301) throw pw.gone();
    if (data.errorCode === 3302) throw pw.password();
    throw pw.error(data.errorMessage ?? "zoom.us did not give a download link");
  }
  const r = data?.result;
  if (r && typeof r === "object") {
    if (/^play-forbidden$/i.test(r.componentName ?? "")) throw pw.error(r.message || "zoom.us does not allow this recording to be played");
    if (r.hasValidToken === false) throw pw.error("zoom.us requires permission or sign-in for this recording");
  }
  return data;
}

function formatName(result) {
  const topic = result?.meet?.topic;
  const disp = result?.recording?.displayFileName;
  if (topic && disp) return `${topic} - ${disp}.mp4`;
  if (disp) return `${disp}.mp4`;
  if (topic) return `${topic}.mp4`;
  return null;
}

async function fetchInfo(origin, fileId, href) {
  const qs = `canPlayFromShare=true&from=share_recording_detail&continueMode=true&componentName=rec-play&originRequestUrl=${encodeURIComponent(href)}`;
  const r = await pw.get(`${origin}/nws/recording/1.0/play/info/${fileId}?${qs}`);
  return checkApi(r)?.result ?? null;
}

host({
  id: "zoom",
  name: "Zoom",
  version: 1,
  domains: ["zoom.us", "zoom.com"],

  takes(url) { return !!fid(url); },

  async list(url) {
    const id = fid(url);
    if (!id) return c.row(url.href, null, null, true);
    const res = await pw.get(url.href);
    if (isGone(res) || res.status >= 500) return c.listRes(res, url.href, null, null, isGone);
    const fileId = res.text.match(/fileId\s*:\s*["']([^"']+)/)?.[1];
    if (!fileId) return c.row(url.href, `${id}.mp4`, null, false);
    const result = await fetchInfo(pw.url(res.url).origin, fileId, url.href);
    return c.row(url.href, c.clean(formatName(result)) ?? `${id}.mp4`, result?.recording?.fileSizeInMB ? pw.size(result.recording.fileSizeInMB) : null, false);
  },

  async direct(url, password) {
    const id = fid(url);
    if (!id) throw pw.gone();
    const res = await pw.get(url.href);
    c.checkRes(res, "zoom.us", isGone);
    const refusal = c.clean(res.text.match(/class="error-message"[^>]*>([^<]+)</)?.[1]);
    if (refusal) throw pw.error(refusal);
    const origin = pw.url(res.url).origin;
    let meetingId = res.text.match(/meeting_id\s*:\s*"([^"]+)"/)?.[1] ?? res.text.match(/meetingID\s*:\s*["']([^"']+)/)?.[1];
    let fileId = res.text.match(/fileId\s*:\s*["']([^"']+)/)?.[1];
    let result = fileId ? await fetchInfo(origin, fileId, url.href) : null;
    const needPw = /^need-password$/i.test(result?.componentName ?? "");
    if (!meetingId) meetingId = result?.meetingId ?? null;
    if (!fileId || needPw) {
      if (!meetingId) throw pw.error("zoom.us did not answer as expected");
      let share = checkApi(await pw.get(`${origin}/nws/recording/1.0/play/share-info/${encodeURIComponent(meetingId)}`))?.result;
      if (share && share.canPlayFromShare !== true) {
        if (share.componentName !== "need-password") throw pw.error("zoom.us did not give a download link");
        if (!password) throw pw.password();
        const qs = `action=${encodeURIComponent(share.action ?? "")}&sharelevel=${encodeURIComponent(share.sharelevel ?? "")}&useWhichPasswd=${encodeURIComponent(share.useWhichPasswd ?? "")}&clusterId=${encodeURIComponent(share.clusterId ?? "")}&componentName=need-password&meetingId=${encodeURIComponent(meetingId)}&originRequestUrl=${encodeURIComponent(url.href)}`;
        const cp = await pw.get(`${origin}/rec/component-page?${qs}`);
        let recaptcha = "";
        if (/gRecaptchaVisible/.test(cp.text)) {
          const key = cp.text.match(/var gRecaptchaVisible\s*=\s*"([^"]+)/)?.[1];
          if (!key) throw pw.error("zoom.us uses a check that Pathweft cannot show");
          recaptcha = await pw.captcha({ kind: "recaptcha2", siteKey: key, page: cp.url });
        }
        const vr = await pw.post(`${origin}/nws/recording/1.0/validate-meeting-passwd`, [
          ["id", meetingId], ["passwd", password], ["action", share.action ?? ""], ["recaptcha", recaptcha],
        ], { headers: { Referer: cp.url } });
        checkApi(vr);
        share = checkApi(await pw.get(`${origin}/nws/recording/1.0/play/share-info/${encodeURIComponent(meetingId)}`))?.result;
      }
      if (!share?.redirectUrl) throw pw.error("zoom.us did not give a download link");
      const r2 = await pw.get(pw.url(share.redirectUrl, origin).href);
      fileId = fileId ?? r2.text.match(/fileId\s*:\s*["']([^"']+)/)?.[1];
      if (!fileId) throw pw.error("zoom.us did not give a download link");
      result = await fetchInfo(origin, fileId, url.href);
    }
    const dl = result?.viewMp4Url;
    if (!dl) throw pw.error("zoom.us did not give a download link");
    return { url: String(dl), headers: { Referer: res.url }, connections: 4, name: c.clean(formatName(result)) ?? `${id}.mp4` };
  },
});
