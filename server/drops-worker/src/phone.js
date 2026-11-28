// The phone page (GET /items): search everyone's shared drops, and your own characters' items with the private link from the app.
// The link carries the server and the phone key after "#", so neither is sent to the worker with the page request; the key is kept
// in this phone's browser and taken off the address bar.
export const PHONE_PAGE = `<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="theme-color" content="#16181d">
<title>EQ Overwatch Items</title>
<style>
*{box-sizing:border-box}
body{margin:0;background:#16181d;color:#e6e6e6;font:15px/1.35 -apple-system,Segoe UI,Roboto,sans-serif}
header{background:#1f6feb;padding:14px 16px 10px;position:sticky;top:0;z-index:2}
h1{margin:0;font-size:18px;font-weight:600}
#sub{font-size:12px;opacity:.9;margin-top:2px}
select{background:#1f6feb;color:#fff;border:1px solid rgba(255,255,255,.5);border-radius:6px;font-size:12px;padding:1px 4px;margin-left:4px}
nav{display:flex;background:#1d2027;position:sticky;top:58px;z-index:2}
nav button{flex:1;background:none;border:0;color:#9aa4ad;padding:11px;font-size:14px;border-bottom:3px solid transparent}
nav button.on{color:#fff;border-bottom-color:#1f6feb}
#q{display:block;width:calc(100% - 24px);margin:12px;padding:12px;border-radius:10px;border:0;background:#262a33;color:#fff;font-size:16px}
.card{margin:8px 12px;padding:10px 12px;background:#20232b;border-radius:10px}
.card b{display:block;font-size:15px;color:#fff;padding-right:52px}
.g{color:#8b949e;font-size:12.5px}
.r{float:right;color:#3fb950;font-weight:600}
.note{margin:14px 16px;color:#8b949e;font-size:13px}
.warn{color:#d29922}
a{color:#58a6ff}
</style></head><body>
<header><h1>EQ Overwatch Items</h1><div id="sub"></div></header>
<nav><button id="tDrops" class="on">Drops</button><button id="tMine">My Characters</button></nav>
<input id="q" type="search" placeholder="Search item names" autocomplete="off" autocapitalize="none" spellcheck="false">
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
  var tab = "drops", mine = null, mineError = "", timer = 0, asked = 0;
  var q = document.getElementById("q"), list = document.getElementById("list"), note = document.getElementById("note");
  var sub = document.getElementById("sub");

  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }
  function card(title, lines, right) {
    var c = el("div", "card");
    if (right) c.appendChild(el("span", "r", right));
    c.appendChild(el("b", null, title));
    lines.forEach(function (l) { if (l) c.appendChild(el("div", "g", l)); });
    return c;
  }
  function say(text, warn) { note.textContent = text; note.className = warn ? "note warn" : "note"; }

  function header() {
    sub.textContent = "";
    if (tab === "drops") {
      sub.appendChild(document.createTextNode("Shared drops on"));
      var pick = el("select");
      fetch("/v1/items").then(function (r) { return r.json(); }).then(function (data) {
        var servers = data.servers || [];
        if (server && servers.indexOf(server) < 0) servers.unshift(server);
        if (!server && servers.length) server = servers[0];
        servers.forEach(function (s) { var o = el("option", null, s.charAt(0).toUpperCase() + s.slice(1)); o.value = s; pick.appendChild(o); });
        pick.value = server;
      }).catch(function () {});
      pick.onchange = function () { server = pick.value; store.setItem("eqoServer", server); search(); };
      sub.appendChild(pick);
    } else {
      sub.textContent = mine ? "Your characters · updated " + ago(mine.updated) : "Your characters";
    }
  }

  function ago(unix) {
    var m = Math.max(0, Math.round((Date.now() / 1000 - unix) / 60));
    return m < 60 ? m + " min ago" : m < 2880 ? Math.round(m / 60) + " h ago" : Math.round(m / 1440) + " days ago";
  }

  function search() {
    list.textContent = "";
    var text = q.value.trim();
    if (tab === "drops") return searchDrops(text);
    return searchMine(text);
  }

  function searchDrops(text) {
    if (!server) return say("Open the link from EQ Overwatch (Settings, Sharing) to pick your server.");
    if (text.length < 2) return say("Type two or more letters of an item name. Shows which mobs dropped it in everyone's shared drops.");
    var ticket = ++asked;
    say("Searching…");
    fetch("/v1/items/" + encodeURIComponent(server) + "?q=" + encodeURIComponent(text)).then(function (r) { return r.json(); }).then(function (data) {
      if (ticket !== asked) return;
      var rows = data.rows || [];
      rows.forEach(function (r) {
        var rate = r.k > 0 ? Math.min(100, Math.round(100 * r.d / r.k)) + "%" : "";
        list.appendChild(card(r.i, [r.m + " · " + r.z, r.d + (r.d === 1 ? " drop" : " drops") + (r.k > 0 ? " in " + r.k + (r.k === 1 ? " kill" : " kills") : "")], rate));
      });
      say(rows.length ? (rows.length >= 150 ? "The first 150 matches. Type more of the name." : "") : "No shared drops match \\u201c" + text + "\\u201d yet.");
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
    say(order.length ? (order.length > 200 ? "The first 200 items. Type more of the name." : "") : "None of your characters has \\u201c" + text + "\\u201d.");
  }

  function show(which) {
    tab = which;
    document.getElementById("tDrops").className = which === "drops" ? "on" : "";
    document.getElementById("tMine").className = which === "mine" ? "on" : "";
    header();
    if (which === "mine" && !mine && !mineError) { say("Loading your items…"); loadMine().then(function () { header(); search(); }); }
    search();
  }

  document.getElementById("tDrops").onclick = function () { show("drops"); };
  document.getElementById("tMine").onclick = function () { show("mine"); };
  q.oninput = function () { clearTimeout(timer); timer = setTimeout(search, tab === "drops" ? 300 : 80); };
  show(key && hash.get("k") ? "mine" : "drops");
})();
</script>
</body></html>`;
