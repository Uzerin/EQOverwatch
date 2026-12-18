namespace EQOverwatch.Core.Phone;

/// <summary>The phone view's one page: six sections on a bottom bar, refreshed every 2 seconds from the app.</summary>
public static class PhoneViewPage
{
    /// <summary>The add-to-home-screen description; it opens the page with the private key.</summary>
    public static string Manifest(string key) =>
        "{\"name\":\"EQ Overwatch\",\"short_name\":\"Overwatch\",\"display\":\"standalone\",\"background_color\":\"#14161b\"," +
        "\"theme_color\":\"#14161b\",\"start_url\":\"/?k=" + key + "\"}";

    public const string Html = """
<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="theme-color" content="#14161b"><meta name="apple-mobile-web-app-capable" content="yes">
<meta name="apple-mobile-web-app-status-bar-style" content="black-translucent"><meta name="apple-mobile-web-app-title" content="Overwatch">
<title>EQ Overwatch</title>
<style>
*{box-sizing:border-box}
html,body{margin:0;height:100%;background:#14161b;color:#e6e6e6;font:15px -apple-system,"Segoe UI",Roboto,sans-serif}
body{display:flex;flex-direction:column}
.top{padding:calc(env(safe-area-inset-top) + 12px) 16px 10px;display:flex;justify-content:space-between;align-items:center;border-bottom:1px solid #2a2d35}
.top b{font-size:18px}
#state{font-size:13px;color:#7fd17f}#state.off{color:#ff8a80}
#bd{flex:1;overflow-y:auto;padding:6px 12px 16px;-webkit-overflow-scrolling:touch}
.nav{display:grid;grid-template-columns:repeat(8,1fr);border-top:1px solid #2a2d35;padding:6px 0 calc(env(safe-area-inset-bottom) + 8px);background:#181a20}
.nav a{display:flex;flex-direction:column;align-items:center;gap:3px;font-size:10.5px;white-space:nowrap;letter-spacing:-.2px;color:#8a8f99;text-decoration:none}
.nav a.on{color:#5fb3ff}
.nav svg{width:24px;height:24px;stroke:currentColor;fill:none;stroke-width:1.8;stroke-linecap:round;stroke-linejoin:round}
.h{font-size:16px;font-weight:600;margin:14px 4px 6px}
.t{color:#8a8f99;font-size:13px}
.r{display:flex;justify-content:space-between;align-items:center;gap:10px;padding:10px 6px;border-bottom:1px solid #22252c}
.r>span:last-child{text-align:right;white-space:nowrap}
.r.tap{cursor:pointer}
.m{padding:9px 6px;border-bottom:1px solid #22252c;word-break:break-word}
.bar{position:relative;padding:10px 8px;margin:5px 0;border-radius:6px;overflow:hidden;display:flex;justify-content:space-between;background:#1b1e24}
.bar i{position:absolute;left:0;top:0;bottom:0;background:rgba(95,179,255,.25)}
.bar.me i{background:rgba(127,209,127,.25)}
.bar span{position:relative}
.chips{display:flex;gap:6px;margin:8px 2px;flex-wrap:wrap}
.chip{padding:6px 11px;border-radius:14px;background:#1f232a;font-size:13px;color:#b8bcc4;cursor:pointer;border:none}
.chip.on{background:#1d3a55;color:#9fd0ff}
.amber{color:#ffcc66}.blue{color:#5fb3ff}.green{color:#7fd17f}.red{color:#ff8a80}
input{width:100%;padding:10px;border-radius:8px;border:1px solid #2a2d35;background:#1d2027;color:#e6e6e6;font-size:16px;margin:6px 0}
.empty{color:#8a8f99;padding:28px 8px;text-align:center}
.back{color:#5fb3ff;padding:10px 4px;display:inline-block;cursor:pointer}
</style></head><body>
<div class="top"><b>EQ Overwatch</b><span id="state">&#9679; Live from your PC</span></div>
<div id="bd"></div>
<div class="nav" id="nav"></div>
<script>
const key=new URLSearchParams(location.search).get('k')||'';
(function(){const l=document.createElement('link');l.rel='manifest';l.href='/manifest.json?k='+encodeURIComponent(key);document.head.appendChild(l);})();
const icons={live:'<path d="M12 3c2 4 6 6 6 11a6 6 0 0 1-12 0c0-3 2-5 3-7 1 2 2 3 3 3 0-3-1-5 0-7z"/>',
fights:'<path d="M4 20l8-8M14 6l4-2-2 4-8 8-2-2zM20 20l-8-8M10 6L6 4l2 4"/>',
raid:'<path d="M3 8l4 4 5-7 5 7 4-4-2 11H5z"/>',
loot:'<circle cx="9" cy="9" r="5"/><circle cx="15" cy="15" r="5"/>',
chars:'<circle cx="9" cy="8" r="3"/><path d="M3 20c0-4 3-6 6-6s6 2 6 6M16 5a3 3 0 0 1 0 6M18 14c2 1 3 3 3 6"/>',
chat:'<path d="M4 5h16v11H9l-5 4z"/>',
community:'<path d="M4 20V10M10 20V4M16 20v-8M22 20H2"/>',
help:'<circle cx="12" cy="12" r="9"/><path d="M9.5 9.5a2.5 2.5 0 1 1 3.5 2.3c-.7.3-1 .8-1 1.5V14M12 17.5v.5"/>'};
const names={live:'Live',fights:'Fights',raid:'Raid',loot:'Loot',chars:'Chars',chat:'Chat',community:'Community',help:'Help'};
let st={who:'',tab:'live',fight:null,fightView:'dps',loot:'log',platWho:'',platDays:'30',chat:'all',char:null,helpTab:'',helpPage:'',help:null,q:'',search:null,searching:false};
// A refresh reopens the tab and choices that were open (this browser tab only; it used to go back to Live).
const KEEP=['who','tab','fightView','loot','platWho','platDays','chat','char','helpTab','helpPage'];
try{const k=JSON.parse(sessionStorage.getItem('eqoPhoneView')||'{}');KEEP.forEach(x=>{if(typeof k[x]=='string')st[x]=k[x];});if(!names[st.tab])st.tab='live';}catch(_){}
const keep=()=>{try{const k={};KEEP.forEach(x=>{if(typeof st[x]=='string')k[x]=st[x];});sessionStorage.setItem('eqoPhoneView',JSON.stringify(k));}catch(_){}};
const esc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const n0=v=>Math.round(v||0).toLocaleString();
const secs=s=>{s=Math.round(s||0);const m=Math.floor(s/60);return m+':'+String(s%60).padStart(2,'0');};
const row=(a,b,cls,attr)=>`<div class="r${cls?' '+cls:''}"${attr||''}><span>${a}</span><span>${b}</span></div>`;
const chips=(items,cur,act)=>`<div class="chips">${items.map(([k,l])=>`<button class="chip${k==cur?' on':''}" data-act="${act}" data-v="${k}">${l}</button>`).join('')}</div>`;
const empty=t=>`<div class="empty">${t}</div>`;
const whoChips=list=>{if(st.who&&!list.includes(st.who))list=list.concat([st.who]);return list.length>1||st.who?chips([['','All characters']].concat(list.map(n=>[n,n])),st.who,'who'):'';};
async function get(path){const r=await fetch('/api/'+path+(path.includes('?')?'&':'?')+'k='+encodeURIComponent(key),{cache:'no-store'});if(!r.ok)throw new Error(r.status);return r.json();}
const views={
async live(){const d=await get('live');let h=whoChips(d.characters);
 if(d.fight){h+=`<div class="h">${esc(d.fight.name)} · ${secs(d.fight.seconds)}</div><div class="t" style="margin:0 4px 6px">DPS ${n0(d.fight.dps)} · ${d.fight.rows.length} players</div>`;
  h+=d.fight.rows.map(p=>`<div class="bar${p.mine?' me':''}"><i style="width:${Math.max(2,p.pct)}%"></i><span>${esc(p.name)} <span class="t">${esc(p.cls)}</span></span><span>${n0(p.dps)}</span></div>`).join('');}
 else h+=empty('No fight right now.');
 h+='<div class="h">Timers and buffs</div>';
 const tms=d.timers.filter(t=>!st.who||t.who.toLowerCase()==st.who.toLowerCase());
 h+=tms.length?tms.map(t=>row(esc(t.text)+(t.who?` <span class="t">${esc(t.who)}</span>`:''),`<span class="${t.urgent?'amber':t.left>600?'t':''}">${esc(t.leftText)}</span>`)).join(''):empty('No timers running.');
 return h;},
async fights(){
 if(st.fight!==null){const d=await get('fight?id='+st.fight);let h=`<span class="back" data-act="unfight">&#8249; Fights</span><div class="h">${esc(d.name)}</div><div class="t" style="margin:0 4px">${esc(d.zone)} · ${esc(d.when)} · ${secs(d.seconds)}</div>`;
  h+=chips([['dps','DPS'],['taken','Damage Taken'],['healing','Healing'],['deaths','Deaths']],st.fightView,'fv');
  const v=st.fightView;
  if(v=='dps')h+=d.dps.length?d.dps.map(p=>`<div class="bar"><i style="width:${Math.max(2,p.pct)}%"></i><span>${esc(p.name)} <span class="t">${esc(p.cls)}</span></span><span>${n0(p.dps)} <span class="t">${n0(p.total)}</span></span></div>`).join(''):empty('No damage.');
  if(v=='taken')h+=d.taken.length?d.taken.map(p=>row(`${esc(p.name)}<br><span class="t">${p.hits} hits · ${p.avoid.toFixed(2)}% avoided</span>`,n0(p.total))).join(''):empty('No damage taken.');
  if(v=='healing')h+=d.healing.length?d.healing.map(p=>row(`${esc(p.name)}<br><span class="t">${n0(p.effective)} healed · ${n0(p.overheal)} over</span>`,n0(p.hps)+' <span class="t">HPS</span>')).join(''):empty('No healing.');
  if(v=='deaths')h+=d.deaths.length?d.deaths.map(p=>row(`${esc(p.name)}<br><span class="t">by ${esc(p.by)}</span>`,esc(p.when))).join(''):empty('Nobody died.');
  return h;}
 const d=await get('fights');
 return d.rows.length?d.rows.map(f=>row(`${esc(f.name)}${f.live?' <span class="green">live</span>':''}<br><span class="t">${esc(f.when)} · ${secs(f.seconds)}${f.zone?' · '+esc(f.zone):''}</span>`,`${n0(f.dps)} <span class="t">DPS &#8250;</span>`,'tap',` data-act="fight" data-v="${f.id}"`)).join(''):empty('No fights yet.');},
async raid(){const d=await get('raid');let h='';
 if(d.chain.length){h+='<div class="h">CH chain</div>'+d.chain.map(c=>row(`${c.position}. ${esc(c.name)}`,c.casting?'<span class="blue">up now</span>':'<span class="t">waiting</span>')).join('');}
 if(d.when){h+=`<div class="h">Last raid dump</div><div class="t" style="margin:0 4px">${esc(d.when)} · ${d.count} players</div>`;
  h+=d.groups.map(g=>`<div class="h" style="font-size:14px">${g.group?'Group '+g.group:'Ungrouped'}</div>`+g.members.map(m=>row(`${esc(m.name)}${m.role?' <span class="t">'+esc(m.role)+'</span>':''}`,`<span class="t">${m.level} ${esc(m.cls)}</span>`)).join('')).join('');}
 if(d.totals.length)h+='<div class="h">Attendance</div>'+d.totals.map(t=>row(`${esc(t.name)} <span class="t">${esc(t.cls)}</span>`,`${t.percent.toFixed(0)}% <span class="t">${t.present}/${t.raids}</span>`)).join('');
 return h||empty('No raid yet. In the game, open the Raid window and click Dump.');},
async loot(){let h=chips([['log','Loot Log'],['posted','Posted Loot'],['plat','Plat per hour']],st.loot,'loot');
 if(st.loot=='plat'){const p=await get('plat?days=all'+(st.platWho?'&who='+encodeURIComponent(st.platWho):''));
  if(p.characters.length>1)h+=chips([['','All characters']].concat(p.characters.map(n=>[n,n])),st.platWho,'pw');
  h+=p.zones.length?p.zones.map(z=>row(`${esc(z.zone)}<br><span class="t">${z.hours?esc(z.hours)+' hrs':'Not hunted by you'}${z.potential?' · Potential '+esc(z.potential)+'/hr':''}</span>`,z.rate?`<b>${esc(z.rate)}/hr</b>`:'')).join(''):empty('No hunting outside raids yet (each zone needs 30 minutes).');
  return h+`<div class="t" style="margin:10px 4px">${esc(p.note)}</div>`;}
 const d=await get('loot');
 if(st.loot=='log')h+=d.loot.length?d.loot.map(l=>row(`${esc(l.item)}<br><span class="t">${esc(l.mob)} · ${esc(l.time)}</span>`,`<span class="t">${esc(l.looter)}</span>`)).join(''):empty('No loot yet.');
 else h+=d.posted.length?d.posted.map(l=>`<div class="m"><span class="t">${esc(l.time)} · ${esc(l.mob)} · ${esc(l.poster)}</span><br>${esc(l.items)}</div>`).join(''):empty('No posted loot.');
 return h;},
async chars(){
 if(st.char){const d=await get('char?name='+encodeURIComponent(st.char));let h=`<span class="back" data-act="unchar">&#8249; Characters</span><div class="h">${esc(d.name)}</div><div class="t" style="margin:0 4px">${esc(d.summary)}</div>`;
  h+=d.experience.map(x=>row(esc(x[0]),esc(x[1]))).join('');
  if(d.abilities.length)h+='<div class="h">AAs and discs</div>'+d.abilities.map(a=>row(esc(a.name),`<span class="${a.state=='active'?'blue':a.state=='ready'?'green':'t'}">${esc(a.text)}</span>`)).join('');
  if(d.missing.length)h+=`<div class="h">Missing spells (${d.missing.length})</div>`+d.missing.map(m=>row(esc(m.name),`<span class="t">${m.level}</span>`)).join('');
  return h;}
 const d=await get('chars');
 return d.rows.length?d.rows.map(c=>row(`${esc(c.name)}${c.active?' <span class="green">&#9679;</span>':''}<br><span class="t">${esc(c.level)} ${esc(c.cls)} · ${esc(c.server)}</span>`,`<span class="t">${esc(c.xp)} &#8250;</span>`,'tap',` data-act="char" data-v="${esc(c.name)}"`)).join(''):empty('No characters yet.');},
async chat(){let h=chips([['all','All'],['tells','Tells'],['group','Group'],['raid','Raid'],['guild','Guild'],['say','Say'],['ooc','OOC'],['shout','Shout'],['auction','Auction'],['channels','Channels'],['search','Log Search']],st.chat,'chat');
 if(st.chat=='search'){h+=`<form data-act="search"><input id="q" type="search" placeholder="Search your logs (last 30 days)" value="${esc(st.q)}" enterkeyhint="search"></form>`;
  if(st.searching)h+=empty('Searching…');else if(st.search){h+=`<div class="t" style="margin:4px">${esc(st.search.status)}</div>`+st.search.rows.map(l=>`<div class="m"><span class="t">${esc(l.time)} · ${esc(l.character)} · ${esc(l.channel)}</span><br>${esc(l.line)}</div>`).join('');}
  return h;}
 const d=await get('chat?ch='+st.chat+(st.who?'&who='+encodeURIComponent(st.who):''));h+=whoChips(d.characters);
 if(st.chat=='tells')return h+(d.rows.length?d.rows.map(t=>`<div class="m"><span class="t">${esc(t.when)} · ${esc(t.from)} to ${esc(t.to)}${t.answered?'':' · <span class="amber">unanswered</span>'}</span><br>${esc(t.text)}</div>`).join(''):empty('No tells.'));
 return h+(d.rows.length?d.rows.map(l=>`<div class="m"><span class="t">${esc(l.when)} · ${esc(l.channel)}${l.seen.includes(',')?' · seen by '+esc(l.seen):''}</span><br><span class="${l.you?'green':'blue'}">${esc(l.who)}</span> ${esc(l.text)}</div>`).join(''):empty('No chat here yet.'));},
async community(){const d=await get('community');if(!d.ready)return empty('Community stats load after the app’s next sync.');
 const w=(a,b)=>`<div class="r"><span style="white-space:nowrap">${a}</span><span style="white-space:normal">${b}</span></div>`;
 let h='<div class="h">EQ Overwatch</div>'+w('Players',esc(d.players))+w('Shared data',esc(d.data))+w('Downloads',esc(d.downloads))+w('Players since',esc(d.since||'—'))+w('Platinum looted',`<span class="amber">${esc(d.platinum)}</span>`)+w('Raid bosses',esc(d.raids));
 if(d.growth.length>1){const g=d.growth,nice=v=>{if(v<=1)return 1;const p=Math.pow(10,Math.floor(Math.log10(v)));for(const s of [1,2,2.5,5,10])if(s*p>=v-1e-9)return s*p;return 10*p;},cmp=v=>v>=1e6?+(v/1e6).toFixed(1)+'M':v>=1e3?+(v/1e3).toFixed(1)+'k':String(+v.toFixed(1));
  const L=32,R=32,W=340,H=104,T=6,cw=W-L-R,ch=H-T-4,bw=cw/g.length,mk=nice(Math.max(...g.map(w=>w.kills))),mp=nice(Math.max(...g.map(w=>w.players)));
  const ax=[0,.5,1].map(f=>{const y=T+ch-f*ch;return `<line x1="${L}" x2="${L+cw}" y1="${y}" y2="${y}" stroke="#fff" stroke-opacity="${f?0.1:0.25}"/><text x="${L-3}" y="${y+3}" text-anchor="end" font-size="9" fill="#a9a3ff">${cmp(mk*f)}</text><text x="${L+cw+3}" y="${y+3}" font-size="9" fill="#7fd17f">${cmp(mp*f)}</text>`;}).join('');
  const bars=g.map((w,i)=>{const bh=Math.max(1,w.kills/mk*ch);return `<rect x="${L+i*bw+1}" y="${T+ch-bh}" width="${Math.max(1,bw-2)}" height="${bh}" rx="2" fill="#6c63ff" fill-opacity="0.6"><title>${esc(w.start)}: ${n0(w.kills)} kills, ${n0(w.players)} players</title></rect>`;}).join('');
  const line=g.map((w,i)=>`${(L+i*bw+bw/2).toFixed(1)},${(T+ch-w.players/mp*ch).toFixed(1)}`).join(' ');
  h+=`<div class="h">Growth</div><div class="t" style="margin:0 4px 4px"><span style="color:#a9a3ff">■</span> Kills per week (left) <span class="green">— Players all time (right)</span></div><svg viewBox="0 0 ${W} ${H}" style="width:100%;height:auto;display:block">${ax}${bars}<polyline points="${line}" fill="none" stroke="#7fd17f" stroke-width="2"/></svg><div class="t" style="display:flex;justify-content:space-between;margin:2px ${R}px 0 ${L}px"><span>${esc(g[0].start)}</span><span>${esc(g[g.length-1].start)}</span></div>`;}
 if(d.heat.length==168){const days=['Mon','Tue','Wed','Thu','Fri','Sat','Sun'];let c='';
  for(let r=0;r<7;r++){c+=`<div class="t" style="font-size:10px;line-height:11px">${days[r]}</div>`;for(let i=0;i<24;i++){const x=d.heat[r*24+i];c+=`<div title="${esc(x.t)}" style="height:11px;border-radius:2px;background:#6c63ff;opacity:${x.s}"></div>`;}}
  h+=`<div class="h">Busiest Times <span class="t" style="font-weight:normal">kills, your local time</span></div><div style="display:grid;grid-template-columns:26px repeat(24,1fr);gap:2px">${c}</div><div class="t" style="display:flex;justify-content:space-between;font-size:10px;margin:3px 0 0 28px"><span>12a</span><span>3a</span><span>6a</span><span>9a</span><span>12p</span><span>3p</span><span>6p</span><span>9p</span></div>`;}
 if(d.servers.length){const th=(t,i)=>`<th class="t" style="font-weight:normal;padding:3px ${i?'0 3px 10px':'10px 3px 0'};text-align:${i?'right':'left'}">${t}</th>`,td=(v,i)=>`<td style="padding:4px ${i?'0 4px 10px':'10px 4px 0'};text-align:${i?'right':'left'}">${esc(v)}</td>`;
  h+='<div class="h">By Server</div><div style="overflow-x:auto;-webkit-overflow-scrolling:touch;max-width:100%"><table style="border-collapse:collapse;white-space:nowrap;font-size:13px"><tr>'+['Server','Players Today','Players All Time','Kills','Drops','Items','Leveling Hours','Tasks'].map(th).join('')+'</tr>'
   +d.servers.map(s=>'<tr style="border-top:1px solid #2c313a">'+[s.name,s.today,s.ever,s.kills,s.drops,s.items,s.hours,s.tasks].map(td).join('')+'</tr>').join('')+'</table></div>';}
 return h+`<div class="t" style="margin:14px 4px">${esc(d.status)}</div>`;},
async help(){if(!st.help)st.help=await get('help');const tabs=st.help.tabs;if(!tabs.length)return empty('No help pages.');
 const tab=tabs.find(t=>t.name==st.helpTab)||tabs[0];const page=tab.pages.find(p=>p.name==st.helpPage)||tab.pages[0];
 let h=chips(tabs.map(t=>[esc(t.name),esc(t.name)]),esc(tab.name),'ht');if(tab.pages.length>1)h+=chips(tab.pages.map(p=>[esc(p.name),esc(p.name)]),esc(page.name),'hp');
 return h+page.sections.map(x=>`<div class="h" style="font-size:15px">${esc(x.heading)}</div><div style="margin:0 4px 8px;line-height:1.45">${esc(x.text)}</div>`).join('');}
};
const bd=document.getElementById('bd'),stateEl=document.getElementById('state');
function nav(){document.getElementById('nav').innerHTML=Object.keys(views).map(k=>`<a href="#" data-tab="${k}" class="${k==st.tab?'on':''}"><svg viewBox="0 0 24 24">${icons[k]}</svg>${names[k]}</a>`).join('');}
let busy=false;
async function draw(scrollTop){if(busy)return;busy=true;const keep=bd.scrollTop;
 try{const h=await views[st.tab]();const typing=document.activeElement&&document.activeElement.id=='q';if(!typing){bd.innerHTML=h;bd.scrollTop=scrollTop?0:keep;}stateEl.textContent='● Live from your PC';stateEl.className='';}
 catch(e){stateEl.textContent='● Can’t reach your PC';stateEl.className='off';if(String(e.message)=='403')bd.innerHTML=empty('This link is not valid any more. Scan the QR code on Settings, Sharing again.');}
 finally{busy=false;}}
document.addEventListener('click',e=>{const t=e.target.closest('[data-tab],[data-act]');if(!t)return;e.preventDefault();
 if(t.dataset.tab){st.tab=t.dataset.tab;keep();nav();draw(true);return;}
 const a=t.dataset.act,v=t.dataset.v;
 if(a=='fight')st.fight=+v;if(a=='unfight')st.fight=null;if(a=='fv')st.fightView=v;if(a=='loot')st.loot=v;
 if(a=='char')st.char=v;if(a=='who')st.who=v;if(a=='pw')st.platWho=v;if(a=='pd')st.platDays=v;if(a=='unchar')st.char=null;if(a=='chat')st.chat=v;if(a=='ht'){st.helpTab=v;st.helpPage='';}if(a=='hp')st.helpPage=v;
 keep();if(a=='search')return;draw(a!='fv'&&a!='loot'&&a!='who');});
document.addEventListener('submit',async e=>{e.preventDefault();const q=document.getElementById('q').value.trim();if(!q)return;st.q=q;st.searching=true;document.getElementById('q').blur();draw();
 try{st.search=await get('search?q='+encodeURIComponent(q));}catch(_){st.search={status:'The search did not finish.',rows:[]};}st.searching=false;busy=false;draw();});
nav();draw(true);
setInterval(()=>{if(!document.hidden&&!(st.tab=='chat'&&st.chat=='search')&&st.tab!='help'&&st.tab!='community')draw();},2000);
</script></body></html>
""";
}
