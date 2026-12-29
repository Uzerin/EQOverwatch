# EQ Overwatch shared drops and player count service

A Cloudflare Worker (Workers Paid plan, for the daily merge's CPU time). The merge runs at 10:00 UTC; the other hours' runs only
work until an old backlog is first caught up.

- **Shared drops:** each install uploads, at most once a day, the kills and drops it logged since its last upload. At 10:00 UTC a merge
  counts every mob's kills and drops (a fight several players logged counts once; a drop counts only with a kill just before it) and
  writes one merged file per server, which the app downloads. A take-down or an admin block is subtracted at the next merge.
- **Versions:** shared data is only for the app's newest three minor versions (looked up from the releases once an hour); older apps get a
  403 that says to update. Deleting data, the counts, error reports, the phone pages, Raid Link and Discord posts work for every version.
- **Shared leveling:** each install that opts in uploads, at most once a day per server, its leveling stretches: zone, level, solo
  or group, time, experience (bonuses and power leveling taken out by the app), what the same kills would have given alone (1.33.7,
  worked out from the group's size) and kills. The app downloads them summed per player
  (players numbered per answer, not named), zone, 5-level band and solo/group, and ranks zones itself.
- **Player count:** once a day the app sends its anonymous id and its version. Stored: the id, the version, the first and last day seen.
- **Two ids (1.30.1):** everything anonymous and the player count share one random id; Server First, the class ranking, phone items and
  Discord webhooks use another. `POST /v1/ids` moves an older app's data over once; which ids belonged together is not kept.
- **Shared mob stats:** once a day per server, each install's new kills (time, damage, attackers), its /con level ranges and mob
  types (rare, raid mob, weak) by zone and its resist counts. A mob's pooled type is the one most installs gave. No names. Regen/HP, levels and resists are pooled over every server; best kills stay per server.
- **Server First (opt-in, off by default):** raid fights with more than 12 players on a named boss, shared WITH character names,
  guilds, classes, damage, healing and damage taken. The app warns before turning it on. A kill counts as a verified first only when
  shared within two days of happening (the worker's own clock). The same data gives class benchmarks per boss.
- **Discord webhooks:** an install registers a Discord webhook under a raid key (OWK- kills, OWL- loot, OWU- unlooted). Anyone who
  heard the key in raid chat sends posts to the key; the worker writes the message from the post's fields (no free text, no mentions
  except @here on unlooted posts) and posts each event once. Stored: the key, its owner install id and the webhook address.
- **Phone item search:** the page at `/items` searches the drop counts merged so far, and (opt-in, off by default) the items on an
  install's characters, WITH character names, which only the holder of that install's private phone key can read. Switching it off
  deletes them.
- **Raid Link:** apps linked by a raid key check in every 5 minutes and, after each raid boss kill, send their fights encrypted
  with the key (the worker can't read them). Stored for 24 hours: a hash of the key, a hash per linked character with its name
  encrypted, and the encrypted reports. Leaving the raid deletes the character's entry.
- Never stores IP addresses. Character names and guilds are stored only for Server First fights; character names and items only for
  phone item search.

## Deploy

```
npx.cmd wrangler d1 execute eqo-drops --remote --file=schema.sql
npx.cmd wrangler deploy
npx.cmd wrangler secret put ADMIN_KEY
```

## Admin

```
curl -H "Authorization: Bearer <ADMIN_KEY>" https://eqo-drops.eqoverwatch.workers.dev/v1/admin/stats
curl -X DELETE -H "Authorization: Bearer <ADMIN_KEY>" https://eqo-drops.eqoverwatch.workers.dev/v1/admin/<server>/<id>
```

Loot buckets (the app's own copy is `src/EQOverwatch.Core/Loot/LootBuckets.json`): it is bundled into the worker as the base.
Once a day (09:00 UTC, `src/buckets.js`) the rare mobs and raid bosses conned since are added from the shared mob types, and the result is kept
in KV for the apps, which ask for a newer list once a day. To correct a bucket, change the file, raise its `version` and deploy.

Public counts: https://eqo-drops.eqoverwatch.workers.dev/v1/stats
