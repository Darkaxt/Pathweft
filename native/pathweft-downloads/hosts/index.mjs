// Writes index.json: what an installed Pathweft compares and checks before it takes a new set (HOST-03). Usage: node index.mjs
import { createHash } from "node:crypto";
import { existsSync, readFileSync, readdirSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = dirname(fileURLToPath(import.meta.url)), out = join(root, "index.json");
const js = folder => readdirSync(join(root, folder)).filter(f => f.endsWith(".js")).sort().map(f => folder ? `${folder}/${f}` : f);
export const files = () => [...js(""), ...js("lib")].map(path => ({ path, sha256: createHash("sha256").update(readFileSync(join(root, path))).digest("hex") }));
export const kept = () => existsSync(out) ? JSON.parse(readFileSync(out, "utf8")) : { revision: 0, files: [] };

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const old = kept(), now = files();
  const changed = JSON.stringify(old.files) !== JSON.stringify(now);
  if (changed) writeFileSync(out, JSON.stringify({ revision: old.revision + 1, files: now }, null, 1) + "\n");
  console.log(changed ? `revision ${old.revision + 1}` : `unchanged, revision ${old.revision}`);
}
