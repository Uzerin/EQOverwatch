// The loot buckets of random loot servers. The app's own list (src/EQOverwatch.Core/Loot/LootBuckets.json, bundled here) is the base; once a
// day what its mobs are known to drop on any server is added to it, and the rare mobs and raid bosses players have conned since, and the
// result is kept in KV ("lootbuckets", with its version as metadata) for GET /v1/lootbuckets.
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
const MANY_MOBS = 6; // an item this many mobs drop is a common one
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

const TIME_ZONES = ["prison of the forsaken", "plane of time"]; // both parts of the Plane of Time
// Moved to other buckets by the July 15, 2026 patch: placed only by what random loot servers drop since.
const MOVED = new Set(["grummus", "vhaksiz the shade", "salczek the fleshgrinder", "maareq the prophet", "acolyte of affliction"]);
// Items of many mobs by their kind: crafting parts, spells, gems, and what only today's servers drop.
const COMMON = new RegExp("Parchment|Papyrus|Vellum|Spell Scroll|Glyphed Rune Word|Powder|\\bMeat\\b|Pattern$|Mold$|Medallion|Planar Essence|" +
  "Crystallized Sulfur|^(Spell|Song|Tome)[: ]|^Rune of |^Words of |Grimoire|Gem Dusted Rune|Gemmed Rune|Embossed Rune|Gilded Rune|Ornament$|" +
  "Defiant |Nihilite|Luclinite|Waning Crescent|Etched Bloodstone|Choresine|Muscimol|(Extract|Venom| Ore)$|^Crushed |^Bronze |^Essence of |" +
  "^(Blue |Black |Raw |Uncut |Fire |Star )?(Diamond|Jacinth|Ruby|Sapphire|Peridot|Emerald|Opal|Pearl|Topaz|Jasper|Hematite)$");

/** A list mob's name without the version after it: "Innoruuk (Plane of Time)" -> ["Innoruuk", "Plane of Time"]. */
function nameOf(mob) {
  const at = mob.indexOf(" (");
  return at < 0 ? [mob, ""] : [mob.slice(0, at), mob.slice(at + 2, -1)];
}

/**
 * The base list with what its mobs are known to drop on any server. rows: {m, z, i}, an item (i) a mob (m) dropped in a zone (z); many: lower
 * case items that many mobs drop, listed with the common ones. Only drops from a zone of the mob's own expansion count, and a mob with
 * another version in the same zone gets nothing, as nobody can tell whose they are. A mob with no known bucket goes into the one whose
 * items it clearly drops.
 */
export function addKnown(base, rows, many) {
  const list = structuredClone(base);
  const drops = new Map();
  for (const r of rows) {
    const key = mobKey(r.m);
    if (!drops.has(key)) drops.set(key, []);
    drops.get(key).push([bareZone(r.z), expansionOf(r.z), r.i]);
  }

  const versions = new Map();
  for (const b of list.buckets) {
    for (const [mob] of b.m) {
      const [name, version] = nameOf(mob);
      if (version) versions.set(mobKey(name), [...(versions.get(mobKey(name)) || []), version]);
    }
  }

  const common = new Set(list.buckets.flatMap((b) => b.c));
  const listed = new Set(list.buckets.flatMap((b) => b.i));
  const isCommon = (i) => common.has(i) || (!listed.has(i) && (COMMON.test(i) || many.has(i.toLowerCase())));
  const known = (b, mob) => {
    const [name, version] = nameOf(mob);
    const others = versions.get(mobKey(name)) || [];
    if (others.some((v) => v !== "Plane of Time")) return [];
    const time = version === "Plane of Time";
    return [...new Set((drops.get(mobKey(name)) || [])
      .filter(([z, x]) => x === b.x && (others.length === 0 || TIME_ZONES.includes(z) === time)).map(([, , i]) => i))];
  };
  const add = (b, items) => {
    for (const i of items) {
      if (!b.i.includes(i) && !b.c.includes(i)) b[isCommon(i) ? "c" : "i"].push(i);
    }
    b.i.sort();
    b.c.sort();
  };

  for (const b of list.buckets.filter((x) => x.n)) {
    for (const [mob] of b.m) add(b, known(b, mob));
  }

  const own = new Map(list.buckets.filter((b) => b.n).map((b) => [b, new Set(b.i)]));
  for (const none of list.buckets.filter((b) => !b.n)) {
    none.m = none.m.filter((row) => {
      const items = [...new Set([...(row[3] || []), ...(row[4] || []), ...known(none, row[0])])].sort();
      const bucket = MOVED.has(mobKey(row[0])) ? null : clearBucket(own, none.x, none.k, row[1], items.filter((i) => !isCommon(i)));
      if (!bucket) {
        row[3] = items.filter((i) => !isCommon(i));
        row[4] = items.filter(isCommon);
        return true;
      }

      add(bucket, items);
      bucket.m.push(row.slice(0, 3));
      bucket.m.sort((a, b) => topLevel(b[1]) - topLevel(a[1]) || b[2] - a[2]);
      return false;
    });
  }

  list.buckets = list.buckets.filter((b) => b.m.length > 0);
  return list;
}

