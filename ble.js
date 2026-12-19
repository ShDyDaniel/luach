/* חיבור בבלוטוס למחשב של המסך (LuachScreen) — לאייפון דרך הדפדפן Bluefy (Safari לא תומך בבלוטוס).
   בלי צימוד: כל ההגנה בהצפנה. המפתח K = PBKDF2(סיסמה, "luach-remote-v1") — אותו מפתח של השליטה דרך האינטרנט.
   הפרוטוקול מתועד ב-screen-app/BleLink.cs. */
(function(){
  "use strict";
  var SVC="c3f1a8e2-5b7d-4e19-9a64-2d8b0f7e1c53",HELLO="c3f1a8e2-5b7d-4e19-9a64-2d8b0f7e1c54",RX="c3f1a8e2-5b7d-4e19-9a64-2d8b0f7e1c55",TX="c3f1a8e2-5b7d-4e19-9a64-2d8b0f7e1c56";
  var PW_SALT="luach-screen-v1",PW_HASH="a0c0828e281aaab916ac06bcd1f482bfa3001530303abc4b83531693584d841e",KEY_SALT="luach-remote-v1";
  var S=window.crypto&&crypto.subtle,enc=new TextEncoder(),dec=new TextDecoder();
  var ERR={1:"bad",2:"wait",3:"nokey",4:"retry"};

  function hex(b){return Array.prototype.map.call(new Uint8Array(b),function(x){return ("0"+x.toString(16)).slice(-2);}).join("");}
  function unhex(h){var a=new Uint8Array(h.length/2);for(var i=0;i<a.length;i++)a[i]=parseInt(h.substr(i*2,2),16);return a;}
  function cat(){var n=0,i,o,p=0;for(i=0;i<arguments.length;i++)n+=arguments[i].length;o=new Uint8Array(n);for(i=0;i<arguments.length;i++){o.set(arguments[i],p);p+=arguments[i].length;}return o;}
  function asc(s){return enc.encode(s);}
  function rand(n){return crypto.getRandomValues(new Uint8Array(n));}
  function same(a,b){if(a.length!==b.length)return false;var d=0;for(var i=0;i<a.length;i++)d|=a[i]^b[i];return d===0;}
  function hmac(key,data){return S.importKey("raw",key,{name:"HMAC",hash:"SHA-256"},false,["sign"]).then(function(k){return S.sign("HMAC",k,data);}).then(function(b){return new Uint8Array(b);});}
  function iv(dir,ctr){var b=new Uint8Array(16);b[0]=dir;b[1]=ctr>>>24&255;b[2]=ctr>>>16&255;b[3]=ctr>>>8&255;b[4]=ctr&255;return b;}
  function ctrXor(key,ivb,data){return S.importKey("raw",key,{name:"AES-CTR"},false,["encrypt"]).then(function(k){return S.encrypt({name:"AES-CTR",counter:ivb,length:64},k,data);}).then(function(b){return new Uint8Array(b);});}
  function u32(n){return new Uint8Array([n>>>24&255,n>>>16&255,n>>>8&255,n&255]);}
  function pbkdf2(pw,salt){return S.importKey("raw",asc(pw),"PBKDF2",false,["deriveBits"]).then(function(k){return S.deriveBits({name:"PBKDF2",salt:asc(salt),iterations:100000,hash:"SHA-256"},k,256);}).then(function(b){return new Uint8Array(b);});}

  function supported(){return !!(navigator.bluetooth&&navigator.bluetooth.requestDevice&&S);}
  /* בודק סיסמה מול הגיבוב ומחזיר את המפתח (hex), או null */
  function keyFromPassword(pw){return pbkdf2(pw||"",PW_SALT).then(function(h){if(hex(h)!==PW_HASH)return null;return pbkdf2(pw,KEY_SALT).then(hex);});}

  /* opts: {keyHex, askPassword():Promise<string>, onMessage(text), onState(s)}  s = connecting | connected | lost | closed */
  function connect(opts){
    var key=unhex(opts.keyHex),dev,rxC,txC,closed=false,chunk=19;
    var encK=null,macK=null,txCtr=0,rxCtr=0,ready=false,buf=[],waiter=null,chain=Promise.resolve();
    var st=function(s){try{opts.onState&&opts.onState(s);}catch(e){}};

    function write(msg){ /* חתיכות: בית ראשון 0x80 התחלה, 0x40 סוף */
      var p=chain.then(function(){
        var w=rxC.writeValueWithResponse?rxC.writeValueWithResponse.bind(rxC):rxC.writeValue.bind(rxC),q=Promise.resolve();
        for(var i=0;i<msg.length;i+=chunk)(function(i){
          var part=msg.subarray(i,i+chunk),c=new Uint8Array(part.length+1);
          c[0]=(i===0?0x80:0)|(i+chunk>=msg.length?0x40:0);c.set(part,1);
          q=q.then(function(){return w(c);});
        })(i);
        return q;
      });
      chain=p.catch(function(){});return p;
    }
    function wait(){return new Promise(function(res,rej){waiter={res:res,rej:rej};setTimeout(function(){if(waiter&&waiter.res===res){waiter=null;rej(new Error("timeout"));}},8000);});}
    function onChunk(e){
      var v=new Uint8Array(e.target.value.buffer.slice(e.target.value.byteOffset,e.target.value.byteOffset+e.target.value.byteLength));
      if(!v.length)return;if(v[0]&0x80)buf=[];
      for(var i=1;i<v.length;i++)buf.push(v[i]);
      if(!(v[0]&0x40))return;var m=new Uint8Array(buf);buf=[];onMsg(m);
    }
    function onMsg(m){
      var t=String.fromCharCode(m[0]);
      if(t==="D"){if(!ready)return;
        var ctr=(m[1]<<24|m[2]<<16|m[3]<<8|m[4])>>>0,ct=m.subarray(5,m.length-16),tag=m.subarray(m.length-16);
        hmac(macK,cat([2],m.subarray(1,5),ct)).then(function(h){
          if(!same(h.subarray(0,16),tag)||ctr<=rxCtr)return;rxCtr=ctr;
          return ctrXor(encK,iv(2,ctr),ct).then(function(p){try{opts.onMessage&&opts.onMessage(dec.decode(p));}catch(e){console.error(e);}});
        });
        return;}
      if(waiter){var w=waiter;waiter=null;w.res(m);}
    }
    function readHello(){return rxHello.readValue().then(function(dv){var b=new Uint8Array(dv.buffer.slice(dv.byteOffset,dv.byteOffset+dv.byteLength));
      return {hasKey:!!(b[1]&1),chunk:Math.max(19,b[2]<<8|b[3]),sN:b.slice(4,20),pub:b.length>=85?b.slice(20,85):null};});}
    var rxHello;

    function fail(m){var code=m&&m[0]===0x78?ERR[m[1]]||"bad":"bad";var e=new Error(code);e.code=code;throw e;}
    function setup(h){ /* במחשב עוד אין מפתח: שולחים לו את הסיסמה מוצפנת ב-ECDH */
      return Promise.resolve(opts.askPassword?opts.askPassword():null).then(function(pw){
        if(!pw){var e=new Error("nokey");e.code="nokey";throw e;}
        return S.generateKey({name:"ECDH",namedCurve:"P-256"},true,["deriveBits"]).then(function(kp){
          return Promise.all([S.exportKey("raw",kp.publicKey),S.importKey("raw",h.pub,{name:"ECDH",namedCurve:"P-256"},false,[]).then(function(pk){return S.deriveBits({name:"ECDH",public:pk},kp.privateKey,256);})]);
        }).then(function(r){
          var pub=new Uint8Array(r[0]);
          return S.digest("SHA-256",r[1]).then(function(z){z=new Uint8Array(z);
            return Promise.all([hmac(z,asc("enc")),hmac(z,asc("mac"))]).then(function(k){
              return ctrXor(k[0],iv(1,0),asc(pw)).then(function(ct){
                return hmac(k[1],cat(h.sN,ct)).then(function(tag){var p=wait();write(cat([0x50],pub,ct,tag.subarray(0,16)));return p;});
              });
            });
          });
        }).then(function(m){if(m[0]!==0x70)fail(m);});
      });
    }
    function auth(){
      return readHello().then(function(h){chunk=h.chunk;
        if(!h.hasKey)return setup(h).then(auth);
        var cN=rand(16);
        return hmac(key,cat(asc("auth"),h.sN,cN)).then(function(proof){var p=wait();write(cat([0x41],cN,proof));return p;}).then(function(m){
          if(m[0]!==0x61)fail(m);
          return hmac(key,cat(asc("ok"),h.sN,cN)).then(function(ok){
            if(!same(ok,m.subarray(1,33))){var e=new Error("fake");e.code="fake";throw e;} /* לא המחשב שלנו */
            return hmac(key,cat(asc("luach-ble-v1"),h.sN,cN));
          });
        }).then(function(sess){return Promise.all([hmac(sess,asc("enc")),hmac(sess,asc("mac"))]);})
          .then(function(k){encK=k[0];macK=k[1];txCtr=0;rxCtr=0;ready=true;});
      });
    }
    function open(){
      ready=false;buf=[];st("connecting");
      return dev.gatt.connect().then(function(g){return g.getPrimaryService(SVC);}).then(function(s){
        return Promise.all([s.getCharacteristic(HELLO),s.getCharacteristic(RX),s.getCharacteristic(TX)]);
      }).then(function(c){rxHello=c[0];rxC=c[1];txC=c[2];if(!txC._luach){txC._luach=1;txC.addEventListener("characteristicvaluechanged",onChunk);}return txC.startNotifications();})
        .then(auth).then(function(){st("connected");});
    }
    var retryT=null;
    function lost(){if(closed)return;ready=false;st("lost");clearTimeout(retryT);retryT=setTimeout(function(){open().catch(function(e){if(e&&(e.code==="bad"||e.code==="fake")){api.close();return;}lost();});},2500);}

    var api={
      get name(){return dev&&dev.name||"";},
      get ready(){return ready;},
      send:function(text){
        if(!ready)return Promise.reject(new Error("offline"));
        var c=++txCtr;
        return ctrXor(encK,iv(1,c),enc.encode(text)).then(function(ct){
          return hmac(macK,cat([1],u32(c),ct)).then(function(tag){return write(cat([0x44],u32(c),ct,tag.subarray(0,16)));});
        });
      },
      close:function(){closed=true;clearTimeout(retryT);ready=false;try{dev&&dev.gatt.connected&&dev.gatt.disconnect();}catch(e){}st("closed");}
    };
    return navigator.bluetooth.requestDevice({filters:[{services:[SVC]}]}).then(function(d){
      dev=d;dev.addEventListener("gattserverdisconnected",lost);
      return open().catch(function(e){try{dev.gatt.disconnect();}catch(_){}closed=true;throw e;});
    }).then(function(){return api;});
  }

  window.LuachBle={supported:supported,connect:connect,keyFromPassword:keyFromPassword,
    /* הודעת שגיאה לאדם */
    errText:function(e){var c=e&&e.code||"";
      if(c==="bad")return "סיסמה שגויה";
      if(c==="wait")return "יותר מדי ניסיונות. נסה שוב בעוד חצי דקה.";
      if(c==="nokey")return "צריך סיסמה כדי להגדיר את החיבור בפעם הראשונה";
      if(c==="fake")return "ההתקן שנבחר הוא לא המחשב של הלוח";
      if(e&&(e.name==="NotFoundError"||/cancel/i.test(e.message||"")))return "";
      return "החיבור נכשל — לבדוק שהמחשב קרוב והבלוטוס שלו דלוק";}};
})();
