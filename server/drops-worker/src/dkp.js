// Guild DKP: raid ticks, balances, items won and history for a guild, behind the invite code its leader hands out.
//
// Not tied to any sharing id: joining gives an app a random key for that one guild (X-Dkp-Key; only its hash is kept). What someone may do
// comes from the guild rank of the character they act as (X-Dkp-As), and every rule is checked here, never only in the app.
//
//   POST   /v1/dkp/create                { name, server, as, names, members, test, values, ranks } a new guild from its leader's guild dump; ticks and bids start
//                                        once another member confirmed who leads it
//   POST   /v1/dkp/join                  { code, names } asks to join with the invite code; with look: true only says which guild it is and who is on its roster
//   GET    /v1/dkp/{guild}[?have=R]      everything a member may see; { same: true } when nothing changed since R
//   GET    /v1/dkp/{guild}/history?name= a player's DKP changes, newest first
//   GET    /v1/dkp/{guild}/log[?before=I] every change for every member, newest first: ticks, items, corrections, imports, settings
//   GET    /v1/dkp/{guild}/changes[?name=N&after=I] every DKP change of every character, by character, for the export
//   GET    /v1/dkp/{guild}/bids          the items up for bids, and your own bids; nobody's bids are shown to anyone before the time is up
//   POST   /v1/dkp/{guild}/{action}      see ACTIONS

const DAY = 86400;
const WAIT = DAY; // how long a returning leader one officer approved waits for an objection
const CONFIRMS = 1; // other members who have to confirm a new guild's leaders, or a new guild leader
const CLEAR = 3; // members who moved together before a renamed rank keeps its role by itself
const HEX = /^[0-9a-f]{20}$/;
const KEY = /^[A-Za-z0-9_-]{32,64}$/;
const NAME = /^[A-Za-z]{2,20}$/;
const SERVER = /^[a-z0-9_-]{2,32}$/;
const CODE_LETTERS = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
const ROLES = ["leader", "officer", "raid", "member"];
const MAX_MEMBERS = 3000;
const MAX_BODY = 2 * 1024 * 1024;
const MAX_GUILDS_PER_DAY = 100;
const MAX_WAITING = 200;
const SAME_DUMP = 120; // raid dumps this close together are one tick
const BID_TIME = 120; // seconds, until the guild leader sets another time
const CODE_WAITS = 3600; // approved items wait this long for their code to be said in raid chat

class Refused extends Error {
  constructor(message, status = 400) {
    super(message);
    this.status = status;
  }
}

const now = () => Math.floor(Date.now() / 1000);
const low = (s) => String(s || "").toLowerCase();
const text = (s, max) => String(s ?? "").replace(/[\u0000-\u001f]/g, " ").trim().slice(0, max);
const money = (n) => Math.round(Number(n) * 100) / 100;
const number = (v, lo, hi, what) => {
  const n = typeof v === "number" ? v : NaN;
  if (!Number.isFinite(n) || n < lo || n > hi) throw new Refused(`${what} isn't a number from ${lo} to ${hi}.`);
  return money(n);
};
const random = (length, letters) => [...crypto.getRandomValues(new Uint8Array(length * 4))].filter((b) => b < 256 - (256 % letters.length)).slice(0, length).map((b) => letters[b % letters.length]).join("");
const newCode = () => random(8, CODE_LETTERS);
const newId = () => random(20, "0123456789abcdef");

