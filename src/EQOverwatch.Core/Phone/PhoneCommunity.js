// The Community tab of both phone pages (the web page the drops service serves and the app's own phone view), drawn from the
// service's v1/community answer. One file, so the two pages can't drift apart: the app embeds it and the service's build imports it.
// No backticks or dollar-brace in this file: it is pasted into a JavaScript template literal and a C# raw string.
function eqoCommunity(c) {
  var esc = function (s) { return String(s).replace(/[&<>"']/g, function (x) { return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[x]; }); };
  var n = function (v) { return Number(v || 0).toLocaleString("en-US"); };
  var day = function (s) { var d = new Date(s + "T00:00:00Z"); return isNaN(d) ? esc(s) : d.toLocaleDateString("en-US", { month: "short", day: "numeric", year: "numeric", timeZone: "UTC" }); };
  // A week's first day: 12/21/26.
  var short = function (s) { var p = String(s).split("-"); return p.length === 3 ? +p[1] + "/" + +p[2] + "/" + p[0].slice(2) : esc(s); };
  var label = function (s) { return s === "others" ? "All others" : s.charAt(0).toUpperCase() + s.slice(1); };
  // A number stays on the same line as the words after it ("4,701 leveling hours" never splits).
  var keep = function (s) { return String(s).replace(/(\d) /g, "$1\u00a0").replace(/(\d\u00a0[a-z]+) (?=[a-z])/g, "$1\u00a0"); };
  var row = function (a, b, color) {
    b = keep(b);
    return '<div class="eqc-r"><span class="eqc-k">' + a + '</span><span class="eqc-v"' + (color ? ' style="color:' + color + '"' : "") + ">" + b + "</span></div>";
  };
  // "Updated 2 hours ago", kept right while the page stays open.
  var ago = function (at) {
    var m = Math.floor((Date.now() / 1000 - at) / 60), of = function (v, u) { return "Updated " + v + " " + u + (v === 1 ? "" : "s") + " ago"; };
    return m < 1 ? "Updated just now" : m < 60 ? of(m, "minute") : m < 1440 ? of(Math.floor(m / 60), "hour") : of(Math.floor(m / 1440), "day");
  };
  clearInterval(eqoCommunity.timer);
  if (c.updated > 0) eqoCommunity.timer = setInterval(function () { var e = document.getElementById("eqc-ago"); if (e) e.textContent = ago(c.updated); }, 30000);
  var h = '<style>.eqc{font-size:14px}.eqc-h{font-size:16px;font-weight:600;margin:16px 4px 6px}.eqc-h small{font-size:12px;font-weight:400;color:#8b949e}' +
    ".eqc-r{display:flex;justify-content:space-between;gap:12px;padding:6px 4px;border-top:1px solid #2c313a}.eqc-r:first-of-type{border-top:0}" +
    ".eqc-k{color:#8b949e;white-space:nowrap}.eqc-v{text-align:right}.eqc-t{color:#8b949e;font-size:12px}" +
    ".eqc table{border-collapse:collapse;width:100%;font-size:13px}.eqc th{font-weight:400;color:#8b949e;font-size:11px;line-height:1.15;padding:3px 0 3px 4px;text-align:right;vertical-align:bottom}" +
    ".eqc td{padding:6px 0 6px 4px;text-align:right;border-top:1px solid #2c313a;white-space:nowrap}.eqc th:first-child,.eqc td:first-child{text-align:left;padding-left:0}" +
    ".eqc tr.eqc-s{cursor:pointer}.eqc tr.eqc-x td{border-top:0;padding-top:0;text-align:left;white-space:normal;color:#8b949e;font-size:12px}</style>";
  h += '<div class="eqc"><div class="eqc-h">EQ Overwatch' + (c.updated > 0 ? ' <small id="eqc-ago">' + ago(c.updated) + "</small>" : "") + "</div>";
  h += row("Players", n(c.today) + " today · " + n(c.week) + " last 7 days · " + n(c.ever) + " all time" + (c.new30 ? " · +" + n(c.new30) + " in the last 30 days" : ""));
  h += row("Latest version", c.latest ? "v" + esc(c.latest) + " on " + day(c.latestDate) + (c.latestDownloads == null ? "" : " - Clients updated " + n(c.latestDownloads) + "/" + n(c.ever)) : "—");
  var g = c.growth || [];
  h += row("This week" + (g.length ? " (" + short(g[g.length - 1].w) + ")" : ""), n(c.weekKills) + " kills · " + n(c.weekRaids) + " raid bosses · " + n(c.weekNew) + " new players");
  h += row("Shared data", n(c.k) + " kills · " + n(c.d) + " drops · " + n(c.i) + " unique items · " + n(c.h) + " leveling hours · " + n(c.t) + " tasks");
  h += row("Platinum looted", n(Math.floor((c.copper || 0) / 1000)) + " pp all time", "#e3b341");
  h += row("Raid bosses killed", n(c.raids) + " all time · " + n(c.raidsWeek) + " last 7 days");
  h += row("Overwatch birthday", "Oct 27, 2026"); // the first release (also in MainWindow.xaml)

  if (g.length > 1) {
    var nice = function (v) { if (v <= 1) return 1; var p = Math.pow(10, Math.floor(Math.log10(v))), st = [1, 2, 2.5, 5, 10]; for (var i = 0; i < st.length; i++) if (st[i] * p >= v - 1e-9) return st[i] * p; return 10 * p; };
    var cmp = function (v) { return v >= 1e6 ? +(v / 1e6).toFixed(1) + "M" : v >= 1e3 ? +(v / 1e3).toFixed(1) + "k" : String(+v.toFixed(1)); };
    var L = 32, R = 32, W = 340, H = 116, T = 6, cw = W - L - R, ch = 94, bw = cw / g.length, mk = 0, mp = 0;
    g.forEach(function (w) { mk = Math.max(mk, w.k || 0); mp = Math.max(mp, w.p || 0); });
    mk = nice(mk); mp = nice(mp);
    var svg = '<svg viewBox="0 0 ' + W + " " + H + '" style="width:100%;height:auto;display:block">';
    [0, 0.5, 1].forEach(function (f) {
      var y = T + ch - f * ch;
      svg += '<line x1="' + L + '" x2="' + (L + cw) + '" y1="' + y + '" y2="' + y + '" stroke="#fff" stroke-opacity="' + (f ? 0.1 : 0.25) + '"/>';
      svg += '<text x="' + (L - 3) + '" y="' + (y + 3) + '" text-anchor="end" font-size="9" fill="#a9a3ff">' + cmp(mk * f) + "</text>";
      svg += '<text x="' + (L + cw + 3) + '" y="' + (y + 3) + '" font-size="9" fill="#7fd17f">' + cmp(mp * f) + "</text>";
    });
    g.forEach(function (w, i) {
      var bh = Math.max(1, (w.k || 0) / mk * ch);
      svg += '<rect x="' + (L + i * bw + 1) + '" y="' + (T + ch - bh) + '" width="' + Math.max(1, bw - 2) + '" height="' + bh + '" rx="2" fill="#6c63ff" fill-opacity="0.6"><title>' +
        "Week of " + short(w.w) + ": " + n(w.k) + " kills, " + n(w.p) + " players</title></rect>";
      // Dates that don't fit under every bar stand under every second or third one, always under the newest.
      if ((g.length - 1 - i) % Math.ceil(38 / bw) === 0) svg += '<text x="' + (L + i * bw + bw / 2).toFixed(1) + '" y="' + (T + ch + 12) + '" text-anchor="middle" font-size="9" fill="#8b949e">' + short(w.w) + "</text>";
    });
    svg += '<polyline fill="none" stroke="#7fd17f" stroke-width="2" points="' + g.map(function (w, i) { return (L + i * bw + bw / 2).toFixed(1) + "," + (T + ch - (w.p || 0) / mp * ch).toFixed(1); }).join(" ") + '"/></svg>';
    h += '<div class="eqc-h">Growth</div><div class="eqc-t" style="margin:0 4px 4px"><span style="color:#a9a3ff">■</span> Kills per week (left) <span style="color:#7fd17f">— Players all time (right)</span></div>' + svg;
  }

  var heat = c.heat || [];
  if (heat.length === 168) {
    // The service counts by UTC hour of the week, Sunday 0:00 first; shown in this phone's time, Monday first.
    var off = Math.round(-new Date().getTimezoneOffset() / 60), grid = [], most = 1, r, x;
    for (r = 0; r < 7; r++) grid.push([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
    heat.forEach(function (k, i) { var t = ((i + off) % 168 + 168) % 168, d = Math.floor(t / 24); grid[(d + 6) % 7][t % 24] += k; });
    grid.forEach(function (rw) { rw.forEach(function (k) { most = Math.max(most, k); }); });
    var days = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"], cells = "";
    for (r = 0; r < 7; r++) {
      cells += '<div class="eqc-t" style="font-size:10px;line-height:11px">' + days[r] + "</div>";
      for (x = 0; x < 24; x++) cells += '<div title="' + days[r] + " " + x + ":00 · " + n(grid[r][x]) + ' kills" style="height:11px;border-radius:2px;background:#6c63ff;opacity:' + (0.08 + 0.92 * grid[r][x] / most).toFixed(2) + '"></div>';
    }
    h += '<div class="eqc-h">Busiest Times <small>kills, your local time</small></div><div style="display:grid;grid-template-columns:26px repeat(24,1fr);gap:2px">' + cells + "</div>" +
      '<div class="eqc-t" style="display:flex;justify-content:space-between;font-size:10px;margin:3px 0 0 28px"><span>12a</span><span>3a</span><span>6a</span><span>9a</span><span>12p</span><span>3p</span><span>6p</span><span>9p</span></div>';
  }

  var sv = c.servers || [];
  if (sv.length) {
    // Fits a phone without scrolling: big numbers shortened (104k), and tapping a server shows its exact numbers under it.
    var k = function (v) {
      v = Number(v || 0);
      return v >= 1e6 ? (v / 1e6).toFixed(1) + "M" : v >= 1e4 ? Math.round(v / 1e3) + "k" : v >= 1e3 ? (v / 1e3).toFixed(1) + "k" : String(v);
    };
    h += '<div class="eqc-h">By Server <small>tap a server for exact numbers</small></div><table><tr>' +
      ["Server", "Active<br>Players", "Kills", "Drops", "Unique<br>Items", "Lvl<br>Hours", "Tasks"].map(function (t) { return "<th>" + t + "</th>"; }).join("") + "</tr>" +
      sv.map(function (s) {
        return '<tr class="eqc-s" onclick="var x=this.nextElementSibling;x.hidden=!x.hidden">' +
          [label(s.s), n(s.today) + " / " + n(s.ever), k(s.k), k(s.d), k(s.i), k(s.h), n(s.t)].map(function (v) { return "<td>" + esc(v) + "</td>"; }).join("") + "</tr>" +
          '<tr class="eqc-x" hidden><td colspan="7">' + keep(n(s.k) + " kills · " + n(s.d) + " drops · " + n(s.i) + " unique items · " + n(s.h) + " leveling hours · " + n(s.t) + " tasks") + "</td></tr>";
      }).join("") + "</table>";
  }

  return h + '<div class="eqc-t" style="margin:14px 4px">Updated hourly; “All others” is every server with normal loot rules. Today is the last 24 hours. This week and the Growth chart’s weeks start Monday at midnight Pacific.</div></div>';
}
