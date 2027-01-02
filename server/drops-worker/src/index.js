// EQ Overwatch shared drops and the anonymous player count.
//
// Shared drops: each install uploads, at most once an hour, the kills and drops it logged since its last upload (gzip JSON: zones,
// mobs, items, kill and drop times; no character names). Uploads go into the events table. Every 6 hours (4, 10, 16, 22 UTC) a merge counts
// every mob's kills and drops with the counted-once rule (a fight several players logged counts once), and writes one merged file per
// server that the app downloads. A take-down or an admin block removes that install's events, and the next merge subtracts them.
// Nothing here stores IP addresses. Character names and guilds are stored only for Server First fights, which a player shares only
// after turning Server First on and being told exactly what it shares, and character names with their items for the phone page, which
// only the holder of that install's private phone key can read.
//
//   GET    /v1/merged/{server}[?have=T]  the merged file (gzip); 304 when it is not newer than T. Headers X-Updated, X-Players,
//                                        X-Last-Merge (when the last merge finished)
//   PUT    /v1/drops/{server}/{id}       upload new kills and drops   (X-Install-Key, X-Kills, X-Drops, X-Replace)  once an hour
//   DELETE /v1/drops/{server}/{id}       take your drops down          (X-Install-Key)
//   PUT    /v1/leveling/{server}/{id}    upload leveling stretches (gzip JSON, X-Install-Key)  once an hour
//   GET    /v1/leveling/{server}[?skip=id] everyone's leveling per player, zone, 5-level band, solo/group (players numbered, not named)
//   GET    /v1/leveling/all[?skip=id]    the same for every live and TLP server at once, each row with its server (v)
//   DELETE /v1/leveling/{server}/{id}    take your leveling down          (X-Install-Key) (task rewards too)
//   PUT    /v1/tasks/{server}/{id}       upload task rewards: task, zone, level, experience, AA (gzip JSON, X-Install-Key)  once an hour
//   GET    /v1/tasks/all[?skip=id]       everyone's task rewards per server, player, task, zone and level (players numbered, not named)
//   PUT    /v1/hotzones/{server}/{id}    share hot zones seen: { zones: [{ l, z, t, d }] } (level, zone, seen, done; no names; X-Install-Key)
//   GET    /v1/hotzones/all              the hot zones seen lately on every live and TLP server: { zones: [{ v, l, z, t, d }] }
//   PUT    /v1/firsts/{server}/{id}      share raid fights for Server First, WITH names and guilds (X-Install-Key)  up to 200 a day
//   GET    /v1/firsts/{server}[?me=id]   each mob's first kill, open raid targets and class benchmarks
//   PUT    /v1/mobs/{server}/{id}        share mob stats: kills, /con levels by zone, resist counts, vendor purchases, spell eras (no names)  once a day
//   GET    /v1/mobs/{server}             pooled regen/HP, levels and resists (every server) and best kills on this server
//   DELETE /v1/mobs/{server}/{id}        take your mob stats down
//   DELETE /v1/firsts/{server}/{id}      take your Server First fights down (X-Install-Key)
//   PUT    /v1/ranking/{server}/{id}     Server Class Ranking: your own characters' damage on raid boss kills, WITH their names (X-Install-Key)
//   GET    /v1/ranking/{server}[?x=N&me=id] the ranking for expansion N: { x, expansions, classes: [{ c, players, rows }] }
//                                        ("all": every server together; rows carry sv and each class its servers summary)
//   GET    /v1/ranking                   the servers with a ranking
//   DELETE /v1/ranking/{server}/{id}     take your characters out of the ranking (X-Install-Key)
//   PUT    /v1/marks/{id}                the mobs an install ticked as raid bosses (names only, every server) (X-Install-Key)
//   GET    /v1/marks[?me=id]             how many installs ticked each mob: { mobs: [{ m, n, me }] }
//   DELETE /v1/marks/{id}                take your ticks off (X-Install-Key)
//   PUT    /v1/timers/{id}               raid boss spell recast gaps seen by an install (no names) (X-Install-Key)
//   GET    /v1/timers                    each raid boss spell that comes back at a steady interval: { timers: [{ m, s, r, c, f, n }] }
//   DELETE /v1/timers/{id}               take your gaps off (X-Install-Key)
//   PUT    /v1/bonuses/{server}/{id}     share Resource Hunter zone bonuses your logs showed: { bonuses: [{ d, z, b }] } (X-Install-Key)
//   GET    /v1/bonuses/{server}?day=D    today's zone bonuses: { day, zones: [{ z, b, n }] } (n: installs that reported it)
//   GET    /v1/bonuses/{server}?top=1    the phone page's XP/AA zones at the level cap (players' reports plus the tracking website)
//   PUT    /v1/bonus-sizes/{server}/{id} share measured bonus sizes: { sizes: [{ d, z, k, s }] } (k: xp/aa/coin, s: percent) (X-Install-Key)
//   GET    /v1/bonus-sizes/{server}?day=D   every zone's median size that day: { day, sizes: [{ z, k, m, n }] }
//   GET    /v1/bonus-sizes/{server}?zone=Z  a zone's median size per day: { zone, sizes: [{ d, k, m, n }] }
//   PUT    /v1/gates/{server}/{id}       your characters' Gate totals on the server: { g, c } (completed casts incl. collapses, collapses; no names)
//   GET    /v1/gates/{server}            everyone's Gate totals: { g, c, n } (n: installs)
//   PUT    /v1/plat/{server}/{id}        your best plat per hour in each zone outside raids: { zones: [{ z, r, h }] } (no names)
//   GET    /v1/plat/{server}             the highest plat per hour anyone shared for each zone: { zones: [{ z, r }] }
//   GET    /v1/itemfocus?name=N | ?id=I  an item's focus effects { items: [{ id, name, foci: [{ s, n }] }] } (s: spell id, n: spell
//                                        name), looked up once from the item source (ITEM_SOURCE) and remembered for everyone
//   PUT    /v1/hooks/{key}               register a Discord webhook behind a raid key: { id, kind, url } (X-Install-Key); the owner only
//   DELETE /v1/hooks/{key}?id=I          forget it (X-Install-Key)
//   POST   /v1/hooks/{key}/post          a post for that key's webhook (JSON, or multipart "payload" + "image" for a kill picture); the
//                                        worker writes the message and posts each event once however many raiders send it
//   *      /v1/dkp/...                   Guild DKP, behind a guild's invite code and the key an app gets by joining (see dkp.js)
//   GET    /items                        the phone page: search shared drops, and your own items with your private phone link
//   GET    /v1/items                     the servers with shared drops { servers: [...] }
//   GET    /v1/items/{server}?q=T        drops of the first 50 items whose name contains T: { rows: [{ i, m, z, d, k }] } (d drops in k kills)
//   PUT    /v1/notmobs/{server}/{id}     { h: [sha256 of lower-case names] } players and pets the app saw (X-Install-Key)
//   GET    /v1/stats/{server}            the phone page header: { p, k, d, i, u } players, kills, drops, items, updated
//   GET    /v1/zones/{server}            zones with shared kills: { zones: [{ z, n }] } (n mobs)
//   GET    /v1/mobsearch/{server}?q=T&z=Z mobs whose name contains T (or every mob in zone Z): { rows: [{ m, z, k }] }
//   GET    /v1/mobdrops/{server}?m=M&z=Z a mob's drops and stats: { k, rows: [{ i, d }], lo, hi, hp, r, resists: [{ t, l, x }] }
//   GET    /v1/raids/{server}            Server First for the phone page: { raids: [{ m, t, g, v }] } (winning guild only, no names)
//   PUT    /v1/phone/{id}                your characters' items for the phone page (gzip JSON; X-Install-Key, X-Phone-Key)
//   GET    /v1/phone                     those items (gzip JSON), for the holder of the phone key (X-Phone-Key)
//   DELETE /v1/phone/{id}                take them down (X-Install-Key)
//   POST   /v1/ids                       { anonymous, named, count }: puts an install's anonymous data and player count under its anonymous id
//                                        (X-Install-Key: the anonymous id's key, X-Named-Key: the named id's); what was linked is not kept
//   POST   /v1/ping                      { id, version, servers? }: counts this install as active today (and on those servers)
//   GET    /v1/stats                     public player counts
//   GET    /v1/sharing                   per server: players who ever shared drops, kills, drops, items; and for all servers
//   GET    /v1/admin/stats               the same with the versions in use        (Authorization: Bearer ADMIN_KEY)
//   DELETE /v1/admin/{server}/{id}       take an install's drops down and block it (Authorization: Bearer ADMIN_KEY)
//   POST   /v1/admin/unblock/{id}        unblock an install                        (Authorization: Bearer ADMIN_KEY)
//   GET    /v1/marks/blocked             mobs that aren't raid bosses, and ones that always are: { blocked: [{ m, z }], locked: [{ m, z }] } (apps read it once a day)
//   GET    /v1/admin/marks               every marked mob with installs, ranking zones and blocks (Authorization: Bearer ADMIN_KEY)
//   POST   /v1/admin/blocked             { m, z, note }: block a mob (z empty: every zone)  (Authorization: Bearer ADMIN_KEY)
//   DELETE /v1/admin/blocked             { m, z }: unblock it                               (Authorization: Bearer ADMIN_KEY)
//   POST   /v1/admin/locked              { m, z, note }: always a raid boss (z empty: every zone) (Authorization: Bearer ADMIN_KEY)
//   DELETE /v1/admin/locked              { m, z }: unlock it                                (Authorization: Bearer ADMIN_KEY)

import { PHONE_PAGE } from "./phone.js";
import { ICON_PNG_BASE64 } from "./icon.js";
import { MOB_EXPANSION, ZONE_EXPANSION } from "./expansions.js";
import { ZONE_TWINS, cleanZone, fightZone, isNewerName, isSafeZone, levelsSay, onlyZoneOf, splitVisits, twinMobs, zoneForLevel, zoneForRange, zoneTwin } from "./zones.js";
import { buildLootBuckets } from "./buckets.js";
import { dkp } from "./dkp.js";

const MAX_BYTES = 5 * 1024 * 1024;
const MAX_UNPACKED = 64 * 1024 * 1024;
const MAX_EVENTS = 3_000_000;
const MIN_SECONDS_BETWEEN_UPLOADS = 25 * 3600; // once per Pacific calendar day (a new day allows the next upload at once)
// Drops and leveling only send what is new, so they may go in every hourly sync (a little under an hour, for clock drift).
const MIN_SECONDS_BETWEEN_SYNC_UPLOADS = 50 * 60;

/** The Pacific calendar day ("2026-11-29") a unix time falls on: daily uploads are once per Pacific day. */
function pacificDay(unix) {
  return new Intl.DateTimeFormat("en-CA", { timeZone: "America/Los_Angeles", year: "numeric", month: "2-digit", day: "2-digit" })
    .format(unix * 1000);
}

const WEEK_SECONDS = 7 * 86400;
const FIRST_MONDAY = 345600; // Monday, January 5, 1970 (weeks are numbered from it)
const weekStarts = new Map();

/** When a numbered week starts: its Monday at midnight Pacific (7 or 8 hours after midnight UTC). */
function weekStart(week) {
  let start = weekStarts.get(week);
  if (start === undefined) {
    const monday = FIRST_MONDAY + week * WEEK_SECONDS;
    start = monday + (pacificDay(monday + 7 * 3600) === day(monday) ? 7 : 8) * 3600;
    weekStarts.set(week, start);
  }

  return start;
}

/** The number of the week (Monday to Sunday, Pacific) a unix time is in. */
function weekOf(unix) {
  const week = Math.floor((unix - FIRST_MONDAY) / WEEK_SECONDS);
  return unix < weekStart(week) ? week - 1 : week;
}

/** Seconds from a unix time to the next Pacific midnight (an upload refused today can come then). */
function secondsToPacificMidnight(unix) {
  const today = pacificDay(unix);
  let t = unix;
  for (const step of [3600, 60, 1]) {
    while (pacificDay(t + step) === today) t += step;
  }

  return t + 1 - unix;
}
const MAX_NEW_INSTALLS_PER_DAY = 500;
const MAX_NEW_PINGS_PER_DAY = 20_000;
const KILL_BACKING_SECONDS = 1800; // a drop counts only when the same upload has a kill of that mob up to 30 minutes before it (a corpse lasts 30 minutes)
const BUNCH_SECONDS = 5; // lines of the same kill or drop closer than this are one event, counted once across players
const ID = /^[A-Za-z0-9_-]{16,40}$/;
const SERVER = /^[a-z0-9_-]{2,32}$/;
// The EverQuest live and TLP servers by their log names (eqlog_<Character>_<server>.txt). Only these share drops: Test, Beta and
// other games' servers (such as EverQuest Legends) are refused, so their loot never joins the pooled tables.
const DROP_SERVERS = new Set(["agnarr", "antonius", "aradune", "bertox", "bristle", "cazic", "drinal", "erollisi", "fangbreaker",
  "firiona", "frostreaver", "lethar", "luclin", "mischief", "oakwynd", "povar", "rathe", "teek", "tormax", "tunare", "vaniki", "vox",
  "xegony", "yelinak", "zek"]);
// Servers whose loot rules differ (TLPs with a loot bonus, Resource Hunter loot zones, or random, personal or doubled loot; the app's
// TlpServers rules). The Community counts, raids and benchmarks show them one by one, and every other server together as "others".
const SPECIAL_LOOT = new Set(["fangbreaker", "frostreaver", "lethar", "mischief", "oakwynd", "teek", "vaniki"]);
const POOLED = "others";

const RANDOM_POOL = "random"; // the random loot servers together

/** The servers a choice stands for on the raid pages: "others" is every server without loot rules of its own. */
function serverSet(server) {
  return server === POOLED ? [...DROP_SERVERS].filter((s) => !SPECIAL_LOOT.has(s)) : server === RANDOM_POOL ? [...RANDOM_LOOT] : [server];
}

// Drop tables (the app's DropServers.Kind has the same groups): normal loot servers are one entry, random loot servers another. A server
// with its own rates drops the same things as the normal ones, so it lists what they have seen, with only its own counts. The random loot
// servers list what every server has seen, also with only their own counts; what only they have seen stays out of the others' tables.
const RANDOM_LOOT = new Set(["frostreaver", "mischief", "teek"]);
const OWN_RATES = new Set(["fangbreaker", "lethar", "vaniki"]);

function knownServer(server) {
  return DROP_SERVERS.has(server) || server === POOLED || server === RANDOM_POOL;
}

/** The drop table a server is shown with. */
function tableKey(server) {
  return server === RANDOM_POOL || RANDOM_LOOT.has(server) ? RANDOM_POOL : OWN_RATES.has(server) ? server : POOLED;
}

/** The servers whose kills and drops are counted in this server's drop table. */
function countedSet(server) {
  const key = tableKey(server);
  return key === RANDOM_POOL ? [...RANDOM_LOOT] : key === POOLED ? [...DROP_SERVERS].filter((s) => !RANDOM_LOOT.has(s) && !OWN_RATES.has(s)) : [key];
}

/** The servers whose drops are listed in this server's drop table. */
function tableSet(server) {
  return tableKey(server) === RANDOM_POOL ? [...DROP_SERVERS] : [...DROP_SERVERS].filter((s) => !RANDOM_LOOT.has(s));
}

/** SQL sum over tableSet(server) of what counts in its table. The names are from the fixed lists. */
function tableSum(server) {
  return `SUM(CASE WHEN server IN (${countedSet(server).map((s) => `'${s}'`).join(",")}) THEN count ELSE 0 END)`;
}

function inList(list) {
  return `(${list.map(() => "?").join(", ")})`;
}
const KEY = /^[A-Za-z0-9_-]{32,64}$/;
const VERSION = /^[0-9A-Za-z.+-]{1,24}$/;
const FORMAT = "EQOverwatchDrops";
const LEVELING_FORMAT = "EQOverwatchLeveling";
const MAX_STRETCHES = 20_000;
const LEVELING_OLDEST = 915148800; // Jan 1, 1999: leveling is kept for good, this only drops bad times
const BAND = 5;
const MERGED_FORMAT = "EQOverwatchDropsMerged";
const HOOK_KEY = /^OW[KLU]-[2-9A-HJ-NP-Z]{4}-[2-9A-HJ-NP-Z]{4}$/;
const WEBHOOK = /^https:\/\/(?:ptb\.|canary\.)?discord(?:app)?\.com\/api\/webhooks\/\d{5,25}\/[A-Za-z0-9_-]{20,100}$/;
const HOOK_KINDS = { K: "kills", L: "loot", U: "unlooted" };
const HOOK_TYPES = { kill: "kills", loot: "loot", unlooted: "unlooted", reminder: "unlooted" };
const HOOK_SAME_SECONDS = { kill: 180, loot: 120, unlooted: 600, reminder: 600 };
const HOOK_POSTS_PER_HOUR = 120;
const MAX_IMAGE = 8 * 1024 * 1024;
const RAID_ROOM = /^[0-9a-f]{40}$/;
const RAID_MEMBER = /^[0-9a-f]{32}$/;
const RAID_SEALED = /^[A-Za-z0-9+/=]{40,400}$/;
const RAID_KEEP_SECONDS = 86400;
const RAID_SEEN_SECONDS = 600;
const RAID_MAX_REPORT = 3 * 1024 * 1024; // base64 text
const RAID_REPORTS_PER_DAY = 600;
const RAID_MAX_MEMBERS = 120;
const RAID_MAX_FETCH = 80;

/** A short, plain reason for an unexpected server error, safe to show in the app. */
function reasonFor(message) {
  const m = message.toLowerCase();
  if (m.includes("too many api requests") || m.includes("subrequest")) return "the upload needed too many database steps";
  if (m.includes("memory")) return "the upload was too big to work through";
  if (m.includes("d1_error") || m.includes("sqlite") || m.includes("d1")) return "a database error";
  if (m.includes("timeout") || m.includes("timed out")) return "the server took too long";
  return "unexpected error";
}

/** The server's own error text for the app's error report: no ids, keys, paths or numbers that could name anything. */
function errorDetail(message) {
  return message.replace(/[0-9a-f]{16,}/gi, "#").replace(/\b\d{5,}\b/g, "#").slice(0, 200);
}

/**
 * Every unexpected server error: the request (method and the first part of the path), the error, the app version from the
 * User-Agent, and how many times. When the database itself is failing it goes to KV instead. Kept 30 days.
 */
async function recordServerError(env, request, path, message) {
  const now = Math.floor(Date.now() / 1000);
  const agent = request.headers.get("User-Agent") || "";
  const version = (agent.match(/\/v?(\d+\.\d+\.\d+)/) || [])[1] || (agent ? agent.slice(0, 30) : "?");
  const detail = errorDetail(message);
  try {
    await env.DB.batch([
      env.DB.prepare("DELETE FROM server_errors WHERE last < ?").bind(now - 30 * 86400),
      env.DB.prepare("INSERT INTO server_errors (method, path, version, message, first, last, count) VALUES (?, ?, ?, ?, ?, ?, 1) " +
        "ON CONFLICT(method, path, version, message) DO UPDATE SET count = count + 1, last = excluded.last")
        .bind(request.method, path, version, detail, now, now),
    ]);
  } catch (err) {
    const why = String((err && err.message) || err).slice(0, 200);
    await env.FILES.put(`server-errors/${now}-${Math.random().toString(36).slice(2, 8)}`,
      JSON.stringify({ t: now, method: request.method, path, version, message: detail, saving: why }), { expirationTtl: 30 * 86400 }).catch(() => {});
  }
}

const EVENT_COUNTS_KEY = "state/event-counts";
const EVENT_COUNTS_SLICE = 400000; // rowids per step (rowids have gaps: about 170,000 rows, well under a second of database time)
const EVENT_COUNTS_REBUILD = 24 * 3600; // counted again from the start once a day, so removed events drop out

/** Every 10 minutes: the event counts get a slice, or else the mob stats files are worked out again when they are getting old. */
async function backgroundStep(env) {
  if (await eventCountsStep(env)) return;
  const built = await env.FILES.get("mobs/_built").catch(() => null);
  if (!built || Date.now() / 1000 - Number(built) > MOBS_CACHE_SECONDS - 3600) {
    await buildAllMobs(env);
  }
}

/**
 * Kills (kind 0, drop servers, blocked installs left out) by hour of the week and by week, kept in KV. New events are added by rowid
 * each run; once a day a fresh count is built a slice per run and replaces the kept one when it is through. True when it did a slice.
 */
async function eventCountsStep(env) {
  const now = Math.floor(Date.now() / 1000);
  const state = (await env.FILES.get(EVENT_COUNTS_KEY, "json").catch(() => null)) || { cells: null, weeks: {}, upto: 0, builtAt: 0, next: null };
  const top = (await env.DB.prepare("SELECT MAX(rowid) AS m FROM events").first())?.m || 0;
  // Counts from before weeks were Pacific are worked out again at once (and kept until the new ones are through).
  if (state.next && !state.next.pacific) state.next = null;
  if (!state.next && (!state.cells || !state.pacific || now - state.builtAt > EVENT_COUNTS_REBUILD)) {
    state.next = { cells: new Array(168).fill(0), weeks: {}, upto: 0, started: now, pacific: true };
  }

  const target = state.next || state;
  const from = target.upto;
  const to = state.next ? Math.min(top, from + EVENT_COUNTS_SLICE) : top;
  if (to > from) {
    const drop = [...DROP_SERVERS];
    const rows = (await env.DB.prepare(
      `SELECT ((t / 86400 + 4) % 7) * 24 + (t % 86400) / 3600 AS h, (t - ${FIRST_MONDAY}) / ${WEEK_SECONDS} AS w, COUNT(*) AS n FROM events ` +
      `WHERE rowid > ? AND rowid <= ? AND kind = 0 AND server IN ${inList(drop)} AND contributor NOT IN (SELECT id FROM installs WHERE blocked = 1) ` +
      `GROUP BY h, w`).bind(from, to, ...drop).all()).results || [];
    target.cells = target.cells || new Array(168).fill(0);
    for (const r of rows) {
      if (r.h >= 0 && r.h < 168) target.cells[r.h] += r.n;
      // The hour and the UTC week say when it was; the week it counts in is the Pacific one.
      const w = weekOf(FIRST_MONDAY + r.w * WEEK_SECONDS + ((r.h + 144) % 168) * 3600);
      target.weeks[w] = (target.weeks[w] || 0) + r.n;
    }
    target.upto = to;
  }

  const slice = Boolean(state.next);
  if (state.next && state.next.upto >= top) {
    Object.assign(state, { cells: state.next.cells, weeks: state.next.weeks, upto: state.next.upto, builtAt: state.next.started, pacific: true, next: null });
  }
  await env.FILES.put(EVENT_COUNTS_KEY, JSON.stringify(state));
  return slice;
}

export default {
  async fetch(request, env, ctx) {
    try {
      return await route(request, env);
    } catch (err) {
      // Logged (path and error, never headers or keys) so the cause shows in the worker's logs, and kept in server_errors with the
      // app version so it can be looked up later; the app shows the reason and reports the request and detail.
      const path = new URL(request.url).pathname.split("/").slice(0, 3).join("/");
      const message = String((err && err.message) || err).slice(0, 300);
      console.error(JSON.stringify({ path, method: request.method, error: message }));
      if (ctx) ctx.waitUntil(recordServerError(env, request, path, message));
      return json({ error: `Something went wrong on the server (${reasonFor(message)}).`, reason: reasonFor(message), detail: errorDetail(message) }, 500);
    }
  },

  // Every 10 minutes. The merge hours (4, 10, 16 and 22 UTC) run the merge; the other hours run only while an old backlog is being
  // caught up (until a merge first gets all the way through), then they stop at once.
  async scheduled(event, env, ctx) {
    ctx.waitUntil(recordSiteBonuses(env));
    ctx.waitUntil(updateMinVersion(env).catch((err) => console.error("oldest version failed", String(err && err.stack || err))));
    ctx.waitUntil(weeklyPost(env, event.scheduledTime).catch((err) => console.error("weekly post failed", String(err && err.stack || err))));
    // Mondays at 17:00 UTC (one run): fresh table statistics, so the database keeps picking the cheap way to run each query.
    const at = new Date(event.scheduledTime);
    if (at.getUTCDay() === 1 && at.getUTCHours() === 17 && at.getUTCMinutes() < 10) {
      ctx.waitUntil(env.DB.prepare("PRAGMA optimize").run().catch((err) => console.error("optimize failed", String(err && err.stack || err))));
    }
    // Once a day: known drops, and rare mobs and raid bosses conned since, are added to the loot buckets.
    if (at.getUTCHours() === 9 && at.getUTCMinutes() < 10) {
      ctx.waitUntil(buildLootBuckets(env, [...DROP_SERVERS], at).catch((err) => console.error("loot buckets failed", String(err && err.stack || err))));
    }

    // The counts first, then one small piece of the heavy shared work, never both at once: together they overloaded the database and
    // each kept the other from getting through.
    ctx.waitUntil((async () => {
      await countUploads(env, at).catch((err) => console.error("counting failed", String(err && err.stack || err)));
      await backgroundStep(env).catch((err) => console.error("background step failed", String(err && err.stack || err)));
    })());
  },
};

async function countUploads(env, at) {
  if (at.getUTCHours() % 6 !== 4) {
    const caught = await env.DB.prepare("SELECT value FROM meta WHERE key = 'caught_up'").first();
    if (caught) {
      // Between merges, new uploads are still counted every 10 minutes (search, Mobs and Zones read these counts), so nothing
      // waits hours in a backlog; the app's merged files are still written at the merge hours. One small read when nothing waits.
      const waiting = await env.DB.prepare("SELECT 1 AS x FROM dirty LIMIT 1").first();
      if (waiting) await recount(env, Date.now() + 25_000);
      return;
    }
  }

  await merge(env, Date.now() + 25_000);
}

const MIN_VERSION_KEY = "state/min-version";
const SHARED_MINORS = 3; // the newest three minor versions may share: with 1.33 out, 1.31 and newer
const OPEN_TO_ALL = new Set(["ping", "ids", "errors", "community", "sharing", "stats", "phone", "itemfocus", "hooks", "raidlink", "dkp", "admin"]);
let minVersion = { value: null, until: 0 };

/**
 * Shared data is only for the app's newest three minor versions, so old counting mistakes stay out of it. The app says its version in the
 * User-Agent; versions before 1.26 say none and are too old. Browsers (the phone pages), deleting your own data, the counts, error
 * reports, Raid Link and Discord posts work for every version. Until the oldest allowed version is known, nothing is refused.
 */
async function tooOld(request, env, parts) {
  const agent = request.headers.get("User-Agent") || "";
  if (!/^EQOverwatch/i.test(agent) || request.method === "DELETE") return null;
  if (OPEN_TO_ALL.has(parts[1]) && !(parts[1] === "stats" && parts.length > 2)) return null;
  const now = Date.now();
  if (now > minVersion.until) {
    const kept = await env.FILES.get(MIN_VERSION_KEY, "json").catch(() => null);
    minVersion = { value: kept?.min || minVersion.value, until: now + 300_000 };
  }

  const min = minVersion.value;
  if (!min) return null;
  const have = /^EQOverwatch[^/]*\/v?(\d+)\.(\d+)\./i.exec(agent);
  const [major, minor] = min.split(".").map(Number);
  if (have && (Number(have[1]) > major || (Number(have[1]) === major && Number(have[2]) >= minor))) return null;
  return json({ error: `${OUTDATED_TEXT} (${min} or newer).`, minVersion: min }, 403);
}

const OUTDATED_TEXT = "Update EQ Overwatch to keep sharing";

/** The oldest of the newest three minor versions ("1.31") in a list of releases, or "" when there are fewer. */
function oldestAllowed(list) {
  const minors = new Set();
  for (const r of list) {
    const m = !r.draft && !r.prerelease && /^v(\d+)\.(\d+)\.\d+$/.exec(r.tag_name || "");
    if (m) minors.add(Number(m[1]) * 100000 + Number(m[2]));
  }
  const nth = [...minors].sort((a, b) => b - a)[SHARED_MINORS - 1];
  return nth === undefined ? "" : `${Math.floor(nth / 100000)}.${nth % 100000}`;
}

/** Once an hour: the oldest version that may share, from the app's releases. GitHub not answering keeps the last one. */
async function updateMinVersion(env) {
  const now = Math.floor(Date.now() / 1000);
  const kept = await env.FILES.get(MIN_VERSION_KEY, "json").catch(() => null);
  if (kept && now - kept.at < 3500) return;
  const response = await fetch("https://api.github.com/repos/Uzerin/EQOverwatch/releases?per_page=100",
    { headers: { "User-Agent": "eqoverwatch-sharing", Accept: "application/vnd.github+json" } });
  if (!response.ok) return;
  const min = oldestAllowed(await response.json());
  if (min) await env.FILES.put(MIN_VERSION_KEY, JSON.stringify({ min, at: now }));
}

