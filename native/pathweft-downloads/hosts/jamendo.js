// Jamendo. After JDownloader's JamendoCom.java (svn_trunk r53802).
const c = use("filehosts2-common");
const { sha1Hex } = use("sha1");

const PATH_RE = /^\/(?:[a-z]{2}\/)?(?:track|t)\/(\d+)$/i;

async function fetchTrack(url) {
  const fid = url.path.match(PATH_RE)?.[1];
  const path = "/api/tracks";
  const ts = Date.now();
  const jamCall = `$${sha1Hex(path + ts)}*${ts}~`;
  const res = await pw.get(`https://www.jamendo.com${path}?id%5B%5D=${fid}`, {
    headers: {
      "x-jam-version": "2udos4",
      "X-Requested-With": "XMLHttpRequest",
      "X-Jam-Call": jamCall,
    },
  });
  if (res.gone) return { gone: true };
  c.checkStatus(res);
  let tracks;
  try { tracks = JSON.parse(res.text); } catch { return { unknown: true }; }
  if (!Array.isArray(tracks)) return { unknown: true };
  const track = tracks.find(t => String(t.id) === fid);
  if (!track) return { gone: true };
  if (track.status && track.status.nonAvailabilityReason != null) return { gone: true };
  const name = `${track.name || fid}.mp3`;
  const off = track.isDownloadable === 0 || track.isDownloadable === false; // the artist does not offer it as a download
  const dllink = off ? null : track.download?.mp3 || null;
  return { name, dllink };
}

host({
  id: "jamendo",
  name: "Jamendo",
  version: 1,
  domains: ["jamendo.com", "jamen.do"],
  takes: url => PATH_RE.test(url.path),
  async list(url) {
    const info = await fetchTrack(url);
    if (info.gone) return c.listRow(url.href, null, null, true);
    if (info.unknown) return c.listRow(url.href, null, null, false);
    return c.listRow(url.href, info.name, null, false);
  },
  async direct(url) {
    const info = await fetchTrack(url);
    if (info.gone) throw pw.gone();
    if (info.unknown) throw pw.error("Jamendo did not answer as expected");
    if (!info.dllink) throw pw.error("This Jamendo track is not downloadable");
    return { url: info.dllink, name: info.name, connections: 1 };
  },
});
