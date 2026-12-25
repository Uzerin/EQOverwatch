// The loot buckets of random loot servers. The app's own list (src/EQOverwatch.Core/Loot/LootBuckets.json, bundled here) is the base; once a
// day the rare mobs and raid bosses players have conned since are added to it from the shared mob types, and the result is kept in KV
// ("lootbuckets", with its version as metadata) for GET /v1/lootbuckets.
import BASE from "../../../src/EQOverwatch.Core/Loot/LootBuckets.json";
import { MOB_EXPANSION, ZONE_EXPANSION } from "./expansions.js";

// In release order; the same names as the app's ZoneDirectory.ExpansionNames.
const EXPANSIONS = [
  "Classic", "The Ruins of Kunark", "The Scars of Velious", "The Shadows of Luclin", "The Planes of Power", "The Legacy of Ykesha",
  "Lost Dungeons of Norrath", "Gates of Discord", "Omens of War", "Dragons of Norrath", "Depths of Darkhollow", "Prophecy of Ro",
  "The Serpent's Spine", "The Buried Sea", "Secrets of Faydwer", "Seeds of Destruction", "Underfoot", "House of Thule",
  "Veil of Alaris", "Rain of Fear", "Call of the Forsaken", "The Darkened Sea", "The Broken Mirror", "Empires of Kunark",
  "Ring of Scale", "The Burning Lands", "Torment of Velious", "Claws of Veeshan", "Terror of Luclin", "Night of Shadows",
  "Laurion's Song", "The Outer Brood", "Shattering of Ro", "Favors of Fortune",
];
const TUTORIAL = "Tutorial"; // the tutorial zone belongs to no expansion
const RANDOM_LOOT = ["frostreaver", "mischief", "teek"];
const RARE = 1;
const RAID = 2;

const mobKey = (name) => name.trim().toLowerCase().replace(/^(the|an|a) /, "");
const bareZone = (name) => name.trim().toLowerCase().replace(/^the /, "");

function expansionOf(zone) {
  if (/gloomingdeep/i.test(zone)) return TUTORIAL;
  return EXPANSIONS[(ZONE_EXPANSION[bareZone(zone)] || 0) - 1] || null;
}

const topLevel = (text) => Number((text.match(/\d+/g) || ["0"]).pop());
const range = (lo, hi, dash) => lo === hi ? String(hi) : `${lo}${dash}${hi}`;

/**
 * The base list with the new mobs added. levels: {m, z, t, lo, hi, n} (n players); drops: lower case mob -> its items on random loot
 * servers; locked and blocked: raid boss names (lower case). A mob goes into the bucket of its expansion it shares the most items with
 * (common ones don't count), or into the ones with no known bucket. Null when there is nothing to add.
 */
