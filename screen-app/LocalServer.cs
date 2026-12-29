// השרת המקומי המובנה (במקום luach-local.js — לא צריך Node.js).
// מגיש את הלוח ואת דף הניהול ברשת המקומית (פורט 8770), שומר את ההגדרות בקובץ,
// ומסנכרן עם Firebase בכל פעם שיש אינטרנט (last-write-wins, בדיוק כמו בדף).
// אותו API כמו luach-local.js, כך שהדף (index.html) לא צריך לדעת מי השרת.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace LuachScreen
{
    static class LocalServer
    {
        static readonly string[] Keys = { "config", "msgs", "media" };
        const int MaxBody = 25 * 1024 * 1024;
        const int SyncMs = 5000;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        static TcpListener listener;
        static volatile bool running;
        static readonly object gate = new object();
        static readonly Dictionary<string, string> state = new Dictionary<string, string>(); // מפתח -> JSON גולמי
        static readonly HashSet<string> dirty = new HashSet<string>();
        static readonly List<Sse> clients = new List<Sse>();
        static bool cloudOnline; static long cloudLastSync; static string cloudError = "";
        static Timer saveTimer, syncTimer, pingTimer, mediaTimer;
        static int syncing;
        static string StateFile => Path.Combine(Program.DataDir, "state.json");
        public static bool Listening { get; private set; }

        // ---------- חלון הלוח רץ בתהליך נפרד: הוא שואל כאן כל שנייה (screen/poll) ומקבל פקודות ----------
        static long screenSeen; static bool screenLocked = true; static long screenRemainMs;
        static long cmdSeq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); static string cmdAction = ""; static int cmdMs;
        public static bool ScreenPresent => Now() - Interlocked.Read(ref screenSeen) < 5000;
        public static bool ScreenLocked => screenLocked;
        public static long ScreenRemainMs => screenRemainMs;

        /// <summary>פקודה מהאייפון: unlock / lock / reload / update.</summary>
        public static void ScreenCommand(string action, int ms)
        {
            if (action == "update") { new Thread(() => AppUpdate.Run()) { IsBackground = true }.Start(); return; }
            if (action == "lock" && !ScreenPresent) { Setup.StartScreen(); return; } // הלוח סגור — פותחים אותו
            lock (gate) { cmdSeq++; cmdAction = action; cmdMs = ms; }
        }

        static JavaScriptSerializer Json() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
        static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public static void Start()
        {
            LoadState();
            Site.Init();
            try
            {
                listener = new TcpListener(IPAddress.IPv6Any, Program.Port);
                listener.Server.DualMode = true; // גם IPv4 (האייפון) וגם IPv6 (localhost)
                listener.Start();
                Listening = true;
            }
            catch (Exception ex)
            {
                // הפורט תפוס (למשל שרת ישן עדיין רץ) — הלוח עדיין ייפתח מ-localhost:8770
                Program.Log("server: " + ex.Message);
                return;
            }
            running = true;
            new Thread(AcceptLoop) { IsBackground = true, Name = "http" }.Start();
            syncTimer = new Timer(_ => SyncOnce(), null, 1000, SyncMs);
            mediaTimer = new Timer(_ => MediaStore.Clean(GetRaw("media"), GetRaw("config")), null, 10 * 60000, 3600000);
            pingTimer = new Timer(_ => { foreach (var c in Snapshot()) c.Send(": ping\n\n"); }, null, 15000, 15000);
            Site.StartUpdater();
        }

        public static void Stop()
        {
            running = false;
            try { listener?.Stop(); } catch { }
            FlushSave();
        }

        // ---------------- מצב ושמירה ----------------
        static void LoadState()
        {
            try
            {
                if (!File.Exists(StateFile)) return;
                var obj = Json().DeserializeObject(File.ReadAllText(StateFile, Utf8)) as Dictionary<string, object>;
                if (obj == null) return;
                foreach (var k in Keys.Concat(new[] { "status" }))
                    if (obj.TryGetValue(k, out var v) && v != null) state[k] = Json().Serialize(v);
            }
            catch (Exception ex) { Program.Log("state load: " + ex.Message); }
        }

        static void Persist()
        {
            lock (gate)
            {
                if (saveTimer == null) saveTimer = new Timer(_ => FlushSave(), null, 300, Timeout.Infinite);
                else saveTimer.Change(300, Timeout.Infinite);
            }
        }

        static void FlushSave()
        {
            try
            {
                string body;
                lock (gate)
                    body = "{" + string.Join(",", Keys.Concat(new[] { "status" }).Select(k => $"\"{k}\":" + (state.TryGetValue(k, out var v) ? v : "null"))) + "}";
                Directory.CreateDirectory(Program.DataDir);
                var tmp = StateFile + ".tmp";
                File.WriteAllText(tmp, body, Utf8);
                if (File.Exists(StateFile)) File.Replace(tmp, StateFile, null); else File.Move(tmp, StateFile);
            }
            catch (Exception ex) { Program.Log("state save: " + ex.Message); }
        }

        /// <summary>חותמת הזמן לפי הדף: config.updatedAt, ול-msgs/media השדה u.</summary>
        static double Stamp(string key, string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw == "null") return 0;
            try
            {
                if (Json().DeserializeObject(raw) is Dictionary<string, object> d &&
                    d.TryGetValue(key == "config" ? "updatedAt" : "u", out var v) && v != null)
                    return Convert.ToDouble(v);
            }
            catch { }
            return 0;
        }

        /// <summary>שומר ערך חדש אם הוא לא ישן מהקיים. false = הקיים חדש יותר.</summary>
        static bool Apply(string key, string raw, bool fromCloud)
        {
            lock (gate)
            {
                state.TryGetValue(key, out var cur);
                if (Stamp(key, raw) < Stamp(key, cur)) return false;
                state[key] = raw;
                if (fromCloud) dirty.Remove(key); else dirty.Add(key);
            }
            Persist();
            Broadcast(key, raw);
            return true;
        }

        // ---------------- SSE ----------------
        sealed class Sse
        {
            public NetworkStream Stream; public bool Dead;
            public void Send(string s)
            {
                if (Dead) return;
                try { lock (this) { var b = Utf8.GetBytes(s); Stream.Write(b, 0, b.Length); Stream.Flush(); } }
                catch { Dead = true; }
            }
        }

        static List<Sse> Snapshot() { lock (clients) { clients.RemoveAll(c => c.Dead); return clients.ToList(); } }
        static string Event(string k, string rawValue) => $"data: {{\"k\":\"{k}\",\"v\":{rawValue ?? "null"},\"t\":{Now()}}}\n\n";
        static void Broadcast(string k, string raw)
        {
            var e = Event(k, raw); foreach (var c in Snapshot()) c.Send(e);
            try { OnBroadcast?.Invoke(k, raw); } catch { }
        }
        /// <summary>כל שינוי בלוח (גם לבלוטוס).</summary>
        public static Action<string, string> OnBroadcast;
        public static string GetRaw(string k) { lock (gate) return state.TryGetValue(k, out var v) ? v : null; }
        /// <summary>שמירה מהאייפון (בלוטוס) — כמו POST /api/board/...; null = גוף לא תקין.</summary>
        public static bool? ApplyRemote(string key, string raw)
        {
            if (Array.IndexOf(Keys, key) < 0) return null;
            try { if (!(Json().DeserializeObject(raw) is Dictionary<string, object>)) return null; } catch { return null; }
            return Apply(key, raw, false);
        }
        static string CloudJson() => $"{{\"online\":{(cloudOnline ? "true" : "false")},\"lastSync\":{cloudLastSync},\"error\":{Str(cloudError)}}}";

        // ---------------- HTTP ----------------
        static void AcceptLoop()
        {
            while (running)
            {
                try
                {
                    var c = listener.AcceptTcpClient();
                    new Thread(() => HandleClient(c)) { IsBackground = true }.Start();
                }
                catch { if (!running) return; Thread.Sleep(200); }
            }
        }

        sealed class Req
        {
            public string Method, Path, Query = ""; public byte[] Body = new byte[0];
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public IPAddress Remote;
            public string Q(string name)
            {
                foreach (var part in Query.Split('&'))
                {
                    var kv = part.Split(new[] { '=' }, 2);
                    if (kv[0] == name) return kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
                }
                return null;
            }
            public string Text => Utf8.GetString(Body);
            public byte[] Rest; public long StreamLength; // העלאת סרטון: הגוף נקרא ישר לדיסק, לא לזיכרון
        }

        static void HandleClient(TcpClient c)
        {
            bool keepOpen = false;
            try
            {
                c.NoDelay = true;
                var s = c.GetStream();
                s.ReadTimeout = 20000;
                var req = ReadRequest(s);
                if (req == null) return;
                req.Remote = ((IPEndPoint)c.Client.RemoteEndPoint).Address;
                keepOpen = Route(req, s);
            }
            catch (Exception ex) { if (!(ex is IOException)) Program.Log("http: " + ex.Message); }
            finally { if (!keepOpen) c.Close(); }
        }

        static Req ReadRequest(NetworkStream s)
        {
            var buf = new byte[16384];
            var head = new MemoryStream();
            int end = -1;
            while (end < 0)
            {
                int n = s.Read(buf, 0, buf.Length);
                if (n <= 0) return null;
                head.Write(buf, 0, n);
                if (head.Length > 65536) return null;
                end = IndexOf(head.GetBuffer(), (int)head.Length, new byte[] { 13, 10, 13, 10 });
            }
            var all = head.ToArray();
            var lines = Encoding.ASCII.GetString(all, 0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            var req = new Req { Method = first[0].ToUpperInvariant() };
            var target = first[1];
            var qi = target.IndexOf('?');
            req.Path = qi >= 0 ? target.Substring(0, qi) : target;
            if (qi >= 0) req.Query = target.Substring(qi + 1);
            foreach (var l in lines.Skip(1))
            {
                var ci = l.IndexOf(':');
                if (ci > 0) req.Headers[l.Substring(0, ci).Trim()] = l.Substring(ci + 1).Trim();
            }
            if (req.Method == "POST" && req.Path == "/api/media/upload")
            {
                req.Headers.TryGetValue("Content-Length", out var sl);
                long.TryParse(sl, out req.StreamLength);
                req.Rest = all.Skip(end + 4).ToArray();
                return req;
            }
            if (req.Headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var len) && len > 0)
            {
                if (len > MaxBody) throw new IOException("too large");
                var body = new byte[len];
                int have = all.Length - (end + 4);
                Array.Copy(all, end + 4, body, 0, Math.Min(have, len));
                while (have < len)
                {
                    int n = s.Read(body, have, len - have);
                    if (n <= 0) throw new IOException("eof");
                    have += n;
                }
                req.Body = body;
            }
            return req;
        }

        static int IndexOf(byte[] hay, int len, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= len; i++)
            {
                int j = 0;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        static void Write(NetworkStream s, int code, string type, byte[] body, string extra = "", bool head = false)
        {
            var reason = code == 200 ? "OK" : code == 404 ? "Not Found" : code == 401 ? "Unauthorized" : code == 403 ? "Forbidden" : code == 429 ? "Too Many Requests" : code == 400 ? "Bad Request" : "Error";
            var h = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n{extra}\r\n";
            var hb = Encoding.ASCII.GetBytes(h);
            s.Write(hb, 0, hb.Length);
            if (!head && body.Length > 0) s.Write(body, 0, body.Length);
            s.Flush();
        }

        static void JsonOut(NetworkStream s, int code, string json) =>
            Write(s, code, "application/json; charset=utf-8", Utf8.GetBytes(json), "Cache-Control: no-store\r\n");

        static string Str(string v)
        {
            if (v == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (var ch in v)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4")); else sb.Append(ch); break;
                }
            }
            return sb.Append('"').ToString();
        }

        /// <summary>גרסת התוכנה, הגרסה האחרונה באתר ומצב עדכון — לדף הניהול ולדף השליטה.</summary>
        public static string AppJson() =>
            $"{{\"version\":{Str(AppUpdate.Current)},\"latest\":{Str(AppUpdate.Latest)},\"update\":{(AppUpdate.UpdateAvailable ? "true" : "false")},\"status\":{Str(AppUpdate.Status)},\"installed\":{(Program.IsInstalledCopy ? "true" : "false")},\"site\":{Site.Version},\"remoteKey\":{(RemoteKey.Has ? "true" : "false")},\"wifi\":{Str(WifiAp.Status)},\"ble\":{Str(BleServer.Status)}}}";

        static bool IsLoopback(IPAddress a) => IPAddress.IsLoopback(a) || (a.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(a.MapToIPv4()));

        /// <summary>מחזיר true אם החיבור נשאר פתוח (SSE).</summary>
        static bool Route(Req r, NetworkStream s)
        {
            var p = r.Path;
            if (p == "/api/stream" && r.Method == "GET")
            {
                var h = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-store\r\nConnection: keep-alive\r\n\r\nretry: 2000\n\n");
                s.Write(h, 0, h.Length);
                var cl = new Sse { Stream = s };
                lock (gate) foreach (var k in Keys.Concat(new[] { "status" })) cl.Send(Event(k, state.TryGetValue(k, out var v) ? v : null));
                cl.Send(Event("cloud", CloudJson()));
                lock (clients) clients.Add(cl);
                // מחכים עד שהדפדפן סוגר (קריאה מחזירה 0) — אז מסירים
                try { s.ReadTimeout = Timeout.Infinite; var b = new byte[64]; while (!cl.Dead && s.Read(b, 0, b.Length) > 0) { } } catch { }
                cl.Dead = true;
                return false;
            }
            var m = Regex.Match(p, "^/api/board/(config|msgs|media)$");
            if (m.Success && r.Method == "POST")
            {
                var raw = r.Text.Trim();
                try { if (!(Json().DeserializeObject(raw) is Dictionary<string, object>)) throw new Exception(); }
                catch { JsonOut(s, 400, "{\"error\":\"bad body\"}"); return false; }
                JsonOut(s, 200, $"{{\"applied\":{(Apply(m.Groups[1].Value, raw, false) ? "true" : "false")}}}");
                return false;
            }
            if (p == "/api/status" && r.Method == "POST")
            {
                bool fs = false;
                try { if (Json().DeserializeObject(r.Text) is Dictionary<string, object> d && d.TryGetValue("fs", out var v) && v is bool b) fs = b; } catch { }
                var st = $"{{\"online\":true,\"ts\":{Now()},\"fs\":{(fs ? "true" : "false")}}}";
                lock (gate) { state["status"] = st; dirty.Add("status"); }
                Broadcast("status", st);
                JsonOut(s, 200, "{\"ok\":true}");
                return false;
            }
            if (p == "/api/media/upload" && r.Method == "POST")
            {
                // כותרת מיוחדת: אתר זר לא יכול לשלוח אותה לכאן דרך הדפדפן
                if (!r.Headers.ContainsKey("X-Luach")) { JsonOut(s, 403, "{}"); return false; }
                try
                {
                    int at = 0;
                    var name = MediaStore.Save(r.Q("name"), r.StreamLength, buf =>
                    {
                        if (at >= r.Rest.Length) return s.Read(buf, 0, buf.Length);
                        int n = Math.Min(buf.Length, r.Rest.Length - at);
                        Buffer.BlockCopy(r.Rest, at, buf, 0, n); at += n; return n;
                    });
                    JsonOut(s, 200, $"{{\"url\":\"/media/{name}\",\"hevc\":{(MediaStore.IsHevc(name) ? "true" : "false")}}}");
                }
                catch (MediaException ex) { JsonOut(s, 400, $"{{\"error\":{Str(ex.Message)}}}"); }
                return false;
            }
            if (p.StartsWith("/media/") && (r.Method == "GET" || r.Method == "HEAD")) { ServeMedia(r, s); return false; }
            if (p == "/api/site/refresh" && r.Method == "POST")
            {
                // "רענון המסך" מדף הניהול: מוריד מהאתר את קבצי הלוח העדכניים (אם יש), והדף נטען מחדש
                Site.CheckForUpdate();
                JsonOut(s, 200, $"{{\"site\":{Site.Version}}}");
                return false;
            }
            if (p == "/api/fullscreen") { JsonOut(s, 200, "{\"result\":\"app\"}"); return false; } // התוכנה תמיד במסך מלא
            if (p == "/api/screen/poll")
            {
                if (!IsLoopback(r.Remote)) { JsonOut(s, 403, "{}"); return false; } // רק חלון הלוח שעל המחשב עצמו
                screenLocked = r.Q("locked") != "0";
                long.TryParse(r.Q("remainMs"), out screenRemainMs);
                Interlocked.Exchange(ref screenSeen, Now());
                lock (gate) JsonOut(s, 200, $"{{\"seq\":{cmdSeq},\"action\":{Str(cmdAction)},\"ms\":{cmdMs}}}");
                return false;
            }
            if (p.StartsWith("/api/remote/")) { Remote(r, s); return false; }
            if (p == "/api/info")
            {
                int n; lock (clients) n = clients.Count(c => !c.Dead);
                JsonOut(s, 200, $"{{\"cloud\":{CloudJson()},\"addresses\":[{string.Join(",", LanAddresses().Select(Str))}],\"port\":{Program.Port},\"clients\":{n},\"app\":{AppJson()}}}");
                return false;
            }
            if (p.StartsWith("/api/")) { JsonOut(s, 404, "{}"); return false; }
            if (r.Method != "GET" && r.Method != "HEAD") { JsonOut(s, 405, "{}"); return false; }
            ServeFile(r, s);
            return false;
        }

        static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".html"] = "text/html; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".css"] = "text/css; charset=utf-8",
            [".json"] = "application/json; charset=utf-8", [".webmanifest"] = "application/manifest+json", [".png"] = "image/png",
            [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".svg"] = "image/svg+xml", [".ico"] = "image/x-icon",
        };

        static void ServeMedia(Req r, NetworkStream s)
        {
            var name = r.Path.Substring("/media/".Length);
            var file = MediaStore.Find(name);
            if (file == null) { JsonOut(s, 404, "{}"); return; }
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
            {
                long len = f.Length, from = 0, to = len - 1;
                bool part = r.Headers.TryGetValue("Range", out var rh);
                if (part)
                {
                    var rg = MediaStore.ParseRange(rh, len);
                    if (rg == null) { Write(s, 416, "text/plain", new byte[0], $"Content-Range: bytes */{len}\r\n"); return; }
                    from = rg.Value.from; to = rg.Value.to;
                }
                var h = $"HTTP/1.1 {(part ? "206 Partial Content" : "200 OK")}\r\nContent-Type: {MediaStore.TypeOf(name)}\r\nContent-Length: {to - from + 1}\r\nAccept-Ranges: bytes\r\n"
                      + (part ? $"Content-Range: bytes {from}-{to}/{len}\r\n" : "") + "X-Content-Type-Options: nosniff\r\nCache-Control: private, max-age=86400\r\nConnection: close\r\n\r\n";
                var hb = Encoding.ASCII.GetBytes(h);
                s.Write(hb, 0, hb.Length);
                if (r.Method == "HEAD") return;
                f.Position = from;
                var buf = new byte[1 << 16];
                long left = to - from + 1;
                while (left > 0)
                {
                    int n = f.Read(buf, 0, (int)Math.Min(buf.Length, left));
                    if (n <= 0) return;
                    s.Write(buf, 0, n);
                    left -= n;
                }
            }
        }

        static void ServeFile(Req r, NetworkStream s)
        {
            string rel;
            try { rel = Uri.UnescapeDataString(r.Path); } catch { JsonOut(s, 400, "{}"); return; }
            if (rel == "/") rel = "/index.html";
            rel = rel.TrimStart('/');
            var data = Site.Get(rel);
            if (data == null) { JsonOut(s, 404, "{}"); return; }
            if (rel == "index.html")
            {
                // מסמן לדף שהוא רץ מהמחשב המקומי, כדי שידבר עם השרת הזה ולא ישירות עם Firebase
                var html = Utf8.GetString(data);
                var i = html.IndexOf("<head>", StringComparison.Ordinal);
                if (i >= 0) html = html.Insert(i + 6, "<script>window.LUACH_LOCAL=1</script>");
                data = Utf8.GetBytes(html);
            }
            Types.TryGetValue(Path.GetExtension(rel), out var type);
            Write(s, 200, type ?? "application/octet-stream", data, "Cache-Control: no-cache\r\n", r.Method == "HEAD");
        }

        public static IEnumerable<string> LanAddresses()
        {
            var list = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) list.Add(ua.Address.ToString());
                }
            }
            catch { }
            // הנקודה החמה של Windows (192.168.137.x) ראשונה
            return list.OrderByDescending(a => a.StartsWith("192.168.137.")).ToList();
        }

        // ---------------- שליטה מהאייפון ----------------
        const string PwSalt = "luach-screen-v1";
        const string PwHash = "a0c0828e281aaab916ac06bcd1f482bfa3001530303abc4b83531693584d841e";
        static readonly Dictionary<string, long> tokens = new Dictionary<string, long>();
        static readonly Dictionary<string, (int n, long until)> fails = new Dictionary<string, (int, long)>();
        public static bool IsValidCommand(string c) => c != null && CmdRe.IsMatch(c);
        static readonly Regex CmdRe = new Regex(@"^(m -?\d{1,4} -?\d{1,4}|c [lrm]|dbl|[du] [lr]|[wh] -?\d{1,3}|t [A-Za-z0-9+/=]{1,8000}|k [a-z0-9+]{1,40}|o [01]|p)$");

        public static bool CheckPassword(string pw)
        {
            byte[] got;
            using (var kdf = new Rfc2898DeriveBytes(pw ?? "", Encoding.UTF8.GetBytes(PwSalt), 100000, HashAlgorithmName.SHA256))
                got = kdf.GetBytes(32);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= got[i] ^ Convert.ToByte(PwHash.Substring(i * 2, 2), 16);
            return diff == 0;
        }

        static void Remote(Req r, NetworkStream s)
        {
            var ip = r.Remote.ToString();
            if (r.Path == "/api/remote/login" && r.Method == "POST")
            {
                lock (fails)
                    if (fails.TryGetValue(ip, out var f0) && f0.until > Now()) { JsonOut(s, 429, $"{{\"error\":\"wait\",\"waitMs\":{f0.until - Now()}}}"); return; }
                string pw = null;
                try { if (Json().DeserializeObject(r.Text) is Dictionary<string, object> d && d.TryGetValue("password", out var v)) pw = v as string; } catch { }
                if (!CheckPassword(pw))
                {
                    lock (fails)
                    {
                        fails.TryGetValue(ip, out var f);
                        f.n++;
                        if (f.n >= 5) { f.n = 0; f.until = Now() + 30000; }
                        fails[ip] = f;
                    }
                    JsonOut(s, 401, "{\"error\":\"bad password\"}");
                    return;
                }
                lock (fails) fails.Remove(ip);
                RemoteKey.SaveFromPassword(pw); // מעכשיו אפשר לשלוט גם דרך האינטרנט
                var bytes = new byte[24];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
                var token = string.Concat(bytes.Select(b => b.ToString("x2")));
                lock (tokens) tokens[token] = Now() + 12 * 3600 * 1000L;
                JsonOut(s, 200, $"{{\"token\":\"{token}\"}}");
                return;
            }
            r.Headers.TryGetValue("X-Luach-Token", out var t);
            bool ok;
            lock (tokens) ok = t != null && tokens.TryGetValue(t, out var exp) && exp > Now();
            if (!ok) { JsonOut(s, 401, "{\"error\":\"login\"}"); return; }

            if (r.Path == "/api/remote/status")
            {
                JsonOut(s, 200, $"{{\"input\":true,\"screen\":{{\"present\":{(ScreenPresent ? "true" : "false")},\"locked\":{(ScreenLocked ? "true" : "false")},\"remainMs\":{ScreenRemainMs}}},\"cursorHidden\":{(Input.CursorHidden ? "true" : "false")},\"app\":{AppJson()}}}");
                return;
            }
            if (r.Path == "/api/remote/input" && r.Method == "POST")
            {
                List<string> cmds = null;
                try
                {
                    if (Json().DeserializeObject(r.Text) is Dictionary<string, object> d && d.TryGetValue("cmds", out var v) && v is object[] arr)
                        cmds = arr.Take(200).Select(x => Convert.ToString(x)).ToList();
                }
                catch { }
                if (cmds == null || !cmds.All(c => CmdRe.IsMatch(c))) { JsonOut(s, 400, "{\"error\":\"bad command\"}"); return; }
                Input.Run(cmds.Where(c => c != "p"));
                JsonOut(s, 200, "{\"ok\":true}");
                return;
            }
            if (r.Path == "/api/remote/screen" && r.Method == "POST")
            {
                string action = null; double minutes = 30;
                try
                {
                    if (Json().DeserializeObject(r.Text) is Dictionary<string, object> d)
                    {
                        action = d.TryGetValue("action", out var a) ? a as string : null;
                        if (d.TryGetValue("minutes", out var mm) && mm != null) minutes = Convert.ToDouble(mm);
                    }
                }
                catch { }
                if (action != "unlock" && action != "lock" && action != "reload" && action != "update") { JsonOut(s, 400, "{\"error\":\"bad action\"}"); return; }
                ScreenCommand(action, (int)(Math.Min(240, Math.Max(1, minutes)) * 60000));
                JsonOut(s, 200, "{\"ok\":true}");
                return;
            }
            JsonOut(s, 404, "{}");
        }

        // ---------------- סנכרון עם Firebase (REST) ----------------
        static string Fb(string method, string path, string body = null)
        {
            var db = Site.DatabaseUrl;
            if (string.IsNullOrEmpty(db)) throw new Exception("no database url");
            var req = (HttpWebRequest)WebRequest.Create($"{db}/board/{path}.json");
            req.Method = method;
            req.Timeout = req.ReadWriteTimeout = 10000;
            req.Proxy = WebRequest.DefaultWebProxy;
            if (body != null)
            {
                var b = Utf8.GetBytes(body);
                req.ContentType = "application/json";
                req.ContentLength = b.Length;
                using (var rs = req.GetRequestStream()) rs.Write(b, 0, b.Length);
            }
            using (var res = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(res.GetResponseStream(), Utf8))
                return sr.ReadToEnd();
        }

        static double Num(string raw) => double.TryParse(raw?.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;

        static void SyncOnce()
        {
            if (Interlocked.Exchange(ref syncing, 1) == 1) return;
            try
            {
                // כל סיבוב מורידים רק את חותמות הזמן; ערך מלא רק כשבענן יש חדש יותר
                var remote = new[] { Num(Fb("GET", "config/updatedAt")), Num(Fb("GET", "msgs/u")), Num(Fb("GET", "media/u")) };
                for (int i = 0; i < Keys.Length; i++)
                {
                    var key = Keys[i];
                    string cur; bool isDirty;
                    lock (gate) { state.TryGetValue(key, out cur); isDirty = dirty.Contains(key); }
                    var l = Stamp(key, cur);
                    if (remote[i] > l)
                    {
                        var full = Fb("GET", key);
                        if (!string.IsNullOrWhiteSpace(full) && full.Trim() != "null") Apply(key, full.Trim(), true);
                    }
                    else if ((l > remote[i] || isDirty) && cur != null)
                    {
                        Fb("PUT", key, cur);
                        lock (gate) dirty.Remove(key);
                    }
                }
                string st; bool stDirty;
                lock (gate) { state.TryGetValue("status", out st); stDirty = dirty.Contains("status"); }
                if (stDirty && st != null) { Fb("PUT", "status/display", st); lock (gate) dirty.Remove("status"); }
                Fb("PUT", "remote/state", RemoteCloud.StateJson()); // לדף השליטה ולדף הניהול דרך האינטרנט
                SetCloud(true, "");
            }
            catch (Exception ex) { SetCloud(false, ex.Message); }
            finally { Interlocked.Exchange(ref syncing, 0); }
        }

        static void SetCloud(bool online, string error)
        {
            bool changed = cloudOnline != online;
            cloudOnline = online; cloudError = error ?? "";
            if (online) cloudLastSync = Now();
            if (changed) { Program.Log(online ? "cloud: connected" : "cloud: offline (" + error + ")"); Broadcast("cloud", CloudJson()); }
        }
    }
}
