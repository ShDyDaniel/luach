// הגדרת הרשת לאייפון — נפתח רק אחרי סיסמת הלוח (Ctrl+Shift+Q ← "רשת לאייפון").
using System;
using System.Drawing;
using System.Windows.Forms;

namespace LuachScreen
{
    sealed class WifiForm : Form
    {
        readonly CheckBox on = new CheckBox { Text = "המחשב יוצר רשת Wi-Fi לשליטה מהאייפון", AutoSize = false, Width = 460, Height = 32, Left = 20, Top = 62 };
        readonly TextBox ssid = new TextBox { Font = new Font("Segoe UI", 14f), Width = 300, Left = 20, Top = 104, RightToLeft = RightToLeft.No, MaxLength = 32 };
        readonly TextBox pw = new TextBox { Font = new Font("Consolas", 14f), Width = 300, Left = 20, Top = 148, RightToLeft = RightToLeft.No, MaxLength = 63 };
        readonly Label state = new Label { AutoSize = false, Width = 460, Height = 28, Left = 20, Top = 190, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 11f) };
        readonly Timer timer = new Timer { Interval = 1000 };
        DateTime holdUntil;

        public WifiForm()
        {
            Text = "רשת לאייפון";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true; ShowInTaskbar = false; MinimizeBox = MaximizeBox = false;
            RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
            BackColor = Color.FromArgb(28, 28, 34); ForeColor = Color.White;
            ClientSize = new Size(500, 390);
            Font = new Font("Segoe UI", 12f);

            var title = new Label { Text = "📶 רשת לאייפון", Font = new Font("Segoe UI", 15f, FontStyle.Bold), AutoSize = false, Width = 460, Height = 36, Left = 20, Top = 16, TextAlign = ContentAlignment.MiddleCenter };
            // RightToLeftLayout הופך את הצירים: Left=20 הוא הצד הימני
            ssid.Left = pw.Left = 180;
            var l1 = new Label { Text = "שם הרשת", AutoSize = false, Width = 155, Height = 32, Left = 20, Top = 106 };
            var l2 = new Label { Text = "סיסמת הרשת", AutoSize = false, Width = 155, Height = 32, Left = 20, Top = 150 };
            var help = new Label
            {
                Text = Help(),
                AutoSize = false, Width = 460, Height = 90, Left = 20, Top = 224, TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.FromArgb(170, 170, 180), Font = new Font("Segoe UI", 10.5f)
            };
            var save = new Button { Text = "שמירה", Width = 220, Height = 44, Left = 20, Top = 326, BackColor = Color.FromArgb(10, 132, 255), FlatStyle = FlatStyle.Flat };
            var close = new Button { Text = "סגירה", Width = 220, Height = 44, Left = 260, Top = 326, BackColor = Color.FromArgb(50, 50, 58), FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.Cancel };
            save.FlatAppearance.BorderSize = close.FlatAppearance.BorderSize = 0;

            try { var c = WifiConfig.Load(); on.Checked = c.Enabled; ssid.Text = c.Ssid; pw.Text = c.Password; }
            catch (Exception ex) { state.Text = "⚠ " + ex.Message; holdUntil = DateTime.UtcNow.AddSeconds(6); }

            save.Click += (s, e) =>
            {
                holdUntil = DateTime.UtcNow.AddSeconds(5);
                var err = WifiConfig.Check(ssid.Text.Trim(), pw.Text);
                if (err != null) { state.Text = "⚠ " + err; return; }
                try { new WifiConfig { Enabled = on.Checked, Ssid = ssid.Text.Trim(), Password = pw.Text }.Save(); state.Text = "נשמר ✓"; }
                catch (Exception ex) { state.Text = "⚠ " + ex.Message; }
            };
            timer.Tick += (s, e) => { if (DateTime.UtcNow >= holdUntil) state.Text = WifiAp.Describe(WifiAp.ReadStatus()); help.Text = Help(); };
            timer.Start();
            AcceptButton = save; CancelButton = close;
            Controls.AddRange(new Control[] { title, on, l1, ssid, l2, pw, state, help, save, close });
            Shown += (s, e) => Activate();
            FormClosed += (s, e) => timer.Dispose();
        }

        static string Help() => "באייפון: הגדרות ← Wi-Fi ← מתחברים לרשת הזו, ואז פותחים ב-Safari:\n" + $"http://{WifiAp.CurrentAddress()}:{Program.Port}/#manage" + "\n\"אין חיבור לאינטרנט\" באייפון זה תקין — השליטה עובדת.";
    }
}
