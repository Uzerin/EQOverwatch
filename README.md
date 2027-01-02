![EQ Overwatch](docs/EQOverwatch-logo.jpg)

# EQ Overwatch

A free Windows companion for EverQuest. It reads your game logs and puts timers, alerts, damage meters and raid tools on screen, for
as many characters as you play, without touching the game.

**[Download the latest version](https://github.com/Uzerin/EQOverwatch/releases/latest)** · **[Join us on Discord](https://discord.gg/cDk3xTdkAW)**

> EverQuest is a trademark of Daybreak Game Company. EQ Overwatch is an independent tool and is not affiliated with or endorsed by Daybreak.

## What it does

**Timers and alerts**
- GINA-style triggers: text, sounds, speech and timers from any log line, shareable in chat. Import your GINA, EQLogParser and NAG triggers in a few clicks.
- Buff, debuff and song bars for all your characters, lengthened by your focus items and learned AAs, paused in safe zones and while logged out.
- Raid boss ability timers, CH chain bars with a late-cast alarm, and AA and discipline cooldowns.
- Charm break, aggro, range, stun, lost control and food alerts for your boxes, and tells read aloud.

**Damage and raids**
- Live DPS meter from all your characters' logs (everyone, or only your group and raid), combined parses of fights you pick, a fight graph, tanking with taunt success rates, each caster's slow uptime, healing, deaths, spell casts and boss abilities.
- Raid Link: say one key in raid chat and every raider's app shares its own numbers after each boss kill, so everyone gets the whole raid's real parse.
- One-click Discord picture of any fight, or automatic posts when a boss dies.
- Mob History with kill times, mob levels and resists shared between players, and how many players ticked each raid boss; a Raid Bosses window lists every known raid boss by expansion.
- Every fight from all your logs is kept; after the first read, only what's new is read when the app opens.
- Loot, money (coin from trades too) and raid attendance tracking.
- Guild DKP: raid ticks from raid dumps, balances, attendance, bidding from a window over the game, and a history every member can see and export.
- Server Class Ranking: opt in to rank your own characters' raid boss SDPS against their class on your server, or on all servers together.
- Drop Table: pick a mob or an item on the left to see its drops or the mobs that drop it, with everyone's drops and the share of kills that dropped each item. Normal loot servers are counted together, random loot servers together, and servers with special loot on their own (EverQuest live and TLP servers only).
- Loot Buckets: which raid bosses and rare mobs share their loot on random loot servers, for every expansion, with levels, HP and every known item.

**Leveling and TLP servers**
- Leveling: the best zones for your level, ranked from every server's shared data, with Resource Hunter bonus zones first, which hot zone is up at each level, and exp per kill by your level, mob level and zone.
- Plat Per Hour: the zones that earn the most outside raids, counting group splits for the whole group and loot you sold, next to the best rate other players have seen.
- Resource Hunter: every zone's bonus today, its history and how big the bonus is, shared between players.
- TLP: each server's rules, unlock dates, level caps and server bonuses, with reminders before an unlock. Dates you export with /calendar in game are used too.
- Legacy bonus, challenge achievements and learned AAs per character.
- PoP Flags: every step of the Planes of Power for each of your characters, ticked from the logs, with all the dialogue to copy and what each can do next.
- Game Updates: every EverQuest patch and hotfix note, searchable, with new ones marked and the likely next patch day.
- Events: what is on the in-game calendar now and next, with reminders and the holiday achievements each character still needs.
- Maps: the Overwatch map pack, your own labels on the in-game maps, and where each zone's mobs can spawn.

**Your characters**
- Inventory, worn gear, spellbook and missing spells for every character and class persona.
- Skills with their caps, tradeskill success rates, recipes that still give skill-ups past 300, and faction for each character, and the days and hours each one played.
- Gate collapse and Feign Death failure rates, and in-game data buttons on hotbar 6.
- Duplicate logs are spotted and can be deleted; a log under another name can be linked to the character it really is.
- On your phone: the online phone page looks up shared drops, mobs, Server First, the class ranking and your characters' items; the phone view browses Live DPS and timers, Fights, Raid, Loot, Characters and Chat (with log search) over your home Wi-Fi.
- Unanswered tells and DZ timers across all your characters, and a search of every character's chat history.

**Built for boxers**
- Movable overlays that only show for characters who are logged in, plus overlays of your own; minimize or close any of them.
- Sync between several PCs (character data and live logs), backups, and saved overlay layouts.
- An adjustable layout: drag dividers and table columns, hide, move or pop out tabs and columns, and save layouts by name.
- An installer that needs no admin rights, and updates from inside the app.

## Install

1. Download `EQOverwatch-Setup-<version>.exe` from the [latest release](https://github.com/Uzerin/EQOverwatch/releases/latest) and run it.
   It installs for your Windows user only, so it needs no admin rights. Prefer no installer? Unzip `EQOverwatch-<version>-win-x64.zip`
   anywhere and run `EQOverwatch.exe` instead.
2. The first time it opens, pick your EverQuest folder (the app lists the ones it finds) and choose what to share.
3. On **Characters**, tick **Enable Triggers** for the characters to monitor.
4. Type `/log on` in game so EverQuest writes logs.

Settings are saved in `%LocalAppData%\EQOverwatch`. When a new version is out, a bar at the top offers **Install update**, which
downloads it, checks it and restarts the app; otherwise it installs when you close the app. Your settings are kept. Uninstall from Windows' Installed apps.

**Player count:** once a day the app sends its anonymous id, its version number and the names of the servers you played on, so we know
how many people use it and on which servers (shown at the top of the app and on the TLP tab). No character names and no IP addresses
are kept. It is part of **Participate in anonymous sharing** on Settings, Sharing; untick that to stop it.

**Ids:** everything anonymous goes under one random id. Server First, the class ranking, phone item search and Discord posts can carry
names, so they use a separate id. Server First and the class ranking need anonymous
sharing; turning one off deletes what you shared for it, and **Delete my data** does both.

**Guild DKP** works without any sharing. Names, ranks, public notes and DKP are kept on the Overwatch service, and only members the
guild leader approved can see them.

**Shared data** (drops, raid boss ticks, leveling, mob stats, the class ranking) downloads when the app opens after you played,
uploads when you close it, and does both every hour while you play. Server First kills are sent right away.

## Tips

- Click **Help** at the top right for instructions; it opens on the page for the tab you are on.
- Run `/who all` to fill in classes and levels; target a pet and type `/pet leader` to count its damage with its owner.
- Run `/outputfile inventory`, `spellbook` and `missingspells` in game to fill in character data. Right-click a character's profile
  window and pick **Add Overwatch Data socials** (while that character is logged out) to get two socials that run them all.
- To post raid kills and loot to your Discord, paste a channel webhook on Settings, then say its raid key in /rsay.
- To search items on your phone, scan the QR code on Settings, Sharing. It searches everyone's shared drops; tick **Search my items
  from my phone** to search your own characters' items too (only your private link can see them).
- To browse the app on your phone, tick **Phone view on my home Wi-Fi** on Settings, Sharing and scan its code with a phone on the
  same Wi-Fi. It is read-only and nothing is uploaded; Windows may ask once to allow EQ Overwatch on private networks.

## Changelog

### 1.35.5
- PoP Flags: What's Next shows what each character can do now, alone, with a group or on a raid
- PoP Flags: reads everything Seer Mal Nae`Shi says about your flags

### 1.35.4
- PoP Flags: mouse over an item to see which mobs drop it

### 1.35.3
- Leveling tab: time to level uses the zone you're killing in

### 1.35.2
- Retired characters are hidden from other tabs; their items, fights and server records stay
- A retired character that enters combat is un-retired automatically
- Choose which channel loot is linked in for DKP bidding
- Zone names in chat no longer open the Bidding window

### 1.35.1
- Random loot servers also show known mobs and drops from all other servers

### 1.35.0
- Added DKP service. Raid > DKP
- Added Planes of Power checklist

### 1.34.x
- Added an Exp by Level tab showing exp per kill by your level, mob level and zone, with zone exp modifiers worked out from everyone's kills
- Best mobs in a zone shows the top 20, ranked by HP per 1% exp
- Exp rates are more accurate: median exp per kill, exp potions, group size and level-ups
- Level updates after changing it at the Priest of Discord
- Zones, players and pets are identified more reliably, and a pet's earlier damage moves under its owner
- Tables update less often during a fight, and the Drop Table only when loot is looted or left
- Learned boss timers only show for raid bosses
- Right-click a tell to mark it as read

### 1.33.x
- Game Updates has an Events tab showing in-game events, reminders and the achievements each character still needs
- Exp calculations to rank zones account for group size, mercenaries included
- Lesson of the Devoted is tracked correctly after a death
- Resist alerts no longer count weapon procs, and timers include AAs that lengthen specific spells and disciplines
- Corrected drops attributed to the wrong mob, items left on a corpse, and kills counted twice
- Updates now install when you close the app (can be turned off in Settings, General)
- Sharing service restricted to recent versions for data integrity
- Updated Community tab, with weeks starting Monday at midnight Pacific
- Leveling path stops at the server's level cap

### 1.32.x
- Loot has a Loot Buckets tab showing which raid bosses and rare mobs share loot on random loot servers
- Zones with an old and a new version, like The Feerrott, are now kept apart
- Drop rates, drop tables and the bonus experience check are more accurate
- Encounter list shows if a mob is weak, rare, a raid mob or a raid boss, and mob types are shared between players
- The level on Leveling > Zones is now picked from a list of 5-level ranges
- Fixed Lesson of the Devoted's duration, missing AAs on AAs & Discs, and copied log files showing up as extra servers

### 1.31.x
- Mob Card shows if a mob is weak, rare, a raid mob or a raid boss
- Fixed rare mobs' levels being saved under the wrong name

### 1.30.x
- Leveling has a Hot Zones tab showing which zone is hot at each level on your server
- XP per hour now only counts time spent killing in the current zone, and Lesson of the Devoted is recognized
- Task rewards no longer count as kills in bonus XP and Experience by mob
- Overlay buffs are now kept separately for each server, and cleaned up more character/server issues
- Corrected how players are counted for Community Engagement
- Improved data sharing service

### 1.29.x
- Moving your EverQuest folder no longer resets your characters and history
- Alerts with a cast bar when a mob you're fighting starts casting Complete Heal or Gate, so you can interrupt it
- Recommended triggers include boss spell timings shared by other players, so new bosses get suggestions before you've fought them
- Logs are re-read to add procs to parse details; Played, Experience and Progress include archived logs
- Adjusted defined raid boss list
- Fixed text visibility on overlays, selections resetting in combat, stack sizes in Loot Log names, and leveling history being counted again each time the app opened

### 1.28.x
- Fights have a Procs tab showing everyone's weapon, item and buff procs, how often they fire and what they did

### 1.27.x
- Uses much less memory and CPU, and starts faster
- Leveling Tasks pools every server's rewards
- Made adjustments to raid boss marking

### 1.26.x
- Game Updates has News and Server Status tabs, and a Closing window shows what the app does while it shuts down
- The Community tab shows this week's activity, new players, Active Players per server and Unique Items; the phone matches it
- The TLP tab shows real unlock days and the newest expansions' level caps
- Leveling Zones, Plat Per Hour, Resource Hunter, the mob card and the DPS overlay are clearer
- One alert when a trigger fires on several characters at once, and spoken alerts no longer pile up
- Sharing is more reliable

### 1.25.x
- Leveling has its own Tasks tab: every task and its median experience at each level, with AA rewards in their own table and estimates for levels nobody has done yet (gaps of up to 6 levels)
- Leveling shows median mob HP per zone and each mob's HP
- Community tab shows task completions shared; Phone View stays on its tab when refreshed
- Sharing errors are reported so they can be fixed, and listed under Problems lately

### 1.24.x
- Raid Link: raiders share their own numbers after every boss kill, so everyone's Encounter list has the whole raid's real parse
- Fight parses show Slow % on the row of the player who cast the slow
- Fixed Mob History listing each kill twice after reading one character's log; the extra copies are removed
- Improved sharing problem handling and clarity
- Fixed the Leveling tab switching back to AA during combat
- Fixed bonus alerts, Leveling and the Experience tab mixing up characters with the same name on different servers

### 1.23.x
- New Game Updates tab: every EverQuest patch and hotfix note, searchable, with new ones marked and the likely next patch day
- Taunt success rates in each fight's Damage Taken table
- Tradeskills list the recipes that still give skill-ups past 300
- Triggers tab tip: /loginterval 0 makes triggers fire without the game's one-second log delay

### 1.22.x
- Raid Bosses window: every known raid boss by expansion with its zone, and add your own by zone and name
- Server-wide kill messages no longer mark raid bosses

### 1.21.x
- Community stats on the phone view and the Items website
- Items website: all of today's bonuses with history, raid boss benchmarks, Share link, drops by zone and new items this week
- Updated Server First service to not skip kills under certain circumstances; the Items website's Raids tab has an expansion filter

### 1.20.x
- New Community tab with EQ Overwatch player and shared data stats, platinum looted, raid bosses, a growth chart and busiest times
- Improved player count accuracy; shared data and history no longer expire
- Tab pages work with screen readers
- Fixed the phone view showing a blank page
- Plat Per Hour no longer counts money split with the group as loot

### 1.19.x
- Greatly improved suggested leveling service
- Leveling starts on the server and level of the character you're playing, and follows you when you log in on another
- Fixed the app showing all white after an update when it started in the tray
- Fixed windows and overlays rendering off screen under certain circumstances
- Leveling tab shows how much data is needed for ranking

### 1.18.x
- A What's New window after each update lists everything since your last version

### 1.17.x
- Character Data has a Class History tab: add, insert or remove class changes, and past fights and the Server Class Ranking update to match
- Class History keeps every class change
- Shared data syncs every hour while you play

### 1.16.x
- Drop Table shows buy and sell prices and each mob's average coin; right-click an item for its vendors
- Search finds Help pages, Help on the phone view, and the Maps tab shows when a new map pack is out
- Missing Spells has built-in spell locations, hides spells your server can't have yet, and lists new spells after leveling (also on the Tells overlay)
- Vendor prices only show merchants on your server; past fights keep the class a player had then
- The top shows "Watching Logs" and players today; the Server drop-down shows each server's players
- Fixed slowdowns and a crash while loading history

### 1.15.x
- Added a Help window with instructions for every page

### 1.14.x
- The app reads all your logs once, keeps every fight, and then only reads what's new; older fights are kept as summaries.
- Missing Spells shows known vendors and their median prices, from purchases and merchant windows.
- The bestiary is by zone, and the Drop Table has a new layout without junk or duplicate item names.
- Floating Combat Text overlays have settings for what they show.
- Tabs wrap to the window width, and panes keep their share of the space as the window resizes.
- Conqueror achievement mobs are always raid bosses, and a new raid boss's past kills count for the Server Class Ranking.
- Fixed freezes while past fights are rechecked, and manual drops sync failing with a large fight history.

### 1.13.x
- The Server Class Ranking can show all servers together, lists classes on the left with each one's top 10 and your rank, and sends raid boss kills from all your past logs.
- Settings, Sharing shows when shared data last synced, with a Sync now button you can use once a day.
- Shared data no longer downloads on open after a crash or forced close when no character was played.
- The Leveling tab shows your own XP per hour in each zone; the ✓ column is now named Verified.

### 1.12.x
- Shared data syncs when the app opens after you played, when you close it, and every 6 hours while you play.
- New Marked by column in the fight list: how many players ticked a mob as a raid boss. A boss two players ticked counts for the Server Class Ranking.
- The Server Class Ranking reads your old logs once for past expansions (fixed so it waits for the app to load its history), counts fights of 2 minutes or more, and keeps same-named bosses in different zones apart.
- The server boxes on each tab follow the top bar until you pick one.

### 1.11.x
- New Server Class Ranking tab under Raid: opt in to rank your own characters' boss SDPS against their class on your server for the current expansion.

### 1.10.x
- Shared drop lists now count raid loot handed out up to 30 minutes after the kill (the Soul Essence of Aten Ha Ra was missing).
- Another PC can send its logs live to the main PC, so DPS, triggers, timers, overlays and fights include its characters as if EverQuest ran there.
- Notifications have their own box under Alerts, and the DPS overlay always shows how far along a fight is.

### 1.9.x
- Plat Per Hour on Progress and the phone view: each zone's plat per hour outside raids, priced from merchant sales, with the best rate other players have seen.
- One Anonymous Sharing setting covers shared loot, exp, mob data, zone bonuses and the player count.
- The server picker shows how many players share on each server, and the Drop Table always combines all sources.

### 1.8.x
- Phone view: browse Live DPS and timers, Fights (with kill times), Raid, Loot, Characters (with AAs and discs) and Chat on your phone over home Wi-Fi.
- The parse shows everybody, with every player's class; **Auto-detect my group and raid** on Encounter DPS filters it and reloads every fight when changed.
- Joining a group fills in who is in it, and a restricted instance entered through the Agent of Change counts everyone seen there as the raid.
- Chat shows each message once, with every character that saw it.
- Levels only drop on "You LOST a level!", and /who titles at level 51+ set the class.
- Each tracked spell picks who it is timed on: My Characters, Group, Raid or OOG.
- CH chain cues can name the cleric and work in any channel.
- Overwatch buttons on hotbar 6, a bonus zone pop-up at login, Gate collapse and Feign Death failure rates by persona, and coin from trades, corpses and splits.

### 1.7.x
- Import triggers from GINA, EQLogParser and NAG, share keys too, keeping nearly every setting.
- Triggers get warnings, end alerts, early end, repeats, notes, conditions, counters, variables and clipboard copy; raid timers get an adjustable warning.
- Right-click an overlay alert or bar to dismiss or snooze it, and Undo after removing triggers.
- Buffs cast on players you don't monitor no longer get timers unless you choose.

### 1.6.x
- Epic tab in the Profile window: every class's epic steps, where each item drops, a Pre-farm list, and ticks from your loot and inventory.
- The level and raid DPS graphs have their own Graphs tab.

### 1.5.x
- Favors of Fortune and its zones are known to Maps, Leveling and TLP.
- Class Rank on the Discord fight picture, which shows up to 72 players as sharp as the upload limit allows.
- Buff bars: groupmates get bars, bars stay up while idle, and strangers no longer get them from others' casts.
- The TLP tab uses your /calendar unlock dates, and a guild dump updates guild, level and class at once.
- A nearby player's DoT no longer counts as your combat, and the taskbar icon brings the app back from the tray.

### 1.4.x
- Smoother, more resizable panes, and buttons for things the app does on its own are gone.
- Double-click a character to open its profile; Settings shows how much room your logs take.
- The DPS overlay's mob HP bar shows HP % and time left; loot unlock bars name the mob.
- Drop Table lists servers like the phone page, the Guild tab picks a guild, Attendance remembers its timeframe and server names are capitalized.

### 1.3.x
- Profile window: a Played tab lists the days each character played, with a time-of-day bar.
- Profile window: an Epic tab with each class's epic quests (1.0 to 2.0), the mobs and zones each item drops from, and a Pre-farm list of the drops each stage needs, and ticks from your loot and inventory (having the epic ticks its whole stage).
- Characters tab: Same As links a renamed log to its real character; duplicate logs are marked and can be sent to the Recycle Bin.
- Duplicate lines found in more than one log are counted once, with a note on the Drops tab.
- The bar at the top shows progress and time left whenever logs are read.

### 1.2.x
- A loading bar shows how far the reload of your logs has got.
- CH chain settings: type how your guild calls the first cleric, letter calls work, and pick which channels count.
- Loot Log drop rates with the best mobs to farm, your share of shared drops, a Norrath Clock overlay and Keep logs small.
- Shared data uploads once a day, merges every 6 hours and leaves out players and pets.

### 1.1.x
- The fight list keeps everything within Historical Days to Load, and reading old logs waits while you fight.
- Add logs folder… watches another install's logs, and archived logs are read once for drops.
- Shared data leaves out duel kills, and servers with normal loot are pooled as "All others".

### 1.0.x
- The first releases: triggers, timers, DPS, Mob History, loot, attendance, money, sync, backups, overlay layouts, and character data from `/outputfile`.
- Overlays that follow who is logged in and fade out of combat, your own overlays, and installing updates from inside the app.
- A profile window per character with inventory, bank, class personas, focus effects, faction, AAs, played time and graphs.
- Encounter DPS from all active logs: combined parses, a fight graph with deaths, casts and damage taken, tanking, Lost Control and personal bests.
- The Discord picture and automatic posts when a raid boss dies, with webhooks, raid keys, posted loot and unlooted item alerts.
- Leveling, Resource Hunter, TLP, Experience, Session, Spell Stats and Achievements tabs, with leveling and mob stats shared between players.
- Drop Table, Server First and the phone page for shared drops, pooled across servers with normal loot.
- Chat, Tells and Guild tabs, Log Search and Ctrl+F, DZ timers, and alerts for resists, mez breaks, stuns, food and more.
- A Community tab with how many players use EQ Overwatch and the data everyone has shared, per server.
- Maps with the Overwatch map pack and Possible Locations.
- A Windows installer, welcome window, tray icon, compact mode and a split Settings tab.

## Building from source

Requires the .NET 8 SDK. The app itself is Windows-only (WPF); the core library and its tests run anywhere.

```powershell
dotnet test tests/EQOverwatch.Core.Tests     # any OS
dotnet test                                  # whole solution, Windows
dotnet run --project src/EQOverwatch.App     # Windows
```

- `src/EQOverwatch.Core`: the engine (log reading, triggers, timers, DPS, sharing).
- `src/EQOverwatch.App`: the WPF app (view models, overlays, themes).
- `tests/`: unit tests for both.

See `RELEASING.md` for how a version is published.
