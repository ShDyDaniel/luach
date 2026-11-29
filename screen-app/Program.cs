// לוח הקומה — קובץ EXE אחד שכולל הכול:
//   • הלוח עצמו (כל קבצי האתר בתוך הקובץ, ומתעדכנים לבד מהאתר כשיש אינטרנט)
//   • שרת מקומי — הלוח ודף הניהול עובדים גם בלי אינטרנט, ומסתנכרנים עם Firebase כשיש
//   • מסך מלא נעול בסיסמה, ועכבר/מקלדת מהאייפון
//   • התקנה עצמית: בהפעלה הראשונה מציע "התקן" (הפעלה אוטומטית, חומת אש, קיצור בשולחן העבודה)
//
// מצבי הפעלה:
//   LuachScreen.exe                 הלוח במסך מלא (ובהפעלה ראשונה — הצעה להתקין)
//   LuachScreen.exe --install       התקנה (דורש מנהל; מופעל אוטומטית מהחלון "התקן")
//   LuachScreen.exe --watch [--boot] שומר: פותח את הלוח מחדש אם נסגר בלי סיסמה (מופעל בכל כניסה ל-Windows)
//   LuachScreen.exe http://...      מציג כתובת אחרת (בלי השרת המקומי)
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;

namespace LuachScreen
{
    static class Program
    {
        public const string Dir = @"C:\luach";
        public static readonly string InstalledExe = Path.Combine(Dir, "LuachScreen.exe");
        public static readonly string DataDir = Path.Combine(Dir, "data");
        /// <summary>נסגר עם סיסמה — השומר לא פותח אותו מחדש עד ההדלקה הבאה.</summary>
        public static readonly string PausedFlag = Path.Combine(Dir, "screen-paused.flag");
        public const string ScreenMutex = "LuachScreen.SingleInstance";
        public const string WatchMutex = "LuachScreen.Watchdog";
        public const int Port = 8770;

        public static bool IsInstalledCopy =>
            string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

        [STAThread]
        static int Main(string[] args)
        {
            Embedded.Init();
            Input.OnActivity = CursorOverlay.Poke; // סמן גלוי בזמן שליטה מהאייפון
            if (args.Contains("--install")) return Setup.Install();
            if (args.Contains("--watch")) { Setup.Watch(args.Contains("--boot"), args.Contains("--after-update")); return 0; }
            RunScreen(args);
            return 0;
        }

        // בשיטה נפרדת: הטיפוסים של WebView2 נטענים רק אחרי שהטעינה מתוך הקובץ (Embedded.Init) מוכנה.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RunScreen(string[] args)
        {
            using (var mutex = new Mutex(true, ScreenMutex, out bool first))
            {
                if (!first)
                {
                    // אחרי עדכון: הגרסה הישנה עוד נסגרת — מחכים לה. אחרת: כבר פתוח, יוצאים.
                    if (!args.Contains("--after-update")) return;
                    try { if (!mutex.WaitOne(30000)) return; } catch (AbandonedMutexException) { }
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // הפעלה מקובץ שהורד (לא מ-C:\luach): מציעים להתקין
                if (!IsInstalledCopy && !args.Contains("--portable"))
                {
                    using (var f = new InstallForm())
                    {
                        var r = f.ShowDialog();
                        if (r == DialogResult.Cancel) return;
                        if (r == DialogResult.OK)
                        {
                            mutex.ReleaseMutex();
                            if (Setup.RunInstallerElevated())
                            {
                                RemoteKey.SaveFromPassword(f.Password); // לשליטה דרך האינטרנט
                                Setup.LaunchInstalledAsUser();
                                return;
                            }
                            MessageBox.Show("ההתקנה לא הושלמה (צריך ללחוץ \"כן\" בחלון ההרשאות).\nהלוח ייפתח עכשיו בלי התקנה.",
                                "לוח הקומה", MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                            if (!mutex.WaitOne(0)) return;
                        }
                    }
                }
                try { if (File.Exists(PausedFlag)) File.Delete(PausedFlag); } catch { }

                var url = ResolveUrl(args);
                if (url == null)
                {
                    // מותקן: השרת רץ בתהליך הרקע (כדי שהשליטה מהאייפון תעבוד גם כשהלוח סגור).
                    // רק הורץ, בלי התקנה: השרת רץ כאן, בתוך החלון.
                    if (!IsInstalledCopy) { LocalServer.Start(); RemoteCloud.Start(); }
                    url = $"http://localhost:{Port}/";
                }
                if (IsInstalledCopy) Setup.EnsureWatchdog();
                Application.Run(new ScreenForm(url));
                LocalServer.Stop();
            }
        }

        /// <summary>כתובת אחרת מהפקודה או מ-luach-screen.txt; אחרת null = השרת המובנה.</summary>
        static string ResolveUrl(string[] args)
        {
            foreach (var a in args)
                if (IsHttp(a)) return a.Trim();
            try
            {
                var cfg = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "luach-screen.txt");
                if (File.Exists(cfg))
                    foreach (var line in File.ReadAllLines(cfg))
                        if (IsHttp(line)) return line.Trim();
            }
            catch { }
            return null;
        }

        static bool IsHttp(string s) =>
            Uri.TryCreate((s ?? "").Trim(), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https");

        public static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                var f = Path.Combine(DataDir, "log.txt");
                if (File.Exists(f) && new FileInfo(f).Length > 512 * 1024) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + Environment.NewLine);
            }
            catch { }
        }
    }

    /// <summary>ספריות WebView2 וקבצי האתר נמצאים בתוך ה-EXE עצמו.</summary>
    static class Embedded
    {
        static bool inited;

        public static void Init()
        {
            if (inited) return;
            inited = true;
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var name = new AssemblyName(e.Name).Name + ".dll";
                var bytes = Read(name);
                return bytes == null ? null : Assembly.Load(bytes);
            };
        }

        public static byte[] Read(string name)
        {
            using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (st == null) return null;
                var ms = new MemoryStream();
                st.CopyTo(ms);
                return ms.ToArray();
            }
        }

        /// <summary>מחלץ את WebView2Loader.dll (ספרייה מקורית שחייבת להיות קובץ) ומחזיר את התיקייה שלו.</summary>
        public static string ExtractLoader()
        {
            var bytes = Read("WebView2Loader.dll");
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuachScreen", "bin-" + bytes.Length);
            var file = Path.Combine(dir, "WebView2Loader.dll");
            if (!File.Exists(file) || new FileInfo(file).Length != bytes.Length)
            {
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(file, bytes);
            }
            return dir;
        }
    }
}
