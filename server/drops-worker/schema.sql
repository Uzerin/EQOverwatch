-- EQ Overwatch shared drops and the anonymous player count. No IP addresses and no character names are stored.

-- Installs that share: a random id the app made, and the hash of its secret key. Since 1.30.1 an app has two: one for everything
-- anonymous and the player count, and one for what carries names (Server First, the ranking, phone items, Discord webhooks).
CREATE TABLE IF NOT EXISTS installs (
  id TEXT PRIMARY KEY,
  key_hash TEXT NOT NULL,
  created INTEGER NOT NULL,
  blocked INTEGER NOT NULL DEFAULT 0
);

-- The last upload of each install on each server (for the once-a-day limit and the sharer count).
CREATE TABLE IF NOT EXISTS uploads (
  server TEXT NOT NULL,
  id TEXT NOT NULL,
  updated INTEGER NOT NULL,
  kills INTEGER NOT NULL,
  drops INTEGER NOT NULL,
  size INTEGER NOT NULL,
  PRIMARY KEY (server, id)
);

CREATE TABLE IF NOT EXISTS daily (
  day TEXT PRIMARY KEY,
  new_installs INTEGER NOT NULL
);

-- Every kill (kind 0) and drop (kind 1) each install shared, so a take-down or a block can be subtracted at the next merge.
CREATE TABLE IF NOT EXISTS events (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  kind INTEGER NOT NULL,
  zone TEXT NOT NULL COLLATE NOCASE,
  mob TEXT NOT NULL COLLATE NOCASE,
  item TEXT NOT NULL DEFAULT '' COLLATE NOCASE,
  t INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS events_by_key ON events (server, kind, zone, mob, item, t);
CREATE INDEX IF NOT EXISTS events_by_contributor ON events (server, contributor, t);
CREATE INDEX IF NOT EXISTS events_by_mob ON events (server, mob); -- names reported as not mobs are found without scanning a server

-- Coin from corpses nobody shared ("You receive ... from the corpse."), one row per kill; merged as each mob's count, total, lowest
-- and highest.
CREATE TABLE IF NOT EXISTS coin (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  zone TEXT NOT NULL COLLATE NOCASE,
  mob TEXT NOT NULL COLLATE NOCASE,
  copper INTEGER NOT NULL,
  t INTEGER NOT NULL,
  PRIMARY KEY (server, contributor, mob, t)
);

-- Mob/item counts that changed since the last merge.
CREATE TABLE IF NOT EXISTS dirty (
  server TEXT NOT NULL,
  kind INTEGER NOT NULL,
  zone TEXT NOT NULL COLLATE NOCASE,
  mob TEXT NOT NULL COLLATE NOCASE,
  item TEXT NOT NULL COLLATE NOCASE,
  PRIMARY KEY (server, kind, zone, mob, item)
);

-- The merged counts (a fight several players logged counts once) and when each was last seen.
CREATE TABLE IF NOT EXISTS totals (
  server TEXT NOT NULL,
  kind INTEGER NOT NULL,
  zone TEXT NOT NULL COLLATE NOCASE,
  mob TEXT NOT NULL COLLATE NOCASE,
  item TEXT NOT NULL COLLATE NOCASE,
  count INTEGER NOT NULL,
  last_seen INTEGER NOT NULL,
  PRIMARY KEY (server, kind, zone, mob, item)
);

-- The merged file of each server (the file itself is in KV at merged/{server}).
CREATE TABLE IF NOT EXISTS merged (
  server TEXT PRIMARY KEY,
  updated INTEGER NOT NULL DEFAULT 0,
  players INTEGER NOT NULL DEFAULT 0,
  kills INTEGER NOT NULL DEFAULT 0,
  drops INTEGER NOT NULL DEFAULT 0,
  size INTEGER NOT NULL DEFAULT 0,
  pending INTEGER NOT NULL DEFAULT 0
);

-- The anonymous player count: a random id per install, its app version, and the first and last day (UTC) it was seen.
CREATE TABLE IF NOT EXISTS pings (
  id TEXT PRIMARY KEY,
  version TEXT NOT NULL,
  first_day TEXT NOT NULL,
  last_day TEXT NOT NULL,
  last_seen INTEGER -- unix seconds of the last ping, for "today" (the last 24 hours)
);
CREATE INDEX IF NOT EXISTS pings_by_last_day ON pings (last_day);
-- Added in 1.20.3 (existing databases): ALTER TABLE pings ADD COLUMN last_seen INTEGER; ALTER TABLE ping_servers ADD COLUMN last_seen INTEGER;

-- Small values: last_merge is when the daily merge last finished (unix seconds).
CREATE TABLE IF NOT EXISTS meta (
  key TEXT PRIMARY KEY,
  value INTEGER NOT NULL
);

-- Shared leveling: each install's stretches (zone, level, solo or group, time, experience with bonuses taken out, kills, start time).
-- No character names; the contributor is the install's random id.
CREATE TABLE IF NOT EXISTS leveling (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  zone TEXT NOT NULL COLLATE NOCASE,
  level INTEGER NOT NULL,
  grp INTEGER NOT NULL,
  seconds REAL NOT NULL,
  xp REAL NOT NULL,
  kills INTEGER NOT NULL,
  t INTEGER NOT NULL,
  PRIMARY KEY (server, contributor, t, zone, grp)
);
CREATE INDEX IF NOT EXISTS leveling_by_server ON leveling (server, t);

-- The last leveling upload of each install on each server (once a day).
CREATE TABLE IF NOT EXISTS leveling_uploads (
  server TEXT NOT NULL,
  id TEXT NOT NULL,
  updated INTEGER NOT NULL,
  PRIMARY KEY (server, id)
);

-- Server First: raid fights an install chose to share, WITH character names and guilds (the player is warned before turning it on).
-- received is the worker's own clock, so a kill only counts as a verified first when it was shared within two days of happening.
CREATE TABLE IF NOT EXISTS firsts (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  mob TEXT NOT NULL COLLATE NOCASE,
  t INTEGER NOT NULL,
  seconds REAL NOT NULL,
  killed INTEGER NOT NULL,
  players INTEGER NOT NULL,
  received INTEGER NOT NULL,
  data TEXT NOT NULL,
  PRIMARY KEY (server, contributor, mob, t)
);
CREATE INDEX IF NOT EXISTS firsts_by_server ON firsts (server, mob, t);

-- Leveling extras added later (coin looted and AA points per stretch), kept beside the leveling rows.
CREATE TABLE IF NOT EXISTS leveling_extra (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  zone TEXT NOT NULL COLLATE NOCASE,
  grp INTEGER NOT NULL,
  t INTEGER NOT NULL,
  copper INTEGER NOT NULL,
  aa INTEGER NOT NULL,
  alone REAL NOT NULL DEFAULT 0, -- what the same kills would have given alone (0: not known), from 1.33.7
  PRIMARY KEY (server, contributor, t, zone, grp)
);

-- Shared mob stats (no names): kills (time, damage, attackers), /con level ranges per zone and resist counts per resist type.
CREATE TABLE IF NOT EXISTS mob_kills (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  mob TEXT NOT NULL COLLATE NOCASE,
  t INTEGER NOT NULL,
  seconds REAL NOT NULL,
  damage INTEGER NOT NULL,
  players INTEGER NOT NULL,
  zone TEXT,
  PRIMARY KEY (server, contributor, mob, t)
);
-- Added in 1.14.6 (existing databases): ALTER TABLE mob_kills ADD COLUMN zone TEXT;
CREATE INDEX IF NOT EXISTS mob_kills_by_mob ON mob_kills (mob, t);

CREATE TABLE IF NOT EXISTS mob_levels (
  contributor TEXT NOT NULL,
  mob TEXT NOT NULL COLLATE NOCASE,
  zone TEXT NOT NULL COLLATE NOCASE,
  lo INTEGER NOT NULL,
  hi INTEGER NOT NULL,
  type INTEGER, -- from /con: 1 rare + 2 raid mob + 4 weak, 0 a normal mob, null not known
  PRIMARY KEY (contributor, mob, zone)
);
-- Added in 1.31.1 (existing databases): ALTER TABLE mob_levels ADD COLUMN type INTEGER;

CREATE TABLE IF NOT EXISTS mob_resists (
  contributor TEXT NOT NULL,
  mob TEXT NOT NULL COLLATE NOCASE,
  type INTEGER NOT NULL,
  landed INTEGER NOT NULL,
  resisted INTEGER NOT NULL,
  PRIMARY KEY (contributor, mob, type)
);

-- Vendor purchases, added in 1.14.7: the price of one of an item at a merchant (copper). Pooled across servers but Legends.
CREATE TABLE IF NOT EXISTS vendor_buys (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  item TEXT NOT NULL COLLATE NOCASE,
  vendor TEXT NOT NULL COLLATE NOCASE,
  t INTEGER NOT NULL,
  zone TEXT,
  copper INTEGER NOT NULL,
  PRIMARY KEY (server, contributor, item, vendor, t)
);

CREATE TABLE IF NOT EXISTS mobs_uploads (
  server TEXT NOT NULL,
  id TEXT NOT NULL,
  updated INTEGER NOT NULL,
  PRIMARY KEY (server, id)
);

-- Resource Hunter zone bonuses (zone, bonus and Pacific day only; no names). One row per install, zone and day.
CREATE TABLE IF NOT EXISTS zone_bonuses (
  server TEXT NOT NULL,
  day TEXT NOT NULL,
  zone_key TEXT NOT NULL,
  zone TEXT NOT NULL,
  bonus TEXT NOT NULL,
  contributor TEXT NOT NULL,
  PRIMARY KEY (server, day, zone_key, contributor)
);
CREATE INDEX IF NOT EXISTS zone_bonuses_by_day ON zone_bonuses (server, day);

-- Resource Hunter bonus sizes: how much one install measured a zone's bonus to add on one Pacific day (percent; kind "xp", "aa" or
-- "coin"). Zone, day and size only; no names. Kept: a zone's sizes are its history.
CREATE TABLE IF NOT EXISTS bonus_sizes (
  server TEXT NOT NULL,
  day TEXT NOT NULL,
  zone_key TEXT NOT NULL,
  zone TEXT NOT NULL,
  kind TEXT NOT NULL,
  size REAL NOT NULL,
  contributor TEXT NOT NULL,
  PRIMARY KEY (server, day, zone_key, kind, contributor)
);
CREATE INDEX IF NOT EXISTS bonus_sizes_by_zone ON bonus_sizes (server, zone_key);
CREATE INDEX IF NOT EXISTS bonus_sizes_by_day ON bonus_sizes (server, day);

