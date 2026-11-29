// לוח הקומה — תוכנת מסך מלא ל-Windows.
// חלון בלי מסגרת שמכסה את כל המסך (גם את שורת המשימות) ומציג את הלוח ב-WebView2.
//
// נעילה: כל עוד התוכנה "נעולה" אי אפשר לצאת ממנה או לעבור לתוכנה אחרת
// (חסומים: מקש Windows, Alt+Tab, Alt+F4, Ctrl+Esc, Ctrl+Shift+Esc). רק עם הסיסמה:
//   Ctrl+Shift+Q  → חלון סיסמה: "שחרור לשימוש במחשב" (הלוח מוסתר ל-30 דק׳) או "סגירת התוכנה".
//   Ctrl+Shift+L  → חזרה ללוח (נעילה מחדש) כשהוא משוחרר.
//   Ctrl+Shift+R  → רענון.
// אפשר גם לשחרר/לנעול מהאייפון (דף "שליטה במחשב", דרך השרת המקומי ועם אותה סיסמה).
// Ctrl+Alt+Del אי אפשר לחסום בשום תוכנה; אם סוגרים אותה משם — שומר המסך (board-kiosk.bat) פותח אותה שוב.
//
// איזו כתובת נפתחת (הראשון שקיים):
//   1. כתובת שהועברה בשורת הפקודה:      LuachScreen.exe http://...
//   2. שורה שמתחילה ב-http בקובץ luach-screen.txt שליד התוכנה
//   3. השרת המקומי, אם מותקן מצב בלי אינטרנט (C:\luach\app\local\luach-local.js)
//   4. האתר: https://shdydaniel.github.io/luach/
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LuachScreen
{
    static class Program
    {
        const string SiteUrl = "https://shdydaniel.github.io/luach/";
        const string LocalUrl = "http://localhost:8770/";
        public const string LocalServerFile = @"C:\luach\app\local\luach-local.js";
        /// <summary>כשהתוכנה נסגרה עם סיסמה — שומר המסך לא פותח אותה מחדש עד ההדלקה הבאה.</summary>
        public const string PausedFlag = @"C:\luach\screen-paused.flag";

        [STAThread]
        static void Main(string[] args)
        {
            using (var mutex = new Mutex(true, "LuachScreen.SingleInstance", out bool first))
            {
                if (!first) return; // כבר פתוח
                try { if (File.Exists(PausedFlag)) File.Delete(PausedFlag); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new ScreenForm(ResolveUrl(args)));
            }
        }

        static string ResolveUrl(string[] args)
        {
            foreach (var a in args)
                if (IsHttp(a)) return a.Trim();
            try
            {
                var cfg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "luach-screen.txt");
                if (File.Exists(cfg))
                    foreach (var line in File.ReadAllLines(cfg))
                        if (IsHttp(line)) return line.Trim();
            }
            catch { /* קובץ לא קריא — ממשיכים לברירת המחדל */ }
            return File.Exists(LocalServerFile) ? LocalUrl : SiteUrl;
        }

        static bool IsHttp(string s) =>
            Uri.TryCreate((s ?? "").Trim(), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https");
    }

    /// <summary>בדיקת הסיסמה. נשמר רק גיבוב PBKDF2 (המאגר ציבורי), אותו גיבוב כמו בשרת המקומי.</summary>
    static class Password
    {
        const string Salt = "luach-screen-v1";
        const string Hash = "a0c0828e281aaab916ac06bcd1f482bfa3001530303abc4b83531693584d841e";
        static int failures;
        static DateTime blockedUntil = DateTime.MinValue;

        public static bool IsBlocked => DateTime.UtcNow < blockedUntil;

        public static bool Check(string pw)
        {
            if (IsBlocked) return false;
            byte[] got;
            using (var kdf = new Rfc2898DeriveBytes(pw ?? "", Encoding.UTF8.GetBytes(Salt), 100000, HashAlgorithmName.SHA256))
                got = kdf.GetBytes(32);
            var want = new byte[32];
            for (int i = 0; i < 32; i++) want[i] = Convert.ToByte(Hash.Substring(i * 2, 2), 16);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= got[i] ^ want[i];
            if (diff == 0) { failures = 0; return true; }
            if (++failures >= 5) { failures = 0; blockedUntil = DateTime.UtcNow.AddSeconds(30); }
            return false;
        }
    }

    sealed class ScreenForm : Form
    {
        static readonly TimeSpan UnlockTime = TimeSpan.FromMinutes(30);
        const int HotkeyMenu = 1, HotkeyReload = 2, HotkeyRelock = 3;

        readonly string url;
        readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
        readonly Label status = new Label
        {
            Dock = DockStyle.Fill, ForeColor = Color.FromArgb(200, 200, 210), BackColor = Color.Black,
            TextAlign = ContentAlignment.MiddleCenter, RightToLeft = RightToLeft.Yes,
            Font = new Font("Segoe UI", 28f), Text = "טוען את לוח הקומה…"
        };
        readonly System.Windows.Forms.Timer guard = new System.Windows.Forms.Timer { Interval = 2000 };
        readonly System.Windows.Forms.Timer retry = new System.Windows.Forms.Timer { Interval = 10000 };
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 1500 };
        readonly KeyboardLock keys = new KeyboardLock();

        bool locked = true, exitAllowed, dialogOpen, polling;
        DateTime unlockUntil;
        long lastRemoteSeq = -1;

        public ScreenForm(string url)
        {
            this.url = url;
            Text = "לוח הקומה";
            BackColor = Color.Black;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            FitToScreen();

            web.Visible = false;
            Controls.Add(web);
            Controls.Add(status);

            guard.Tick += (s, e) => Guard();
            retry.Tick += (s, e) => { retry.Stop(); Go(); };
            poll.Tick += (s, e) => PollServer();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) => BeginInvoke(new Action(FitToScreen));
        }

        /// <summary>מכסה את כל המסך הראשי, בלי שוליים, מעל שורת המשימות.</summary>
        void FitToScreen()
        {
            if (!locked) return;
            var b = Screen.PrimaryScreen.Bounds;
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            if (Bounds != b) Bounds = b;
            if (!TopMost) TopMost = true;
        }

        /// <summary>כל 2 שניות: בנעילה — מסך מלא ובחזית; בשחרור — נועל מחדש כשנגמר הזמן.</summary>
        void Guard()
        {
            if (!locked)
            {
                if (DateTime.UtcNow >= unlockUntil) Relock();
                return;
            }
            FitToScreen();
            if (!dialogOpen && !Visible) Show();
            if (!dialogOpen && Native.GetForegroundWindow() != Handle)
            {
                Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid);
                if (pid != (uint)Process.GetCurrentProcess().Id) { Activate(); Native.SetForegroundWindow(Handle); }
            }
        }

        void Unlock(TimeSpan forHowLong)
        {
            locked = false;
            keys.Enabled = false;
            unlockUntil = DateTime.UtcNow + forHowLong;
            TopMost = false;
            Hide();
        }

        void Relock()
        {
            locked = true;
            keys.Enabled = true;
            Show();
            FitToScreen();
            Activate();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            keys.Enabled = true;
            keys.Install();
            guard.Start();
            poll.Start();
            Native.KeepDisplayOn();
            const uint mods = Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT;
            Native.RegisterHotKey(Handle, HotkeyMenu, mods, (uint)Keys.Q);
            Native.RegisterHotKey(Handle, HotkeyReload, mods, (uint)Keys.R);
            Native.RegisterHotKey(Handle, HotkeyRelock, mods, (uint)Keys.L);
            await InitWebView();
        }

        async Task InitWebView()
        {
            try
            {
                var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuachScreen", "WebView2");
                var options = new CoreWebView2EnvironmentOptions(
                    "--autoplay-policy=no-user-gesture-required --overscroll-history-navigation=0 " +
                    "--disable-features=Translate,msSmartScreenProtection --disable-pinch");
                var env = await CoreWebView2Environment.CreateAsync(null, data, options);
                await web.EnsureCoreWebView2Async(env);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                status.Text = "חסר במחשב הרכיב Microsoft Edge WebView2 Runtime.\n" +
                              "הוא נפתח עכשיו להורדה — מתקינים, ואז מפעילים את התוכנה מחדש.\n" +
                              "(Ctrl+Shift+Q כדי לשחרר את המסך)";
                try { Process.Start("https://go.microsoft.com/fwlink/p/?LinkId=2124703"); } catch { }
                return;
            }
            catch (Exception ex)
            {
                status.Text = "שגיאה בהפעלת התצוגה:\n" + ex.Message;
                return;
            }

            var core = web.CoreWebView2;
            var st = core.Settings;
            st.AreDefaultContextMenusEnabled = false;
            st.AreDevToolsEnabled = false;
            st.IsZoomControlEnabled = false;
            st.IsPinchZoomEnabled = false;
            st.IsSwipeNavigationEnabled = false;
            st.IsStatusBarEnabled = false;
            st.AreBrowserAcceleratorKeysEnabled = false; // בלי F5/F12/Ctrl+P וכו'
            st.IsGeneralAutofillEnabled = false;
            st.IsPasswordAutosaveEnabled = false;
            // הלוח מזהה שהוא רץ בתוכנה ומסתיר את כפתור "מסך מלא" (אין מה לצאת ממנו).
            st.UserAgent = st.UserAgent + " LuachScreen/1.0";

            core.NewWindowRequested += (s, e) => e.Handled = true; // אף פעם לא פותחים חלון נוסף
            core.NavigationCompleted += (s, e) =>
            {
                if (e.IsSuccess) { web.Visible = true; status.Visible = false; return; }
                if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                ShowStatus("אין חיבור ללוח כרגע — מנסה שוב בעוד כמה שניות…");
                retry.Start();
            };
            core.ProcessFailed += (s, e) =>
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                {
                    exitAllowed = true; // מנוע הדפדפן קרס לגמרי — פותחים את התוכנה מחדש
                    Application.Restart();
                    Environment.Exit(0);
                }
                else
                {
                    ShowStatus("התצוגה נטענת מחדש…");
                    retry.Start();
                }
            };
            Go();
        }

        void ShowStatus(string text) { status.Text = text; status.Visible = true; web.Visible = false; }

        void Go()
        {
            try { web.CoreWebView2?.Navigate(url); }
            catch { retry.Start(); }
        }

        void AskPassword()
        {
            if (dialogOpen) return;
            dialogOpen = true;
            keys.Enabled = false; // שיהיה אפשר להקליד חופשי בחלון הסיסמה
            try
            {
                using (var dlg = new PasswordForm())
                {
                    var r = dlg.ShowDialog(this);
                    if (r == DialogResult.Yes) Unlock(UnlockTime);
                    else if (r == DialogResult.Abort) ExitWithPassword();
                }
            }
            finally
            {
                dialogOpen = false;
                if (locked) { keys.Enabled = true; Activate(); }
            }
        }

        void ExitWithPassword()
        {
            try { if (Directory.Exists(@"C:\luach")) File.WriteAllText(Program.PausedFlag, DateTime.Now.ToString("s")); } catch { }
            exitAllowed = true;
            Close();
        }

        // ---------- שחרור/נעילה מהאייפון: השרת המקומי מחזיק פקודה, והתוכנה שואלת אותו כל שנייה וחצי ----------
        void PollServer()
        {
            if (polling || !File.Exists(Program.LocalServerFile)) return;
            polling = true;
            var remain = locked ? 0 : Math.Max(0, (long)(unlockUntil - DateTime.UtcNow).TotalMilliseconds);
            var q = $"http://127.0.0.1:8770/api/screen/poll?locked={(locked ? 1 : 0)}&remainMs={remain}";
            Task.Run(() =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(q);
                    req.Timeout = 1500;
                    req.Proxy = null;
                    using (var res = req.GetResponse())
                    using (var sr = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                        return sr.ReadToEnd();
                }
                catch { return null; }
            }).ContinueWith(t =>
            {
                polling = false;
                var body = t.Result;
                if (body == null) return;
                long seq = ReadNum(body, "seq");
                if (seq < 0) return;
                if (lastRemoteSeq < 0) { lastRemoteSeq = seq; return; } // פקודות ישנות מלפני שהתוכנה עלתה — מתעלמים
                if (seq == lastRemoteSeq) return;
                lastRemoteSeq = seq;
                var action = Regex.Match(body, "\"action\"\\s*:\\s*\"(\\w+)\"").Groups[1].Value;
                if (action == "unlock") { if (!dialogOpen) Unlock(TimeSpan.FromMilliseconds(Math.Max(60000, ReadNum(body, "ms")))); }
                else if (action == "lock") { if (!locked) Relock(); }
                else if (action == "reload") Go();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        static long ReadNum(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(-?\\d+)");
            return m.Success ? long.Parse(m.Groups[1].Value) : -1;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY)
            {
                var id = m.WParam.ToInt32();
                if (id == HotkeyMenu) { BeginInvoke(new Action(AskPassword)); return; }
                if (id == HotkeyReload) { Go(); return; }
                if (id == HotkeyRelock) { if (!locked) Relock(); return; }
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // כיבוי/הפעלה מחדש של Windows — לא עוצרים. כל סגירה אחרת (Alt+F4, "סיום משימה") — רק עם סיסמה.
            if (!exitAllowed && e.CloseReason != CloseReason.WindowsShutDown)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            keys.Dispose();
            Native.UnregisterHotKey(Handle, HotkeyMenu);
            Native.UnregisterHotKey(Handle, HotkeyReload);
            Native.UnregisterHotKey(Handle, HotkeyRelock);
            Native.AllowDisplayOff();
            base.OnFormClosed(e);
        }
    }

    /// <summary>חלון הסיסמה. Yes = שחרור לשימוש במחשב, Abort = סגירת התוכנה.</summary>
    sealed class PasswordForm : Form
    {
        readonly TextBox box = new TextBox { UseSystemPasswordChar = true, Font = new Font("Segoe UI", 18f), Width = 360, RightToLeft = RightToLeft.No };
        readonly Label msg = new Label { AutoSize = false, Width = 420, Height = 30, ForeColor = Color.FromArgb(255, 120, 110), Font = new Font("Segoe UI", 11f), TextAlign = ContentAlignment.MiddleCenter };

        public PasswordForm()
        {
            Text = "לוח הקומה";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;
            RightToLeft = RightToLeft.Yes;
            RightToLeftLayout = true;
            BackColor = Color.FromArgb(28, 28, 34);
            ForeColor = Color.White;
            ClientSize = new Size(460, 250);
            Font = new Font("Segoe UI", 12f);

            var title = new Label { Text = "🔒 הלוח נעול — הקלד סיסמה", Font = new Font("Segoe UI", 15f, FontStyle.Bold), AutoSize = false, Width = 420, Height = 36, Left = 20, Top = 18, TextAlign = ContentAlignment.MiddleCenter };
            box.Left = 50; box.Top = 64;
            msg.Left = 20; msg.Top = 108;
            var unlock = new Button { Text = "שחרור לשימוש במחשב (30 דק׳)", Width = 200, Height = 44, Left = 240, Top = 150, BackColor = Color.FromArgb(10, 132, 255), FlatStyle = FlatStyle.Flat };
            var quit = new Button { Text = "סגירת התוכנה", Width = 130, Height = 44, Left = 100, Top = 150, BackColor = Color.FromArgb(70, 70, 80), FlatStyle = FlatStyle.Flat };
            var cancel = new Button { Text = "ביטול", Width = 70, Height = 44, Left = 20, Top = 150, BackColor = Color.FromArgb(50, 50, 58), FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.Cancel };
            var hint = new Label { Text = "Ctrl+Shift+L — חזרה ללוח לפני שנגמר הזמן", ForeColor = Color.FromArgb(150, 150, 160), AutoSize = false, Width = 420, Height = 24, Left = 20, Top = 208, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 10f) };
            foreach (var b in new[] { unlock, quit, cancel }) b.FlatAppearance.BorderSize = 0;

            unlock.Click += (s, e) => Try(DialogResult.Yes);
            quit.Click += (s, e) => Try(DialogResult.Abort);
            AcceptButton = unlock;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { title, box, msg, unlock, quit, cancel, hint });
            Shown += (s, e) => { Activate(); box.Focus(); };
        }

        void Try(DialogResult result)
        {
            if (Password.IsBlocked) { msg.Text = "יותר מדי ניסיונות. חכה חצי דקה."; return; }
            if (Password.Check(box.Text)) { DialogResult = result; Close(); return; }
            box.Clear();
            msg.Text = Password.IsBlocked ? "יותר מדי ניסיונות. חכה חצי דקה." : "סיסמה שגויה";
        }
    }

    /// <summary>חוסם צירופי מקשים שיוצאים מהתוכנה (רק מקלדת אמיתית; קלט מהאייפון עובר — הוא כבר דרש סיסמה).</summary>
    sealed class KeyboardLock : IDisposable
    {
        public bool Enabled;
        IntPtr hook = IntPtr.Zero;
        readonly Native.LowLevelKeyboardProc proc;

        public KeyboardLock() { proc = HookProc; }

        public void Install()
        {
            if (hook != IntPtr.Zero) return;
            using (var p = Process.GetCurrentProcess())
            using (var m = p.MainModule)
                hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, proc, Native.GetModuleHandle(m.ModuleName), 0);
        }

        IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && Enabled)
            {
                var k = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                bool injected = (k.flags & 0x10) != 0, alt = (k.flags & 0x20) != 0;
                if (!injected)
                {
                    bool ctrl = (Native.GetAsyncKeyState(0x11) & 0x8000) != 0;
                    var vk = (Keys)k.vkCode;
                    if (vk == Keys.LWin || vk == Keys.RWin) return (IntPtr)1;               // תפריט התחל / Win+D וכו'
                    if (alt && (vk == Keys.Tab || vk == Keys.Escape || vk == Keys.F4)) return (IntPtr)1; // Alt+Tab, Alt+Esc, Alt+F4
                    if (ctrl && vk == Keys.Escape) return (IntPtr)1;                         // Ctrl+Esc, Ctrl+Shift+Esc
                }
            }
            return Native.CallNextHookEx(hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }
    }

    static class Native
    {
        public const int WM_HOTKEY = 0x0312, WH_KEYBOARD_LL = 13;
        public const uint MOD_SHIFT = 0x4, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc fn, IntPtr mod, uint thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

        /// <summary>לא לתת למסך להיכבות או למחשב להירדם בזמן שהלוח פתוח.</summary>
        public static void KeepDisplayOn() => SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
        public static void AllowDisplayOff() => SetThreadExecutionState(ES_CONTINUOUS);
    }
}