export function addConned(base, levels, drops, locked, blocked) {
  const list = structuredClone(base);
  const known = new Set(list.buckets.flatMap((b) => b.m.map((m) => mobKey(m[0]))));
  const mobs = new Map();
  for (const r of levels) {
    const name = r.m.trim();
    const lower = name.toLowerCase();
    if (known.has(mobKey(name))) continue;
    // A raid level /con is also what a raid zone's ordinary mobs give, so only known raid bosses go on that side.
    const boss = (MOB_EXPANSION[lower] !== undefined || locked.has(lower)) && !blocked.has(lower);
    const kind = (r.t & RAID) && boss ? "raid" : r.t & RARE ? "rare" : null;
    const x = kind && expansionOf(r.z);
    if (!x) continue;
    const had = mobs.get(mobKey(name));
    if (had && had.zone.toLowerCase() === r.z.toLowerCase()) {
      had.lo = Math.min(had.lo, r.lo);
      had.hi = Math.max(had.hi, r.hi);
      had.n += r.n;
      if (kind === "raid") had.kind = kind;
    } else if (!had || r.n > had.n) {
      mobs.set(mobKey(name), { name, zone: r.z, kind, x, lo: r.lo, hi: r.hi, n: r.n });
    }
  }

  if (mobs.size === 0) return null;
  const common = new Set(list.buckets.flatMap((b) => b.c));
  // Matched against the base's own items, so the result doesn't depend on the order the mobs are added in.
  const own = new Map(list.buckets.filter((b) => b.n).map((b) => [b, new Set(b.i)]));
  for (const mob of [...mobs.values()].sort((a, b) => (a.name < b.name ? -1 : 1))) {
    const items = [...new Set(drops.get(mob.name.toLowerCase()) || [])].sort();
    const match = [...own].filter(([b]) => b.x === mob.x && b.k === mob.kind)
      .map(([b, set]) => ({ b, n: items.filter((i) => set.has(i)).length })).filter((s) => s.n > 0).sort((a, b) => b.n - a.n);
    let bucket = match.length > 0 && (match.length === 1 || match[0].n > match[1].n) ? match[0].b : null;
    const row = [mob.name, mob.hi > 0 ? range(mob.lo, mob.hi, "-") : "", 0];
    if (bucket) {
      for (const i of items) {
        if (!bucket.i.includes(i) && !bucket.c.includes(i)) bucket[common.has(i) ? "c" : "i"].push(i);
      }
      bucket.i.sort();
      bucket.c.sort();
      if (mob.kind === "rare" && mob.hi > 0) {
        const ends = bucket.n.split("–").map(Number); // the bucket's name is its level range
        bucket.n = range(Math.min(ends[0], mob.lo), Math.max(ends[ends.length - 1], mob.hi), "–");
      }
    } else {
      bucket = list.buckets.find((b) => b.x === mob.x && b.k === mob.kind && !b.n);
      if (!bucket) {
        bucket = { x: mob.x, k: mob.kind, n: "", m: [], i: [], c: [] };
        const at = list.buckets.findLastIndex((b) => b.x === mob.x && (b.k === mob.kind || mob.kind === "rare"));
        if (at >= 0) list.buckets.splice(at + 1, 0, bucket);
        else list.buckets.push(bucket);
      }
      row.push(items.filter((i) => !common.has(i)), items.filter((i) => common.has(i)));
    }
    bucket.m.push(row);
    bucket.m.sort((a, b) => topLevel(b[1]) - topLevel(a[1]) || b[2] - a[2]);
  }

  return list;
}

/** Once a day: builds the list and puts it in KV when it changed. */
export async function buildLootBuckets(env, now = new Date()) {
  const ok = "contributor NOT IN (SELECT id FROM installs WHERE blocked = 1)";
  const [levels, locks, blocks] = (await env.DB.batch([
    env.DB.prepare(`SELECT mob AS m, zone AS z, type AS t, MIN(lo) AS lo, MAX(hi) AS hi, COUNT(*) AS n FROM mob_levels WHERE (type & ${RARE | RAID}) != 0 AND ${ok} GROUP BY mob, zone, type`),
    env.DB.prepare("SELECT mob FROM raid_boss_locked"),
    env.DB.prepare("SELECT mob FROM raid_boss_blocked WHERE zone = ''"),
  ])).map((r) => r.results || []);
  const names = (rows) => new Set(rows.map((r) => r.mob.toLowerCase()));
  const known = new Set(BASE.buckets.flatMap((b) => b.m.map((m) => mobKey(m[0]))));
  const pairs = [...new Map(levels.filter((r) => !known.has(mobKey(r.m))).map((r) => [`${r.m}|${r.z}`.toLowerCase(), r])).values()];
  const drops = new Map();
  for (let i = 0; i < pairs.length; i += 25) {
    // The key's whole start (server, kind, zone, mob) is given, so each mob reads only its own rows.
    const statements = pairs.slice(i, i + 25).flatMap((p) => RANDOM_LOOT.map((s) =>
      env.DB.prepare("SELECT mob, item FROM totals WHERE server = ? AND kind = 1 AND zone = ? AND mob = ?").bind(s, p.z, p.m)));
    for (const { results } of await env.DB.batch(statements)) {
      for (const r of results || []) {
        const key = r.mob.toLowerCase();
        if (!drops.has(key)) drops.set(key, []);
        drops.get(key).push(r.item);
      }
    }
  }

  const list = addConned(BASE, levels, drops, names(locks), names(blocks)) || structuredClone(BASE);
  const had = await env.FILES.getWithMetadata("lootbuckets", "json");
  if (had.value && JSON.stringify(had.value.buckets) === JSON.stringify(list.buckets)) return false;
  // The day's number is above the base's (yyyymmdd and two digits), so apps fetch it, and a newer app's own list is above older days'.
  const day = Number(now.toISOString().slice(0, 10).replaceAll("-", "")) * 100 + 90;
  list.version = Math.max(day, BASE.version + 1, (Number(had.metadata && had.metadata.version) || 0) + 1);
  await env.FILES.put("lootbuckets", JSON.stringify(list), { metadata: { version: list.version } });
  return true;
}
