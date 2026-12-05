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
- Live DPS meter from all your characters' logs (your group and raid only), combined parses of fights you pick, a fight graph, tanking, healing, deaths, spell casts and boss abilities.
- One-click Discord picture of any fight, or automatic posts when a boss dies.
- Mob History with kill times, mob levels and resists shared by the raid.
- Loot, money and raid attendance tracking.

**Leveling and TLP servers**
- Leveling: the best zones for your level from your logs and other players', with XP, AA and plat per hour.
- Plat Per Hour: the zones that earn the most outside raids, counting group splits for the whole group and loot you sold, next to the best rate other players have seen.
- Resource Hunter: every zone's bonus today, its history and how big the bonus is, shared between players.
- TLP: each server's rules, unlock dates, level caps and server bonuses, with reminders before an unlock. Dates you export with /calendar in game are used too.
- Experience and AA per hour of active play, Legacy bonus, challenge achievements and learned AAs per character.

**Your characters**
- Inventory, worn gear, spellbook and missing spells for every character and class persona.
- Skills with their caps, tradeskill success rates and faction for each character, and the days and hours each one played.
- Gate collapse and Feign Death failure rates, coin from trades, and in-game data buttons on hotbar 6.
- Duplicate logs are spotted and can be deleted; a log under another name can be linked to the character it really is.
- Drop Table: drop rates by mob and item for each server, pooled with other players and with servers whose loot is normal (EverQuest live and TLP servers only).
- Phone page: look up shared drops, mobs and Server First, and the items on your own characters, from your phone.
- Phone view: browse Live DPS and timers, Fights, Raid, Loot, Characters and Chat (with log search) on your phone over your home Wi-Fi.
- Unanswered tells and DZ timers across all your characters, and a search of every character's chat history.
- Maps: the Overwatch map pack, your own labels on the in-game maps, and where each zone's mobs can spawn.

**Built for boxers**
- Movable overlays that only show for characters who are logged in, plus overlays of your own; minimize or close any of them.
- Sync between several PCs, backups, and saved overlay layouts.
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
downloads it, checks it and restarts the app; your settings are kept. Uninstall from Windows' Installed apps.

**Player count:** once a day the app sends a random id, its version number and the names of the servers you played on, so we know
how many people use it and on which servers (shown at the top of the app and on the TLP tab). No character names and no IP addresses
are kept. Untick **Count me in the anonymous player count** on Settings to stop it.

## Tips

- Run `/who all` to fill in classes and levels; target a pet and type `/pet leader` to count its damage with its owner.
- Run `/outputfile inventory`, `spellbook` and `missingspells` in game to fill in character data. Right-click a character's profile
  window and pick **Add Overwatch Data socials** (while that character is logged out) to get two socials that run them all.
- To post raid kills and loot to your Discord, paste a channel webhook on Settings, then say its raid key in /rsay.
- To search items on your phone, scan the QR code on Settings, Sharing. It searches everyone's shared drops; tick **Search my items
  from my phone** to search your own characters' items too (only your private link can see them).
- To browse the app on your phone, tick **Phone view on my home Wi-Fi** on Settings, Sharing and scan its code with a phone on the
  same Wi-Fi. It is read-only and nothing is uploaded; Windows may ask once to allow EQ Overwatch on private networks.

## Changelog

### 1.9.1
- Plat Per Hour prices loot from each server's own merchant sales and reads merchant quotes, so one odd sale no longer inflates a zone.

### 1.9.0
- New Plat Per Hour on Progress and in the phone view's Loot tab: each zone's plat per hour outside raids, with the best rate other players have seen.

### 1.8.9
- Chat shows each message once, with every character that saw it, in the app and on the phone.
- Levels no longer drop to an old ding or /who when logs are reloaded; only "You LOST a level!" lowers one.
- Changing Auto-detect stops a load that is running and starts a new one.
- Phone view: kill times on Fights, AAs and discs on character pages, character chips on Live and Chat, and a Wi-Fi and firewall tip until a phone connects.

