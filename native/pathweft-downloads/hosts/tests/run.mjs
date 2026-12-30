// Runs the host scripts against tests/<id>.json as docs/DOWNLOADS-HOSTS.md describes. Usage: node run.mjs [id]
import { readFileSync, readdirSync, existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { files, kept } from "../index.mjs";

const here = dirname(fileURLToPath(import.meta.url)), root = join(here, "..");
const refusal = (kind, text, seconds) => Object.assign(new Error(text ?? kind), { refusal: { kind, text, seconds } });
const ENTITIES = { amp: "&", lt: "<", gt: ">", quot: '"', apos: "'", nbsp: "\u00a0", middot: "\u00b7", raquo: "\u00bb", laquo: "\u00ab" };
const unescape = s => String(s ?? "").replace(/&(#x[0-9a-f]+|#\d+|[a-z]+);/gi, (m, e) => e[0] !== "#" ? ENTITIES[e.toLowerCase()] ?? m : String.fromCodePoint(e[1].toLowerCase() === "x" ? parseInt(e.slice(2), 16) : Number(e.slice(1))));

function parse(address, base) {
  let u; try { u = new URL(address, base); } catch { return null; }
  return { href: u.href, origin: u.origin, host: u.hostname, path: u.pathname, parts: u.pathname.split("/").filter(Boolean), query: Object.fromEntries(u.searchParams), hash: u.hash.slice(1) };
}
const attribute = (tag, name) => { const m = tag.match(new RegExp(`\\s${name}\\s*=\\s*(?:"([^"]*)"|'([^']*)'|([^\\s>]+))`, "i")); return m ? unescape(m[1] ?? m[2] ?? m[3]) : null; };
function forms(html) {
  return [...String(html).matchAll(/<form\b[^>]*>[\s\S]*?(?:<\/form>|$)/gi)].map(([all]) => {
    const open = all.match(/<form\b[^>]*>/i)[0], fields = [];
    for (const [tag] of all.matchAll(/<(?:input|button|textarea)\b[^>]*>/gi)) {
      const name = attribute(tag, "name"), type = (attribute(tag, "type") ?? "text").toLowerCase();
      if (name && !/\sdisabled\b/i.test(tag) && !["checkbox", "radio", "file", "image", "reset"].includes(type)) fields.push([name, attribute(tag, "value") ?? ""]);
    }
    return { action: attribute(open, "action"), method: (attribute(open, "method") ?? "GET").toUpperCase(), id: attribute(open, "id"), name: attribute(open, "name"), fields, html: all };
  });
}
function size(text) {
  const m = String(text ?? "").replace(/(\d),(?=\d{3}\b)/g, "$1").match(/(\d+(?:[.,]\d+)?)\s*([kmgt]?)(?:i?b|o|bytes?)\b/i);
  return m ? Math.round(Number(m[1].replace(",", ".")) * 1024 ** " kmgt".indexOf((m[2] || " ").toLowerCase())) : null;
}

// What Node has and the app's engine (QuickJS) has not: a script that uses one of these fails here too.
const MISSING = ["atob", "btoa", "URL", "URLSearchParams", "TextEncoder", "TextDecoder", "Buffer", "crypto", "fetch", "process", "console", "setTimeout", "setInterval", "queueMicrotask", "structuredClone", "Intl", "performance", "require"];
function load(file, pw) {
  let made = null;
  const use = name => { if (!/^[a-z0-9-]+$/.test(name)) throw new Error("bad library name"); return new Function("pw", "use", ...MISSING, readFileSync(join(root, "lib", name + ".js"), "utf8"))(pw, use); };
  new Function("host", "use", "pw", ...MISSING, readFileSync(join(root, file), "utf8"))(h => { made = h; }, use, pw);
  if (!made?.id || !made.name || !Number.isInteger(made.version) || !made.domains?.length || typeof made.list !== "function") throw new Error("host() needs id, name, version, domains and list");
  if (made.id + ".js" !== file) throw new Error(`id ${made.id} in ${file}`);
  return made;
}
const within = (got, want) => want !== null && typeof want === "object" ? got !== null && typeof got === "object" && (!Array.isArray(want) || got.length === want.length) && Object.keys(want).every(k => within(got[k], want[k])) : (got ?? null) === want;

async function run(file, test) {
  const left = [...(test.web ?? [])], waits = [], captchas = [], jar = {};
  const answer = (method, address, form, o = {}) => {
    const next = left.shift(), pairs = Array.isArray(form) ? form : Object.entries(form ?? {});
    if (!next) throw new Error(`unexpected ${method} ${address}`);
    if (next.method !== method || next.url !== address) throw new Error(`expected ${next.method} ${next.url}, got ${method} ${address}`);
    for (const [k, v] of Object.entries(next.form ?? {})) if (!pairs.some(p => p[0] === k && String(p[1]) === v)) throw new Error(`form field ${k} is not ${v}: ${JSON.stringify(pairs)}`);
    for (const [k, v] of Object.entries(next.sent ?? {})) if (Object.entries(o.headers ?? {}).find(h => h[0].toLowerCase() === k.toLowerCase())?.[1] !== v) throw new Error(`header ${k} is not ${v}`);
    Object.assign(jar[parse(address).host] ??= {}, next.setCookies);
    const status = next.status ?? 200;
    return { status, ok: status >= 200 && status < 300, gone: status === 404 || status === 410, url: next.finalUrl ?? address, headers: next.headers ?? {}, file: next.file, text: next.text ?? "" };
  };
  const only = what => { if (test.call !== "direct") throw new Error(`pw.${what} outside direct`); };
  const pw = {
    get: async (a, o) => answer("GET", a, null, o), post: async (a, f, o) => answer("POST", a, f, o),
    cookie: (a, n) => jar[parse(a).host]?.[n] ?? null, setCookie: (a, n, v) => { (jar[parse(a).host] ??= {})[n] = v; },
    url: (a, b) => parse(a, b), size, unescape, forms, log: () => {},
    wait: async s => { only("wait"); if (!(s >= 0 && s <= 600)) throw new Error(`wait of ${s}`); waits.push(s); },
    captcha: async c => { only("captcha"); captchas.push(c); return test.captcha ?? "TOKEN"; },
    gone: () => refusal("gone"), password: () => refusal("password"), error: t => refusal("error", t), retry: (s, t) => refusal("retry", t, s),
  };
  const h = load(file, pw), url = parse(test.url);
  if (test.call === "takes") { const on = h.domains.some(d => url.host === d || url.host.endsWith("." + d)) && (h.takes?.(url) ?? true); if (on !== test.result) throw new Error(`takes: ${on}`); return; }
  let got, error = null;
  try { got = await h[test.call](url, test.password ?? null); } catch (e) { if (!e.refusal) throw e; error = e.refusal; }
  const extra = test.call === "direct" && got ? Object.keys(got).filter(k => !["url", "headers", "connections", "name"].includes(k)) : []; // all the service reads
  if (extra.length) throw new Error(`direct gives ${extra}, which the service ignores`);
  if (!within({ error, got: test.error ? null : got }, { error: test.error ?? null, got: test.error ? null : test.result })) throw new Error(`got ${JSON.stringify(error ?? got)}`);
  if (left.length) throw new Error(`${left.length} request(s) not made, next ${left[0].url}`);
  if (test.waits && JSON.stringify(waits) !== JSON.stringify(test.waits)) throw new Error(`waits ${waits}`);
  if (!within(captchas, test.captchas ?? [])) throw new Error(`captchas ${JSON.stringify(captchas)}`);
}

let failed = 0, passed = 0;
for (const file of readdirSync(root).filter(f => f.endsWith(".js") && (!process.argv[2] || f === process.argv[2] + ".js"))) {
  const tests = join(here, file.replace(".js", ".json"));
  if (!existsSync(tests)) { console.log(`FAIL ${file}: no tests`); failed++; continue; }
  for (const t of JSON.parse(readFileSync(tests, "utf8"))) try { await run(file, t); passed++; } catch (e) { failed++; console.log(`FAIL ${file} "${t.name}": ${e.message}`); }
}
if (!process.argv[2]) {
  try {
    const use = name => new Function("pw", "use", ...MISSING, readFileSync(join(root, "lib", name + ".js"), "utf8"))({ captcha: async () => { throw new Error("unexpected captcha"); }, error: t => refusal("error", t) }, use);
    const { solveWidgetCaptcha } = use("common");
    const form = { html: "<form data-sitekey=unquoted></form>", fields: [] };
    if (await solveWidgetCaptcha('<div data-sitekey="OTHER"></div>', form, "https://example.test/f")) throw new Error("unquoted data-sitekey triggered reCAPTCHA");
    passed++;
  } catch (e) { failed++; console.log(`FAIL lib/common.js "xfs unquoted data-sitekey": ${e.message}`); }
}
if (JSON.stringify(files()) !== JSON.stringify(kept().files)) { failed++; console.log("FAIL index.json is older than the scripts: node hosts/index.mjs"); }
console.log(`${passed} passed, ${failed} failed`);
process.exit(failed ? 1 : 0);