async function hash(value) {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(value));
  return [...new Uint8Array(digest)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

function reply(value, status = 200) {
  return new Response(JSON.stringify(value), { status, headers: { "Content-Type": "application/json", "Cache-Control": "no-store" } });
}

export async function dkp(request, env, parts, url) {
  try {
    const key = request.headers.get("X-Dkp-Key") || "";
    if (!KEY.test(key)) throw new Refused("This app has no key for the guild.", 403);
    const keyHash = await hash(key);
    if (request.method === "GET") {
      if (!HEX.test(parts[2] || "")) throw new Refused("No such guild.", 404);
      if (parts.length === 3) return reply(await retry(() => state(env, parts[2], keyHash, request, Number(url.searchParams.get("have") || 0))));
      if (parts.length === 4 && parts[3] === "history") return reply(await history(env, parts[2], keyHash, request, url.searchParams.get("name")));
      if (parts.length === 4 && parts[3] === "log") return reply(await log(env, parts[2], keyHash, request, Number(url.searchParams.get("before") || 0)));
      if (parts.length === 4 && parts[3] === "changes") return reply(await changes(env, parts[2], keyHash, request, url.searchParams.get("name") || "", Number(url.searchParams.get("after") || 0)));
      if (parts.length === 4 && parts[3] === "bids") {
        const c = await load(env, parts[2], keyHash, request);
        if (c.mine.status !== "active") throw new Refused("Your guild leader hasn't approved you yet.", 403);
        return reply(await bidding(c));
      }

      throw new Refused("Not found.", 404);
    }

    if (request.method !== "POST") throw new Refused("Not found.", 404);
    const raw = await request.text();
    if (raw.length > MAX_BODY) throw new Refused("That is too big.", 413);
    let body;
    try {
      body = JSON.parse(raw);
    } catch {
      body = null;
    }

    if (!body || typeof body !== "object" || Array.isArray(body)) throw new Refused("Bad request.");
    if (parts.length === 3 && parts[2] === "create") return reply(await create(env, keyHash, body));
    if (parts.length === 3 && parts[2] === "join") return reply(await retry(() => join(env, keyHash, body)));
    if (parts.length === 4 && HEX.test(parts[2]) && Object.hasOwn(ACTIONS, parts[3])) {
      const [roles, run] = ACTIONS[parts[3]];
      return reply(await retry(async () => {
        const c = await load(env, parts[2], keyHash, request);
        await settle(c);
        if (c.mine.status !== "active") throw new Refused("Your guild leader hasn't approved you yet.", 403);
        if (roles && !roles.includes(c.role)) throw new Refused(c.as ? `${c.as.shown} isn't allowed to do that.` : "You aren't allowed to do that.", 403);
        if (UNCONFIRMED.has(parts[3]) && c.guild.change?.fresh) throw new Refused("Another member has to confirm the guild's leaders first.", 409);
        return (await run(c, body)) || { ok: true };
      }));
    }

    throw new Refused("Not found.", 404);
  } catch (err) {
    if (err instanceof Refused) return reply({ error: err.message }, err.status);
    throw err;
  }
}

/** Two changes at the same moment: the second one starts over from what the first one left. */
async function retry(run) {
  for (let i = 0; ; i++) {
    try {
      return await run();
    } catch (err) {
      if (i >= 5 || !/dkp_revs/.test(String(err && err.message))) throw err;
      await new Promise((r) => setTimeout(r, 30 + Math.random() * 120));
    }
  }
}

// ---- reading -------------------------------------------------------------------------------------------------------------------------

async function member(env, id, keyHash) {
  const [g, j] = await env.DB.batch([
    env.DB.prepare("SELECT * FROM dkp_guilds WHERE id = ?").bind(id),
    env.DB.prepare("SELECT * FROM dkp_joins WHERE guild = ? AND key = ?").bind(id, keyHash),
  ]);
  const guild = g.results[0];
  const mine = j.results[0];
  if (!guild || !mine) throw new Refused(guild ? "You aren't in this guild's DKP any more. Join again with the invite code." : "This guild's DKP was deleted.", guild ? 403 : 404);
  guild.settings = JSON.parse(guild.settings);
  guild.change = guild.leader_change ? JSON.parse(guild.leader_change) : null;
  return { guild, mine };
}

async function load(env, id, keyHash, request) {
  const { guild, mine } = await member(env, id, keyHash);
  return fill(env, guild, mine, request);
}

async function fill(env, guild, mine, request) {
  const waiting = mine.status !== "active";
  if (waiting && !(guild.due && guild.due <= now())) throw new Refused(mine.status === "declined" ? "The guild leader declined your request." : "Your guild leader hasn't approved you yet.", 403);
  const rows = (await env.DB.prepare("SELECT * FROM dkp_chars WHERE guild = ?").bind(guild.id).all()).results;
  const c = { env, guild, mine, chars: new Map(rows.map((r) => [r.name, r])), batch: [], wanted: low(request.headers.get("X-Dkp-As")) };
  act(c);
  c.roles = leaders(c);
  return c;
}

/** Who leads, and who may do what: when this changes, the members' confirmations start over. */
const leaders = (c) => [...c.chars.values()].map((m) => [m.name, roleOf(c.guild, m)]).filter(([, r]) => r !== "member").sort().join();

const pcNames = (j) => JSON.parse(j.names || "[]");

/** One of the characters this PC joined with. The same player's characters on another PC don't count: a PC has only the rights of its own. */
function own(c, char) {
  c.mine.set ||= new Set(pcNames(c.mine));
  return !!char.player && char.player === c.mine.player && c.mine.set.has(char.name);
}

/** Which character they act as, and what its rank may do. Without one (or with someone else's): a plain member. */
function act(c) {
  const as = c.chars.get(c.wanted);
  c.as = as && own(c, as) ? as : null;
  c.role = c.mine.status === "active" && c.as ? roleOf(c.guild, c.as) : "member";
}

function roleOf(guild, char) {
  if (char.name === guild.settings.leader) return "leader";
  if (char.state !== "here") return "member";
  const s = guild.settings;
  // Promoted to the leader's rank: until the change is confirmed, the role before it stays.
  if (s.keep && char.rank === s.leaderRank && s.ranks[char.rank] === "member" && Object.hasOwn(s.keep, char.name)) return s.keep[char.name];
  const role = Object.hasOwn(s.ranks, char.rank) ? s.ranks[char.rank] : "member";
  return role === "officer" || role === "raid" ? role : "member";
}

/** The character whose DKP this one uses: its main when alts share, else itself. */
function account(c, char) {
  return c.guild.settings.share ? c.chars.get(char.main || char.name) || char : char;
}

/** Whether a character earns DKP from ticks: what the leader ticked, else mains do and alts don't. */
function earns(char) {
  return char.earn === 1 || char.earn === 0 ? char.earn === 1 : !char.alt && !char.main;
}

function groupOf(c, char) {
  const main = char.main || char.name;
  return [...c.chars.values()].filter((x) => (x.main || x.name) === main);
}

function dkpOf(c, char) {
  return c.guild.settings.share ? money(groupOf(c, char).reduce((s, x) => s + x.balance, 0)) : char.balance;
}

/** Who of a player's characters earned a tick: the one it was given to if it was there, else (ticks from before 1.34.10) the one that was. */
function earner(tick, name, group) {
  if (!tick) return name;
  const idle = new Set(JSON.parse(tick.idle));
  const there = JSON.parse(tick.names).filter((n) => !idle.has(n));
  return there.includes(name) ? name : group.find((m) => there.includes(m.name))?.name || name;
}

/**
 * Shared DKP given to each character: what it had when sharing began and earned since, less its part of what the player spent (by how much each one
 * earned). The player's total stays the same. Writes the changes to c.batch and returns what each one gets. groups: [main's name, its characters].
 */
async function separate(c, groups) {
  const list = groups.filter(([, g]) => g.length > 1);
  if (!list.length) return [];
  const since = c.guild.settings.since || 0;
  const db = c.env.DB;
  const rows = (await db.prepare("SELECT id, name, change, kind, tick FROM dkp_entries WHERE guild = ? AND name IN (SELECT value FROM json_each(?)) AND id > ? ORDER BY id").bind(c.guild.id, JSON.stringify(list.flatMap(([, g]) => g).map((m) => m.name)), since).all()).results;
  const ids = [...new Set(rows.map((r) => r.tick).filter((t) => t > 0))];
  const ticks = new Map(ids.length ? (await db.prepare("SELECT id, names, idle FROM dkp_ticks WHERE guild = ? AND id IN (SELECT value FROM json_each(?))").bind(c.guild.id, JSON.stringify(ids)).all()).results.map((t) => [t.id, t]) : []);
  const entries = [];
  const done = list.map(([name, group]) => {
    group.sort((a, b) => (b.name === name) - (a.name === name) || (a.name < b.name ? -1 : 1));
    const main = group[0];
    const names = new Set(group.map((m) => m.name));
    const all = rows.filter((r) => names.has(r.name));
    const from = all.reduce((n, r) => (r.kind === "split" ? r.id : n), since);
    const mine = all.filter((r) => r.id > from);
    const had = new Map(group.map((m) => [m.name, mine.reduce((s, r) => (r.name === m.name ? s - r.change : s), m.balance)]));
    let spent = 0;
    for (const r of mine) {
      if (r.kind === "item" || (r.kind === "undo" && !r.tick)) spent -= r.change;
      else {
        const who = r.tick ? earner(ticks.get(r.tick), r.name, group) : r.name;
        had.set(who, had.get(who) + r.change);
      }
    }

    spent = money(spent);
    const whole = [...had.values()].reduce((s, d) => s + Math.max(0, d), 0);
    const out = group.map((m) => {
      const earned = money(had.get(m.name));
      const part = whole > 0 ? Math.max(0, earned) / whole : m === main ? 1 : 0;
      return { m, earned, part, spent: money(spent * part) };
    });
    const first = out.find((o) => o.m === main);
    first.spent = money(first.spent + spent - out.reduce((s, o) => s + o.spent, 0));
    for (const o of out) {
      const dkp = money(o.earned - o.spent);
      const change = money(dkp - o.m.balance);
      if (change || (spent && o.part)) entries.push([o.m.name, change, JSON.stringify({ p: spent ? o.part : 0, from, main: main.name })]);
      o.dkp = o.m.balance = dkp;
    }

    return { n: main.shown, rows: out.map((o) => ({ n: o.m.shown, e: o.earned, p: Math.round(o.part * 10000) / 100, s: o.spent, d: o.dkp })) };
  });
  if (entries.length) addEntries(c, entries, { reason: "Shared DKP given to each character", kind: "split" });
  return done;
}

/** Who gets the DKP of an undone item back: the winner, or everyone who paid a part of it when shared DKP was separated after it. */
async function refund(c, row) {
  const splits = (await c.env.DB.prepare("SELECT id, t, name, item FROM dkp_entries WHERE guild = ? AND kind = 'split' AND id > ? ORDER BY id").bind(c.guild.id, row.id).all()).results.map((r) => ({ ...r, ...JSON.parse(r.item) }));
  const main = splits.find((r) => r.name === row.name)?.main;
  const first = splits.find((r) => r.main === main);
  const parts = main && first.from < row.id ? splits.filter((r) => r.main === main && r.t === first.t && r.p > 0) : [];
  if (!parts.length) return [[row.name, -row.change]];
  const back = parts.map((r) => [r.name, money(-row.change * r.p)]);
  back[0][1] = money(back[0][1] - row.change - back.reduce((s, [, d]) => s + d, 0));
  return back.filter(([, d]) => d !== 0);
}

// ---- writing -------------------------------------------------------------------------------------------------------------------------

/** Writes everything gathered in c.batch at once. Only one change can have each number, so two at the same moment never mix. */
async function save(c) {
  const g = c.guild;
  const rev = g.rev + 1;
  if (g.change?.fresh && c.roles !== undefined && leaders(c) !== c.roles) {
    Object.assign(g.change, { n: g.change.n + 1, yes: [], no: [] });
    c.roles = leaders(c);
  }

  await c.env.DB.batch([
    c.env.DB.prepare("INSERT INTO dkp_revs (guild, rev) VALUES (?, ?)").bind(g.id, rev),
    c.env.DB.prepare("DELETE FROM dkp_revs WHERE guild = ? AND rev < ?").bind(g.id, rev),
    ...c.batch,
    c.env.DB.prepare("UPDATE dkp_guilds SET rev = ?, code = ?, settings = ?, leader_change = ?, full = ?, due = ? WHERE id = ?")
      .bind(rev, g.code, JSON.stringify(g.settings), g.change ? JSON.stringify(g.change) : "", g.full, g.due || 0, g.id),
  ]);
  g.rev = rev;
  c.batch = [];
}

function addEntries(c, changes, { t = now(), reason, kind, item = "", tick = 0 }) {
  const list = JSON.stringify(changes.map(([n, d, i]) => ({ n, d: money(d), i: i ?? item })));
  c.batch.push(
    c.env.DB.prepare("INSERT INTO dkp_entries (guild, t, name, change, reason, by, kind, item, tick) SELECT ?1, ?2, json_extract(value, '$.n'), json_extract(value, '$.d'), ?3, ?4, ?5, json_extract(value, '$.i'), ?6 FROM json_each(?7)")
      .bind(c.guild.id, t, reason, c.as ? c.as.shown : "", kind, tick, list),
    c.env.DB.prepare("UPDATE dkp_chars SET balance = ROUND(balance + (SELECT SUM(json_extract(value, '$.d')) FROM json_each(?2) WHERE json_extract(value, '$.n') = dkp_chars.name), 2) WHERE guild = ?1 AND name IN (SELECT json_extract(value, '$.n') FROM json_each(?2))")
      .bind(c.guild.id, list));
}

/** A line in the guild's own history (leader changes, approvals, settings). For a tick (kind award or delete) it stands for everyone who got it. */
function note(c, reason, { kind = "guild", change = 0, tick = 0, by = c.as ? c.as.shown : "" } = {}) {
  c.batch.push(c.env.DB.prepare("INSERT INTO dkp_entries (guild, t, name, change, reason, by, kind, item, tick) VALUES (?, ?, '', ?, ?, ?, ?, '', ?)")
    .bind(c.guild.id, now(), change, reason.slice(0, 1000), by, kind, tick));
}

function putChars(c, rows) {
  if (!rows.length) return;
  const list = rows.map((r) => ({ n: r.name, s: r.shown, l: r.level, c: r.class, r: r.rank, a: r.alt, o: r.note, m: r.main, b: r.main_by, p: r.player || "", e: r.state, g: r.earn ?? null }));
  for (let i = 0; i < list.length; i += 1000) {
    c.batch.push(c.env.DB.prepare("INSERT INTO dkp_chars (guild, name, shown, level, class, rank, alt, note, main, main_by, player, state, balance, earn) " +
      "SELECT ?1, json_extract(value, '$.n'), json_extract(value, '$.s'), json_extract(value, '$.l'), json_extract(value, '$.c'), json_extract(value, '$.r'), json_extract(value, '$.a'), " +
      "json_extract(value, '$.o'), json_extract(value, '$.m'), json_extract(value, '$.b'), json_extract(value, '$.p'), json_extract(value, '$.e'), 0, json_extract(value, '$.g') FROM json_each(?2) WHERE true " +
      "ON CONFLICT(guild, name) DO UPDATE SET shown = excluded.shown, level = excluded.level, class = excluded.class, rank = excluded.rank, alt = excluded.alt, note = excluded.note, " +
      "main = excluded.main, main_by = excluded.main_by, player = excluded.player, state = excluded.state, earn = excluded.earn").bind(c.guild.id, JSON.stringify(list.slice(i, i + 1000))));
  }
}

// ---- the roster ----------------------------------------------------------------------------------------------------------------------

function readMembers(list) {
  if (!Array.isArray(list) || !list.length) throw new Refused("The guild dump is empty.");
  if (list.length > MAX_MEMBERS) throw new Refused("The guild dump is too big.");
  const out = new Map();
  for (const m of list) {
    if (!m || !NAME.test(m.n || "")) continue;
    out.set(low(m.n), { name: low(m.n), shown: m.n, level: Number.isInteger(m.l) ? m.l : 0, class: text(m.c, 30), rank: text(m.r, 40), alt: m.a ? 1 : 0, note: text(m.o, 200), online: !!m.z });
  }

  if (!out.size) throw new Refused("The guild dump has no members.");
  return out;
}

/** What is wrong with a dump that doesn't list everyone: which box in the guild window to change. */
export function dumpProblem(dump, known, knownAlts) {
  const list = [...dump.values()];
  if (list.length > 1 && list.every((m) => m.online) && (known === 0 || list.length < known)) return "Only members who are online are listed. Turn on Show Offline in the guild window and dump again.";
  if (list.length === 100 && known !== 100) return "The list stops at 100 members. Turn on Show All Possible in the guild window and dump again.";
  if (knownAlts > 0 && !list.some((m) => m.alt)) return "No alts are listed. Turn off Hide Alts in the guild window and dump again.";
  if (known > 0 && list.length < known * 0.6) return "Many members are missing. In the guild window turn on Show Offline and Show All Possible, turn off Hide Alts, and dump again.";
  return "";
}

/** Links alts to mains: the ALT mark and a main's name anywhere in the public note. The leader's own links are left alone. */
export function linkMains(chars) {
  const all = [...chars.values()].filter((m) => m.state !== "left");
  const by = new Map(all.map((m) => [m.name, m]));
  const words = (m) => new Set((m.note.match(/[A-Za-z]+/g) || []).map(low).filter((w) => w !== m.name && by.has(w)));
  const nicks = new Map();
  for (const m of all) {
    const nick = !m.alt && /^\s*main\b\s*[-:]*\s*(.{3,})$/i.exec(m.note);
    if (nick) {
      const k = low(nick[1].trim());
      nicks.set(k, nicks.has(k) ? null : m.name);
    }
  }

  const find = (m, seen) => {
    if (!m.alt) return [m.name];
    if (m.main_by === "leader" && m.main) return [m.main];
    if (seen.has(m.name)) return [];
    seen.add(m.name);
    const named = [...words(m)].map((w) => by.get(w));
    const mains = named.filter((x) => !x.alt).map((x) => x.name);
    if (mains.length) return mains;
    const through = new Set(named.flatMap((x) => find(x, seen)));
    if (through.size) return [...through];
    const note = ` ${low(m.note).replace(/[^a-z0-9]+/g, " ")} `;
    return [...nicks].filter(([k, name]) => name && note.includes(` ${k.replace(/[^a-z0-9]+/g, " ").trim()} `)).map(([, name]) => name);
  };

  const changed = [];
  for (const m of all) {
    if (m.main_by === "leader" && (!m.main || by.has(m.main))) continue;
    const found = [...new Set(find(m, new Set()))];
    const main = m.alt && found.length === 1 && found[0] !== m.name ? found[0] : "";
    if (main !== m.main || m.main_by !== "note") {
      m.main = main;
      m.main_by = "note";
      changed.push(m);
    }
  }

  return changed;
}

function applyDump(c, dump, fromOfficer) {
  const s = c.guild.settings;
  const here = [...c.chars.values()].filter((m) => m.state !== "left");
  const problem = dumpProblem(dump, Math.max(here.length, 0), here.filter((m) => m.alt).length);
  const was = new Map(here.map((m) => [m.name, m.rank]));
  const held = new Set(was.values());
  const touched = new Map();
  let added = 0;
  for (const m of dump.values()) {
    let old = c.chars.get(m.name);
    if (!old) {
      old = { name: m.name, main: "", main_by: "", player: "", state: "here", balance: 0, rank: "" };
      c.chars.set(m.name, old);
      added++;
    }

    // A rank nobody had before may be a renamed one. Only a dump that lists everyone can tell, so until then they keep the rank they had.
    const rank = problem && old.rank && !held.has(m.rank) ? old.rank : m.rank;
    if (rank === s.leaderRank && old.rank && old.rank !== rank && m.name !== s.leader) s.keep = { ...(s.keep || {}), [m.name]: roleOf(c.guild, old) };
    if (old.shown !== m.shown || old.level !== m.level || old.class !== m.class || old.rank !== rank || old.alt !== m.alt || old.note !== m.note || old.state !== "here") {
      Object.assign(old, { shown: m.shown, level: m.level, class: m.class, rank, alt: m.alt, note: m.note, state: "here" });
      touched.set(old.name, old);
    }
  }

  let missing = 0;
  if (!problem) {
    c.guild.full = dump.size;
    for (const m of here) {
      if (dump.has(m.name) || m.test) continue;
      missing++;
      if (m.state !== "missing" && !(c.guild.test && m.player === "made-up")) touched.set(m.name, Object.assign(m, { state: "missing" }));
    }

    renamedRanks(c, dump, was, held);
    for (const m of dump.values()) if (!Object.hasOwn(s.ranks, m.rank)) s.ranks[m.rank] = "member";
  }

  for (const m of linkMains(c.chars)) touched.set(m.name, m);
  putChars(c, [...touched.values()]);
  return { members: dump.size, added, changed: touched.size, missing, problem, leader: leaderInDump(c, fromOfficer) };
}

/**
 * Ranks can be renamed in the game. When a rank is gone and its members all have the same brand-new one, it is that rank under a new name and keeps
 * its role. What isn't clear (few members, several names, names that swapped) acts as Member until the guild leader says which it is.
 */
function renamedRanks(c, dump, was, held) {
  const s = c.guild.settings;
  const role = (r) => (Object.hasOwn(s.ranks, r) ? s.ranks[r] : "member");
  const now = new Set([...dump.values()].map((m) => m.rank));
  const moves = new Map();
  for (const [name, old] of was) {
    const m = dump.get(name);
    if (!m || !old) continue;
    const to = moves.get(old) || new Map();
    to.set(m.rank, (to.get(m.rank) || 0) + 1);
    moves.set(old, to);
  }

  const asks = (s.asks || []).filter((a) => now.has(a.now));
  const ask = (old, name, count, keep) => {
    if (asks.some((a) => a.now === name)) return;
    asks.push({ old, now: name, count, role: role(old), was: keep });
    s.ranks[name] = "member";
    note(c, `Guild rank ${old} may be called ${name} now. ${name} acts as Member until the guild leader says so`);
  };

  const fresh = new Map(); // brand-new name -> the gone ranks whose members have it
  for (const [old, to] of moves) {
    const total = [...to.values()].reduce((a, b) => a + b, 0);
    for (const [name, count] of to) {
      if (name === old) continue;
      if (!held.has(name)) {
        if (!now.has(old)) fresh.set(name, [...(fresh.get(name) || []), { old, count, all: to.size === 1 }]);
      } else if (count >= CLEAR && count * 2 > total && role(name) !== "member" && role(name) !== role(old)) ask(old, name, count, role(name));
    }
  }

  const lead = c.chars.get(s.leader);
  if (fresh.has(lead.rank) && was.get(lead.name) === s.leaderRank && !now.has(s.leaderRank)) {
    note(c, `Guild rank ${s.leaderRank} is called ${lead.rank} now. Still the guild leader's rank`);
    s.leaderRank = lead.rank;
  }

  for (const [name, from] of fresh) {
    const roles = new Set(from.map((f) => role(f.old)));
    const count = from.reduce((n, f) => n + f.count, 0);
    const first = [...from].sort((a, b) => (role(a.old) === "member") - (role(b.old) === "member") || b.count - a.count)[0];
    if (roles.size === 1 && roles.has(role(name))) continue; // new ranks are members anyway
    if (roles.size === 1 && count >= CLEAR && from.every((f) => f.all)) {
      s.ranks[name] = role(first.old);
      note(c, `Guild rank ${from.map((f) => f.old).join(" and ")} is called ${name} now. Still acts as ${ROLE_NAMES[s.ranks[name]]}`);
      for (const f of from) delete s.ranks[f.old];
    } else ask(first.old, name, first.count, role(name));
  }

  if (asks.length) s.asks = asks;
  else delete s.asks;
}

/** The leader left the guild or has another rank: an officer's dump starts the change, an officer names who leads now, and another member confirms. */
function leaderInDump(c, fromOfficer) {
  const g = c.guild;
  const lead = c.chars.get(g.settings.leader);
  if (lead.state === "here" && lead.rank === g.settings.leaderRank) {
    if (g.change && !g.change.fresh && !g.change.to && fromOfficer) g.change = null;
    return "";
  }

  if (g.change) return g.change.fresh ? "" : "The guild leader change is waiting on the DKP tab.";
  if (!fromOfficer) return "The guild leader changed in this dump. Only an officer's guild dump can change the leader.";
  startChange(c);
  return "The guild leader changed in this dump. Name the new guild leader on the DKP tab; another member confirms it.";
}

function startChange(c) {
  const lead = c.chars.get(c.guild.settings.leader);
  const left = lead.state !== "here";
  c.guild.change = { n: 1, from: lead.name, left, to: "", by: "", who: c.as.shown, yes: [], no: [] };
  note(c, `Guild dump shows a leader change: ${lead.shown} ${left ? "isn't in the guild any more" : `is ${lead.rank || "without a rank"} now`}`);
}

/** Why this player can't confirm, or the character they confirm as: someone else than the leader, on the roster with a main of their own. */
function confirmer(c) {
  const change = c.guild.change;
  const lead = c.chars.get(change.fresh ? c.guild.settings.leader : change.to);
  if (!lead) return { no: "An officer has to name the new guild leader first." };
  const side = lead.main || lead.name;
  if (lead.player === c.mine.player || (change.by && change.by === c.mine.player)) return { no: change.fresh ? "Another member has to confirm you." : "Another member has to confirm this." };
  const good = [...c.chars.values()].filter((m) => own(c, m) && m.state === "here").filter((m) => (m.main || m.name) !== side && (!m.alt || m.main));
  return good.length ? { as: good.includes(c.as) ? c.as : good.find((m) => !m.alt) || good[0] } : { no: "Only a member whose main is in the guild can confirm." };
}

/** Counts a player's answer, and does what enough members confirmed. */
function confirm(c, as, ok, player) {
  const change = c.guild.change;
  const to = c.chars.get(change.to);
  if (to && (!to.player || to.state !== "here")) throw new Refused(`${to.shown} isn't in the guild's DKP any more.`);
  for (const k of ["yes", "no"]) change[k] = change[k].filter((v) => v.p !== player);
  change[ok ? "yes" : "no"].push({ p: player, n: as });
  const lead = c.chars.get(change.fresh ? c.guild.settings.leader : change.to);
  const what = change.fresh ? "the guild's leaders" : `${lead.shown} as the guild leader`;
  note(c, ok ? `Confirmed ${what}` : `Said ${change.fresh ? "the guild's leaders aren't right" : `${lead.shown} isn't the guild leader`}`, { by: as });
  if (change.yes.length < CONFIRMS) return;
  if (change.fresh) note(c, "The guild's leaders are confirmed: ticks and bidding can start", { by: "" });
  else {
    c.guild.settings.leader = lead.name;
    c.guild.settings.leaderRank = lead.rank;
    delete c.guild.settings.keep;
    if (lead.name !== change.from) c.guild.code = newCode();
    note(c, `${lead.shown} is the guild leader now`, { by: "" });
  }

  c.guild.change = null;
  act(c);
}

const nextDue = (c, at) => (c.guild.due && c.guild.due > now() ? Math.min(c.guild.due, at) : at);

/** Does what was waiting for its day to pass: a returning leader one officer approved. */
async function settle(c) {
  const g = c.guild;
  if (!g.due || g.due > now()) return;
  g.due = 0;
  const waiting = (await c.env.DB.prepare("SELECT * FROM dkp_joins WHERE guild = ? AND status = 'waiting' AND approved <> ''").bind(g.id).all()).results;
  for (const j of waiting) {
    const at = JSON.parse(j.approved).at;
    if (at <= now()) await letIn(c, j);
    else g.due = g.due ? Math.min(g.due, at) : at;
  }

  await save(c);
  act(c);
}

/**
 * Lets a PC in: a new player, another PC of one who is in already, or more characters for one. apart: it is another player's, so the characters it
 * named move from the player who had them, with the bids made for them.
 */
async function letIn(c, j, apart = false) {
  const db = c.env.DB;
  const asked = JSON.parse(j.names).filter((n) => c.chars.has(n));
  const pcs = j.pc || apart ? (await db.prepare("SELECT * FROM dkp_joins WHERE guild = ? AND status = 'active' AND key <> ''").bind(c.guild.id).all()).results : [];
  const pc = j.pc ? pcs.find((p) => p.id === j.pc) : null;
  const names = pc ? [...new Set([...pcNames(pc), ...asked])].filter((n) => c.chars.has(n)) : asked;
  if (apart && !canPart(c, j, pcs)) throw new Refused("These characters can't go to another player.");
  const owner = apart ? newId() : j.player || asked.map((n) => c.chars.get(n).player).find((p) => p) || j.id;
  const rows = (apart ? names : asked).map((n) => c.chars.get(n)).filter((m) => apart || !m.player);
  if (apart) {
    const before = [...new Set(rows.map((m) => m.player).filter((p) => p))];
    for (const p of pcs) {
      if (p === pc || !before.includes(p.player)) continue;
      const left = pcNames(p).filter((n) => !names.includes(n));
      if (left.length !== pcNames(p).length) c.batch.push(db.prepare("UPDATE dkp_joins SET names = ? WHERE guild = ? AND id = ?").bind(JSON.stringify(left), c.guild.id, p.id));
      if (p.id === c.mine.id) Object.assign(c.mine, { names: JSON.stringify(left), set: null });
    }

    c.batch.push(db.prepare("UPDATE OR IGNORE dkp_bids SET player = ?1 WHERE guild = ?2 AND player IN (SELECT value FROM json_each(?3)) AND name IN (SELECT value FROM json_each(?4))").bind(owner, c.guild.id, JSON.stringify(before), JSON.stringify(names)));
  }

  for (const m of rows) m.player = owner;
  putChars(c, rows);
  if (pc) c.batch.push(db.prepare("UPDATE dkp_joins SET names = ?, player = ? WHERE guild = ? AND id = ?").bind(JSON.stringify(names), owner, c.guild.id, pc.id));
  if (pc && pc.id === c.mine.id) Object.assign(c.mine, { names: JSON.stringify(names), player: owner, set: null });
  if (j.key) c.batch.push(c.env.DB.prepare("UPDATE dkp_joins SET status = 'active', player = ?, approved = '' WHERE guild = ? AND id = ?").bind(owner, c.guild.id, j.id));
  else c.batch.push(c.env.DB.prepare("DELETE FROM dkp_joins WHERE guild = ? AND id = ?").bind(c.guild.id, j.id));
  if (c.mine.id === j.id) Object.assign(c.mine, { status: "active", player: owner });
  note(c, `${asked.map((n) => c.chars.get(n).shown).join(", ") || "A player"} let in${apart ? " as another player" : ""}`);
}

// ---- joining -------------------------------------------------------------------------------------------------------------------------

const nameList = (list, max = 100) => (Array.isArray(list) ? [...new Set(list.filter((n) => NAME.test(n || "")).map(low))].slice(0, max) : []);

function readValues(list) {
  if (!Array.isArray(list) || list.length > 60) throw new Refused("Bad tick values.");
  const out = list.map((v) => ({
    x: number(v && v.x, 0, 200, "The expansion"),
    f: Math.floor(number(v.f, 0, 1e11, "The start date")),
    d: v.d === null || v.d === undefined ? null : number(v.d, 0, 100000, "The DKP per tick"),
    m: v.m === null || v.m === undefined ? null : number(v.m, 0, 100000, "The minimum bid"),
  }));
  return out.sort((a, b) => a.f - b.f || a.x - b.x);
}

/** What a tick at this time is worth: the newest expansion by then that has a value. */
export function tickValue(values, t) {
  let worth = 0;
  for (const v of values) if (v.f <= t && v.d !== null) worth = v.d;
  return worth;
}

async function create(env, keyHash, body) {
  const server = low(body.server);
  const name = text(body.name, 60);
  if (!SERVER.test(server) || !name) throw new Refused("Bad guild or server.");
  const dump = readMembers(body.members);
  const as = dump.get(low(body.as));
  if (!as) throw new Refused("Your character isn't in the guild dump.");
  const today = await env.DB.prepare("SELECT COUNT(*) AS n FROM dkp_guilds WHERE created > ?").bind(now() - DAY).first();
  if (today.n >= MAX_GUILDS_PER_DAY) throw new Refused("Too many new guilds today. Try again tomorrow.", 429);

  const ranks = {};
  for (const r of new Set([...dump.values()].map((m) => m.rank))) ranks[r] = body.ranks && Object.hasOwn(body.ranks, r) && ROLES.slice(1).includes(body.ranks[r]) ? body.ranks[r] : "member";
  const player = newId();
  const guild = { id: newId(), code: newCode(), name, server, test: body.test ? 1 : 0, rev: 0, full: 0, due: 0, change: body.test ? null : { fresh: true, n: 1, yes: [], no: [] },
    settings: { share: true, interval: 60, values: readValues(body.values || []), ranks, leader: as.name, leaderRank: as.rank } };
  const problem = dumpProblem(dump, 0, 0);
  const mine = new Set([low(body.as), ...nameList(body.names)]);
  const c = { env, guild, chars: new Map(), batch: [], mine: { id: player, player, status: "active", names: JSON.stringify([...mine]) }, as: null };
  for (const m of dump.values()) c.chars.set(m.name, { ...m, main: "", main_by: "", player: mine.has(m.name) ? player : "", state: "here", balance: 0 });
  c.as = c.chars.get(low(body.as));
  if (!problem) guild.full = dump.size;
  c.batch.push(
    env.DB.prepare("INSERT INTO dkp_guilds (id, code, name, server, test, settings, leader_change, full, due, rev, created) VALUES (?, ?, ?, ?, ?, '{}', '', 0, 0, 0, ?)").bind(guild.id, guild.code, name, server, guild.test, now()),
    env.DB.prepare("INSERT INTO dkp_joins (guild, id, key, player, names, status, asked, approved) VALUES (?, ?, ?, ?, ?, 'active', ?, '')").bind(guild.id, player, keyHash, player, JSON.stringify([...mine]), now()));
  linkMains(c.chars);
  if (guild.test) madeUp(c);
  putChars(c, [...c.chars.values()]);
  note(c, guild.test ? "Test guild created. A made-up member confirmed its leaders" : "Guild created. Another member has to confirm its leaders");
  await save(c);
  return { id: guild.id, problem };
}

/** A test guild's made-up raiders, and one who waits for approval. */
function madeUp(c) {
  const names = ["Aldren", "Brimwick", "Corvessa", "Dunmarrow", "Elsbetha", "Fennimor", "Garrowin", "Hestra", "Ilvanor", "Jorrick", "Kestrelle", "Lorvane"].map((n) => `Test${low(n)}`);
  const classes = ["Warrior", "Cleric", "Wizard", "Rogue", "Shaman", "Bard"];
  names.forEach((n, i) => {
    const main = i >= 10 ? low(names[i - 10]) : "";
    if (!c.chars.has(low(n))) c.chars.set(low(n), { name: low(n), shown: n, level: 60, class: classes[i % 6], rank: "Test Raider", alt: main ? 1 : 0, note: main ? `Alt - ${names[i - 10]}` : "", main, main_by: "note", player: i === 9 ? "" : "made-up", state: "here", balance: 0 });
  });
  c.guild.settings.ranks["Test Raider"] = "member";
  c.batch.push(c.env.DB.prepare("INSERT INTO dkp_joins (guild, id, key, player, names, status, asked, approved) VALUES (?, ?, ?, '', ?, 'waiting', ?, '')")
    .bind(c.guild.id, newId(), newId(), JSON.stringify([low(names[9])]), now()));
}

async function join(env, keyHash, body) {
  const code = String(body.code || "").toUpperCase().replace(/[^A-Z0-9]/g, "");
  const g = code.length === 8 ? await env.DB.prepare("SELECT id, name, server, test FROM dkp_guilds WHERE code = ?").bind(code).first() : null;
  if (!g) throw new Refused("No guild has that invite code.", 404);
  const names = nameList(body.names);
  const roster = names.length ? (await env.DB.prepare("SELECT name FROM dkp_chars WHERE guild = ? AND state <> 'left' AND name IN (SELECT value FROM json_each(?))").bind(g.id, JSON.stringify(names)).all()).results.map((r) => r.name) : [];
  if (body.look) return { id: g.id, name: g.name, server: g.server, test: !!g.test, names: roster };
  if (!roster.length) throw new Refused("None of your characters are on the guild's roster. Ask an officer to make a new guild dump.");
  const [mine, count] = await Promise.all([
    env.DB.prepare("SELECT * FROM dkp_joins WHERE guild = ? AND key = ?").bind(g.id, keyHash).first(),
    env.DB.prepare("SELECT COUNT(*) AS n FROM dkp_joins WHERE guild = ? AND status = 'waiting'").bind(g.id).first(),
  ]);
  if (mine && mine.status === "active") return { id: g.id, status: "active" };
  if (count.n >= MAX_WAITING) throw new Refused("Too many players are waiting for approval in this guild.", 429);
  const full = await env.DB.prepare("SELECT * FROM dkp_guilds WHERE id = ?").bind(g.id).first();
  const c = { env, guild: { ...full, settings: JSON.parse(full.settings), change: full.leader_change ? JSON.parse(full.leader_change) : null }, batch: [] };
  c.batch.push(mine
    ? env.DB.prepare("UPDATE dkp_joins SET names = ?, status = 'waiting', asked = ?, approved = '' WHERE guild = ? AND id = ?").bind(JSON.stringify(roster), now(), g.id, mine.id)
    : env.DB.prepare("INSERT INTO dkp_joins (guild, id, key, player, names, status, asked, approved) VALUES (?, ?, ?, '', ?, 'waiting', ?, '')").bind(g.id, newId(), keyHash, JSON.stringify(roster), now()));
  await save(c);
  return { id: g.id, status: "waiting" };
}

// ---- what a member sees --------------------------------------------------------------------------------------------------------------

async function state(env, id, keyHash, request, have) {
  const { guild, mine } = await member(env, id, keyHash);
  const due = guild.due && guild.due <= now();
  const head = { id, name: guild.name, server: guild.server, test: !!guild.test, rev: guild.rev };
  if (mine.status !== "active" && !due) return { ...head, status: mine.status };
  if (have && have === guild.rev && !due) return { ...head, status: "active", same: true };
  const c = await fill(env, guild, mine, request);
  await settle(c);
  if (c.mine.status !== "active") return { ...head, rev: guild.rev, status: c.mine.status };

  const t = now();
  const [ticks, items, waiting] = (await env.DB.batch([
    env.DB.prepare("SELECT id, t, dkp, by, names, undone, idle FROM dkp_ticks WHERE guild = ? AND t > ? ORDER BY t DESC").bind(id, t - 90 * DAY),
    env.DB.prepare("SELECT id, t, name, change, item, by, undone FROM dkp_entries WHERE guild = ? AND kind = 'item' ORDER BY t DESC, id DESC LIMIT 1000").bind(id),
    env.DB.prepare("SELECT id, player, names, asked, approved, pc FROM dkp_joins WHERE guild = ? AND status = 'waiting' ORDER BY asked").bind(id),
  ])).map((r) => r.results);

  const pcs = leads(c) && waiting.length ? (await env.DB.prepare("SELECT id, player, names FROM dkp_joins WHERE guild = ? AND status = 'active' AND key <> ''").bind(id).all()).results : [];
  const counted = ticks.filter((x) => !x.undone);
  const month = counted.filter((x) => x.t > t - 30 * DAY).length;
  const at = attended(c, counted, t);

  const sums = new Map();
  for (const m of c.chars.values()) sums.set(m.main || m.name, money((sums.get(m.main || m.name) || 0) + m.balance));
  const percent = (n, of) => (of ? Math.round((1000 * n) / of) / 10 : null);
  const members = [...c.chars.values()].map((m) => {
    const main = m.main || m.name;
    const a = at.get(main) || [0, 0];
    return { n: m.shown, l: m.level, c: m.class, r: m.rank, a: !!m.alt, o: m.note, m: m.main ? (c.chars.get(m.main) || { shown: "" }).shown : "", b: m.main_by === "leader", d: guild.settings.share ? sums.get(main) : m.balance,
      x: percent(a[0], month), y: percent(a[1], counted.length), j: !!m.player, g: earns(m), e: m.state, me: own(c, m), role: roleOf(guild, m) };
  });
  const officer = leads(c) || [...c.chars.values()].some((m) => own(c, m) && roleOf(guild, m) === "officer");
  const shown = (n) => (c.chars.get(n) || { shown: n }).shown;
  return {
    ...head, rev: guild.rev, status: "active", full: guild.full,
    settings: guild.settings, members,
    ticks: ticks.map((x, i) => {
      const names = JSON.parse(x.names);
      return { i: x.id, t: x.t, d: x.dkp, by: x.by, c: names.length, n: i < 40 ? names.map(shown) : [], z: i < 40 ? JSON.parse(x.idle).map(shown) : [], u: !!x.undone };
    }),
    items: items.map((x) => ({ i: x.id, t: x.t, n: shown(x.name), d: -x.change, item: x.item, by: x.by, u: !!x.undone })),
    change: guild.change ? changeFor(c) : null,
    code: leads(c) ? guild.code : "",
    asked: waiting.filter((w) => w.pc === mine.id).flatMap((w) => JSON.parse(w.names)).map(shown),
    waiting: officer ? waiting.map((w) => ({ i: w.id, n: JSON.parse(w.names).map(shown), t: w.asked, more: !!w.player, at: w.approved ? JSON.parse(w.approved).at : 0,
      pc: JSON.parse(w.names).some((n) => c.chars.get(n)?.player), lead: JSON.parse(w.names).some((n) => returns(c, n)),
      has: JSON.parse(w.names).filter((n) => c.chars.get(n)?.player).map(shown), apart: leads(c) && canPart(c, w, pcs) })) : [],
  };
}

const leads = (c) => [...c.chars.values()].some((m) => own(c, m) && roleOf(c.guild, m) === "leader");

/** Whether the leader can say that a PC asking to join (or for more characters) belongs to another player than the one it shares characters with. */
function canPart(c, j, pcs) {
  const pc = j.pc ? pcs.find((p) => p.id === j.pc) : j;
  if (!pc || (j.player && !j.pc)) return false;
  const names = [...pcNames(pc), ...pcNames(j)];
  if (names.includes(c.guild.settings.leader)) return false;
  return j.pc ? pcs.some((p) => p.player === pc.player && p.id !== pc.id) : names.some((n) => c.chars.get(n)?.player);
}

/** What members have to confirm, as one of them sees it. */
function changeFor(c) {
  const { fresh, n, from, left, to, who, yes, no } = c.guild.change;
  const shown = (x) => (c.chars.get(x) || { shown: "" }).shown;
  const mine = (v) => v.p === c.mine.player;
  return { new: !!fresh, n, from: shown(from), left: !!left, to: shown(fresh ? c.guild.settings.leader : to), who: who || "", no: no.map((v) => v.n),
    can: !!confirmer(c).as, said: yes.some(mine) ? "yes" : no.some(mine) ? "no" : "" };
}

/** A guild leader on another PC, or who may be named as the new one: officers can let them in. */
const returns = (c, name) => name === c.guild.settings.leader || (!!c.guild.change && !c.guild.change.fresh && c.chars.get(name)?.rank === c.guild.settings.leaderRank);

/** How many of these ticks (of the last 90 days) each main was there for: in the last 30 days, and in all of them. */
function attended(c, counted, t) {
  const at = new Map();
  for (const x of counted) {
    const mains = new Set(JSON.parse(x.names).map((n) => c.chars.get(n)).filter(Boolean).map((m) => m.main || m.name));
    for (const m of mains) {
      const a = at.get(m) || [0, 0];
      if (x.t > t - 30 * DAY) a[0]++;
      a[1]++;
      at.set(m, a);
    }
  }

  return at;
}

async function history(env, id, keyHash, request, name) {
  const c = await load(env, id, keyHash, request);
  if (c.mine.status !== "active") throw new Refused("Your guild leader hasn't approved you yet.", 403);
  const char = c.chars.get(low(name));
  if (!char) throw new Refused("No such member.", 404);
  const names = (c.guild.settings.share ? groupOf(c, char) : [char]).map((m) => m.name);
  const rows = (await env.DB.prepare("SELECT id, t, name, change, reason, by, kind, item, undone FROM dkp_entries WHERE guild = ? AND name IN (SELECT value FROM json_each(?)) ORDER BY id DESC LIMIT 500")
    .bind(id, JSON.stringify(names)).all()).results;
  return { name: char.shown, rows: rows.map((r) => ({ i: r.id, t: r.t, n: c.chars.get(r.name).shown, d: r.change, r: r.reason, by: r.by, k: r.kind, item: r.item, u: !!r.undone })) };
}

const CHANGES_PAGE = 2000;

/** Every DKP change, character by character, for the export. */
async function changes(env, id, keyHash, request, name, after) {
  const c = await load(env, id, keyHash, request);
  if (c.mine.status !== "active") throw new Refused("Your guild leader hasn't approved you yet.", 403);
  const rows = (await env.DB.prepare("SELECT id, t, name, change, reason, by, kind, item, undone FROM dkp_entries WHERE guild = ? AND (name, id) > (?, ?) AND name <> '' ORDER BY name, id LIMIT ?")
    .bind(id, low(name), after, CHANGES_PAGE + 1).all()).results;
  return { more: rows.length > CHANGES_PAGE, rows: rows.slice(0, CHANGES_PAGE).map((r) => ({ i: r.id, t: r.t, n: (c.chars.get(r.name) || { shown: r.name }).shown, d: r.change, r: r.reason, by: r.by, k: r.kind, item: r.kind === "item" ? r.item : "", u: !!r.undone })) };
}

const LOG_PAGE = 200;

/** The guild's whole history, the same for every member. A tick is one line with everyone who was in it. */
async function log(env, id, keyHash, request, before) {
  const c = await load(env, id, keyHash, request);
  if (c.mine.status !== "active") throw new Refused("Your guild leader hasn't approved you yet.", 403);
  const rows = (await env.DB.prepare("SELECT e.id, e.t, e.name, e.change, e.reason, e.by, e.kind, e.item, e.undone, k.t AS at, k.names, k.idle FROM dkp_entries e LEFT JOIN dkp_ticks k ON e.tick > 0 AND k.guild = e.guild AND k.id = e.tick " +
    "WHERE e.guild = ? AND e.id < ? AND (e.tick = 0 OR e.name = '') ORDER BY e.id DESC LIMIT ?").bind(id, before > 0 ? before : Number.MAX_SAFE_INTEGER, LOG_PAGE + 1).all()).results;
  const shown = (n) => (c.chars.get(n) || { shown: n }).shown;
  return { more: rows.length > LOG_PAGE, rows: rows.slice(0, LOG_PAGE).map((r) => ({ i: r.id, t: r.t, n: r.name ? shown(r.name) : "", d: r.change, r: r.reason, by: r.by, k: r.kind, at: r.at || 0, w: r.kind === "bids" ? JSON.parse(r.item) : r.names ? JSON.parse(r.names).map(shown) : [], z: r.idle ? JSON.parse(r.idle).map(shown) : [], u: !!r.undone })) };
}

// ---- bidding -------------------------------------------------------------------------------------------------------------------------

/** What a sole bidder pays and the least anyone can bid: the newest expansion's by then that has one, else 1. */
export function minimumBid(values, t) {
  let least = 1;
  for (const v of values) if (v.f <= t && v.m !== null && v.m !== undefined) least = v.m;
  return least;
}

/**
 * Who wins and for how much. Bids above what the bidder has now don't count. Equal bids: who came to more ticks in 30 days, then in 90, then
 * the roll each bid got when it was made. Everyone pays one more than the best bid that lost, never more than their own; without one, the minimum.
 */
export function decide(c, auction, bids, at) {
  const rate = (b, i) => (at.get(c.chars.get(b.name).main || b.name) || [0, 0])[i];
  const seen = new Set();
  const good = bids.filter((b) => {
    const char = c.chars.get(b.name);
    return !b.gone && char && char.state !== "left" && char.player && b.dkp <= dkpOf(c, char);
  }).sort((a, b) => b.dkp - a.dkp || rate(b, 0) - rate(a, 0) || rate(b, 1) - rate(a, 1) || b.roll - a.roll).filter((b) => {
    const who = account(c, c.chars.get(b.name)).name;
    return !seen.has(who) && seen.add(who);
  });
  const lost = good[auction.copies];
  return good.slice(0, auction.copies).map((b) => ({ name: b.name, bid: b.dkp, dkp: lost ? money(Math.max(auction.least, Math.min(b.dkp, lost.dkp + 1))) : auction.least }));
}

async function ticksFor(c, t) {
  const rows = (await c.env.DB.prepare("SELECT t, names FROM dkp_ticks WHERE guild = ? AND t > ? AND undone = 0").bind(c.guild.id, t - 90 * DAY).all()).results;
  return attended(c, rows, t);
}

/** The items up for bids, those waiting to be awarded, and those of the last 12 hours. */
async function bidding(c) {
  const t = now();
  const id = c.guild.id;
  const [auctions, bids] = (await c.env.DB.batch([
    c.env.DB.prepare("SELECT * FROM dkp_auctions WHERE guild = ? AND state <> 'ready' AND (state = 'open' OR ends > ?) ORDER BY id").bind(id, t - DAY / 2),
    c.env.DB.prepare("SELECT b.* FROM dkp_bids b JOIN dkp_auctions a ON a.guild = b.guild AND a.id = b.auction WHERE b.guild = ? AND (a.state = 'open' OR (b.gone <> '' AND a.ends > ?))").bind(id, t - DAY / 2),
  ])).map((r) => r.results);
  const raid = RAID.includes(c.role);
  const over = (a) => a.state === "open" && a.ends <= t;
  const at = raid && auctions.some(over) ? await ticksFor(c, t) : new Map();
  const shown = (n) => (c.chars.get(n) || { shown: n }).shown;
  return {
    now: t, secs: c.guild.settings.bid || BID_TIME, least: minimumBid(c.guild.settings.values, t),
    dkp: Object.fromEntries([...c.chars.values()].filter((m) => own(c, m)).map((m) => [m.shown, dkpOf(c, m)])),
    items: auctions.map((a) => {
      const all = bids.filter((b) => b.auction === a.id);
      const mine = all.find((b) => b.player === c.mine.player && (a.state === "open" || b.gone));
      const won = a.state === "done" ? JSON.parse(a.won) : raid && over(a) ? decide(c, a, all, at) : [];
      return { i: a.id, n: a.item, c: a.copies, e: a.ends, m: a.least, by: a.by, s: a.state, b: raid ? all.filter((b) => !b.gone).length : 0,
        mine: mine ? { n: shown(mine.name), d: mine.dkp, low: mine.dkp > dkpOf(c, c.chars.get(mine.name) || { balance: 0, name: mine.name }), gone: mine.gone } : null, w: won.map((w) => ({ n: shown(w.name), d: w.dkp })) };
    }),
  };
}

async function auctionOf(c, body, over) {
  const a = await c.env.DB.prepare("SELECT * FROM dkp_auctions WHERE guild = ? AND id = ?").bind(c.guild.id, Number(body.id) || 0).first();
  if (!a || a.state !== "open") throw new Refused("That item isn't up for bids any more.", 404);
  if (over && a.ends > now()) throw new Refused("The time isn't up yet.");
  if (over === false && a.ends <= now()) throw new Refused("The time is up already.");
  return a;
}

const bidsOn = async (c, a) => (await c.env.DB.prepare("SELECT * FROM dkp_bids WHERE guild = ? AND auction = ?").bind(c.guild.id, a.id).all()).results;
const mark = (c, a, state, won = []) => c.batch.push(c.env.DB.prepare("UPDATE dkp_auctions SET state = ?, won = ?, ends = MIN(ends, ?) WHERE guild = ? AND id = ?").bind(state, JSON.stringify(won), now(), c.guild.id, a.id));

/** In a test guild some of the made-up raiders bid too. */
async function pretendBids(c, auctions) {
  const some = [...c.chars.values()].filter((m) => m.player === "made-up" && m.state === "here");
  for (const a of auctions) {
    for (const m of some.filter((x) => dkpOf(c, x) >= a.least).sort(() => Math.random() - 0.5).slice(0, 4)) {
      c.batch.push(c.env.DB.prepare("INSERT OR REPLACE INTO dkp_bids (guild, auction, player, name, dkp, roll, t) VALUES (?, ?, ?, ?, ?, ?, ?)")
        .bind(c.guild.id, a.id, `made-up ${m.name}`, m.name, Math.floor(a.least + Math.random() * (dkpOf(c, m) - a.least)), rollOne(), now()));
    }
  }

  if (c.batch.length) await c.env.DB.batch(c.batch);
  c.batch = [];
}

const rollOne = () => 1 + (crypto.getRandomValues(new Uint32Array(1))[0] % 1000000);

// ---- what members can do -------------------------------------------------------------------------------------------------------------

const LEADER = ["leader"];
const OFFICER = ["leader", "officer"];
const RAID = ["leader", "officer", "raid"];

const ROLE_NAMES = { officer: "Officer", raid: "Raid Leader", member: "Member" };
const UNCONFIRMED = new Set(["tick", "item", "list", "open", "bid"]); // not before someone confirmed who leads the guild

const ACTIONS = {
  // A raid leader checked the linked items: they wait for their code to be said in raid chat.
  list: [RAID, async (c, body) => {
    const items = (Array.isArray(body.items) ? body.items : []).map((i) => ({ n: text(i && i.n, 100), c: Math.floor(number(i.c, 1, 20, "The copies")), s: Math.floor(number(i.s, 30, DAY, "The bid time in seconds")) })).filter((i) => i.n);
    if (!items.length || items.length > 60) throw new Refused("List between 1 and 60 items.");
    const t = now();
    const code = random(5, CODE_LETTERS);
    const least = minimumBid(c.guild.settings.values, t);
    const db = c.env.DB;
    await db.batch([
      db.prepare("DELETE FROM dkp_bids WHERE guild = ? AND t < ?").bind(c.guild.id, t - 14 * DAY),
      db.prepare("DELETE FROM dkp_auctions WHERE guild = ?1 AND ((state = 'ready' AND (by = ?2 OR made < ?3)) OR (state <> 'ready' AND ends < ?4))").bind(c.guild.id, c.as.shown, t - CODE_WAITS, t - 14 * DAY),
      db.prepare("INSERT INTO dkp_auctions (guild, id, code, item, copies, secs, least, by, made, ends, state, won) " +
        "SELECT ?1, (SELECT COALESCE(MAX(id), 0) FROM dkp_auctions WHERE guild = ?1) + key + ?7, ?2, json_extract(value, '$.n'), json_extract(value, '$.c'), json_extract(value, '$.s'), ?3, ?4, ?5, 0, 'ready', '' FROM json_each(?6)")
        .bind(c.guild.id, code, least, c.as.shown, t, JSON.stringify(items), 1),
    ]);
    return { ok: true, code };
  }],

  // The code was said in raid chat: the first app that heard it starts the time, and everyone gets the items.
  open: [null, async (c, body) => {
    const t = now();
    const code = text(body.code, 10).toUpperCase();
    const db = c.env.DB;
    const started = (await db.prepare("UPDATE dkp_auctions SET state = 'open', ends = ?1 + secs WHERE guild = ?2 AND code = ?3 AND state = 'ready' AND made > ?4 RETURNING id, least").bind(t, c.guild.id, code, t - CODE_WAITS).all()).results;
    if (!started.length && !(await db.prepare("SELECT 1 FROM dkp_auctions WHERE guild = ? AND code = ? AND state <> 'ready' LIMIT 1").bind(c.guild.id, code).first())) throw new Refused("No items are waiting for that code.", 404);
    if (started.length && c.guild.test) await pretendBids(c, started);
    return bidding(c);
  }],

  bid: [null, async (c, body) => {
    const char = c.chars.get(low(body.name));
    if (!char || !own(c, char) || char.state === "left") throw new Refused("Pick one of your own characters in the guild.");
    const a = await auctionOf(c, body, false);
    const dkp = number(body.dkp, 0, 1e6, "The bid");
    const db = c.env.DB;
    if (dkp === 0 && body.none) {
      await db.prepare("DELETE FROM dkp_bids WHERE guild = ? AND auction = ? AND player = ?").bind(c.guild.id, a.id, c.mine.player).run();
      return bidding(c);
    }

    if (dkp < a.least) throw new Refused(`The minimum bid is ${a.least} DKP.`);
    if (dkp > dkpOf(c, char)) throw new Refused(`${char.shown} has only ${dkpOf(c, char)} DKP.`);
    const done = await db.prepare("INSERT INTO dkp_bids (guild, auction, player, name, dkp, roll, t) SELECT ?1, ?2, ?3, ?4, ?5, ?6, ?7 WHERE EXISTS (SELECT 1 FROM dkp_auctions WHERE guild = ?1 AND id = ?2 AND state = 'open' AND ends > ?7) " +
      "ON CONFLICT(guild, auction, player) DO UPDATE SET name = excluded.name, dkp = excluded.dkp, t = excluded.t").bind(c.guild.id, a.id, c.mine.player, char.name, dkp, rollOne(), now()).run();
    if (!done.meta.changes) throw new Refused("The time is up already.");
    return bidding(c);
  }],

  // Only while the time runs: once it is up the raid leader sees who won, and can't reopen it.
  addtime: [RAID, async (c, body) => {
    const a = await auctionOf(c, body, false);
    await c.env.DB.prepare("UPDATE dkp_auctions SET ends = ends + ? WHERE guild = ? AND id = ? AND state = 'open' AND ends > ?").bind(Math.floor(number(body.s, 30, DAY, "The time")), c.guild.id, a.id, now()).run();
    return bidding(c);
  }],

  closebids: [RAID, async (c, body) => {
    const a = await auctionOf(c, body, false);
    c.batch.push(c.env.DB.prepare("UPDATE dkp_auctions SET ends = ? WHERE guild = ? AND id = ?").bind(now(), c.guild.id, a.id));
    note(c, `Bidding for ${a.item} closed early`);
    await save(c);
    return bidding(c);
  }],

  cancelbids: [RAID, async (c, body) => {
    const a = await auctionOf(c, body);
    const bids = await bidsOn(c, a);
    mark(c, a, "cancelled");
    note(c, `Bidding for ${a.item} cancelled${a.ends <= now() ? " after the time was up" : ""} (${bids.length} ${bids.length === 1 ? "bid" : "bids"})`);
    await save(c);
    return bidding(c);
  }],

  // The time is up and the winner has the item already, say: the next bidder gets it, as if this bid was never made. The history tells everyone.
  dropbid: [OFFICER, async (c, body) => {
    const a = await auctionOf(c, body, true);
    const bids = await bidsOn(c, a);
    const name = low(body.name);
    if (!decide(c, a, bids, await ticksFor(c, now())).some((w) => w.name === name)) throw new Refused("That bid isn't winning any more. Check the item again.", 409);
    const bid = bids.find((b) => b.name === name && !b.gone);
    c.batch.push(c.env.DB.prepare("UPDATE dkp_bids SET gone = ? WHERE guild = ? AND auction = ? AND player = ?").bind(c.as.shown, c.guild.id, a.id, bid.player));
    note(c, `Deleted ${c.chars.get(name).shown}'s bid of ${bid.dkp} on ${a.item}`);
    await save(c);
    return bidding(c);
  }],

  award: [RAID, async (c, body) => {
    const a = await auctionOf(c, body, true);
    const bids = await bidsOn(c, a);
    const won = decide(c, a, bids, await ticksFor(c, now()));
    const saw = nameList(body.w);
    if (won.length !== saw.length || won.some((w) => !saw.includes(w.name))) throw new Refused("The winner changed because someone's DKP changed. Check it and award again.", 409);
    const win = new Map(won.map((w) => [w.name, w]));
    const lines = bids.sort((x, y) => y.dkp - x.dkp || y.roll - x.roll).map((b) => {
      const char = c.chars.get(b.name);
      return `${char ? char.shown : b.name} ${b.dkp}${b.gone ? ` (deleted by ${b.gone})` : win.has(b.name) ? ` (won for ${win.get(b.name).dkp})` : char && b.dkp > dkpOf(c, char) ? " (not counted: more than their DKP)" : ""}`;
    });
    if (won.length) addEntries(c, won.map((w) => [w.name, -w.dkp]), { reason: `Won ${a.item}`, kind: "item", item: a.item });
    c.batch.push(c.env.DB.prepare("INSERT INTO dkp_entries (guild, t, name, change, reason, by, kind, item, tick) VALUES (?, ?, '', 0, ?, ?, 'bids', ?, 0)").bind(c.guild.id, now(), a.item, c.as.shown, JSON.stringify(lines)));
    mark(c, a, "done", won);
    await save(c);
    for (const w of won) c.chars.get(w.name).balance = money(c.chars.get(w.name).balance - w.dkp);
    return bidding(c);
  }],

  tick: [OFFICER, async (c, body) => {
    const t = Math.floor(number(body.t, 0, 1e11, "The time"));
    if (t > now() + 600 || t < now() - 14 * DAY) throw new Refused("That raid dump is too old.");
    const names = nameList(body.names, 500);
    const close = await c.env.DB.prepare("SELECT t, undone FROM dkp_ticks WHERE guild = ? AND t BETWEEN ? AND ? AND undone = 0 LIMIT 1").bind(c.guild.id, t - SAME_DUMP, t + SAME_DUMP).first();
    if (close) throw new Refused("This tick was already awarded.", 409);
    if (!body.sure && c.guild.settings.interval > 0) {
      const half = c.guild.settings.interval * 30;
      const near = await c.env.DB.prepare("SELECT t FROM dkp_ticks WHERE guild = ? AND t BETWEEN ? AND ? AND undone = 0 LIMIT 1").bind(c.guild.id, t - half, t + half).first();
      if (near) return { soon: near.t };
    }

    const here = names.map((n) => c.chars.get(n)).filter((m) => m && m.state !== "left");
    if (c.guild.test) for (const m of c.chars.values()) if (m.player === "made-up" && !here.includes(m) && crypto.getRandomValues(new Uint8Array(1))[0] < 200) here.push(m);
    if (!here.length) throw new Refused("Nobody in that raid dump is in the guild.");
    const worth = tickValue(c.guild.settings.values, t);
    // Shared DKP: a player earns a tick once. It is the main's when the main was there, so turning sharing off later knows whose it is.
    const paid = new Map();
    for (const m of here.filter(earns)) {
      const who = account(c, m).name;
      if (!paid.has(who) || m.name === who) paid.set(who, m.name);
    }

    if (!paid.size) throw new Refused("Nobody in that raid dump earns DKP. The guild leader sets who does on the Members tab.");
    const idle = here.filter((m) => !earns(m)).map((m) => m.name);
    const id = c.guild.rev + 1;
    c.batch.push(c.env.DB.prepare("INSERT INTO dkp_ticks (guild, id, t, dkp, by, names, undone, idle) VALUES (?, ?, ?, ?, ?, ?, 0, ?)").bind(c.guild.id, id, t, worth, c.as.shown, JSON.stringify(here.map((m) => m.name)), JSON.stringify(idle)));
    addEntries(c, [...paid.values()].map((n) => [n, worth]), { t, reason: "Raid tick", kind: "tick", tick: id });
    note(c, "Raid tick", { kind: "award", change: worth, tick: id });
    await save(c);
    return { ok: true, players: paid.size, dkp: worth, idle: idle.length, left: names.filter((n) => !c.chars.has(n) || c.chars.get(n).state === "left").length };
  }],

  undotick: [LEADER, async (c, body) => {
    const tick = await c.env.DB.prepare("SELECT * FROM dkp_ticks WHERE guild = ? AND id = ?").bind(c.guild.id, Number(body.id) || 0).first();
    if (!tick || tick.undone) throw new Refused("That tick isn't there any more.", 404);
    const rows = (await c.env.DB.prepare("SELECT name, change FROM dkp_entries WHERE guild = ? AND tick = ? AND kind = 'tick'").bind(c.guild.id, tick.id).all()).results;
    c.batch.push(c.env.DB.prepare("UPDATE dkp_ticks SET undone = 1 WHERE guild = ? AND id = ?").bind(c.guild.id, tick.id));
    addEntries(c, rows.map((r) => [r.name, -r.change]), { reason: "Raid tick deleted", kind: "undo", tick: tick.id });
    note(c, "Raid tick deleted", { kind: "delete", change: -tick.dkp, tick: tick.id });
    await save(c);
  }],

  item: [RAID, async (c, body) => {
    const char = c.chars.get(low(body.name));
    const item = text(body.item, 100);
    const cost = number(body.dkp, 0, 1e6, "The DKP");
    if (!char || char.state === "left") throw new Refused("That winner isn't in the guild.");
    if (!item) throw new Refused("Type the item's name.");
    if (cost > dkpOf(c, char)) throw new Refused(`${char.shown} has only ${dkpOf(c, char)} DKP.`);
    addEntries(c, [[char.name, -cost]], { reason: `Won ${item}`, kind: "item", item });
    await save(c);
  }],

  undoitem: [LEADER, async (c, body) => {
    const row = await c.env.DB.prepare("SELECT * FROM dkp_entries WHERE id = ? AND guild = ? AND kind = 'item'").bind(Number(body.id) || 0, c.guild.id).first();
    if (!row || row.undone) throw new Refused("That item isn't there any more.", 404);
    c.batch.push(c.env.DB.prepare("UPDATE dkp_entries SET undone = 1 WHERE id = ? AND guild = ?").bind(row.id, c.guild.id));
    addEntries(c, await refund(c, row), { reason: `${row.item} undone`, kind: "undo" });
    await save(c);
  }],

  adjust: [LEADER, async (c, body) => {
    const char = c.chars.get(low(body.name));
    if (!char) throw new Refused("No such member.", 404);
    const change = number(body.change, -1e6, 1e6, "The DKP");
    const reason = text(body.reason, 200);
    if (!change) throw new Refused("Type how much DKP to add or take away.");
    if (!reason) throw new Refused("Type a reason.");
    addEntries(c, [[char.name, change]], { reason, kind: "adjust" });
    await save(c);
  }],

  import: [LEADER, async (c, body) => {
    const rows = Array.isArray(body.rows) ? body.rows.slice(0, MAX_MEMBERS) : [];
    const want = new Map();
    const unknown = [];
    for (const r of rows) {
      const char = c.chars.get(low(r && r.n));
      if (!char || char.state === "left") {
        unknown.push(text(r && r.n, 30));
        continue;
      }

      const dkp = number(r.d, -1e6, 1e6, `${char.shown}'s DKP`);
      const to = account(c, char).name;
      want.set(to, (want.get(to) || new Map()).set(char.name, dkp));
    }

    // With shared DKP the player has what the file says in all: what its characters not in the file have comes off.
    const changes = [...want].flatMap(([to, given]) => {
      const main = given.has(to) ? to : [...given.keys()][0];
      const rest = c.guild.settings.share ? groupOf(c, c.chars.get(to)).filter((m) => !given.has(m.name)).reduce((s, m) => s + m.balance, 0) : 0;
      return [...given].map(([n, d]) => [n, money(d - (n === main ? rest : 0) - c.chars.get(n).balance)]);
    }).filter(([, d]) => d !== 0);
    if (!body.really) return { players: want.size, changes: changes.length, unknown };
    if (changes.length) {
      addEntries(c, changes, { reason: "Import", kind: "import" });
      note(c, `Balances imported for ${want.size} players`);
      await save(c);
    }

    return { ok: true, players: want.size, changes: changes.length, unknown };
  }],

  settings: [LEADER, async (c, body) => {
    const s = c.guild.settings;
    const said = [];
    if (typeof body.share === "boolean" && body.share !== s.share) {
      if (await c.env.DB.prepare("SELECT 1 FROM dkp_auctions WHERE guild = ? AND state = 'open' LIMIT 1").bind(c.guild.id).first()) throw new Refused("Items are up for bids. Award or cancel them first, then change who shares DKP.", 409);
      if (!body.share) {
        const mains = new Set([...c.chars.values()].filter((m) => m.main).map((m) => m.main));
        const split = await separate(c, [...mains].filter((n) => c.chars.has(n)).map((n) => [n, groupOf(c, c.chars.get(n))]));
        if (body.look) return { split };
      } else s.since = (await c.env.DB.prepare("SELECT MAX(id) AS id FROM dkp_entries WHERE guild = ?").bind(c.guild.id).first()).id || 0;
      s.share = body.share;
      said.push(s.share ? "alts share their main's DKP" : "every character has its own DKP");
    }

    if (body.look) return { split: [] };
    if (body.interval !== undefined) {
      const interval = Math.floor(number(body.interval, 0, 1440, "The tick interval"));
      if (interval !== s.interval) said.push(`tick interval ${interval} minutes`);
      s.interval = interval;
    }

    if (body.bid !== undefined) {
      const bid = Math.floor(number(body.bid, 30, DAY, "The bid time in seconds"));
      if (bid !== (s.bid || BID_TIME)) said.push(`bid time ${bid % 60 ? `${bid} seconds` : `${bid / 60} ${bid === 60 ? "minute" : "minutes"}`}`);
      s.bid = bid;
    }

    if (body.values !== undefined) {
      const values = readValues(body.values);
      // {x:2} stands for the expansion's name, which the app knows.
      const day = (f) => (f ? new Date(f * 1000).toISOString().slice(0, 10) : "the beginning");
      const worth = (d) => (d === null || d === undefined ? "the one before" : d);
      for (const v of values) {
        const was = s.values.find((o) => o.x === v.x);
        if (!was) said.push(`{x:${v.x}} added at ${worth(v.d)} DKP per tick from ${day(v.f)}`);
        else {
          if ((was.d ?? null) !== (v.d ?? null)) said.push(`{x:${v.x}} DKP per tick from ${worth(was.d)} to ${worth(v.d)}`);
          if ((was.m ?? null) !== v.m) said.push(`{x:${v.x}} minimum bid from ${worth(was.m)} to ${worth(v.m)}`);
          if (was.f !== v.f) said.push(`{x:${v.x}} start from ${day(was.f)} to ${day(v.f)}`);
        }
      }

      for (const o of s.values) if (!values.some((v) => v.x === o.x)) said.push(`{x:${o.x}} removed`);
      s.values = values;
    }

    if (body.ranks && typeof body.ranks === "object") {
      for (const [rank, role] of Object.entries(body.ranks)) {
        if (!Object.hasOwn(s.ranks, rank) || !ROLES.slice(1).includes(role) || s.ranks[rank] === role) continue;
        said.push(`${rank}: ${role === "raid" ? "raid leader" : role}`);
        s.ranks[rank] = role;
        if (s.asks) s.asks = s.asks.filter((a) => a.now !== rank);
      }
    }

    if (said.length) {
      note(c, `Settings changed: ${said.join(", ")}`);
      await save(c);
    }
  }],

  // A rank that may have been renamed: the same one keeps what it may do, another one is a member (or what it was).
  rank: [LEADER, async (c, body) => {
    const s = c.guild.settings;
    const ask = (s.asks || []).find((a) => a.now === body.name);
    if (!ask || typeof body.same !== "boolean") throw new Refused("That was answered already.", 404);
    s.asks = s.asks.filter((a) => a !== ask);
    s.ranks[ask.now] = body.same ? ask.role : ask.was;
    const acts = `${ask.now} acts as ${ROLE_NAMES[s.ranks[ask.now]]}`;
    note(c, body.same ? `Guild rank ${ask.old} is called ${ask.now} now. ${acts}` : `Guild rank ${ask.now} isn't ${ask.old} under a new name. ${acts}`);
    await save(c);
  }],

  link: [LEADER, async (c, body) => {
    const char = c.chars.get(low(body.name));
    const main = body.main ? c.chars.get(low(body.main)) : null;
    if (!char || (body.main && !main)) throw new Refused("No such member.", 404);
    if (main && main !== char && main.main) throw new Refused(`${main.shown} is an alt itself.`);
    if (main && main !== char && [...c.chars.values()].some((m) => m.main === char.name)) throw new Refused(`${char.shown} has alts of its own. Link those first.`);
    const to = main && main !== char ? main.name : "";
    if (c.guild.settings.share && char.main && char.main !== to) await separate(c, [[char.main, groupOf(c, char)]]);
    char.main = to;
    char.main_by = "leader";
    putChars(c, [char]);
    note(c, char.main ? `${char.shown} is ${main.shown}'s alt` : `${char.shown} is a main`);
    await save(c);
  }],

  earn: [LEADER, async (c, body) => {
    const char = c.chars.get(low(body.name));
    if (!char || char.state === "left") throw new Refused("No such member.", 404);
    if (typeof body.on !== "boolean") throw new Refused("Bad request.");
    if (earns(char) === body.on) return { ok: true };
    char.earn = body.on ? 1 : 0;
    putChars(c, [char]);
    note(c, `${char.shown} ${body.on ? "earns" : "no longer earns"} DKP`);
    await save(c);
  }],

  left: [LEADER, async (c, body) => {
    const rows = nameList(body.names, MAX_MEMBERS).map((n) => c.chars.get(n)).filter((m) => m && m.state === "missing" && m.name !== c.guild.settings.leader);
    for (const m of rows) Object.assign(m, body.keep ? { state: "here" } : { state: "left", player: "" });
    if (!rows.length) return { ok: true };
    putChars(c, rows);
    note(c, `${rows.length} ${rows.length === 1 ? "member" : "members"} ${body.keep ? "kept" : "left the guild"}`);
    await save(c);
  }],

  dump: [["leader", "officer"], async (c, body) => {
    const was = new Map([...c.chars.values()].filter((m) => m.main).map((m) => [m.name, m.main]));
    const result = applyDump(c, readMembers(body.members), c.role === "officer");
    if (c.guild.settings.share) {
      const gone = new Set([...was].filter(([n, main]) => c.chars.get(n).main !== main).map(([, main]) => main));
      await separate(c, [...gone].map((main) => [main, [...c.chars.values()].filter((m) => (was.get(m.name) || m.name) === main)]));
    }

    await save(c);
    return { ok: true, ...result };
  }],

  stopchange: [OFFICER, async (c) => {
    if (!c.guild.change || c.guild.change.fresh) return;
    c.guild.change = null;
    note(c, "Leader change stopped");
    await save(c);
  }],

  newleader: [OFFICER, async (c, body) => {
    const g = c.guild;
    if (!g.change || g.change.fresh) throw new Refused("No leader change is waiting.", 404);
    const to = c.chars.get(low(body.name));
    if (!to || to.state !== "here") throw new Refused("That character isn't in the guild.");
    if (!to.player) throw new Refused(`${to.shown} has to join with the invite code first.`);
    Object.assign(g.change, { n: g.change.n + 1, to: to.name, by: c.mine.player, who: c.as.shown, yes: [], no: [] });
    note(c, `Named ${to.shown} as the guild leader. Another member has to confirm`);
    await save(c);
  }],

  // n: which question was on the screen, so nobody confirms roles that changed a moment before.
  confirm: [null, async (c, body) => {
    if (!c.guild.change || typeof body.ok !== "boolean") throw new Refused("That was confirmed already.", 404);
    const { as, no } = confirmer(c);
    if (!as) throw new Refused(no, 403);
    if (body.n !== c.guild.change.n) throw new Refused("The roles changed just now. Look at them again.", 409);
    confirm(c, as.shown, body.ok, c.mine.player);
    await save(c);
  }],

  approve: [["leader", "officer"], async (c, body) => {
    const j = await c.env.DB.prepare("SELECT * FROM dkp_joins WHERE guild = ? AND id = ? AND status = 'waiting'").bind(c.guild.id, String(body.id || "")).first();
    if (!j) throw new Refused("That request isn't there any more.", 404);
    if (body.no) {
      if (c.role !== "leader" && !j.approved) throw new Refused("Only the guild leader can do that.", 403);
      c.batch.push(j.key ? c.env.DB.prepare("UPDATE dkp_joins SET status = 'declined', approved = '' WHERE guild = ? AND id = ?").bind(c.guild.id, j.id)
        : c.env.DB.prepare("DELETE FROM dkp_joins WHERE guild = ? AND id = ?").bind(c.guild.id, j.id));
      await save(c);
      return { ok: true };
    }

    if (c.role === "officer") {
      // An officer can let a guild leader back in, never at once on their own: a second officer, or a day without an objection.
      const leads = JSON.parse(j.names).some((n) => returns(c, n));
      if (!leads) throw new Refused("Only the guild leader can approve players.", 403);
      const a = j.approved ? JSON.parse(j.approved) : { by: [], at: now() + WAIT };
      if (!a.by.includes(c.mine.player)) a.by.push(c.mine.player);
      if (a.by.length < 2) {
        c.batch.push(c.env.DB.prepare("UPDATE dkp_joins SET approved = ? WHERE guild = ? AND id = ?").bind(JSON.stringify(a), c.guild.id, j.id));
        c.guild.due = nextDue(c, a.at);
        note(c, `${c.as.shown} approved a guild leader's return: it happens in 24 hours, or once a second officer approves it`);
        await save(c);
        return { ok: true, wait: a.at };
      }
    }

    await letIn(c, j, body.apart === true);
    await save(c);
  }],

  claim: [null, async (c, body) => {
    const names = nameList(body.names).map((n) => c.chars.get(n)).filter((m) => m && (!m.player || m.player === c.mine.player) && !own(c, m) && m.state !== "left");
    const mine = names.filter((m) => !m.player && m.main && c.chars.has(m.main) && own(c, c.chars.get(m.main)));
    const ask = names.filter((m) => !mine.includes(m)).map((m) => m.name);
    for (const m of mine) m.player = c.mine.player;
    putChars(c, mine);
    if (mine.length) c.batch.push(c.env.DB.prepare("UPDATE dkp_joins SET names = ? WHERE guild = ? AND id = ?").bind(JSON.stringify([...pcNames(c.mine), ...mine.map((m) => m.name)]), c.guild.id, c.mine.id));
    c.batch.push(c.env.DB.prepare("DELETE FROM dkp_joins WHERE guild = ? AND pc = ? AND key = '' AND status = 'waiting'").bind(c.guild.id, c.mine.id));
    if (ask.length) c.batch.push(c.env.DB.prepare("INSERT INTO dkp_joins (guild, id, key, player, names, status, asked, approved, pc) VALUES (?, ?, '', ?, ?, 'waiting', ?, '', ?)").bind(c.guild.id, newId(), c.mine.player, JSON.stringify(ask), now(), c.mine.id));
    if (names.length) await save(c);
    return { ok: true, added: mine.length, waiting: ask.length };
  }],

  remove: [LEADER, async (c, body) => {
    const char = c.chars.get(low(body.name));
    if (!char || !char.player) throw new Refused("That player hasn't joined.", 404);
    if (char.player === c.mine.player) throw new Refused("You can't remove yourself.");
    const rows = [...c.chars.values()].filter((m) => m.player === char.player);
    if (rows.some((m) => roleOf(c.guild, m) === "leader")) throw new Refused("A guild leader can't be removed.");
    drop(c, char.player, rows);
    note(c, `${char.shown}'s access removed`);
    await save(c);
  }],

  leave: [null, async (c) => {
    // Only this PC leaves. The player's other PCs stay in, with their characters.
    const others = (await c.env.DB.prepare("SELECT names FROM dkp_joins WHERE guild = ? AND player = ? AND id <> ? AND key <> '' AND status = 'active'").bind(c.guild.id, c.mine.player, c.mine.id).all()).results;
    const kept = new Set(others.flatMap(pcNames));
    const rows = [...c.chars.values()].filter((m) => m.player === c.mine.player && (!others.length || own(c, m)) && !kept.has(m.name));
    if (rows.some((m) => roleOf(c.guild, m) === "leader")) throw new Refused("You are the guild leader here. An officer's guild dump has to show the new leader first.");
    for (const m of rows) m.player = "";
    putChars(c, rows);
    c.batch.push(c.env.DB.prepare("DELETE FROM dkp_joins WHERE guild = ?1 AND (id = ?2 OR pc = ?2)").bind(c.guild.id, c.mine.id));
    await save(c);
  }],

  newcode: [LEADER, async (c) => {
    c.guild.code = newCode();
    note(c, "New invite code");
    await save(c);
  }],

  delete: [LEADER, async (c) => {
    await c.env.DB.batch(["dkp_chars", "dkp_joins", "dkp_ticks", "dkp_entries", "dkp_revs", "dkp_auctions", "dkp_bids"].map((t) => c.env.DB.prepare(`DELETE FROM ${t} WHERE guild = ?`).bind(c.guild.id))
      .concat(c.env.DB.prepare("DELETE FROM dkp_guilds WHERE id = ?").bind(c.guild.id)));
  }],

  // Test guilds only: what otherwise needs a real leader change and other members.
  pretend: [LEADER, async (c, body) => {
    const to = c.chars.get(low(body.name));
    const lead = c.chars.get(c.guild.settings.leader);
    if (!c.guild.test) throw new Refused("That works only in a test guild.", 403);
    if (!to || !own(c, to) || to === lead) throw new Refused("Pick another of your own characters.");
    [to.rank, lead.rank] = [c.guild.settings.leaderRank, to.rank];
    putChars(c, [to, lead]);
    startChange(c);
    await save(c);
  }],

  pretendconfirm: [null, async (c) => {
    if (!c.guild.test) throw new Refused("That works only in a test guild.", 403);
    if (!c.guild.change || !c.guild.change.to) throw new Refused("Name the new guild leader first.");
    const some = [...c.chars.values()].filter((m) => m.player === "made-up" && !m.alt).slice(0, CONFIRMS);
    for (const m of some) if (c.guild.change) confirm(c, m.shown, true, `made-up ${m.name}`);
    await save(c);
  }],
};

function drop(c, player, rows) {
  for (const m of rows) m.player = "";
  putChars(c, rows);
  c.batch.push(c.env.DB.prepare("DELETE FROM dkp_joins WHERE guild = ? AND player = ?").bind(c.guild.id, player));
}