### 1.8.8
- The parse shows everybody again. **Auto-detect my group and raid** on Encounter DPS (off to start) filters it, and changing it reloads every fight.
- Entering a restricted instance through the Agent of Change counts everyone seen there, pets included, as the raid until you leave it or camp out.

### 1.8.7
- Phone view: tick it on Settings, Sharing and scan the code to browse Live DPS and timers, Fights, Raid, Loot, Characters and Chat on your phone over home Wi-Fi.

### 1.8.6
- The parse shows every player's class again: the known-player list has no size limit, and players unseen for 60 days are dropped (never your own characters).
- /who lines with level 51+ titles ("Illusionist (Enchanter)") now set the class.

### 1.8.5
- CH chain cues can name the cleric ("Grumpie GO NOW!"), and chains in auction, guild and other channels now work.

### 1.8.4
- Joining a group last now fills in who is in it, so the parse and Group spell timers include them.

### 1.8.3
- Each tracked spell picks who it is timed on: My Characters, Group, Raid or OOG; extra characters can be marked OOG.
- The server picker on the Characters tab shows server names.

### 1.8.2
- Feign Death failures count under the class that has it.

### 1.8.1
- Gate and Feign Death numbers follow the persona you are on, including the spell versions.

### 1.8.0
- Characters tab checks each character's Overwatch buttons on hotbar 6 and adds missing ones.
- A pop-up at login lists today's bonus zones that fit the character.
- Gate collapse rates per character and per server, and Feign Death failures by skill.
- Coin from trades, corpses and splits on the Loot Log.

### 1.7.4
- Players moved out of your group inside a raid stay in the DPS parse until they leave the raid.

### 1.7.3
- The DPS parse leaves out players who aren't in your group or raid (a setting under Players & Pets).
- Buffs you cast on players you don't monitor no longer get timers, unless you tick the new setting.

### 1.7.2
- Right-click an overlay alert or bar to dismiss it or snooze its trigger (hold Ctrl on a locked overlay).
- Undo after removing triggers; pick several with Ctrl or Shift to remove them together.
- Triggers can wait for an earlier line, check numbers and variables, count up, copy to the clipboard and more.
- GINA, EQLogParser and NAG imports now keep nearly every setting.

### 1.7.1
- Custom triggers get timer warnings, end alerts, early end, repeats and notes.
- Raid timers get an adjustable warning time.

### 1.7.0
- Import triggers from GINA, EQLogParser and NAG, including their share keys posted in chat.

### 1.6.1
- Profile window: the level and raid DPS graphs moved to their own Graphs tab; the Epic tab gets a Pre-farm list of the drops each stage needs, and having an epic ticks its whole stage.

### 1.6.0
- New Epic tab in the Profile window: every class's 1.0, 1.5 pre-quest, 1.5 and 2.0 steps, with where each item drops; steps tick when you loot the item or have it in your inventory.

### 1.5.9
- The Discord fight picture has a Class Rank column.
- A guild dump updates the Characters tab's guild, level and class right away, for every guild you dump.

### 1.5.8
- Class Rank compares SDPS, the same way the shared fights are measured.

### 1.5.7
- Buff bars no longer appear for strangers when someone else casts nearby; other bards' songs show only with "Show songs from all bards" on.

### 1.5.6
- The TLP tab uses the unlock dates from your in-game /calendar exports.

### 1.5.5
- A nearby player's disease or poison ticking no longer counts as you being in combat.

### 1.5.4
- Class Rank shows #1 to #10 when a fight is among the 10 best of its class on that boss on your server.

### 1.5.3
- Choose how many players the Discord fight picture shows (up to 72) on Settings, Sharing.
- The Discord fight picture is as sharp as Discord's upload limit allows.

### 1.5.2
- Buffs you cast on a groupmate get a bar, even if they are not on your character list.
- Buff bars and overlays stay up while a character stands idle; they hide when it camps out.