/** The bucket a mob clearly belongs to: at least three of its items, twice as many as any other has, and for a rare mob about its level. */
function clearBucket(own, expansion, kind, level, items) {
  const levels = (level.match(/\d+/g) || []).map(Number);
  const match = [...own].filter(([b]) => b.x === expansion && b.k === kind)
    .map(([b, set]) => ({ b, n: items.filter((i) => set.has(i)).length })).sort((a, b) => b.n - a.n);
  if (!match.length || match[0].n < 3 || (match[1] && match[0].n < 2 * match[1].n)) return null;
  if (kind === "rare") {
    const ends = match[0].b.n.split("–").map(Number);
    if (!levels.length || Math.max(...levels) < ends[0] - 3 || Math.min(...levels) > ends[ends.length - 1] + 3) return null;
  }

  return match[0].b;
}

/**
 * The base list with the new mobs added. levels: {m, z, t, lo, hi, n} (n players); drops: lower case mob -> its items on random loot
 * servers; locked and blocked: raid boss names (lower case); everywhere and many: lower case mob|zone -> its items on any server, and the
 * items many mobs drop. A mob goes into the bucket of its expansion it shares the most items with
 * (common ones don't count), or into the ones with no known bucket. Null when there is nothing to add.
 */
export function addConned(base, levels, drops, locked, blocked, everywhere = new Map(), many = new Set()) {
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
  const commons = new Set(list.buckets.flatMap((b) => b.c));
  const listed = new Set(list.buckets.flatMap((b) => b.i));
  const common = { has: (i) => commons.has(i) || (!listed.has(i) && (COMMON.test(i) || many.has(i.toLowerCase()))) };
  // Matched against the base's own items, so the result doesn't depend on the order the mobs are added in.
  const own = new Map(list.buckets.filter((b) => b.n).map((b) => [b, new Set(b.i)]));
  for (const mob of [...mobs.values()].sort((a, b) => (a.name < b.name ? -1 : 1))) {
    const seen = drops.get(mob.name.toLowerCase()) || [];
    const match = [...own].filter(([b]) => b.x === mob.x && b.k === mob.kind)
      .map(([b, set]) => ({ b, n: seen.filter((i) => set.has(i)).length })).filter((s) => s.n > 0).sort((a, b) => b.n - a.n);
    let bucket = match.length > 0 && (match.length === 1 || match[0].n > match[1].n) ? match[0].b : null;
    const row = [mob.name, mob.hi > 0 ? range(mob.lo, mob.hi, "-") : "", 0];
    const items = [...new Set([...seen, ...(everywhere.get(`${mob.name}|${mob.zone}`.toLowerCase()) || [])])].sort();
    if (match.length === 0 && !MOVED.has(mobKey(mob.name))) bucket = clearBucket(own, mob.x, mob.kind, row[1], items.filter((i) => !common.has(i)));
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
export async function buildLootBuckets(env, servers, now = new Date()) {
  const ok = "contributor NOT IN (SELECT id FROM installs WHERE blocked = 1)";
  const [levels, locks, blocks] = (await env.DB.batch([
    env.DB.prepare(`SELECT mob AS m, zone AS z, type AS t, MIN(lo) AS lo, MAX(hi) AS hi, COUNT(*) AS n FROM mob_levels WHERE (type & ${RARE | RAID}) != 0 AND ${ok} GROUP BY mob, zone, type`),
    env.DB.prepare("SELECT mob FROM raid_boss_locked"),
    env.DB.prepare("SELECT mob FROM raid_boss_blocked WHERE zone = ''"),
  ])).map((r) => r.results || []);
  const names = (rows) => new Set(rows.map((r) => r.mob.toLowerCase()));
  const known = new Set(BASE.buckets.flatMap((b) => b.m.map((m) => mobKey(m[0]))));
  const conned = new Set(levels.filter((r) => !known.has(mobKey(r.m))).map((r) => `${r.m}|${r.z}`.toLowerCase()));
  const wanted = JSON.stringify([...new Set([...BASE.buckets.flatMap((b) => b.m.map((m) => nameOf(m[0])[0])), ...levels.map((r) => r.m)])]);
  const many = new Set(((await env.DB.prepare(`SELECT item FROM totals WHERE kind = 1 GROUP BY item HAVING COUNT(DISTINCT mob) >= ${MANY_MOBS}`).all()).results || [])
    .map((r) => r.item.toLowerCase()));
  const rows = [], drops = new Map(), everywhere = new Map();
  const put = (map, key, item) => map.has(key) ? map.get(key).push(item) : map.set(key, [item]);
  for (const server of servers) {
    const { results } = await env.DB.prepare("SELECT mob AS m, zone AS z, item AS i FROM totals WHERE server = ? AND kind = 1 AND mob IN (SELECT value FROM json_each(?))")
      .bind(server, wanted).all();
    for (const r of results || []) {
      rows.push(r);
      const key = `${r.m}|${r.z}`.toLowerCase();
      if (!conned.has(key)) continue;
      put(everywhere, key, r.i);
      if (RANDOM_LOOT.includes(server)) put(drops, r.m.toLowerCase(), r.i);
    }
  }

  const base = addKnown(BASE, rows, many);
  const list = addConned(base, levels, drops, names(locks), names(blocks), everywhere, many) || base;
  const had = await env.FILES.getWithMetadata("lootbuckets", "json");
  if (had.value && JSON.stringify(had.value.buckets) === JSON.stringify(list.buckets)) return false;
  // The day's number is above the base's (yyyymmdd and two digits), so apps fetch it, and a newer app's own list is above older days'.
  const day = Number(now.toISOString().slice(0, 10).replaceAll("-", "")) * 100 + 90;
  list.version = Math.max(day, BASE.version + 1, (Number(had.metadata && had.metadata.version) || 0) + 1);
  await env.FILES.put("lootbuckets", JSON.stringify(list), { metadata: { version: list.version } });
  return true;
}