async function route(request, env) {
  const url = new URL(request.url);
  const parts = url.pathname.split("/").filter(Boolean).map(decodeURIComponent);
  const method = request.method;

  if (parts.length === 1 && parts[0] === "health") {
    return json({ ok: true });
  }

  if (parts.length === 1 && parts[0] === "items" && method === "GET") {
    return new Response(PHONE_PAGE, { headers: {
      "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-cache", "Referrer-Policy": "no-referrer",
      "Content-Security-Policy": "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; manifest-src 'self'",
    } });
  }

  if (parts.length === 2 && parts[0] === "items" && method === "GET" && parts[1] === "manifest.json") {
    return new Response(JSON.stringify(PHONE_MANIFEST), { headers: { "Content-Type": "application/manifest+json", "Cache-Control": "public, max-age=86400" } });
  }

  if (parts.length === 2 && parts[0] === "items" && method === "GET" && parts[1] === "icon.png") {
    return new Response(Uint8Array.from(atob(ICON_PNG_BASE64), (c) => c.charCodeAt(0)),
      { headers: { "Content-Type": "image/png", "Cache-Control": "public, max-age=604800" } });
  }

  if (parts[0] !== "v1") {
    return json({ error: "Not found." }, 404);
  }

  const outdated = await tooOld(request, env, parts);
  if (outdated) {
    // Up to 1.33.3 the app sends its raid boss ticks again every second until they are taken: say yes, save nothing.
    if (parts[1] === "marks" && parts.length === 3 && method === "PUT") return json({ ok: true, saved: false });
    return outdated;
  }

  // The servers that have a merged Drop Table (names and sizes only), so the app can pool servers with the same loot rules.
  if (parts[1] === "merged" && parts.length === 2 && method === "GET") {
    const rows = await env.DB.prepare("SELECT server, players, kills FROM merged WHERE size > 0 ORDER BY server").all();
    return json({ servers: (rows.results || []).filter(r => DROP_SERVERS.has(r.server)).map(r => ({ s: r.server, p: r.players, k: r.kills })) });
  }

  if (parts[1] === "merged" && parts.length === 3 && method === "GET") {
    return downloadMerged(env, parts[2].toLowerCase(), Number(url.searchParams.get("have") || "0"));
  }

  if (parts[1] === "items" && parts.length === 2 && method === "GET") {
    const { results } = await env.DB.prepare("SELECT server FROM merged ORDER BY server").all();
    const have = (results || []).map(r => r.server).filter(s => DROP_SERVERS.has(s));
    const pooled = have.filter((s) => !SPECIAL_LOOT.has(s));
    const tables = [POOLED, RANDOM_POOL, ...[...OWN_RATES].sort()].filter((t) => have.some((s) => tableKey(s) === t));
    return json({ servers: (pooled.length ? [POOLED] : []).concat(have.filter((s) => SPECIAL_LOOT.has(s))), pooled, tables,
      members: Object.fromEntries([POOLED, RANDOM_POOL].map((t) => [t, have.filter((s) => tableKey(s) === t)])) },
      200, { "Cache-Control": "public, max-age=3600" });
  }

  if (parts[1] === "items" && parts.length === 3 && method === "GET") {
    return itemSearch(env, parts[2].toLowerCase(), url.searchParams.get("q") || "");
  }

  if (parts.length === 3 && method === "GET" && ["stats", "zones", "mobsearch", "mobdrops", "raids", "zonedrops", "newitems", "newmobs", "benchmarks"].includes(parts[1])) {
    const server = parts[2].toLowerCase();
    if (!knownServer(server)) return json({ error: "Bad server." }, 400);
    const p = url.searchParams;
    if (parts[1] === "stats") return cachedJson(`stats3/${server}`, 3600, () => serverStats(env, server));
    if (parts[1] === "zones") return cachedJson(`zones3/${server}`, 3600, () => serverZones(env, server));
    if (parts[1] === "mobsearch") return mobSearch(env, server, p.get("q") || "", p.get("z") || "");
    if (parts[1] === "mobdrops") return mobDrops(env, server, p.get("m") || "", p.get("z") || "");
    if (parts[1] === "zonedrops") return zoneDrops(env, server, p.get("z") || "");
    if (parts[1] === "newitems") return cachedJson(`newitems4/${server}`, 600, () => sharedValue(env, `newitems4-${server}`, 3600, () => newItems(env, server), 7 * 86400));
    if (parts[1] === "newmobs") return cachedJson(`newmobs/${server}`, 600, () => sharedValue(env, `newmobs-${server}`, 3600, () => newMobs(env, server), 7 * 86400));
    if (parts[1] === "benchmarks") return cachedJson(`benchmarks/${server}`, 300, () => phoneBenchmarks(env, server));
    return cachedJson(`raids/${server}`, 300, () => phoneRaids(env, server));
  }

  if (parts[1] === "notmobs" && parts.length === 4 && method === "PUT") {
    const server = parts[2].toLowerCase();
    if (!DROP_SERVERS.has(server) || !ID.test(parts[3])) return json({ error: "Bad server or id." }, 400);
    return notMobsUpload(request, env, server, parts[3]);
  }

  if (parts[1] === "phone" && parts.length === 2 && method === "GET") {
    return phoneDownload(request, env);
  }

  if (parts[1] === "phone" && parts.length === 3 && ID.test(parts[2])) {
    if (method === "PUT") return phoneUpload(request, env, parts[2]);
    if (method === "DELETE") return phoneRemove(request, env, parts[2]);
  }

  if (parts[1] === "itemfocus" && parts.length === 2 && method === "GET") {
    return itemFocus(env, url.searchParams.get("name") || "", url.searchParams.get("id") || "");
  }

  if (parts[1] === "drops" && (parts.length === 3 || (parts.length === 4 && method === "GET"))) {
    return json({ error: "Shared drops are now merged once a day. Please update EQ Overwatch." }, 410);
  }

  if (parts[1] === "drops" && parts.length === 4) {
    const server = parts[2].toLowerCase();
    const id = parts[3];
    if (!SERVER.test(server) || !ID.test(id)) {
      return json({ error: "Bad server or id." }, 400);
    }

    if (method === "PUT" && !DROP_SERVERS.has(server)) {
      const name = server.charAt(0).toUpperCase() + server.slice(1);
      return json({ error: `${name} isn't supported for shared data, so its drops aren't uploaded.`, unsupported: true }, 403);
    }

    if (method === "PUT") return upload(request, env, server, id);
    if (method === "DELETE") return remove(request, env, server, id);
  }

  if (parts[1] === "leveling" && parts.length >= 3) {
    const server = parts[2].toLowerCase();
    if (!SERVER.test(server)) {
      return json({ error: "Bad server." }, 400);
    }

    if (parts.length === 3 && method === "GET" && server === "all") return levelingDownloadAll(env, url.searchParams.get("skip") || "");
    if (parts.length === 3 && method === "GET") return levelingDownload(env, server, url.searchParams.get("skip") || "");
    if (parts.length === 4 && method === "PUT" && !DROP_SERVERS.has(server)) {
      return json({ error: "That server isn't supported for shared data.", unsupported: true }, 403);
    }
    if (parts.length === 4 && method === "PUT" && ID.test(parts[3])) return levelingUpload(request, env, server, parts[3]);
    if (parts.length === 4 && method === "DELETE" && ID.test(parts[3])) return removeMine(request, env, server, parts[3], "leveling");
  }

  if (parts[1] === "errors" && parts.length === 2 && method === "POST") {
    return errorsReport(request, env);
  }

  if (parts[1] === "tasks" && parts.length >= 3) {
    const server = parts[2].toLowerCase();
    if (!SERVER.test(server)) {
      return json({ error: "Bad server." }, 400);
    }

    if (parts.length === 3 && method === "GET" && server === "all") return tasksDownloadAll(env, url.searchParams.get("skip") || "");
    if (parts.length === 4 && method === "PUT" && !DROP_SERVERS.has(server)) {
      return json({ error: "That server isn't supported for shared data.", unsupported: true }, 403);
    }
    if (parts.length === 4 && method === "PUT" && ID.test(parts[3])) return tasksUpload(request, env, server, parts[3]);
  }

  if (parts[1] === "hotzones" && parts.length === 3 && parts[2] === "all" && method === "GET") {
    return cachedJson("hot-zones", 600, () => hotZonesDownload(env));
  }

  if (parts[1] === "hotzones" && parts.length === 4 && method === "PUT" && ID.test(parts[3])) {
    const server = parts[2].toLowerCase();
    return DROP_SERVERS.has(server) ? hotZonesUpload(request, env, server, parts[3])
      : json({ error: "That server isn't supported for shared data.", unsupported: true }, 403);
  }

  if (parts[1] === "explevels" && parts.length === 3 && parts[2] === "all" && method === "GET") {
    return expLevelsDownload(env, url.searchParams.get("skip") || "");
  }

  if (parts[1] === "explevels" && parts.length === 4 && method === "PUT" && ID.test(parts[3])) {
    const server = parts[2].toLowerCase();
    return DROP_SERVERS.has(server) ? expLevelsUpload(request, env, server, parts[3])
      : json({ error: "That server isn't supported for shared data.", unsupported: true }, 403);
  }

  if (parts[1] === "mobs" && parts.length >= 3) {
    const server = parts[2].toLowerCase();
    if (!SERVER.test(server)) {
      return json({ error: "Bad server." }, 400);
    }

    if (parts.length === 3 && method === "GET") return mobsDownload(env, server);
    if (parts.length === 4 && method === "PUT" && ID.test(parts[3])) return mobsUpload(request, env, server, parts[3]);
    if (parts.length === 4 && method === "DELETE" && ID.test(parts[3])) return removeMine(request, env, server, parts[3], "mobs");
  }

  if (parts[1] === "firsts" && parts.length >= 3) {
    const server = parts[2].toLowerCase();
    if (!SERVER.test(server)) {
      return json({ error: "Bad server." }, 400);
    }

    if (parts.length === 3 && method === "GET") return firstsDownload(env, server, url.searchParams.get("me") || "");
    if (parts.length === 4 && method === "PUT" && ID.test(parts[3])) return firstsUpload(request, env, server, parts[3]);
    if (parts.length === 4 && method === "DELETE" && ID.test(parts[3])) return removeMine(request, env, server, parts[3], "firsts");
  }

  if (parts[1] === "marks" && parts.length === 3 && parts[2] === "blocked" && method === "GET") {
    return cachedJson("raid-boss-lists", 3600, () => blockedDownload(env));
  }

  if (parts[1] === "marks" && parts.length === 2 && method === "GET") {
    return json(await marksDownload(env, url.searchParams.get("me") || ""), 200, { "Cache-Control": "private, max-age=300" });
  }

  // The loot buckets of random loot servers, built once a day (buckets.js) and kept in KV with its version as metadata.
  if (parts[1] === "lootbuckets" && parts.length === 2 && method === "GET") {
    const { value, metadata } = await env.FILES.getWithMetadata("lootbuckets", { type: "stream", cacheTtl: 3600 });
    const version = Number(metadata && metadata.version) || 0;
    if (!value || version <= (Number(url.searchParams.get("have")) || 0)) {
      if (value) await value.cancel();
      return new Response(null, { status: 204 });
    }
    return new Response(value, { headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "public, max-age=3600" } });
  }

  if (parts[1] === "timers" && parts.length === 2 && method === "GET") {
    return cachedJson("boss-timers", 21600, () => timersDownload(env));
  }

  if (parts[1] === "timers" && parts.length === 3 && ID.test(parts[2])) {
    if (method === "PUT") return timersUpload(request, env, parts[2]);
    if (method === "DELETE") return removeMine(request, env, "", parts[2], "timers");
  }

  if (parts[1] === "marks" && parts.length === 3 && ID.test(parts[2])) {
    if (method === "PUT") return marksUpload(request, env, parts[2]);
    if (method === "DELETE") return removeMine(request, env, "", parts[2], "marks");
  }

  if (parts[1] === "ranking" && parts.length === 2 && method === "GET") {
    return cachedJson("ranking-servers", 300, () => rankingServers(env));
  }

  if (parts[1] === "ranking" && parts.length >= 3) {
    const server = parts[2].toLowerCase();
    if (!SERVER.test(server)) {
      return json({ error: "Bad server." }, 400);
    }

    if (parts.length === 3 && method === "GET") {
      const board = await rankingDownload(env, server, Number(url.searchParams.get("x") || "0"), url.searchParams.get("me") || "");
      return json(board, 200, { "Cache-Control": "private, max-age=300" });
    }

    if (parts.length === 4 && method === "PUT" && ID.test(parts[3])) return rankingUpload(request, env, server, parts[3]);
    if (parts.length === 4 && method === "DELETE" && ID.test(parts[3])) return removeMine(request, env, server, parts[3], "ranking");
  }

  if (parts[1] === "bonuses" && parts.length >= 3) {
    const server = parts[2].toLowerCase();
    if (!SERVER.test(server)) {
      return json({ error: "Bad server." }, 400);
    }

    if (parts.length === 3 && method === "GET" && url.searchParams.get("top") === "1") return topBonuses(env, server);
    if (parts.length === 3 && method === "GET" && url.searchParams.get("all") === "1") return allBonuses(env, server);
    if (parts.length === 3 && method === "GET" && url.searchParams.has("zone")) return bonusHistory(env, server, url.searchParams.get("zone") || "");
    if (parts.length === 3 && method === "GET") return bonusesDownload(request, env, server, url.searchParams.get("day") || "");
    if (parts.length === 4 && method === "PUT" && ID.test(parts[3])) return bonusesUpload(request, env, server, parts[3]);
  }

  if (parts[1] === "gates" && parts.length >= 3) {
    const server = parts[2].toLowerCase();
    if (!SERVER.test(server)) {
      return json({ error: "Bad server." }, 400);
    }

    if (parts.length === 3 && method === "GET") return gatesDownload(env, server);
    if (parts.length === 4 && method === "PUT" && ID.test(parts[3])) return gatesUpload(request, env, server, parts[3]);
  }

  if (parts[1] === "plat" && parts.length >= 3) {
    const server = parts[2].toLowerCase();
    if (!SERVER.test(server)) {
      return json({ error: "Bad server." }, 400);
    }

    if (parts.length === 3 && method === "GET") return platDownload(env, server);
    if (parts.length === 4 && method === "PUT" && ID.test(parts[3])) return platUpload(request, env, server, parts[3]);
    if (parts.length === 4 && method === "DELETE" && ID.test(parts[3])) return platDelete(request, env, server, parts[3]);
  }

  if (parts[1] === "bonus-sizes" && parts.length >= 3) {
    const server = parts[2].toLowerCase();
    if (!SERVER.test(server)) {
      return json({ error: "Bad server." }, 400);
    }

    if (parts.length === 3 && method === "GET") return sizesDownload(env, server, url.searchParams.get("day") || "", url.searchParams.get("zone") || "");
    if (parts.length === 4 && method === "PUT" && ID.test(parts[3])) return sizesUpload(request, env, server, parts[3]);
  }

  if (parts[1] === "hooks" && parts.length >= 3) {
    const key = parts[2].toUpperCase();
    if (!HOOK_KEY.test(key)) {
      return json({ error: "That isn't a raid key." }, 400);
    }

    if (parts.length === 3 && method === "PUT") return hookRegister(request, env, key);
    if (parts.length === 3 && method === "DELETE") return hookRemove(request, env, key, url.searchParams.get("id") || "");
    if (parts.length === 4 && parts[3] === "post" && method === "POST") return hookPost(request, env, key);
  }

  if (parts[1] === "dkp" && parts.length >= 3) {
    return dkp(request, env, parts, url);
  }

  if (parts[1] === "raidlink" && parts.length === 3 && method === "POST") {
    if (!RAID_ROOM.test(parts[2])) return json({ error: "That isn't a raid link." }, 400);
    return raidLink(request, env, parts[2]);
  }

  if (parts[1] === "ping" && parts.length === 2 && method === "POST") {
    return ping(request, env);
  }

  if (parts[1] === "ids" && parts.length === 2 && method === "POST") {
    return mergeIds(request, env);
  }

  if (parts[1] === "sharing" && parts.length === 2 && method === "GET") {
    return cachedJson("sharing", 3600, () => cachedValue("sharing-v1", 3600, () => sharingStats(env), env));
  }

  if (parts[1] === "community" && parts.length === 2 && method === "GET") {
    return json(await communityStatsOrLast(env), 200, { "Cache-Control": "public, max-age=300" });
  }

  if (parts[1] === "stats" && parts.length === 2 && method === "GET") {
    return json(await stats(env, false), 200, { "Cache-Control": "public, max-age=300" });
  }

  if (parts[1] === "admin") {
    if (!(await isAdmin(request, env))) {
      return json({ error: "Not allowed." }, 403);
    }

    if (parts.length === 3 && parts[2] === "stats" && method === "GET") {
      return json(await stats(env, true));
    }

    if (parts.length === 4 && parts[2] !== "unblock" && method === "DELETE") {
      const server = parts[2].toLowerCase();
      const id = parts[3];
      await takeDown(env, server, id);
      await env.DB.prepare("UPDATE installs SET blocked = 1 WHERE id = ?").bind(id).run();
      return json({ ok: true, removed: id, blocked: true });
    }

    if (parts.length === 3 && parts[2] === "marks" && method === "GET") {
      return json(await adminMarks(env));
    }

    if (parts.length === 3 && (parts[2] === "blocked" || parts[2] === "locked") && (method === "POST" || method === "DELETE")) {
      return adminBlock(request, env, parts[2], method === "POST");
    }

    if (parts.length === 3 && parts[2] === "zem" && method === "GET") {
      return zemDownload(env, url.searchParams.get("skip") || "");
    }

    if (parts.length === 4 && parts[2] === "zem" && method === "PUT" && ID.test(parts[3])) {
      return zemUpload(request, env, parts[3]);
    }

    if (parts.length === 4 && parts[2] === "unblock" && method === "POST") {
      await env.DB.prepare("UPDATE installs SET blocked = 0 WHERE id = ?").bind(parts[3]).run();
      return json({ ok: true, unblocked: parts[3] });
    }
  }

  return json({ error: "Not found." }, 404);
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ Discord webhooks â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

/** The install behind a request's X-Install-Key, created when new. Returns { error } (a Response) or { ok: true }. */
async function installFor(request, env, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!ID.test(id) || !KEY.test(key)) {
    return { error: json({ error: "Missing install key." }, 401) };
  }

  const now = Math.floor(Date.now() / 1000);
  const hash = await sha256(key);
  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (install) {
    if (!equal(install.key_hash, hash)) return { error: json({ error: "That id belongs to another install." }, 403) };
    if (install.blocked) return { error: json({ error: "This install's uploads are turned off." }, 403) };
    return { ok: true };
  }

  const today = await env.DB.prepare("SELECT new_installs FROM daily WHERE day = ?").bind(day(now)).first();
  if (today && today.new_installs >= MAX_NEW_INSTALLS_PER_DAY) {
    return { error: json({ error: "Too many new installs today. Try again tomorrow." }, 429) };
  }

  await env.DB.batch([
    env.DB.prepare("INSERT INTO installs (id, key_hash, created) VALUES (?, ?, ?) ON CONFLICT(id) DO NOTHING").bind(id, hash, now),
    env.DB.prepare("INSERT INTO daily (day, new_installs) SELECT ?, 1 WHERE changes() > 0 ON CONFLICT(day) DO UPDATE SET new_installs = new_installs + 1").bind(day(now)),
  ]);
  return { ok: true };
}

/** Registers the webhook behind a raid key, after checking with Discord that it is a live webhook. */
async function hookRegister(request, env, key) {
  let body;
  try {
    body = await request.json();
  } catch {
    body = null;
  }

  const id = body && typeof body.id === "string" ? body.id : "";
  const url = body && typeof body.url === "string" ? body.url.trim() : "";
  const kind = HOOK_KINDS[key[2]];
  if (!body || body.kind !== kind || !WEBHOOK.test(url)) {
    return json({ error: "That isn't a Discord webhook address." }, 400);
  }

  const auth = await installFor(request, env, id);
  if (auth.error) return auth.error;

  const existing = await env.DB.prepare("SELECT owner FROM hooks WHERE key = ?").bind(key).first();
  if (existing && existing.owner !== id) {
    return json({ error: "That raid key belongs to another install. Make a new key." }, 403);
  }

  const check = await fetch(url, { method: "GET" });
  if (!check.ok) {
    return json({ error: "Discord doesn't know that webhook. Copy it again from the channel's Integrations." }, 400);
  }

  await env.DB.prepare(
    "INSERT INTO hooks (key, kind, owner, url, created) VALUES (?, ?, ?, ?, ?) ON CONFLICT(key) DO UPDATE SET url = excluded.url")
    .bind(key, kind, id, url, Math.floor(Date.now() / 1000)).run();
  return json({ ok: true });
}

async function hookRemove(request, env, key, id) {
  const auth = await installFor(request, env, id);
  if (auth.error) return auth.error;
  await env.DB.batch([
    env.DB.prepare("DELETE FROM hooks WHERE key = ? AND owner = ?").bind(key, id),
    env.DB.prepare("DELETE FROM hook_posts WHERE key = ?").bind(key),
  ]);
  return json({ ok: true });
}