### 1.5.1
- Clicking a pinned taskbar icon or shortcut brings EQ Overwatch back from the tray.

### 1.5.0
- Favors of Fortune: the new expansion and its six zones are known to Maps, Leveling and TLP.

### 1.4.3
- Dividers and scroll bars drag smoothly; more panes can be resized (Characters, Graph, Attendance, Resource Hunter, Spell Stats, Maps).
- Drop Table lists servers like the phone page: All others, then each server with its own loot rules.
- Server names are capitalized everywhere.
- Buttons for things the app already does on its own are gone; new files, map changes and new characters are picked up automatically.
- Guild tab: pick which guild to look at.
- Attendance: the timeframe sits in the Attendance pane and is remembered.
- Experience by mob follows the Server box and counts class personas at their own level.

### 1.4.2
- The DPS overlay's mob HP bar is a thick red bar with the HP % and time left inside it; its color is in the Colors window.
- Loot unlock bars name the mob.

### 1.4.1
- Delete file works on a duplicate log the app is reading.

### 1.4.0
- Double-click a character on the Characters tab to open its profile.
- Settings shows how much room your logs take and the five biggest, with Open folder and Show in folder.
- Same As shows its link again after the app restarts.

### 1.3.0
- Profile window: a Played tab lists the days each character played, with a time-of-day bar.
- Profile window: an Epic tab with each class's epic quests (1.0 to 2.0), the mobs and zones each item drops from, and a Pre-farm list of the drops each stage needs, and ticks from your loot and inventory (having the epic ticks its whole stage).
- Characters tab: Same As links a renamed log to its real character; duplicate logs are marked and can be sent to the Recycle Bin.
- Duplicate lines found in more than one log are counted once, with a note on the Drops tab.
- The bar at the top shows progress and time left whenever logs are read.

### 1.2.5
- Players and pets no longer show up as mobs; your logs are read again once and your shared drops are replaced.

### 1.2.4
- The app looks for new shared drops every 6 hours.
- Players on an unsupported server are told their server isn't supported for shared data.

### 1.2.3b
- Phone page: mobs are listed A to Z.
- Shared drops merge every 6 hours instead of once a day.

### 1.2.3
- Shared drops, leveling and mob stats upload once per calendar day (Pacific time): again just after midnight if the app is open.

### 1.2.2b
- The background reload of your logs starts once the app has finished opening.

