// עדכון התוכנה עצמה (LuachScreen.exe) מהאתר — מופעל מדף הניהול / דף השליטה.
// 1. קורא את screen/version.json באתר (גרסה + SHA-256)
// 2. מוריד את ה-EXE החדש ובודק אותו (גיבוב + גרסה)
// 3. מחליף קבצים (Windows מרשה לשנות שם של EXE שרץ), סוגר את השומר הישן,
//    מפעיל את הגרסה החדשה ויוצא. החדשה מפעילה שומר חדש.
// גם קבצי הלוח מתעדכנים מיד (Site), כך שאחרי העדכון הכול חדש.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LuachScreen
{
    static class AppUpdate
    {
        const string VersionUrl = "https://shdydaniel.github.io/luach/screen/version.json";
        const string ExeUrl = "https://shdydaniel.github.io/luach/screen/LuachScreen.exe";
        public static string Current => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        public static string Latest { get; private set; } = "";
        public static volatile string Status = ""; // "", "checking", "downloading", "restarting", "error: ..."
        static string latestSha = "";
        static int busy;

        public static bool UpdateAvailable => Newer(Latest, Current);

        static bool Newer(string a, string b) =>
            Version.TryParse(a, out var va) && Version.TryParse(b, out var vb) && va > vb;

        static byte[] Get(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url + "?t=" + DateTime.UtcNow.Ticks);
            req.Timeout = req.ReadWriteTimeout = 60000;
            using (var res = req.GetResponse())
            using (var st = res.GetResponseStream()) { var ms = new MemoryStream(); st.CopyTo(ms); return ms.ToArray(); }
        }

        /// <summary>בודק באתר מה הגרסה האחרונה (נקרא כל כמה שעות וגם לפני עדכון).</summary>
        public static void CheckLatest()
        {
            try
            {
                var obj = new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(Get(VersionUrl))) as Dictionary<string, object>;
                if (obj == null) return;
                Latest = obj.TryGetValue("app", out var a) ? a as string ?? "" : "";
                latestSha = obj.TryGetValue("sha256", out var s) ? (s as string ?? "").ToLowerInvariant() : "";
            }
            catch (Exception ex) { Program.Log("update check: " + ex.Message); }
        }

        /// <summary>מעדכן הכול ומפעיל מחדש. restart נקרא כשצריך לצאת כדי שהגרסה החדשה תעלה.</summary>
        public static void Run()
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            try
            {
                Status = "checking";
                Site.CheckForUpdate();
                CheckLatest();
                if (!UpdateAvailable)
                {
                    Status = "";
                    LocalServer.ScreenCommand("reload", 0); // רק קבצי הלוח (אם השתנו) — מרעננים את התצוגה
                    return;
                }
                if (!Program.IsInstalledCopy) { Status = "error: התוכנה לא מותקנת (רק הורצה) — אי אפשר לעדכן אותה"; return; }

                Status = "downloading";
                var bytes = Get(ExeUrl);
                var sha = string.Concat(SHA256.Create().ComputeHash(bytes).Select(b => b.ToString("x2")));
                if (bytes.Length < 500 * 1024 || (latestSha.Length > 0 && sha != latestSha)) throw new Exception("הקובץ שהורד פגום");
                var dir = Program.Dir;
                var fresh = Path.Combine(dir, "LuachScreen.new.exe");
                var old = Path.Combine(dir, "LuachScreen.old.exe");
                File.WriteAllBytes(fresh, bytes);
                var v = AssemblyName.GetAssemblyName(fresh).Version.ToString(3);
                if (v != Latest) throw new Exception($"גרסה לא צפויה בקובץ ({v})");

                // החלפה: שם חדש לקובץ שרץ, והחדש במקומו
                if (File.Exists(old)) { try { File.Delete(old); } catch { old = Path.Combine(dir, $"LuachScreen.old{DateTime.Now.Ticks}.exe"); } }
                File.Move(Program.InstalledExe, old);
                File.Move(fresh, Program.InstalledExe);
                Program.Log($"updated {Current} -> {v}");

                // סוגרים את חלון הלוח (רץ מהקובץ הישן), מפעילים תהליך רקע חדש מהקובץ החדש, ויוצאים.
                // תהליך הרקע החדש פותח את הלוח מחדש.
                Status = "restarting";
                var self = Process.GetCurrentProcess().Id;
                foreach (var p in Process.GetProcessesByName("LuachScreen"))
                    if (p.Id != self) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
                Process.Start(new ProcessStartInfo(Program.InstalledExe, "--watch --after-update") { UseShellExecute = false, CreateNoWindow = true });
                LocalServer.Stop();
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                Program.Log("update: " + ex);
                Status = "error: " + ex.Message;
                // אם ההחלפה נכשלה באמצע — מחזירים את הקובץ המקורי
                try
                {
                    var old = Path.Combine(Program.Dir, "LuachScreen.old.exe");
                    if (!File.Exists(Program.InstalledExe) && File.Exists(old)) File.Move(old, Program.InstalledExe);
                }
                catch { }
            }
            finally { Interlocked.Exchange(ref busy, 0); }
        }

        /// <summary>בהפעלה: מוחק שאריות של עדכון קודם.</summary>
        public static void CleanupOld()
        {
            try
            {
                foreach (var f in Directory.GetFiles(Program.Dir, "LuachScreen.old*.exe").Concat(Directory.GetFiles(Program.Dir, "LuachScreen.new.exe")))
                    try { File.Delete(f); } catch { }
            }
            catch { }
        }
    }
}