/** Plain text for a Discord message: no mentions, links or formatting from the sender. */
function plain(value, max = 80) {
  return String(value ?? "").replace(/`/g, "'").replace(/[@<>*_~|\\#\[\]()\r\n]/g, "").replace(/\s+/g, " ").trim().slice(0, max);
}

function itemsText(items) {
  if (!Array.isArray(items)) return "";
  return items.slice(0, 60)
    .map((i) => {
      const name = plain(i && i.n);
      const count = Number.isInteger(i && i.c) && i.c > 1 && i.c < 1000 ? ` x${i.c}` : "";
      return name ? name + count : "";
    })
    .filter(Boolean)
    .join(" Â· ");
}

function duration(seconds) {
  const s = Math.max(0, Math.round(Number(seconds) || 0));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`;
}

/** Writes the message for a post, or null when the post is not usable. */
function hookMessage(p) {
  const mob = plain(p.mob);
  if (!mob) return null;
  const n = (v) => Math.round(Number(v) || 0).toLocaleString("en-US");
  switch (p.type) {
    case "kill": {
      const zone = plain(p.zone);
      return { content: `**${mob}** killed${zone ? ` in ${zone}` : ""} Â· ${duration(p.seconds)} Â· ${n(p.damage)} damage Â· group DPS ${n(p.dps)}`, here: false, subject: mob };
    }
    case "loot": {
      const poster = plain(p.poster, 20);
      const items = itemsText(p.items);
      if (!poster || !items) return null;
      return { content: `**${mob}** loot, posted by ${poster}:\n${items}`, here: false, subject: `${poster}|${mob}` };
    }
    case "unlooted": {
      const item = plain(p.item);
      const player = plain(p.player, 20);
      if (!item || !player) return null;
      return { content: `@here **${item}** was given to **${player}** after **${mob}** and wasn't looted within a minute.`, here: true, subject: `${player}|${item}` };
    }
    case "reminder": {
      const items = itemsText(p.items);
      if (!items) return null;
      return { content: `@here **${mob}**: loot is released in 1 minute. Not looted yet: ${items}.`, here: true, subject: mob };
    }
    default:
      return null;
  }
}

/** Posts one event to a raid key's webhook, once: the same event sent by other raiders is answered "already posted". */
async function hookPost(request, env, key) {
  const hook = await env.DB.prepare("SELECT url, kind FROM hooks WHERE key = ?").bind(key).first();
  if (!hook) {
    return json({ error: "Nobody has set up that raid key." }, 404);
  }

  let payload;
  let image = null;
  try {
    const type = request.headers.get("Content-Type") || "";
    if (type.startsWith("multipart/form-data")) {
      const form = await request.formData();
      payload = JSON.parse(String(form.get("payload") || ""));
      const file = form.get("image");
      if (file && typeof file === "object" && file.size > 0) {
        if (file.size > MAX_IMAGE) return json({ error: "The picture is too big." }, 413);
        image = await file.arrayBuffer();
      }
    } else {
      payload = await request.json();
    }
  } catch {
    payload = null;
  }

  if (!payload || HOOK_TYPES[payload.type] !== hook.kind) {
    return json({ error: "That post doesn't go to this kind of webhook." }, 400);
  }

  const message = hookMessage(payload);
  const now = Math.floor(Date.now() / 1000);
  const t = Number.isInteger(payload.t) ? payload.t : now;
  if (!message || Math.abs(now - t) > 3600) {
    return json({ error: "That post is missing something or is too old." }, 400);
  }

  const same = HOOK_SAME_SECONDS[payload.type];
  const reports = Number.isInteger(payload.n) && payload.n > 0 ? Math.min(payload.n, 1000) : 0;
  const earlier = await env.DB.prepare(
    "SELECT t, msg, n, posted FROM hook_posts WHERE key = ? AND type = ? AND subject = ? AND t > ? AND t < ? LIMIT 1")
    .bind(key, payload.type, message.subject, t - same, t + same).first();
  if (earlier) {
    // A Raid Link kill that more raiders have reported since it was posted: the posted picture is replaced (within 15 minutes).
    if (payload.type === "kill" && payload.update === true && image && earlier.msg && reports > (earlier.n || 0) && now - earlier.posted < 900) {
      return hookUpdate(env, key, hook.url, earlier, message.subject, reports, image);
    }

    return json({ ok: true, duplicate: true });
  }

  const recent = await env.DB.prepare("SELECT COUNT(*) AS n FROM hook_posts WHERE key = ? AND posted > ?").bind(key, now - 3600).first();
  if (recent && recent.n >= HOOK_POSTS_PER_HOUR) {
    return json({ error: "Too many posts to that webhook this hour." }, 429);
  }

  await env.DB.batch([
    env.DB.prepare("INSERT INTO hook_posts (key, type, subject, t, posted, n) VALUES (?, ?, ?, ?, ?, ?)").bind(key, payload.type, message.subject, t, now, reports),
    env.DB.prepare("DELETE FROM hook_posts WHERE posted < ?").bind(now - 7 * 86400),
  ]);

  const body = {
    username: "EQ Overwatch",
    allowed_mentions: { parse: message.here ? ["everyone"] : [] },
  };
  if (!image || payload.type !== "kill") {
    body.content = message.content; // a kill with its picture is posted as the picture alone
  }
  let sent;
  if (image) {
    const form = new FormData();
    form.append("payload_json", JSON.stringify(body));
    form.append("files[0]", new Blob([image], { type: "image/png" }), "kill.png");
    sent = await fetch(hook.url + "?wait=true", { method: "POST", body: form });
  } else {
    sent = await fetch(hook.url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  }

  if (sent.status === 404 || sent.status === 401) {
    await env.DB.prepare("DELETE FROM hooks WHERE key = ?").bind(key).run();
    return json({ error: "That webhook was deleted in Discord." }, 410);
  }

  if (!sent.ok) {
    await env.DB.prepare("DELETE FROM hook_posts WHERE key = ? AND type = ? AND subject = ? AND t = ?").bind(key, payload.type, message.subject, t).run();
    return json({ error: `Discord answered ${sent.status}.` }, 502);
  }

  if (image) {
    try {
      const posted = await sent.json();
      if (posted && /^\d{5,25}$/.test(String(posted.id))) {
        await env.DB.prepare("UPDATE hook_posts SET msg = ? WHERE key = ? AND type = ? AND subject = ? AND t = ?")
          .bind(String(posted.id), key, payload.type, message.subject, t).run();
      }
    } catch {
      // the post went out; it just can't be updated later
    }
  }

  return json({ ok: true });
}

/** Replaces a posted kill picture with a newer one that more Raid Link raiders reported. */
async function hookUpdate(env, key, url, earlier, subject, reports, image) {
  const form = new FormData();
  form.append("payload_json", JSON.stringify({ attachments: [] }));
  form.append("files[0]", new Blob([image], { type: "image/png" }), "kill.png");
  const sent = await fetch(`${url}/messages/${earlier.msg}`, { method: "PATCH", body: form });
  if (!sent.ok) {
    return json({ ok: true, duplicate: true });
  }

  await env.DB.prepare("UPDATE hook_posts SET n = ? WHERE key = ? AND type = 'kill' AND subject = ? AND t = ?").bind(reports, key, subject, earlier.t).run();
  return json({ ok: true, updated: true });
}

/**
 * Raid Link: one call checks an app's linked characters in, sends its report after a raid boss kill (if any), and returns who is
 * connected (seen in the last 10 minutes) and the reports after "since". The room is a hash of the key, and names and reports are
 * encrypted with the key in the app, so this worker can read neither. Everything is gone after a day.
 */
async function raidLink(request, env, room) {
  let body;
  try {
    body = await request.json();
  } catch {
    body = null;
  }

  const id = body && typeof body.id === "string" ? body.id : "";
  const auth = await installFor(request, env, id);
  if (auth.error) return auth.error;

  const now = Math.floor(Date.now() / 1000);
  const statements = [];
  const members = Array.isArray(body.members) ? body.members.slice(0, 12) : [];
  for (const m of members) {
    if (m && RAID_MEMBER.test(m.m || "") && RAID_SEALED.test(m.n || "")) {
      statements.push(env.DB.prepare(
        "INSERT INTO raidlink_members (room, member, name, seen) VALUES (?, ?, ?, ?) ON CONFLICT(room, member) DO UPDATE SET name = excluded.name, seen = excluded.seen")
        .bind(room, m.m, m.n, now));
    }
  }

  for (const m of Array.isArray(body.left) ? body.left.slice(0, 12) : []) {
    if (typeof m === "string" && RAID_MEMBER.test(m)) {
      statements.push(env.DB.prepare("DELETE FROM raidlink_members WHERE room = ? AND member = ?").bind(room, m));
    }
  }

  if (typeof body.report === "string" && body.report.length > 0) {
    if (body.report.length > RAID_MAX_REPORT) return json({ error: "That report is too big." }, 413);
    const today = await env.DB.prepare("SELECT COUNT(*) AS n FROM raidlink_reports WHERE room = ? AND t > ?").bind(room, now - RAID_KEEP_SECONDS).first();
    if (today && today.n >= RAID_REPORTS_PER_DAY) return json({ error: "Too many reports in this raid link today." }, 429);
    const row = await env.DB.prepare("INSERT INTO raidlink_reports (room, sender, t) VALUES (?, ?, ?) RETURNING seq").bind(room, id, now).first();
    await env.FILES.put(`raidlink/${room}/${row.seq}`, body.report, { expirationTtl: RAID_KEEP_SECONDS + 3600 });
  }

  if (Math.random() < 0.05) {
    statements.push(env.DB.prepare("DELETE FROM raidlink_members WHERE seen < ?").bind(now - RAID_KEEP_SECONDS));
    statements.push(env.DB.prepare("DELETE FROM raidlink_reports WHERE t < ?").bind(now - RAID_KEEP_SECONDS));
  }

  if (statements.length > 0) await env.DB.batch(statements);

  const since = Number.isInteger(body.since) && body.since > 0 ? body.since : 0;
  const [seen, newer, last] = await Promise.all([
    env.DB.prepare("SELECT member, name FROM raidlink_members WHERE room = ? AND seen > ? ORDER BY member LIMIT ?").bind(room, now - RAID_SEEN_SECONDS, RAID_MAX_MEMBERS).all(),
    env.DB.prepare("SELECT seq FROM raidlink_reports WHERE room = ? AND seq > ? AND t > ? ORDER BY seq LIMIT ?").bind(room, since, now - RAID_KEEP_SECONDS, RAID_MAX_FETCH).all(),
    env.DB.prepare("SELECT MAX(seq) AS seq FROM raidlink_reports WHERE room = ?").bind(room).first(),
  ]);
  const rows = newer.results || [];
  const datas = await Promise.all(rows.map((r) => env.FILES.get(`raidlink/${room}/${r.seq}`)));
  const reports = rows.map((r, i) => ({ s: r.seq, d: datas[i] })).filter((r) => r.d);
  const next = rows.length >= RAID_MAX_FETCH ? rows[rows.length - 1].seq : Math.max(since, (last && last.seq) || 0);
  return json({ members: (seen.results || []).map((m) => ({ m: m.member, n: m.name })), reports, next });
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ merged file â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

async function downloadMerged(env, server, have) {
  if (!SERVER.test(server)) {
    return json({ error: "Bad server." }, 400);
  }

  const [row, meta] = await Promise.all([
    env.DB.prepare("SELECT updated, players FROM merged WHERE server = ? AND updated > 0").bind(server).first(),
    env.DB.prepare("SELECT value FROM meta WHERE key = 'last_merge'").first(),
  ]);
  const lastMerge = String(meta ? meta.value : 0);
  if (!row) {
    return json({ error: "No merged drops for that server yet." }, 404, { "X-Last-Merge": lastMerge });
  }

  const headers = {
    "X-Updated": String(row.updated), "X-Players": String(row.players), "X-Last-Merge": lastMerge, "Cache-Control": "public, max-age=300",
  };
  if (Number.isFinite(have) && have >= row.updated) {
    return new Response(null, { status: 304, headers });
  }

  const body = await env.FILES.get(mergedKey(server), { type: "stream" });
  if (!body) {
    return json({ error: "No merged drops for that server yet." }, 404);
  }

  return new Response(body, { headers: { "Content-Type": "application/gzip", ...headers } });
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ uploads â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

async function upload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const length = Number(request.headers.get("Content-Length") || "0");
  if (length > MAX_BYTES) {
    return json({ error: "That file is too large." }, 413);
  }

  const now = Math.floor(Date.now() / 1000);
  const hash = await sha256(key);
  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (install) {
    if (!equal(install.key_hash, hash)) return json({ error: "That id belongs to another install." }, 403);
    if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  } else {
    const today = await env.DB.prepare("SELECT new_installs FROM daily WHERE day = ?").bind(day(now)).first();
    if (today && today.new_installs >= MAX_NEW_INSTALLS_PER_DAY) {
      return json({ error: "Too many new installs today. Try again tomorrow." }, 429);
    }
  }

  const last = await env.DB.prepare("SELECT updated FROM uploads WHERE server = ? AND id = ?").bind(server, id).first();
  if (last && now - last.updated < MIN_SECONDS_BETWEEN_SYNC_UPLOADS) {
    return json({ error: "Uploaded in the last hour already.", retryAfter: MIN_SECONDS_BETWEEN_SYNC_UPLOADS - (now - last.updated) }, 429);
  }

  const bytes = new Uint8Array(await request.arrayBuffer());
  if (bytes.length < 20 || bytes.length > MAX_BYTES || bytes[0] !== 0x1f || bytes[1] !== 0x8b) {
    return json({ error: "That isn't a drops file." }, 400);
  }

  const file = await unpack(bytes);
  if (!file) {
    return json({ error: "That isn't a drops file." }, 400);
  }

  if (!install) {
    await env.DB.batch([
      env.DB.prepare("INSERT INTO installs (id, key_hash, created) VALUES (?, ?, ?) ON CONFLICT(id) DO NOTHING").bind(id, hash, now),
      env.DB.prepare("INSERT INTO daily (day, new_installs) SELECT ?, 1 WHERE changes() > 0 ON CONFLICT(day) DO UPDATE SET new_installs = new_installs + 1").bind(day(now)),
    ]);
  }

  // X-Replace: the app read its logs again under new rules, so this upload replaces everything it shared on this server before. The new
  // events are added first and what is no longer in the upload is removed last, so an upload cut off part way (the app stopped waiting)
  // never leaves less than before, and the app's next try finishes it.
  const replace = !!install && request.headers.get("X-Replace") === "1";
  const added = await ingest(env, server, id, file, replace);
  await env.DB.prepare(
    "INSERT INTO uploads (server, id, updated, kills, drops, size) VALUES (?, ?, ?, ?, ?, ?) " +
    "ON CONFLICT(server, id) DO UPDATE SET updated = excluded.updated, " +
    (replace ? "kills = excluded.kills, drops = excluded.drops, " : "kills = uploads.kills + excluded.kills, drops = uploads.drops + excluded.drops, ") +
    "size = excluded.size")
    .bind(server, id, now, replace ? added.totalKills : added.kills, replace ? added.totalDrops : added.drops, bytes.length).run();
  return json({ ok: true, updated: now, kills: added.kills, drops: added.drops });
}

/** The drops file in a gzip upload, or null when it is not one. */
async function unpack(bytes) {
  try {
    const stream = new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip"));
    const reader = stream.getReader();
    const chunks = [];
    let total = 0;
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      total += value.length;
      if (total > MAX_UNPACKED) return null;
      chunks.push(value);
    }

    const text = new TextDecoder().decode(concat(chunks, total));
    const file = JSON.parse(text);
    if (!file || file.Format !== FORMAT || !Array.isArray(file.Kills) || !Array.isArray(file.Drops)
        || file.Kills.length + file.Drops.length > MAX_EVENTS) {
      return null;
    }

    return file;
  } catch {
    return null;
  }
}

/**
 * Adds an install's kills and drops. A drop is kept only when the same upload has a kill of that mob up to two minutes before it.
 * Events the install already shared (the same mob, item and second) are not added twice, so an overlapping upload is harmless.
 */
/**
 * Zones with an old and a newer version under one name (The Feerrott, Frontier Mountains...): puts one install's rows ({ zone, mob, t })
 * under the version they were in, from the mobs and their shared levels. Apps from 1.32.4 mostly send the right name already.
 */
async function splitTwinZones(env, rows) {
  const mobs = twinMobs(rows);
  if (mobs.length === 0) return;
  const levels = [];
  for (let i = 0; i < mobs.length; i += 80) {
    const part = mobs.slice(i, i + 80);
    const { results } = await env.DB.prepare(
      `SELECT mob, zone, MIN(lo) AS lo, MAX(hi) AS hi FROM mob_levels WHERE mob IN (${part.map(() => "?").join(", ")}) GROUP BY mob, zone`).bind(...part).all();
    levels.push(...(results || []));
  }
  splitVisits(rows, levelsSay(levels));
}

/** Kills and drops logged with no zone go under the zone the mob is killed in most (when any kill of it has a zone). */
async function placeUnzoned(env, server, events) {
  const mobs = [...new Set(events.filter((e) => e.zone === "").map((e) => e.mob.toLowerCase()))];
  if (mobs.length === 0) return;
  const best = await bestZones(env, server, mobs);
  for (const e of events) {
    if (e.zone === "" && best.has(e.mob.toLowerCase())) e.zone = best.get(e.mob.toLowerCase());
  }
}

/** Each mob's most-killed zone on a server (lower-case mob name to zone), for mobs some kill of has a zone. */
async function bestZones(env, server, mobs) {
  const best = new Map();
  for (let i = 0; i < mobs.length; i += 50) {
    const part = mobs.slice(i, i + 50);
    const { results } = await env.DB.prepare(
      `SELECT mob, zone, count FROM totals WHERE server = ? AND kind = 0 AND item = '' AND zone <> '' AND mob IN (${part.map(() => "?").join(", ")})`)
      .bind(server, ...part).all();
    const top = new Map();
    for (const r of results || []) {
      const k = r.mob.toLowerCase();
      if (isSafeZone(r.zone)) continue;
      if (!top.has(k) || r.count > top.get(k).count) top.set(k, r);
    }
    for (const [k, r] of top) best.set(k, r.zone);
  }

  for (const mob of mobs) {
    if (!best.has(mob.toLowerCase()) && onlyZoneOf(mob)) best.set(mob.toLowerCase(), onlyZoneOf(mob));
  }
  return best;
}

// ":~ Soandso" is an emote someone typed "slain by" in, not a mob.
const isEmoteName = (mob) => mob.startsWith(":");
const isPetName = (mob) => /^\S+[`']s (?:pet|warder)$/i.test(mob);

/**
 * Players and pets reported by the app: their "kills" (a pet or a player dying) are not counted. Nor are "Soandso`s pet" and
 * "Soandso`s warder" unless one dropped something, nor names from emotes.
 */
async function leaveOutNotMobs(env, server, events) {
  const { results } = await env.DB.prepare("SELECT hash FROM not_mobs WHERE server = ?").bind(server).all();
  const reported = new Set((results || []).map((r) => r.hash));
  const dropped = new Set(events.filter((e) => e.kind === 1).map((e) => e.mob.toLowerCase()));
  const skip = new Set();
  for (const mob of new Set(events.filter((e) => e.kind === 0).map((e) => e.mob.toLowerCase()))) {
    if (isEmoteName(mob) || (!dropped.has(mob) && (isPetName(mob) || (reported.size > 0 && !mob.includes(" ") && reported.has(await sha256(mob)))))) {
      skip.add(mob);
    }
  }

  if (skip.size === 0) return;
  for (let i = events.length - 1; i >= 0; i--) {
    if (events[i].kind === 0 && skip.has(events[i].mob.toLowerCase())) events.splice(i, 1);
  }
}

/**
 * Names the app saw as players or pets (/who, guild rosters, raid dumps, pets' owners, damage dealers), sent as SHA-256 hashes of the
 * lower-case name. A one-word name that was never seen dropping anything on this server has its kills taken out; later kills of it
 * are not counted. A name with a drop is never touched, so a wrong report can't take out a real mob.
 */
async function notMobsUpload(request, env, server, id) {
  const install = await installFor(request, env, id);
  if (install.error) return install.error;
  if (Number(request.headers.get("Content-Length") || "0") > 64 * 1024) return json({ error: "Too big." }, 413);
  let body;
  try {
    body = await request.json();
  } catch {
    return json({ error: "Bad JSON." }, 400);
  }

  const hashes = [...new Set((Array.isArray(body?.h) ? body.h : []).filter((h) => typeof h === "string" && /^[0-9a-f]{64}$/.test(h)))].slice(0, 500);
  if (hashes.length === 0) return json({ ok: true, removed: 0 });
  const now = Math.floor(Date.now() / 1000);
  for (let i = 0; i < hashes.length; i += 50) {
    await env.DB.batch(hashes.slice(i, i + 50).map((h) =>
      env.DB.prepare("INSERT OR IGNORE INTO not_mobs (server, hash, contributor, reported) VALUES (?, ?, ?, ?)").bind(server, h, id, now)));
  }

  const wanted = new Set(hashes);
  const { results: names } = await env.DB.prepare(
    "SELECT DISTINCT mob FROM totals WHERE server = ? AND kind = 0 AND item = '' AND mob NOT LIKE '% %'").bind(server).all();
  // Batched (a few database calls per 50 names, not two per name), so a long list stays well inside the per-request call limit.
  const matched = [];
  for (const r of names || []) {
    if (wanted.has(await sha256(r.mob.toLowerCase()))) matched.push(r.mob);
  }

  const removed = [];
  for (let i = 0; i < matched.length; i += 50) {
    const part = matched.slice(i, i + 50);
    const { results: dropped } = await env.DB.prepare(
      `SELECT DISTINCT mob FROM events WHERE server = ? AND kind = 1 AND mob IN (${part.map(() => "?").join(", ")})`)
      .bind(server, ...part).all();
    const hasDrop = new Set((dropped || []).map((d) => d.mob));
    const gone = part.filter((m) => !hasDrop.has(m));
    if (gone.length === 0) continue;
    await env.DB.batch(gone.flatMap((mob) => [
      env.DB.prepare("INSERT OR IGNORE INTO dirty (server, kind, zone, mob, item) SELECT DISTINCT server, kind, zone, mob, item FROM events " +
        "WHERE server = ? AND mob = ?").bind(server, mob),
      env.DB.prepare("DELETE FROM events WHERE server = ? AND mob = ?").bind(server, mob),
    ]));
    removed.push(...gone);
  }

  if (removed.length > 0) await env.DB.prepare("DELETE FROM meta WHERE key = 'caught_up'").run(); // recount soon, not tomorrow
  return json({ ok: true, removed: removed.length });
}

/** Kills and drops that came in with no zone move to the mob's most-killed zone once one is known (a few mobs each merge). */
async function placeUnzonedEvents(env) {
  const { results } = await env.DB.prepare("SELECT DISTINCT server, mob FROM events WHERE zone = '' LIMIT 200").all();
  const byServer = new Map();
  for (const r of results || []) {
    if (!byServer.has(r.server)) byServer.set(r.server, []);
    byServer.get(r.server).push(r.mob);
  }

  for (const [server, mobs] of byServer) {
    const best = await bestZones(env, server, mobs.map((m) => m.toLowerCase()));
    for (const mob of mobs) {
      const zone = best.get(mob.toLowerCase());
      if (!zone) continue;
      const dirty = "INSERT OR IGNORE INTO dirty (server, kind, zone, mob, item) SELECT DISTINCT server, kind, zone, mob, item FROM events " +
        "WHERE server = ? AND mob = ? AND zone = ?";
      await env.DB.batch([
        env.DB.prepare(dirty).bind(server, mob, ""),
        env.DB.prepare("UPDATE events SET zone = ? WHERE server = ? AND mob = ? AND zone = ''").bind(zone, server, mob),
        env.DB.prepare(dirty).bind(server, mob, zone),
      ]);
    }
  }
}

// An item name as the app reads it from a log: "(via Personal Loot) a Bat Wing" is "Bat Wing"; a bare count or article ("2", "a"),
// left by a loot line that lost its item name, is no item (null).
function cleanItem(item) {
  if (typeof item !== "string") return null;
  let name = item.trim();
  if (/^\(via [^)]*\)/i.test(name)) {
    name = name.slice(name.indexOf(")") + 1).trim();
    if (name.startsWith("a ")) name = name.slice(2);
    else if (name.startsWith("an ")) name = name.slice(3);
    name = name.trim();
  }
  if (name === "" || /^\d+$/.test(name) || /^(?:a|an|the|some)$/i.test(name)) return null;
  return name;
}

async function ingest(env, server, contributor, file, replace = false) {
  const name = (list, index) => (Number.isInteger(index) && index >= 0 && index < list.length && typeof list[index] === "string"
    ? list[index].trim().slice(0, 120) : null);
  const zones = (Array.isArray(file.Zones) ? file.Zones : []).map((z) => (typeof z === "string" ? fightZone(z) : z));
  const mobs = Array.isArray(file.Mobs) ? file.Mobs : [];
  const items = Array.isArray(file.Items) ? file.Items : [];

  const events = [];
  const killTimes = new Map();
  for (const k of file.Kills) {
    if (!Array.isArray(k) || k.length < 3 || !Number.isInteger(k[0])) continue;
    const zone = name(zones, k[1]);
    const mob = name(mobs, k[2]);
    if (zone === null || !mob) continue;
    events.push({ kind: 0, zone, mob, item: "", t: k[0] });
    const key = `${zone.toLowerCase()}|${mob.toLowerCase()}`;
    if (!killTimes.has(key)) killTimes.set(key, []);
    killTimes.get(key).push(k[0]);
  }

  for (const times of killTimes.values()) times.sort((a, b) => a - b);

  for (const d of file.Drops) {
    if (!Array.isArray(d) || d.length < 4 || !Number.isInteger(d[0])) continue;
    const zone = name(zones, d[1]);
    const mob = name(mobs, d[2]);
    const item = cleanItem(name(items, d[3]));
    if (zone === null || !mob || !item) continue;
    if (!backed(killTimes.get(`${zone.toLowerCase()}|${mob.toLowerCase()}`), d[0])) continue;
    events.push({ kind: 1, zone, mob, item, t: d[0] });
  }

  // Coin from corpses nobody shared: [t, zone, mob, copper], kept when the upload has that kill within two seconds.
  const coin = [];
  for (const c of Array.isArray(file.Coin) ? file.Coin.slice(0, MAX_EVENTS) : []) {
    if (!Array.isArray(c) || c.length < 4 || !Number.isInteger(c[0]) || !Number.isInteger(c[3]) || c[3] <= 0 || c[3] > 2147483647) continue;
    const zone = name(zones, c[1]);
    const mob = name(mobs, c[2]);
    if (zone === null || !mob) continue;
    const times = killTimes.get(`${zone.toLowerCase()}|${mob.toLowerCase()}`);
    if (!times || !times.some((t) => Math.abs(t - c[0]) <= 2)) continue;
    coin.push({ zone, mob, copper: c[3], t: c[0] });
  }

  await splitTwinZones(env, events.concat(coin));

  // Replacing: this install's coin rows that are not in the upload go at the end.
  let staleCoin = [];
  if (replace) {
    const { results: had } = await env.DB.prepare("SELECT mob, t FROM coin WHERE server = ? AND contributor = ?").bind(server, contributor).all();
    const keep = new Set(coin.map((c) => `${c.mob.toLowerCase()}|${c.t}`));
    staleCoin = (had || []).filter((c) => !keep.has(`${c.mob.toLowerCase()}|${c.t}`));
  }

  if (coin.length > 0) {
    const coinStatements = [];
    for (let i = 0; i < coin.length; i += 16) {
      const rows = coin.slice(i, i + 16);
      const values = [];
      for (const c of rows) values.push(server, contributor, c.zone, c.mob, c.copper, c.t);
      coinStatements.push(env.DB.prepare(
        "INSERT OR IGNORE INTO coin (server, contributor, zone, mob, copper, t) VALUES " + rows.map(() => "(?, ?, ?, ?, ?, ?)").join(", "))
        .bind(...values));
    }

    coinStatements.push(env.DB.prepare(
      "INSERT INTO merged (server, pending) VALUES (?, 1) ON CONFLICT(server) DO UPDATE SET pending = 1").bind(server));
    for (let i = 0; i < coinStatements.length; i += 50) {
      await env.DB.batch(coinStatements.slice(i, i + 50));
    }
  }

  if (events.length === 0 && !replace) {
    return { kills: 0, drops: 0 };
  }

  if (events.length > 0) {
    await placeUnzoned(env, server, events);
    await leaveOutNotMobs(env, server, events);
  }

  // What this install already shared in the same time span (replacing: everything it shared on this server).
  let min = Infinity;
  let max = -Infinity;
  for (const e of events) {
    if (e.t < min) min = e.t;
    if (e.t > max) max = e.t;
  }

  const { results } = replace
    ? await env.DB.prepare("SELECT rowid AS r, kind, zone, mob, item, t FROM events WHERE server = ? AND contributor = ?")
      .bind(server, contributor).all()
    : await env.DB.prepare(
      "SELECT rowid AS r, kind, zone, mob, item, t FROM events WHERE server = ? AND contributor = ? AND t BETWEEN ? AND ?")
      .bind(server, contributor, min, max).all();
  // An overlapping upload that knows less about a visit must not add its rows again under the zone's other version.
  const sameKey = (e) => {
    const twin = replace ? null : ZONE_TWINS.find((t) => t.newer.toLowerCase() === e.zone.toLowerCase()) || zoneTwin(e.zone);
    return eventKey(twin ? { ...e, zone: twin.original } : e);
  };
  const have = new Map();
  for (const r of results || []) {
    const k = sameKey(r);
    if (!have.has(k)) have.set(k, []);
    have.get(k).push(r);
  }

  const fresh = [];
  for (const e of events) {
    const k = sameKey(e);
    let list = have.get(k);
    // shared before without a zone, and since placed by the app: the merge places that row, so it is not added again
    if (!replace && e.zone !== "" && !(list && list.length > 0)) list = have.get(eventKey({ ...e, zone: "" }));
    if (list && list.length > 0) {
      list.pop();
    } else {
      fresh.push(e);
    }
  }

  // D1 allows 100 bound values a statement: 14 rows of 7.
  const statements = [];
  for (let i = 0; i < fresh.length; i += 14) {
    const rows = fresh.slice(i, i + 14);
    const values = [];
    for (const e of rows) values.push(server, contributor, e.kind, e.zone, e.mob, e.item, e.t);
    statements.push(env.DB.prepare(
      "INSERT INTO events (server, contributor, kind, zone, mob, item, t) VALUES " + rows.map(() => "(?, ?, ?, ?, ?, ?, ?)").join(", "))
      .bind(...values));
  }

  const keys = new Map();
  for (const e of fresh) keys.set(groupKey(e), e);
  const dirty = [...keys.values()];
  for (let i = 0; i < dirty.length; i += 20) {
    const rows = dirty.slice(i, i + 20);
    const values = [];
    for (const e of rows) values.push(server, e.kind, e.zone, e.mob, e.item);
    statements.push(env.DB.prepare(
      "INSERT OR IGNORE INTO dirty (server, kind, zone, mob, item) VALUES " + rows.map(() => "(?, ?, ?, ?, ?)").join(", "))
      .bind(...values));
  }

  if (fresh.length > 0) {
    statements.push(env.DB.prepare(
      "INSERT INTO merged (server, pending) VALUES (?, 1) ON CONFLICT(server) DO UPDATE SET pending = 1").bind(server));
  }

  for (let i = 0; i < statements.length; i += 50) {
    await env.DB.batch(statements.slice(i, i + 50));
  }

  // Replacing, once the upload is all in: remove what it no longer has.
  if (replace) {
    const stale = [...have.values()].flat();
    const removals = [];
    const staleKeys = new Map();
    for (const r of stale) staleKeys.set(groupKey(r), r);
    const dirtyStale = [...staleKeys.values()];
    for (let i = 0; i < dirtyStale.length; i += 20) {
      const rows = dirtyStale.slice(i, i + 20);
      const values = [];
      for (const e of rows) values.push(server, e.kind, e.zone, e.mob, e.item);
      removals.push(env.DB.prepare(
        "INSERT OR IGNORE INTO dirty (server, kind, zone, mob, item) VALUES " + rows.map(() => "(?, ?, ?, ?, ?)").join(", "))
        .bind(...values));
    }

    for (let i = 0; i < stale.length; i += 90) {
      const ids = stale.slice(i, i + 90).map((r) => r.r);
      removals.push(env.DB.prepare(`DELETE FROM events WHERE rowid IN (${ids.map(() => "?").join(", ")})`).bind(...ids));
    }

    for (let i = 0; i < staleCoin.length; i += 45) {
      const rows = staleCoin.slice(i, i + 45);
      const values = [server, contributor];
      for (const c of rows) values.push(c.mob, c.t);
      removals.push(env.DB.prepare(
        "DELETE FROM coin WHERE server = ? AND contributor = ? AND (mob, t) IN (VALUES " + rows.map(() => "(?, ?)").join(", ") + ")")
        .bind(...values));
    }

    if (removals.length > 0) {
      removals.push(env.DB.prepare(
        "INSERT INTO merged (server, pending) VALUES (?, 1) ON CONFLICT(server) DO UPDATE SET pending = 1").bind(server));
      for (let i = 0; i < removals.length; i += 50) {
        await env.DB.batch(removals.slice(i, i + 50));
      }
    }
  }

  return {
    kills: fresh.filter((e) => e.kind === 0).length,
    drops: fresh.filter((e) => e.kind === 1).length,
    totalKills: events.filter((e) => e.kind === 0).length,
    totalDrops: events.filter((e) => e.kind === 1).length,
  };
}

function backed(times, t) {
  if (!times) return false;
  // the last kill no later than two seconds after the drop
  let lo = 0;
  let hi = times.length - 1;
  let best = -1;
  while (lo <= hi) {
    const mid = (lo + hi) >> 1;
    if (times[mid] <= t + 2) {
      best = mid;
      lo = mid + 1;
    } else {
      hi = mid - 1;
    }
  }

  return best >= 0 && times[best] >= t - KILL_BACKING_SECONDS;
}

async function remove(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  const install = await env.DB.prepare("SELECT key_hash FROM installs WHERE id = ?").bind(id).first();
  if (!install || !KEY.test(key) || !equal(install.key_hash, await sha256(key))) {
    return json({ error: "Not allowed." }, 403);
  }

  await takeDownDrops(env, server, id);
  return json({ ok: true });
}

/** Removes an install's kills, drops and coin on a server; the counts they were in are merged again at the next merge. */
async function takeDownDrops(env, server, id) {
  await env.DB.batch(dropRemovals(env, server, id));
  await env.FILES.delete(`drops/${server}/${id}`); // a file from before the daily merge
}

function dropRemovals(env, server, id) {
  return [
    env.DB.prepare(
      "INSERT OR IGNORE INTO dirty (server, kind, zone, mob, item) SELECT DISTINCT server, kind, zone, mob, item FROM events " +
      "WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM events WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM coin WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM uploads WHERE server = ? AND id = ?").bind(server, id),
    env.DB.prepare("INSERT INTO merged (server, pending) VALUES (?, 1) ON CONFLICT(server) DO UPDATE SET pending = 1").bind(server),
  ];
}

/** Removes everything an install shared on a server (an admin block). */
async function takeDown(env, server, id) {
  await env.DB.batch([
    ...dropRemovals(env, server, id),
    env.DB.prepare("DELETE FROM leveling WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM leveling_uploads WHERE server = ? AND id = ?").bind(server, id),
    env.DB.prepare("DELETE FROM firsts WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM ranking WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM hot_zones WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM exp_levels WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM boss_marks WHERE contributor = ?").bind(id),
    env.DB.prepare("DELETE FROM boss_timers WHERE contributor = ?").bind(id),
    env.DB.prepare("DELETE FROM leveling_extra WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM mob_kills WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM vendor_buys WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM spell_eras WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM mob_levels WHERE contributor = ?").bind(id),
    env.DB.prepare("DELETE FROM mob_resists WHERE contributor = ?").bind(id),
    env.DB.prepare("DELETE FROM mobs_uploads WHERE server = ? AND id = ?").bind(server, id),
  ]);
  await env.FILES.delete(`drops/${server}/${id}`); // a file from before the daily merge
  await clearMobsCache(env);
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ shared leveling â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

/** Adds an install's leveling stretches (once an hour per server). The same stretch sent again is not added twice. */
async function levelingUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const now = Math.floor(Date.now() / 1000);
  const hash = await sha256(key);
  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (install) {
    if (!equal(install.key_hash, hash)) return json({ error: "That id belongs to another install." }, 403);
    if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  } else {
    const today = await env.DB.prepare("SELECT new_installs FROM daily WHERE day = ?").bind(day(now)).first();
    if (today && today.new_installs >= MAX_NEW_INSTALLS_PER_DAY) {
      return json({ error: "Too many new installs today. Try again tomorrow." }, 429);
    }
  }

  const last = await env.DB.prepare("SELECT updated FROM leveling_uploads WHERE server = ? AND id = ?").bind(server, id).first();
  if (last && now - last.updated < MIN_SECONDS_BETWEEN_SYNC_UPLOADS) {
    return json({ error: "Uploaded in the last hour already.", retryAfter: MIN_SECONDS_BETWEEN_SYNC_UPLOADS - (now - last.updated) }, 429);
  }

  const bytes = new Uint8Array(await request.arrayBuffer());
  if (bytes.length < 20 || bytes.length > MAX_BYTES || bytes[0] !== 0x1f || bytes[1] !== 0x8b) {
    return json({ error: "That isn't a leveling file." }, 400);
  }

  let file;
  try {
    const stream = new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip"));
    file = JSON.parse(await new Response(stream).text());
  } catch {
    file = null;
  }

  if (!file || file.format !== LEVELING_FORMAT || !Array.isArray(file.stretches) || file.stretches.length > MAX_STRETCHES) {
    return json({ error: "That isn't a leveling file." }, 400);
  }

  // Version 2 files leave power leveling out the way 1.0.84 does (bursts over 30 and 60 seconds, 5 minutes either side).
  if (!(Number(file.version) >= 2)) {
    return json({ error: "Please update EQ Overwatch to share leveling." }, 426);
  }

  const oldest = LEVELING_OLDEST;
  const rows = file.stretches.filter((s) =>
    s && typeof s.z === "string" && s.z.length > 0 && s.z.length <= 64
    && Number.isInteger(s.l) && s.l >= 1 && s.l <= 255 && (s.g === 0 || s.g === 1)
    && typeof s.s === "number" && s.s > 0 && s.s <= 86400 && typeof s.x === "number" && s.x >= 0 && s.x <= 100000
    && Number.isInteger(s.k) && s.k >= 0 && s.k <= 100000 && Number.isInteger(s.t) && s.t >= oldest && s.t <= now + 86400);

  if (!install) {
    await env.DB.batch([
      env.DB.prepare("INSERT INTO installs (id, key_hash, created) VALUES (?, ?, ?) ON CONFLICT(id) DO NOTHING").bind(id, hash, now),
      env.DB.prepare("INSERT INTO daily (day, new_installs) SELECT ?, 1 WHERE changes() > 0 ON CONFLICT(day) DO UPDATE SET new_installs = new_installs + 1").bind(day(now)),
    ]);
  }

  for (const s of rows) s.z = zoneForLevel(cleanZone(s.z), s.l);
  // A stretch sent again (1.33.7 sends all of them once more, with their group sizes) can have its zone's other name: it stays under the
  // name it has here instead of being added twice.
  const same = "server = ?1 AND contributor = ?2 AND t = ?9 AND grp = ?5 AND level = ?4 AND kills = ?8 AND ABS(seconds - ?6) < 0.06";
  const insert = env.DB.prepare(
    "INSERT OR IGNORE INTO leveling (server, contributor, zone, level, grp, seconds, xp, kills, t) SELECT ?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9 " +
    `WHERE NOT EXISTS (SELECT 1 FROM leveling WHERE ${same})`);
  // Kills after a death were sent at double experience under Lesson of the Devoted before 1.33.7: the corrected amount is the lower one.
  const lower = env.DB.prepare(`UPDATE leveling SET xp = ?7 WHERE ${same} AND xp > ?7 + 0.001`);
  // Two boxed characters can share a row; the one that knew its group's size gives the smaller amount.
  const extra = env.DB.prepare(
    "INSERT INTO leveling_extra (server, contributor, zone, grp, t, copper, aa, alone) " +
    `VALUES (?1, ?2, COALESCE((SELECT zone FROM leveling WHERE ${same} LIMIT 1), ?3), ?5, ?9, ?10, ?11, ?12) ` +
    "ON CONFLICT(server, contributor, t, zone, grp) DO UPDATE SET copper = excluded.copper, aa = excluded.aa, " +
    "alone = CASE WHEN excluded.alone <= 0 THEN alone WHEN alone <= 0 THEN excluded.alone ELSE MIN(alone, excluded.alone) END");
  const alone = (s) => typeof s.e === "number" && s.e >= s.x - 0.01 && s.e <= s.x * (FULL_GROUP + 0.01) ? s.e : 0;
  for (let i = 0; i < rows.length; i += 50) {
    const part = rows.slice(i, i + 50);
    await env.DB.batch(part.map((s) => insert.bind(server, id, s.z, s.l, s.g, s.s, s.x, s.k, s.t))
      .concat(part.map((s) => lower.bind(server, id, s.z, s.l, s.g, s.s, s.x, s.k, s.t)))
      .concat(part.map((s) => extra.bind(server, id, s.z, s.l, s.g, s.s, s.x, s.k, s.t, count(s.c), count(s.a), alone(s)))));
  }

  await env.DB.batch([
    env.DB.prepare("INSERT INTO leveling_uploads (server, id, updated) VALUES (?, ?, ?) ON CONFLICT(server, id) DO UPDATE SET updated = excluded.updated")
      .bind(server, id, now),
  ]);
  return json({ ok: true, added: rows.length });
}

/** What a kill in a full group is multiplied by to get its experience alone (measured, as in the app); used when the size isn't known. */
const FULL_GROUP = 0.537 / 0.206;
const ALONE = `SUM(CASE WHEN COALESCE(e.alone, 0) > 0 THEN e.alone WHEN l.grp = 1 THEN l.xp * ${FULL_GROUP} ELSE l.xp END) AS e, `;

/**
 * Everyone's leveling on a server, summed per player, zone, 5-level band and solo/group. Players are numbered for this answer only
 * (never named, and not the install id); the asking install's own rows are left out when it sends its id as skip.
 */
async function levelingDownload(env, server, skip) {
  const band = `((level - 1) / ${BAND}) * ${BAND} + 1`;
  const result = await env.DB.prepare(
    `SELECT l.contributor, l.zone, ${band} AS b, l.grp, SUM(l.seconds) AS s, SUM(l.xp) AS x, SUM(l.kills) AS k, ` +
    ALONE + "SUM(COALESCE(e.copper, 0)) AS c, SUM(COALESCE(e.aa, 0)) AS a, (l.xp <= 0) AS q FROM leveling l LEFT JOIN leveling_extra e " +
    "ON e.server = l.server AND e.contributor = l.contributor AND e.t = l.t AND e.zone = l.zone AND e.grp = l.grp " +
    "WHERE l.server = ? AND l.contributor <> ? AND l.contributor NOT IN (SELECT id FROM installs WHERE blocked = 1) " +
    "GROUP BY l.contributor, l.zone, b, l.grp, q").bind(server, ID.test(skip) ? skip : "").all();
  const numbers = new Map();
  const rows = (result.results || []).map((r) => {
    if (!numbers.has(r.contributor)) numbers.set(r.contributor, numbers.size + 1);
    return { z: r.zone, b: r.b, g: r.grp, p: numbers.get(r.contributor), s: r.s, x: r.x, k: r.k, c: r.c, a: r.a, q: r.q ? 1 : 0, e: Math.round(r.e * 1e4) / 1e4 };
  });
  const zones = [...new Set(rows.map((r) => r.z))];
  return json({ rows, zones, players: numbers.size, sizes: true }, 200, { "Cache-Control": "public, max-age=3600" });
}

/**
 * Everyone's leveling on every live and TLP server at once (1.19.0: the app ranks zones from all servers together, each player's rate
 * against their server's typical rate). Each row names its server (v); players are numbered for this answer only.
 */
async function levelingDownloadAll(env, skip) {
  const band = `((level - 1) / ${BAND}) * ${BAND} + 1`;
  const set = [...DROP_SERVERS];
  const result = await env.DB.prepare(
    `SELECT l.server, l.contributor, l.zone, ${band} AS b, l.grp, SUM(l.seconds) AS s, SUM(l.xp) AS x, SUM(l.kills) AS k, ` +
    ALONE + "SUM(COALESCE(e.copper, 0)) AS c, SUM(COALESCE(e.aa, 0)) AS a, (l.xp <= 0) AS q FROM leveling l LEFT JOIN leveling_extra e " +
    "ON e.server = l.server AND e.contributor = l.contributor AND e.t = l.t AND e.zone = l.zone AND e.grp = l.grp " +
    `WHERE l.server IN ${inList(set)} AND l.contributor <> ? AND l.contributor NOT IN (SELECT id FROM installs WHERE blocked = 1) ` +
    "GROUP BY l.server, l.contributor, l.zone, b, l.grp, q").bind(...set, ID.test(skip) ? skip : "").all();
  const numbers = new Map();
  const rows = (result.results || []).map((r) => {
    if (!numbers.has(r.contributor)) numbers.set(r.contributor, numbers.size + 1);
    return { v: r.server, z: r.zone, b: r.b, g: r.grp, p: numbers.get(r.contributor), s: r.s, x: r.x, k: r.k, c: r.c, a: r.a, q: r.q ? 1 : 0, e: Math.round(r.e * 1e4) / 1e4 };
  });
  const zones = [...new Set(rows.map((r) => r.z))];
  return json({ rows, zones, players: numbers.size, sizes: true }, 200, { "Cache-Control": "public, max-age=3600" });
}

/** Takes down one kind of an install's shared data (leveling, mobs, ranking, marks or firsts) on a server. */
async function removeMine(request, env, server, id, kind) {
  const key = request.headers.get("X-Install-Key") || "";
  const install = await env.DB.prepare("SELECT key_hash FROM installs WHERE id = ?").bind(id).first();
  if (!install || !KEY.test(key) || !equal(install.key_hash, await sha256(key))) {
    return json({ error: "Not allowed." }, 403);
  }

  if (kind === "leveling") {
    await env.DB.batch([
      env.DB.prepare("DELETE FROM leveling WHERE server = ? AND contributor = ?").bind(server, id),
      env.DB.prepare("DELETE FROM leveling_extra WHERE server = ? AND contributor = ?").bind(server, id),
      env.DB.prepare("DELETE FROM leveling_uploads WHERE server = ? AND id = ?").bind(server, id),
      env.DB.prepare("DELETE FROM task_rewards WHERE server = ? AND contributor = ?").bind(server, id),
      env.DB.prepare("DELETE FROM task_uploads WHERE server = ? AND id = ?").bind(server, id),
      env.DB.prepare("DELETE FROM hot_zones WHERE server = ? AND contributor = ?").bind(server, id),
      env.DB.prepare("DELETE FROM exp_levels WHERE server = ? AND contributor = ?").bind(server, id),
    ]);
  } else if (kind === "mobs") {
    await env.DB.batch([
      env.DB.prepare("DELETE FROM mob_kills WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM vendor_buys WHERE server = ? AND contributor = ?").bind(server, id),
    env.DB.prepare("DELETE FROM spell_eras WHERE server = ? AND contributor = ?").bind(server, id),
      env.DB.prepare("DELETE FROM mob_levels WHERE contributor = ?").bind(id),
      env.DB.prepare("DELETE FROM mob_resists WHERE contributor = ?").bind(id),
      env.DB.prepare("DELETE FROM mobs_uploads WHERE server = ? AND id = ?").bind(server, id),
    ]);
    await clearMobsCache(env);
  } else if (kind === "ranking") {
    await env.DB.prepare("DELETE FROM ranking WHERE server = ? AND contributor = ?").bind(server, id).run();
  } else if (kind === "marks") {
    await env.DB.prepare("DELETE FROM boss_marks WHERE contributor = ?").bind(id).run();
  } else if (kind === "timers") {
    await env.DB.prepare("DELETE FROM boss_timers WHERE contributor = ?").bind(id).run();
  } else {
    await env.DB.prepare("DELETE FROM firsts WHERE server = ? AND contributor = ?").bind(server, id).run();
  }

  return json({ ok: true });
}

// ───────────────────────── shared task rewards ─────────────────────────

const TASKS_FORMAT = "EQOverwatchTasks";
const MAX_TASKS = 20_000;

/** Adds an install's task rewards (once an hour per server, an existing install only). The same reward sent again is not added twice. */
async function tasksUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (!install || !equal(install.key_hash, await sha256(key))) return json({ error: "Share leveling first." }, 403);
  if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);

  const now = Math.floor(Date.now() / 1000);
  const last = await env.DB.prepare("SELECT updated FROM task_uploads WHERE server = ? AND id = ?").bind(server, id).first();
  if (last && now - last.updated < MIN_SECONDS_BETWEEN_SYNC_UPLOADS) {
    return json({ error: "Uploaded in the last hour already.", retryAfter: MIN_SECONDS_BETWEEN_SYNC_UPLOADS - (now - last.updated) }, 429);
  }

  const bytes = new Uint8Array(await request.arrayBuffer());
  if (bytes.length < 20 || bytes.length > MAX_BYTES || bytes[0] !== 0x1f || bytes[1] !== 0x8b) {
    return json({ error: "That isn't a task file." }, 400);
  }

  let file;
  try {
    const stream = new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip"));
    file = JSON.parse(await new Response(stream).text());
  } catch {
    file = null;
  }

  if (!file || file.format !== TASKS_FORMAT || !Array.isArray(file.tasks) || file.tasks.length > MAX_TASKS) {
    return json({ error: "That isn't a task file." }, 400);
  }

  const rows = file.tasks.filter((r) =>
    r && typeof r.n === "string" && r.n.length > 0 && r.n.length <= 128 && typeof r.z === "string" && r.z.length > 0 && r.z.length <= 64
    && Number.isInteger(r.l) && r.l >= 1 && r.l <= 255 && typeof r.x === "number" && r.x >= 0 && r.x <= 1000
    && Number.isInteger(r.a) && r.a >= 0 && r.a <= 100 && Number.isInteger(r.t) && r.t >= LEVELING_OLDEST && r.t <= now + 86400);

  for (const r of rows) r.z = zoneForLevel(cleanZone(r.z), r.l);
  const insert = env.DB.prepare(
    "INSERT OR IGNORE INTO task_rewards (server, contributor, task, zone, level, xp, aa, t) VALUES (?, ?, ?, ?, ?, ?, ?, ?)");
  for (let i = 0; i < rows.length; i += 50) {
    await env.DB.batch(rows.slice(i, i + 50).map((r) => insert.bind(server, id, r.n, r.z, r.l, r.x, r.a, r.t)));
  }

  await env.DB.prepare("INSERT INTO task_uploads (server, id, updated) VALUES (?, ?, ?) ON CONFLICT(server, id) DO UPDATE SET updated = excluded.updated")
    .bind(server, id, now).run();
  return json({ ok: true, added: rows.length });
}

