// לוח הקומה — מזריק עכבר ומקלדת לכל Windows לפי פקודות מהשרת המקומי (luach-local.js).
// כל שורה ב-stdin היא פקודה אחת:
//   m <dx> <dy>          הזזת העכבר יחסית
//   c <l|r|m>            לחיצה        dbl            לחיצה כפולה (שמאלי)
//   d <l|r> / u <l|r>    לחיצה ממושכת / שחרור (לגרירה)
//   w <n>                גלילה אנכית (חיובי = למעלה)      h <n>   גלילה אופקית
//   t <base64-utf8>      הקלדת טקסט (כל שפה)
//   k <combo>            צירוף מקשים, למשל: enter, backspace, ctrl+c, alt+tab, win, ctrl+shift+esc
//   p                    בדיקת חיים (עונה "ok")
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace LuachInput
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Console.InputEncoding = Encoding.UTF8;
            string line;
            while ((line = Console.In.ReadLine()) != null)
            {
                try { Handle(line.Trim()); }
                catch (Exception e) { Console.Error.WriteLine("error: " + e.Message); }
            }
        }

        static void Handle(string line)
        {
            if (line.Length == 0) return;
            var parts = line.Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
            string a1 = parts.Length > 1 ? parts[1] : "", a2 = parts.Length > 2 ? parts[2] : "";
            switch (parts[0])
            {
                case "m": Inj.Mouse(Inj.MOVE, Clamp(a1), Clamp(a2), 0); break;
                case "c": Click(a1); break;
                case "dbl": Click("l"); Click("l"); break;
                case "d": Inj.Mouse(a1 == "r" ? Inj.RDOWN : Inj.LDOWN, 0, 0, 0); break;
                case "u": Inj.Mouse(a1 == "r" ? Inj.RUP : Inj.LUP, 0, 0, 0); break;
                case "w": Inj.Mouse(Inj.WHEEL, 0, 0, Clamp(a1) * 40); break;
                case "h": Inj.Mouse(Inj.HWHEEL, 0, 0, Clamp(a1) * 40); break;
                case "t": TypeText(Encoding.UTF8.GetString(Convert.FromBase64String(a1))); break;
                case "k": Combo(a1); break;
                case "p": Console.Out.WriteLine("ok"); Console.Out.Flush(); break;
            }
        }

        static int Clamp(string s) => int.TryParse(s, out var v) ? Math.Max(-3000, Math.Min(3000, v)) : 0;

        static void Click(string b)
        {
            if (b == "r") { Inj.Mouse(Inj.RDOWN, 0, 0, 0); Inj.Mouse(Inj.RUP, 0, 0, 0); }
            else if (b == "m") { Inj.Mouse(Inj.MDOWN, 0, 0, 0); Inj.Mouse(Inj.MUP, 0, 0, 0); }
            else { Inj.Mouse(Inj.LDOWN, 0, 0, 0); Inj.Mouse(Inj.LUP, 0, 0, 0); }
        }

        static void TypeText(string text)
        {
            foreach (var ch in text)
            {
                if (ch == '\n') { Inj.Key(0x0D, false); Inj.Key(0x0D, true); continue; }
                if (ch == '\r') continue;
                Inj.Unicode(ch, false); Inj.Unicode(ch, true);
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
            foreach (var vk in vks) Inj.Key(vk, false, Extended.Contains(vk));
            for (int i = vks.Count - 1; i >= 0; i--) Inj.Key(vks[i], true, Extended.Contains(vks[i]));
        }
    }

    static class Inj
    {
        public const uint MOVE = 0x1, LDOWN = 0x2, LUP = 0x4, RDOWN = 0x8, RUP = 0x10, MDOWN = 0x20, MUP = 0x40, WHEEL = 0x800, HWHEEL = 0x1000;
        const uint KEYUP = 0x2, UNICODE = 0x4, EXTENDED = 0x1;

        [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public MOUSEINPUT m; [FieldOffset(0)] public KEYBDINPUT k; }
        [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public UNION u; }

        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        static void Send(INPUT i) => SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT)));

        public static void Mouse(uint flags, int dx, int dy, int data)
        {
            var i = new INPUT { type = 0 };
            i.u.m.dx = dx; i.u.m.dy = dy; i.u.m.flags = flags; i.u.m.data = unchecked((uint)data);
            Send(i);
        }

        public static void Key(ushort vk, bool up, bool extended = false)
        {
            var i = new INPUT { type = 1 };
            i.u.k.vk = vk; i.u.k.flags = (up ? KEYUP : 0) | (extended ? EXTENDED : 0);
            Send(i);
        }

        public static void Unicode(char ch, bool up)
        {
            var i = new INPUT { type = 1 };
            i.u.k.scan = ch; i.u.k.flags = UNICODE | (up ? KEYUP : 0);
            Send(i);
        }
    }
}
