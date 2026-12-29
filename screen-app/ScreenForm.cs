// חלון הלוח: מסך מלא בלי שוליים, נעול בסיסמה.
// כל עוד נעול: חסומים מקש Windows, Alt+Tab, Alt+F4, Ctrl+Esc, Ctrl+Shift+Esc, והחלון חוזר לחזית.
//   Ctrl+Shift+Q  → סיסמה: "שחרור לשימוש במחשב" (30 דק׳) או "סגירת התוכנה"
//   Ctrl+Shift+L  → חזרה ללוח לפני שנגמר הזמן      Ctrl+Shift+R → רענון
// Ctrl+Alt+Del אי אפשר לחסום; אם סוגרים משם — השומר פותח שוב.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LuachScreen
{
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
        readonly Timer guard = new Timer { Interval = 2000 };
        readonly Timer retry = new Timer { Interval = 4000 };
        readonly Timer poll = new Timer { Interval = 1000 };
        readonly KeyboardLock keys = new KeyboardLock();

        volatile bool locked = true;
        bool exitAllowed, dialogOpen, polling;
        long lastSeq = -1; int pollFails;
        DateTime unlockUntil;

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
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) => BeginInvoke(new Action(FitToScreen));

            poll.Tick += (s, e) => PollServer();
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
            var fg = Native.GetForegroundWindow();
            if (!dialogOpen && fg != Handle)
            {
                Native.GetWindowThreadProcessId(fg, out uint pid);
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
                CoreWebView2Environment.SetLoaderDllFolderPath(Embedded.ExtractLoader());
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
                Program.Log("webview: " + ex);
                status.Text = "שגיאה בהפעלת התצוגה:\n" + ex.Message + "\n(Ctrl+Shift+Q כדי לשחרר את המסך)";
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
            st.UserAgent = st.UserAgent + " LuachScreen/2.0";

            core.NewWindowRequested += (s, e) => e.Handled = true; // אף פעם לא פותחים חלון נוסף
            core.NavigationCompleted += (s, e) =>
            {
                if (e.IsSuccess) { web.Visible = true; status.Visible = false; return; }
                if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                ShowStatus("הלוח נטען… מנסה שוב בעוד כמה שניות");
                retry.Start();
            };
            core.ProcessFailed += (s, e) =>
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                {
                    exitAllowed = true; // מנוע התצוגה קרס לגמרי — פותחים את התוכנה מחדש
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

        // ---------- הקשר לתהליך הרקע (השרת): מדווח את המצב ומקבל פקודות מהאייפון ----------
        void PollServer()
        {
            if (polling) return;
            polling = true;
            var remain = locked ? 0 : Math.Max(0, (long)(unlockUntil - DateTime.UtcNow).TotalMilliseconds);
            var q = $"http://127.0.0.1:{Program.Port}/api/screen/poll?locked={(locked ? 1 : 0)}&remainMs={remain}";
            Task.Run(() =>
            {
                try
                {
                    var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(q);
                    req.Timeout = 1500; req.Proxy = null;
                    using (var res = req.GetResponse())
                    using (var sr = new StreamReader(res.GetResponseStream())) return sr.ReadToEnd();
                }
                catch { return null; }
            }).ContinueWith(t =>
            {
                polling = false;
                var body = t.Result;
                if (body == null)
                {
                    // תהליך הרקע לא עונה (נסגר?) — מפעילים אותו שוב, כדי שהלוח והשליטה מהאייפון יעבדו
                    if (++pollFails % 5 == 0 && Program.IsInstalledCopy) Setup.EnsureWatchdog();
                    return;
                }
                pollFails = 0;
                var seq = Num(body, "seq");
                if (seq < 0) return;
                if (lastSeq < 0 || seq == lastSeq) { lastSeq = seq; return; } // פקודות מלפני שהחלון עלה — מתעלמים
                lastSeq = seq;
                var action = System.Text.RegularExpressions.Regex.Match(body, "\"action\"\\s*:\\s*\"(\\w+)\"").Groups[1].Value;
                if (action == "unlock" && !dialogOpen) Unlock(TimeSpan.FromMilliseconds(Math.Max(60000, Num(body, "ms"))));
                else if (action == "lock" && !locked) Relock();
                else if (action == "reload") { ShowStatus("↻ מרענן את הלוח…"); Go(); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        static long Num(string json, string key)
        {
            var m = System.Text.RegularExpressions.Regex.Match(json, "\"" + key + "\"\\s*:\\s*(-?\\d+)");
            return m.Success ? long.Parse(m.Groups[1].Value) : -1;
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
                    else if (r == DialogResult.Retry) using (var w = new WifiForm()) w.ShowDialog(this);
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
            try { if (Directory.Exists(Program.Dir)) File.WriteAllText(Program.PausedFlag, DateTime.Now.ToString("s")); } catch { }
            exitAllowed = true;
            Close();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY)
            {
                var id = m.WParam.ToInt32();
                if (id == HotkeyMenu) { BeginInvoke(new Action(AskPassword)); return; }
                if (id == HotkeyReload) { ShowStatus("↻ מרענן את הלוח…"); Go(); return; }
                if (id == HotkeyRelock) { if (!locked) Relock(); return; }
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // כיבוי/הפעלה מחדש של Windows — לא עוצרים. כל סגירה אחרת — רק עם סיסמה.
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
        static int failures;
        static DateTime blockedUntil = DateTime.MinValue;

        readonly TextBox box = new TextBox { UseSystemPasswordChar = true, Font = new Font("Segoe UI", 18f), Width = 380, RightToLeft = RightToLeft.No };
        readonly Label msg = new Label { AutoSize = false, Width = 460, Height = 30, ForeColor = Color.FromArgb(255, 120, 110), Font = new Font("Segoe UI", 11f), TextAlign = ContentAlignment.MiddleCenter };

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
            ClientSize = new Size(500, 352);
            Font = new Font("Segoe UI", 12f);

            var title = new Label { Text = "🔒 הלוח נעול — הקלד סיסמה", Font = new Font("Segoe UI", 15f, FontStyle.Bold), AutoSize = false, Width = 460, Height = 36, Left = 20, Top = 18, TextAlign = ContentAlignment.MiddleCenter };
            box.Left = 60; box.Top = 64;
            msg.Left = 20; msg.Top = 108;
            var unlock = new Button { Text = "שחרור לשימוש במחשב (30 דק׳)", Width = 210, Height = 44, Left = 270, Top = 150, BackColor = Color.FromArgb(10, 132, 255), FlatStyle = FlatStyle.Flat };
            var quit = new Button { Text = "סגירת התוכנה", Width = 140, Height = 44, Left = 118, Top = 150, BackColor = Color.FromArgb(70, 70, 80), FlatStyle = FlatStyle.Flat };
            var cancel = new Button { Text = "ביטול", Width = 86, Height = 44, Left = 20, Top = 150, BackColor = Color.FromArgb(50, 50, 58), FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.Cancel };
            var wifi = new Button { Text = "📶 רשת לאייפון (בלי אינטרנט)", Width = 460, Height = 44, Left = 20, Top = 206, BackColor = Color.FromArgb(50, 50, 58), FlatStyle = FlatStyle.Flat };
            foreach (var b in new[] { unlock, quit, cancel, wifi }) b.FlatAppearance.BorderSize = 0;

            // הכתובת לאייפון (לנקודה החמה / רשת מקומית)
            var addr = LocalServer.LanAddresses().FirstOrDefault();
            var info = new Label
            {
                Text = "Ctrl+Shift+L — חזרה ללוח לפני שנגמר הזמן" + (addr != null ? $"\nניהול מהאייפון:  http://{addr}:{Program.Port}/#manage" : ""),
                ForeColor = Color.FromArgb(150, 150, 160), AutoSize = false, Width = 460, Height = 64, Left = 20, Top = 264,
                TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 10.5f)
            };

            unlock.Click += (s, e) => Try(DialogResult.Yes);
            quit.Click += (s, e) => Try(DialogResult.Abort);
            wifi.Click += (s, e) => Try(DialogResult.Retry);
            AcceptButton = unlock;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { title, box, msg, unlock, quit, cancel, wifi, info });
            Shown += (s, e) => { Activate(); box.Focus(); };
        }

        void Try(DialogResult result)
        {
            if (DateTime.UtcNow < blockedUntil) { msg.Text = "יותר מדי ניסיונות. חכה חצי דקה."; return; }
            if (LocalServer.CheckPassword(box.Text)) { failures = 0; RemoteKey.SaveFromPassword(box.Text); DialogResult = result; Close(); return; }
            box.Clear();
            if (++failures >= 5) { failures = 0; blockedUntil = DateTime.UtcNow.AddSeconds(30); msg.Text = "יותר מדי ניסיונות. חכה חצי דקה."; }
            else msg.Text = "סיסמה שגויה";
        }
    }

    /// <summary>חוסם צירופי מקשים שיוצאים מהתוכנה (רק מקלדת אמיתית; קלט מהאייפון עובר — הוא כבר דרש סיסמה).</summary>
    sealed class KeyboardLock : IDisposable
    {
        public volatile bool Enabled;
        IntPtr hook = IntPtr.Zero;
        readonly Native.LowLevelKeyboardProc proc;

        public KeyboardLock() { proc = HookProc; }

        public void Install()
        {
            if (hook != IntPtr.Zero) return;
            hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, proc, Native.GetModuleHandle(null), 0);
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
                    if (vk == Keys.LWin || vk == Keys.RWin) return (IntPtr)1;                              // תפריט התחל / Win+D וכו'
                    if (alt && (vk == Keys.Tab || vk == Keys.Escape || vk == Keys.F4)) return (IntPtr)1;   // Alt+Tab, Alt+Esc, Alt+F4
                    if (ctrl && vk == Keys.Escape) return (IntPtr)1;                                        // Ctrl+Esc, Ctrl+Shift+Esc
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