/** Everyone's task rewards on every live and TLP server, summed per server, player, task, zone and level (players numbered, not named). */
async function tasksDownloadAll(env, skip) {
  const set = [...DROP_SERVERS];
  const result = await env.DB.prepare(
    "SELECT server, contributor, task, zone, level, SUM(xp) AS x, SUM(aa) AS a, COUNT(*) AS c FROM task_rewards " +
    `WHERE server IN ${inList(set)} AND contributor <> ? AND contributor NOT IN (SELECT id FROM installs WHERE blocked = 1) ` +
    "GROUP BY server, contributor, task, zone, level").bind(...set, ID.test(skip) ? skip : "").all();
  const numbers = new Map();
  const rows = (result.results || []).map((r) => {
    if (!numbers.has(r.contributor)) numbers.set(r.contributor, numbers.size + 1);
    return { v: r.server, n: r.task, z: r.zone, l: r.level, p: numbers.get(r.contributor), x: r.x, a: r.a, c: r.c };
  });
  return json({ rows, players: numbers.size }, 200, { "Cache-Control": "public, max-age=3600" });
}

// ───────────────────────── shared hot zones ─────────────────────────

const HOT_ZONE_DAYS = 100;
const MAX_HOT_ZONES = 200;

/** Adds hot zones an install's logs showed (an existing install only). The same one sent again is not added twice. */
async function hotZonesUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (!install || !equal(install.key_hash, await sha256(key))) return json({ error: "Share leveling first." }, 403);
  if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);

  const text = await request.text();
  let file;
  try {
    file = text.length <= 65536 ? JSON.parse(text) : null;
  } catch {
    file = null;
  }

  if (!file || !Array.isArray(file.zones) || file.zones.length > MAX_HOT_ZONES) {
    return json({ error: "That isn't a hot zone list." }, 400);
  }

  const now = Math.floor(Date.now() / 1000);
  const oldest = now - HOT_ZONE_DAYS * 86400;
  const rows = file.zones.filter((r) =>
    r && Number.isInteger(r.l) && r.l >= 20 && r.l <= 105 && r.l % 5 === 0 && typeof r.z === "string" && /^[A-Za-z' ]{3,40}$/.test(r.z)
    && Number.isInteger(r.t) && r.t >= oldest && r.t <= now + 3600
    && Number.isInteger(r.d) && (r.d === 0 || (r.d >= r.t && r.d <= now + 3600)));

  const stored = await env.DB.prepare("SELECT COUNT(*) AS n FROM hot_zones WHERE server = ? AND contributor = ?").bind(server, id).first();
  if ((stored?.n || 0) + rows.length > 2000) {
    return json({ error: "Too many hot zones shared lately." }, 429);
  }

  const insert = env.DB.prepare("INSERT OR IGNORE INTO hot_zones (server, contributor, level, zone, seen, done) VALUES (?, ?, ?, ?, ?, ?)");
  await env.DB.batch([
    env.DB.prepare("DELETE FROM hot_zones WHERE server = ? AND contributor = ? AND seen < ?").bind(server, id, oldest),
    ...rows.map((r) => insert.bind(server, id, r.l, r.z, r.t, r.d)),
  ]);
  return json({ ok: true, added: rows.length });
}

/** Per server, level, zone and hour it was seen: the latest time, and the latest a task from it was finished (0: named in chat). */
async function hotZonesDownload(env) {
  const set = [...DROP_SERVERS];
  const result = await env.DB.prepare(
    "SELECT server AS v, level AS l, zone AS z, MAX(seen) AS t, MAX(done) AS d FROM hot_zones " +
    `WHERE server IN ${inList(set)} AND seen >= ? AND contributor NOT IN (SELECT id FROM installs WHERE blocked = 1) ` +
    "GROUP BY server, level, zone, done > 0, seen / 3600").bind(...set, Math.floor(Date.now() / 1000) - HOT_ZONE_DAYS * 86400).all();
  return { zones: result.results || [] };
}

const EXP_LEVELS_FORMAT = "EQOverwatchExpByLevel";
const MAX_EXP_LEVELS = 6000;
const MIN_SECONDS_BETWEEN_EXP_UPLOADS = 20 * 3600;

/** What an install's normal kills gave by level, mob level and zone: one row an install and server, replaced once a day. */
async function expLevelsUpload(request, env, server, id) {
  const auth = await installFor(request, env, id);
  if (auth.error) return auth.error;

  const now = Math.floor(Date.now() / 1000);
  const last = await env.DB.prepare("SELECT updated FROM exp_levels WHERE server = ? AND contributor = ?").bind(server, id).first();
  if (last && now - last.updated < MIN_SECONDS_BETWEEN_EXP_UPLOADS) {
    return json({ error: "Uploaded today already.", retryAfter: MIN_SECONDS_BETWEEN_EXP_UPLOADS - (now - last.updated) }, 429);
  }

  const bytes = new Uint8Array(await request.arrayBuffer());
  let file = null;
  if (bytes.length >= 20 && bytes.length <= 262144 && bytes[0] === 0x1f && bytes[1] === 0x8b) {
    try {
      file = JSON.parse(await new Response(new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip"))).text());
    } catch {
      file = null;
    }
  }

  if (!file || file.format !== EXP_LEVELS_FORMAT || !Array.isArray(file.rows) || file.rows.length > MAX_EXP_LEVELS) {
    return json({ error: "That isn't an exp by level file." }, 400);
  }

  const level = (v) => Number.isInteger(v) && v >= 1 && v <= 200;
  const rows = file.rows.filter((r) => Array.isArray(r) && r.length === 6 && typeof r[0] === "string" && /^[A-Za-z0-9'`,:() -]{3,64}$/.test(r[0])
    && (r[1] === 0 || r[1] === 1 || r[1] === 2) && level(r[2]) && level(r[3]) && Number.isInteger(r[4]) && r[4] > 0 && r[4] < 1e6
    && typeof r[5] === "number" && r[5] > 0 && r[5] < 100);
  await env.DB.prepare(
    "INSERT INTO exp_levels (server, contributor, rated, data, updated) VALUES (?, ?, ?, ?, ?) " +
    "ON CONFLICT(server, contributor) DO UPDATE SET rated = excluded.rated, data = excluded.data, updated = excluded.updated")
    .bind(server, id, file.rated === 1 ? 1 : 0, JSON.stringify(rows), now).run();
  return json({ ok: true, rows: rows.length });
}

/** Everyone's exp by level but the asking install's, as { players: [{ v: server, r: rate known, rows }] }; players are not named or numbered. */
async function expLevelsDownload(env, skip) {
  const set = [...DROP_SERVERS];
  const result = await env.DB.prepare(
    `SELECT server, rated, data FROM exp_levels WHERE server IN ${inList(set)} AND contributor <> ? ` +
    "AND contributor NOT IN (SELECT id FROM installs WHERE blocked = 1) ORDER BY updated DESC LIMIT 1000").bind(...set, skip).all();
  // The rows are stored as checked JSON, so they are passed on as they are.
  const players = (result.results || []).map((r) => `{"v":${JSON.stringify(r.server)},"r":${r.rated ? 1 : 0},"rows":${r.data}}`);
  return new Response(`{"players":[${players.join(",")}]}`, { headers: { "Content-Type": "application/json", "Cache-Control": "no-store" } });
}

const ZEM_FORMAT = "EQOverwatchZem";

/** The ZEM Checklist's kills of the admin's own characters, one row an install, replaced each time. Only reached with the admin key. */
async function zemUpload(request, env, id) {
  const bytes = new Uint8Array(await request.arrayBuffer());
  let file = null;
  if (bytes.length >= 20 && bytes.length <= 262144 && bytes[0] === 0x1f && bytes[1] === 0x8b) {
    try {
      file = JSON.parse(await new Response(new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip"))).text());
    } catch {
      file = null;
    }
  }

  if (!file || file.format !== ZEM_FORMAT || !Array.isArray(file.rows) || file.rows.length > MAX_EXP_LEVELS) {
    return json({ error: "That isn't a ZEM file." }, 400);
  }

  // [server, character (a number), zone, heat (0 not hot, 1 hot), level, mob level, kills, average percent, server's rate known]
  const level = (v) => Number.isInteger(v) && v >= 1 && v <= 200;
  const rows = file.rows.filter((r) => Array.isArray(r) && r.length === 9 && typeof r[0] === "string" && /^[a-z0-9_-]{2,40}$/.test(r[0])
    && Number.isInteger(r[1]) && r[1] >= 1 && r[1] <= MAX_EXP_LEVELS && typeof r[2] === "string" && r[2].length >= 3 && r[2].length <= 80
    && (r[3] === 0 || r[3] === 1) && level(r[4]) && level(r[5]) && Number.isInteger(r[6]) && r[6] > 0 && r[6] < 1e6
    && typeof r[7] === "number" && r[7] > 0 && r[7] < 100 && (r[8] === 0 || r[8] === 1));
  await env.DB.prepare(
    "INSERT INTO zem_kills (contributor, data, updated) VALUES (?, ?, ?) " +
    "ON CONFLICT(contributor) DO UPDATE SET data = excluded.data, updated = excluded.updated")
    .bind(id, JSON.stringify(rows), Math.floor(Date.now() / 1000)).run();
  return json({ ok: true, rows: rows.length });
}

/** The checklist kills of the admin's other installs, as { installs: [rows, ...] }. */
async function zemDownload(env, skip) {
  const result = await env.DB.prepare("SELECT data FROM zem_kills WHERE contributor <> ? ORDER BY updated DESC LIMIT 20").bind(skip).all();
  return new Response(`{"installs":[${(result.results || []).map((r) => r.data).join(",")}]}`,
    { headers: { "Content-Type": "application/json", "Cache-Control": "no-store" } });
}

function count(v) {
  return Number.isInteger(v) && v >= 0 && v < 1e12 ? v : 0;
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ shared mob stats â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

const MOBS_FORMAT = "EQOverwatchMobs";
const LEGENDS_SERVERS = new Set(["erudin", "freeport", "halas", "neriak", "oggok", "paineel", "qeynos", "rivervale"]);
const MOBS_CACHE_SECONDS = 6 * 3600;
const KILLS_SLICE = 20000; // shared fights read at a time when the mob stats are worked out (about 0.06 seconds of database time)
const REGEN_KILLS = 80; // the newest kills of each mob used for its regen

/** One level range a mob and zone (a zone and its raid copy have the same name here). */
function mergeLevels(levels) {
  const out = new Map();
  for (const l of levels) {
    const k = `${l.m.toLowerCase()}|${l.z.toLowerCase()}`;
    const had = out.get(k);
    if (had) out.set(k, { ...had, lo: Math.min(had.lo, l.lo), hi: Math.max(had.hi, l.hi), t: had.t ?? l.t });
    else out.set(k, l);
  }
  return [...out.values()];
}

/** Adds an install's kills (new ones) and replaces its /con level ranges and resist counts. Once a day per server. */
async function mobsUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const now = Math.floor(Date.now() / 1000);
  const hash = await sha256(key);
  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (install) {
    if (!equal(install.key_hash, hash)) return json({ error: "That id belongs to another install." }, 403);
    if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  } else {
    const today = await env.DB.prepare("SELECT new_installs FROM daily WHERE day = ?").bind(day(now)).first();
    if (today && today.new_installs >= MAX_NEW_INSTALLS_PER_DAY) {
      return json({ error: "Too many new installs today. Try again tomorrow." }, 429);
    }
  }

  const last = await env.DB.prepare("SELECT updated FROM mobs_uploads WHERE server = ? AND id = ?").bind(server, id).first();
  if (last && now - last.updated < MIN_SECONDS_BETWEEN_UPLOADS && pacificDay(last.updated) === pacificDay(now)) {
    return json({ error: "Uploaded today already.", retryAfter: secondsToPacificMidnight(now) }, 429);
  }

  const length = Number(request.headers.get("Content-Length") || "0");
  if (length > MAX_BYTES) {
    return json({ error: "That file is too large." }, 413);
  }

  let file;
  try {
    file = JSON.parse(await request.text());
  } catch {
    file = null;
  }

  if (!file || file.format !== MOBS_FORMAT || !Array.isArray(file.kills) || !Array.isArray(file.levels) || !Array.isArray(file.resists)
      || file.kills.length > 50000 || file.levels.length > 20000 || file.resists.length > 20000) {
    return json({ error: "That isn't a mob stats file." }, 400);
  }

  const text = (v) => typeof v === "string" && v.length > 0 && v.length <= 64;
  const kills = file.kills.filter((k) => k && text(k.m) && (k.z === undefined || k.z === null || text(k.z)) && typeof k.s === "number" && k.s > 0 && k.s <= 36000 && count(k.d) > 0
    && Number.isInteger(k.p) && k.p >= 1 && k.p <= 200 && Number.isInteger(k.t) && k.t > now - 5 * 365 * 86400 && k.t <= now + 86400);
  // No player names: /con works on players too, and players can have surnames. A level or resist is kept only for a mob this install
  // has a kill of (in this upload or an earlier one).
  const earlier = await env.DB.prepare("SELECT DISTINCT mob FROM mob_kills WHERE contributor = ?").bind(id).all();
  const killedNames = new Set(kills.map((k) => k.m.toLowerCase()).concat((earlier.results || []).map((r) => String(r.mob).toLowerCase())));
  const mobName = (m) => killedNames.has(m.toLowerCase());
  const levels = mergeLevels(file.levels.filter((l) => l && text(l.m) && text(l.z) && Number.isInteger(l.lo) && Number.isInteger(l.hi)
    && l.lo >= 1 && l.hi <= 255 && l.lo <= l.hi && mobName(l.m))
    .flatMap((l) => zoneForRange(cleanZone(l.z), l.m, l.lo, l.hi).map((part) => ({ ...l, ...part }))));
  for (const k of kills) if (k.z) k.z = fightZone(k.z) || null;
  const placed = kills.filter((k) => k.z).map((k) => ({ kill: k, zone: k.z, mob: k.m, t: k.t }));
  await splitTwinZones(env, placed);
  for (const p of placed) p.kill.z = p.zone;
  // A mob's type from /con (1.31.1): 1 rare + 2 raid mob + 4 weak, 0 a normal mob, null not known.
  const type = (t) => Number.isInteger(t) && t >= 0 && t <= 5 ? t : null;
  const resists = file.resists.filter((r) => r && text(r.m) && Number.isInteger(r.r) && r.r >= 0 && r.r <= 20 && count(r.l) + count(r.x) > 0
    && mobName(r.m));
  // Vendor purchases (item, merchant, zone, price of one in copper): every server has the same prices, so they are pooled. Legends
  // servers have their own.
  const buys = (Array.isArray(file.buys) && file.buys.length <= 20000 && !LEGENDS_SERVERS.has(server) ? file.buys : []).filter((b) => b && text(b.i)
    && text(b.v) && (b.z === undefined || b.z === null || text(b.z)) && count(b.c) > 0 && b.c < 1e10
    && Number.isInteger(b.t) && b.t > now - 10 * 365 * 86400 && b.t <= now + 86400);
  // Spell eras (1.16.3): the earliest expansion (1 = Classic) a spell was seen in on this TLP server, per source (0 drop, 1 merchant,
  // 2 research). The app works the expansion out from the server's unlock days; no names, no times.
  const eras = (Array.isArray(file.eras) && file.eras.length <= 20000 && !LEGENDS_SERVERS.has(server) ? file.eras : []).filter((e) => e && text(e.i)
    && Number.isInteger(e.k) && e.k >= 0 && e.k <= 2 && Number.isInteger(e.x) && e.x >= 1 && e.x <= 60);

  if (!install) {
    await env.DB.batch([
      env.DB.prepare("INSERT INTO installs (id, key_hash, created) VALUES (?, ?, ?) ON CONFLICT(id) DO NOTHING").bind(id, hash, now),
      env.DB.prepare("INSERT INTO daily (day, new_installs) SELECT ?, 1 WHERE changes() > 0 ON CONFLICT(day) DO UPDATE SET new_installs = new_installs + 1").bind(day(now)),
    ]);
  }

  // A kill sent again with its zone (1.14.6 sends old kills again once their zone is found) fills the zone in.
  const kill = env.DB.prepare("INSERT INTO mob_kills (server, contributor, mob, t, seconds, damage, players, zone) VALUES (?, ?, ?, ?, ?, ?, ?, ?) " +
    "ON CONFLICT(server, contributor, mob, t) DO UPDATE SET zone = COALESCE(excluded.zone, mob_kills.zone)");
  const level = env.DB.prepare("INSERT INTO mob_levels (contributor, mob, zone, lo, hi, type) VALUES (?, ?, ?, ?, ?, ?) " +
    "ON CONFLICT(contributor, mob, zone) DO UPDATE SET lo = excluded.lo, hi = excluded.hi, type = COALESCE(excluded.type, mob_levels.type)");
  const resist = env.DB.prepare("INSERT INTO mob_resists (contributor, mob, type, landed, resisted) VALUES (?, ?, ?, ?, ?) " +
    "ON CONFLICT(contributor, mob, type) DO UPDATE SET landed = excluded.landed, resisted = excluded.resisted");
  const buy = env.DB.prepare("INSERT INTO vendor_buys (server, contributor, item, vendor, t, zone, copper) VALUES (?, ?, ?, ?, ?, ?, ?) " +
    "ON CONFLICT(server, contributor, item, vendor, t) DO UPDATE SET zone = COALESCE(excluded.zone, vendor_buys.zone)");
  const era = env.DB.prepare("INSERT INTO spell_eras (server, contributor, item, kind, x) VALUES (?, ?, ?, ?, ?) " +
    "ON CONFLICT(server, contributor, item, kind) DO UPDATE SET x = MIN(excluded.x, spell_eras.x)");
  const statements = kills.map((k) => kill.bind(server, id, k.m, k.t, k.s, k.d, k.p, k.z || null))
    .concat(buys.map((b) => buy.bind(server, id, b.i, b.v, b.t, b.z || null, b.c)))
    .concat(eras.map((e) => era.bind(server, id, e.i, e.k, e.x)))
    .concat(levels.map((l) => level.bind(id, l.m, l.z, l.lo, l.hi, type(l.t))))
    .concat(resists.map((r) => resist.bind(id, r.m, r.r, count(r.l), count(r.x))));
  for (let i = 0; i < statements.length; i += 100) {
    await env.DB.batch(statements.slice(i, i + 100));
  }

  await env.DB.prepare("INSERT INTO mobs_uploads (server, id, updated) VALUES (?, ?, ?) ON CONFLICT(server, id) DO UPDATE SET updated = excluded.updated")
    .bind(server, id, now).run();
  // The worked-out mob stats are kept until they expire (6 hours), not worked out again after every upload: that read every kill each time.
  return json({ ok: true, kills: kills.length, levels: levels.length, resists: resists.length, buys: buys.length, eras: eras.length });
}

const BONUS_KEYS = new Set(["experience", "aa", "loot", "coin", "rare", "respawn", "skill", "faction"]);
const DAY = /^\d{4}-\d{2}-\d{2}$/;

/** Today's and yesterday's Pacific days: bonuses change at midnight Pacific, and a report may come from either side of it. */
function pacificDays() {
  const fmt = (t) => new Intl.DateTimeFormat("en-CA", { timeZone: "America/Los_Angeles", year: "numeric", month: "2-digit", day: "2-digit" }).format(t);
  const now = Date.now();
  return new Set([fmt(now), fmt(now - 86400 * 1000)]);
}

function zoneKey(zone) {
  let name = zone.trim();
  const paren = name.indexOf("(");
  if (paren > 0 && !isNewerName(name)) name = name.slice(0, paren);
  if (/^the /i.test(name)) name = name.slice(4);
  return name.toLowerCase().replace(/[^\p{L}\p{N}]/gu, "");
}

/** Resource Hunter bonuses an install's logs showed. Only new rows are written; each install counts once per zone and day. */
async function bonusesUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const now = Math.floor(Date.now() / 1000);
  const hash = await sha256(key);
  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (install) {
    if (!equal(install.key_hash, hash)) return json({ error: "That id belongs to another install." }, 403);
    if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  } else {
    const today = await env.DB.prepare("SELECT new_installs FROM daily WHERE day = ?").bind(day(now)).first();
    if (today && today.new_installs >= MAX_NEW_INSTALLS_PER_DAY) {
      return json({ error: "Too many new installs today. Try again tomorrow." }, 429);
    }
  }

  if (Number(request.headers.get("Content-Length") || "0") > 64 * 1024) {
    return json({ error: "That is too large." }, 413);
  }

  let file;
  try {
    file = JSON.parse(await request.text());
  } catch {
    file = null;
  }

  if (!file || !Array.isArray(file.bonuses) || file.bonuses.length > 300) {
    return json({ error: "That isn't a bonus list." }, 400);
  }

  const days = pacificDays();
  const rows = file.bonuses.filter((x) => x && typeof x.z === "string" && x.z.length > 0 && x.z.length <= 64 && BONUS_KEYS.has(x.b)
    && typeof x.d === "string" && DAY.test(x.d) && days.has(x.d) && zoneKey(x.z).length > 0);

  if (!install) {
    await env.DB.batch([
      env.DB.prepare("INSERT INTO installs (id, key_hash, created) VALUES (?, ?, ?) ON CONFLICT(id) DO NOTHING").bind(id, hash, now),
      env.DB.prepare("INSERT INTO daily (day, new_installs) SELECT ?, 1 WHERE changes() > 0 ON CONFLICT(day) DO UPDATE SET new_installs = new_installs + 1").bind(day(now)),
    ]);
  }

  const put = env.DB.prepare("INSERT INTO zone_bonuses (server, day, zone_key, zone, bonus, contributor) VALUES (?, ?, ?, ?, ?, ?) " +
    "ON CONFLICT(server, day, zone_key, contributor) DO UPDATE SET bonus = excluded.bonus WHERE bonus <> excluded.bonus");
  const statements = rows.map((x) => put.bind(server, x.d, zoneKey(x.z), x.z, x.b, id));
  for (let i = 0; i < statements.length; i += 100) {
    await env.DB.batch(statements.slice(i, i + 100));
  }

  // Past days are kept: the bonus history.
  return json({ ok: true, bonuses: rows.length });
}

/** A day's zone bonuses on a server: for each zone the bonus most installs reported. Kept at the edge for 5 minutes. */
async function bonusesDownload(request, env, server, wanted) {
  const days = pacificDays();
  const theDay = DAY.test(wanted) && days.has(wanted) ? wanted : [...days].sort()[1];
  const cache = caches.default;
  const cacheKey = new Request(`https://cache.eqoverwatch/bonuses/${server}/${theDay}`);
  const hit = await cache.match(cacheKey);
  if (hit) return hit;

  const best = await playerBonuses(env, server, theDay);
  const response = json({ day: theDay, zones: [...best.values()] }, 200, { "Cache-Control": "public, max-age=300" });
  await cache.put(cacheKey, response.clone());
  return response;
}

/** For each zone (by zone key) the bonus most installs reported that day: { z, b, n }. Blocked installs don't count. */
async function playerBonuses(env, server, day) {
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const counted = (await env.DB.prepare(
    `SELECT zone_key, MIN(zone) AS zone, bonus, COUNT(*) AS n FROM zone_bonuses WHERE server = ? AND day = ? AND contributor NOT IN (${blocked}) ` +
    "GROUP BY zone_key, bonus").bind(server, day).all()).results || [];
  const best = new Map();
  for (const r of counted) {
    const now = best.get(r.zone_key);
    if (!now || r.n > now.n) best.set(r.zone_key, { z: r.zone, b: r.bonus, n: r.n });
  }
  return best;
}

// The websites that track each Resource Hunter server's bonuses, with every zone's level range.
const BONUS_SITES = { frostreaver: "https://frostreaver.zone", fangbreaker: "https://fangbreaker.zone" };

// Each Resource Hunter server's level cap from a day on (Pacific), as in the app's TLP table (original cap of the newest expansion).
const LEVEL_CAPS = {
  frostreaver: [["2026-05-27", 60], ["2027-02-04", 65], ["2027-06-24", 70], ["2027-10-14", 75], ["2028-02-03", 80], ["2028-03-30", 85],
    ["2028-07-20", 90], ["2028-09-14", 95], ["2028-11-09", 100], ["2029-03-01", 105], ["2029-08-16", 110], ["2029-12-06", 115],
    ["2030-03-28", 120], ["2030-07-18", 125]],
  fangbreaker: [["2025-05-28", 50], ["2025-07-24", 51], ["2025-09-18", 55], ["2025-11-13", 60], ["2026-02-05", 65], ["2026-07-23", 70],
    ["2027-02-04", 75], ["2027-06-24", 80], ["2027-09-16", 85], ["2028-02-03", 90], ["2028-04-27", 95], ["2028-07-20", 100],
    ["2028-12-07", 105], ["2029-06-21", 110], ["2029-11-08", 115], ["2030-03-28", 120], ["2030-08-15", 125]],
};

function levelCap(server, day) {
  let cap = null;
  for (const [from, c] of LEVEL_CAPS[server] || []) if (from <= day) cap = c;
  return cap;
}

/** Today's zones on the server's tracking website: zone key -> { z, b, min, max } (b is null when nobody confirmed it). Empty when it can't be read. */
async function siteBonuses(server, day) {
  const site = BONUS_SITES[server];
  const zones = new Map();
  if (!site) return zones;
  try {
    const r = await fetch(`${site}/api/servers/${server}/bonuses/today`, { cf: { cacheTtl: 300, cacheEverything: true }, signal: AbortSignal.timeout(5000) });
    if (!r.ok) return zones;
    const data = (await r.json()).data;
    for (const x of Array.isArray(data) ? data : []) {
      if (!x || typeof x.name !== "string" || !x.name || x.bonusDate !== day) continue;
      const key = String(x.bonus || "").toLowerCase();
      const b = String(x.state || "").toUpperCase() === "ACTIVE" ? (key === "tradeskill" ? "skill" : key) : null;
      zones.set(zoneKey(x.name), { z: x.name, b, min: Number(x.minLevel) || 0, max: Number(x.maxLevel) || 0 });
    }
  } catch {
    // the website is down or changed: players' reports only
  }
  return zones;
}

/** Keeps each day's zone bonuses from the bonus website (once a day per server), so the phone page can show a zone's bonus history. */
async function recordSiteBonuses(env) {
  const day = [...pacificDays()].sort()[1];
  for (const server of Object.keys(BONUS_SITES)) {
    const key = `bonus_day_${server}`;
    const done = await env.DB.prepare("SELECT value FROM meta WHERE key = ?").bind(key).first();
    if (done && done.value === day) continue;
    const site = await siteBonuses(server, day);
    if (site.size === 0) continue;
    const writes = [];
    for (const [zk, z] of site) {
      if (z.b && z.b !== "none") writes.push(env.DB.prepare("INSERT OR IGNORE INTO bonus_days (server, day, zone_key, zone, bonus, lo, hi) VALUES (?, ?, ?, ?, ?, ?, ?)")
        .bind(server, day, zk, z.z, z.b, z.min, z.max));
    }
    writes.push(env.DB.prepare("INSERT INTO meta (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value").bind(key, day));
    await env.DB.batch(writes);
  }
}

/** Every zone bonus today: players' reports, and the bonus website for zones nobody reported (with its level ranges). */
async function allBonuses(env, server) {
  const day = [...pacificDays()].sort()[1];
  const cache = caches.default;
  const cacheKey = new Request(`https://cache.eqoverwatch/bonuses-all/${server}/${day}`);
  const hit = await cache.match(cacheKey);
  if (hit) return hit;

  const [players, site] = await Promise.all([playerBonuses(env, server, day), siteBonuses(server, day)]);
  const zones = [];
  for (const [key, p] of players) { const s = site.get(key); zones.push({ z: p.z, b: p.b, lo: s ? s.min : 0, hi: s ? s.max : 0 }); }
  for (const [key, s] of site) if (!players.has(key) && s.b && s.b !== "none") zones.push({ z: s.z, b: s.b, lo: s.min, hi: s.max });
  const order = ["experience", "aa", "loot", "rare", "coin", "respawn", "skill", "faction"];
  zones.sort((a, b) => (order.indexOf(a.b) - order.indexOf(b.b)) || a.z.localeCompare(b.z));
  const response = json({ day, zones }, 200, { "Cache-Control": "public, max-age=300" });
  await cache.put(cacheKey, response.clone());
  return response;
}

/** A zone's bonuses over the last 30 days (the bonus website's daily list and players' reports) and their sizes where measured. */
async function bonusHistory(env, server, zone) {
  const zk = zoneKey(zone);
  if (!zk || zone.length > 64) return json({ error: "Bad zone." }, 400);
  const cache = caches.default;
  const cacheKey = new Request(`https://cache.eqoverwatch/bonus-history/${server}/${zk}`);
  const hit = await cache.match(cacheKey);
  if (hit) return hit;

  const since = new Intl.DateTimeFormat("en-CA", { timeZone: "America/Los_Angeles", year: "numeric", month: "2-digit", day: "2-digit" })
    .format(Date.now() - 30 * 86400 * 1000);
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const [site, players, sizes] = await Promise.all([
    env.DB.prepare("SELECT day, bonus FROM bonus_days WHERE server = ? AND zone_key = ? AND day > ?").bind(server, zk, since).all(),
    env.DB.prepare(`SELECT day, bonus, COUNT(*) AS n FROM zone_bonuses WHERE server = ? AND zone_key = ? AND day > ? AND contributor NOT IN (${blocked}) GROUP BY day, bonus`)
      .bind(server, zk, since).all(),
    env.DB.prepare(`SELECT day, kind, size FROM bonus_sizes WHERE server = ? AND zone_key = ? AND day > ? AND contributor NOT IN (${blocked})`)
      .bind(server, zk, since).all(),
  ]);
  const days = new Map();
  for (const r of site.results || []) days.set(r.day, { d: r.day, b: r.bonus, n: 0 });
  for (const r of players.results || []) { const d = days.get(r.day); if (!d || r.n > d.n) days.set(r.day, { d: r.day, b: r.bonus, n: r.n }); }
  const measured = new Map();
  for (const r of sizes.results || []) { const k = r.day; if (!measured.has(k)) measured.set(k, []); measured.get(k).push(r.size); }
  const out = [...days.values()].map((d) => ({ d: d.d, b: d.b, m: measured.has(d.d) ? median(measured.get(d.d)) : 0 })).sort((a, b) => a.d.localeCompare(b.d));
  const response = json({ zone, since, days: out }, 200, { "Cache-Control": "public, max-age=1800" });
  await cache.put(cacheKey, response.clone());
  return response;
}

/**
 * The phone page's line: today's XP and AA zones for a character at the server's level cap. Players' reports win; the website fills in
 * zones nobody reported and gives the level ranges (without the website, players' XP/AA zones show unfiltered). Kept at the edge for 5 minutes.
 */
async function topBonuses(env, server) {
  const day = [...pacificDays()].sort()[1];
  const cache = caches.default;
  const cacheKey = new Request(`https://cache.eqoverwatch/bonuses-top/${server}/${day}`);
  const hit = await cache.match(cacheKey);
  if (hit) return hit;

  const [players, site] = await Promise.all([playerBonuses(env, server, day), siteBonuses(server, day)]);
  const cap = levelCap(server, day);
  const fits = (key) => {
    if (site.size === 0 || cap === null) return true;
    const s = site.get(key);
    return !!s && s.min <= cap && s.max >= cap;
  };
  const wanted = (b) => b === "experience" || b === "aa";

  const zones = [];
  for (const [key, p] of players) if (wanted(p.b) && fits(key)) zones.push(p);
  for (const [key, s] of site) if (!players.has(key) && wanted(s.b) && fits(key)) zones.push({ z: s.z, b: s.b, n: 0 });
  zones.sort((a, b) => (a.b === b.b ? a.z.localeCompare(b.z) : a.b === "experience" ? -1 : 1));

  const response = json({ day, cap, zones }, 200, { "Cache-Control": "public, max-age=300" });
  await cache.put(cacheKey, response.clone());
  return response;
}

/** An install's Gate totals on a server (completed casts and collapses of all its characters there), replacing its earlier totals. */
async function gatesUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (!install) return json({ error: "Share something else first." }, 403);
  if (!equal(install.key_hash, await sha256(key))) return json({ error: "That id belongs to another install." }, 403);
  if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);

  let file;
  try {
    file = JSON.parse(await request.text());
  } catch {
    file = null;
  }

  const g = file && Number.isInteger(file.g) ? file.g : -1;
  const c = file && Number.isInteger(file.c) ? file.c : -1;
  if (g < 0 || c < 0 || g > 1000000 || c > g) {
    return json({ error: "Those aren't Gate totals." }, 400);
  }

  await env.DB.prepare("INSERT INTO gate_totals (server, contributor, gated, collapsed) VALUES (?, ?, ?, ?) " +
    "ON CONFLICT(server, contributor) DO UPDATE SET gated = excluded.gated, collapsed = excluded.collapsed").bind(server, id, g, c).run();
  return json({ ok: true });
}

/** Everyone's Gate totals on a server. Kept at the edge for an hour. */
async function gatesDownload(env, server) {
  const cache = caches.default;
  const cacheKey = new Request(`https://cache.eqoverwatch/gates/${server}`);
  const hit = await cache.match(cacheKey);
  if (hit) return hit;

  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const row = await env.DB.prepare(
    `SELECT COALESCE(SUM(gated), 0) AS g, COALESCE(SUM(collapsed), 0) AS c, COUNT(*) AS n FROM gate_totals WHERE server = ? AND contributor NOT IN (${blocked})`)
    .bind(server).first();
  const response = json({ g: row ? row.g : 0, c: row ? row.c : 0, n: row ? row.n : 0 }, 200, { "Cache-Control": "public, max-age=3600" });
  await cache.put(cacheKey, response.clone());
  return response;
}

/** An install's best plat per hour in each zone on a server (a day with at least 30 minutes of hunting), replacing its earlier rates. */
async function platUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  if (server.includes("legend")) {
    return json({ ok: true }); // Legends data is not kept
  }

  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (!install) return json({ error: "Share something else first." }, 403);
  if (!equal(install.key_hash, await sha256(key))) return json({ error: "That id belongs to another install." }, 403);
  if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  if (Number(request.headers.get("Content-Length") || "0") > 64 * 1024) {
    return json({ error: "That is too large." }, 413);
  }

  let file;
  try {
    file = JSON.parse(await request.text());
  } catch {
    file = null;
  }

  const zones = file && Array.isArray(file.zones) ? file.zones : null;
  if (!zones || zones.length > 400) {
    return json({ error: "Those aren't plat rates." }, 400);
  }

  const rows = [];
  for (const z of zones) {
    const name = z && typeof z.z === "string" ? cleanZone(z.z) : "";
    const rate = z && Number.isInteger(z.r) ? z.r : -1;
    const hours = z && typeof z.h === "number" ? z.h : -1;
    if (name.length === 0 || name.length > 64 || rate < 0 || rate > 100000 || hours < 0.5 || hours > 24) continue;
    rows.push([name, rate, hours]);
  }

  const statements = [env.DB.prepare("DELETE FROM plat_rates WHERE server = ? AND contributor = ?").bind(server, id)];
  for (const [name, rate, hours] of rows) {
    statements.push(env.DB.prepare("INSERT INTO plat_rates (server, contributor, zone, rate, hours) VALUES (?, ?, ?, ?, ?) " +
      "ON CONFLICT(server, contributor, zone) DO UPDATE SET rate = MAX(rate, excluded.rate), hours = excluded.hours").bind(server, id, name, rate, hours));
  }

  await env.DB.batch(statements);
  await caches.default.delete(new Request(`https://cache.eqoverwatch/plat/${server}`));
  return json({ ok: true, zones: rows.length });
}

/** Takes an install's plat per hour off a server. */
async function platDelete(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const install = await env.DB.prepare("SELECT key_hash FROM installs WHERE id = ?").bind(id).first();
  if (!install) return json({ ok: true, zones: 0 });
  if (!equal(install.key_hash, await sha256(key))) return json({ error: "That id belongs to another install." }, 403);
  const result = await env.DB.prepare("DELETE FROM plat_rates WHERE server = ? AND contributor = ?").bind(server, id).run();
  await caches.default.delete(new Request(`https://cache.eqoverwatch/plat/${server}`));
  return json({ ok: true, zones: result.meta?.changes || 0 });
}

/** The highest plat per hour anyone shared for each zone on a server. Kept at the edge for an hour. */
async function platDownload(env, server) {
  const cache = caches.default;
  const cacheKey = new Request(`https://cache.eqoverwatch/plat/${server}`);
  const hit = await cache.match(cacheKey);
  if (hit) return hit;

  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const result = await env.DB.prepare(
    `SELECT zone AS z, MAX(rate) AS r FROM plat_rates WHERE server = ? AND contributor NOT IN (${blocked}) GROUP BY zone ORDER BY zone`)
    .bind(server).all();
  const response = json({ zones: result.results || [] }, 200, { "Cache-Control": "public, max-age=3600" });
  await cache.put(cacheKey, response.clone());
  return response;
}

const SIZE_KINDS = new Set(["xp", "aa", "coin"]);

/** Bonus sizes an install measured from its own leveling (recent days only; sizes outside -50% to +500% are dropped). */
async function sizesUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (!install) return json({ error: "Share zone bonuses first." }, 403);
  if (!equal(install.key_hash, await sha256(key))) return json({ error: "That id belongs to another install." }, 403);
  if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  if (Number(request.headers.get("Content-Length") || "0") > 64 * 1024) {
    return json({ error: "That is too large." }, 413);
  }

  let file;
  try {
    file = JSON.parse(await request.text());
  } catch {
    file = null;
  }

  if (!file || !Array.isArray(file.sizes) || file.sizes.length > 300) {
    return json({ error: "That isn't a size list." }, 400);
  }

  const oldest = "2020-01-01"; // sizes are kept for good
  const rows = file.sizes.filter((x) => x && typeof x.z === "string" && x.z.length > 0 && x.z.length <= 64 && zoneKey(x.z).length > 0
    && SIZE_KINDS.has(x.k) && typeof x.d === "string" && DAY.test(x.d) && x.d >= oldest
    && typeof x.s === "number" && Number.isFinite(x.s) && x.s >= -50 && x.s <= 500);
  const put = env.DB.prepare("INSERT INTO bonus_sizes (server, day, zone_key, zone, kind, size, contributor) VALUES (?, ?, ?, ?, ?, ?, ?) " +
    "ON CONFLICT(server, day, zone_key, kind, contributor) DO UPDATE SET size = excluded.size");
  const statements = rows.map((x) => put.bind(server, x.d, zoneKey(x.z), x.z, x.k, Math.round(x.s * 10) / 10, id));
  for (let i = 0; i < statements.length; i += 100) {
    await env.DB.batch(statements.slice(i, i + 100));
  }

  return json({ ok: true, sizes: rows.length });
}

