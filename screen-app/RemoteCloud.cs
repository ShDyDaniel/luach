// שליטה במחשב דרך האינטרנט (כשהאייפון לא באותה רשת): הפקודות עוברות דרך Firebase.
//
// אבטחה: כל אחד יכול לכתוב ל-Firebase, ולכן המחשב מבצע רק פקודות חתומות.
// החתימה היא HMAC-SHA256 במפתח שנגזר מהסיסמה (PBKDF2, מלח "luach-remote-v1").
// המפתח לא נמצא בקוד (המאגר ציבורי): המחשב לומד אותו פעם אחת כשמקלידים בו את הסיסמה
// (בהתקנה, בחלון Ctrl+Shift+Q, או בכניסה מהאייפון דרך הרשת המקומית), ושומר אותו מוצפן (DPAPI).
// נגד שידור חוזר: כל הודעה עם מספר רץ (seq) שחייב לעלות.
//
// מבנה ב-Firebase:
//   board/remote/q/<id>  = { seq, cmds: [...], sig }   ← האייפון מוסיף, המחשב מבצע ומוחק
//   board/remote/state   = { locked, remainMs, key, ts } ← המחשב מעדכן כל כמה שניות
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LuachScreen
{
    static class RemoteKey
    {
        const string Salt = "luach-remote-v1";
        static byte[] cached;
        static string KeyFile => Path.Combine(Program.DataDir, "remote.key");

        public static bool Has => Get() != null;

        public static byte[] Derive(string password)
        {
            using (var kdf = new Rfc2898DeriveBytes(password ?? "", Encoding.UTF8.GetBytes(Salt), 100000, HashAlgorithmName.SHA256))
                return kdf.GetBytes(32);
        }

        /// <summary>נקרא רק אחרי שהסיסמה נבדקה ונמצאה נכונה.</summary>
        public static void SaveFromPassword(string password)
        {
            try
            {
                var k = Derive(password);
                if (cached != null && cached.SequenceEqual(k)) return;
                Directory.CreateDirectory(Program.DataDir);
#if NETFRAMEWORK
                File.WriteAllBytes(KeyFile, ProtectedData.Protect(k, Encoding.UTF8.GetBytes(Salt), DataProtectionScope.LocalMachine));
#else
                File.WriteAllBytes(KeyFile, k); // בדיקות בלבד (לא Windows)
#endif
                cached = k;
                Program.Log("remote key saved");
            }
            catch (Exception ex) { Program.Log("remote key: " + ex.Message); }
        }

        public static byte[] Get()
        {
            if (cached != null) return cached;
            try
            {
                if (!File.Exists(KeyFile)) return null;
                var b = File.ReadAllBytes(KeyFile);
#if NETFRAMEWORK
                b = ProtectedData.Unprotect(b, Encoding.UTF8.GetBytes(Salt), DataProtectionScope.LocalMachine);
#endif
                return cached = b.Length == 32 ? b : null;
            }
            catch (Exception ex) { Program.Log("remote key load: " + ex.Message); return null; }
        }
    }

    static class RemoteCloud
    {
        static long lastSeq;
        static string lastError;
        static bool started;
        static JavaScriptSerializer Json() => new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };

        public static void Start()
        {
            if (started) return;
            started = true;
            new Thread(Loop) { IsBackground = true, Name = "remote-cloud" }.Start();
        }

        static void Loop()
        {
            while (true)
            {
                try
                {
                    if (RemoteKey.Has && !string.IsNullOrEmpty(Site.DatabaseUrl)) Listen();
                }
                catch (Exception ex) { if (ex.Message != lastError) Program.Log("remote cloud: " + (lastError = ex.Message)); } // בלי אינטרנט: פעם אחת, לא כל 5 שניות
                Thread.Sleep(5000);
            }
        }

        /// <summary>מאזין לשינויים ב-board/remote/q בזמן אמת (Firebase REST streaming).</summary>
        static void Listen()
        {
            var req = (HttpWebRequest)WebRequest.Create(Site.DatabaseUrl + "/board/remote/q.json");
            req.Accept = "text/event-stream";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 90000; // Firebase שולח keep-alive כל ~30 שניות
            req.AllowReadStreamBuffering = false;
            using (var res = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
            {
                bool first = true;
                string ev = null, line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.StartsWith("event:")) { ev = line.Substring(6).Trim(); continue; }
                    if (!line.StartsWith("data:")) continue;
                    var data = line.Substring(5).Trim();
                    if (ev == "cancel" || ev == "auth_revoked") return;
                    if (ev != "put" && ev != "patch") continue;
                    if (!(Json().DeserializeObject(data) is Dictionary<string, object> msg)) continue;
                    var path = msg.TryGetValue("path", out var p) ? p as string : "/";
                    msg.TryGetValue("data", out var d);
                    if (path == "/")
                    {
                        var all = d as Dictionary<string, object>;
                        if (first)
                        {
                            // מה שכבר היה בתור לפני שהתחברנו — ישן, לא מבצעים. רק מנקים.
                            first = false;
                            if (all != null)
                            {
                                foreach (var v in all.Values) lastSeq = Math.Max(lastSeq, SeqOf(v));
                                Delete("");
                            }
                            continue;
                        }
                        if (all != null) foreach (var kv in all.OrderBy(k => k.Key)) Handle(kv.Key, kv.Value);
                    }
                    else
                    {
                        var key = path.Trim('/');
                        if (ev == "patch" && d is Dictionary<string, object> pd) { foreach (var kv in pd.OrderBy(k => k.Key)) Handle(key.Length > 0 ? key + "/" + kv.Key : kv.Key, kv.Value); }
                        else if (!key.Contains("/")) Handle(key, d);
                    }
                    first = false;
                }
            }
        }

        static long SeqOf(object v) =>
            v is Dictionary<string, object> m && m.TryGetValue("seq", out var s) && s != null ? Convert.ToInt64(s) : 0;

        static void Handle(string id, object value)
        {
            if (!(value is Dictionary<string, object> m)) return; // מחיקה
            Delete(id);
            var seq = SeqOf(m);
            var cmds = (m.TryGetValue("cmds", out var c) ? c as object[] : null)?.Select(x => Convert.ToString(x)).ToList();
            var sig = m.TryGetValue("sig", out var sg) ? sg as string : null;
            var key = RemoteKey.Get();
            if (key == null || cmds == null || sig == null || cmds.Count == 0 || cmds.Count > 200) return;
            if (seq <= lastSeq) { Program.Log("remote cloud: old seq ignored"); return; }
            if (!Verify(key, seq, cmds, sig)) { Program.Log("remote cloud: bad signature ignored"); return; }
            lastSeq = seq;
            Execute(cmds);
        }

        /// <summary>מבצע פקודות מהאייפון (אחרי שאומתו): "S <פעולה> <דקות>" ללוח, והשאר עכבר/מקלדת.</summary>
        public static void Execute(IEnumerable<string> cmds)
        {
            var input = new List<string>();
            foreach (var cmd in cmds)
            {
                if (cmd.StartsWith("S "))
                {
                    var parts = cmd.Split(' ');
                    var action = parts.Length > 1 ? parts[1] : "";
                    int.TryParse(parts.Length > 2 ? parts[2] : "30", out var minutes);
                    if (action == "unlock" || action == "lock" || action == "reload" || action == "update")
                        LocalServer.ScreenCommand(action, Math.Min(240, Math.Max(1, minutes)) * 60000);
                }
                else if (LocalServer.IsValidCommand(cmd) && cmd != "p") input.Add(cmd);
            }
            if (input.Count > 0) Input.Run(input);
        }

        /// <summary>החתימה: HMAC-SHA256 של "seq\ncmd1\ncmd2..." (אותו דבר בדף remote.html).</summary>
        public static string Sign(byte[] key, long seq, IEnumerable<string> cmds)
        {
            using (var h = new HMACSHA256(key))
                return string.Concat(h.ComputeHash(Encoding.UTF8.GetBytes(seq + "\n" + string.Join("\n", cmds))).Select(b => b.ToString("x2")));
        }

        static bool Verify(byte[] key, long seq, List<string> cmds, string sig)
        {
            var want = Sign(key, seq, cmds);
            if (want.Length != sig.Length) return false;
            int diff = 0;
            for (int i = 0; i < want.Length; i++) diff |= want[i] ^ char.ToLowerInvariant(sig[i]);
            return diff == 0;
        }

        static void Delete(string id)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(Site.DatabaseUrl + "/board/remote/q" + (id.Length > 0 ? "/" + Uri.EscapeDataString(id) : "") + ".json");
                    req.Method = "DELETE";
                    req.Timeout = 10000;
                    using (req.GetResponse()) { }
                }
                catch { }
            });
        }

        /// <summary>המצב לאייפון (נקרא מהסנכרון כל 5 שניות).</summary>
        public static string StateJson(bool serverTs = true)
        {
            return $"{{\"present\":{(LocalServer.ScreenPresent ? "true" : "false")},\"locked\":{(LocalServer.ScreenLocked ? "true" : "false")},\"remainMs\":{LocalServer.ScreenRemainMs},\"key\":{(RemoteKey.Has ? "true" : "false")},\"cursorHidden\":{(Input.CursorHidden ? "true" : "false")},\"app\":{LocalServer.AppJson()},\"ts\":{(serverTs ? "{\".sv\":\"timestamp\"}" : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString())}}}";
        }
    }
}
