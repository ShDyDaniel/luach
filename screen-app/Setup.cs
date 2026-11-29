// התקנה עצמית ושומר המסך.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LuachScreen
{
    static class Setup
    {
        const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string FirewallRule = "Luach local board";

        /// <summary>מפעיל את עצמו כמנהל עם --install ומחכה. true = הצליח.</summary>
        public static bool RunInstallerElevated()
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--install --parent " + Process.GetCurrentProcess().Id)
                { Verb = "runas", UseShellExecute = true });
                p.WaitForExit();
                return p.ExitCode == 0;
            }
            catch (Win32Exception) { return false; } // לחצו "לא" בחלון ההרשאות
        }

        /// <summary>פותח את העותק המותקן כמשתמש רגיל (לא כמנהל) — דרך סייר הקבצים.</summary>
        public static void LaunchInstalledAsUser()
        {
            try { Process.Start("explorer.exe", "\"" + Program.InstalledExe + "\""); }
            catch { Process.Start(Program.InstalledExe); }
        }

        /// <summary>ההתקנה עצמה (רצה כמנהל). מחזירה 0 בהצלחה.</summary>
        public static int Install()
        {
            try
            {
                int parent = -1;
                var args = Environment.GetCommandLineArgs();
                var pi = Array.IndexOf(args, "--parent");
                if (pi >= 0 && pi + 1 < args.Length) int.TryParse(args[pi + 1], out parent);
                var self = Process.GetCurrentProcess().Id;

                // 1. עוצרים כל מה שרץ מגרסאות קודמות (התוכנה, השומר, השרת של Node, הקיוסק של Chrome)
                foreach (var p in Process.GetProcessesByName("LuachScreen"))
                    if (p.Id != self && p.Id != parent) Kill(p);
                foreach (var p in Process.GetProcessesByName("LuachInput")) Kill(p);
                KillByCommandLine("cmd.exe", "board-kiosk.bat", "start-local.bat");
                KillByCommandLine("node.exe", "luach-local.js");
                KillByCommandLine("chrome.exe", @"C:\luach\chrome-profile");
                Thread.Sleep(800);

                // 2. מעתיקים את עצמנו ל-C:\luach
                Directory.CreateDirectory(Program.Dir);
                Directory.CreateDirectory(Program.DataDir);
                // משתמש רגיל (שמריץ את הלוח) צריך לכתוב ל-C:\luach: שמירת ההגדרות ועדכוני הלוח
                RunHidden("icacls", $"\"{Program.Dir}\" /grant *S-1-5-32-545:(OI)(CI)M /T /Q");
                var me = Path.GetFullPath(Application.ExecutablePath);
                if (!string.Equals(me, Program.InstalledExe, StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; ; i++)
                    {
                        try { File.Copy(me, Program.InstalledExe, true); break; }
                        catch (IOException) when (i < 10) { Thread.Sleep(500); }
                    }
                }
                // מצב קודם של השרת הישן (Node) — עובר לשרת המובנה
                var oldState = @"C:\luach\app\local\state.json";
                var newState = Path.Combine(Program.DataDir, "state.json");
                if (File.Exists(oldState) && !File.Exists(newState)) File.Copy(oldState, newState);

                // 3. חומת האש: האייפון מתחבר לפורט 8770
                RunHidden("netsh", $"advfirewall firewall delete rule name=\"{FirewallRule}\"");
                RunHidden("netsh", $"advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow protocol=TCP localport={Program.Port} profile=any");

                // 4. הפעלה אוטומטית בכל כניסה ל-Windows (במקום קובצי bat/vbs ישנים)
                using (var run = Registry.LocalMachine.OpenSubKey(RunKey, true))
                {
                    foreach (var old in new[] { "LuachLocal", "LuachBoard" })
                        if (run.GetValue(old) != null) run.DeleteValue(old, false);
                    run.SetValue("LuachScreen", $"\"{Program.InstalledExe}\" --watch --boot");
                }
                var startup = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
                TryDelete(Path.Combine(startup, "luach-board.vbs"));
                TryDelete(Path.Combine(startup, "board-kiosk.bat"));

                // 5. קיצור בשולחן העבודה
                var desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                TryDelete(Path.Combine(desktop, "כתובת-ניהול.bat"));
                CreateShortcut(Path.Combine(desktop, "לוח הקומה.lnk"), Program.InstalledExe);

                Program.Log("installed");
                return 0;
            }
            catch (Exception ex)
            {
                Program.Log("install failed: " + ex);
                MessageBox.Show("ההתקנה נכשלה:\n" + ex.Message, "לוח הקומה", MessageBoxButtons.OK, MessageBoxIcon.Error,
                    MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                return 1;
            }
        }

        /// <summary>השומר: אם הלוח לא פתוח (ולא נסגר עם סיסמה) — פותח אותו.</summary>
        /// <summary>
        /// תהליך הרקע (רץ תמיד, מההדלקה): השרת המקומי, השליטה מהאייפון (גם דרך האינטרנט), העדכונים,
        /// ופתיחה מחדש של חלון הלוח אם נסגר בלי סיסמה. כך העכבר/מקלדת מהאייפון עובדים
        /// גם כשהלוח משוחרר או סגור.
        /// </summary>
        public static void Watch(bool boot, bool afterUpdate)
        {
            using (var m = new Mutex(true, Program.WatchMutex, out bool first))
            {
                if (!first)
                {
                    if (!afterUpdate) return; // כבר רץ
                    try { if (!m.WaitOne(30000)) return; } catch (AbandonedMutexException) { }
                }
                if (boot) { TryDelete(Program.PausedFlag); Thread.Sleep(3000); }
                AppUpdate.CleanupOld();
                LocalServer.Start();
                RemoteCloud.Start();
                while (true)
                {
                    if (!File.Exists(Program.PausedFlag) && !IsScreenRunning()) { StartScreen(); Thread.Sleep(8000); }
                    Thread.Sleep(3000);
                }
            }
        }

        /// <summary>פותח את חלון הלוח (גם אם נסגר עם סיסמה — למשל "החזר את הלוח" מהאייפון).</summary>
        public static void StartScreen()
        {
            TryDelete(Program.PausedFlag);
            if (IsScreenRunning()) return;
            try { Process.Start(new ProcessStartInfo(Program.IsInstalledCopy ? Program.InstalledExe : Application.ExecutablePath) { UseShellExecute = false }); }
            catch (Exception ex) { Program.Log("start screen: " + ex.Message); }
        }

        /// <summary>הלוח המותקן מוודא שהשומר רץ (למשל אחרי התקנה, לפני ההדלקה הבאה).</summary>
        public static void EnsureWatchdog()
        {
            try
            {
                if (Mutex.TryOpenExisting(Program.WatchMutex, out var m)) { m.Dispose(); return; }
                Process.Start(new ProcessStartInfo(Program.InstalledExe, "--watch") { UseShellExecute = false, CreateNoWindow = true });
            }
            catch { }
        }

        static bool IsScreenRunning()
        {
            if (Mutex.TryOpenExisting(Program.ScreenMutex, out var m)) { m.Dispose(); return true; }
            return false;
        }

        static void Kill(Process p) { try { p.Kill(); p.WaitForExit(3000); } catch { } }

        static void KillByCommandLine(string exe, params string[] needles)
        {
            // WMI דרך PowerShell — מחפש תהליכים לפי שורת הפקודה שלהם
            var filter = string.Join(" -or ", needles.Select(n => $"$_.CommandLine -like '*{n.Replace("'", "''")}*'"));
            RunHidden("powershell", $"-NoProfile -Command \"Get-CimInstance Win32_Process -Filter \\\"Name='{exe}'\\\" | Where-Object {{ {filter} }} | ForEach-Object {{ Stop-Process -Id $_.ProcessId -Force }}\"");
        }

        static void RunHidden(string file, string args)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(file, args) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }))
                    p.WaitForExit(20000);
            }
            catch (Exception ex) { Program.Log($"{file}: {ex.Message}"); }
        }

        static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

        static void CreateShortcut(string lnk, string target)
        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                dynamic shell = Activator.CreateInstance(t);
                dynamic sc = shell.CreateShortcut(lnk);
                sc.TargetPath = target;
                sc.WorkingDirectory = Path.GetDirectoryName(target);
                sc.IconLocation = target + ",0";
                sc.Save();
            }
            catch (Exception ex) { Program.Log("shortcut: " + ex.Message); }
        }
    }

    /// <summary>חלון ההפעלה הראשונה: התקנה (עם הסיסמה) / רק להריץ עכשיו.</summary>
    sealed class InstallForm : Form
    {
        readonly TextBox pw = new TextBox { UseSystemPasswordChar = true, Font = new Font("Segoe UI", 15f), Width = 300, RightToLeft = RightToLeft.No };
        readonly Label msg = new Label { AutoSize = false, Width = 512, Height = 26, ForeColor = Color.FromArgb(255, 120, 110), Font = new Font("Segoe UI", 11f) };
        public string Password => pw.Text;

        public InstallForm()
        {
            Text = "לוח הקומה";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = MaximizeBox = false;
            RightToLeft = RightToLeft.Yes;
            RightToLeftLayout = true;
            BackColor = Color.FromArgb(24, 25, 32);
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 12f);
            ClientSize = new Size(560, 400);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var title = new Label { Text = "לוח הקומה", Font = new Font("Segoe UI", 22f, FontStyle.Bold), AutoSize = false, Left = 24, Top = 18, Width = 512, Height = 44 };
            var body = new Label
            {
                AutoSize = false, Left = 24, Top = 70, Width = 512, Height = 140, ForeColor = Color.FromArgb(205, 207, 218),
                Text = "התקנה במחשב הזה (פעם אחת, צריך לאשר \"כן\" בחלון ההרשאות):\n" +
                       "• הלוח ייפתח לבד במסך מלא בכל הדלקה של המחשב\n" +
                       "• יעבוד גם בלי אינטרנט, ויסתנכרן כשיש\n" +
                       "• האייפון יוכל לשלוט בלוח ובמחשב — דרך האינטרנט או הנקודה החמה\n" +
                       "• קיצור \"לוח הקומה\" בשולחן העבודה"
            };
            var pwLabel = new Label { Text = "סיסמת הלוח:", AutoSize = false, Left = 400, Top = 226, Width = 136, Height = 32, TextAlign = ContentAlignment.MiddleRight };
            pw.Left = 90; pw.Top = 222;
            msg.Left = 24; msg.Top = 266;
            var install = new Button { Text = "התקן במחשב הזה", Left = 296, Top = 318, Width = 240, Height = 52, BackColor = Color.FromArgb(10, 132, 255), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 13f, FontStyle.Bold) };
            var once = new Button { Text = "רק להריץ עכשיו", Left = 120, Top = 318, Width = 164, Height = 52, BackColor = Color.FromArgb(60, 62, 74), FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.Ignore };
            var cancel = new Button { Text = "ביטול", Left = 24, Top = 318, Width = 84, Height = 52, BackColor = Color.FromArgb(44, 46, 56), FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.Cancel };
            foreach (var b in new[] { install, once, cancel }) b.FlatAppearance.BorderSize = 0;
            install.Click += (s, e) =>
            {
                if (!LocalServer.CheckPassword(pw.Text)) { msg.Text = "סיסמה שגויה — ההתקנה דורשת את סיסמת הלוח"; pw.Clear(); pw.Focus(); return; }
                DialogResult = DialogResult.OK;
                Close();
            };
            AcceptButton = install;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { title, body, pwLabel, pw, msg, install, once, cancel });
            Shown += (s, e) => pw.Focus();
        }
    }
}
