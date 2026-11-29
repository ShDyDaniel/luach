// סמן עכבר גלוי בזמן שליטה מהאייפון.
// כשאין עכבר פיזי מחובר, Windows מסתיר את הסמן לגמרי (הלחיצות עובדות, אבל לא רואים איפה הסמן).
// לכן בזמן שליטה מהאייפון מציירים חץ משלנו: חלון קטן, שקוף ללחיצות, תמיד מעל הכול,
// שעוקב אחרי מיקום הסמן האמיתי — ונעלם 4 שניות אחרי הפקודה האחרונה.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LuachScreen
{
    static class CursorOverlay
    {
        static Thread thread;
        static long lastPokeTicks;
        static readonly object gate = new object();
        const long ShowForTicks = 4 * TimeSpan.TicksPerSecond;

        public static bool Active => !hidden && DateTime.UtcNow.Ticks - Interlocked.Read(ref lastPokeTicks) < ShowForTicks;
        static volatile bool hidden = Input.CursorHidden;

        /// <summary>נקרא בכל פקודת עכבר/מקלדת מהאייפון.</summary>
        public static void Poke()
        {
            Interlocked.Exchange(ref lastPokeTicks, DateTime.UtcNow.Ticks);
            hidden = Input.CursorHidden; // "הסתר סמן" מהאייפון
            lock (gate)
            {
                if (thread != null) return;
                thread = new Thread(() =>
                {
                    try { Application.Run(new OverlayForm()); }
                    catch (Exception ex) { Program.Log("cursor overlay: " + ex.Message); }
                    lock (gate) thread = null;
                }) { IsBackground = true, Name = "cursor-overlay" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
        }

        sealed class OverlayForm : Form
        {
            static readonly Color Key = Color.FromArgb(255, 0, 255);
            readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };
            float scale = 1f;

            public OverlayForm()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                StartPosition = FormStartPosition.Manual;
                BackColor = Key;
                TransparencyKey = Key;
                using (var g = CreateGraphics()) scale = Math.Max(1f, g.DpiX / 96f) * 1.25f;
                Size = new Size((int)(22 * scale), (int)(30 * scale));
                Location = new Point(-1000, -1000);
                timer.Tick += (s, e) => Follow();
                timer.Start();
            }

            protected override bool ShowWithoutActivation => true;

            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    // שכבה, שקוף ללחיצות, בלי מקום בשורת המשימות/Alt+Tab, לא לוקח פוקוס, תמיד מעל
                    cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8000000 | 0x8;
                    return cp;
                }
            }

            void Follow()
            {
                if (!CursorOverlay.Active)
                {
                    if (Visible) Hide();
                    return;
                }
                if (!GetCursorPos(out var p)) return;
                SetWindowPos(Handle, (IntPtr)(-1), p.X, p.Y, 0, 0, 0x0001 | 0x0010 | 0x0040); // TOPMOST, NOSIZE|NOACTIVATE|SHOWWINDOW
                if (!Visible) Show();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.None; // בלי החלקה — אחרת נשארים שוליים ורודים סביב החץ
                // חץ קלאסי, הקצה בפינה השמאלית העליונה (שם בדיוק מיקום הסמן)
                var pts = new[] { new PointF(1, 1), new PointF(1, 23), new PointF(6.5f, 18), new PointF(10.5f, 27), new PointF(14, 25.5f), new PointF(10, 17), new PointF(17, 17) };
                for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(pts[i].X * scale, pts[i].Y * scale);
                g.FillPolygon(Brushes.White, pts);
                using (var pen = new Pen(Color.Black, Math.Max(1.5f, 1.5f * scale)) { LineJoin = LineJoin.Miter }) g.DrawPolygon(pen, pts);
            }

            [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
            [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
            [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        }
    }
}
