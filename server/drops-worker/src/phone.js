// The phone page (GET /items): search everyone's shared drops and mobs, Server First, and your own characters' items with the private
// link from the app.
// The link carries the server and the phone key after "#", so neither is sent to the worker with the page request; the key is kept
// in this phone's browser and taken off the address bar.
export const PHONE_PAGE = `<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="theme-color" content="#1f6feb">
<link rel="manifest" href="/items/manifest.json">
<link rel="icon" href="/items/icon.png">
<link rel="apple-touch-icon" href="/items/icon.png">
<meta name="apple-mobile-web-app-capable" content="yes">
<title>EQ Overwatch Items</title>
<style>
*{box-sizing:border-box}
body{margin:0;background:#16181d;color:#e6e6e6;font:15px/1.35 -apple-system,Segoe UI,Roboto,sans-serif}
#top{position:sticky;top:0;z-index:2}
header{background:#1f6feb;padding:12px 14px 9px;display:flex;justify-content:space-between;align-items:flex-end;gap:8px}
h1{margin:0;font-size:18px;font-weight:600;white-space:nowrap}
#sub{font-size:12px;opacity:.95;margin-top:3px;white-space:nowrap}
#stats{text-align:right;font-size:11.5px;line-height:1.4;color:#dfe9ff}
#stats b{color:#fff}
#stats i{font-style:normal;color:#c3d5ff}
#bonus{background:#173a70;color:#dbe6ff;font-size:12px;padding:5px 14px;cursor:pointer}
#bonus u{white-space:nowrap}
#share{background:none;border:1px solid rgba(255,255,255,.7);color:#fff;border-radius:12px;font-size:12px;padding:2px 10px;margin-bottom:4px}
.days{display:grid;grid-template-columns:repeat(30,1fr);gap:2px;margin-top:6px}
.days i{height:14px;border-radius:2px;background:#2a2e37}
.hd{margin:12px 14px 0;font-weight:600}
select{background:#1f6feb;color:#fff;border:1px solid rgba(255,255,255,.6);border-radius:6px;font-size:12px;padding:1px 4px;margin-left:4px;max-width:150px}
nav{display:flex;background:#1d2027}
nav button{flex:1 1 auto;background:none;border:0;color:#9aa4ad;padding:11px 4px;font-size:13.5px;white-space:nowrap;border-bottom:3px solid transparent}
nav button.on{color:#fff;border-bottom-color:#1f6feb}
#bar{display:flex;gap:8px;margin:12px 12px 0}
#zone{display:none;margin:0;background:#262a33;border:0;border-radius:10px;font-size:14px;padding:0 6px;max-width:42%}
#q{flex:1;min-width:0;padding:12px;border-radius:10px;border:0;background:#262a33;color:#fff;font-size:16px}
#chips{margin:8px 12px 0;display:flex;flex-wrap:wrap;gap:6px}
#chips button{background:#262a33;color:#cfd6dd;border:0;border-radius:14px;padding:4px 11px;font-size:13px}
.card{margin:8px 12px;padding:10px 12px;background:#20232b;border-radius:10px}
.card b{display:block;font-size:15px;color:#fff;padding-right:52px}
.tap{cursor:pointer}
.g{color:#8b949e;font-size:12.5px}
.r{float:right;color:#3fb950;font-weight:600}
.row{display:flex;justify-content:space-between;gap:10px;padding:5px 0;border-top:1px solid #2a2e37}
.row:first-of-type{border-top:0}
.row span:last-child{color:#c9d1d9;white-space:nowrap}
.row em{font-style:normal;color:#8b949e}
.card .row{font-size:13.5px}
.note{margin:14px 16px;color:#8b949e;font-size:13px}
.warn{color:#d29922}
.back{display:inline-block;margin:10px 12px 0;color:#58a6ff;font-size:14px;cursor:pointer}
a{color:#58a6ff}
</style></head><body>
<div id="top">
<header><div><h1>EQ Overwatch Items</h1><div id="sub"></div></div><div style="text-align:right"><button id="share">Share</button><div id="stats"></div></div></header>
<div id="bonus" hidden></div>
<nav><button id="tDrops" class="on">Drops</button><button id="tMobs">Mobs</button><button id="tRaids">Raids</button><button id="tRank">Ranking</button><button id="tComm">Community</button><button id="tMine">My Characters</button></nav>
</div>
<div id="bar"><select id="zone"></select><input id="q" type="search" placeholder="Search item names" autocomplete="off" autocapitalize="none" spellcheck="false"></div>
<div id="chips"></div>
<div id="list"></div>
<div id="note" class="note"></div>
<script>
(function () {
  var store = window.localStorage;
  var hash = new URLSearchParams(location.hash.slice(1));
  if (hash.get("k")) store.setItem("eqoPhoneKey", hash.get("k"));
  if (hash.get("s")) store.setItem("eqoServer", hash.get("s").toLowerCase());
  if (location.hash) history.replaceState(null, "", location.pathname);

  var key = store.getItem("eqoPhoneKey") || "";
  var server = store.getItem("eqoServer") || "";
  var SPECIAL = ["fangbreaker", "frostreaver", "lethar", "mischief", "oakwynd", "teek", "vaniki"];
  if (server && server !== "others" && SPECIAL.indexOf(server) < 0) server = "others"; // pooled with every normal-loot server
  var pooled = [];
  var tab = "drops", mine = null, mineError = "", timer = 0, asked = 0, mob = null, zonesFor = "", servers = null;
  var q = document.getElementById("q"), list = document.getElementById("list"), note = document.getElementById("note");
  var sub = document.getElementById("sub"), stats = document.getElementById("stats"), bonus = document.getElementById("bonus");
  var zone = document.getElementById("zone"), chips = document.getElementById("chips"), bar = document.getElementById("bar");
  var TABS = { drops: "tDrops", mobs: "tMobs", raids: "tRaids", rank: "tRank", comm: "tComm", mine: "tMine" };
  var rankServers = null, rankServer = store.getItem("eqoRankServer") || "", rankX = 0, rankBy = "score";
  var raidX = Number(store.getItem("eqoRaidX") || 0) || 0;
  var EXP = ["Classic", "The Ruins of Kunark", "The Scars of Velious", "The Shadows of Luclin", "The Planes of Power", "The Legacy of Ykesha",
    "Lost Dungeons of Norrath", "Gates of Discord", "Omens of War", "Dragons of Norrath", "Depths of Darkhollow", "Prophecy of Ro",
    "The Serpent's Spine", "The Buried Sea", "Secrets of Faydwer", "Seeds of Destruction", "Underfoot", "House of Thule",
    "Veil of Alaris", "Rain of Fear", "Call of the Forsaken", "The Darkened Sea", "The Broken Mirror", "Empires of Kunark",
    "Ring of Scale", "The Burning Lands", "Torment of Velious", "Claws of Veeshan", "Terror of Luclin", "Night of Shadows",
    "Laurion's Song", "The Outer Brood", "Shattering of Ro", "Favors of Fortune"];
  function expName(x) { return EXP[x - 1] || ("Expansion " + x); }
  var BONUS = { experience: "XP", aa: "AA", loot: "loot", coin: "coin", rare: "rares", respawn: "respawn", skill: "skill-ups", faction: "faction" };
  var RESIST = ["", "Magic", "Fire", "Cold", "Poison", "Disease", "Chromatic", "Prismatic", "Physical", "Corruption"];

  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }
  function card(title, lines, right) {
    var c = el("div", "card");
    if (right) c.appendChild(el("span", "r", right));
    c.appendChild(el("b", null, title));
    lines.forEach(function (l) { if (l) c.appendChild(el("div", "g", l)); });
    return c;
  }
  function say(text, warn) { note.textContent = text; note.className = warn ? "note warn" : "note"; }
  function n(v) { return Number(v || 0).toLocaleString(); }
  function plural(v, one, many) { return n(v) + " " + (v === 1 ? one : many); }
  function title(s) { return s.charAt(0).toUpperCase() + s.slice(1); }
  function label(s) { return s === "others" ? "All others" : title(s); }
  function get(path) { return fetch(path).then(function (r) { return r.json(); }); }
  function when(unix) {
    var d = new Date(unix * 1000), today = new Date();
    if (d.toDateString() === today.toDateString()) return "today " + d.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
    return d.toLocaleDateString([], { month: "short", day: "numeric", year: d.getFullYear() === today.getFullYear() ? undefined : "numeric" });
  }

  function header() {
    sub.textContent = "";
    stats.textContent = "";
    if (tab === "rank") return rankHeader();
    if (tab === "comm") { bonus.hidden = true; sub.textContent = "Everyone using EQ Overwatch"; return; }
    if (tab === "mine") {
      bonus.hidden = true;
      sub.textContent = mine ? "Your characters · updated " + ago(mine.updated) : "Your characters";
      return;
    }
    sub.appendChild(document.createTextNode(tab === "raids" ? "Server First on" : "Shared drops on"));
    var pick = el("select");
    function fill() {
      var list = servers.slice();
      if (server && list.indexOf(server) < 0) list.unshift(server);
      if (!server && list.length) server = list[0];
      list.forEach(function (s) { var o = el("option", null, label(s)); o.value = s; pick.appendChild(o); });
      pick.value = server;
      serverInfo();
    }
    if (servers) fill(); else get("/v1/items?v=2").then(function (data) {
      // normal-loot servers only ever show as "All others", whatever an older cached list says
      var all = data.servers || [];
      pooled = data.pooled || all.filter(function (s) { return s !== "others" && SPECIAL.indexOf(s) < 0; });
      servers = (all.some(function (s) { return s === "others" || SPECIAL.indexOf(s) < 0; }) ? ["others"] : [])
        .concat(all.filter(function (s) { return SPECIAL.indexOf(s) >= 0; }));
      fill();
    }).catch(function () {});
    pick.onchange = function () { server = pick.value; store.setItem("eqoServer", server); mob = null; zonesFor = ""; serverInfo(); search(); };
    sub.appendChild(pick);
  }

  // The header stats and today's XP/AA zones at the server's level cap.
  function serverInfo() {
    if (!server) return;
    var asked = server;
    get("/v1/stats/" + encodeURIComponent(server)).then(function (s) {
      if (asked !== server || tab === "mine" || !s.k) return;
      stats.textContent = "";
      [[s.p, "player", s.k, "kill"], [s.d, "drop", s.i, "item"]].forEach(function (line) {
        var d = el("div");
        d.appendChild(el("b", null, n(line[0]))); d.appendChild(document.createTextNode(" " + line[1] + (line[0] === 1 ? "" : "s") + " · "));
        d.appendChild(el("b", null, n(line[2]))); d.appendChild(document.createTextNode(" " + line[3] + (line[2] === 1 ? "" : "s")));
        stats.appendChild(d);
      });
      if (server === "others" && pooled.length) stats.title = "Pooled: " + pooled.map(title).join(", ");
      if (s.u) stats.appendChild(el("i", null, "Updated " + when(s.u)));
    }).catch(function () {});
    if (server === "others") { bonus.hidden = true; return; } // zone bonuses are per server (Resource Hunter servers only)
    get("/v1/bonuses/" + encodeURIComponent(server) + "?top=1").then(function (b) {
      if (asked !== server || tab === "mine") return;
      var zones = (b.zones || []).map(function (z) { return z.z + " (" + (BONUS[z.b] || z.b) + ")"; });
      bonus.textContent = zones.length ? "Today's XP/AA zones: " + zones.join(", ") + " " : "Today's bonuses ";
      bonus.appendChild(el("u", null, "All bonuses \u203a"));
      bonus.hidden = false;
    }).catch(function () { bonus.hidden = true; });
  }

  function ago(unix) {
    var m = Math.max(0, Math.round((Date.now() / 1000 - unix) / 60));
    return m < 60 ? m + " min ago" : m < 2880 ? Math.round(m / 60) + " h ago" : Math.round(m / 1440) + " days ago";
  }

  // Recent searches: the last 5 per tab, kept on this phone only.
  function recent() { try { return JSON.parse(store.getItem("eqoRecent_" + tab) || "[]"); } catch (e) { return []; } }
  function remember(text) {
    var r = recent().filter(function (t) { return t.toLowerCase() !== text.toLowerCase(); });
    r.unshift(text);
    store.setItem("eqoRecent_" + tab, JSON.stringify(r.slice(0, 5)));
    showChips();
  }
  function showChips() {
    chips.textContent = "";
    if (tab === "raids" || tab === "rank" || tab === "comm" || tab === "bonus") return;
    recent().forEach(function (t) {
      var b = el("button", null, t);
      b.onclick = function () { q.value = t; mob = null; search(); };
      chips.appendChild(b);
    });
  }

  function search() {
    list.textContent = "";
    var text = q.value.trim();
    if (tab === "drops") return searchDrops(text);
    if (tab === "mobs") return mob ? showMob() : searchMobs(text);
    if (tab === "raids") return showRaids();
    if (tab === "rank") return showRanking();
    if (tab === "comm") return showCommunity();
    if (tab === "bonus") return showBonuses();
    return searchMine(text);
  }

  function rate(r) { return r.k > 0 ? Math.min(100, 100 * r.d / r.k) : 0; }
  function pct(v) { return (v >= 10 ? Math.round(v) : Math.round(v * 10) / 10) + "%"; }

  // One card per item: its totals, and its mobs by drop rate (the best 3, the rest behind "Show all").
  function itemCard(item, mobs) {
    // Mobs with at least 10 kills come first, so a lucky single kill doesn't top the list.
    function sure(r) { return r.k >= 10 ? 1 : 0; }
    mobs.sort(function (a, b) { return sure(b) - sure(a) || rate(b) - rate(a) || b.d - a.d; });
    var drops = 0, zones = {};
    mobs.forEach(function (r) { drops += r.d; zones[r.z] = 1; });
    var nz = Object.keys(zones).length, best = rate(mobs[0]);
    var c = card(item, [plural(drops, "drop", "drops") + " from " + plural(mobs.length, "mob", "mobs") + (nz > 1 ? " in " + nz + " zones" : "")],
      best > 0 ? (mobs.length > 1 ? "up to " : "") + pct(best) : "");
    var box = el("div");
    box.style.marginTop = "6px";
    function add(r) {
      var row = el("div", "row");
      var left = el("span", null, r.m + " ");
      left.appendChild(el("em", null, "\u00b7 " + (r.z || "Unknown zone")));
      row.appendChild(left);
      row.appendChild(el("span", null, r.k > 0 ? pct(rate(r)) : plural(r.d, "drop", "drops")));
      row.title = plural(r.d, "drop", "drops") + (r.k > 0 ? " in " + plural(r.k, "kill", "kills") : "");
      box.appendChild(row);
    }
    mobs.slice(0, 3).forEach(add);
    if (mobs.length > 3) {
      var all = el("span", "back", "Show all " + mobs.length + " mobs \u25be");
      all.style.margin = "4px 0 0";
      all.onclick = function () { all.remove(); mobs.slice(3).forEach(add); remember(q.value.trim()); };
      box.appendChild(all);
    }
    c.appendChild(box);
    return c;
  }

  // A search is kept as a recent one once typing stops for a moment (or a result is opened), so half-typed words are not saved.
  var rememberTimer = 0;
  function rememberLater(text) { clearTimeout(rememberTimer); rememberTimer = setTimeout(function () { if (q.value.trim() === text) remember(text); }, 1500); }

  function searchDrops(text) {
    if (!server) return say("Open the link from EQ Overwatch (Settings, Sharing) to pick your server.");
    loadZones();
    if (text.length < 2 && zone.value) return dropsInZone(zone.value);
    if (text.length < 2) return newThisWeek();
    var ticket = ++asked;
    say("Searching…");
    get("/v1/items/" + encodeURIComponent(server) + "?q=" + encodeURIComponent(text)).then(function (data) {
      if (ticket !== asked) return;
      var rows = data.rows || [], byItem = {}, order = [];
      if (zone.value) rows = rows.filter(function (r) { return r.z === zone.value; });
      rows.forEach(function (r) {
        if (!byItem[r.i]) { byItem[r.i] = []; order.push(r.i); }
        byItem[r.i].push(r);
      });
      var more = order.length > 50;
      order.slice(0, 50).forEach(function (item) { list.appendChild(itemCard(item, byItem[item])); });
      if (order.length) rememberLater(text);
      say(order.length ? (more ? "The first 50 items. Type more of the name." : "") : "No shared drops match \u201c" + text + "\u201d yet.");
    }).catch(function () { if (ticket === asked) say("Couldn't reach EQ Overwatch. Check your connection.", true); });
  }

  // Every item that drops in a zone, best drop rate first.
  function dropsInZone(z) {
    var ticket = ++asked;
    say("Loading…");
    get("/v1/zonedrops/" + encodeURIComponent(server) + "?z=" + encodeURIComponent(z)).then(function (data) {
      if (ticket !== asked) return;
      var byItem = {}, order = [];
      (data.rows || []).forEach(function (r) { if (!byItem[r.i]) { byItem[r.i] = []; order.push(r.i); } byItem[r.i].push(r); });
      order.sort(function (a, b) { return a.localeCompare(b, undefined, { sensitivity: "base" }); });
      order.forEach(function (item) { list.appendChild(itemCard(item, byItem[item])); });
      say(order.length ? plural(order.length, "item", "items") + " shared from " + z + ", A to Z." : "No shared drops from " + z + " yet.");
    }).catch(function () { if (ticket === asked) say("Couldn't reach EQ Overwatch. Check your connection.", true); });
  }

  // Items first dropped on this server in the last 7 days.
  function newThisWeek() {
    var ticket = ++asked;
    say("Type two or more letters of an item name, or pick a zone. Shows which mobs dropped it in everyone's shared drops.");
    get("/v1/newitems/" + encodeURIComponent(server)).then(function (data) {
      if (ticket !== asked || !(data.rows || []).length) return;
      list.appendChild(el("div", "hd", "New this week"));
      data.rows.forEach(function (r) {
        var c = card(r.i, ["first seen " + when(r.t) + " \u00b7 " + (r.z || "Unknown zone") + (r.m ? " \u00b7 " + r.m : "")]);
        c.className = "card tap";
        c.onclick = function () { q.value = r.i; zone.value = ""; search(); };
        list.appendChild(c);
      });
    }).catch(function () {});
  }

  // Today's zone bonuses on this server; tap one for its last 30 days.
  var KIND = { experience: "#3fb950", aa: "#a371f7", loot: "#e3b341", rare: "#f0883e", coin: "#d29922", respawn: "#58a6ff", skill: "#8b949e", faction: "#db61a2" };
  function showBonuses() {
    if (!server || server === "others") return say("Zone bonuses are only on servers with Resource Hunter rules.");
    var ticket = ++asked;
    say("Loading…");
    get("/v1/bonuses/" + encodeURIComponent(server) + "?all=1").then(function (data) {
      if (ticket !== asked) return;
      var zones = data.zones || [];
      list.appendChild(el("div", "hd", "Today's bonuses"));
      zones.forEach(function (z) {
        var c = card(z.z, [(BONUS[z.b] || z.b) + (z.lo ? " \u00b7 levels " + z.lo + (z.hi > z.lo ? "\u2013" + z.hi : "") : "") + " \u00b7 tap for history"]);
        c.className = "card tap";
        c.firstChild.style.color = KIND[z.b] || "#fff";
        c.onclick = function () { if (c.dataset.open) return; c.dataset.open = "1"; bonusHistory(c, z.z); };
        list.appendChild(c);
      });
      say(zones.length ? "From players' reports and the server's bonus list." : "No bonuses known for today yet.");
    }).catch(function () { if (ticket === asked) say("Couldn't reach EQ Overwatch. Check your connection.", true); });
  }
  function bonusHistory(c, z) {
    var wait = el("div", "g", "Loading history…"); c.appendChild(wait);
    get("/v1/bonuses/" + encodeURIComponent(server) + "?zone=" + encodeURIComponent(z)).then(function (h) {
      wait.remove();
      var byDay = {}, counts = {};
      (h.days || []).forEach(function (d) { byDay[d.d] = d; counts[d.b] = (counts[d.b] || 0) + 1; });
      var strip = el("div", "days");
      for (var i = 29; i >= 0; i--) {
        var t = new Date(Date.now() - i * 86400000), key = t.toLocaleDateString("en-CA", { timeZone: "America/Los_Angeles" }), d = byDay[key], cell = el("i");
        if (d) { cell.style.background = KIND[d.b] || "#58a6ff"; cell.title = key + ": " + (BONUS[d.b] || d.b) + (d.m ? " +" + Math.round(d.m) + "%" : ""); }
        strip.appendChild(cell);
      }
      c.appendChild(strip);
      var total = (h.days || []).length;
      var ends = el("div", "g"); ends.style.cssText = "display:flex;justify-content:space-between";
      ends.appendChild(el("span", null, "30 days ago")); ends.appendChild(el("span", null, "today")); c.appendChild(ends);
      c.appendChild(el("div", "g", total ? plural(total, "bonus day", "bonus days") + ": " + Object.keys(counts).map(function (b) { return n(counts[b]) + " " + (BONUS[b] || b); }).join(", ")
        : "No other bonus days recorded yet. History builds up day by day."));
    }).catch(function () { wait.textContent = "Couldn't load the history."; });
  }

  function loadZones() {
    if (zonesFor === server) return;
    zonesFor = server;
    zone.textContent = "";
    var all = el("option", null, "All zones"); all.value = ""; zone.appendChild(all);
    get("/v1/zones/" + encodeURIComponent(server)).then(function (data) {
      (data.zones || []).forEach(function (z) { var o = el("option", null, z.z); o.value = z.z; zone.appendChild(o); });
    }).catch(function () {});
  }

  function searchMobs(text) {
    if (!server) return say("Open the link from EQ Overwatch (Settings, Sharing) to pick your server.");
    loadZones();
    if (text.length < 2 && !zone.value) return say("Type two or more letters of a mob's name, or pick a zone. Tap a mob to see what it drops.");
    var ticket = ++asked;
    say("Searching…");
    get("/v1/mobsearch/" + encodeURIComponent(server) + "?q=" + encodeURIComponent(text) + "&z=" + encodeURIComponent(zone.value)).then(function (data) {
      if (ticket !== asked) return;
      var rows = data.rows || [];
      rows.forEach(function (r) {
        var c = card(r.m, [(r.z || "Unknown zone") + " · " + plural(r.k, "kill", "kills")]);
        c.className = "card tap";
        c.onclick = function () { mob = r; clearTimeout(rememberTimer); if (text.length >= 2) remember(text); search(); };
        list.appendChild(c);
      });
      say(rows.length ? "" : "No shared kills match \\u201c" + text + "\\u201d yet.");
    }).catch(function () { if (ticket === asked) say("Couldn't reach EQ Overwatch. Check your connection.", true); });
  }

  function showMob() {
    var back = el("span", "back", "\\u2039 Back to mobs");
    back.onclick = function () { mob = null; search(); };
    list.appendChild(back);
    var ticket = ++asked;
    say("Loading…");
    get("/v1/mobdrops/" + encodeURIComponent(server) + "?m=" + encodeURIComponent(mob.m) + "&z=" + encodeURIComponent(mob.z)).then(function (d) {
      if (ticket !== asked) return;
      var facts = [];
      if (d.lo) facts.push("Level " + (d.hi > d.lo ? d.lo + "\\u2013" + d.hi : d.lo));
      if (d.hp) facts.push(n(d.hp) + " HP");
      if (d.hp) facts.push("regen " + d.r + "/s");
      var res = (d.resists || []).filter(function (r) { return r.l + r.x >= 5 && RESIST[r.t]; })
        .map(function (r) { return RESIST[r.t] + " " + Math.round(100 * r.x / (r.l + r.x)) + "%"; });
      var c = card(mob.m, [(mob.z || "Unknown zone") + " · " + plural(d.k, "kill", "kills"), facts.join(" · "), res.length ? "Resisted: " + res.join(", ") : ""]);
      (d.rows || []).forEach(function (r) {
        var row = el("div", "row");
        row.appendChild(el("span", null, r.i));
        var right = el("span", null, plural(r.d, "drop", "drops") + " ");
        if (d.k > 0) right.appendChild(el("em", null, "(" + (Math.round(1000 * r.d / d.k) / 10).toFixed(1) + "%)"));
        row.appendChild(right);
        c.appendChild(row);
      });
      list.appendChild(c);
      say((d.rows || []).length ? "" : "No drops shared for this mob yet.");
    }).catch(function () { if (ticket === asked) say("Couldn't reach EQ Overwatch. Check your connection.", true); });
  }

  var raidMob = null;
  var CLASSES = { WAR: "Warrior", CLR: "Cleric", PAL: "Paladin", RNG: "Ranger", SHD: "Shadow Knight", DRU: "Druid", MNK: "Monk", BRD: "Bard", ROG: "Rogue",
    SHM: "Shaman", NEC: "Necromancer", WIZ: "Wizard", MAG: "Magician", ENC: "Enchanter", BST: "Beastlord", BER: "Berserker" };
  function showBenchmarks(m, rows) {
    var back = el("span", "back", "\u2039 Raids");
    back.onclick = function () { raidMob = null; search(); };
    list.appendChild(back);
    var c = card(m, ["Best shared DPS per class (no names)"]);
    rows.sort(function (a, b) { return b.b - a.b; }).forEach(function (r) {
      var row = el("div", "row");
      row.appendChild(el("span", null, CLASSES[r.c] || r.c));
      var right = el("span", null, n(Math.round(r.b)) + " DPS ");
      right.appendChild(el("em", null, "\u00b7 " + plural(r.f, "fight", "fights")));
      row.appendChild(right);
      c.appendChild(row);
    });
    list.appendChild(c);
    say("From raid fights players shared for Server First.");
  }
  function showRaids() {
    if (!server) return say("Open the link from EQ Overwatch (Settings, Sharing) to pick your server.");
    var ticket = ++asked;
    say("Loading…");
    Promise.all([get("/v1/raids/" + encodeURIComponent(server)), get("/v1/benchmarks/" + encodeURIComponent(server)).catch(function () { return { rows: [] }; })]).then(function (both) {
      var data = both[0], bench = {};
      if (ticket !== asked) return;
      (both[1].rows || []).forEach(function (r) { var k = r.m.toLowerCase(); (bench[k] = bench[k] || []).push(r); });
      if (raidMob) return showBenchmarks(raidMob, bench[raidMob.toLowerCase()] || []);
      var all = data.raids || [], counts = {};
      all.forEach(function (r) { var k = r.x || -1; counts[k] = (counts[k] || 0) + 1; });
      if (raidX && !counts[raidX]) raidX = 0;
      list.textContent = "";
      var top = el("div", "card"), pick = el("select");
      pick.style.cssText = "margin-left:0;width:100%;max-width:none";
      var first = el("option", null, "All expansions (" + all.length + ")"); first.value = 0; pick.appendChild(first);
      Object.keys(counts).map(Number).sort(function (a, b) { return b - a; }).forEach(function (x) {
        var o = el("option", null, (x > 0 ? expName(x) : "Other") + " (" + counts[x] + ")"); o.value = x; pick.appendChild(o);
      });
      pick.value = raidX;
      pick.onchange = function () { raidX = Number(pick.value); store.setItem("eqoRaidX", String(raidX)); search(); };
      top.appendChild(pick);
      if (all.length) list.appendChild(top);
      var raids = all.filter(function (r) { return !raidX || (r.x || -1) === raidX; })
        .sort(function (a, b) { return a.m.localeCompare(b.m, undefined, { sensitivity: "base" }) || (a.s || "").localeCompare(b.s || ""); }), open = raids.filter(function (r) { return !r.t; });
      raids.filter(function (r) { return r.t; }).forEach(function (r) {
        var b = bench[r.m.toLowerCase()];
        var c = card(r.m + (r.s ? " (" + title(r.s) + ")" : ""), [(r.g ? "<" + r.g + "> · " : "") + "first killed " + when(r.t) + (r.v ? "" : " (not verified)"),
          b ? "Tap for class benchmarks" : ""]);
        if (b) { c.className = "card tap"; c.onclick = function () { raidMob = r.m; search(); }; }
        list.appendChild(c);
      });
      if (open.length) list.appendChild(card("Still open", [open.map(function (r) { return r.m + (r.s ? " (" + title(r.s) + ")" : ""); }).join(", ")]));
      say(all.length ? "Raid kills players shared for Server First (guilds only, no names)." : "No raid fights shared on this server yet.");
    }).catch(function () { if (ticket === asked) say("Couldn't reach EQ Overwatch. Check your connection.", true); });
  }

  // Community: EQ Overwatch's counts (no names), the same as the app's Community tab.
  function day(s) { var d = new Date(s + "T00:00:00Z"); return d.toLocaleDateString([], { month: "short", day: "numeric", year: "numeric", timeZone: "UTC" }); }
  function showCommunity() {
    var ticket = ++asked;
    say("Loading…");
    // Always a fresh copy, checked; one more try before saying it failed (an error answer used to show as all zeros).
    function load() {
      return fetch("/v1/community", { cache: "no-store" }).then(function (r) { return r.ok ? r.json() : null; })
        .then(function (c) { if (!c || typeof c.ever !== "number") throw new Error("bad"); return c; });
    }
    load().catch(function () { return new Promise(function (ok) { setTimeout(ok, 1500); }).then(load); }).then(function (c) {
      if (ticket !== asked) return;
      say("Counts only, no names. Updated hourly; “All others” is every server with normal loot rules.");
      function rows(title, pairs, cls) {
        var box = el("div", "card");
        if (title) box.appendChild(el("b", null, title));
        pairs.forEach(function (p) { var r = el("div", "row"); r.appendChild(el("span", null, p[0])); var v = el("span", null, p[1]); if (p[2]) v.style.color = p[2]; v.style.whiteSpace = "normal"; v.style.textAlign = "right"; r.appendChild(v); box.appendChild(r); });
        list.appendChild(box);
        return box;
      }
      rows(null, [
        ["Players", n(c.today) + " today · " + n(c.week) + " this week · " + n(c.ever) + " all time"],
        ["Shared data", n(c.k) + " kills · " + n(c.d) + " drops · " + n(c.i) + " items · " + n(c.h) + " leveling hours · " + n(c.t || 0) + " tasks"],
        ["Downloads", c.latest ? n(c.downloads) + " · latest v" + c.latest + " on " + day(c.latestDate) : "—"],
        ["Players since", c.since ? day(c.since) : "—"],
        ["Platinum looted", n(Math.floor((c.copper || 0) / 1000)) + " pp all time", "#e3b341"],
        ["Raid bosses", n(c.raids) + " killed all time · " + n(c.raidsWeek) + " last week"]]);
      var g = c.growth || [];
      if (g.length > 1) {
        var nice = function (v) { if (v <= 1) return 1; var p = Math.pow(10, Math.floor(Math.log10(v))); var st = [1, 2, 2.5, 5, 10]; for (var s = 0; s < st.length; s++) if (st[s] * p >= v - 1e-9) return st[s] * p; return 10 * p; };
        var cmp = function (v) { return v >= 1e6 ? +(v / 1e6).toFixed(1) + "M" : v >= 1e3 ? +(v / 1e3).toFixed(1) + "k" : String(+v.toFixed(1)); };
        var L = 32, R = 32, W = 340, H = 104, T = 6, cw = W - L - R, ch = H - T - 4, bw = cw / g.length, mk = 0, mp = 0;
        g.forEach(function (w) { mk = Math.max(mk, w.k); mp = Math.max(mp, w.p); });
        mk = nice(mk); mp = nice(mp);
        var svg = '<svg viewBox="0 0 ' + W + ' ' + H + '" style="width:100%;height:auto;display:block;margin-top:6px">';
        [0, 0.5, 1].forEach(function (f) {
          var y = T + ch - f * ch;
          svg += '<line x1="' + L + '" x2="' + (L + cw) + '" y1="' + y + '" y2="' + y + '" stroke="#fff" stroke-opacity="' + (f ? 0.1 : 0.25) + '"></line>';
          svg += '<text x="' + (L - 3) + '" y="' + (y + 3) + '" text-anchor="end" font-size="9" fill="#a9a3ff">' + cmp(mk * f) + '</text>';
          svg += '<text x="' + (L + cw + 3) + '" y="' + (y + 3) + '" font-size="9" fill="#3fb950">' + cmp(mp * f) + '</text>';
        });
        g.forEach(function (w, i) { var bh = Math.max(1, w.k / mk * ch); svg += '<rect x="' + (L + i * bw + 1) + '" y="' + (T + ch - bh) + '" width="' + Math.max(1, bw - 2) + '" height="' + bh + '" rx="2" fill="#6c63ff" fill-opacity="0.6"></rect>'; });
        svg += '<polyline fill="none" stroke="#3fb950" stroke-width="2" points="' + g.map(function (w, i) { return (L + i * bw + bw / 2).toFixed(1) + "," + (T + ch - w.p / mp * ch).toFixed(1); }).join(" ") + '"></polyline></svg>';
        var box = rows("Growth", []);
        box.appendChild(el("div", "g", "Kills per week (left, purple) · players all time (right, green)"));
        var chart = el("div"); chart.innerHTML = svg; box.appendChild(chart);
        var ends = el("div", "g"); ends.style.display = "flex"; ends.style.justifyContent = "space-between"; ends.style.margin = "0 " + Math.round(R / W * 100) + "% 0 " + Math.round(L / W * 100) + "%";
        ends.appendChild(el("span", null, day(g[0].w))); ends.appendChild(el("span", null, day(g[g.length - 1].w))); box.appendChild(ends);
      }
      var heat = c.heat || [];
      if (heat.length === 168) {
        var off = Math.round(-new Date().getTimezoneOffset() / 60), grid = [], most = 1, r, h;
        for (r = 0; r < 7; r++) grid.push([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        heat.forEach(function (k, i) { var t = ((i + off) % 168 + 168) % 168, d = Math.floor(t / 24); grid[(d + 6) % 7][t % 24] += k; });
        grid.forEach(function (row) { row.forEach(function (k) { most = Math.max(most, k); }); });
        var hb = rows("Busiest Times", []);
        var sub = el("span", "g", "  kills, your local time"); sub.style.fontWeight = "normal"; hb.firstChild.appendChild(sub);
        var cells = el("div"); cells.style.cssText = "display:grid;grid-template-columns:26px repeat(24,1fr);gap:2px;margin-top:6px";
        ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"].forEach(function (name, row) {
          var lab = el("div", "g", name); lab.style.cssText = "font-size:10px;line-height:11px"; cells.appendChild(lab);
          for (h = 0; h < 24; h++) { var x = el("div"); x.title = name + " " + h + ":00 · " + n(grid[row][h]) + " kills"; x.style.cssText = "height:11px;border-radius:2px;background:#6c63ff;opacity:" + (0.08 + 0.92 * grid[row][h] / most).toFixed(2); cells.appendChild(x); }
        });
        hb.appendChild(cells);
        var hours = el("div", "g"); hours.style.cssText = "display:flex;justify-content:space-between;font-size:10px;margin:3px 0 0 28px";
        ["12a", "3a", "6a", "9a", "12p", "3p", "6p", "9p"].forEach(function (t) { hours.appendChild(el("span", null, t)); }); hb.appendChild(hours);
      }
      // By Server: the app's whole table; swipe sideways for the columns that don't fit.
      if ((c.servers || []).length) {
        var sb = rows("By Server", []);
        var wrap = el("div"); wrap.style.cssText = "overflow-x:auto;-webkit-overflow-scrolling:touch;margin-top:6px;max-width:calc(100vw - 48px)";
        var tb = el("table"); tb.style.cssText = "border-collapse:collapse;white-space:nowrap;font-size:13px";
        var heads = ["Server", "Players Today", "Players All Time", "Kills", "Drops", "Items", "Leveling Hours", "Tasks"];
        var tr = el("tr"); heads.forEach(function (t, i) { var th = el("th", "g", t); th.style.cssText = "font-weight:normal;padding:3px " + (i ? "0 3px 10px" : "10px 3px 0") + ";text-align:" + (i ? "right" : "left"); tr.appendChild(th); }); tb.appendChild(tr);
        c.servers.forEach(function (s) {
          var r = el("tr"); r.style.borderTop = "1px solid #2c313a";
          [label(s.s), n(s.today), n(s.ever), n(s.k), n(s.d), n(s.i), n(s.h), n(s.t || 0)].forEach(function (v, i) { var td = el("td", null, v); td.style.cssText = "padding:4px " + (i ? "0 4px 10px" : "10px 4px 0") + ";text-align:" + (i ? "right" : "left"); r.appendChild(td); });
          tb.appendChild(r);
        });
        wrap.appendChild(tb); sb.appendChild(wrap);
      }
    }).catch(function () {
      if (ticket !== asked) return;
      say("Couldn't load community stats.", true);
      var again = el("button", null, "Retry"); again.style.cssText = "margin:4px 16px;background:#262a33;color:#cfd6dd;border:0;border-radius:14px;padding:6px 16px;font-size:14px"; again.onclick = showCommunity; list.textContent = ""; list.appendChild(again);
    });
  }

  // Server Class Ranking: players who chose to take part, per class, for one expansion of one server.
  function rankHeader() {
    bonus.hidden = true;
    sub.appendChild(document.createTextNode("Class ranking on"));
    var pick = el("select");
    function fill() {
      if (!rankServer || rankServers.indexOf(rankServer) < 0) rankServer = rankServers[0] || "";
      rankServers.forEach(function (s) { var o = el("option", null, title(s)); o.value = s; pick.appendChild(o); });
      pick.value = rankServer;
    }
    if (rankServers) fill(); else get("/v1/ranking").then(function (data) {
      rankServers = data.servers || [];
      fill();
      if (tab === "rank") search();
    }).catch(function () {});
    pick.onchange = function () { rankServer = pick.value; rankX = 0; store.setItem("eqoRankServer", rankServer); search(); };
    sub.appendChild(pick);
  }

  function showRanking() {
    if (!rankServers) return say("Loading…");
    if (!rankServer) return say("Nobody has joined the ranking yet. Players turn it on in EQ Overwatch (Settings, Sharing).");
    var ticket = ++asked;
    say("Loading…");
    get("/v1/ranking/" + encodeURIComponent(rankServer) + "?x=" + rankX).then(function (data) {
      if (ticket !== asked) return;
      list.textContent = "";
      var top = el("div", "card");
      var pick = el("select");
      pick.style.marginLeft = "0";
      (data.expansions || []).slice().reverse().forEach(function (x) { var o = el("option", null, expName(x)); o.value = x; pick.appendChild(o); });
      pick.value = data.x;
      pick.onchange = function () { rankX = Number(pick.value); search(); };
      top.appendChild(pick);
      [["score", "Score"], ["fight", "Best fight"]].forEach(function (m) {
        var b = el("button", null, m[1]);
        b.style.cssText = "margin-left:8px;border:0;border-radius:6px;padding:3px 10px;font-size:13px;color:#fff;background:" + (rankBy === m[0] ? "#1f6feb" : "#2f3440");
        b.onclick = function () { rankBy = m[0]; search(); };
        top.appendChild(b);
      });
      list.appendChild(top);
      (data.classes || []).forEach(function (c) {
        var rows = c.rows.filter(function (r) { return rankBy === "score" ? r.rs : r.rf; })
          .sort(function (a, b) { return rankBy === "score" ? a.rs - b.rs : a.rf - b.rf; })
          .filter(function (r) { return (rankBy === "score" ? r.rs : r.rf) <= 10 || r.me; });
        if (!rows.length) return;
        list.appendChild(card(c.c, rows.map(function (r) {
          var rank = rankBy === "score" ? r.rs : r.rf;
          var what = rankBy === "score" ? r.s.toFixed(1) + " · " + n(Math.round(r.o)) + " SDPS" : n(Math.round(r.b.d)) + " SDPS · " + r.b.m;
          return rank + ". " + r.n + " · " + what + (r.b.v ? " ✓" : "");
        }), plural(c.players, "player", "players")));
      });
      say((data.classes || []).length
        ? "Score: each player's best SDPS on each boss against the best of their class, averaged over 3 or more bosses. ✓: another player's log saw the fight. Only kills while the expansion was the server's newest count."
        : "Nobody on this server has joined the ranking yet.");
    }).catch(function () { if (ticket === asked) say("Couldn't reach EQ Overwatch. Check your connection.", true); });
  }

  function loadMine() {
    if (!key) { mineError = "Open your private link from EQ Overwatch (Settings, Sharing, Phone item search) on this phone."; return Promise.resolve(); }
    return fetch("/v1/phone", { headers: { "X-Phone-Key": key }, cache: "no-store" }).then(function (r) {
      if (!r.ok) return r.json().then(function (e) { mineError = e.error || "Couldn't load your items."; });
      var updated = Number(r.headers.get("X-Updated") || 0);
      return new Response(r.body.pipeThrough(new DecompressionStream("gzip"))).json().then(function (data) {
        mine = { updated: updated, rows: data.rows || [] };
        mine.servers = {};
        mine.rows.forEach(function (row) { mine.servers[row[0]] = 1; });
      });
    }).catch(function () { mineError = "Couldn't load your items. Check your connection."; });
  }

  function searchMine(text) {
    if (!mine) return say(mineError || "Loading your items…", !!mineError);
    if (text.length < 2) return say(mine.rows.length + " items on your characters. Type two or more letters of an item name.");
    var needle = text.toLowerCase(), byItem = {}, order = [];
    var servers = Object.keys(mine.servers).length;
    mine.rows.forEach(function (row) {
      if (row[3].toLowerCase().indexOf(needle) < 0) return;
      if (!byItem[row[3]]) { byItem[row[3]] = []; order.push(row[3]); }
      byItem[row[3]].push((servers > 1 ? row[1] + " (" + row[0] + ")" : row[1]) + " · " + row[2] + (row[4] > 1 ? " · " + row[4] : ""));
    });
    order.sort(function (a, b) { return a.localeCompare(b); });
    order.slice(0, 200).forEach(function (item) { list.appendChild(card(item, byItem[item])); });
    if (order.length) rememberLater(text);
    say(order.length ? (order.length > 200 ? "The first 200 items. Type more of the name." : "") : "None of your characters has \\u201c" + text + "\\u201d.");
  }

  function show(which) {
    if (TABS[which]) { try { store.setItem("eqoTab", which); } catch (e) {} }
    tab = which;
    mob = null;
    Object.keys(TABS).forEach(function (t) { document.getElementById(TABS[t]).className = t === which ? "on" : ""; });
    raidMob = null;
    bar.style.display = which === "raids" || which === "rank" || which === "comm" || which === "bonus" ? "none" : "flex";
    zone.style.display = which === "mobs" || which === "drops" ? "block" : "none";
    if (which === "drops") loadZones();
    q.placeholder = which === "mobs" ? "Search mob names" : "Search item names";
    if (which === "drops" && zone.firstChild) zone.firstChild.textContent = "All zones";
    q.value = "";
    header();
    showChips();
    if (which === "mine" && !mine && !mineError) { say("Loading your items…"); loadMine().then(function () { header(); search(); }); }
    search();
  }

  Object.keys(TABS).forEach(function (t) { document.getElementById(TABS[t]).onclick = function () { show(t); }; });
  q.oninput = function () { mob = null; clearTimeout(timer); clearTimeout(rememberTimer); timer = setTimeout(search, tab === "mine" ? 80 : 300); };
  zone.onchange = function () { mob = null; search(); };
  bonus.onclick = function () { show("bonus"); };
  document.getElementById("share").onclick = function () {
    var link = location.origin + "/items" + (server ? "#s=" + encodeURIComponent(server) : "");
    if (navigator.share) { navigator.share({ title: "EQ Overwatch Items", url: link }).catch(function () {}); return; }
    (navigator.clipboard ? navigator.clipboard.writeText(link) : Promise.reject()).then(function () { say("Link copied: " + link); }, function () { say(link); });
  };
  // Reopen the tab that was open (a reload used to go back to Drops); My Characters only while its key is kept.
  var last = store.getItem("eqoTab") || "";
  show(key && hash.get("k") ? "mine" : TABS[last] && (last !== "mine" || key) ? last : "drops");
})();
</script>
</body></html>`;