/** Median bonus sizes: every zone on one day, or one zone on every day. Kept at the edge for 5 minutes. */
async function sizesDownload(env, server, wantedDay, wantedZone) {
  const zone = zoneKey(wantedZone || "");
  const theDay = DAY.test(wantedDay) ? wantedDay : "";
  if (!zone && !theDay) return json({ error: "Give a day or a zone." }, 400);
  const cache = caches.default;
  const cacheKey = new Request(`https://cache.eqoverwatch/bonus-sizes/${server}/${zone ? "zone/" + zone : "day/" + theDay}`);
  const hit = await cache.match(cacheKey);
  if (hit) return hit;

  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const rows = (await env.DB.prepare(
    `SELECT day, zone_key, zone, kind, size FROM bonus_sizes WHERE server = ? AND ${zone ? "zone_key = ?" : "day = ?"} AND contributor NOT IN (${blocked})`)
    .bind(server, zone || theDay).all()).results || [];
  const groups = new Map();
  for (const r of rows) {
    const k = `${r.day}|${r.zone_key}|${r.kind}`;
    const g = groups.get(k) || { d: r.day, z: r.zone, k: r.kind, all: [] };
    g.all.push(r.size);
    groups.set(k, g);
  }

  const sizes = [...groups.values()].map((g) => zone ? { d: g.d, k: g.k, m: median(g.all), n: g.all.length } : { z: g.z, k: g.k, m: median(g.all), n: g.all.length });
  const body = zone ? { zone: wantedZone, sizes } : { day: theDay, sizes };
  const response = json(body, 200, { "Cache-Control": "public, max-age=300" });
  await cache.put(cacheKey, response.clone());
  return response;
}

/** Removed mob stats: the 10-minute job works every server's files out again on its next run (they are kept until then). */
async function clearMobsCache(env) {
  await env.FILES.delete("mobs/_built");
}

/**
 * Pooled regen/HP per mob and zone (a mob has the same hit points on every server, but one name can be different mobs in different
 * zones; kills sent without a zone are pooled on their own), levels and resists over every server, and the best kills on this server.
 * Worked out at most every 6 hours.
 */
async function mobsDownload(env, server) {
  const cacheKey = `mobs/${server}`;
  const cached = await env.FILES.get(cacheKey);
  if (cached) {
    return new Response(cached, { status: 200, headers: { "Content-Type": "application/json" } });
  }

  // Every server's file comes from one read of the shared tables (it read every kill once per server before 1.26.0), and all of them
  // are stored at once, so an app downloading for many servers in a row finds the rest ready.
  const none = await env.FILES.get("mobs/_none");
  if (none) {
    return new Response(none, { status: 200, headers: { "Content-Type": "application/json" } });
  }
  if (!mobsBuilding) mobsBuilding = buildAllMobs(env).finally(() => { mobsBuilding = null; });
  const built = await mobsBuilding;
  const body = built.make(built.servers.has(server) ? server : "");
  return new Response(body, { status: 200, headers: { "Content-Type": "application/json" } });
}

let mobsBuilding = null;

/** One row per mob and zone from rows per mob, zone and type: the whole level range, and the type most installs gave (t left out when none did). */
function poolLevels(rows) {
  const pooled = new Map();
  for (const r of rows) {
    const key = r.m.toLowerCase() + "|" + r.z.toLowerCase();
    let p = pooled.get(key);
    if (!p) pooled.set(key, p = { row: { m: r.m, z: r.z, lo: r.lo, hi: r.hi }, n: 0 });
    p.row.lo = Math.min(p.row.lo, r.lo);
    p.row.hi = Math.max(p.row.hi, r.hi);
    // On a tie a type wins over "normal".
    if (r.t !== null && (r.n > p.n || (r.n === p.n && p.row.t === 0))) {
      p.row.t = r.t;
      p.n = r.n;
    }
  }
  return [...pooled.values()].map((p) => p.row);
}

/**
 * Every server's mob stats file (key "" is a server with no kills or purchases of its own), saved in the cache. Returns what makes a
 * server's file again, and the servers that have one of their own.
 */
async function buildAllMobs(env) {
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const byZone = new Map(); // mob key and zone -> { mob, zone, kills: newest first, t: the newest }
  const bestBy = new Map(); // server -> mob key -> { mob, f, dps, t }
  const newestFirst = (a, b) => b.t - a.t || a.id - b.id;
  // A slice of kills at a time, in the order they are stored: read and sorted in one go, a quarter million rows kept the database
  // busy for six seconds and overloaded it.
  const top = (await env.DB.prepare("SELECT MAX(rowid) AS m FROM mob_kills").first())?.m || 0;
  for (let from = 0; from < top; from += KILLS_SLICE) {
    const { results: slice } = await env.DB.prepare(
      `SELECT rowid AS id, mob, t, seconds, damage, server, zone FROM mob_kills WHERE rowid > ? AND rowid <= ? AND contributor NOT IN (${blocked})`)
      .bind(from, from + KILLS_SLICE).all();
    for (const k of slice || []) {
      const key = k.mob.toLowerCase();
      const zkey = key + "|" + (k.zone || "").toLowerCase();
      if (!byZone.has(zkey)) byZone.set(zkey, { kills: [] });
      const z = byZone.get(zkey);
      z.kills.push({ id: k.id, t: k.t, mob: k.mob, zone: k.zone, seconds: k.seconds, damage: k.damage });
      if (z.kills.length >= REGEN_KILLS * 3) z.kills = z.kills.sort(newestFirst).slice(0, REGEN_KILLS);
      if (k.seconds > 0) {
        if (!bestBy.has(k.server)) bestBy.set(k.server, new Map());
        const mobs = bestBy.get(k.server);
        const dps = k.damage / k.seconds;
        const m = mobs.get(key);
        if (!m) mobs.set(key, { mob: k.mob, f: k.seconds, dps, t: k.t });
        else {
          m.f = Math.min(m.f, k.seconds);
          m.dps = Math.max(m.dps, dps);
          if (k.t >= m.t) { m.t = k.t; m.mob = k.mob; }
        }
      }
    }
  }

  for (const z of byZone.values()) {
    z.kills = z.kills.sort(newestFirst).slice(0, REGEN_KILLS);
    z.mob = z.kills[0].mob; // written the way its newest kill has it
    z.zone = z.kills[0].zone || null;
  }

  const regen = [];
  for (const z of byZone.values()) {
    const r = estimateRegen(z.kills.map((k) => [k.seconds, k.damage]), true);
    if (r) {
      const row = { m: z.mob, r: Math.round(r.regen * 10) / 10, hp: r.hp, k: r.kills };
      if (z.zone) row.z = z.zone;
      if (!r.regenKnown) row.rk = false;
      regen.push(row);
    }
  }

  const levels = poolLevels((await env.DB.prepare(
    `SELECT mob AS m, zone AS z, type AS t, MIN(lo) AS lo, MAX(hi) AS hi, COUNT(*) AS n FROM mob_levels WHERE contributor NOT IN (${blocked}) GROUP BY mob, zone, type`).all()).results || []);
  const resists = ((await env.DB.prepare(
    `SELECT mob AS m, type AS r, SUM(landed) AS l, SUM(resisted) AS x FROM mob_resists WHERE contributor NOT IN (${blocked}) GROUP BY mob, type`).all()).results || []);
  // Each vendor's median price of one of each item, with how many purchases it comes from (prices differ by faction and charisma).
  const buyRows = ((await env.DB.prepare(
    `SELECT item, vendor, zone, copper, server FROM vendor_buys WHERE contributor NOT IN (${blocked}) ORDER BY item, vendor`).all()).results || []);
  // vendors: every server pooled (what apps before 1.16.3 read); here: only purchases on this server, so a merchant from another
  // server's era never shows.
  const pool = (rows) => {
    const byVendor = new Map();
    for (const b of rows) {
      const key = b.item.toLowerCase() + "|" + b.vendor.toLowerCase();
      if (!byVendor.has(key)) byVendor.set(key, { i: b.item, v: b.vendor, zones: new Map(), prices: [] });
      const v = byVendor.get(key);
      v.prices.push(b.copper);
      if (b.zone) v.zones.set(b.zone, (v.zones.get(b.zone) || 0) + 1);
    }
    const out = [];
    for (const v of byVendor.values()) {
      const row = { i: v.i, v: v.v, p: Math.round(median(v.prices)), n: v.prices.length };
      const zone = [...v.zones.entries()].sort((a, b) => b[1] - a[1])[0];
      if (zone) row.z = zone[0];
      out.push(row);
    }
    return out;
  };
  const vendors = pool(buyRows);
  const buysBy = new Map();
  for (const b of buyRows) {
    if (!buysBy.has(b.server)) buysBy.set(b.server, []);
    buysBy.get(b.server).push(b);
  }
  // Each spell's earliest expansion per source over every TLP server (k: 0 drop, 1 merchant, 2 research).
  const eras = ((await env.DB.prepare(
    `SELECT item AS i, kind AS k, MIN(x) AS x FROM spell_eras WHERE contributor NOT IN (${blocked}) GROUP BY item COLLATE NOCASE, kind`).all()).results || []);

  const updated = Math.floor(Date.now() / 1000);
  const fileFor = (s) => {
    const best = [...(bestBy.get(s) || new Map()).values()].map((m) => ({ m: m.mob, f: Math.round(m.f * 10) / 10, dps: Math.round(m.dps) }));
    return JSON.stringify({ regen, levels, resists, best, vendors, here: pool(buysBy.get(s) || []), eras, updated });
  };
  // One file at a time: each is about 3 MB, and making and saving them all at once ran past the worker's memory limit, so none was
  // saved and every download worked them all out again from the database. Kept an hour past the next rebuild (backgroundStep works
  // them out again after five hours), so a download rarely has to wait.
  let saved = 0;
  const servers = new Set([...bestBy.keys(), ...buysBy.keys()]);
  for (const s of ["", ...servers]) {
    try {
      await env.FILES.put(`mobs/${s || "_none"}`, fileFor(s), { expirationTtl: MOBS_CACHE_SECONDS + 3600 });
      saved++;
    } catch (err) {
      console.error("mob stats file not saved", s, String(err && err.message || err));
    }
  }
  if (saved > 0) await env.FILES.put("mobs/_built", String(updated)).catch(() => {});
  return { make: fileFor, servers };
}

/**
 * A mob's regen and hit points from kills of different lengths, the same way the app works it out: leave out kills that saw only part
 * of the damage, take the median of the pairwise slopes, and give nothing when the kills disagree. [seconds, damage] pairs. With
 * hpOnly, kills that all took about as long still give the hit points (regenKnown false).
 */
function estimateRegen(kills, hpOnly = false) {
  const all = kills.filter(([s, d]) => s >= 5 && d > 0);
  if (all.length < 3) return null;
  const fast = [...all].sort((a, b) => a[0] - b[0]).slice(0, Math.max(3, Math.floor(all.length / 3))).map((k) => k[1]).sort((a, b) => a - b);
  const complete = fast[Math.floor(0.75 * (fast.length - 1))];
  const kept = all.filter(([, d]) => d >= 0.85 * complete);
  if (kept.length < 3) return null;
  const times = kept.map((k) => k[0]);
  if (Math.max(...times) - Math.min(...times) < 30) {
    if (!hpOnly) return null;
    const damage = median(kept.map((k) => k[1]));
    const off = median(kept.map((k) => Math.abs(k[1] - damage)));
    return damage <= 0 || off > 0.15 * damage ? null : { regen: 0, hp: Math.round(damage), kills: kept.length, regenKnown: false };
  }
  const slopes = [];
  for (let i = 0; i < kept.length; i++) {
    for (let j = i + 1; j < kept.length; j++) {
      const dt = kept[j][0] - kept[i][0];
      if (Math.abs(dt) >= 10) slopes.push((kept[j][1] - kept[i][1]) / dt);
    }
  }

  if (slopes.length === 0) return null;
  const regen = Math.max(0, median(slopes));
  const hp = median(kept.map(([s, d]) => d - regen * s));
  const spread = median(kept.map(([s, d]) => Math.abs(d - regen * s - hp)));
  if (hp <= 0 || spread > 0.15 * hp) return null;
  return { regen, hp: Math.round(hp), kills: kept.length, regenKnown: true };
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ Server First â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

const FIRSTS_FORMAT = "EQOverwatchFirsts";
const MAX_FIRSTS_PER_DAY = 200;
const VERIFIED_SECONDS = 2 * 86400; // a kill shared later than this is only the earliest known, not a verified first
const SAME_FIGHT_SECONDS = 600; // fights of one mob closer than this are the same fight logged by several installs
const NAME = /^[A-Za-z]{2,32}$/;

/** Adds an install's raid fights (with names and guilds: the player turned this on after a warning). */
async function firstsUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const now = Math.floor(Date.now() / 1000);
  const hash = await sha256(key);
  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (install) {
    if (!equal(install.key_hash, hash)) return json({ error: "That id belongs to another install." }, 403);
    if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  } else {
    const today = await env.DB.prepare("SELECT new_installs FROM daily WHERE day = ?").bind(day(now)).first();
    if (today && today.new_installs >= MAX_NEW_INSTALLS_PER_DAY) {
      return json({ error: "Too many new installs today. Try again tomorrow." }, 429);
    }
  }

  const length = Number(request.headers.get("Content-Length") || "0");
  if (length > MAX_BYTES) {
    return json({ error: "That file is too large." }, 413);
  }

  let file;
  try {
    file = JSON.parse(await request.text());
  } catch {
    file = null;
  }

  if (!file || file.format !== FIRSTS_FORMAT || !Array.isArray(file.fights) || file.fights.length > 50) {
    return json({ error: "That isn't a Server First file." }, 400);
  }

  const sent = await env.DB.prepare("SELECT COUNT(*) AS n FROM firsts WHERE server = ? AND contributor = ? AND received > ?")
    .bind(server, id, now - 86400).first();
  if (sent && sent.n >= MAX_FIRSTS_PER_DAY) {
    return json({ error: "Too many fights shared today." }, 429);
  }

  let fights = file.fights.filter((f) =>
    f && typeof f.m === "string" && f.m.length > 0 && f.m.length <= 64 && Number.isInteger(f.s) && f.s > now - 5 * 365 * 86400 && f.s <= now + 86400
    && typeof f.l === "number" && f.l > 0 && f.l <= 36000 && typeof f.k === "boolean" && Array.isArray(f.p) && f.p.length >= 1 && f.p.length <= 120
    && f.p.every((p) => p && NAME.test(p.n) && typeof p.g === "string" && p.g.length <= 64 && typeof p.c === "string" && p.c.length <= 24
      && [p.d, p.h, p.t, p.x].every((v) => Number.isInteger(v) && v >= 0 && v < 1e12)));

  if (!install) {
    await env.DB.batch([
      env.DB.prepare("INSERT INTO installs (id, key_hash, created) VALUES (?, ?, ?) ON CONFLICT(id) DO NOTHING").bind(id, hash, now),
      env.DB.prepare("INSERT INTO daily (day, new_installs) SELECT ?, 1 WHERE changes() > 0 ON CONFLICT(day) DO UPDATE SET new_installs = new_installs + 1").bind(day(now)),
    ]);
  }

  const everywhere = (await blockedMobs(env)).everywhere;
  fights = fights.filter((f) => !everywhere.has(f.m.trim().toLowerCase()));
  const insert = env.DB.prepare(
    "INSERT OR IGNORE INTO firsts (server, contributor, mob, t, seconds, killed, players, received, data) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)");
  if (fights.length > 0) {
    await env.DB.batch(fights.map((f) => insert.bind(server, id, f.m, f.s, f.l, f.k ? 1 : 0, f.p.length, now,
      JSON.stringify({ m: f.m, s: f.s, l: f.l, k: f.k, p: f.p.map((p) => ({ n: p.n, g: p.g, c: p.c, d: p.d, h: p.h, t: p.t, x: p.x })) }))));
  }

  return json({ ok: true, added: fights.length });
}

/** Each mob's first kill on the server (verified or earliest known), the raid targets nobody has killed, and class benchmarks. */
async function firstsDownload(env, server, me) {
  const result = await env.DB.prepare(
    "SELECT contributor, mob, t, killed, players, received, data FROM firsts WHERE server = ? " +
    "AND contributor NOT IN (SELECT id FROM installs WHERE blocked = 1) ORDER BY mob, t").bind(server).all();
  const byMob = new Map();
  const everywhere = (await blockedMobs(env)).everywhere;
  for (const r of result.results || []) {
    const key = r.mob.toLowerCase();
    if (everywhere.has(key)) continue; // not a raid boss
    if (!byMob.has(key)) byMob.set(key, []);
    byMob.get(key).push(r);
  }

  const firsts = [];
  const benchmarks = [];
  for (const rows of byMob.values()) {
    // the same fight logged by several installs is one fight
    const fights = [];
    for (const r of rows) {
      const last = fights[fights.length - 1];
      if (last && r.t - last.t <= SAME_FIGHT_SECONDS) last.rows.push(r);
      else fights.push({ t: r.t, rows: [r] });
    }

    for (const f of fights) {
      f.killed = f.rows.some((r) => r.killed === 1);
      f.best = f.rows.reduce((a, b) => (b.players > a.players ? b : a));
      f.verified = f.rows.some((r) => r.killed === 1 && r.received - r.t <= VERIFIED_SECONDS);
      f.contributors = new Set(f.rows.map((r) => r.contributor));
    }

    const kills = fights.filter((f) => f.killed);
    const mob = rows[0].mob;
    if (kills.length === 0) {
      firsts.push({ mob, first: 0, verified: false, witnesses: 0, mine: false, fight: null });
    } else {
      const first = kills.find((f) => f.verified) || kills[0];
      firsts.push({
        mob, first: first.t, verified: first.verified, witnesses: first.contributors.size,
        mine: ID.test(me) && first.contributors.has(me), fight: JSON.parse(first.best.data),
      });
    }

    // how each class does on this boss across every kill
    const byClass = new Map();
    for (const f of kills) {
      const d = JSON.parse(f.best.data);
      const seconds = Math.max(1, d.l);
      for (const p of d.p) {
        if (!p.c) continue;
        if (!byClass.has(p.c)) byClass.set(p.c, { fights: 0, dps: [], hps: [], taken: [] });
        const c = byClass.get(p.c);
        c.fights++;
        if (p.d > 0) c.dps.push(p.d / seconds);
        if (p.h > 0) c.hps.push(p.h / seconds);
        if (p.t > 0) c.taken.push(p.t / seconds);
      }
    }

    for (const [cls, c] of byClass) {
      if (c.dps.length + c.hps.length < 3) continue;
      benchmarks.push({ mob, class: cls, fights: c.fights, dps: deciles(c.dps), top: topTen(c.dps), hps: median(c.hps), taken: median(c.taken) });
    }
  }

  firsts.sort((a, b) => (a.first || Infinity) - (b.first || Infinity));
  return json({ firsts, benchmarks, updated: Math.floor(Date.now() / 1000) }, 200, { "Cache-Control": "private, max-age=300" });
}

// ───────────────────────── Server Class Ranking ─────────────────────────
// An install that chose to take part sends its own characters' damage on raid boss kills (name, class, boss, zone, expansion, start,
// length, damage, and the damage the raid did to the boss in its log). Only kills while the boss's expansion was the server's newest
// are sent, so an expansion's ranking stops changing once the next one opens.

const RANKING_FORMAT = "EQOverwatchRanking";
const MAX_RANKING_PER_DAY = 5000; // old logs read in send past expansions' kills at once
const RANKING_MIN_SECONDS = 120; // shorter fights don't count (a raid kills trash faster)
const RANKING_MIN_SEEN = 0.75; // the log must have seen the raid do this share of the boss's hit points
const RANKING_MIN_BOSSES = 3; // bosses a player needs for a score
const RANKING_TOP = 10;
const RANKING_SUMMARY_MIN = 5;

