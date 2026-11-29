// קבצי הלוח (index.html, היום יום, תמונות וכו').
// מגיעים בתוך ה-EXE (site.zip). כשיש אינטרנט — בודק באתר אם יש גרסה חדשה יותר
// (site-files.json), מוריד אותה ל-C:\luach\site ומגיש ממנה. כך שינויים בלוח מגיעים
// למחשב בלי להתקין EXE חדש.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace LuachScreen
{
    static class Site
    {
        const string SiteUrl = "https://shdydaniel.github.io/luach/";
        static readonly string SiteDir = Path.Combine(Program.Dir, "site");
        static Dictionary<string, byte[]> embedded = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        static int embeddedVersion, diskVersion;
        static Timer updater;
        public static string DatabaseUrl { get; private set; } = "";

        public static void Init()
        {
            var zip = Embedded.Read("site.zip");
            if (zip != null)
                using (var za = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                    foreach (var e in za.Entries.Where(e => e.Length > 0))
                        using (var st = e.Open()) { var ms = new MemoryStream(); st.CopyTo(ms); embedded[e.FullName.Replace('\\', '/')] = ms.ToArray(); }
            embeddedVersion = VersionOf(embedded.TryGetValue("site-files.json", out var m) ? Encoding.UTF8.GetString(m) : "");
            diskVersion = File.Exists(Path.Combine(SiteDir, "site-files.json")) && File.Exists(Path.Combine(SiteDir, "index.html"))
                ? VersionOf(File.ReadAllText(Path.Combine(SiteDir, "site-files.json"))) : 0;
            ReadDatabaseUrl();
            Program.Log($"site: embedded v{embeddedVersion}, disk v{diskVersion}");
        }

        static bool UseDisk => diskVersion > embeddedVersion;
        public static int Version => Math.Max(embeddedVersion, diskVersion);

        public static byte[] Get(string rel)
        {
            if (string.IsNullOrEmpty(rel) || rel.Contains("..") || rel.Contains(":") || rel.StartsWith("/") || rel.Contains("\\")) return null;
            if (UseDisk)
            {
                var f = Path.Combine(SiteDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(f)) return File.ReadAllBytes(f);
            }
            return embedded.TryGetValue(rel, out var b) ? b : null;
        }

        static void ReadDatabaseUrl()
        {
            var html = Get("index.html");
            if (html == null) return;
            var m = Regex.Match(Encoding.UTF8.GetString(html), "databaseURL:\\s*\"(https:[^\"]+)\"");
            if (m.Success) DatabaseUrl = m.Groups[1].Value.TrimEnd('/');
        }

        /// <summary>"luach-v41" → 41</summary>
        static int VersionOf(string manifestJson)
        {
            var m = Regex.Match(manifestJson ?? "", "\"version\"\\s*:\\s*\"[^\"]*?(\\d+)\"");
            return m.Success ? int.Parse(m.Groups[1].Value) : 0;
        }

        public static void StartUpdater()
        {
            // דקה אחרי ההפעלה, ואז כל 3 שעות
            updater = new Timer(_ => { CheckForUpdate(); AppUpdate.CheckLatest(); }, null, 60000, 3 * 3600 * 1000);
        }

        static string Download(string url, out byte[] bytes)
        {
            var req = (HttpWebRequest)WebRequest.Create(url + (url.Contains("?") ? "&" : "?") + "t=" + DateTime.UtcNow.Ticks);
            req.Timeout = req.ReadWriteTimeout = 30000;
            using (var res = (HttpWebResponse)req.GetResponse())
            using (var st = res.GetResponseStream())
            {
                var ms = new MemoryStream();
                st.CopyTo(ms);
                bytes = ms.ToArray();
                return Encoding.UTF8.GetString(bytes);
            }
        }

        static readonly object updateLock = new object();

        public static void CheckForUpdate() { lock (updateLock) CheckForUpdateLocked(); }

        static void CheckForUpdateLocked()
        {
            try
            {
                var manifest = Download(SiteUrl + "site-files.json", out var manifestBytes);
                var ver = VersionOf(manifest);
                if (ver <= Version) return;
                var obj = new JavaScriptSerializer().DeserializeObject(manifest) as Dictionary<string, object>;
                var files = (obj?["files"] as object[])?.Select(x => x as string).Where(x => !string.IsNullOrEmpty(x)).ToList();
                if (files == null || !files.Contains("index.html")) return;

                // מורידים הכול לתיקייה זמנית, ורק אם הכול הצליח — מחליפים
                var tmp = SiteDir + ".new";
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                foreach (var f in files)
                {
                    if (f.Contains("..") || f.Contains(":") || f.StartsWith("/")) return;
                    Download(SiteUrl + string.Join("/", f.Split('/').Select(Uri.EscapeDataString)), out var b);
                    if (b.Length == 0) return;
                    var dest = Path.Combine(tmp, f.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.WriteAllBytes(dest, b);
                }
                File.WriteAllBytes(Path.Combine(tmp, "site-files.json"), manifestBytes);
                var old = SiteDir + ".old";
                if (Directory.Exists(old)) Directory.Delete(old, true);
                if (Directory.Exists(SiteDir)) Directory.Move(SiteDir, old);
                Directory.Move(tmp, SiteDir);
                if (Directory.Exists(old)) Directory.Delete(old, true);
                diskVersion = ver;
                ReadDatabaseUrl();
                Program.Log($"site: updated to v{ver}");
                // הדף בודק עדכונים בעצמו (sw.js) ויתרענן לבד כשהגרסה משתנה
            }
            catch (Exception ex) { Program.Log("site update: " + ex.Message); }
        }
    }
}
