/* GCMS design reference v8 – core: data, helpers, router, overlays */
const $=(s,r=document)=>r.querySelector(s),$$=(s,r=document)=>[...r.querySelectorAll(s)];
const money=n=>'₹'+Math.round(n).toLocaleString('en-IN');
const pad=n=>String(n).padStart(2,'0');
const fmt=s=>{s=Math.max(0,Math.floor(s));return pad(Math.floor(s/3600))+':'+pad(Math.floor(s%3600/60))+':'+pad(s%60)};
const esc=s=>String(s).replace(/[&<>"]/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));
const initials=n=>n.split(' ').map(x=>x[0]).join('').slice(0,2).toUpperCase();
const I={
 plus:'<path d="M12 5v14M5 12h14"/>',play:'<path d="M6 4l14 8-14 8z"/>',search:'<circle cx="11" cy="11" r="7"/><path d="M21 21l-4-4"/>',bell:'<path d="M6 8a6 6 0 0112 0c0 7 3 9 3 9H3s3-2 3-9M10 21h4"/>',x:'<path d="M18 6L6 18M6 6l12 12"/>',chev:'<path d="M6 9l6 6 6-6"/>',dl:'<path d="M12 3v12m0 0l-4-4m4 4l4-4M4 21h16"/>',
 dash:'<path d="M3 3h7v9H3zM14 3h7v5h-7zM14 12h7v9h-7zM3 16h7v5H3z"/>',floor:'<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/>',sess:'<circle cx="12" cy="13" r="8"/><path d="M12 9v4l3 2M9 2h6"/>',book:'<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M8 3v4M16 3v4M3 10h18"/>',dev:'<path d="M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z"/><path d="M9 12l2 2 4-4"/>',
 pos:'<path d="M6 2l-2 4v14h16V6l-2-4zM4 6h16M9 10a3 3 0 006 0"/>',food:'<path d="M5 3v8a3 3 0 003 3v7M8 3v6M11 3v8a3 3 0 01-3 3M17 3c-2 2-2 6 0 8v10"/>',price:'<path d="M20 12l-8 8-9-9V3h8zM7.5 7.5h.01"/>',offr:'<path d="M12 2l3 6 7 1-5 5 1 7-6-3-6 3 1-7-5-5 7-1z"/>',cash:'<rect x="2" y="6" width="20" height="12" rx="2"/><circle cx="12" cy="12" r="2.5"/>',
 mem:'<circle cx="9" cy="8" r="4"/><path d="M2 21a7 7 0 0114 0M17 3a4 4 0 010 8M22 21a7 7 0 00-5-6.7"/>',tour:'<path d="M8 21h8M12 17v4M7 4h10v5a5 5 0 01-10 0zM17 5h3v2a3 3 0 01-3 3M7 5H4v2a3 3 0 003 3"/>',game:'<rect x="2" y="7" width="20" height="10" rx="4"/><path d="M7 10v4M5 12h4M16 11h.01M18 13h.01"/>',
 rep:'<path d="M4 20V10M10 20V4M16 20v-8M22 20H2"/>',exp:'<path d="M6 2h12v20l-3-2-3 2-3-2-3 2zM9 8h6M9 12h6"/>',staff:'<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0116 0"/>',sec:'<path d="M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z"/>',set:'<circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3M5 5l2 2M17 17l2 2M19 5l-2 2M7 17l-2 2"/>',note:'<path d="M6 8a6 6 0 0112 0c0 7 3 9 3 9H3s3-2 3-9M10 21h4"/>',help:'<circle cx="12" cy="12" r="9"/><path d="M9.5 9a2.5 2.5 0 015 .5c0 1.5-2.5 2-2.5 3.5M12 17h.01"/>',
 lock:'<rect x="4" y="11" width="16" height="10" rx="2"/><path d="M8 11V7a4 4 0 018 0v4"/>',check:'<path d="M5 12l5 5 9-10"/>',edit:'<path d="M12 20h9M16.5 3.5a2.1 2.1 0 013 3L7 19l-4 1 1-4z"/>',trash:'<path d="M3 6h18M8 6V4h8v2M6 6l1 14h10l1-14"/>',clock:'<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',filter:'<path d="M3 5h18l-7 8v6l-4 2v-8z"/>',power:'<path d="M12 3v9M6.4 6.4a8 8 0 1011.2 0"/>',msg:'<path d="M21 12a8 8 0 01-11.6 7.1L3 21l1.9-6.4A8 8 0 1121 12z"/>',swap:'<path d="M7 4l-4 4 4 4M3 8h14M17 20l4-4-4-4M21 16H7"/>',pause:'<path d="M8 5v14M16 5v14"/>',user:'<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0116 0"/>'
};
const ico=(n,s)=>`<svg viewBox="0 0 24 24"${s?` style="width:${s}px;height:${s}px"`:''}>${I[n]||''}</svg>`;

/* ---------- data ---------- */
const ZONES=[['VIP lounge',120,'VIP'],['Gaming PCs',60,'PC'],['Consoles',100,'PS'],['Sim racing',150,'SIM']];
const D={stations:[],members:[],ended:[],notes:[],log:[],menu:[],cart:{}};
(function(){
 const mk=(id,zone,state,cust,min,rate)=>D.stations.push({id,zone,state,cust:cust||null,left:min?min*60:0,total:min?min*60:0,rate});
 mk('VIP-01','VIP lounge','free',0,0,120);mk('VIP-02','VIP lounge','busy','Arjun K',42,120);mk('VIP-03','VIP lounge','busy','Rahul M',80,120);mk('VIP-04','VIP lounge','free',0,0,120);
 const pc=[['busy','Sana',55],['lock'],['busy','Guest',30],['off'],['busy','Vikram',130],['free'],['low','Guest',4],['busy','Meera',50],['free'],['busy','Neha',20],['free'],['busy','Om',65]];
 pc.forEach((p,i)=>mk('PC-'+pad(i+1),'Gaming PCs',p[0],p[1],p[2],60));
 mk('PS5-01','Consoles','busy','Divya S',70,100);mk('PS5-02','Consoles','free',0,0,100);mk('XBX-01','Consoles','free',0,0,100);
 mk('SIM-01','Sim racing','busy','Kiran',35,150);mk('SIM-02','Sim racing','free',0,0,150);
 D.stations.forEach(s=>{if(s.state==='low')s.left=240});
 const M=[['Arjun K','Gold',20,1240,'98450 11223',58],['Divya S','Silver',640,420,'98765 43210',31],['Rahul M','Basic',110,90,'90030 55667',12],['Sana R','Gold',980,2310,'99400 22110',74],['Vikram P','Silver',350,760,'97890 33445',29],['Meera N','Basic',60,150,'96001 88990',9],['Neha T','Silver',520,610,'98400 70707',22],['Om S','Basic',0,40,'94440 12121',4],['Kiran B','Gold',1500,3120,'99620 45454',91],['Anita J','Basic',200,210,'98840 67676',15]];
 M.forEach((m,i)=>D.members.push({id:'M'+(100+i),name:m[0],tier:m[1],wallet:m[2],points:m[3],phone:m[4],visits:m[5]}));
 const F=[['Cola',40,'Drinks',48],['Water',20,'Drinks',90],['Cold coffee',70,'Drinks',30],['Energy drink',110,'Drinks',18],['Chips',30,'Snacks',9],['Maggi',70,'Snacks',25],['Burger',120,'Snacks',16],['Fries',80,'Snacks',22],['Sandwich',90,'Snacks',12],['1 h pack',60,'Time packs',99],['3 h pack',150,'Time packs',99],['Night Owl',399,'Time packs',99],['Headset hire',30,'Gear',8],['Mouse pad',250,'Gear',14]];
 F.forEach((f,i)=>D.menu.push({id:i,name:f[0],price:f[1],cat:f[2],stock:f[3]}));
 D.notes=[{id:1,t:'12:44',m:'PC-04 went offline',k:'Device',u:1},{id:2,t:'12:30',m:'Arjun K wallet below ₹50',k:'Billing',u:1},{id:3,t:'12:12',m:'New device PC-09 waiting for approval',k:'Device',u:1},{id:4,t:'11:50',m:'Stock low: Chips (9 left)',k:'Inventory',u:0},{id:5,t:'11:02',m:'Booking confirmed: Team Phoenix 18:00',k:'Booking',u:0},{id:6,t:'09:00',m:'Shift opened by Anita',k:'Shift',u:0}];
})();
const stn=id=>D.stations.find(s=>s.id===id);
const member=n=>D.members.find(m=>m.name===n);
const stState=s=>({free:'Available',busy:'In use',low:'Ending soon',off:'Offline',lock:'Locked'}[s]);
const stColor=s=>({free:'ok',busy:'primary',low:'warn',off:'faint',lock:'muted'}[s]);
const dotc=(c,pulse)=>`<i class="dot${pulse?' pulse':''}" style="--c:var(--${c})"></i>`;
const tag=(c,t,pulse)=>`<span class="tag">${dotc(c,pulse)}${t}</span>`;

/* ---------- overlays ---------- */
function toast(msg,type){const t=document.createElement('div');t.className='toast';t.style.setProperty('--c',`var(--${type||'ok'})`);t.innerHTML=esc(msg);$('#toasts').appendChild(t);setTimeout(()=>{t.classList.add('out');setTimeout(()=>t.remove(),300)},3200)}
function closeOv(){$$('.ov,.drawer').forEach(e=>e.remove())}
function modal({title,body,actions=[],wide,onMount}){const o=document.createElement('div');o.className='ov';
 o.innerHTML=`<div class="modal" ${wide?'style="width:min(760px,94vw)"':''}><header><h3>${title}</h3><button class="btn sm ico ghost" data-x>${ico('x')}</button></header><div class="mb">${body}</div><footer></footer></div>`;
 const f=$('footer',o);actions.forEach(a=>{const b=document.createElement('button');b.className='btn '+(a.cls||'');b.textContent=a.label;b.onclick=()=>{if(a.fn&&a.fn(o)===false)return;o.remove()};f.appendChild(b)});
 if(!actions.length)f.remove();
 o.onclick=e=>{if(e.target===o||e.target.closest('[data-x]'))o.remove()};document.body.appendChild(o);onMount&&onMount(o);return o}
function drawer({title,body,onMount}){$$('.drawer').forEach(d=>d.remove());const d=document.createElement('div');d.className='drawer';d.innerHTML=`<header><h3>${title}</h3><button class="btn sm ico ghost" data-x>${ico('x')}</button></header><div class="mb">${body}</div>`;
 $('[data-x]',d).onclick=()=>d.remove();document.body.appendChild(d);onMount&&onMount(d);return d}
function confirmDlg(title,msg,label,fn,danger=true){modal({title,body:`<p class="mut">${msg}</p>`,actions:[{label:'Cancel'},{label,cls:danger?'dng':'pri',fn}]})}

/* ---------- animation helpers ---------- */
function countUp(root){$$('[data-count]',root).forEach(el=>{const to=+el.dataset.count,pre=el.dataset.pre||'',suf=el.dataset.suf||'',dec=+(el.dataset.dec||0),t0=performance.now(),dur=900;
 const step=t=>{const p=Math.min(1,(t-t0)/dur),e=1-Math.pow(1-p,3),v=to*e;el.textContent=pre+(dec?v.toFixed(dec):Math.round(v).toLocaleString('en-IN'))+suf;if(p<1)requestAnimationFrame(step)};requestAnimationFrame(step)})}
function grow(root){requestAnimationFrame(()=>requestAnimationFrame(()=>{$$('[data-w]',root).forEach(e=>e.style.width=e.dataset.w+'%');$$('[data-h]',root).forEach(e=>e.style.height=e.dataset.h+'%');$$('[data-dash]',root).forEach(e=>e.setAttribute('stroke-dasharray',e.dataset.dash))}))}
function stagger(root){let i=0;$$('.kpis>*,.g2>*,.g2e>*,.g3>*,.g4>*,.view>.card',root).forEach(e=>{if(e.classList.contains('rise'))return;e.style.setProperty('--i',i++);e.classList.add('rise')})}
function bindTabs(root){$$('.tabs',root).forEach(t=>{const scope=t.dataset.scope?$(t.dataset.scope):root;t.onclick=e=>{const b=e.target.closest('button[data-t]');if(!b)return;$$('button',t).forEach(x=>x.classList.toggle('on',x===b));$$('[data-pane]',scope).forEach(p=>p.style.display=p.dataset.pane===b.dataset.t?'':'none');const f=$$('[data-pane]',scope).find(p=>p.dataset.pane===b.dataset.t);f&&f.classList.add('pop')}})}
function bindSwitches(root){$$('.sw',root).forEach(s=>s.onclick=()=>{s.classList.toggle('on');if(s.dataset.toast)toast(s.dataset.toast+(s.classList.contains('on')?' on':' off'),'info')})}
const sw=(on,label)=>`<i class="sw${on?' on':''}"${label?` data-toast="${label}"`:''}></i>`;
function donut(parts,size=150){const R=56,C=2*Math.PI*R;let off=0;return `<svg class="donut" viewBox="0 0 150 150" style="width:${size}px;height:${size}px"><circle cx="75" cy="75" r="${R}" stroke="#1d1d24"/>`+parts.map(p=>{const l=C*p.v/100,s=`<circle cx="75" cy="75" r="${R}" stroke="${p.c}" stroke-dasharray="0 ${C}" data-dash="${l-2} ${C-l+2}" stroke-dashoffset="${-off}"/>`;off+=l;return s}).join('')+`</svg>`}

/* ---------- shared business actions ---------- */
function startSessionModal(pre){const free=D.stations.filter(s=>s.state==='free'||s.state==='lock');
 modal({title:'Start session',body:`<div class="frow"><div class="fld"><label>Station</label><select id="ss-st">${free.map(s=>`<option ${s.id===pre?'selected':''}>${s.id}</option>`).join('')}</select></div>
 <div class="fld"><label>Customer</label><select id="ss-cu"><option>Guest</option>${D.members.map(m=>`<option>${m.name}</option>`).join('')}</select></div></div>
 <div class="fld"><label>Duration</label><div class="chips" id="ss-du">${[['30 min',30],['1 hour',60],['2 hours',120],['3 hours',180],['Open',0]].map((d,i)=>`<button class="chip${i==1?' on':''}" data-m="${d[1]}">${d[0]}</button>`).join('')}</div></div>
 <div class="fld"><label>Payment</label><div class="chips" id="ss-pay"><button class="chip on">Wallet</button><button class="chip">Cash</button><button class="chip">UPI</button><button class="chip">Pay later</button></div></div>
 <div class="kv"><span>Estimated</span><b class="num" id="ss-est" style="font-size:22px"></b></div>`,
 actions:[{label:'Cancel'},{label:'Start session',cls:'pri',fn:o=>{const id=$('#ss-st',o).value,s=stn(id);if(!s){toast('No free station','bad');return false}const m=+$('#ss-du .on',o).dataset.m;s.state='busy';s.cust=$('#ss-cu',o).value;s.total=s.left=(m||600)*60;toast(`Session started on ${id} for ${s.cust}`);rerender()}}],
 onMount:o=>{const est=()=>{const s=stn($('#ss-st',o).value),m=+$('#ss-du .on',o).dataset.m;$('#ss-est',o).textContent=s?(m?money(s.rate*m/60):'Open · '+money(s.rate)+'/h'):'—'};
  $$('.chips',o).forEach(c=>c.onclick=e=>{const b=e.target.closest('.chip');if(!b)return;$$('.chip',c).forEach(x=>x.classList.toggle('on',x===b));est()});$('#ss-st',o).onchange=est;est()}})}
function extendModal(id){const s=stn(id);modal({title:'Extend '+id,body:`<p class="mut" style="margin-bottom:14px">${s.cust} · ${fmt(s.left)} left</p><div class="chips" id="ex">${[15,30,60,120].map((m,i)=>`<button class="chip${i==1?' on':''}" data-m="${m}">+${m} min</button>`).join('')}</div><div class="kv" style="margin-top:14px"><span>Extra charge</span><b id="ex-c" class="num" style="font-size:20px">${money(s.rate/2)}</b></div>`,
 actions:[{label:'Cancel'},{label:'Extend',cls:'pri',fn:o=>{const m=+$('#ex .on',o).dataset.m;s.left+=m*60;s.total+=m*60;if(s.state==='low')s.state='busy';toast(`${id} extended by ${m} min`);rerender()}}],
 onMount:o=>$('#ex',o).onclick=e=>{const b=e.target.closest('.chip');if(!b)return;$$('.chip',o).forEach(x=>x.classList.toggle('on',x===b));$('#ex-c',o).textContent=money(s.rate*b.dataset.m/60)}})}
function endModal(id){const s=stn(id),used=(s.total-s.left)/3600,amt=Math.max(s.rate*.25,used*s.rate);confirmDlg('End session on '+id,`${s.cust} used ${fmt(s.total-s.left)}. Bill: <b style="color:var(--ink)">${money(amt)}</b> (+18% GST). The station will lock.`,'End & bill',()=>{D.ended.unshift({id,cust:s.cust,amt,at:new Date().toTimeString().slice(0,5),dur:fmt(s.total-s.left)});s.state='lock';s.cust=null;s.left=0;toast(`${id} ended · ${money(amt*1.18)} billed`,'info');rerender()})}
function bookingModal(){modal({title:'New booking',body:`<div class="frow"><div class="fld"><label>Customer</label><input placeholder="Name or phone"></div><div class="fld"><label>Seats</label><select><option>PC-01 to PC-05</option><option>VIP-03</option><option>PS5-02</option><option>SIM-01</option></select></div></div><div class="frow"><div class="fld"><label>Date</label><input type="date" value="2026-12-10"></div><div class="fld"><label>Start time</label><input type="time" value="20:00"></div></div><div class="frow"><div class="fld"><label>Duration</label><select><option>1 hour</option><option>2 hours</option><option selected>3 hours</option></select></div><div class="fld"><label>Deposit</label><input value="₹200"></div></div>`,actions:[{label:'Cancel'},{label:'Create booking',cls:'pri',fn:()=>{toast('Booking created');D.notes.unshift({id:Date.now(),t:'now',m:'New booking created',k:'Booking',u:1})}}]})}

/* ---------- router ---------- */
const PAGES={},ORDER=[['Operations',['dash','floor','sess','book','dev']],['Sales',['pos','food','price','offr','cash']],['Customers',['mem','tour','game']],['Business',['rep','exp']],['Admin',['staff','sec','set','note','help']]];
const reg=(id,def)=>PAGES[id]=Object.assign({id},def);
let CUR='dash',REN=false;
function badge(id){if(id==='sess')return D.stations.filter(s=>s.state==='busy'||s.state==='low').length;if(id==='dev')return 1;if(id==='note')return D.notes.filter(n=>n.u).length;return 0}
function buildNav(){$('#nav').innerHTML=ORDER.map(([g,l])=>`<div class="g">${g}</div>`+l.filter(k=>PAGES[k]).map(k=>{const p=PAGES[k],b=badge(k);return `<a href="#/${k}" data-v="${k}" class="${k===CUR?'on':''}">${ico(p.ic||k)}${p.t}${b?`<em>${b}</em>`:''}</a>`}).join('')).join('')}
function render(first){const p=PAGES[CUR];if(!p)return;const m=$('#main');
 const acts=(p.act||[]).map((a,i)=>`<button class="btn ${a.cls||''}" data-a="${i}">${a.ic?ico(a.ic):''}${a.l}</button>`).join('');
 m.innerHTML=`<div class="view" id="page"><div class="head"><div><h1>${p.title||p.t}</h1><p>${typeof p.sub==='function'?p.sub():p.sub||''}</p></div><div class="ha">${typeof p.ha==='function'?p.ha():p.ha||''}${acts}</div></div><div id="body">${p.html()}</div></div>`;
 if(REN)$('#page').style.animation='none';
 $$('[data-a]',m).forEach(b=>b.onclick=()=>p.act[+b.dataset.a].fn());
 $('#crumb').textContent=p.t;document.title=p.t+' · GCMS Admin';
 const body=$('#body');bindTabs(body);bindSwitches(body);if(!REN){stagger(m)}countUp(body);grow(body);p.init&&p.init(body);
 $$('#nav a').forEach(a=>a.classList.toggle('on',a.dataset.v===CUR));buildNav()}
function rerender(){REN=true;const y=scrollY;render();scrollTo(0,y);REN=false}
function route(){const k=(location.hash.replace('#/','')||'dash');CUR=PAGES[k]?k:'dash';REN=false;scrollTo(0,0);render()}
function go(k){location.hash='#/'+k}

/* ---------- live tick ---------- */
function tick(){const d=new Date();$('#clock').textContent=pad(d.getHours())+':'+pad(d.getMinutes())+':'+pad(d.getSeconds());let changed=false;
 D.stations.forEach(s=>{if((s.state==='busy'||s.state==='low')&&!s.paused){s.left--;if(s.state==='busy'&&s.left<=300){s.state='low';changed=true;toast(`${s.id} ends in 5 minutes`,'warn');D.notes.unshift({id:Date.now()+s.id,t:'now',m:s.id+' ends in 5 minutes',k:'Session',u:1})}
  if(s.left<=0){s.state='lock';s.cust=null;changed=true;toast(`${s.id} session ended`,'info')}
  $$(`[data-left="${s.id}"]`).forEach(e=>e.textContent=fmt(s.left));$$(`[data-ring="${s.id}"]`).forEach(e=>e.setAttribute('stroke-dasharray',(339.3*Math.max(0,s.left/s.total)).toFixed(1)+' 339.3'))}});
 if(changed)rerender()}

/* ---------- command palette ---------- */
function palette(){const items=[...Object.values(PAGES).map(p=>({l:'Go to '+p.t,k:p.id,ic:p.ic||p.id,f:()=>go(p.id)})),{l:'Start session',k:'Action',ic:'play',f:()=>startSessionModal()},{l:'New booking',k:'Action',ic:'book',f:bookingModal},{l:'Take order',k:'Action',ic:'pos',f:()=>go('pos')},...D.members.map(m=>({l:'Member: '+m.name,k:m.tier,ic:'user',f:()=>{go('mem');setTimeout(()=>openMember(m.name),150)}})),...D.stations.map(s=>({l:'Station: '+s.id,k:stState(s.state),ic:'floor',f:()=>{go('floor');setTimeout(()=>window.selectSeat&&selectSeat(s.id),150)}}))];
 const o=document.createElement('div');o.className='ov';o.innerHTML=`<div class="pal"><input placeholder="Type a command, page, member or station…" autofocus><div id="pl" style="max-height:340px;overflow:auto"></div></div>`;document.body.appendChild(o);
 const inp=$('input',o),pl=$('#pl',o);let sel=0,cur=[];const draw=()=>{const q=inp.value.toLowerCase();cur=items.filter(i=>i.l.toLowerCase().includes(q)).slice(0,9);sel=Math.min(sel,Math.max(0,cur.length-1));pl.innerHTML=cur.map((i,n)=>`<div class="ri${n===sel?' on':''}" data-n="${n}">${ico(i.ic)}${i.l}<small>${i.k}</small></div>`).join('')||'<div class="empty">No results</div>'};
 const run=n=>{const i=cur[n];if(i){o.remove();i.f()}};
 inp.oninput=()=>{sel=0;draw()};inp.onkeydown=e=>{if(e.key==='ArrowDown'){sel=Math.min(cur.length-1,sel+1);draw();e.preventDefault()}else if(e.key==='ArrowUp'){sel=Math.max(0,sel-1);draw();e.preventDefault()}else if(e.key==='Enter')run(sel);else if(e.key==='Escape')o.remove()};
 pl.onclick=e=>{const r=e.target.closest('.ri');r&&run(+r.dataset.n)};o.onclick=e=>{if(e.target===o)o.remove()};draw();inp.focus()}

function boot(){
 if(/[?&]static/.test(location.search))document.documentElement.classList.add('static');
 document.body.innerHTML=`<aside><div class="brand"><i>G</i><div>GCMS<small>Gaming Cafe</small></div></div><nav id="nav"></nav><div class="me"><div class="av">JA</div><div>Jagadeshwaran<small>Owner · Morning shift</small></div></div></aside>
 <div class="wrap"><div class="bar"><div class="crumb">GCMS / <b id="crumb"></b></div><div class="sp"></div>
 <div class="search" id="srch">${ico('search')}Search stations, members, pages<kbd>Ctrl K</kbd></div><div class="shift">${dotc('ok',1)}Shift open · <span id="clock"></span></div>
 <button class="btn ico ghost" id="bell" title="Notifications">${ico('bell')}</button><button class="btn" id="tb-b">${ico('plus')}Booking</button><button class="btn" id="tb-o">${ico('plus')}Order</button><button class="btn pri" id="tb-s">${ico('play')}Start session</button></div>
 <main id="main"></main></div><div id="toasts"></div>`;
 $('#srch').onclick=palette;$('#bell').onclick=()=>go('note');$('#tb-b').onclick=bookingModal;$('#tb-o').onclick=()=>go('pos');$('#tb-s').onclick=()=>startSessionModal();
 let gk=0;addEventListener('keydown',e=>{const typing=/INPUT|TEXTAREA|SELECT/.test(e.target.tagName);if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='k'){e.preventDefault();palette()}else if(e.key==='Escape')closeOv();else if(!typing&&!e.ctrlKey&&!e.metaKey){const k=e.key.toLowerCase();if(k==='n'&&!$('.ov')){e.preventDefault();startSessionModal()}else if(k==='g')gk=Date.now();else if(k==='f'&&Date.now()-gk<900)go('floor')}});
 addEventListener('hashchange',route);buildNav();route();setInterval(tick,1000);tick()}