async function rankingUpload(request, env, server, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const now = Math.floor(Date.now() / 1000);
  const hash = await sha256(key);
  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (install) {
    if (!equal(install.key_hash, hash)) return json({ error: "That id belongs to another install." }, 403);
    if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  } else {
    const today = await env.DB.prepare("SELECT new_installs FROM daily WHERE day = ?").bind(day(now)).first();
    if (today && today.new_installs >= MAX_NEW_INSTALLS_PER_DAY) {
      return json({ error: "Too many new installs today. Try again tomorrow." }, 429);
    }
  }

  const length = Number(request.headers.get("Content-Length") || "0");
  if (length > MAX_BYTES) {
    return json({ error: "That file is too large." }, 413);
  }

  let file;
  try {
    file = JSON.parse(await request.text());
  } catch {
    file = null;
  }

  if (!file || file.format !== RANKING_FORMAT || !Array.isArray(file.kills) || file.kills.length > 50) {
    return json({ error: "That isn't a ranking file." }, 400);
  }

  const sent = await env.DB.prepare("SELECT COUNT(*) AS n FROM ranking WHERE server = ? AND contributor = ? AND received > ?")
    .bind(server, id, now - 86400).first();
  if (sent && sent.n >= MAX_RANKING_PER_DAY) {
    return json({ error: "Too many kills shared today." }, 429);
  }

  const block = await blockedMobs(env);
  for (const k of file.kills) if (k && typeof k.z === "string") k.z = cleanZone(k.z);
  const kills = file.kills.filter((k) =>
    k && NAME.test(k.n) && typeof k.c === "string" && k.c.length >= 1 && k.c.length <= 24
    && typeof k.m === "string" && k.m.length > 0 && k.m.length <= 64 && typeof k.z === "string" && k.z.length <= 64
    && Number.isInteger(k.x) && k.x >= 1 && k.x <= 60 && Number.isInteger(k.s) && k.s > now - 5 * 365 * 86400 && k.s <= now + 86400
    && typeof k.l === "number" && k.l > 0 && k.l <= 36000 && [k.d, k.w].every((v) => Number.isInteger(v) && v >= 0 && v < 1e12) && k.d <= k.w
    && !block.has(k.m, k.z));

  if (!install) {
    await env.DB.batch([
      env.DB.prepare("INSERT INTO installs (id, key_hash, created) VALUES (?, ?, ?) ON CONFLICT(id) DO NOTHING").bind(id, hash, now),
      env.DB.prepare("INSERT INTO daily (day, new_installs) SELECT ?, 1 WHERE changes() > 0 ON CONFLICT(day) DO UPDATE SET new_installs = new_installs + 1").bind(day(now)),
    ]);
  }

  // A kill sent again after the player fixed their class only changes its class (it keeps when it was first received).
  const insert = env.DB.prepare(
    "INSERT INTO ranking (server, contributor, name, class, mob, zone, expansion, t, seconds, damage, seen, received) " +
    "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?) " +
    "ON CONFLICT(server, contributor, name, mob, t) DO UPDATE SET class = excluded.class WHERE ranking.class <> excluded.class");
  if (kills.length > 0) {
    await env.DB.batch(kills.map((k) => insert.bind(server, id, k.n, k.c, k.m, k.z, k.x, k.s, k.l, k.d, k.w, now)));
  }

  return json({ ok: true, added: kills.length });
}

// ───────────────────────── shared raid boss list ─────────────────────────
// Installs that share drops or take part in the ranking send the mobs they ticked as raid bosses (names only; every server has the same
// raid bosses). The app shows how many installs ticked each mob, and a mob two installs ticked counts as a raid boss for the ranking.

const MARKS_FORMAT = "EQOverwatchMarks";
const MAX_MARKS = 2000;

async function marksUpload(request, env, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const now = Math.floor(Date.now() / 1000);
  const hash = await sha256(key);
  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (install) {
    if (!equal(install.key_hash, hash)) return json({ error: "That id belongs to another install." }, 403);
    if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  } else {
    const today = await env.DB.prepare("SELECT new_installs FROM daily WHERE day = ?").bind(day(now)).first();
    if (today && today.new_installs >= MAX_NEW_INSTALLS_PER_DAY) {
      return json({ error: "Too many new installs today. Try again tomorrow." }, 429);
    }
  }

  if (Number(request.headers.get("Content-Length") || "0") > MAX_BYTES) {
    return json({ error: "That file is too large." }, 413);
  }

  let file;
  try {
    file = JSON.parse(await request.text());
  } catch {
    file = null;
  }

  if (!file || file.format !== MARKS_FORMAT || !Array.isArray(file.mobs) || file.mobs.length > MAX_MARKS) {
    return json({ error: "That isn't a raid boss list." }, 400);
  }

  const seen = new Set();
  // Apps before 1.14.2 kept the "<SYSTEMWIDE_MESSAGE>:" of old kill announcements in the name: those were never ticked by anyone.
  const mobs = file.mobs.filter((m) => typeof m === "string" && !/^\s*<SYSTEMWIDE_MESSAGE>/i.test(m) && m.trim().length > 0 && m.length <= 64 && !seen.has(m.trim().toLowerCase())
    && seen.add(m.trim().toLowerCase())).map((m) => m.trim());

  const statements = [];
  if (!install) {
    statements.push(env.DB.prepare("INSERT INTO installs (id, key_hash, created) VALUES (?, ?, ?) ON CONFLICT(id) DO NOTHING").bind(id, hash, now));
    statements.push(env.DB.prepare("INSERT INTO daily (day, new_installs) SELECT ?, 1 WHERE changes() > 0 ON CONFLICT(day) DO UPDATE SET new_installs = new_installs + 1").bind(day(now)));
  }

  statements.push(env.DB.prepare("DELETE FROM boss_marks WHERE contributor = ?").bind(id));
  const insert = env.DB.prepare("INSERT OR IGNORE INTO boss_marks (contributor, mob, received) VALUES (?, ?, ?)");
  for (const m of mobs) statements.push(insert.bind(id, m, now));
  await env.DB.batch(statements);
  return json({ ok: true, mobs: mobs.length });
}

/** How many installs ticked each mob (blocked installs left out), and which ones the asking install ticked: { mobs: [{ m, n, me }] }. */
async function marksDownload(env, me) {
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const [all, mine] = await Promise.all([
    env.DB.prepare(`SELECT MIN(mob) AS m, COUNT(DISTINCT contributor) AS n FROM boss_marks WHERE contributor NOT IN (${blocked}) GROUP BY mob`).all(),
    ID.test(me) ? env.DB.prepare("SELECT mob FROM boss_marks WHERE contributor = ?").bind(me).all() : Promise.resolve({ results: [] }),
  ]);
  const own = new Set((mine.results || []).map((r) => r.mob.toLowerCase()));
  const everywhere = (await blockedMobs(env)).everywhere;
  return { mobs: (all.results || []).filter((r) => !everywhere.has(r.m.toLowerCase())).map((r) => ({ m: r.m, n: r.n, me: own.has(r.m.toLowerCase()) ? 1 : 0 })) };
}

// ───────────────────────── shared raid boss spell timers ─────────────────────────
// Installs that share send, for each raid boss and spell, the gaps in seconds between the boss's casts (no names, every server). Everyone's
// gaps are pooled, and a spell that comes back at a steady interval (the app's own rule) is offered in Recommended triggers.

const TIMERS_FORMAT = "EQOverwatchTimers";
const MAX_TIMER_ROWS = 3000;
const MAX_TIMER_GAPS = 200;