### 1.2.2
- CH chain: pick which chat channels calls count in (Raid, Group, Guild, Auction, OOC, Shout, Say, and the channels you've joined).

### 1.2.1
- CH chain settings are simpler: type how your guild calls the first cleric (1-1-1, 111, A-A-A or AAA), see what your position listens for, and try a raid line. Letter calls work now.

### 1.2.0
- A loading bar at the top shows how far the reload of your logs has got (amber while it waits for a fight), and what it added when done.
- Overlay lock and Test overlays moved to Settings, Overlays.
- Loot Log shows each item's drop rate; right-click an item for the best mobs to farm it.
- Settings, Sharing shows your share of the server's shared drops.
- Norrath Clock overlay: the in-game time and day or night (type /time once to set it).
- Keep logs small (Settings, General): once a month, log lines older than 30 days move to an Archive folder.

### 1.1.2
- No more 500-fight limit: the fight list keeps everything within Historical Days to Load.
- Every start, and Reload All Logs, reads that window again for fights, loot, drops, experience, progress and players; logs not written to within it are skipped.
- Reading old logs waits while you're fighting, so overlays, DPS and triggers always come first.

### 1.1.1b
- Phone page: servers with normal loot are pooled as one "All others" listing; servers with special loot rules stay on their own.

### 1.1.1
- Characters tab: Add logs folder… watches every log in another EverQuest install's Logs folder.
- Archived logs in an Archive folder next to your logs are read once for drops, and older drops from newly read logs are shared in your next upload.

### 1.1.0
- Shared data: players and pets killed in duels or fights are taken out of the shared drop table, and kills logged with no zone go under the mob's usual zone.
- The top of the app now reads "Shared data:" before the kill, drop and item counts.

### 1.0.136
- The top of the app shows the shared drop table's kills, drops and items next to the player count.
- Phone page: one card per item with its best mobs, zone names merged, and only finished searches kept as recent.

### 1.0.135
- Phone page: server stats, mob search with drop rates and mob stats, zone browsing, today's zone bonuses, raid firsts, recent searches and add-to-home-screen.
- Players list has a Guild column (search matches guilds too); hovering a player's name in fight and loot tables shows their level, class and guild.

### 1.0.134
- Shared drops come only from EverQuest live and TLP servers; Test, Beta and other games' servers keep theirs private.

### 1.0.133
- Phone item search: scan the code on Settings, Sharing to search shared drops on your phone, and optionally your own characters' items.

### 1.0.132
- Possible Locations adds a Named column you can tick, con-colored levels, placeholders, spawn chance and a Show all on map button. Ctrl+F also finds the zones mobs spawn in.

### 1.0.131
- Maps has a new Possible Locations tab: mob spawn spots for each zone, with Copy /waypoint, Show on map and a Verified check you can tick.

### 1.0.130
- Overlays stay on top when you switch between EverQuest windows.

### 1.0.129
- Long alert banners on the floating text overlay now shrink to fit instead of being cut off.

### 1.0.128

- The character profile has a Graphs tab with level history and raid boss DPS by week for the last 12 weeks.
- Stun and lost control (charm, fear, mind control) alerts flash in the overlay you pick.
- Damage Taken has a Lost Control list: each charm or fear on your characters, with spell, caster and length.
- Food and drink alert; the range alert also catches "You can't hit them from here."

### 1.0.127

- Raid boss mob cards list the boss's spells with their resist type, resist adjustment and shortest time between casts.
- Raid bosses are grouped under the zone they were really fought in.

### 1.0.126

- Layout is even further customizable.

### 1.0.125

- Fixed minor layout issues.

### 1.0.124

- The encounter list's filter is on two lines, so its Reset button is no longer cut off.

### 1.0.123

- First run: overlays no longer cover the welcome window. It picks which overlays to show, stays on top, can be dragged, and finds EverQuest in more places (including a running game).

### 1.0.122

- The Discord picture is 16:9, and its DPS, Healing and Tanking tables each show the top 25 players, or up to 72 (Settings, Sharing). It is drawn at up to 4x resolution while staying under Discord's upload limit.

### 1.0.121

- Mob HP and regen estimates use the kills with the most damage (the top 5 or the top half).

### 1.0.120

- Reload buff bars (Triggers › Spells) starts the buff and debuff bars again from the last 3 hours of your logs; it also runs once after each update.

### 1.0.119

- Every raid boss fight stays in the encounter list, plus the newest 500 other fights; the first start reads all logs once to rebuild it.
- Buff bars show only the character, buff and time left.

### 1.0.118

- Raid triggers are grouped by expansion and zone, with on/off for each group.
- Buffs your characters cast keep their focus and AA bonuses when another of your boxes sees them land.

### 1.0.117

- Loot lists linked from the loot window ("Item | Item | Item") are read from raid chat.
- Class and level from guild and raid roster dumps fill the Class column and overlay labels.

### 1.0.116

- Settings split into General, Overlays, Alerts and Sharing; Default Caster Level removed (your highest character's level is used).
- Raid boss kill posts are the parse picture alone; raid keys expire on raid changes, logins, quiet logs and after 6 hours without a boss kill.
- Loot unlock timer after raid boss kills, unlooted items on the Tells overlay, a Posted Loot tab, an Unlooted item box alert and saving kill pictures.

### 1.0.115

- Encounter list shows Raid Boss, Name, Zone and Kill Time; the Raid Boss tick covers every fight of that mob and ticks itself on the server's kill announcement.
- Discord webhooks on Settings for raid boss kills, posted loot and unlooted items, each with its own raid key and Share automatically; say the key in /rsay and the raid's Overwatch players send to it.
- Send to Discord buttons on Encounter DPS and Loot.

### 1.0.114

- Fixed a crash when floating combat text merged several hits into one number.

### 1.0.113

- Mob Card shows regen and HP again and counts the kills once; the kill-time estimate stays on the DPS overlay.
- The Experience tab scrolls.

### 1.0.112

- "Add Overwatch Data socials" on the profile window's right-click menu.
- Ding history under the playtime chart.
- Mob Card: last killed and kill count, and "Max hit".

### 1.0.111

- Players today at the top of the app, and players per server on the TLP tab.
- Guild tab, a playtime chart on Experience, and Ctrl+F finds spells and zones.
- A compact Discord picture, a "Problems lately" list on Settings and a copy button after an error.
- Faster start, fewer settings writes, and a damaged settings file is restored from the last good copy.

### 1.0.101 to 1.0.110

- Windows installer, welcome window, dark window tops and minimize to the tray.
- Focus Effects filled in from your items, with a focus picker per type.
- Encounter DPS: combined parses of picked fights, date and mob filters, new healing columns and sorts that stay put.
- DZ timers on the Tells overlay, Ctrl+F search, trigger folders and retired characters.
- Compact mode and interface size, releases posted to Discord.











### 1.0.91 to 1.0.100

- TLP tab with each server's rules, unlock schedule and bonuses, unlock reminders and challenge achievements per character.
- Resource Hunter tab: tables by bonus, zone history, daily bonus sizes shared between players, alerts and a Discord picture.
- AAs tab per character, and learned AAs lengthen your timers.
- Your own overlays, and minimize or close any overlay.
- Drop Table pooled across servers with normal loot; Experience rates by active play time.
- Fight graph: boss health estimate, burns, a replay slider and a damage-taken line per character with heal marks.
- Tabs grouped under Loot, Raid, Progress and Logs.

### 1.0.81 to 1.0.90

- Tabs that stay put, a Triggers group, and an Install/Update Overwatch Maps button that protects maps you edited.
- Fight graph death lines, boss cast ticks and a damage-taken graph; Damage Taken gets Last 20 Seconds and Tank Timeline.
- Loot filed under the right server, without doubles; stacks and left-on-corpse items counted.
- Personal best DPS notices, rolls and linkdead on the Tells overlay, follow and pet buff alerts.

### 1.0.71 to 1.0.80

- Leveling tab: best zones per 5-level band, AA mode, time to level and plat/hour, shared anonymously.
- Server First, class benchmarks, shared mob stats (regen, HP, levels, resists) and floating combat text.
- Chat tab, account names, tell notifications and level history.

### 1.0.61 to 1.0.70

- DPS from all active logs; fights against several mobs count as one.
- Mob Card overlay, Session, Spell Stats and Achievements tabs, and alerts for resists, blocked buffs and broken mez or root.
- Faction standings, guild ranks, raid groups, played time, week view and learned boss timers.

### 1.0.51 to 1.0.60

- Class personas with their own skills, faction, spellbook and focus effects.
- A profile window per character with an in-game style inventory, bank and shared bank.
- Tells tab and overlay, Drop Table, Experience, Log Search and Maps tabs.

### 1.0.41 to 1.0.50

- Overlays that follow who is logged in and fade out of combat; DPS graph and the Discord picture redesign.
- Install update from inside the app, Discord auto-post when a boss dies, and buff bars that survive restarts.

### 1.0.1 to 1.0.40

- Triggers, timers, DPS, Mob History, loot, attendance, money, sync, backups and overlay layouts.
- Character data from `/outputfile`, Players & Pets, Spell Casts and tells read aloud.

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
