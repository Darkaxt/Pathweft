// Base64: the app's script engine has no atob and no btoa.
const SET = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

// One character per byte, as atob gives them. Null when the text is not Base64.
function decode(text) {
  const s = String(text ?? "").replace(/\s+/g, "").replace(/-/g, "+").replace(/_/g, "/").replace(/=+$/, "");
  if (!/^[A-Za-z0-9+/]*$/.test(s) || s.length % 4 === 1) return null;
  let out = "", bits = 0, held = 0;
  for (const ch of s) {
    held = (held << 6 | SET.indexOf(ch)) & 0xffff;
    bits += 6;
    if (bits >= 8) { bits -= 8; out += String.fromCharCode(held >> bits & 255); }
  }
  return out;
}

// The text as UTF-8.
function encode(text) {
  const bytes = [...encodeURIComponent(String(text ?? "")).matchAll(/%([0-9A-F]{2})|(.)/g)].map(m => m[1] ? parseInt(m[1], 16) : m[2].charCodeAt(0));
  let out = "";
  for (let i = 0; i < bytes.length; i += 3) {
    const n = bytes[i] << 16 | (bytes[i + 1] ?? 0) << 8 | (bytes[i + 2] ?? 0);
    out += SET[n >> 18] + SET[n >> 12 & 63] + (i + 1 < bytes.length ? SET[n >> 6 & 63] : "=") + (i + 2 < bytes.length ? SET[n & 63] : "=");
  }
  return out;
}

return { decode, encode };