-- The servers an install's characters played on, from its daily player count (names only), for players per server.
CREATE TABLE IF NOT EXISTS ping_servers (
  id TEXT NOT NULL,
  server TEXT NOT NULL,
  last_day TEXT NOT NULL,
  last_seen INTEGER,
  PRIMARY KEY (id, server)
);
CREATE INDEX IF NOT EXISTS ping_servers_day ON ping_servers (last_day);

-- Discord webhooks behind raid keys ("OWK-..." kills, "OWL-..." loot, "OWU-..." unlooted). Only the owner install can change one; raiders
-- send posts to the key and never see the address.
CREATE TABLE IF NOT EXISTS hooks (
  key TEXT PRIMARY KEY,
  kind TEXT NOT NULL,
  owner TEXT NOT NULL,
  url TEXT NOT NULL,
  created INTEGER NOT NULL
);

-- What each key already posted (so many raiders sending the same kill or item post it once), kept a week.
CREATE TABLE IF NOT EXISTS hook_posts (
  key TEXT NOT NULL,
  type TEXT NOT NULL,
  subject TEXT NOT NULL COLLATE NOCASE,
  t INTEGER NOT NULL,
  posted INTEGER NOT NULL,
  msg TEXT,
  n INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS hook_posts_by_key ON hook_posts (key, type, subject, t);
CREATE INDEX IF NOT EXISTS hook_posts_by_time ON hook_posts (posted);

-- The phone page's item lists: one per install that turned phone item search on (the list itself is in FILES under phone/<id>).
-- Only the holder of the phone key (kept as a hash) can read it.
CREATE TABLE IF NOT EXISTS phone_items (
  id TEXT PRIMARY KEY,
  key_hash TEXT NOT NULL,
  updated INTEGER NOT NULL,
  size INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS phone_items_by_key ON phone_items (key_hash);

-- Names the app saw as players or pets (SHA-256 of the lower-case name): their kills are not counted.
CREATE TABLE IF NOT EXISTS not_mobs (
  server TEXT NOT NULL,
  hash TEXT NOT NULL,
  contributor TEXT NOT NULL,
  reported INTEGER NOT NULL,
  PRIMARY KEY (server, hash)
);

-- Gate totals: one install's completed Gate casts and collapses on a server (all its characters together; no names).
CREATE TABLE IF NOT EXISTS gate_totals (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  gated INTEGER NOT NULL,
  collapsed INTEGER NOT NULL,
  PRIMARY KEY (server, contributor)
);

-- Plat per hour: one install's best rate in each zone on a server (outside raids, a day with at least 30 minutes of hunting; no names).
CREATE TABLE IF NOT EXISTS plat_rates (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  zone TEXT NOT NULL,
  rate INTEGER NOT NULL,
  hours REAL NOT NULL,
  PRIMARY KEY (server, contributor, zone)
);

-- Server Class Ranking: an install's own characters' damage on raid boss kills, WITH their names (the player chose to take part).
-- seen is the damage the raid did to the boss in that log; expansion is the boss's, sent only while it was the server's newest.
CREATE TABLE IF NOT EXISTS ranking (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  name TEXT NOT NULL COLLATE NOCASE,
  class TEXT NOT NULL,
  mob TEXT NOT NULL COLLATE NOCASE,
  zone TEXT NOT NULL,
  expansion INTEGER NOT NULL,
  t INTEGER NOT NULL,
  seconds REAL NOT NULL,
  damage INTEGER NOT NULL,
  seen INTEGER NOT NULL,
  received INTEGER NOT NULL,
  PRIMARY KEY (server, contributor, name, mob, t)
);
CREATE INDEX IF NOT EXISTS ranking_by_server ON ranking (server, expansion, mob, t);

-- Shared raid boss list: the mobs each install ticked as raid bosses (names only, every server).
CREATE TABLE IF NOT EXISTS boss_marks (
  contributor TEXT NOT NULL,
  mob TEXT NOT NULL COLLATE NOCASE,
  received INTEGER NOT NULL,
  PRIMARY KEY (contributor, mob)
);
CREATE INDEX IF NOT EXISTS boss_marks_by_mob ON boss_marks (mob);

-- Raid boss spell timers, added in 1.29.0: per install, boss and spell, the gaps in whole seconds between casts (comma list, at most 200).
CREATE TABLE IF NOT EXISTS boss_timers (
  contributor TEXT NOT NULL,
  mob TEXT NOT NULL COLLATE NOCASE,
  spell TEXT NOT NULL COLLATE NOCASE,
  gaps TEXT NOT NULL,
  casts INTEGER NOT NULL,
  fights INTEGER NOT NULL,
  received INTEGER NOT NULL,
  PRIMARY KEY (contributor, mob, spell)
);

-- Mobs that are not raid bosses, added in 1.27.3 by the admin: left out of the shared marks, the ranking and Server First. An empty zone
-- blocks the mob everywhere; a zone blocks it only there (Server First has no zones, so only an all-zone block reaches it).
CREATE TABLE IF NOT EXISTS raid_boss_blocked (
  mob TEXT NOT NULL COLLATE NOCASE,
  zone TEXT NOT NULL DEFAULT '' COLLATE NOCASE,
  note TEXT NOT NULL DEFAULT '',
  added INTEGER NOT NULL,
  PRIMARY KEY (mob, zone)
);

-- Mobs that always are raid bosses, added in 1.29.3 (the admin locks them, in every zone or one).
CREATE TABLE IF NOT EXISTS raid_boss_locked (
  mob TEXT NOT NULL COLLATE NOCASE,
  zone TEXT NOT NULL DEFAULT '' COLLATE NOCASE,
  note TEXT NOT NULL DEFAULT '',
  added INTEGER NOT NULL,
  PRIMARY KEY (mob, zone)
);

-- Spell eras, added in 1.16.3: the earliest expansion (1 = Classic) each install saw a spell in on a TLP server, per source (0 drop,
-- 1 merchant, 2 research). The app works the expansion out from the server's unlock days. Never Legends.
CREATE TABLE IF NOT EXISTS spell_eras (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  item TEXT NOT NULL COLLATE NOCASE,
  kind INTEGER NOT NULL,
  x INTEGER NOT NULL,
  PRIMARY KEY (server, contributor, item, kind)
);

-- Each day's zone bonuses from the bonus website, kept once a day per server for the phone page's bonus history.
CREATE TABLE IF NOT EXISTS bonus_days (
  server TEXT NOT NULL,
  day TEXT NOT NULL,
  zone_key TEXT NOT NULL,
  zone TEXT NOT NULL,
  bonus TEXT NOT NULL,
  lo INTEGER NOT NULL DEFAULT 0,
  hi INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (server, zone_key, day)
);

-- Raid Link: the characters checked in to a room (a hash of the raid's key) and the reports sent after raid boss kills. Names and reports
-- are encrypted with the key in the app; the report bytes are in FILES under raidlink/<room>/<seq>. Everything is deleted after a day.
CREATE TABLE IF NOT EXISTS raidlink_members (
  room TEXT NOT NULL,
  member TEXT NOT NULL,
  name TEXT NOT NULL,
  seen INTEGER NOT NULL,
  PRIMARY KEY (room, member)
);
CREATE INDEX IF NOT EXISTS raidlink_members_seen ON raidlink_members (seen);

CREATE TABLE IF NOT EXISTS raidlink_reports (
  seq INTEGER PRIMARY KEY AUTOINCREMENT,
  room TEXT NOT NULL,
  sender TEXT NOT NULL,
  t INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS raidlink_reports_room ON raidlink_reports (room, seq);
CREATE INDEX IF NOT EXISTS raidlink_reports_t ON raidlink_reports (t);

-- Shared task rewards (no names): the task, the zone, the level, the experience the reward gave (legacy bonus taken out) and AA points.
CREATE TABLE IF NOT EXISTS task_rewards (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  task TEXT NOT NULL COLLATE NOCASE,
  zone TEXT NOT NULL COLLATE NOCASE,
  level INTEGER NOT NULL,
  xp REAL NOT NULL,
  aa INTEGER NOT NULL,
  t INTEGER NOT NULL,
  PRIMARY KEY (server, contributor, t, task)
);

-- The last task upload of each install on each server (once an hour).
CREATE TABLE IF NOT EXISTS task_uploads (
  server TEXT NOT NULL,
  id TEXT NOT NULL,
  updated INTEGER NOT NULL,
  PRIMARY KEY (server, id)
);

-- Sharing errors apps reported (v1/errors): the install as a hash, the version and edition running when it happened, what failed, the
-- reply code and message; the same error again adds to count. Kept 90 days.
CREATE TABLE IF NOT EXISTS error_reports (
  install TEXT NOT NULL,
  version TEXT NOT NULL,
  edition TEXT NOT NULL,
  kind TEXT NOT NULL,
  status INTEGER NOT NULL,
  message TEXT NOT NULL,
  request TEXT NOT NULL DEFAULT '', -- 1.26.0: "GET mobs/frostreaver" (no ids)
  detail TEXT NOT NULL DEFAULT '',  -- 1.26.0: the server's own error text
  first INTEGER NOT NULL,
  last INTEGER NOT NULL,
  count INTEGER NOT NULL,
  PRIMARY KEY (install, version, kind, status, message, request, detail)
);
CREATE INDEX IF NOT EXISTS error_reports_last ON error_reports (last);

-- Added in 1.26.0: the worker's own unexpected errors (method, first part of the path, app version from the User-Agent, the error with
-- ids and numbers taken out); the same error again adds to count. Kept 30 days.
CREATE TABLE IF NOT EXISTS server_errors (
  method TEXT NOT NULL,
  path TEXT NOT NULL,
  version TEXT NOT NULL,
  message TEXT NOT NULL,
  first INTEGER NOT NULL,
  last INTEGER NOT NULL,
  count INTEGER NOT NULL,
  PRIMARY KEY (method, path, version, message)
);

-- Added in 1.26.0: the per-install lookup in mob stats uploads read every kill without it.
CREATE INDEX IF NOT EXISTS mob_kills_by_contributor ON mob_kills (contributor, mob);

-- Added in 1.26.0: the merge looks for events without a zone; it read every event to find them.
CREATE INDEX IF NOT EXISTS events_without_zone ON events (server, mob) WHERE zone = '';

-- Added in 1.30.0: hot zones players' logs showed (no names): the level, the zone, when it was called out or its task picked up (seen)
-- and when that task was finished (done; 0 when called out).
CREATE TABLE IF NOT EXISTS hot_zones (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  level INTEGER NOT NULL,
  zone TEXT NOT NULL,
  seen INTEGER NOT NULL,
  done INTEGER NOT NULL,
  PRIMARY KEY (server, contributor, level, zone, seen, done)
);

-- Added in 1.34.0: what an install's normal kills gave by level, mob level and zone (no names), as one JSON list per server:
-- [[zone, heat (0 not hot, 1 hot, 2 not known), level, mob level, kills, average percent], ...]. rated: the server's published rate is taken out.
CREATE TABLE IF NOT EXISTS exp_levels (
  server TEXT NOT NULL,
  contributor TEXT NOT NULL,
  rated INTEGER NOT NULL,
  data TEXT NOT NULL,
  updated INTEGER NOT NULL,
  PRIMARY KEY (server, contributor)
);

-- The ZEM Checklist kills of the admin's own characters (written and read with the admin key only), as one JSON list an install:
-- [[server, character number, zone, heat (0 not hot, 1 hot), level, mob level, kills, average percent, rate known], ...].
CREATE TABLE IF NOT EXISTS zem_kills (
  contributor TEXT PRIMARY KEY,
  data TEXT NOT NULL,
  updated INTEGER NOT NULL
);

-- Guild DKP (src/dkp.js). Not tied to any sharing id: a guild is reached with its invite code, and each app by its own key for that guild
-- (only the key's hash is kept). settings: { share, interval, values: [{ x expansion, f from, d DKP per tick }], ranks: { rank: role }, leaderRank }.
CREATE TABLE IF NOT EXISTS dkp_guilds (
  id TEXT PRIMARY KEY,
  code TEXT NOT NULL UNIQUE,
  name TEXT NOT NULL,
  server TEXT NOT NULL,
  test INTEGER NOT NULL DEFAULT 0,
  settings TEXT NOT NULL,
  leader_change TEXT NOT NULL DEFAULT '',   -- { fresh, n, from, left, to, by, who, yes, no } while another member has to confirm who leads the guild
  full INTEGER NOT NULL DEFAULT 0,          -- members in the last complete guild dump
  due INTEGER NOT NULL DEFAULT 0,           -- when something waiting happens by itself
  rev INTEGER NOT NULL DEFAULT 0,
  created INTEGER NOT NULL
);

-- One row for the change each guild is at: two changes at the same moment can't take the same number.
CREATE TABLE IF NOT EXISTS dkp_revs (
  guild TEXT NOT NULL,
  rev INTEGER NOT NULL,
  PRIMARY KEY (guild, rev)
) WITHOUT ROWID;

-- Every character of the guild's roster, with its DKP. state: here, missing (from a complete dump) or left.
CREATE TABLE IF NOT EXISTS dkp_chars (
  guild TEXT NOT NULL,
  name TEXT NOT NULL,
  shown TEXT NOT NULL,
  level INTEGER NOT NULL DEFAULT 0,
  class TEXT NOT NULL DEFAULT '',
  rank TEXT NOT NULL DEFAULT '',
  alt INTEGER NOT NULL DEFAULT 0,
  note TEXT NOT NULL DEFAULT '',
  main TEXT NOT NULL DEFAULT '',
  main_by TEXT NOT NULL DEFAULT '',         -- note, or leader (never changed by a dump)
  player TEXT NOT NULL DEFAULT '',
  state TEXT NOT NULL DEFAULT 'here',
  balance REAL NOT NULL DEFAULT 0,
  earn INTEGER,                             -- 1 or 0 once the leader set it; until then mains earn DKP and alts don't
  PRIMARY KEY (guild, name)
) WITHOUT ROWID;

-- The apps that joined or asked to. names: the characters of that PC; it can act only as those, also when its player has more on another PC.
-- An empty key: a PC that is in asks for more characters.
CREATE TABLE IF NOT EXISTS dkp_joins (
  guild TEXT NOT NULL,
  id TEXT NOT NULL,
  key TEXT NOT NULL,
  player TEXT NOT NULL DEFAULT '',
  names TEXT NOT NULL,
  status TEXT NOT NULL,                     -- waiting, active or declined
  asked INTEGER NOT NULL,
  approved TEXT NOT NULL DEFAULT '',        -- { by, at } once an officer approved a returning leader
  pc TEXT NOT NULL DEFAULT '',              -- with an empty key: the id of the PC that asks
  PRIMARY KEY (guild, id)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS dkp_joins_key ON dkp_joins (guild, key);

CREATE TABLE IF NOT EXISTS dkp_ticks (
  guild TEXT NOT NULL,
  id INTEGER NOT NULL,
  t INTEGER NOT NULL,
  dkp REAL NOT NULL,
  by TEXT NOT NULL,
  names TEXT NOT NULL,
  undone INTEGER NOT NULL DEFAULT 0,
  idle TEXT NOT NULL DEFAULT '[]',          -- of names, the characters that didn't earn DKP then
  PRIMARY KEY (guild, id)
) WITHOUT ROWID;

-- Every DKP change; nothing is ever taken out. kind: tick, item, adjust, import, undo, split (shared DKP given to each character), or without a name: guild (a note), award and delete (one line for a whole tick).
CREATE TABLE IF NOT EXISTS dkp_entries (
  id INTEGER PRIMARY KEY,
  guild TEXT NOT NULL,
  t INTEGER NOT NULL,
  name TEXT NOT NULL,
  change REAL NOT NULL,
  reason TEXT NOT NULL,
  by TEXT NOT NULL,
  kind TEXT NOT NULL,
  item TEXT NOT NULL DEFAULT '',
  tick INTEGER NOT NULL DEFAULT 0,
  undone INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS dkp_entries_name ON dkp_entries (guild, name);
CREATE INDEX IF NOT EXISTS dkp_entries_kind ON dkp_entries (guild, kind, t);
CREATE INDEX IF NOT EXISTS dkp_entries_log ON dkp_entries (guild, id) WHERE tick = 0 OR name = ''; -- the shared history: a tick is one line

-- Items up for bids. state: ready (approved, waiting for its code in raid chat), open, done or cancelled. won: [{ name, bid, dkp }].
CREATE TABLE IF NOT EXISTS dkp_auctions (
  guild TEXT NOT NULL,
  id INTEGER NOT NULL,
  code TEXT NOT NULL,
  item TEXT NOT NULL,
  copies INTEGER NOT NULL,
  secs INTEGER NOT NULL,
  least REAL NOT NULL,
  by TEXT NOT NULL,
  made INTEGER NOT NULL,
  ends INTEGER NOT NULL,
  state TEXT NOT NULL,
  won TEXT NOT NULL,
  PRIMARY KEY (guild, id)
) WITHOUT ROWID;

-- One bid per player and item. roll decides between equal bids with equal attendance.
CREATE TABLE IF NOT EXISTS dkp_bids (
  guild TEXT NOT NULL,
  auction INTEGER NOT NULL,
  player TEXT NOT NULL,
  name TEXT NOT NULL,
  dkp REAL NOT NULL,
  roll INTEGER NOT NULL,
  t INTEGER NOT NULL,
  gone TEXT NOT NULL DEFAULT '',            -- who deleted it after the time was up
  PRIMARY KEY (guild, auction, player)
) WITHOUT ROWID;
