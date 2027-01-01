/* מבצע סדר וניקיון — מסך ההגרלה: כרטיס לכל משתתף, גלאי שהופך את הכרטיסים שמתחתיו ותופס את כל הזוכים יחד, ואז גלגל פרסים לכל זוכה.
   התוצאות נקבעות בפאנל (make) ונשמרות בהגדרות; הקובץ הזה רק מציג אותן, כך שכל המסכים מראים אותו דבר. */
(function(){
  "use strict";
  var W=1920,H=1080,TAU=Math.PI*2;
  var PRIZES=[["שובר לפיצה","pizza"],["פחית קולה","cola-can"],["הפתעה","?"],["דוריטוס","doritos"],["פחית פאנטה","fanta"],["כרטיס גירוד זהב","scratch-gold"],["הפתעה","?"],["ארטיק קראנץ׳","crunch"],["בקבוק קולה","cola"],["תפוצ׳יפס","chips"],["הפתעה","?"],["פיוז טי","fuze"],["קליק כריות","klik"],["כרטיס גירוד","scratch"]].map(function(p){return {n:p[0],i:p[1]};});
  function src(i){return !i||i==="?"?"":/^data:/.test(i)?i:"prizes/"+i+".png";}

  /* ---------- הגרלה ---------- */
  function rnd(n){ /* מספר אקראי הוגן 0..n-1 */
    var lim=Math.floor(4294967296/n)*n,a=new Uint32Array(1);do{crypto.getRandomValues(a);}while(a[0]>=lim);return a[0]%n;}
  function pick(list,k){var a=list.slice(),o=[];while(o.length<k&&a.length)o.push(a.splice(rnd(a.length),1)[0]);return o;}
  function parseNames(t){var seen={};return String(t||"").split(/[\n,;\t]+/).map(function(s){return s.replace(/\s+/g," ").trim();}).filter(function(s){if(!s||seen[s])return false;seen[s]=1;return true;});}
  function clean(prizes){return (prizes||[]).filter(function(x){return x&&x.n;}).map(function(x){var o={n:x.n,i:x.i||""};if(x.c!=null&&x.c!==""&&isFinite(x.c))o.c=Math.max(0,Math.min(100,+x.c));return o;});}
  function segments(prizes){var p=clean(prizes);if(!p.length)p=clean(PRIZES);p.forEach(function(x){delete x.c;});var o=p.slice();while(o.length<8)o=o.concat(p);return o;}
  /* הסיכוי של כל פרס (סכום 1). c = אחוז שנקבע בפאנל; פרסים בלי c מתחלקים שווה במה שנשאר */
  function chances(prizes){
    var p=clean(prizes),sum=0,free=0;p.forEach(function(x){if(x.c==null)free++;else sum+=x.c;});
    var rest=free?Math.max(0,100-sum)/free:0,w=p.map(function(x){return x.c==null?rest:x.c;}),t=w.reduce(function(a,b){return a+b;},0);
    return w.map(function(v){return t>0?v/t:1/w.length;});}
  function rnd01(){var a=new Uint32Array(2);crypto.getRandomValues(a);return ((a[0]>>>5)*67108864+(a[1]>>>6))/9007199254740992;}
  function weighted(w){var t=w.reduce(function(a,b){return a+b;},0),u=rnd01()*t,last=-1;for(var i=0;i<w.length;i++){if(!(w[i]>0))continue;last=i;if(u<w[i])return i;u-=w[i];}return last;}
  function make(names,prizes,count,repeat){
    var w=pick(names,count),pz=clean(prizes);if(!pz.length)pz=clean(PRIZES);
    var s=segments(pz),base=chances(pz),left=base.slice(),p=w.map(function(){
      if(!left.some(function(v){return v>0;}))left=base.slice(); /* יש יותר זוכים מפרסים — מתחילים מחדש */
      var k=weighted(left);if(!repeat)left[k]=0;
      return k+pz.length*rnd(s.length/pz.length);}); /* רשימה קצרה מופיעה בגלגל כמה פעמים — בוחרים אחת מהמשבצות של הפרס */
    return {w:w,s:s,p:p};
  }
  var HOPS=12,TRAVEL=520,DWELL=520,GATHER=1700,AIM=900,PULL=1700,LOCK=650,FLIP=520,HOLD=1900,OPEN=1100,SPIN=9000;
  function namesMs(){return GATHER+HOPS*(TRAVEL+DWELL)+AIM+PULL+LOCK+FLIP+HOLD+OPEN;}
  /* כמה זמן נמשך כל שלב (הפאנל נועל את הכפתור עד אז) */
  function stepMs(r){var n=r.w.length,s=r.step;if(s===2)return namesMs()+500;if(s>2&&s<3+n)return SPIN+1700;return 900;}

  /* ---------- קול ---------- */
  var ac=null,mute=true;
  function ctx(){if(mute)return null;try{ac=ac||new (window.AudioContext||window.webkitAudioContext)();if(ac.state==="suspended")ac.resume();return ac.state==="running"?ac:null;}catch(e){return null;}}
  function tone(f,at,len,vol,type,to){var c=ctx();if(!c)return;var o=c.createOscillator(),g=c.createGain(),t=c.currentTime+(at||0);o.type=type||"triangle";o.frequency.setValueAtTime(f,t);if(to)o.frequency.exponentialRampToValueAtTime(to,t+len);g.gain.setValueAtTime(0,t);g.gain.linearRampToValueAtTime(vol,t+.006);g.gain.exponentialRampToValueAtTime(.0008,t+len);o.connect(g);g.connect(c.destination);o.start(t);o.stop(t+len+.03);}
  var snd={tick:function(){tone(1500,0,.045,.13,"square",700);},beep:function(){tone(880,0,.09,.1,"sine",1320);},
    lock:function(){tone(440,0,.12,.2,"square");tone(880,.1,.28,.2,"triangle");},
    pull:function(){tone(180,0,1.5,.16,"sawtooth",760);tone(90,0,1.5,.14,"sine",380);},
    win:function(){[523,659,784,1047].forEach(function(f,i){tone(f,i*.11,.5,.2);tone(f/2,i*.11,.5,.1,"sine");});[659,784,1047].forEach(function(f){tone(f,.5,1.3,.13);});}};

  /* ---------- עזרי ציור ---------- */
  function cv(w,h){var c=document.createElement("canvas");c.width=w;c.height=h;return c;}
  function el(tag,cls,txt){var e=document.createElement(tag);if(cls)e.className=cls;if(txt!=null)e.textContent=txt;return e;}
  var FONT='"Heebo","Assistant","Segoe UI",Arial,sans-serif';
  function fitText(c,t,max,size,weight){do{c.font=weight+" "+size+"px "+FONT;if(c.measureText(t).width<=max)break;size-=3;}while(size>14);return size;}
  function gold(c,x0,y0,x1,y1){var g=c.createLinearGradient(x0,y0,x1,y1);[[0,"#fff3c0"],[.25,"#e9bd4d"],[.5,"#a86f12"],[.72,"#f2cf6c"],[1,"#8d5a0c"]].forEach(function(s){g.addColorStop(s[0],s[1]);});return g;}
  var ease=function(p){return p<.5?4*p*p*p:1-Math.pow(-2*p+2,3)/2;},clamp=function(v,a,b){return v<a?a:v>b?b:v;};
  function star(c,x,y,r){c.beginPath();for(var i=0;i<8;i++){var a=i*Math.PI/4-Math.PI/2,q=i%2?r*.27:r;c.lineTo(x+Math.cos(a)*q,y+Math.sin(a)*q);}c.closePath();}
  /* כרטיס: מלפנים דוגמה עם כוכב, ומאחור השם. לכל משתתף יש כרטיס אחד, והשם שלו לא מתחלף אף פעם */
  var PAPER=["#fbedb2","#fdf7e8","#d6e9f5","#f8d9d2"],CW=250,CH=142;
  function card(k,col,ink){
    var c=cv(Math.round((CW+24)*k),Math.round((CH+28)*k)),x=c.getContext("2d");x.scale(k,k);x.translate(12,10);
    x.shadowColor="rgba(0,0,0,.5)";x.shadowBlur=11*k;x.shadowOffsetY=5*k;x.fillStyle=gold(x,0,0,CW,CH);x.fillRect(0,0,CW,CH);x.shadowColor="transparent";
    x.fillStyle=col;x.fillRect(9,9,CW-18,CH-18);var g=x.createLinearGradient(0,0,CW*.4,CH);g.addColorStop(0,"rgba(255,255,255,.5)");g.addColorStop(.5,"rgba(255,255,255,0)");g.addColorStop(1,"rgba(80,50,10,.16)");x.fillStyle=g;x.fillRect(9,9,CW-18,CH-18);
    x.strokeStyle="rgba(60,40,20,.55)";x.lineWidth=1.6;x.strokeRect(14,14,CW-28,CH-28);ink(x);return c;}
  function backFace(ci){return card(1.3,["#8f1c1e","#1f5f70","#3a2a24","#b1741c"][ci],function(x){
    x.save();x.beginPath();x.rect(15,15,CW-30,CH-30);x.clip();x.strokeStyle="rgba(255,226,150,.2)";x.lineWidth=5;for(var y=0;y<CH+20;y+=17){x.beginPath();for(var i=0;i<=12;i++)x.lineTo(i*22,y+(i%2?11:0));x.stroke();}x.restore();
    x.translate(CW/2,CH/2);star(x,0,0,36);x.fillStyle="#fbe08a";x.fill();x.lineWidth=2.5;x.strokeStyle="#2b1a10";x.stroke();});}
  function nameFace(n,ci,k){return card(k,PAPER[ci],function(x){
    x.fillStyle="#2b2117";x.textAlign="center";x.textBaseline="middle";x.direction="rtl";var m=CW-44,w=n.split(" "),s=fitText(x,n,m,54,800);
    if(s<44&&w.length>1){ /* שם ארוך — בשתי שורות, בחלוקה הכי מאוזנת */
      var best=null;for(var i=1;i<w.length;i++){var a=w.slice(0,i).join(" "),b=w.slice(i).join(" "),q=Math.min(fitText(x,a,m,48,800),fitText(x,b,m,48,800));if(!best||q>best.q)best={q:q,a:a,b:b};}
      x.font="800 "+best.q+"px "+FONT;x.fillText(best.a,CW/2,CH/2-best.q*.52);x.fillText(best.b,CW/2,CH/2+best.q*.56);}
    else x.fillText(n,CW/2,CH/2+2);});}

  /* ---------- סגנון ---------- */
  var CHEV="url(\"data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='60' height='34'%3E%3Cpath d='M-2 27L15 10L30 25L45 10L62 27' fill='none' stroke='%23fff0ae' stroke-opacity='.62' stroke-width='5'/%3E%3C/svg%3E\")";
  var CSS="#raffle{position:fixed;inset:0;z-index:900;overflow:hidden;background:#3a0d10;direction:rtl;font-family:"+FONT+";opacity:0;transition:opacity .7s ease;cursor:none}#raffle[hidden]{display:none}#raffle.on{opacity:1}"+
  "#raffle *{box-sizing:border-box}"+
  ".rf-stage{position:absolute;left:50%;top:50%;width:1920px;height:1080px;margin:-540px 0 0 -960px}"+
  ".rf-frame{position:absolute;inset:0;background:"+CHEV+",linear-gradient(112deg,#e0b32c,#f7df82 16%,#b56a14 34%,#e9c23a 52%,#c07c17 68%,#f9e69a 82%,#c98e1e)}"+
  ".rf-in{position:absolute;inset:60px 64px;overflow:hidden;border:8px solid #2f211b;background:#4d1012}"+
  ".rf-rays{position:absolute;left:50%;top:50%;width:2300px;height:2300px;margin:-1150px;background:repeating-conic-gradient(rgba(255,150,60,.16) 0 7.5deg,transparent 7.5deg 15deg);animation:rfTurn 150s linear infinite}"+
  ".rf-vig{position:absolute;inset:0;background:radial-gradient(60% 74% at 34% 50%,rgba(190,84,30,.62),transparent 78%),radial-gradient(110% 110% at 50% 50%,transparent 52%,rgba(20,2,4,.62))}"+
  ".rf-line{position:absolute;inset:80px 84px;border:3px solid rgba(40,22,16,.72);pointer-events:none;z-index:1}"+
  "@keyframes rfTurn{to{transform:rotate(360deg)}}"+
  ".rf-scene{position:absolute;inset:0;transition:opacity .55s ease}.rf-scene.out{opacity:0}"+
  ".rf-scene canvas,.rf-fx{position:absolute;left:0;top:0}"+
  ".rf-fx{z-index:20;pointer-events:none}"+
  ".rf-gold{position:relative;display:inline-block;font-weight:900;line-height:1.08;white-space:nowrap;color:#f6cf66;background:linear-gradient(#fff6cf 12%,#f4cf63 46%,#cf8f22 54%,#f7dc86 86%);-webkit-background-clip:text;background-clip:text;-webkit-text-fill-color:transparent;filter:drop-shadow(0 3px 0 #2a0c08) drop-shadow(0 6px 0 rgba(42,12,8,.9)) drop-shadow(0 12px 16px rgba(0,0,0,.45))}"+
  ".rf-cream{color:#fdf3d7;font-weight:800;text-shadow:0 4px 0 rgba(42,12,8,.75),0 10px 22px rgba(0,0,0,.4)}"+
  ".rf-plq{position:relative;display:flex;align-items:center;justify-content:center;background:linear-gradient(100deg,#f3cf69,#a66a14 30%,#ffe9a0 55%,#b3761a 80%,#f0c95e);clip-path:polygon(26px 0,calc(100% - 26px) 0,100% 50%,calc(100% - 26px) 100%,26px 100%,0 50%)}"+
  ".rf-plq::before{content:'';position:absolute;inset:6px 9px;background:#33231d;clip-path:polygon(22px 0,calc(100% - 22px) 0,100% 50%,calc(100% - 22px) 100%,22px 100%,0 50%)}"+
  ".rf-plq>*{position:relative}"+
  ".rf-side{position:absolute;right:112px;top:112px;width:700px;height:856px;display:flex;flex-direction:column;align-items:center;justify-content:center;text-align:center;z-index:3}"+
  ".rf-top{position:absolute;left:0;right:0;top:92px;text-align:center;z-index:4}"+
  ".rf-spin{justify-content:flex-start;top:104px;height:880px}.rf-list{width:100%;display:grid;gap:12px}"+
  ".rf-row{position:relative;height:var(--rh);display:flex;align-items:center;justify-content:space-between;gap:16px;padding:0 30px;background:rgba(30,10,8,.62);border:3px solid rgba(240,201,94,.34);border-radius:14px;color:#fdf3d7;font-size:calc(var(--rh)*.44);white-space:nowrap;transition:background .4s}"+
  ".rf-row b{font-weight:800}.rf-row i{font-style:normal;font-weight:700;display:flex;align-items:center;gap:14px;height:82%;font-size:calc(var(--rh)*.3);color:#f6d98a}.rf-row u{text-decoration:none}.rf-row i img{height:100%;max-width:calc(var(--rh)*.9);object-fit:contain;filter:drop-shadow(0 4px 5px rgba(0,0,0,.5))}.rf-row .q{font-size:calc(var(--rh)*.66);font-weight:900;color:#f6cf66;line-height:1}"+
  ".rf-row.now{z-index:2;transform:scale(1.04);background:linear-gradient(#fff3c4,#f2c956 48%,#d89c2b 54%,#f3d071);border-color:#fff6d8;color:#33150c;box-shadow:0 0 0 5px rgba(60,20,8,.6),0 0 46px rgba(255,205,90,.6)}.rf-row.now b{font-weight:900}.rf-row.now i{color:#5a1a10}.rf-row.now .q{color:#a51d1a}"+
  ".rf-res{flex:1;width:100%;min-height:0;display:flex;flex-direction:column;align-items:center;justify-content:center}.rf-spin .rf-prz{flex:1;min-height:0;height:auto;width:100%;margin:18px 0 14px}.rf-spin .rf-prz img{height:100%;max-height:330px;max-width:460px}.rf-spin .rf-prz::before{width:700px;height:700px;margin:-350px}.rf-spin .rf-q{font-size:290px}"+
  ".rf-prz{height:390px;display:flex;align-items:center;justify-content:center;position:relative;margin:26px 0 30px}"+
  ".rf-prz img{max-width:520px;max-height:390px;height:390px;object-fit:contain;filter:drop-shadow(0 18px 22px rgba(0,0,0,.5));position:relative}"+
  ".rf-prz::before{content:'';position:absolute;left:50%;top:50%;width:900px;height:900px;margin:-450px;background:repeating-conic-gradient(rgba(255,224,130,.42) 0 10deg,transparent 10deg 20deg);-webkit-mask:radial-gradient(closest-side,#000 20%,transparent 78%);mask:radial-gradient(closest-side,#000 20%,transparent 78%);animation:rfTurn 40s linear infinite}"+
  ".rf-q{font-size:400px;line-height:.95}"+
  ".rf-cards{position:absolute;left:120px;right:120px;top:300px;bottom:130px;display:flex;justify-content:center;gap:30px;z-index:3}"+
  ".rf-card{flex:1;max-width:390px;padding:20px;background:"+CHEV+",linear-gradient(140deg,#e9bf45,#b5741a 45%,#f5d976 70%,#b87a1c);box-shadow:0 22px 40px rgba(0,0,0,.5);border:4px solid #fff3cf}"+
  ".rf-card>div{height:100%;background:linear-gradient(#dde5e8,#c8d2d7);border:3px solid #33231d;outline:3px solid #dde5e8;outline-offset:-9px;display:flex;flex-direction:column;align-items:center;justify-content:space-between;padding:26px 16px 24px;color:#33231d;text-align:center}"+
  ".rf-card b{font-size:54px;font-weight:900;line-height:1.06;min-height:115px;display:flex;align-items:center;justify-content:center;text-wrap:balance}.rf-card i{font-style:normal;font-weight:700;font-size:34px;white-space:nowrap}"+
  ".rf-card img{max-width:86%;height:290px;object-fit:contain;filter:drop-shadow(0 10px 12px rgba(0,0,0,.35))}.rf-card .q{font-size:260px;font-weight:900;line-height:290px;color:#b0241d}"+
  "@keyframes rfBulb{0%,100%{opacity:1}50%{opacity:.15}}"+
  "@media (prefers-reduced-motion:reduce){.rf-rays,.rf-prz::before{animation:none}}";

  var root=null,stage,fx,cur=null,curKey="",seen=null,still=false,raf=0,scene=null,parts=[],lastT=0;
  function build(){
    if(root)return;var st=el("style");st.textContent=CSS;document.head.appendChild(st);
    root=el("div");root.id="raffle";root.setAttribute("aria-live","polite");
    var fr=el("div","rf-frame");root.appendChild(fr);
    stage=el("div","rf-stage");stage.innerHTML='<div class="rf-frame"></div><div class="rf-in"><div class="rf-rays"></div><div class="rf-vig"></div></div><div class="rf-line"></div>';
    fx=cv(W,H);fx.className="rf-fx";stage.appendChild(fx);root.appendChild(stage);document.body.appendChild(root);
    fit();window.addEventListener("resize",fit);
  }
  function fit(){if(stage)stage.style.transform="scale("+Math.min(innerWidth/W,innerHeight/H)+")";}
  function shrink(e,max){var s=parseFloat(getComputedStyle(e).fontSize);while(e.scrollWidth>max&&s>18){s-=2;e.style.fontSize=s+"px";}}

  /* ---------- קונפטי ---------- */
  var CC=["#f2c84b","#b3241d","#2c7785","#fdf3d7","#33231d","#ffe08a"];
  function burst(x,y,n,pow){if(still)return;for(var i=0;i<n;i++){var a=Math.random()*TAU,v=(.25+Math.random()*.75)*(pow||1300);parts.push({x:x,y:y,vx:Math.cos(a)*v,vy:Math.sin(a)*v-420,r:Math.random()*TAU,vr:(Math.random()-.5)*14,w:10+Math.random()*16,h:7+Math.random()*9,c:CC[i%CC.length],t:0,l:2.4+Math.random()*1.6});}}
  function drawFx(dt){
    var c=fx.getContext("2d");if(!parts.length){if(fx.dataset.d){c.clearRect(0,0,W,H);delete fx.dataset.d;}return;}
    fx.dataset.d=1;c.clearRect(0,0,W,H);
    parts=parts.filter(function(p){p.t+=dt;p.vx*=Math.pow(.16,dt);p.vy=p.vy*Math.pow(.2,dt)+760*dt;p.x+=p.vx*dt;p.y+=p.vy*dt;p.r+=p.vr*dt;if(p.t>p.l||p.y>H+30)return false;
      c.save();c.globalAlpha=clamp((p.l-p.t)*2,0,1);c.translate(p.x,p.y);c.rotate(p.r);c.scale(1,Math.cos(p.t*9+p.r));c.fillStyle=p.c;c.fillRect(-p.w/2,-p.h/2,p.w,p.h);c.restore();return true;});
  }

  /* ---------- גלגל ---------- */
  var wheelCache={},RO=424,RD=366;
  function loadImg(u){return new Promise(function(ok){if(!u)return ok(null);var im=new Image();im.onload=function(){ok(im);};im.onerror=function(){ok(null);};im.src=u;});}
  function drawDisc(c,segs,imgs){
    var n=segs.length,a=TAU/n,k=c.width/(RD*2),x=c.getContext("2d");x.setTransform(k,0,0,k,c.width/2,c.width/2);x.clearRect(-RD,-RD,RD*2,RD*2);
    var alt=0,t=Math.tan(a/2);
    segs.forEach(function(s,i){
      x.save();x.rotate(i*a);x.beginPath();x.moveTo(0,0);x.arc(0,0,RD,-Math.PI/2-a/2,-Math.PI/2+a/2);x.closePath();
      var q=!s.i||s.i==="?",special=s.i==="?"||s.i==="scratch-gold",g=x.createRadialGradient(0,0,60,0,0,RD);
      var col=s.i==="?"?["#1d1413","#3b2b26"]:s.i==="scratch-gold"?["#c8922c","#d9c07a"]:(alt++%2?["#15495a","#2f8296"]:["#7d1518","#c23a36"]);
      g.addColorStop(0,col[0]);g.addColorStop(1,col[1]);x.fillStyle=g;x.fill();x.clip();
      if(s.i==="?"){x.strokeStyle="rgba(214,170,90,.17)";x.lineWidth=7;for(var y=-RD;y<-60;y+=30){x.beginPath();for(var z=-4;z<=4;z++)x.lineTo(z*22,y+(z%2?14:0));x.stroke();}}
      var rout=RD*.93,im=imgs[i];x.shadowColor="rgba(0,0,0,.5)";x.shadowBlur=14*k;x.shadowOffsetY=3*k;
      if(im){var asp=im.width/im.height,h=Math.min(rout*t/(asp/2+t),RD*.53),w=h*asp;x.restore();x.save();x.rotate(i*a);x.shadowColor="rgba(0,0,0,.45)";x.shadowBlur=12*k;x.imageSmoothingQuality="high";x.drawImage(im,-w/2,-rout+(RD*.53-h)*.28,w,h);}
      else if(s.i==="?"){x.fillStyle="#f0c95c";x.strokeStyle="#fff2bd";x.lineWidth=3;x.textAlign="center";x.textBaseline="alphabetic";var fs=Math.min(170,RD*.95*t*2);x.font="900 "+fs+"px "+FONT;x.fillText("?",0,-rout+fs*.86);x.strokeText("?",0,-rout+fs*.86);}
      else {x.translate(0,-rout*.66);x.rotate(-Math.PI/2);x.fillStyle="#fdf3d7";x.textAlign="center";x.textBaseline="middle";x.direction="rtl";fitText(x,s.n,RD*.52,46,800);x.fillText(s.n,0,0);}
      x.restore();
    });
    for(var i=0;i<n;i++){x.save();x.rotate((i+.5)*a);var g=x.createLinearGradient(-4,0,4,0);g.addColorStop(0,"#8d6420");g.addColorStop(.5,"#fbe39a");g.addColorStop(1,"#8d6420");x.fillStyle=g;x.fillRect(-3,-RD,6,RD-60);
      var b=x.createRadialGradient(-3,-RD+9,1,0,-RD+12,11);b.addColorStop(0,"#fffbe0");b.addColorStop(.5,"#e6c065");b.addColorStop(1,"#7d5511");x.fillStyle=b;x.beginPath();x.arc(0,-RD+12,10,0,TAU);x.fill();x.restore();}
    /* הכפתור שבמרכז */
    x.shadowColor="rgba(0,0,0,.55)";x.shadowBlur=20*k;x.fillStyle=gold(x,-76,-76,76,76);x.beginPath();x.arc(0,0,78,0,TAU);x.fill();x.shadowColor="transparent";
    var h=x.createRadialGradient(-18,-22,6,0,0,58);h.addColorStop(0,"#e5483f");h.addColorStop(1,"#7d0f12");x.fillStyle=h;x.beginPath();x.arc(0,0,57,0,TAU);x.fill();x.lineWidth=3;x.strokeStyle="#5f3d0a";x.stroke();
    star(x,0,0,42);x.fillStyle="#fbe08a";x.fill();x.lineWidth=3;x.strokeStyle="#33231d";x.stroke();
  }
  function rim(){ /* החישוק והנורות — לא מסתובבים */
    var c=cv(RO*2+60,RO*2+60),x=c.getContext("2d"),m=RO+30;x.translate(m,m);
    x.shadowColor="rgba(0,0,0,.6)";x.shadowBlur=26;x.shadowOffsetY=10;x.fillStyle=gold(x,-RO,-RO,RO,RO);x.beginPath();x.arc(0,0,RO,0,TAU);x.arc(0,0,RD-2,0,TAU,true);x.fill();x.shadowColor="transparent";
    x.fillStyle="#5a0f12";x.beginPath();x.arc(0,0,RO-14,0,TAU);x.arc(0,0,RD+14,0,TAU,true);x.fill();
    x.strokeStyle="#fff0b4";x.lineWidth=2.5;[RO-13,RD+14].forEach(function(r){x.beginPath();x.arc(0,0,r,0,TAU);x.stroke();});return c;}
  function bulbs(odd){var c=cv(RO*2+60,RO*2+60),x=c.getContext("2d"),m=RO+30,r=(RO+RD)/2;x.translate(m,m);
    for(var i=odd;i<36;i+=2){var a=i*TAU/36,px=Math.cos(a)*r,py=Math.sin(a)*r,g=x.createRadialGradient(px,py,2,px,py,22);g.addColorStop(0,"rgba(255,214,130,.95)");g.addColorStop(.4,"rgba(255,170,70,.45)");g.addColorStop(1,"rgba(255,140,40,0)");x.fillStyle=g;x.fillRect(px-22,py-22,44,44);x.fillStyle="#fff6d2";x.beginPath();x.arc(px,py,8.5,0,TAU);x.fill();}
    return c;}
  function pointer(){var c=cv(120,170),x=c.getContext("2d");x.translate(60,34);x.shadowColor="rgba(0,0,0,.5)";x.shadowBlur=12;x.shadowOffsetX=5;x.shadowOffsetY=6;
    x.fillStyle=gold(x,-34,0,34,30);x.beginPath();x.moveTo(-36,-8);x.quadraticCurveTo(0,-44,36,-8);x.lineTo(5,112);x.quadraticCurveTo(0,120,-5,112);x.closePath();x.fill();x.shadowColor="transparent";x.lineWidth=4;x.strokeStyle="#3a2410";x.stroke();
    x.fillStyle="#fbe39a";x.beginPath();x.arc(0,-3,24,0,TAU);x.fill();var g=x.createRadialGradient(-7,-10,2,0,-3,19);g.addColorStop(0,"#ff8a7c");g.addColorStop(.5,"#c3201e");g.addColorStop(1,"#6d0c0e");x.fillStyle=g;x.beginPath();x.arc(0,-3,18,0,TAU);x.fill();return c;}
  function wheel(segs,cx,cy){
    var b=el("div"),d=cv(Math.round(RD*2*1.35),Math.round(RD*2*1.35)),self={el:b,a:0,defl:0,n:segs.length};b.style.cssText="position:absolute;left:"+cx+"px;top:"+cy+"px;width:0;height:0;z-index:2";
    d.style.cssText="width:"+RD*2+"px;height:"+RD*2+"px;left:"+-RD+"px;top:"+-RD+"px;will-change:transform;border-radius:50%";b.appendChild(d);
    [rim(),bulbs(0),bulbs(1)].forEach(function(c,i){c.style.left=c.style.top=-(RO+30)+"px";if(i&&!still)c.style.animation="rfBulb 1.1s ease-in-out "+(i===2?"-.55s":"0s")+" infinite";b.appendChild(c);});
    var p=pointer();p.style.cssText="left:-60px;top:"+(-RO-52)+"px;transform-origin:60px 34px";b.appendChild(p);
    drawDisc(d,segs,[]);Promise.all(segs.map(function(s){return loadImg(src(s.i));}).concat(document.fonts?document.fonts.load("900 60px Heebo").catch(function(){}):[])).then(function(im){drawDisc(d,segs,im);});
    self.set=function(a){self.a=a;d.style.transform="rotate("+a+"deg)";};
    self.point=function(v){self.defl=v;p.style.transform="rotate("+v+"deg)";};
    self.phase=function(){var s=360/self.n;return (((self.a+s/2)%s)+s)%s/s;};
    return self;}

  /* ---------- סצנות: כל אחת מחזירה {el,tick(now,dt)} ---------- */
  function title(big,small){var d=el("div","rf-side");if(small)d.appendChild(small);d.appendChild(big);return d;}
  function sceneIntro(r){
    var s=el("div","rf-scene"),w=wheel(r.s,610,540);s.appendChild(w.el);
    var d=el("div","rf-side");d.style.gap="20px";
    var a=el("div","rf-cream","מבצע");a.style.fontSize="78px";var b=el("div","rf-gold",r.name||"סדר וניקיון");b.style.fontSize="118px";
    var g=el("div","rf-gold","הגרלה!");g.style.fontSize="220px";var p=el("div","rf-plq");p.style.cssText="width:600px;height:118px;margin-top:20px";var t=el("span","rf-cream",r.w.length===1?"זוכה אחד!":r.w.length+" זוכים!");t.style.fontSize="62px";p.appendChild(t);
    [a,b,g,p].forEach(function(x){d.appendChild(x);});s.appendChild(d);
    return {el:s,ready:function(){shrink(b,690);},tick:function(now,dt){w.set(w.a+dt*9);var ph=w.phase();w.point(ph>.8?-(ph-.8)/.2*16:w.defl*Math.pow(.0005,dt));}};
  }

  function sceneNames(r,anim,pool){
    var s=el("div","rf-scene"),c=cv(W,H),x=c.getContext("2d"),n=r.w.length;s.appendChild(c);c.style.clipPath="inset(68px 72px)";c.setAttribute("role","img");
    var top=el("div","rf-top"),h=el("div","rf-gold","מי הזוכים?");h.style.fontSize="104px";top.appendChild(h);s.appendChild(top);
    var names=pool.slice();r.w.forEach(function(w){if(names.indexOf(w)<0)names.push(w);});
    var N=names.length,size=clamp(Math.sqrt(17/N),.46,.95),CX=W/2,CY=590,RX=760,RY=318,backs=[0,1,2,3].map(backFace);
    var cards=names.map(function(nm,i){var a=Math.random()*TAU,q=Math.sqrt(.06+.94*Math.random()),wi=r.w.indexOf(nm),ci=i%4;
      return {nm:nm,win:wi,back:backs[i%4],face:nameFace(nm,ci,wi<0?1.3:2.5),x:CX+Math.cos(a)*q*RX,y:CY+Math.sin(a)*q*RY,vx:0,vy:0,r:(Math.random()-.5)*.9,vr:(Math.random()-.5)*.9,wa:Math.random()*TAU,
        sp:.55+Math.random()*.9,dir:Math.random()<.8?1:-1,z:Math.random(),zp:Math.random()*TAU,f:0,g:0,d:Math.random()*.5};});
    var wins=r.w.map(function(w){return cards[names.indexOf(w)];});
    /* איפה הזוכים יושבים: בתוך הגלאי, ואחר כך גדולים על המסך */
    function grid(cols,sc,cy,gap){return wins.map(function(_,i){var rows=Math.ceil(n/cols),row=Math.floor(i/cols),inRow=row===rows-1?n-cols*(rows-1):cols,col=i-row*cols;return {x:CX-(col-(inRow-1)/2)*(CW*sc+gap),y:cy+(row-(rows-1)/2)*(CH*sc+gap),s:sc};});}
    var inLens=n===1?grid(1,1.9,CY,0):n<4?grid(1,n===2?1.6:1.35,CY,18):grid(2,n===4?1.18:1.02,CY,18);
    var big=n===1?grid(1,3.9,610,0):n===2?grid(2,3,610,50):n===3?grid(3,2.12,610,36):n===4?grid(2,2.28,610,34):grid(3,2.02,610,34),R0=212,R1=n===1?300:360;
    var D={x:CX,y:-320,r:R0,on:0,gold:0},ph=anim?"gather":"end",t0=0,hop=0,from=null,tgt=null,prev=null,sim=1,sub=0;
    function setPh(p,now){ph=p;t0=now;from={x:D.x,y:D.y,r:D.r};}
    function pickCard(){ /* הנקודה הבאה של הגלאי: כרטיס אקראי ורחוק מהקודם, כך שהוא קופץ לכל הכיוונים */
      var best=null,bs=-1;cards.forEach(function(k){if(k===prev||k.win>=0||k.x<330||k.x>W-330||k.y<330||k.y>850)return;var d=Math.hypot(k.x-D.x,(k.y-D.y)*1.8),q=Math.min(d,620)*.6+Math.random()*420;if(q>bs){bs=q;best=k;}});
      prev=best||cards[Math.floor(Math.random()*N)];return prev;}
    function move(dt,now){ /* תנועה אקראית: סחיפה במערבולת, שוטטות, משבים ודחייה הדדית */
      var i,j,a,b,dx,dy,d,pull=ph==="pull"||ph==="lock"||ph==="flip"||ph==="hold"||ph==="open"||ph==="end",held=pull;
      if(Math.random()<dt*1.6){a=cards[Math.floor(Math.random()*N)];d=Math.random()*TAU;a.vx+=Math.cos(d)*520;a.vy+=Math.sin(d)*340;a.vr+=(Math.random()-.5)*5;}
      for(i=0;i<N;i++){a=cards[i];if(held&&a.win>=0)continue;
        dx=(a.x-CX)/RX;dy=(a.y-CY)/RY;d=Math.hypot(dx,dy)||.001;a.wa+=(Math.random()-.5)*dt*9;
        var w=a.sp*a.dir*(ph==="pull"?2.6:1)*.5,tx=-dy*RX*w+Math.cos(a.wa)*150,ty=dx*RY*w+Math.sin(a.wa)*105;
        if(d>.94){tx-=dx/d*(d-.94)*2600;ty-=dy/d*(d-.94)*1500;}
        if(pull||ph==="aim"){var ex=a.x-CX,ey=a.y-CY,e=Math.hypot(ex,ey)||1,far=ph==="aim"?300:R1+130*size;if(e<far){tx+=ex/e*(far-e)*5;ty+=ey/e*(far-e)*5;}}
        a.vx+=(tx-a.vx)*Math.min(1,dt*2.6);a.vy+=(ty-a.vy)*Math.min(1,dt*2.6);
        for(j=i+1;j<N;j++){b=cards[j];if(held&&b.win>=0)continue;dx=a.x-b.x;dy=(a.y-b.y)*1.6;d=Math.hypot(dx,dy);var min=CW*size*1.12;if(ph==="see"&&(a===tgt||b===tgt))min=330;if(d<min&&d>0){d=(min-d)/min*2300*dt/d;a.vx+=dx*d;a.vy+=dy*d*.6;b.vx-=dx*d;b.vy-=dy*d*.6;}}
        a.vr+=(-a.r*1.5-a.vr*.6+(Math.random()-.5)*7)*dt;a.x+=a.vx*dt;a.y+=a.vy*dt;a.r+=a.vr*dt;
        a.x=clamp(a.x,110,W-110);a.y=clamp(a.y,215,H-110);a.z=.5+.5*Math.sin(now/2600*a.sp+a.zp);}
    }
    function drawCard(k,extra){
      var sc=k.s||size*(.88+.24*k.z);if(extra)sc+=(1.34-sc)*extra;var q=Math.cos(Math.PI*k.f),im=q>=0?k.back:k.face,a=ph==="gather"?clamp(((performance.now()-t0)/GATHER-k.d)*2.4,0,1):1;if(a<=0)return;
      x.save();x.globalAlpha=a;x.translate(k.x,k.y-(1-a)*240);x.rotate(k.r);x.scale(sc*Math.max(.03,Math.abs(q)),sc);x.drawImage(im,-CW/2-12,-CH/2-10,CW+24,CH+28);x.restore();}
    function glass(now){var R=D.r,g=x.createRadialGradient(D.x,D.y,R*.8,D.x,D.y,R*1.4),on=D.on;x.save();x.globalAlpha=on;
      g.addColorStop(0,D.gold>.5?"rgba(255,222,120,.5)":"rgba(130,255,215,.3)");g.addColorStop(1,"rgba(130,255,215,0)");x.fillStyle=g;x.beginPath();x.arc(D.x,D.y,R*1.4,0,TAU);x.fill();
      g=x.createRadialGradient(D.x,D.y,10,D.x,D.y,R);g.addColorStop(0,"rgba(24,74,84,.72)");g.addColorStop(1,"rgba(6,26,32,.86)");x.fillStyle=g;x.beginPath();x.arc(D.x,D.y,R,0,TAU);x.fill();x.restore();}
    function ring(now){var R=D.r,gd=D.gold,lit=gd>.5?"#ffe68a":"#8ff5d4",q;x.save();x.globalAlpha=D.on;x.translate(D.x,D.y);
      x.save();x.beginPath();x.arc(0,0,R,0,TAU);x.clip();var sy=-R+now/520%1*R*2,sg=x.createLinearGradient(0,sy-60,0,sy);sg.addColorStop(0,"rgba(140,255,215,0)");sg.addColorStop(1,gd>.5?"rgba(255,232,150,.24)":"rgba(150,255,220,.3)");x.fillStyle=sg;x.fillRect(-R,sy-60,R*2,60);x.restore();
      x.lineWidth=24;x.strokeStyle=gold(x,-R,-R,R,R);x.beginPath();x.arc(0,0,R+10,0,TAU);x.stroke();x.lineWidth=3;x.strokeStyle="#3a2410";[R-2,R+23].forEach(function(v){x.beginPath();x.arc(0,0,v,0,TAU);x.stroke();});
      x.save();x.rotate(now/(gd>.5?320:900));x.lineWidth=8;x.strokeStyle=lit;x.setLineDash([42,58]);x.beginPath();x.arc(0,0,R+40,0,TAU);x.stroke();x.restore();
      x.fillStyle=lit;for(q=0;q<4;q++){x.save();x.rotate(q*Math.PI/2);x.beginPath();x.moveTo(-15,-R-72);x.lineTo(15,-R-72);x.lineTo(0,-R-44);x.fill();x.restore();}x.restore();}
    function finish(){cards.forEach(function(k){if(k.win>=0){var b=big[k.win];k.x=b.x;k.y=b.y;k.s=b.s;k.r=0;k.f=1;}});D.on=0;h.textContent=n===1?"יש לנו זוכה!":n+" הזוכים!";c.setAttribute("aria-label",r.w.join(", "));s.dataset.done="1";}
    return {el:s,cards:cards,lens:D,phase:function(){return ph;},ready:function(){if(!anim)finish();},
      tick:function(now,dt){
        if(!t0)t0=now;var e=now-t0,q,i,slow=ph==="see"?.3:1;
        sim+=(slow-sim)*Math.min(1,dt*10);move(dt*sim,now);
        if(ph==="gather"){if(e>=GATHER){setPh("go",now);tgt=pickCard();}}
        else if(ph==="go"){D.on=Math.min(1,D.on+dt*4);q=ease(clamp(e/TRAVEL,0,1));D.x=from.x+(clamp(tgt.x,300,W-300)-from.x)*q;D.y=from.y+(clamp(tgt.y,330,830)-from.y)*q;if(e>=TRAVEL){setPh("see",t0+TRAVEL);snd.beep();}}
        else if(ph==="see"){D.x+=(clamp(tgt.x,300,W-300)-D.x)*Math.min(1,dt*12);D.y+=(clamp(tgt.y,330,830)-D.y)*Math.min(1,dt*12);if(e>=DWELL){hop++;if(hop>=HOPS){tgt=null;setPh("aim",t0+DWELL);}else{setPh("go",t0+DWELL);tgt=pickCard();}}}
        else if(ph==="aim"){q=ease(clamp(e/AIM,0,1));D.x=from.x+(CX-from.x)*q;D.y=from.y+(CY-from.y)*q;D.r=from.r+(R1-from.r)*q;D.gold=q;if(e>=AIM){setPh("pull",t0+AIM);snd.pull();wins.forEach(function(k){k.p={x:k.x,y:k.y,r:k.r,s:size*(.88+.24*k.z),a:Math.random()<.5?-1:1};});}}
        else if(ph==="pull"){ /* ארבעת הכרטיסים נשאבים יחד לתוך הגלאי, עדיין הפוכים */
          D.r=R1+Math.sin(now/70)*5;wins.forEach(function(k,i){var v=ease(clamp((e-i*70)/(PULL-n*70-150),0,1)),to=inLens[i],ox=to.x-k.p.x,oy=to.y-k.p.y,bend=Math.sin(v*Math.PI)*.42*k.p.a;k.x=k.p.x+ox*v-oy*bend;k.y=k.p.y+oy*v+ox*bend*.55;k.s=k.p.s+(to.s-k.p.s)*v;k.r=k.p.r*(1-v)+Math.sin(v*Math.PI)*k.p.a*1.6;});
          if(e>=PULL){setPh("lock",t0+PULL);snd.lock();}}
        else if(ph==="lock"){D.r=R1-16*Math.sin(clamp(e/LOCK,0,1)*Math.PI);wins.forEach(function(k,i){k.r=Math.sin(now/26+i*2)*.035;});if(e>=LOCK){setPh("flip",t0+LOCK);snd.win();}}
        else if(ph==="flip"){D.r=R1;wins.forEach(function(k){k.f=ease(clamp(e/FLIP,0,1));k.r*=.8;});if(!sub&&e>FLIP/2){sub=1;burst(CX,CY,190,1500);}if(e>=FLIP){wins.forEach(function(k){k.f=1;k.r=0;});setPh("hold",t0+FLIP);}}
        else if(ph==="hold"){if(e>=HOLD){setPh("open",t0+HOLD);h.textContent=n===1?"יש לנו זוכה!":n+" הזוכים!";burst(CX-420,520,80,1100);burst(CX+420,520,80,1100);}}
        else if(ph==="open"){q=ease(clamp(e/OPEN,0,1));D.on=Math.max(0,1-e/420);D.r=R1+q*160;wins.forEach(function(k,i){var a=inLens[i],b=big[i];k.x=a.x+(b.x-a.x)*q;k.y=a.y+(b.y-a.y)*q;k.s=a.s+(b.s-a.s)*q;});if(e>=OPEN){ph="end";finish();}}
        /* כרטיס שהגלאי מעליו באמת מתהפך ומראה את השם שמאחוריו; כשהגלאי עוזב הוא חוזר */
        var scan=ph==="go"||ph==="see"||ph==="aim";
        cards.forEach(function(k){if(k.win>=0&&!scan&&ph!=="gather")return;var in_=scan&&ph!=="aim"&&D.on>.5&&Math.hypot(k.x-D.x,k.y-D.y)<D.r*.86;k.f=clamp(k.f+(in_?dt*7:-dt*9),0,1);if(k===tgt&&in_){k.r*=Math.pow(.004,dt);k.vr=0;}k.g+=((in_?(k===tgt?1:.3):0)-k.g)*Math.min(1,dt*10);});
        x.clearRect(0,0,W,H);
        for(i=0;i<7;i++){var R=.34+i*.11,a0=now/1000*(1.5-i*.13)+i*2.1;x.strokeStyle="rgba(255,214,140,.09)";x.lineWidth=7;x.beginPath();x.ellipse(CX,CY,RX*R*1.1,RY*R*1.1,0,a0,a0+1.7);x.stroke();}
        var late=ph==="pull"||ph==="lock"||ph==="flip"||ph==="hold"||ph==="open"||ph==="end",up=[],lo=cards.filter(function(k){if(late&&k.win>=0)return false;if(k.f>.02){up.push(k);return false;}return true;}).sort(function(a,b){return a.z-b.z;});
        lo.forEach(function(k){drawCard(k,k.g);});
        if(late){var v=ph==="pull"?clamp(e/PULL,0,1)*.4:ph==="end"||ph==="open"?.78:.5;x.fillStyle="rgba(24,4,6,"+v+")";x.fillRect(0,0,W,H);}
        if(D.on>.01)glass(now);
        up.sort(function(a,b){return a===tgt?1:b===tgt?-1:a.g-b.g;}).forEach(function(k){drawCard(k,k.g);});
        if(ph==="pull")wins.forEach(function(k){drawCard(k);});
        if(D.on>.01)ring(now);
        if(late&&ph!=="pull")wins.forEach(function(k){drawCard(k);});
      }};
  }

  function prizeBox(p){var d=el("div","rf-prz");if(src(p.i)){var im=el("img");im.src=src(p.i);im.alt="";d.appendChild(im);}else if(p.i==="?")d.appendChild(el("div","rf-gold rf-q","?"));else d.style.height="120px";return d;}
  function mini(p){if(src(p.i)){var im=el("img");im.src=src(p.i);im.alt="";return im;}return el("span","q",p.i==="?"?"?":"★");}
  function sceneSpin(r,i,anim){
    var s=el("div","rf-scene"),w=wheel(r.s,610,540),seg=360/r.s.length,pi=r.p[i],pz=r.s[pi],n=r.w.length;s.appendChild(w.el);
    var side=el("div","rf-side rf-spin"),list=el("div","rf-list"),box=el("div","rf-res"),rows=[];side.appendChild(list);side.appendChild(box);s.appendChild(side);
    list.style.setProperty("--rh",[150,132,116,100,84,72][n-1]+"px");
    r.w.forEach(function(nm,k){var d=el("div","rf-row"+(k<i?" won":k===i?" now":"")),b=el("b",null,nm),z=el("i");d.appendChild(b);d.appendChild(z);list.appendChild(d);rows.push(d);if(k<i)put(k);});
    function put(k){var z=rows[k].lastChild,p=r.s[r.p[k]];z.textContent="";z.appendChild(el("u",null,p.n));z.appendChild(mini(p));}
    var wait=el("div","rf-cream","ומה הפרס?");wait.style.fontSize="76px";box.appendChild(wait);
    var h=0,key=String(r.id)+i;for(var q=0;q<key.length;q++)h=(h*31+key.charCodeAt(q))>>>0;
    var end=-pi*seg+((h%1000)/1000-.5)*.52*seg+360*(anim?7:0),from=anim?-((h>>>8)%360):end,t0=0,over=false,last=null,lt=0;if(anim&&end-from<360*6)end+=360;
    function result(fast){over=true;box.textContent="";rows[i].classList.add("won");put(i);fitRow(rows[i]);
      var b=prizeBox(pz),pl=el("div","rf-plq"),t=el("span","rf-cream",pz.n);pl.style.cssText="width:640px;height:108px;margin:0 auto";t.style.fontSize="60px";t.style.whiteSpace="nowrap";pl.appendChild(t);box.appendChild(b);box.appendChild(pl);shrink(t,540);
      if(!fast&&box.animate){b.lastChild.animate([{transform:"scale(.1) rotate(-25deg)",opacity:0},{transform:"scale(1.15) rotate(4deg)",opacity:1,offset:.6},{transform:"none"}],{duration:800,easing:"ease-out"});pl.animate([{opacity:0,transform:"translateY(40px)"},{opacity:0,transform:"translateY(40px)",offset:.4},{opacity:1,transform:"none"}],{duration:900,easing:"ease-out"});snd.win();burst(1440,640,150,1200);burst(610,540,70,1100);}}
    function fitRow(d){var z=d.lastChild;shrink(d.firstChild,z.firstChild?390:620);if(z.firstChild)shrink(z.firstChild,170);}
    w.set(from);
    return {el:s,ready:function(){rows.forEach(fitRow);if(anim&&rows[i].animate)rows[i].animate([{transform:"scale(.9)",filter:"brightness(1)"},{transform:"scale(1.09)",filter:"brightness(1.5)",offset:.5},{transform:"scale(1.04)",filter:"brightness(1)"}],{duration:800,delay:250,easing:"ease-out"});if(!anim)result(true);},tick:function(now,dt){
      if(over){w.point(w.defl*Math.pow(.0005,dt));return;}
      if(!t0)t0=now+500;var p=clamp((now-t0)/(SPIN-500),0,1),ac=.07,v; /* האצה קצרה ואז האטה ארוכה */
      var tot=ac/2+(1-ac)/3.4;v=p<ac?(p*p/(2*ac))/tot:(ac/2+(1-ac)/3.4*(1-Math.pow(1-(p-ac)/(1-ac),3.4)))/tot;
      w.set(from+(end-from)*v);var b=Math.floor((w.a+seg/2)/seg),ph=w.phase();
      if(last!==null&&b!==last&&now-lt>45){lt=now;snd.tick();w.point(-24);}last=b;
      var tg=ph>.78?-(ph-.78)/.22*24:0;w.point(tg<w.defl?tg:w.defl+(tg-w.defl)*Math.min(1,dt*14));
      if(p>=1)result(false);}};
  }

  function sceneAll(r,anim){
    var s=el("div","rf-scene"),top=el("div","rf-top"),h=el("div","rf-gold",r.w.length===1?"מזל טוב לזוכה!":"מזל טוב לזוכים!");h.style.fontSize="140px";top.appendChild(h);s.appendChild(top);
    var box=el("div","rf-cards");s.appendChild(box);var bs=[];
    r.w.forEach(function(w,i){var p=r.s[r.p[i]],c=el("div","rf-card"),d=el("div"),b=el("b",null,w),t=el("i",null,p.n),im;if(src(p.i)){im=el("img");im.src=src(p.i);im.alt="";}else im=el("div","q",p.i==="?"?"?":"★");d.appendChild(b);d.appendChild(im);d.appendChild(t);c.appendChild(d);box.appendChild(c);bs.push(b,t);
      if(anim&&c.animate)c.animate([{opacity:0,transform:"translateY(120px) rotate(-8deg) scale(.7)"},{opacity:1,transform:"translateY(-14px) rotate(1.5deg) scale(1.03)",offset:.7},{opacity:1,transform:"none"}],{duration:900,delay:250+i*260,easing:"ease-out",fill:"backwards"});});
    var nextB=0,left=anim?7:0;
    return {el:s,ready:function(){bs.forEach(function(b){shrink(b,b.parentNode.clientWidth-44);});if(anim)snd.win();},tick:function(now){if(left>0&&now>nextB){nextB=now+900;left--;burst(300+Math.random()*1300,260+Math.random()*260,70,1000);}}};
  }

  /* ---------- הצגה ---------- */
  function loop(now){raf=0;if(!scene)return;var dt=Math.min(.05,(now-lastT)/1000||0);lastT=now;if(!document.hidden){scene.tick(now,dt);drawFx(dt);}if(!still)raf=requestAnimationFrame(loop);}
  function show(sc){
    var old=scene;scene=sc;parts=[];stage.insertBefore(sc.el,fx);sc.ready();
    if(old){old.el.classList.add("out");setTimeout(function(){old.el.remove();},600);}
    if(still){lastT=performance.now();scene.tick(lastT,.016);setTimeout(function(){if(scene===sc)scene.tick(performance.now(),.016);},500);}
    else if(!raf)raf=requestAnimationFrame(loop);
  }
  /* נקרא כמה פעמים בשנייה. r ריק = אין הגרלה. מחזיר true כשמסך ההגרלה מוצג */
  function render(r,pool,o){
    o=o||{};var on=!!(r&&r.step&&r.w&&r.w.length&&r.s&&r.p);
    if(!on){seen="";if(root&&root.classList.contains("on")){root.classList.remove("on");curKey="";var sc=scene;setTimeout(function(){if(curKey)return;if(sc)sc.el.remove();if(scene===sc)scene=null;parts=[];root.hidden=true;},750);}return false;}
    var key=r.id+"|"+r.step;if(key===curKey)return true;
    still=!!o.still;mute=still||o.sound===false;build();root.hidden=false;
    var anim=!still&&seen!==null; /* הדף נטען באמצע הגרלה: מציגים את התוצאה בלי להגריל שוב על המסך */
    seen=key;curKey=key;var n=r.w.length;
    show(r.step===1?sceneIntro(r):r.step===2?sceneNames(r,anim,pool||[]):r.step<3+n?sceneSpin(r,r.step-3,anim):sceneAll(r,anim));
    setTimeout(function(){if(curKey)root.classList.add("on");},40);
    return true;
  }
  function idle(){if(seen===null)seen="";}
  window.LuachRaffle={PRIZES:PRIZES,src:src,parseNames:parseNames,segments:segments,chances:chances,clean:clean,make:make,stepMs:stepMs,render:render,idle:idle,scene:function(){return scene;}};
})();