async function timersUpload(request, env, id) {
  const key = request.headers.get("X-Install-Key") || "";
  if (!KEY.test(key)) {
    return json({ error: "Missing install key." }, 401);
  }

  const install = await env.DB.prepare("SELECT key_hash, blocked FROM installs WHERE id = ?").bind(id).first();
  if (!install || !equal(install.key_hash, await sha256(key))) return json({ error: "Not allowed." }, 403);
  if (install.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  if (Number(request.headers.get("Content-Length") || "0") > MAX_BYTES) {
    return json({ error: "That file is too large." }, 413);
  }

  let file;
  try {
    file = JSON.parse(await request.text());
  } catch {
    file = null;
  }

  if (!file || file.format !== TIMERS_FORMAT || !Array.isArray(file.timers) || file.timers.length > MAX_TIMER_ROWS) {
    return json({ error: "That isn't a list of boss timers." }, 400);
  }

  const name = (v) => typeof v === "string" && v.trim().length > 0 && v.length <= 64;
  const count = (v) => Number.isInteger(v) && v > 0 && v < 1000000;
  const seen = new Set();
  const rows = [];
  for (const t of file.timers) {
    if (!t || !name(t.m) || !name(t.s) || !count(t.c) || !count(t.f) || !Array.isArray(t.g)) continue;
    const k = t.m.trim().toLowerCase() + "|" + t.s.trim().toLowerCase();
    if (seen.has(k)) continue;
    seen.add(k);
    const gaps = t.g.filter((g) => Number.isInteger(g) && g >= 3 && g <= 3600).slice(0, MAX_TIMER_GAPS);
    if (gaps.length > 0) rows.push([t.m.trim(), t.s.trim(), gaps.join(","), t.c, t.f]);
  }

  const now = Math.floor(Date.now() / 1000);
  // An unchanged row isn't written again (D1 bills written rows).
  const upsert = env.DB.prepare(
    "INSERT INTO boss_timers (contributor, mob, spell, gaps, casts, fights, received) VALUES (?, ?, ?, ?, ?, ?, ?) " +
    "ON CONFLICT(contributor, mob, spell) DO UPDATE SET gaps = excluded.gaps, casts = excluded.casts, fights = excluded.fights, " +
    "received = excluded.received WHERE gaps <> excluded.gaps OR casts <> excluded.casts OR fights <> excluded.fights");
  for (let i = 0; i < rows.length; i += 500) {
    await env.DB.batch(rows.slice(i, i + 500).map((r) => upsert.bind(id, ...r, now)));
  }

  return json({ ok: true, timers: rows.length });
}

/** Pools every install's gaps per boss and spell and keeps the steady ones: { timers: [{ m, s, r, c, f, n }] }. */
async function timersDownload(env) {
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const { results } = await env.DB.prepare(
    `SELECT mob, spell, gaps, casts, fights FROM boss_timers WHERE contributor NOT IN (${blocked})`).all();
  const everywhere = (await blockedMobs(env)).everywhere;
  const pooled = new Map();
  for (const r of results || []) {
    if (everywhere.has(r.mob.toLowerCase())) continue;
    const k = r.mob.toLowerCase() + "|" + r.spell.toLowerCase();
    const p = pooled.get(k) || pooled.set(k, { m: r.mob, s: r.spell, g: [], c: 0, f: 0, n: 0 }).get(k);
    for (const g of String(r.gaps).split(",")) if (g) p.g.push(Number(g));
    p.c += r.casts;
    p.f += r.fights;
    p.n++;
  }

  const timers = [];
  for (const p of pooled.values()) {
    if (p.g.length < 3) continue;
    const sorted = p.g.slice().sort((a, b) => a - b);
    const mid = sorted.length >> 1;
    const recast = sorted.length % 2 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    const tolerance = Math.max(2, recast * 0.15);
    const steady = p.g.filter((g) => Math.abs(g - recast) <= tolerance).length / p.g.length;
    if (steady >= 0.7) timers.push({ m: p.m, s: p.s, r: Math.round(recast), c: p.c, f: p.f, n: p.n });
  }

  return { timers };
}

/** The servers that have ranking data: { servers: [...] }. */
async function rankingServers(env) {
  const { results } = await env.DB.prepare("SELECT DISTINCT server FROM ranking ORDER BY server").all();
  return { servers: (results || []).map((r) => r.server) };
}

/**
 * A server's ranking for one expansion (the newest with data when none is asked for); me marks this install's characters. Server "all"
 * ranks every server's players together: each kill against the best of its class on that boss on any server.
 */
async function rankingDownload(env, server, wanted, me) {
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const all = server === "all";
  const where = all ? "" : "server = ? AND ";
  const bindServer = (stmt, ...rest) => (all ? stmt.bind(...rest) : stmt.bind(server, ...rest));
  const { results: eras } = await bindServer(env.DB.prepare(
    `SELECT server, expansion AS x, MIN(t) AS first FROM ranking WHERE ${where}contributor NOT IN (${blocked}) GROUP BY server, expansion ORDER BY expansion`)).all();
  const expansions = [...new Set((eras || []).map((r) => r.x))].sort((a, b) => a - b);
  const x = expansions.includes(wanted) ? wanted : expansions.length ? expansions[expansions.length - 1] : 0;
  const empty = { x, expansions, classes: [], updated: Math.floor(Date.now() / 1000) };
  if (!x) return empty;

  const block = await blockedMobs(env);
  const { results: allRows } = await bindServer(env.DB.prepare(
    `SELECT server, contributor, name, class, mob, zone, t, seconds, damage, seen FROM ranking WHERE ${where}expansion = ? AND contributor NOT IN (${blocked})`), x).all();
  const rows = (allRows || []).filter((r) => !block.has(r.mob, r.zone)); // mobs that aren't raid bosses are left out
  const mobs = [...new Set((rows || []).map((r) => r.mob.toLowerCase()))];

  // Each boss's hit points from everyone's shared kills (every server), as on the Mobs page.
  const hp = new Map();
  const kills = await env.DB.batch(mobs.map((m) =>
    env.DB.prepare(`SELECT seconds, damage FROM mob_kills WHERE mob = ? AND contributor NOT IN (${blocked}) ORDER BY t DESC LIMIT ?`).bind(m, REGEN_KILLS)));
  mobs.forEach((m, i) => {
    const regen = estimateRegen((kills[i].results || []).map((k) => [k.seconds, k.damage]));
    if (regen) hp.set(m, regen.hp);
  });

  // Each server's era of this expansion: from its first shared kill until its next expansion's first (the Server First fights in it count
  // for each class's best, without names).
  const firsts = [];
  const servers = [...new Set((eras || []).filter((r) => r.x === x).map((r) => r.server))];
  const found = [];
  for (const sv of mobs.length > 0 ? servers : []) {
    const mine = (eras || []).filter((r) => r.server === sv);
    const index = mine.findIndex((r) => r.x === x);
    const from = mine[index].first - 86400;
    const until = index + 1 < mine.length ? mine[index + 1].first : Math.floor(Date.now() / 1000) + 86400;
    const { results: f } = await env.DB.prepare(
      `SELECT mob, t, data FROM firsts WHERE server = ? AND killed = 1 AND t BETWEEN ? AND ? AND contributor NOT IN (${blocked})`)
      .bind(sv, from, until).all();
    found.push(...(f || []));
  }

  {
    for (const r of found) {
      if (!mobs.includes(r.mob.toLowerCase())) continue;
      try {
        const d = JSON.parse(r.data);
        firsts.push({ mob: r.mob, t: r.t, seconds: d.l, players: (d.p || []).map((p) => ({ c: p.c, d: p.d })) });
      } catch {
        // a damaged record is left out
      }
    }
  }

  return { ...rankBoard(rows || [], hp, firsts, me, all), x, expansions, updated: Math.floor(Date.now() / 1000) };
}

/**
 * The ranking from the shared kills (pure, for tests). A kill counts when it lasted 60 seconds or more and its log saw the raid do at
 * least 75% of the boss's hit points. The same fight shared by several installs is one fight: each kill is measured from the earliest
 * start any of them saw, and is verified. SDPS is damage over the whole fight. A player's score is their best SDPS on each boss as a
 * share of the best of their class on it (Server First fights included), averaged over their bosses (3 or more). With all set, rows from
 * every server are ranked together (a fight is one server's; a player is a name on a server) and each class gets a per-server summary.
 */
function rankBoard(rows, hp, firsts, me, all = false) {
  // A boss is its name and zone: the same name in another zone (a lesser copy in an event) is another boss.
  const byMob = new Map();
  const zonesOf = new Map();
  for (const r of rows) {
    const name = r.mob.toLowerCase();
    const m = `${name}|${(r.zone || "").toLowerCase()}`;
    if (!byMob.has(m)) byMob.set(m, []);
    byMob.get(m).push(r);
    if (!zonesOf.has(name)) zonesOf.set(name, new Set());
    zonesOf.get(name).add(m);
  }

  const kills = [];
  for (const [m, list] of byMob) {
    const max = hp.get(list[0].mob.toLowerCase());
    if (!max) continue;
    list.sort((a, b) => a.t - b.t);
    const fights = [];
    const open = new Map(); // each server's latest fight on this boss
    for (const r of list) {
      const last = open.get(r.server || "");
      if (last && r.t - last.start <= SAME_FIGHT_SECONDS) last.rows.push(r);
      else {
        const fight = { start: r.t, rows: [r] };
        fights.push(fight);
        open.set(r.server || "", fight);
      }
    }

    for (const f of fights) {
      const verified = new Set(f.rows.map((r) => r.contributor)).size > 1;
      const best = new Map(); // one kill per character in a fight
      for (const r of f.rows) {
        const seconds = Math.max(r.seconds, r.t + r.seconds - f.start);
        if (seconds < RANKING_MIN_SECONDS || r.seen < RANKING_MIN_SEEN * max) continue;
        const k = r.name.toLowerCase();
        const kill = { name: r.name, sv: r.server || "", cls: r.class, mob: r.mob, m, damage: r.damage, seconds, sdps: r.damage / seconds, verified, mine: r.contributor === me };
        const had = best.get(k);
        if (!had || kill.damage > had.damage) best.set(k, { ...kill, mine: kill.mine || (had && had.mine) });
      }

      kills.push(...best.values());
    }
  }

  // The best of each class on each boss.
  const top = new Map();
  const raise = (m, cls, sdps) => {
    const k = `${m}|${cls}`;
    if (sdps > (top.get(k) || 0)) top.set(k, sdps);
  };
  for (const k of kills) raise(k.m, k.cls, k.sdps);
  for (const f of firsts) {
    // A Server First fight has no zone: it counts for the boss only when that name is in one zone.
    const keys = zonesOf.get(f.mob.toLowerCase());
    if (!(f.seconds >= RANKING_MIN_SECONDS) || !keys || keys.size !== 1) continue;
    const m = [...keys][0];
    for (const p of f.players) if (p.c && p.d > 0) raise(m, p.c, p.d / f.seconds);
  }

  const players = new Map();
  for (const k of kills) {
    const key = `${k.sv}|${k.name.toLowerCase()}|${k.cls}`;
    if (!players.has(key)) players.set(key, { n: k.name, sv: k.sv, c: k.cls, kills: [], mine: false });
    const p = players.get(key);
    p.kills.push(k);
    p.mine = p.mine || k.mine;
  }

  const byClass = new Map();
  for (const p of players.values()) {
    const bestPerMob = new Map();
    for (const k of p.kills) if (!bestPerMob.has(k.m) || k.sdps > bestPerMob.get(k.m).sdps) bestPerMob.set(k.m, k);
    const shares = [...bestPerMob.values()].map((k) => k.sdps / (top.get(`${k.m}|${k.cls}`) || k.sdps));
    const bestKill = p.kills.reduce((a, b) => (b.sdps > a.sdps ? b : a));
    const damage = p.kills.reduce((s, k) => s + k.damage, 0);
    const seconds = p.kills.reduce((s, k) => s + k.seconds, 0);
    const row = {
      n: p.n,
      s: bestPerMob.size >= RANKING_MIN_BOSSES ? Math.round(1000 * shares.reduce((a, b) => a + b, 0) / shares.length) / 10 : null,
      o: Math.round(10 * damage / seconds) / 10,
      k: bestPerMob.size,
      b: { m: bestKill.mob, d: Math.round(bestKill.sdps * 10) / 10, v: bestKill.verified ? 1 : 0 },
      v: p.kills.some((k) => k.verified) ? 1 : 0,
      me: p.mine ? 1 : 0,
    };
    if (all) row.sv = p.sv;
    if (!byClass.has(p.c)) byClass.set(p.c, []);
    byClass.get(p.c).push(row);
  }

  // Each class: the 10 best by score and the 10 best by single fight, and this install's own characters.
  const classes = [];
  for (const [c, list] of [...byClass].sort((a, b) => a[0].localeCompare(b[0]))) {
    const byScore = list.filter((r) => r.s !== null).sort((a, b) => b.s - a.s || b.o - a.o);
    const byFight = [...list].sort((a, b) => b.b.d - a.b.d);
    byScore.forEach((r, i) => { r.rs = i + 1; });
    byFight.forEach((r, i) => { r.rf = i + 1; });
    const rows = list.filter((r) => (r.rs && r.rs <= RANKING_TOP) || r.rf <= RANKING_TOP || r.me);
    const entry = { c, players: list.length, rows };
    if (all) {
      // Each server's scored players of this class and their average score (servers with RANKING_SUMMARY_MIN or more).
      const per = new Map();
      for (const r of byScore) {
        if (!per.has(r.sv)) per.set(r.sv, []);
        per.get(r.sv).push(r.s);
      }
      entry.servers = [...per].filter(([, s]) => s.length >= RANKING_SUMMARY_MIN)
        .map(([sv, s]) => ({ sv, p: s.length, a: Math.round(10 * s.reduce((a, b) => a + b, 0) / s.length) / 10 }))
        .sort((a, b) => b.a - a.a);
    }
    classes.push(entry);
  }

  return { classes };
}

function median(values) {
  if (values.length === 0) return 0;
  const v = [...values].sort((a, b) => a - b);
  const mid = Math.floor(v.length / 2);
  return v.length % 2 ? v[mid] : (v[mid - 1] + v[mid]) / 2;
}

/** The 10 highest values, highest first (numbers only: no names). */
function topTen(values) {
  return [...values].sort((a, b) => b - a).slice(0, 10).map((v) => Math.round(v * 10) / 10);
}

/** The 10th, 20th ... 90th percentiles (empty with fewer than 3 values). */
function deciles(values) {
  if (values.length < 3) return [];
  const v = [...values].sort((a, b) => a - b);
  const out = [];
  for (let i = 1; i <= 9; i++) {
    const at = (i / 10) * (v.length - 1);
    const lo = Math.floor(at);
    const hi = Math.ceil(at);
    out.push(Math.round((v[lo] + (v[hi] - v[lo]) * (at - lo)) * 10) / 10);
  }

  return out;
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ the daily merge â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

/** One run of the merge: folds in old-style files, recounts what changed, and writes the merged files that are through. */
async function merge(env, deadline) {
  const timeLeft = () => Date.now() < deadline;

  // Files uploaded before the daily merge existed are read in once, then removed.
  const old = await env.FILES.list({ prefix: "drops/", limit: 50 });
  for (const k of old.keys) {
    if (!timeLeft()) return;
    const [, server, id] = k.name.split("/");
    const install = await env.DB.prepare("SELECT blocked FROM installs WHERE id = ?").bind(id).first();
    if (install && !install.blocked && SERVER.test(server || "")) {
      const bytes = await env.FILES.get(k.name, { type: "arrayBuffer" });
      const file = bytes ? await unpack(new Uint8Array(bytes)) : null;
      if (file) await ingest(env, server, id, file);
    }

    await env.FILES.delete(k.name);
  }

  if (timeLeft()) await placeUnzonedEvents(env);

  if (!(await recount(env, deadline))) return; // not through: the next run goes on, and nothing is marked caught up yet

  // Write the merged file of every server whose recount is through.
  const { results: servers } = await env.DB.prepare(
    "SELECT server FROM merged WHERE pending = 1 AND server NOT IN (SELECT DISTINCT server FROM dirty)").all();
  for (const s of servers) {
    if (!timeLeft()) return;
    await writeMerged(env, s.server);
  }

  // Through: the apps check again after the next one; the runs outside the merge hours stop.
  await env.DB.prepare("INSERT INTO meta (key, value) VALUES ('caught_up', 1) ON CONFLICT(key) DO NOTHING").run();
  await env.DB.prepare(
    "INSERT INTO meta (key, value) VALUES ('last_merge', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value")
    .bind(Math.floor(Date.now() / 1000)).run();
}

/** Recounts the mobs and items that changed until <deadline>; true once nothing is left waiting. */
async function recount(env, deadline) {
  // Recount each mob and item that changed, a batch of keys at a time: one read of the batch's events, one batched write.
  while (Date.now() < deadline) {
    const { results: keys } = await env.DB.prepare(
      "SELECT server, kind, zone, mob, item FROM dirty ORDER BY server, kind, zone, mob, item LIMIT ?").bind(RECOUNT_BATCH).all();
    if (keys.length === 0) return true;
    const first = keys[0];
    const last = keys[keys.length - 1];

    // Every event of the dirty keys from the first to the last of the batch (a key made dirty meanwhile is read but left dirty).
    // CROSS JOIN keeps dirty as the outer table: otherwise SQLite may scan all of a server's events (700k rows a batch).
    const { results: rows } = await env.DB.prepare(
      "SELECT e.server, e.kind, e.zone, e.mob, e.item, e.contributor, e.t FROM dirty d CROSS " +
      "JOIN events e ON e.server = d.server AND e.kind = d.kind AND e.zone = d.zone AND e.mob = d.mob AND e.item = d.item " +
      "WHERE (d.server, d.kind, d.zone, d.mob, d.item) >= (?, ?, ?, ?, ?) AND (d.server, d.kind, d.zone, d.mob, d.item) <= (?, ?, ?, ?, ?) " +
      "ORDER BY e.server, e.kind, e.zone, e.mob, e.item, e.t")
      .bind(first.server, first.kind, first.zone, first.mob, first.item, last.server, last.kind, last.zone, last.mob, last.item).all();
    const byKey = new Map();
    for (const r of rows) {
      const k = recountKey(r);
      if (!byKey.has(k)) byKey.set(k, []);
      byKey.get(k).push(r);
    }

    const kills = keys.some((k) => k.kind === 1) ? await killTimes(env, first, last) : new Map();
    const writes = [];
    for (const g of keys) {
      const rows = byKey.get(recountKey(g)) || [];
      const bunches = bunched(rows);
      const count = g.kind === 1 ? killsThatDropped(bunches, kills.get(recountKey({ ...g, kind: 0, item: "" })) || [])
        : bunches.reduce((t, b) => t + b.count, 0);
      const lastSeen = rows.reduce((t, r) => Math.max(t, r.t), 0);
      writes.push(count > 0
        ? env.DB.prepare(
          "INSERT INTO totals (server, kind, zone, mob, item, count, last_seen) VALUES (?, ?, ?, ?, ?, ?, ?) " +
          "ON CONFLICT(server, kind, zone, mob, item) DO UPDATE SET count = excluded.count, last_seen = excluded.last_seen")
          .bind(g.server, g.kind, g.zone, g.mob, g.item, count, lastSeen)
        : env.DB.prepare("DELETE FROM totals WHERE server = ? AND kind = ? AND zone = ? AND mob = ? AND item = ?")
          .bind(g.server, g.kind, g.zone, g.mob, g.item));
      writes.push(env.DB.prepare("DELETE FROM dirty WHERE server = ? AND kind = ? AND zone = ? AND mob = ? AND item = ?")
        .bind(g.server, g.kind, g.zone, g.mob, g.item));
    }

    await env.DB.batch(writes);
  }

  return false;
}

const RECOUNT_BATCH = 100;

/** A recount key compared the way the tables' NOCASE columns compare (ASCII letters in either case). */
function recountKey(r) {
  const fold = (v) => String(v).replace(/[A-Z]/g, (c) => c.toLowerCase());
  return [fold(r.server), r.kind, fold(r.zone), fold(r.mob), fold(r.item)].join(" ");
}

/** When each kill of the batch's dirty drops' mobs was (one entry per kill, oldest first), by the mob's kill key. */
async function killTimes(env, first, last) {
  const { results } = await env.DB.prepare(
    "WITH m AS MATERIALIZED (SELECT DISTINCT server, zone, mob FROM dirty WHERE kind = 1 " +
    "AND (server, kind, zone, mob, item) >= (?, ?, ?, ?, ?) AND (server, kind, zone, mob, item) <= (?, ?, ?, ?, ?)) " +
    "SELECT e.server, e.kind, e.zone, e.mob, e.item, e.contributor, e.t FROM m CROSS JOIN events e " +
    "ON e.server = m.server AND e.kind = 0 AND e.zone = m.zone AND e.mob = m.mob AND e.item = '' ORDER BY e.server, e.zone, e.mob, e.t")
    .bind(first.server, first.kind, first.zone, first.mob, first.item, last.server, last.kind, last.zone, last.mob, last.item).all();
  const byMob = new Map();
  for (const r of results || []) {
    const k = recountKey(r);
    if (!byMob.has(k)) byMob.set(k, []);
    byMob.get(k).push(r);
  }

  for (const [k, rows] of byMob) byMob.set(k, bunched(rows).flatMap((b) => Array(b.count).fill(b.t)));
  return byMob;
}

/** Lines closer than five seconds are one bunch, counted as the most any one player saw (rows oldest first). */
function bunched(rows) {
  const bunches = [];
  let last = -Infinity;
  let start = 0;
  let seen = new Map();
  const close = () => {
    if (seen.size > 0) bunches.push({ t: start, count: Math.max(...seen.values()) });
    seen = new Map();
  };

  for (const r of rows) {
    if (r.t - last > BUNCH_SECONDS) close();
    if (seen.size === 0) start = r.t;
    seen.set(r.contributor, (seen.get(r.contributor) || 0) + 1);
    last = r.t;
  }

  close();
  return bunches;
}

const LOOT_ROUND_SECONDS = 300;

/**
 * How many kills dropped an item, as the app's DropStore.KillsThatDropped counts them: copies looted at the same moment are from one
 * corpse, unless that many died together. Each moment belongs to the newest kill before it that has none of the item yet; with no such
 * kill left it is the same corpse again. Copies with no kill at all count once per round of looting.
 */
function killsThatDropped(drops, kills) {
  let dropped = 0;
  let lastLoose = -Infinity;
  const used = new Set();
  for (const { t, count } of drops) {
    let lo = 0;
    let hi = kills.length;
    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      if (kills[mid] <= t + BUNCH_SECONDS) lo = mid + 1;
      else hi = mid;
    }

    const newest = lo - 1;
    if (newest < 0 || kills[newest] < t - KILL_BACKING_SECONDS) {
      if (t - lastLoose > LOOT_ROUND_SECONDS) dropped++;
      lastLoose = t;
      continue;
    }

    let left = count;
    let corpse = -1;
    for (let i = newest; left > 0 && i >= 0 && kills[i] >= t - KILL_BACKING_SECONDS && (corpse < 0 || kills[i] >= corpse - BUNCH_SECONDS); i--) {
      if (used.has(i)) continue;
      used.add(i);
      if (corpse < 0) corpse = kills[i];
      dropped++;
      left--;
    }
  }

  return dropped;
}

async function writeMerged(env, server) {
  const { results } = await env.DB.prepare(
    "SELECT kind, zone, mob, item, count, last_seen FROM totals WHERE server = ? ORDER BY zone, mob, item").bind(server).all();
  const zones = new Names();
  const mobs = new Names();
  const items = new Names();
  const file = { Format: MERGED_FORMAT, Version: 1, Server: server, Updated: Math.floor(Date.now() / 1000), Players: 0, Zones: zones.list, Mobs: mobs.list, Items: items.list, Kills: [], Drops: [], Coin: [] };
  let kills = 0;
  let drops = 0;
  for (const r of results) {
    if (r.kind === 0) {
      file.Kills.push([zones.of(r.zone), mobs.of(r.mob), r.count, r.last_seen]);
      kills += r.count;
    } else {
      file.Drops.push([zones.of(r.zone), mobs.of(r.mob), items.of(r.item), r.count, r.last_seen]);
      drops += r.count;
    }
  }

  // Coin from corpses nobody shared, per mob: [zone, mob, kills, total, lowest, highest] (copper).
  const { results: coin } = await env.DB.prepare(
    "SELECT zone, mob, COUNT(*) AS n, SUM(copper) AS total, MIN(copper) AS lo, MAX(copper) AS hi FROM coin WHERE server = ? GROUP BY zone, mob")
    .bind(server).all();
  for (const c of coin || []) file.Coin.push([zones.of(c.zone), mobs.of(c.mob), c.n, c.total, c.lo, c.hi]);

  const players = await env.DB.prepare("SELECT COUNT(DISTINCT contributor) AS n FROM events WHERE server = ?").bind(server).first();
  file.Players = players ? players.n : 0;
  const gz = await gzip(JSON.stringify(file));
  await env.FILES.put(mergedKey(server), gz);
  await env.DB.prepare(
    "UPDATE merged SET updated = ?, players = ?, kills = ?, drops = ?, size = ?, pending = 0 WHERE server = ?")
    .bind(file.Updated, file.Players, kills, drops, gz.byteLength, server).run();
}

class Names {
  constructor() {
    this.list = [];
    this.index = new Map();
  }

  of(name) {
    const key = name.toLowerCase();
    if (!this.index.has(key)) {
      this.index.set(key, this.list.length);
      this.list.push(name);
    }

    return this.index.get(key);
  }
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ phone item search â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

const MAX_PHONE_BYTES = 2 * 1024 * 1024;
const PHONE_MIN_SECONDS = 60;
const MAX_ITEMS = 50; // items per phone search
const MAX_ITEM_ROWS = 2000;

/** Drops counted so far whose item name contains the text, with the kills of the same mob. */
const PHONE_MANIFEST = {
  name: "EQ Overwatch Items", short_name: "EQO Items", start_url: "/items", scope: "/items", display: "standalone",
  background_color: "#16181d", theme_color: "#1f6feb", icons: [{ src: "/items/icon.png", sizes: "256x256", type: "image/png", purpose: "any" }],
};

/** A small public answer kept in the edge cache for a while, so phones opening the page add next to no database reads. */
async function cachedJson(name, seconds, make) {
  const cache = caches.default;
  const cacheKey = new Request(`https://cache.eqoverwatch/phone/${name}`);
  const hit = await cache.match(cacheKey);
  if (hit) return hit;
  const response = json(await make(), 200, { "Cache-Control": `public, max-age=${seconds}` });
  await cache.put(cacheKey, response.clone());
  return response;
}

/** Per server and for all servers: players who ever shared drops (blocked installs left out), kills, drops and items. */
async function sharingStats(env) {
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const drop = [...DROP_SERVERS];
  const [sharers, all, merged, items, allItems] = await Promise.all([
    env.DB.prepare(`SELECT server AS s, COUNT(*) AS n FROM uploads WHERE id NOT IN (${blocked}) GROUP BY server`).all(),
    env.DB.prepare(`SELECT COUNT(DISTINCT id) AS n FROM uploads WHERE server IN ${inList(drop)} AND id NOT IN (${blocked})`)
      .bind(...drop).first(),
    env.DB.prepare(`SELECT server AS s, kills AS k, drops AS d FROM merged WHERE server IN ${inList(drop)}`).bind(...drop).all(),
    env.DB.prepare(`SELECT server AS s, COUNT(DISTINCT item) AS i FROM totals WHERE kind = 1 AND server IN ${inList(drop)} GROUP BY server`).bind(...drop).all(),
    env.DB.prepare(`SELECT COUNT(DISTINCT item) AS i FROM totals WHERE kind = 1 AND server IN ${inList(drop)}`).bind(...drop).first(),
  ]);
  const rows = new Map();
  const row = s => rows.get(s) || rows.set(s, { s, n: 0, k: 0, d: 0, i: 0 }).get(s);
  for (const r of sharers.results || []) if (DROP_SERVERS.has(r.s)) row(r.s).n = r.n;
  for (const r of merged.results || []) Object.assign(row(r.s), { k: r.k || 0, d: r.d || 0 });
  for (const r of items.results || []) row(r.s).i = r.i;
  const servers = [...rows.values()].sort((a, b) => a.s.localeCompare(b.s));
  return {
    servers,
    all: { n: all?.n || 0, k: servers.reduce((t, r) => t + r.k, 0), d: servers.reduce((t, r) => t + r.d, 0), i: allItems?.i || 0 },
  };
}

/**
 * The Community tab: counts only, no ids or names. Players come from the daily pings (and the servers they named); kills, drops and items
 * from the merged drops; leveling hours from shared leveling. Normal-loot servers are pooled as "others", like the drop data.
 */
// The last good Community answer: kept in memory, and saved in meta about once an hour so every data center has one.
let lastCommunity = null;
let lastCommunitySaved = 0;

/** The Community counts, or the last good ones when working them out fails (an error used to show as all zeros). */
/**
 * The weekly Community post to Discord (the COMMUNITY_WEBHOOK secret): Mondays at 17:00 UTC (9 AM Pacific), last week's numbers
 * (Monday to Sunday, Pacific), once a week. Without the secret nothing is posted. The first run after the secret is saved posts once
 * as a test (the last full week), so the channel shows what it looks like.
 */
async function weeklyPost(env, scheduledTime) {
  if (!env.COMMUNITY_WEBHOOK || !WEBHOOK.test(env.COMMUNITY_WEBHOOK)) return;
  const at = new Date(scheduledTime);
  const now = Math.floor(scheduledTime / 1000);
  const week = weekOf(now);
  const monday = weekStart(week);
  const start = weekStart(week - 1);
  const key = "weekly_post_" + day(start);
  const tested = await env.DB.prepare("SELECT value FROM meta WHERE key = 'weekly_post_test'").first();
  const due = at.getUTCDay() === 1 && at.getUTCHours() === 17;
  if (!due && tested) return;
  if (due && (await env.DB.prepare("SELECT value FROM meta WHERE key = ?").bind(key).first())) return;
  // Marked first, so a slow or failed post is never sent twice.
  await env.DB.prepare("INSERT INTO meta (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value")
    .bind(due ? key : "weekly_post_test", String(now)).run();

  const drop = [...DROP_SERVERS];
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const fight = "server || '|' || mob || '|' || (t / 900)";
  const [c, active, raids] = await Promise.all([
    communityStatsOrLast(env),
    env.DB.prepare("SELECT COUNT(*) AS n FROM pings WHERE last_seen >= ?").bind(start).first(),
    env.DB.prepare(`SELECT COUNT(DISTINCT ${fight}) AS n FROM firsts WHERE killed = 1 AND t >= ? AND t < ? AND server IN ${inList(drop)} ` +
      `AND contributor NOT IN (${blocked})`).bind(start, monday, ...drop).first(),
  ]);
  const g = c.growth || [];
  const at0 = g.findIndex((w) => w.w === day(start));
  const wk = at0 >= 0 ? g[at0] : { k: 0, p: c.ever || 0 };
  const prev = at0 > 0 ? g[at0 - 1] : null;
  const prev2 = at0 > 1 ? g[at0 - 2] : null;
  const newNow = Math.max(0, wk.p - (prev ? prev.p : 0));
  const newBefore = prev ? Math.max(0, prev.p - (prev2 ? prev2.p : 0)) : null;
  // Each week's active count is kept, so next week's post can show the change.
  const activeNow = active?.n || 0;
  const activeBefore = await env.DB.prepare("SELECT value FROM meta WHERE key = ?").bind("weekly_active_" + day(weekStart(week - 2))).first();
  if (due) { // not from a test post, which runs mid-week and counts more than the week
    await env.DB.prepare("INSERT INTO meta (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value")
      .bind("weekly_active_" + day(start), String(activeNow)).run();
  }

  const n = (v) => Number(v || 0).toLocaleString("en-US");
  const b = (v) => "**" + n(v) + "**";
  // ▲/▼ against the week before: a count's difference, or a percentage for kills; nothing when there is no week before.
  const diff = (now, before) => before == null || now === before ? "" : (now > before ? " ▲ " : " ▼ ") + n(Math.abs(now - before));
  const pct = (now, before) => !before || now === before ? "" : (now > before ? " ▲ " : " ▼ ") + Math.round(Math.abs(now - before) / before * 100) + "%";
  const md = (t) => new Date(t * 1000).toLocaleDateString("en-US", { month: "short", day: "numeric", timeZone: "UTC" });
  const year = new Date((monday - 86400) * 1000).getUTCFullYear();
  const body = {
    username: "EQ Overwatch",
    embeds: [{
      title: `Community Engagement: ${md(start)} to ${md(monday - 86400)}, ${year}`,
      color: 0x6c63ff,
      description: [
        `👥 ${b(activeNow)} Active Players${diff(activeNow, activeBefore ? Number(activeBefore.value) : null)} · ${b(c.ever)} All Time`,
        `🆕 ${b(newNow)} New Players${diff(newNow, newBefore)} · **+${n(c.new30)}** In 30 Days`,
        `⚔️ ${b(wk.k)} Kills${pct(wk.k, prev ? prev.k : null)}`,
        `🐉 ${b(raids?.n)} Raid Bosses · ${b(c.raids)} All Time`,
        `📦 ${b(c.d)} Total Drops · ${b(c.i)} Total Unique Items`,
        `⬇️ Latest Version **${c.latest ? "v" + c.latest : "—"}**`,
      ].join("\n"),
      footer: { text: "▲▼ Compared With The Week Before · Full Stats: Community Tab In EQ Overwatch" },
    }],
  };
  const res = await fetch(env.COMMUNITY_WEBHOOK + "?wait=true", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  if (!res.ok) throw new Error(`Discord answered ${res.status}`);
}

async function communityStatsOrLast(env) {
  try {
    const stats = await communityStats(env);
    lastCommunity = stats;
    const now = Math.floor(Date.now() / 1000);
    if (now - lastCommunitySaved >= 3600) {
      lastCommunitySaved = now;
      await env.DB.prepare("INSERT INTO meta (key, value) VALUES ('community_last', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value")
        .bind(JSON.stringify(stats)).run().catch(() => {});
    }
    return stats;
  } catch (err) {
    console.error("community stats failed", String(err && err.stack || err));
    if (lastCommunity) return lastCommunity;
    const row = await env.DB.prepare("SELECT value FROM meta WHERE key = 'community_last'").first().catch(() => null);
    if (row && typeof row.value === "string") return JSON.parse(row.value);
    throw err;
  }
}

/** Players whose app last reported the latest version or a newer one ("v1.33.1", also with a suffix such as "b"). */
function updatedClients(rows, latest) {
  const parts = v => (/^v?(\d+)\.(\d+)\.(\d+)/.exec(v || "") || []).slice(1).map(Number);
  const want = parts(latest);
  if (want.length < 3) return 0;
  const updated = v => {
    const have = parts(v);
    if (have.length < 3) return false;
    const i = have.findIndex((n, k) => n !== want[k]);
    return i < 0 || have[i] > want[i];
  };
  return (rows || []).reduce((sum, r) => sum + (updated(r.version) ? r.n : 0), 0);
}

async function communityStats(env) {
  // Everything is counted in one pass, at most once an hour, so all the numbers are from the same time (<updated>). Only the latest
  // release is newer: it shows within minutes.
  const [{ versions, ...counts }, github] = await Promise.all([
    sharedValue(env, "community-counts-v1", 3600, () => communityCounts(env)),
    releasesOrLast(env),
  ]);
  return {
    ...counts,
    downloads: github.downloads, releases: github.releases, latest: github.latest, latestDate: github.latestDate,
    latestDownloads: updatedClients(versions, github.latest), // "Clients updated 2/92"; 1.33.1 reads it under this name
  };
}

/** Every Community number but the release, counted now. */
async function communityCounts(env) {
  const now = Math.floor(Date.now() / 1000);
  const drop = [...DROP_SERVERS];
  const pool = s => (SPECIAL_LOOT.has(s) ? s : "others");
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const [active, everyone, pingServers, totals, history, withoutServer, versions] = await Promise.all([
    // "Today" is the last 24 hours and "week" the last 7 days, so the counts don't start over at midnight.
    env.DB.prepare("SELECT SUM(last_seen >= ?) AS today, SUM(last_seen >= ?) AS week FROM pings").bind(now - 86400, now - WEEK_SECONDS).first(),
    env.DB.prepare(`SELECT COUNT(DISTINCT id) AS ever, (SELECT MIN(created) FROM installs) AS first FROM (SELECT id FROM pings ` +
      `UNION ALL SELECT id FROM uploads WHERE id NOT IN (${blocked}) UNION ALL SELECT id FROM leveling_uploads WHERE id NOT IN (${blocked}))`).first(),
    env.DB.prepare(`SELECT id, server, last_seen FROM ping_servers WHERE server IN ${inList(drop)} ` +
      `UNION ALL SELECT id, server, 0 FROM uploads WHERE server IN ${inList(drop)} AND id NOT IN (${blocked}) ` +
      `UNION ALL SELECT id, server, 0 FROM leveling_uploads WHERE server IN ${inList(drop)} AND id NOT IN (${blocked})`)
      .bind(...drop, ...drop, ...drop).all(),
    communityTotals(env),
    communityHistory(env),
    lastDayWithoutServer(env, now - 86400),
    env.DB.prepare("SELECT version, COUNT(*) AS n FROM pings GROUP BY version").all(),
  ]);

  const players = new Map();
  const p = s => players.get(s) || players.set(s, { today: new Set(), ever: new Set() }).get(s);
  for (const r of pingServers.results || []) {
    const x = p(pool(r.server));
    x.ever.add(r.id);
    if ((r.last_seen || 0) >= now - 86400) x.today.add(r.id);
  }
  for (const r of withoutServer) {
    if (DROP_SERVERS.has(r.server)) p(pool(r.server)).today.add(r.id);
  }

  const names = new Set([...players.keys(), ...Object.keys(totals.servers)]);
  const servers = [...names].map(s => {
    const t = totals.servers[s] || { k: 0, d: 0, i: 0, h: 0, t: 0 };
    return { s, today: players.get(s)?.today.size || 0, ever: players.get(s)?.ever.size || 0, k: t.k, d: t.d, i: t.i, h: t.h, t: t.t || 0 };
  }).sort((a, b) => (a.s === "others") - (b.s === "others") || a.s.localeCompare(b.s));
  return {
    today: active?.today || 0,
    week: active?.week || 0,
    ever: everyone?.ever || 0,
    since: everyone?.first ? pacificDay(everyone.first) : "",
    updated: now,
    k: totals.k, d: totals.d, i: totals.i, h: totals.h, t: totals.t || 0,
    versions: versions.results || [],
    copper: totals.copper || 0,
    raids: history.raids, raidsWeek: history.raidsWeek,
    weekKills: history.weekKills || 0, weekRaids: history.weekRaids || 0, weekNew: history.weekNew || 0, new30: history.new30 || 0,
    heat: history.heat,
    growth: history.growth,
    servers,
  };
}

/** The Community page's heavy totals (kills, drops, items, leveling hours, task completions, downloads), per pooled server. */
async function communityTotals(env) {
  const drop = [...DROP_SERVERS];
  const pool = s => (SPECIAL_LOOT.has(s) ? s : "others");
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const [merged, items, allItems, leveling, coin, tasks] = await Promise.all([
    env.DB.prepare(`SELECT server AS s, kills AS k, drops AS d FROM merged WHERE server IN ${inList(drop)}`).bind(...drop).all(),
    env.DB.prepare(`SELECT server AS s, item FROM totals WHERE kind = 1 AND server IN ${inList(drop)} GROUP BY server, item`).bind(...drop).all(),
    env.DB.prepare(`SELECT COUNT(DISTINCT item) AS i FROM totals WHERE kind = 1 AND server IN ${inList(drop)}`).bind(...drop).first(),
    env.DB.prepare(`SELECT server AS s, SUM(seconds) AS secs FROM leveling WHERE server IN ${inList(drop)} AND contributor NOT IN (${blocked}) GROUP BY server`)
      .bind(...drop).all(),
    env.DB.prepare(`SELECT SUM(copper) AS c FROM coin WHERE server IN ${inList(drop)} AND contributor NOT IN (${blocked})`).bind(...drop).first(),
    env.DB.prepare(`SELECT server AS s, COUNT(*) AS n FROM task_rewards WHERE server IN ${inList(drop)} AND contributor NOT IN (${blocked}) GROUP BY server`)
      .bind(...drop).all(),
  ]);
  const rows = {};
  const row = s => rows[s] || (rows[s] = { k: 0, d: 0, items: new Set(), h: 0, t: 0 });
  for (const r of merged.results || []) { const x = row(pool(r.s)); x.k += r.k || 0; x.d += r.d || 0; }
  for (const r of items.results || []) row(pool(r.s)).items.add((r.item || "").toLowerCase());
  for (const r of leveling.results || []) row(pool(r.s)).h += (r.secs || 0) / 3600;
  for (const r of tasks.results || []) row(pool(r.s)).t += r.n || 0;
  const servers = {};
  for (const [s, x] of Object.entries(rows)) servers[s] = { k: x.k, d: x.d, i: x.items.size, h: Math.round(x.h), t: x.t };
  const all = Object.values(servers);
  return {
    servers,
    k: all.reduce((t, r) => t + r.k, 0), d: all.reduce((t, r) => t + r.d, 0), i: allItems?.i || 0, h: all.reduce((t, r) => t + r.h, 0),
    t: all.reduce((n, r) => n + r.t, 0),
    copper: coin?.c || 0,
  };
}

/**
 * The Community page's history (kept with the counts): raid boss kills shared for Server First (one per boss fight, however many shared it),
 * kills by hour of the week (168 counts, Sunday 0:00 UTC first) and, per week since the first install, kills shared and players all time.
 */
async function communityHistory(env) {
  const now = Math.floor(Date.now() / 1000);
  const drop = [...DROP_SERVERS];
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const fight = "server || '|' || mob || '|' || (t / 900)";
  // "This week" starts on Monday at midnight Pacific, the same weeks as the Growth chart.
  const monday = weekStart(weekOf(now));
  const [raids, raidsWeek, raidsThisWeek, counts, firstSeen] = await Promise.all([
    env.DB.prepare(`SELECT COUNT(DISTINCT ${fight}) AS n FROM firsts WHERE killed = 1 AND server IN ${inList(drop)} AND contributor NOT IN (${blocked})`)
      .bind(...drop).first(),
    env.DB.prepare(`SELECT COUNT(DISTINCT ${fight}) AS n FROM firsts WHERE killed = 1 AND t >= ? AND server IN ${inList(drop)} AND contributor NOT IN (${blocked})`)
      .bind(now - WEEK_SECONDS, ...drop).first(),
    env.DB.prepare(`SELECT COUNT(DISTINCT ${fight}) AS n FROM firsts WHERE killed = 1 AND t >= ? AND server IN ${inList(drop)} AND contributor NOT IN (${blocked})`)
      .bind(monday, ...drop).first(),
    // Kills by hour of the week and by week: counted a slice at a time by the 10-minute job (eventCountsStep). Counting all the events
    // here took about 5 seconds and kept the database too busy for other requests.
    env.FILES.get(EVENT_COUNTS_KEY, "json").catch(() => null),
    // The same players as "all time" (daily count, drops or leveling shared), each from when it was first seen (first_day is a Pacific day).
    env.DB.prepare(`SELECT id, MIN(f) AS f FROM (SELECT id, created AS f FROM installs WHERE blocked = 0 ` +
      `UNION ALL SELECT id, CAST(strftime('%s', first_day) AS INTEGER) + 28800 AS f FROM pings) ` +
      `WHERE id IN (SELECT id FROM pings UNION SELECT id FROM uploads WHERE id NOT IN (${blocked}) ` +
      `UNION SELECT id FROM leveling_uploads WHERE id NOT IN (${blocked})) GROUP BY id`).all(),
  ]);

  const cells = new Array(168).fill(0);
  (counts?.cells || []).forEach((n, h) => { if (h < 168) cells[h] = n; });

  const firsts = (firstSeen.results || []).map(r => r.f).filter(f => f > 0).sort((a, b) => a - b);
  const kills = new Map(Object.entries(counts?.weeks || {}).map(([w, n]) => [Number(w), n]));
  const growth = [];
  if (firsts.length > 0) {
    let seen = 0;
    for (let w = weekOf(firsts[0]); w <= weekOf(now); w++) {
      const end = weekStart(w + 1);
      while (seen < firsts.length && firsts[seen] < end) seen++;
      growth.push({ w: day(weekStart(w)), k: kills.get(w) || 0, p: seen });
    }
  }

  return {
    raids: raids?.n || 0, raidsWeek: raidsWeek?.n || 0, heat: cells, growth,
    // This week (since Monday) and new players: counts that show the app is in use now, not only totals.
    weekKills: kills.get(weekOf(now)) || 0, weekRaids: raidsThisWeek?.n || 0,
    weekNew: firsts.filter(f => f >= monday).length, new30: firsts.filter(f => f >= now - 30 * 86400).length,
  };
}

/** A value kept in the edge cache for <seconds>. Change the name when its shape changes, so a deploy starts fresh. */
async function cachedValue(name, seconds, make, env) {
  const cache = caches.default;
  const key = new Request(`https://cache.eqoverwatch/value/${name}`);
  const hit = await cache.match(key);
  if (hit) return hit.json();
  const value = env ? await sharedValue(env, name, seconds, make) : await make();
  await cache.put(key, json(value, 200, { "Cache-Control": `public, max-age=${seconds}` }));
  return value;
}

/**
 * A heavy value worked out once for every data center (the cache above is per data center, so each one worked it out on its own,
 * and those reads kept the database busy enough for other requests to fail): kept in KV until it is the given age.
 * With <keep> (seconds), the last good value is used when working it out fails (a busy database), up to that age.
 */
async function sharedValue(env, name, seconds, make, keep = 0) {
  const now = Math.floor(Date.now() / 1000);
  const stored = await env.FILES.get(`value/${name}`, "json").catch(() => null);
  if (stored && typeof stored.at === "number" && now - stored.at < seconds) return stored.value;
  let value;
  try {
    value = await make();
  } catch (e) {
    if (stored && typeof stored.at === "number" && now - stored.at < keep) return stored.value;
    throw e;
  }
  await env.FILES.put(`value/${name}`, JSON.stringify({ at: now, value }), { expirationTtl: Math.max(60, seconds * 2, keep) }).catch(() => {});
  return value;
}

/**
 * The release counts, kept 5 minutes per data center. GitHub refuses some data centers now and then (its limit is per address,
 * shared with other sites): then the last good counts are used, and a failed lookup is kept only a minute.
 */
async function releasesOrLast(env) {
  const cache = caches.default;
  const key = new Request("https://cache.eqoverwatch/value/community-releases-v3");
  const hit = await cache.match(key);
  if (hit) return hit.json();
  let value = await releases();
  let keep = 300;
  if (value.latest) {
    await env.DB.prepare("INSERT INTO meta (key, value) VALUES ('releases_last', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value")
      .bind(JSON.stringify(value)).run().catch(() => {});
  } else {
    keep = 60;
    const row = await env.DB.prepare("SELECT value FROM meta WHERE key = 'releases_last'").first().catch(() => null);
    if (row && typeof row.value === "string") value = JSON.parse(row.value);
  }
  await cache.put(key, json(value, 200, { "Cache-Control": `public, max-age=${keep}` }));
  return value;
}

/** Download totals of the app's public releases (installers and zips, not checksums). */
async function releases() {
  const out = { downloads: 0, releases: 0, latest: "", latestDate: "" };
  try {
    for (let page = 1; page <= 5; page++) {
      const response = await fetch(`https://api.github.com/repos/Uzerin/EQOverwatch/releases?per_page=100&page=${page}`,
        { headers: { "User-Agent": "eqoverwatch-sharing", Accept: "application/vnd.github+json" } });
      if (!response.ok) break;
      const list = await response.json();
      for (const r of list) {
        if (r.draft) continue;
        out.releases++;
        for (const a of r.assets || []) if (!a.name.endsWith(".sha256")) out.downloads += a.download_count || 0;
        if (!out.latest && !r.prerelease) {
          out.latest = (r.tag_name || "").replace(/^v/, "");
          out.latestDate = r.published_at ? pacificDay(Date.parse(r.published_at) / 1000) : ""; // UTC would show an evening release as the next day
        }
      }
      if (list.length < 100) break;
    }
  } catch {
    // GitHub unreachable: the rest still shows
  }

  return out;
}

async function serverStats(env, server) {
  const group = server === POOLED || server === RANDOM_POOL;
  const set = group ? countedSet(server) : [server];
  const [m, items, sharers] = await Promise.all([
    env.DB.prepare(`SELECT MAX(updated) AS updated, SUM(players) AS players, SUM(kills) AS kills, SUM(drops) AS drops FROM merged WHERE server IN ${inList(set)}`)
      .bind(...set).first(),
    env.DB.prepare(`SELECT COUNT(DISTINCT item) AS n FROM totals WHERE server IN ${inList(set)} AND kind = 1`).bind(...set).first(),
    group ? env.DB.prepare(`SELECT COUNT(DISTINCT contributor) AS n FROM events WHERE server IN ${inList(set)}`).bind(...set).first() : null,
  ]);
  return { p: (group ? sharers?.n : m?.players) || 0, k: m?.kills || 0, d: m?.drops || 0, i: items?.n || 0, u: m?.updated || 0 };
}

/**
 * SQL that leaves players and pets out of a mob list: a one-word name of letters starting with a capital (as player and pet names are)
 * that never dropped anything on these servers. Named mobs drop loot, and names with a space, ` or - can't be players. Binds the set.
 */
function notPlayers(set) {
  return `AND (mob GLOB '*[^A-Za-z]*' OR unicode(mob) NOT BETWEEN 65 AND 90 OR ` +
    `mob IN (SELECT mob FROM totals WHERE server IN ${inList(set)} AND kind = 1)) `;
}

async function serverZones(env, server) {
  const set = tableSet(server);
  const { results } = await env.DB.prepare(
    `SELECT zone AS z, COUNT(DISTINCT mob) AS n FROM totals WHERE server IN ${inList(set)} AND kind = 0 AND item = '' AND zone <> '' ` +
    notPlayers(set) + "GROUP BY zone ORDER BY zone").bind(...set, ...set).all();
  return { zones: results || [] };
}

async function mobSearch(env, server, text, zone) {
  const q = text.trim();
  if (zone.length > 64 || q.length > 60 || (q.length < 2 && !zone)) return json({ rows: [] });
  const set = tableSet(server);
  const counted = tableSum(server);
  const like = "%" + q.replace(/[\\%_]/g, (c) => "\\" + c) + "%";
  const { results } = await env.DB.prepare(
    `SELECT mob AS m, zone AS z, ${counted} AS k FROM totals WHERE server IN ${inList(set)} AND kind = 0 AND item = '' AND mob LIKE ? ESCAPE '\\' ` +
    (zone ? "AND zone = ? " : "") + notPlayers(set) + "GROUP BY mob, zone ORDER BY mob COLLATE NOCASE, zone COLLATE NOCASE LIMIT ?")
    .bind(...set, like, ...(zone ? [zone] : []), ...set, zone ? 400 : 100).all();
  return json({ rows: results || [] }, 200, { "Cache-Control": "public, max-age=600" });
}

async function mobDrops(env, server, mob, zone) {
  if (!mob || mob.length > 64 || zone.length > 64) return json({ error: "Bad mob." }, 400);
  const set = tableSet(server);
  const counted = tableSum(server);
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const [kills, drops, levels, resists, recent] = await Promise.all([
    env.DB.prepare(`SELECT ${counted} AS count FROM totals WHERE server IN ${inList(set)} AND kind = 0 AND zone = ? AND mob = ? AND item = ''`)
      .bind(...set, zone, mob).first(),
    env.DB.prepare(`SELECT item AS i, ${counted} AS d FROM totals WHERE server IN ${inList(set)} AND kind = 1 AND zone = ? AND mob = ? ` +
      "GROUP BY item ORDER BY d DESC, item LIMIT 200").bind(...set, zone, mob).all(),
    env.DB.prepare(`SELECT zone, MIN(lo) AS lo, MAX(hi) AS hi FROM mob_levels WHERE mob = ? AND contributor NOT IN (${blocked}) GROUP BY zone`)
      .bind(mob).all(),
    env.DB.prepare(`SELECT type AS t, SUM(landed) AS l, SUM(resisted) AS x FROM mob_resists WHERE mob = ? AND contributor NOT IN (${blocked}) GROUP BY type`)
      .bind(mob).all(),
    env.DB.prepare(`SELECT seconds, damage FROM mob_kills WHERE mob = ? AND contributor NOT IN (${blocked}) ORDER BY t DESC LIMIT ?`)
      .bind(mob, REGEN_KILLS).all(),
  ]);
  const lv = (levels.results || []);
  const level = lv.find((r) => r.zone.toLowerCase() === zone.toLowerCase()) || (lv.length === 1 ? lv[0] : null);
  const regen = estimateRegen((recent.results || []).map((k) => [k.seconds, k.damage]));
  return json({
    k: kills?.count || 0, rows: (drops.results || []).map((r) => ({ i: r.i, d: r.d })), lo: level?.lo || 0, hi: level?.hi || 0,
    hp: regen ? regen.hp : 0, r: regen ? Math.round(regen.regen * 10) / 10 : 0, resists: resists.results || [],
  }, 200, { "Cache-Control": "public, max-age=600" });
}

/** Server First without anyone's name: each raid mob, when it was first killed, and the guild most of the raid was in. */
async function phoneRaids(env, server) {
  if (server === POOLED || server === RANDOM_POOL) {
    const raids = [];
    for (const one of serverSet(server)) {
      for (const r of (await phoneRaids(env, one)).raids) raids.push({ ...r, s: one });
    }
    return { raids };
  }

  const data = await (await firstsDownload(env, server, "")).json();
  const firsts = data.firsts || [];
  const expansion = await raidExpansions(env, server, firsts.map((f) => f.mob));
  return {
    raids: firsts.map((f) => {
      const count = new Map();
      for (const p of f.fight?.p || []) if (p.g) count.set(p.g, (count.get(p.g) || 0) + 1);
      const guild = [...count].sort((a, b) => b[1] - a[1])[0];
      return { m: f.mob, t: f.first, g: guild ? guild[0] : "", v: f.verified ? 1 : 0, x: expansion.get(f.mob.toLowerCase()) || 0 };
    }),
  };
}

const bareName = (s) => s.trim().toLowerCase().replace(/^the /, "");

/** Each raid mob's expansion: from the Conqueror list, else from the zone it is killed in most on this server (0 when unknown). */
async function raidExpansions(env, server, mobs) {
  const result = new Map();
  const left = [];
  for (const m of mobs) {
    const x = MOB_EXPANSION[m.trim().toLowerCase()];
    if (x) result.set(m.toLowerCase(), x);
    else left.push(m);
  }

  for (let i = 0; i < left.length; i += 80) {
    const chunk = left.slice(i, i + 80);
    const { results } = await env.DB.prepare(
      `SELECT mob, zone, SUM(count) AS n FROM totals WHERE server = ? AND kind = 0 AND item = '' AND mob IN (${chunk.map(() => "?").join(",")}) ` +
      "GROUP BY mob, zone ORDER BY n DESC").bind(server, ...chunk).all();
    for (const r of results || []) {
      const key = r.mob.toLowerCase();
      const x = ZONE_EXPANSION[bareName(r.zone)];
      if (x && !result.has(key)) result.set(key, x);
    }
  }

  return result;
}

/** Every item that drops in a zone, with each mob's drops and kills (the phone page groups them by item). */
async function zoneDrops(env, server, zone) {
  if (!zone || zone.length > 64) return json({ rows: [] });
  const set = tableSet(server);
  const counted = tableSum(server);
  const { results } = await env.DB.prepare(
    `WITH d AS (SELECT item, mob, ${counted} AS n FROM totals WHERE server IN ${inList(set)} AND kind = 1 AND zone = ? GROUP BY item, mob), ` +
    `k AS (SELECT mob, ${counted} AS n FROM totals WHERE server IN ${inList(set)} AND kind = 0 AND item = '' AND zone = ? GROUP BY mob) ` +
    "SELECT d.item AS i, d.mob AS m, ? AS z, d.n AS d, COALESCE(k.n, 0) AS k FROM d LEFT JOIN k ON k.mob = d.mob ORDER BY d.item LIMIT ?")
    .bind(...set, zone, ...set, zone, zone, 5000).all();
  return json({ rows: results || [] }, 200, { "Cache-Control": "public, max-age=600" });
}

/**
 * When each counted row of totals was first seen: one step in events_by_key per row. (Grouping the events themselves read every event of the
 * servers, millions of rows for a pooled table.)
 */
const FIRST_SEEN = "(SELECT e.t FROM events e WHERE e.server = t.server AND e.kind = t.kind AND e.zone = t.zone AND e.mob = t.mob AND e.item = t.item " +
  "AND e.contributor NOT IN (SELECT id FROM installs WHERE blocked = 1) ORDER BY e.t LIMIT 1)";

/**
 * The 20 items whose first drop on these servers is the most recent (by the time in game, newest first), with where. An item was first seen no
 * later than the oldest last_seen of its rows, so only the 300 items with the newest one are looked up.
 */
async function newItems(env, server) {
  const set = countedSet(server);
  const { results } = await env.DB.prepare(
    `WITH c AS (SELECT item FROM totals WHERE server IN ${inList(set)} AND kind = 1 GROUP BY item ORDER BY MIN(last_seen) DESC LIMIT 300) ` +
    `SELECT i, MIN(f) AS t, z, m FROM (SELECT t.item AS i, t.zone AS z, t.mob AS m, ${FIRST_SEEN} AS f FROM totals t ` +
    `WHERE t.server IN ${inList(set)} AND t.kind = 1 AND ${REAL_ZONE} AND t.item IN (SELECT item FROM c)) ` +
    "WHERE f > 0 GROUP BY i ORDER BY MIN(f) DESC LIMIT 20").bind(...set, ...set).all();
  return { rows: results || [] };
}

// Old app versions took a monk stance for a zone.
const REAL_ZONE = "t.zone NOT LIKE '%stance adequately'";

/** The 20 mobs whose first kill on these servers is the most recent (newest first), pets left out; a name in two zones is two mobs, as in the search. */
async function newMobs(env, server) {
  const set = countedSet(server);
  const { results } = await env.DB.prepare(
    `SELECT m, z, MIN(f) AS t FROM (SELECT t.mob AS m, t.zone AS z, ${FIRST_SEEN} AS f FROM totals t ` +
    `WHERE t.server IN ${inList(set)} AND t.kind = 0 AND t.item = '' AND t.zone <> '' AND ${REAL_ZONE} AND t.mob NOT LIKE '%\`s pet' AND t.mob NOT LIKE '%\`s warder') ` +
    "WHERE f > 0 GROUP BY m, z ORDER BY MIN(f) DESC LIMIT 20").bind(...set).all();
  return { rows: results || [] };
}

/** Raid boss benchmarks without anyone's name: each boss's best shared DPS per class and how many fights it comes from. */
async function phoneBenchmarks(env, server) {
  const out = [];
  for (const one of serverSet(server)) {
    const data = await (await firstsDownload(env, one, "")).json();
    for (const b of data.benchmarks || []) {
      const best = Math.max(0, ...(b.top || []));
      if (best > 0) out.push({ m: b.mob, c: b.class, b: Math.round(best * 10) / 10, f: b.fights || 0 });
    }
  }
  return { rows: out };
}

async function itemSearch(env, server, text) {
  const q = text.trim();
  if (!knownServer(server)) return json({ error: "Bad server." }, 400);
  if (q.length < 2 || q.length > 60) return json({ rows: [] });
  const set = tableSet(server);
  const counted = tableSum(server);
  const like = "%" + q.replace(/[\\%_]/g, (c) => "\\" + c) + "%";
  // Every mob of the first MAX_ITEMS matching items (the page shows one card per item); pooled servers are added together.
  const { results } = await env.DB.prepare(
    `WITH hit AS (SELECT DISTINCT item FROM totals WHERE server IN ${inList(set)} AND kind = 1 AND item LIKE ? ESCAPE '\\' ORDER BY item LIMIT ?), ` +
    `d AS (SELECT t.item, t.mob, t.zone, ${counted} AS n FROM totals t JOIN hit ON hit.item = t.item WHERE t.server IN ${inList(set)} AND t.kind = 1 ` +
    "GROUP BY t.item, t.mob, t.zone), " +
    `k AS (SELECT mob, zone, ${counted} AS n FROM totals WHERE server IN ${inList(set)} AND kind = 0 AND item = '' GROUP BY mob, zone) ` +
    "SELECT d.item AS i, d.mob AS m, d.zone AS z, d.n AS d, COALESCE(k.n, 0) AS k FROM d LEFT JOIN k ON k.mob = d.mob AND k.zone = d.zone " +
    "ORDER BY d.item, d.n DESC LIMIT ?")
    .bind(...set, like, MAX_ITEMS + 1, ...set, ...set, MAX_ITEM_ROWS).all();
  return json({ rows: results || [] }, 200, { "Cache-Control": "public, max-age=300" });
}

async function phoneUpload(request, env, id) {
  const phoneKey = request.headers.get("X-Phone-Key") || "";
  if (!KEY.test(phoneKey)) return json({ error: "Missing phone key." }, 400);
  const install = await installFor(request, env, id);
  if (install.error) return install.error;

  const bytes = new Uint8Array(await request.arrayBuffer());
  if (bytes.byteLength === 0 || bytes.byteLength > MAX_PHONE_BYTES) return json({ error: "The item list is empty or too big." }, 413);
  if (bytes[0] !== 0x1f || bytes[1] !== 0x8b) return json({ error: "Send the item list gzipped." }, 400);

  const now = Math.floor(Date.now() / 1000);
  const last = await env.DB.prepare("SELECT updated FROM phone_items WHERE id = ?").bind(id).first();
  if (last && now - last.updated < PHONE_MIN_SECONDS) return json({ error: "Uploaded a moment ago." }, 429);

  await env.FILES.put("phone/" + id, bytes);
  await env.DB.prepare(
    "INSERT INTO phone_items (id, key_hash, updated, size) VALUES (?, ?, ?, ?) " +
    "ON CONFLICT(id) DO UPDATE SET key_hash = excluded.key_hash, updated = excluded.updated, size = excluded.size")
    .bind(id, await sha256(phoneKey), now, bytes.byteLength).run();
  return json({ ok: true });
}

async function phoneDownload(request, env) {
  const phoneKey = request.headers.get("X-Phone-Key") || "";
  if (!KEY.test(phoneKey)) return json({ error: "Open the link from EQ Overwatch again." }, 401);
  const row = await env.DB.prepare("SELECT id, updated FROM phone_items WHERE key_hash = ?").bind(await sha256(phoneKey)).first();
  const body = row ? await env.FILES.get("phone/" + row.id, { type: "stream" }) : null;
  if (!body) return json({ error: "No items for this link. Turn on phone item search in EQ Overwatch, or open its newest link." }, 404);
  return new Response(body, { headers: { "Content-Type": "application/gzip", "Cache-Control": "no-store", "X-Updated": String(row.updated) } });
}

async function phoneRemove(request, env, id) {
  const install = await installFor(request, env, id);
  if (install.error) return install.error;
  await env.FILES.delete("phone/" + id);
  await env.DB.prepare("DELETE FROM phone_items WHERE id = ?").bind(id).run();
  return json({ ok: true });
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ player count â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ item focus lookup â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

const ITEM_NAME = /^[A-Za-z0-9 '`,.:()\-]{2,80}$/;
const ITEM_ID = /^[0-9]{1,8}$/;
const ITEM_FOUND_TTL = 60 * 86400;
const ITEM_MISSING_TTL = 7 * 86400;

/** An item's focus effects, from the cache or, the first time anyone asks, from the item source's item page or name search. */
async function itemFocus(env, name, id) {
  name = name.trim();
  if (!(id ? ITEM_ID.test(id) : ITEM_NAME.test(name))) {
    return json({ error: "Bad item name or id." }, 400);
  }

  if (!env.ITEM_SOURCE) {
    return json({ error: "Item lookup is not set up." }, 503);
  }

  const key = "itemfocus:" + (id ? "id:" + id : "name:" + name.toLowerCase());
  const cached = await env.FILES.get(key);
  if (cached) {
    return new Response(cached, { headers: { "Content-Type": "application/json", "Cache-Control": "public, max-age=86400" } });
  }

  const path = id ? "/items/" + id : "/items?name=" + encodeURIComponent(name);
  let html;
  try {
    const response = await fetch(env.ITEM_SOURCE + path, { headers: { "User-Agent": "EQOverwatch item focus lookup" } });
    html = await response.text(); // an item page answers 404 even when it shows the item
  } catch {
    return json({ error: "The item source could not be reached." }, 502);
  }

  let items = parseItems(html);
  if (!id) {
    items = items.filter(i => i.name.toLowerCase() === name.toLowerCase());
  }

  const body = JSON.stringify({ items: items.slice(0, 10) });
  await env.FILES.put(key, body, { expirationTtl: items.length > 0 ? ITEM_FOUND_TTL : ITEM_MISSING_TTL });
  return new Response(body, { headers: { "Content-Type": "application/json" } });
}

/** Every item block of an item page: id, name and each "Focus Effect" spell. */
function parseItems(html) {
  const items = [];
  const blocks = html.split(/<div id="item\d+" class="item/).slice(1);
  for (const block of blocks) {
    const id = Number((/data-id="(\d+)"/.exec(block) || [])[1] || 0);
    const name = decodeHtml(((/<span class="itemname">([^<]*)<\/span>/.exec(block)) || [])[1] || "");
    if (!id || !name) continue;
    const foci = [];
    const focus = /<label>Focus Effect:<\/label>\s*<a href="\/spells\?name=(\d+)">([^<]*)<\/a>/g;
    let m;
    while ((m = focus.exec(block)) !== null) {
      foci.push({ s: Number(m[1]), n: decodeHtml(m[2]) });
    }

    items.push({ id, name, foci });
  }

  return items;
}

function decodeHtml(text) {
  return text.replace(/&#39;/g, "'").replace(/&quot;/g, '"').replace(/&amp;/g, "&").replace(/&lt;/g, "<").replace(/&gt;/g, ">")
    .replace(/&mdash;/g, "-").trim();
}

async function ping(request, env) {
  let body;
  try {
    body = await request.json();
  } catch {
    return json({ error: "Bad request." }, 400);
  }

  const id = typeof body?.id === "string" ? body.id : "";
  const version = typeof body?.version === "string" ? body.version : "";
  if (!ID.test(id) || !VERSION.test(version)) {
    return json({ error: "Bad request." }, 400);
  }

  const today = pacificDay(Math.floor(Date.now() / 1000));
  const known = await env.DB.prepare("SELECT 1 FROM pings WHERE id = ?").bind(id).first();
  if (!known) {
    const fresh = await env.DB.prepare("SELECT COUNT(*) AS n FROM pings WHERE first_day = ?").bind(today).first();
    if (fresh && fresh.n >= MAX_NEW_PINGS_PER_DAY) {
      return json({ error: "Try again tomorrow." }, 429);
    }
  }

  const nowSeconds = Math.floor(Date.now() / 1000);
  await env.DB.prepare(
    "INSERT INTO pings (id, version, first_day, last_day, last_seen) VALUES (?, ?, ?, ?, ?) " +
    "ON CONFLICT(id) DO UPDATE SET version = excluded.version, last_day = excluded.last_day, last_seen = excluded.last_seen")
    .bind(id, version, today, today, nowSeconds).run();

  // The servers this install's characters played on lately (names only), for "players per server". At most 10.
  const servers = Array.isArray(body?.servers)
    ? [...new Set(body.servers.filter(s => typeof s === "string").map(s => s.toLowerCase()).filter(s => SERVER.test(s)))].slice(0, 10)
    : [];
  if (servers.length > 0) {
    await env.DB.batch(servers.map(s => env.DB.prepare(
      "INSERT INTO ping_servers (id, server, last_day, last_seen) VALUES (?, ?, ?, ?) " +
      "ON CONFLICT(id, server) DO UPDATE SET last_day = excluded.last_day, last_seen = excluded.last_seen")
      .bind(id, s, today, nowSeconds)));
  }

  return json({ ok: true });
}

// The tables of anonymous data and the column that says whose row it is. Server First, the ranking and phone items (with names) are not here.
const ANONYMOUS_TABLES = [["leveling", "contributor"], ["leveling_extra", "contributor"], ["leveling_uploads", "id"], ["task_rewards", "contributor"],
  ["task_uploads", "id"], ["hot_zones", "contributor"], ["exp_levels", "contributor"], ["boss_marks", "contributor"], ["boss_timers", "contributor"], ["mob_levels", "contributor"],
  ["mob_resists", "contributor"], ["vendor_buys", "contributor"], ["spell_eras", "contributor"], ["mobs_uploads", "id"], ["zone_bonuses", "contributor"],
  ["bonus_sizes", "contributor"], ["gate_totals", "contributor"], ["plat_rates", "contributor"]];
const MOVE_SLICE = 5000;

/**
 * 1.30.1: an install used three ids (drops, everything else, the player count). Its anonymous data and its player count go under the
 * drops id ("anonymous"); the other one ("named") keeps only what carries names. Safe to send again; which ids were an install's is not
 * kept. A row both ids have stays the anonymous id's.
 */
async function mergeIds(request, env) {
  let body;
  try {
    body = await request.json();
  } catch {
    body = null;
  }

  const id = body && typeof body.anonymous === "string" ? body.anonymous : "";
  const named = body && typeof body.named === "string" ? body.named : "";
  const count = body && typeof body.count === "string" ? body.count : "";
  if (!ID.test(id) || (named && (!ID.test(named) || named === id)) || (count && (!ID.test(count) || count === id || count === named))) {
    return json({ error: "Bad request." }, 400);
  }

  const auth = await installFor(request, env, id);
  if (auth.error) return auth.error;

  const other = named ? await env.DB.prepare("SELECT key_hash, blocked, created FROM installs WHERE id = ?").bind(named).first() : null;
  if (other) {
    const key = request.headers.get("X-Named-Key") || "";
    if (!KEY.test(key) || !equal(other.key_hash, await sha256(key))) return json({ error: "That id belongs to another install." }, 403);
    if (other.blocked) return json({ error: "This install's uploads are turned off." }, 403);
  }

  const statements = [];
  if (other) {
    for (const [table, column] of ANONYMOUS_TABLES) {
      statements.push(env.DB.prepare(`UPDATE OR IGNORE ${table} SET ${column} = ? WHERE ${column} = ?`).bind(id, named),
        env.DB.prepare(`DELETE FROM ${table} WHERE ${column} = ?`).bind(named));
    }

    statements.push(env.DB.prepare("UPDATE installs SET created = MIN(created, ?) WHERE id = ?").bind(other.created, id));
  }

  if (named) {
    statements.push(env.DB.prepare("UPDATE hooks SET owner = ? WHERE owner = ?").bind(named, id));
  }

  if (count) {
    // An id with a key is an install's own, not a player count: it is never taken over this way.
    const own = "NOT EXISTS (SELECT 1 FROM installs WHERE id = ?)";
    statements.push(
      env.DB.prepare(`INSERT INTO pings (id, version, first_day, last_day, last_seen) SELECT ?, version, first_day, last_day, last_seen FROM pings WHERE id = ? AND ${own} ` +
        "ON CONFLICT(id) DO UPDATE SET first_day = MIN(first_day, excluded.first_day), last_day = MAX(last_day, excluded.last_day), " +
        "last_seen = MAX(COALESCE(last_seen, 0), COALESCE(excluded.last_seen, 0))").bind(id, count, count),
      env.DB.prepare(`DELETE FROM pings WHERE id = ? AND ${own}`).bind(count, count),
      env.DB.prepare(`UPDATE OR IGNORE ping_servers SET id = ? WHERE id = ? AND ${own}`).bind(id, count, count),
      env.DB.prepare(`DELETE FROM ping_servers WHERE id = ? AND ${own}`).bind(count, count));
  }

  if (statements.length > 0) await env.DB.batch(statements);

  // Kills are the big table (up to 30,000 rows an install): a slice at a time, so other requests get their turn.
  while (other) {
    const to = (await env.DB.prepare("SELECT MAX(r) AS m FROM (SELECT rowid AS r FROM mob_kills WHERE contributor = ? ORDER BY rowid LIMIT ?)")
      .bind(named, MOVE_SLICE).first())?.m;
    if (!to) break;
    await env.DB.batch([
      env.DB.prepare("UPDATE OR IGNORE mob_kills SET contributor = ? WHERE contributor = ? AND rowid <= ?").bind(id, named, to),
      env.DB.prepare("DELETE FROM mob_kills WHERE contributor = ? AND rowid <= ?").bind(named, to),
    ]);
  }

  return json({ ok: true });
}

/**
 * Players counted in the last 24 hours whose count named no server they played lately: each is put on the server it played last, so the
 * servers add up to the total. Rows of { id, server }.
 */
async function lastDayWithoutServer(env, since) {
  return (await env.DB.prepare(
    "SELECT s.id AS id, s.server AS server, MAX(s.last_seen) AS seen FROM ping_servers s JOIN pings p ON p.id = s.id " +
    "WHERE p.last_seen >= ? AND NOT EXISTS (SELECT 1 FROM ping_servers r WHERE r.id = s.id AND r.last_seen >= ?) GROUP BY s.id")
    .bind(since, since).all()).results || [];
}

const GROUP_OF = `CASE WHEN server IN (${[...RANDOM_LOOT].map((s) => `'${s}'`)}) THEN '${RANDOM_POOL}' ` +
  `WHEN server IN (${countedSet(POOLED).map((s) => `'${s}'`)}) THEN '${POOLED}' END`;

/** Everyone who ever used the app (daily count, drops or leveling shared), in all and per server. Counts only. */
async function playersEver(env) {
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const [all, servers, groups] = await Promise.all([
    env.DB.prepare(`SELECT COUNT(DISTINCT id) AS n FROM (SELECT id FROM pings UNION ALL SELECT id FROM uploads WHERE id NOT IN (${blocked}) ` +
      `UNION ALL SELECT id FROM leveling_uploads WHERE id NOT IN (${blocked}))`).first(),
    env.DB.prepare(`SELECT server AS s, COUNT(DISTINCT id) AS n FROM (SELECT id, server FROM ping_servers ` +
      `UNION ALL SELECT id, server FROM uploads WHERE id NOT IN (${blocked}) UNION ALL SELECT id, server FROM leveling_uploads WHERE id NOT IN (${blocked})) ` +
      `GROUP BY server ORDER BY n DESC, server`).all(),
    env.DB.prepare(`SELECT ${GROUP_OF} AS s, COUNT(DISTINCT id) AS n FROM (SELECT id, server FROM ping_servers ` +
      `UNION ALL SELECT id, server FROM uploads WHERE id NOT IN (${blocked}) UNION ALL SELECT id, server FROM leveling_uploads WHERE id NOT IN (${blocked})) ` +
      `GROUP BY s HAVING s IS NOT NULL`).all(),
  ]);
  return { all: all?.n || 0, servers: servers.results || [], groups: groups.results || [] };
}

async function stats(env, withVersions) {
  const now = Math.floor(Date.now() / 1000);
  const today = pacificDay(now);
  const week = now - WEEK_SECONDS;
  const month = now - (30 * 86400);
  const q = (sql, ...args) => env.DB.prepare(sql).bind(...args).first();
  const [active, sharers] = await Promise.all([
    q("SELECT SUM(last_seen >= ?) AS today, SUM(last_seen >= ?) AS week, SUM(last_seen >= ?) AS month, " +
      "SUM(first_day = ?) AS new_today, SUM(first_day >= ?) AS new_week, COUNT(*) AS ever FROM pings", now - 86400, week, month, today, pacificDay(week)),
    q("SELECT COUNT(DISTINCT id) AS n FROM uploads WHERE updated >= ?", now - (30 * 86400)),
  ]);
  const perServer = async since => ((await env.DB.prepare(
    "SELECT server AS s, COUNT(*) AS n FROM ping_servers WHERE last_seen >= ? GROUP BY server ORDER BY n DESC, server").bind(since).all()).results || []);
  const serversLastDay = async () => {
    const rows = (await env.DB.prepare(
      "SELECT server AS s, COUNT(*) AS n FROM ping_servers WHERE last_seen >= ? GROUP BY server").bind(now - 86400).all()).results || [];
    const counts = new Map(rows.map(r => [r.s, r.n]));
    for (const r of await lastDayWithoutServer(env, now - 86400)) counts.set(r.server, (counts.get(r.server) || 0) + 1);
    return [...counts].map(([s, n]) => ({ s, n })).sort((a, b) => b.n - a.n || a.s.localeCompare(b.s));
  };
  const groupsLastDay = async () => (await env.DB.prepare(
    `SELECT ${GROUP_OF} AS s, COUNT(DISTINCT id) AS n FROM ping_servers WHERE last_seen >= ? GROUP BY s HAVING s IS NOT NULL`).bind(now - 86400).all()).results || [];
  const [serversToday, servers7Days, servers30Days, ever, groupsToday] =
    await Promise.all([serversLastDay(), perServer(week), perServer(month), playersEver(env), groupsLastDay()]);
  const result = {
    activeToday: active?.today || 0,
    active7Days: active?.week || 0,
    active30Days: active?.month || 0,
    newToday: active?.new_today || 0,
    new7Days: active?.new_week || 0,
    everSeen: Math.max(active?.ever || 0, ever.all),
    serversEver: ever.servers,
    groupsEver: ever.groups,
    groupsToday,
    sharingDrops: sharers?.n || 0,
    serversToday,
    servers7Days,
    servers30Days,
  };

  if (withVersions) {
    const { results } = await env.DB.prepare(
      "SELECT version, COUNT(*) AS players FROM pings WHERE last_seen >= ? GROUP BY version ORDER BY players DESC").bind(month).all();
    result.versions30Days = results;
  }

  return result;
}

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ helpers â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

// ───────────────────────── mobs that aren't raid bosses ─────────────────────────
// The admin blocks a mob wrongly marked as a raid boss (everywhere, or in one zone). Apps download the list once a day; the service leaves
// blocked mobs out of the shared marks, the ranking and Server First (only all-zone blocks there: Server First has no zones).

/**
 * The blocked mobs: everywhere (a set of lower-case names) and has(mob, zone) for a kill in a zone. A mob blocked in every zone but locked
 * as a raid boss in one still counts there, so it is not in everywhere.
 */
async function blockedMobs(env) {
  const [{ results }, locks] = await env.DB.batch([
    env.DB.prepare("SELECT mob, zone FROM raid_boss_blocked"),
    env.DB.prepare("SELECT mob, zone FROM raid_boss_locked WHERE zone <> ''"),
  ]);
  const lockedIn = new Set((locks.results || []).map((r) => r.mob.toLowerCase() + "|" + r.zone.toLowerCase()));
  const lockedSomewhere = new Set((locks.results || []).map((r) => r.mob.toLowerCase()));
  const everywhere = new Set();
  const inZone = new Set();
  for (const r of results || []) {
    if (!r.zone) everywhere.add(r.mob.toLowerCase());
    else inZone.add(r.mob.toLowerCase() + "|" + r.zone.toLowerCase());
  }

  const has = (mob, zone) => {
    const m = String(mob || "").trim().toLowerCase();
    const mz = zone ? m + "|" + String(zone).trim().toLowerCase() : "";
    return (mz !== "" && inZone.has(mz)) || (everywhere.has(m) && !lockedIn.has(mz));
  };
  return { everywhere: new Set([...everywhere].filter((m) => !lockedSomewhere.has(m))), has };
}

/** The public list: { blocked: [{ m, z }], locked: [{ m, z }] } (z empty: every zone). */
async function blockedDownload(env) {
  const [blocks, locks] = await env.DB.batch([
    env.DB.prepare("SELECT mob, zone FROM raid_boss_blocked ORDER BY mob, zone"),
    env.DB.prepare("SELECT mob, zone FROM raid_boss_locked ORDER BY mob, zone"),
  ]);
  const list = (rows) => (rows.results || []).map((r) => ({ m: r.mob, z: r.zone }));
  return { blocked: list(blocks), locked: list(locks) };
}

/** Admin review: every mob marked by an install, with its installs, the zones and kills in the ranking, and its blocks and locks. */
async function adminMarks(env) {
  const blocked = "SELECT id FROM installs WHERE blocked = 1";
  const [marks, zones, blocks, locks] = await env.DB.batch([
    env.DB.prepare(`SELECT MIN(mob) AS m, COUNT(DISTINCT contributor) AS n FROM boss_marks WHERE contributor NOT IN (${blocked}) GROUP BY mob`),
    env.DB.prepare(`SELECT mob, zone, COUNT(DISTINCT t) AS k FROM ranking WHERE contributor NOT IN (${blocked}) GROUP BY mob, zone`),
    env.DB.prepare("SELECT mob, zone, note, added FROM raid_boss_blocked"),
    env.DB.prepare("SELECT mob, zone, note, added FROM raid_boss_locked"),
  ]);
  const byMob = new Map();
  const entry = (name) => {
    const key = name.toLowerCase();
    if (!byMob.has(key)) byMob.set(key, { m: name, n: 0, zones: [], blocks: [], locks: [] });
    return byMob.get(key);
  };
  for (const r of marks.results || []) entry(r.m).n = r.n;
  for (const r of blocks.results || []) entry(r.mob).blocks.push({ z: r.zone, note: r.note, added: r.added });
  for (const r of locks.results || []) entry(r.mob).locks.push({ z: r.zone, note: r.note, added: r.added });
  for (const r of zones.results || []) if (byMob.has(r.mob.toLowerCase())) entry(r.mob).zones.push({ z: r.zone, k: r.k });
  return { mobs: [...byMob.values()].sort((a, b) => a.m.localeCompare(b.m)) };
}

/**
 * Admin: puts a mob ({ m, z, note }) on the blocked or the locked (always a raid boss) list, or takes it off ({ m, z }); z empty means
 * every zone. A mob is on one list only for the same zone.
 */
async function adminBlock(request, env, list, add) {
  const [table, other] = list === "locked" ? ["raid_boss_locked", "raid_boss_blocked"] : ["raid_boss_blocked", "raid_boss_locked"];
  let body;
  try {
    body = JSON.parse(await request.text());
  } catch {
    body = null;
  }

  const mob = body && typeof body.m === "string" ? body.m.trim() : "";
  const zone = body && typeof body.z === "string" ? body.z.trim() : "";
  if (mob.length === 0 || mob.length > 64 || zone.length > 64) {
    return json({ error: "Give a mob (and a zone, or none for every zone)." }, 400);
  }

  if (add) {
    const note = typeof body.note === "string" ? body.note.slice(0, 200) : "";
    await env.DB.batch([
      env.DB.prepare(`DELETE FROM ${other} WHERE mob = ? AND zone = ?`).bind(mob, zone),
      env.DB.prepare(`INSERT INTO ${table} (mob, zone, note, added) VALUES (?, ?, ?, ?) ON CONFLICT(mob, zone) DO UPDATE SET note = excluded.note`)
        .bind(mob, zone, note, Math.floor(Date.now() / 1000)),
    ]);
  } else {
    await env.DB.prepare(`DELETE FROM ${table} WHERE mob = ? AND zone = ?`).bind(mob, zone).run();
  }

  await caches.default.delete(new Request("https://cache.eqoverwatch/phone/raid-boss-lists")).catch(() => {});
  return json({ ok: true, mob, zone, [list]: add });
}

async function isAdmin(request, env) {
  const header = request.headers.get("Authorization") || "";
  if (!env.ADMIN_KEY || !header.startsWith("Bearer ")) {
    return false;
  }

  return equal(await sha256(header.slice(7)), await sha256(env.ADMIN_KEY));
}

function mergedKey(server) {
  return `merged/${server}`;
}

function eventKey(e) {
  return `${e.kind}|${e.zone.toLowerCase()}|${e.mob.toLowerCase()}|${(e.item || "").toLowerCase()}|${e.t}`;
}

function groupKey(e) {
  return `${e.kind}|${e.zone.toLowerCase()}|${e.mob.toLowerCase()}|${(e.item || "").toLowerCase()}`;
}

function day(unixSeconds) {
  return new Date(unixSeconds * 1000).toISOString().slice(0, 10);
}

function concat(chunks, total) {
  const out = new Uint8Array(total);
  let at = 0;
  for (const c of chunks) {
    out.set(c, at);
    at += c.length;
  }

  return out;
}

async function gzip(text) {
  const stream = new Blob([new TextEncoder().encode(text)]).stream().pipeThrough(new CompressionStream("gzip"));
  return await new Response(stream).arrayBuffer();
}

// ───────────── Sharing error reports ─────────────

const ERROR_KEEP_SECONDS = 90 * 86400;
const ERRORS_PER_INSTALL_PER_DAY = 50;
const ERRORS_PER_DAY = 5000;
const ERROR_TEXT = 300;

/**
 * Sharing errors an app ran into: what failed, the reply code, the message (the app takes out names and paths) and the version that was
 * running then. No install key is needed, so an install whose key is refused can still report it; the id is kept only as a hash, to tell
 * one player's repeated errors from many players'. The same error again adds to its count. Kept 90 days.
 */
async function errorsReport(request, env) {
  if (Number(request.headers.get("Content-Length") || "0") > 32 * 1024) return json({ error: "Too big." }, 413);
  let body;
  try {
    body = await request.json();
  } catch {
    return json({ error: "Bad JSON." }, 400);
  }

  const id = typeof body?.id === "string" ? body.id : "";
  const reports = Array.isArray(body?.reports) ? body.reports.slice(0, ERRORS_PER_INSTALL_PER_DAY) : [];
  if (!ID.test(id) || reports.length === 0) return json({ error: "That isn't an error report." }, 400);

  const now = Math.floor(Date.now() / 1000);
  const install = (await sha256("errors|" + id)).slice(0, 16);
  const [mine, all] = await Promise.all([
    env.DB.prepare("SELECT COUNT(*) AS n FROM error_reports WHERE install = ? AND last >= ?").bind(install, now - 86400).first(),
    env.DB.prepare("SELECT COUNT(*) AS n FROM error_reports WHERE last >= ?").bind(now - 86400).first(),
  ]);
  if ((mine?.n || 0) >= ERRORS_PER_INSTALL_PER_DAY || (all?.n || 0) >= ERRORS_PER_DAY) {
    return json({ error: "Enough error reports for today." }, 429);
  }

  const text = (v, n) => (typeof v === "string" ? v.trim().slice(0, n) : "");
  const statements = [env.DB.prepare("DELETE FROM error_reports WHERE last < ?").bind(now - ERROR_KEEP_SECONDS)];
  for (const r of reports) {
    const kind = text(r?.kind, 40), message = text(r?.msg, ERROR_TEXT), req = text(r?.req, 80), detail = text(r?.d, 200);
    if (!kind || !message || message.includes(OUTDATED_TEXT)) continue; // a version too old to share: expected, not a fault
    const t = Number.isFinite(r?.t) ? Math.min(now, Math.max(now - ERROR_KEEP_SECONDS, Math.floor(r.t))) : now;
    const count = Number.isFinite(r?.n) ? Math.min(1000, Math.max(1, Math.floor(r.n))) : 1;
    statements.push(env.DB.prepare(
      "INSERT INTO error_reports (install, version, edition, kind, status, message, request, detail, first, last, count) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?) " +
      "ON CONFLICT(install, version, kind, status, message, request, detail) DO UPDATE SET count = count + excluded.count, " +
      "first = MIN(first, excluded.first), last = MAX(last, excluded.last)")
      .bind(install, text(r?.v, 20) || "?", text(r?.e, 40), kind, Number.isFinite(r?.status) ? Math.floor(r.status) : 0, message, req, detail, t, t, count));
  }

  await env.DB.batch(statements);
  return json({ ok: true, kept: statements.length - 1 });
}

async function sha256(text) {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  return [...new Uint8Array(digest)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

function equal(a, b) {
  if (a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return diff === 0;
}

function json(value, status = 200, headers = {}) {
  return new Response(JSON.stringify(value), { status, headers: { "Content-Type": "application/json", ...headers } });
}
