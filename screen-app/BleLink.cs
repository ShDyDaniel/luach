// שליטה מהאייפון דרך בלוטוס (BLE) — הפרוטוקול וההצפנה, בלי תלות ב-Windows (נבדק גם במק).
// השידור עצמו (Windows) נמצא ב-BleServer.cs.
//
// בלי צימוד של Windows: אין שום חלון או הודעה על המסך. מי שאין לו את הסיסמה לא יכול לעשות כלום:
//   1. האייפון קורא את HELLO: גרסה, דגלים, גודל חתיכה, ומספר אקראי חד-פעמי (sN).
//   2. האייפון שולח 'A' + cN + HMAC(K, "auth"|sN|cN). K = PBKDF2(סיסמה, "luach-remote-v1") — אותו מפתח של השליטה דרך האינטרנט.
//      המחשב בודק ועונה 'a' + HMAC(K, "ok"|sN|cN) — כך גם האייפון יודע שזה המחשב האמיתי.
//   3. מפתחות לחיבור הזה בלבד: sess = HMAC(K, "luach-ble-v1"|sN|cN) → enc/mac.
//      כל הודעה: 'D' + מונה(4) + AES-256-CTR + HMAC-SHA256 (16 בתים). מונה שלא עולה = נדחה (נגד שידור חוזר).
// אם במחשב עוד אין מפתח (אף פעם לא הוקלדה בו הסיסמה): HELLO כולל מפתח ECDH זמני, והאייפון שולח
//   'P' + המפתח שלו + הסיסמה מוצפנת. המחשב בודק אותה מול הגיבוב ושומר את K (כמו כניסה ברשת המקומית).
// 5 ניסיונות שגויים = חסימה ל-30 שניות.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace LuachScreen
{
    sealed class BleClient
    {
        public string Id;
        public Action<byte[]> SendChunk;   // שולח חתיכה אחת (notify)
        public int NotifyChunk = 19;        // בתים לחתיכה (בלי בית הכותרת)
        internal byte[] sN, encKey, macKey;
        internal ECDiffieHellman ecdh;
        internal uint rxCtr, txCtr;
        internal bool authed;
        internal MemoryStream rx = new MemoryStream();
        internal readonly object sendLock = new object();
        public bool Authed => authed;
    }

    static class BleLink
    {
        public const int MaxMessage = 512 * 1024;
        const byte DirIn = 1, DirOut = 2;
        static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();
        static readonly List<BleClient> clients = new List<BleClient>();
        static int fails; static long blockedUntil;
        static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        // מוחלף בבדיקות
        public static Func<byte[]> GetKey = RemoteKey.Get;
        public static Func<string, bool> CheckPassword = LocalServer.CheckPassword;
        public static Action<string> SavePassword = RemoteKey.SaveFromPassword;

        static byte[] Rand(int n) { var b = new byte[n]; lock (Rng) Rng.GetBytes(b); return b; }
        static byte[] Cat(params byte[][] parts) { var o = new byte[parts.Sum(p => p.Length)]; int i = 0; foreach (var p in parts) { Buffer.BlockCopy(p, 0, o, i, p.Length); i += p.Length; } return o; }
        static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);
        static byte[] Hmac(byte[] key, byte[] data) { using (var h = new HMACSHA256(key)) return h.ComputeHash(data); }
        static bool Same(byte[] a, int ai, byte[] b, int len)
        {
            if (a.Length < ai + len || b.Length < len) return false;
            int d = 0; for (int i = 0; i < len; i++) d |= a[ai + i] ^ b[i]; return d == 0;
        }

        public static void Add(BleClient c) { lock (clients) { clients.RemoveAll(x => x.Id == c.Id); clients.Add(c); } }
        public static void Remove(string id) { lock (clients) clients.RemoveAll(x => x.Id == id); }
        public static BleClient Find(string id) { lock (clients) return clients.FirstOrDefault(x => x.Id == id); }
        public static int AuthedCount { get { lock (clients) return clients.Count(c => c.authed); } }

        /// <summary>תוכן מאפיין HELLO (כל קריאה = מספר חד-פעמי חדש, והחיבור הקודם מתבטל).</summary>
        public static byte[] Hello(BleClient c, int maxChunk)
        {
            bool hasKey = GetKey() != null;
            c.authed = false; c.encKey = c.macKey = null; c.rxCtr = c.txCtr = 0; c.rx.SetLength(0);
            c.sN = Rand(16);
            c.ecdh?.Dispose(); c.ecdh = null;
            var head = new byte[] { 1, (byte)(hasKey ? 1 : 0), (byte)(maxChunk >> 8), (byte)maxChunk };
            if (hasKey) return Cat(head, c.sN);
            c.ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var q = c.ecdh.ExportParameters(false).Q;
            return Cat(head, c.sN, new byte[] { 4 }, Pad32(q.X), Pad32(q.Y));
        }

        static byte[] Pad32(byte[] b) { if (b.Length == 32) return b; var o = new byte[32]; Buffer.BlockCopy(b, 0, o, 32 - b.Length, b.Length); return o; }

        /// <summary>חתיכה שהגיעה מהאייפון. בית ראשון: 0x80 = התחלה, 0x40 = סוף.</summary>
        public static void OnChunk(BleClient c, byte[] chunk)
        {
            if (chunk == null || chunk.Length < 1) return;
            byte f = chunk[0];
            if ((f & 0x80) != 0) c.rx.SetLength(0);
            if (c.rx.Length + chunk.Length > MaxMessage) { c.rx.SetLength(0); return; }
            c.rx.Write(chunk, 1, chunk.Length - 1);
            if ((f & 0x40) == 0) return;
            var msg = c.rx.ToArray(); c.rx.SetLength(0);
            try { OnMessage(c, msg); } catch (Exception ex) { Program.Log("ble: " + ex.Message); }
        }

        static bool Blocked(BleClient c)
        {
            if (Now() < blockedUntil) { Send(c, new byte[] { (byte)'x', 2 }); return true; }
            return false;
        }
        static void Fail(BleClient c, byte code)
        {
            if (++fails >= 5) { fails = 0; blockedUntil = Now() + 30000; }
            c.sN = null;
            Send(c, new byte[] { (byte)'x', code });
        }

        static void OnMessage(BleClient c, byte[] m)
        {
            if (m.Length == 0) return;
            switch ((char)m[0])
            {
                case 'A': // כניסה: cN(16) + הוכחה(32)
                {
                    if (Blocked(c)) return;
                    var key = GetKey();
                    if (key == null) { Send(c, new byte[] { (byte)'x', 3 }); return; }
                    if (c.sN == null || m.Length != 49) { Send(c, new byte[] { (byte)'x', 4 }); return; }
                    var cN = m.Skip(1).Take(16).ToArray();
                    var want = Hmac(key, Cat(Ascii("auth"), c.sN, cN));
                    if (!Same(m, 17, want, 32)) { Program.Log("ble: bad auth"); Fail(c, 1); return; }
                    fails = 0;
                    var sess = Hmac(key, Cat(Ascii("luach-ble-v1"), c.sN, cN));
                    c.encKey = Hmac(sess, Ascii("enc")); c.macKey = Hmac(sess, Ascii("mac"));
                    c.rxCtr = 0; c.txCtr = 0;
                    var ok = Hmac(key, Cat(Ascii("ok"), c.sN, cN));
                    c.sN = null; // חד-פעמי
                    c.authed = true;
                    Send(c, Cat(new byte[] { (byte)'a' }, ok));
                    Program.Log("ble: phone connected");
                    return;
                }
                case 'P': // הגדרה ראשונה: מפתח ECDH של האייפון(65) + סיסמה מוצפנת + תג(16)
                {
                    if (Blocked(c)) return;
                    if (c.ecdh == null || m.Length < 1 + 65 + 1 + 16 || m[1] != 4) { Send(c, new byte[] { (byte)'x', 4 }); return; }
                    byte[] z;
                    using (var peer = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = m.Skip(2).Take(32).ToArray(), Y = m.Skip(34).Take(32).ToArray() } }))
                        z = c.ecdh.DeriveKeyFromHash(peer.PublicKey, HashAlgorithmName.SHA256); // = SHA256(Z)
                    c.ecdh.Dispose(); c.ecdh = null;
                    var ek = Hmac(z, Ascii("enc")); var mk = Hmac(z, Ascii("mac"));
                    var ct = m.Skip(66).Take(m.Length - 66 - 16).ToArray();
                    if (!Same(m, m.Length - 16, Hmac(mk, Cat(c.sN ?? new byte[0], ct)), 16)) { Fail(c, 4); return; }
                    var pw = Utf8.GetString(Ctr(ek, Iv(DirIn, 0), ct));
                    if (!CheckPassword(pw)) { Program.Log("ble: bad setup password"); Fail(c, 1); return; }
                    fails = 0;
                    SavePassword(pw);
                    c.sN = null;
                    Send(c, new byte[] { (byte)'p', 1 }); // האייפון קורא HELLO מחדש ונכנס רגיל
                    return;
                }
                case 'D':
                {
                    if (!c.authed || m.Length < 1 + 4 + 16) return;
                    uint ctr = (uint)(m[1] << 24 | m[2] << 16 | m[3] << 8 | m[4]);
                    var ct = m.Skip(5).Take(m.Length - 5 - 16).ToArray();
                    var tag = Hmac(c.macKey, Cat(new[] { DirIn }, m.Skip(1).Take(4).ToArray(), ct));
                    if (!Same(m, m.Length - 16, tag, 16)) { Program.Log("ble: bad tag"); return; }
                    if (ctr <= c.rxCtr) { Program.Log("ble: replay ignored"); return; }
                    c.rxCtr = ctr;
                    Handle(c, Utf8.GetString(Ctr(c.encKey, Iv(DirIn, ctr), ct)));
                    return;
                }
            }
        }

        /// <summary>הודעה מפוענחת מהאייפון.</summary>
        static void Handle(BleClient c, string t)
        {
            if (t.Length == 0) return;
            var body = t.Substring(1);
            switch (t[0])
            {
                case 'C': // פקודות: שורה לכל פקודה
                    RemoteCloud.Execute(body.Split('\n').Where(x => x.Length > 0).Take(200));
                    return;
                case 'B': // שמירה: מפתח \n JSON
                {
                    int nl = body.IndexOf('\n'); if (nl < 0) return;
                    var k = body.Substring(0, nl);
                    var res = LocalServer.ApplyRemote(k, body.Substring(nl + 1));
                    SendText(c, "R" + k + "\n" + (res == null ? "bad" : res.Value ? "ok" : "old"));
                    return;
                }
                case 'G': // הכול
                    foreach (var k in new[] { "config", "msgs", "media", "status" }) SendText(c, "K" + k + "\n" + (LocalServer.GetRaw(k) ?? "null"));
                    SendText(c, "S" + RemoteCloud.StateJson(false));
                    return;
                case 'Q': // מצב
                    SendText(c, "S" + RemoteCloud.StateJson(false));
                    return;
            }
        }

        /// <summary>שינוי בלוח → לכל האייפונים המחוברים.</summary>
        public static void Broadcast(string k, string raw)
        {
            if (k == "cloud") return;
            List<BleClient> list; lock (clients) list = clients.Where(c => c.authed).ToList();
            foreach (var c in list) { try { SendText(c, "K" + k + "\n" + (raw ?? "null")); } catch { } }
        }

        public static void SendText(BleClient c, string text)
        {
            if (!c.authed) return;
            lock (c.sendLock)
            {
                var ctr = ++c.txCtr;
                var cb = new[] { (byte)(ctr >> 24), (byte)(ctr >> 16), (byte)(ctr >> 8), (byte)ctr };
                var ct = Ctr(c.encKey, Iv(DirOut, ctr), Utf8.GetBytes(text));
                var tag = Hmac(c.macKey, Cat(new[] { DirOut }, cb, ct));
                Send(c, Cat(new[] { (byte)'D' }, cb, ct, tag.Take(16).ToArray()));
            }
        }

        static void Send(BleClient c, byte[] msg)
        {
            lock (c.sendLock)
            {
                int n = Math.Max(8, c.NotifyChunk);
                for (int i = 0; i < msg.Length || i == 0; i += n)
                {
                    int len = Math.Min(n, msg.Length - i);
                    var ch = new byte[len + 1];
                    ch[0] = (byte)((i == 0 ? 0x80 : 0) | (i + n >= msg.Length ? 0x40 : 0));
                    Buffer.BlockCopy(msg, i, ch, 1, len);
                    c.SendChunk(ch);
                    if (msg.Length == 0) break;
                }
            }
        }

        /// <summary>בלוק מונה: כיוון(1) | מונה(4) | אפסים — 8 הבתים האחרונים סופרים בלוקים (כמו AES-CTR length:64 בדפדפן).</summary>
        static byte[] Iv(byte dir, uint ctr) => new byte[] { dir, (byte)(ctr >> 24), (byte)(ctr >> 16), (byte)(ctr >> 8), (byte)ctr, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

        public static byte[] Ctr(byte[] key, byte[] iv, byte[] data)
        {
            var o = new byte[data.Length];
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None; aes.Key = key;
                using (var enc = aes.CreateEncryptor())
                {
                    var block = (byte[])iv.Clone(); var ks = new byte[16]; ulong n = 0;
                    for (int i = 0; i < data.Length; i += 16)
                    {
                        for (int b = 0; b < 8; b++) block[15 - b] = (byte)(n >> (8 * b));
                        enc.TransformBlock(block, 0, 16, ks, 0); n++;
                        for (int j = 0; j < 16 && i + j < data.Length; j++) o[i + j] = (byte)(data[i + j] ^ ks[j]);
                    }
                }
            }
            return o;
        }
    }
}
