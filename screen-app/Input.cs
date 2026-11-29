// עכבר ומקלדת מהאייפון — מזיז את העכבר ומקליד בכל Windows (SendInput).
// פקודה לכל שורה (השרת בודק אותן מול רשימה סגורה לפני שהן מגיעות לכאן):
//   m <dx> <dy>          הזזת העכבר יחסית
//   c <l|r|m>            לחיצה        dbl            לחיצה כפולה
//   d <l|r> / u <l|r>    לחיצה ממושכת / שחרור (לגרירה)
//   w <n> / h <n>        גלילה אנכית / אופקית
//   t <base64-utf8>      הקלדת טקסט (כל שפה)
//   k <combo>            צירוף מקשים, למשל: enter, ctrl+c, alt+tab, win+d
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LuachScreen
{
    static class Input
    {
        static readonly object gate = new object();
        /// <summary>נקרא בכל פקודה — מציג את הסמן המצויר (CursorOverlay).</summary>
        public static Action OnActivity;

        /// <summary>"הסתר סמן" מהאייפון: לא מציירים את הסמן בכלל. נשמר בקובץ (נשאר גם אחרי הפעלה מחדש).</summary>
        public static bool CursorHidden
        {
            get { try { return File.Exists(CursorFlag); } catch { return false; } }
            set
            {
                try { if (value) { Directory.CreateDirectory(Program.DataDir); File.WriteAllText(CursorFlag, "1"); } else if (File.Exists(CursorFlag)) File.Delete(CursorFlag); }
                catch (Exception e) { Program.Log("cursor flag: " + e.Message); }
            }
        }
        static string CursorFlag => Path.Combine(Program.DataDir, "cursor-hidden.flag");

        public static void Run(IEnumerable<string> lines)
        {
            try { OnActivity?.Invoke(); } catch { }
            lock (gate)
                foreach (var l in lines)
                {
                    try { Handle(l.Trim()); }
                    catch (Exception e) { Program.Log("input: " + e.Message); }
                }
        }

        static void Handle(string line)
        {
            if (line.Length == 0) return;
            var parts = line.Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
            string a1 = parts.Length > 1 ? parts[1] : "", a2 = parts.Length > 2 ? parts[2] : "";
            switch (parts[0])
            {
                case "m": Mouse(MOVE, Clamp(a1), Clamp(a2), 0); break;
                case "c": Click(a1); break;
                case "dbl": Click("l"); Click("l"); break;
                case "d": Mouse(a1 == "r" ? RDOWN : LDOWN, 0, 0, 0); break;
                case "u": Mouse(a1 == "r" ? RUP : LUP, 0, 0, 0); break;
                case "w": Mouse(WHEEL, 0, 0, Clamp(a1) * 40); break;
                case "h": Mouse(HWHEEL, 0, 0, Clamp(a1) * 40); break;
                case "t": TypeText(Encoding.UTF8.GetString(Convert.FromBase64String(a1))); break;
                case "k": Combo(a1); break;
                case "o": CursorHidden = a1 == "0"; break; // o 0 = הסתר סמן, o 1 = הצג
            }
        }

        static int Clamp(string s) => int.TryParse(s, out var v) ? Math.Max(-3000, Math.Min(3000, v)) : 0;

        static void Click(string b)
        {
            if (b == "r") { Mouse(RDOWN, 0, 0, 0); Mouse(RUP, 0, 0, 0); }
            else if (b == "m") { Mouse(MDOWN, 0, 0, 0); Mouse(MUP, 0, 0, 0); }
            else { Mouse(LDOWN, 0, 0, 0); Mouse(LUP, 0, 0, 0); }
        }

        static void TypeText(string text)
        {
            foreach (var ch in text)
            {
                if (ch == '\n') { Key(0x0D, false); Key(0x0D, true); continue; }
                if (ch == '\r') continue;
                Unicode(ch, false); Unicode(ch, true);
            }
        }

        static readonly Dictionary<string, ushort> Names = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B,
            ["enter"] = 0x0D, ["backspace"] = 0x08, ["tab"] = 0x09, ["esc"] = 0x1B, ["space"] = 0x20,
            ["delete"] = 0x2E, ["insert"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
            ["volup"] = 0xAF, ["voldown"] = 0xAE, ["mute"] = 0xAD, ["printscreen"] = 0x2C, ["menu"] = 0x5D,
        };
        static readonly HashSet<ushort> Extended = new HashSet<ushort> { 0x2E, 0x2D, 0x24, 0x23, 0x21, 0x22, 0x25, 0x26, 0x27, 0x28, 0x5B, 0x5D, 0x2C };

        static void Combo(string combo)
        {
            var vks = new List<ushort>();
            foreach (var name in combo.Split('+'))
            {
                if (Names.TryGetValue(name, out var vk)) vks.Add(vk);
                else if (name.Length == 1 && char.IsLetterOrDigit(name[0])) vks.Add((ushort)char.ToUpperInvariant(name[0]));
                else if (name.Length >= 2 && (name[0] == 'f' || name[0] == 'F') && int.TryParse(name.Substring(1), out var f) && f >= 1 && f <= 12) vks.Add((ushort)(0x6F + f));
                else return; // שם לא מוכר — לא לוחצים כלום
            }
            foreach (var vk in vks) Key(vk, false, Extended.Contains(vk));
            for (int i = vks.Count - 1; i >= 0; i--) Key(vks[i], true, Extended.Contains(vks[i]));
        }

        const uint MOVE = 0x1, LDOWN = 0x2, LUP = 0x4, RDOWN = 0x8, RUP = 0x10, MDOWN = 0x20, MUP = 0x40, WHEEL = 0x800, HWHEEL = 0x1000;
        const uint KEYUP = 0x2, UNICODE = 0x4, EXTENDED = 0x1;

        [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public MOUSEINPUT m; [FieldOffset(0)] public KEYBDINPUT k; }
        [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public UNION u; }

        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        static void Send(INPUT i) => SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT)));

        static void Mouse(uint flags, int dx, int dy, int data)
        {
            var i = new INPUT { type = 0 };
            i.u.m.dx = dx; i.u.m.dy = dy; i.u.m.flags = flags; i.u.m.data = unchecked((uint)data);
            Send(i);
        }

        static void Key(ushort vk, bool up, bool extended = false)
        {
            var i = new INPUT { type = 1 };
            i.u.k.vk = vk; i.u.k.flags = (up ? KEYUP : 0) | (extended ? EXTENDED : 0);
            Send(i);
        }

        static void Unicode(char ch, bool up)
        {
            var i = new INPUT { type = 1 };
            i.u.k.scan = ch; i.u.k.flags = UNICODE | (up ? KEYUP : 0);
            Send(i);
        }
    }
}
