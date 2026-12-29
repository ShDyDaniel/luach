// סרטונים שמועברים מהאייפון ישר למחשב (רשת מקומית / הרשת של המחשב) — בלי אינטרנט ובלי Cloudinary.
// נשמרים ב-C:\luach\data\media ומוגשים ב-/media/<קובץ> עם Range (חובה לניגון וידאו).
// קובץ שכבר לא מופיע בגלריה או בסרטון היומי נמחק אחרי יממה.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LuachScreen
{
    static class MediaStore
    {
        public const long MaxFile = 4L * 1024 * 1024 * 1024;
        const long KeepFree = 2L * 1024 * 1024 * 1024; // תמיד משאירים מקום ל-Windows
        static readonly Dictionary<string, string> Types = new Dictionary<string, string>
        {
            [".mp4"] = "video/mp4", [".m4v"] = "video/mp4", [".mov"] = "video/mp4", [".webm"] = "video/webm",
        };
        static readonly Regex NameRe = new Regex(@"^v[a-z0-9]{8,60}\.(mp4|m4v|mov|webm)$");
        static string Dir => Path.Combine(Program.DataDir, "media");

        public static string TypeOf(string file) => Types.TryGetValue(Path.GetExtension(file), out var t) ? t : null;

        /// <summary>נתיב לקובץ קיים, או null. רק שמות שאנחנו יצרנו (אין יציאה מהתיקייה).</summary>
        public static string Find(string name)
        {
            if (name == null || !NameRe.IsMatch(name)) return null;
            var f = Path.Combine(Dir, name);
            return File.Exists(f) ? f : null;
        }

        /// <summary>שומר את הזרם לקובץ. מחזיר את השם, או זורק עם הודעה לאדם.</summary>
        public static string Save(string originalName, long length, Func<byte[], int> read)
        {
            var ext = "";
            try { ext = (Path.GetExtension(originalName ?? "") ?? "").ToLowerInvariant(); } catch { }
            if (!Types.ContainsKey(ext)) throw new MediaException("סוג הקובץ לא נתמך (צריך MP4 או MOV)");
            if (length <= 0) throw new MediaException("הקובץ ריק");
            if (length > MaxFile) throw new MediaException("הסרטון גדול מדי (עד 4GB)");
            Directory.CreateDirectory(Dir);
            try
            {
                if (new DriveInfo(Path.GetFullPath(Dir)).AvailableFreeSpace - length < KeepFree) throw new MediaException("אין מספיק מקום פנוי במחשב");
            }
            catch (ArgumentException) { }
            var name = "v" + DateTime.UtcNow.Ticks.ToString("x") + Guid.NewGuid().ToString("N").Substring(0, 10) + ext;
            var final = Path.Combine(Dir, name);
            var part = final + ".part";
            try
            {
                using (var f = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    var buf = new byte[1 << 16];
                    long have = 0;
                    while (have < length)
                    {
                        int n = read(buf);
                        if (n <= 0) throw new IOException("eof");
                        n = (int)Math.Min(n, length - have);
                        f.Write(buf, 0, n);
                        have += n;
                    }
                }
                File.Move(part, final);
            }
            catch { try { File.Delete(part); } catch { } throw; }
            return name;
        }

        /// <summary>HEVC (H.265) — ברירת המחדל של צילום באייפון; ברוב מחשבי Windows 10 הוא לא מתנגן בלי תוסף.</summary>
        public static bool IsHevc(string name)
        {
            var path = Find(name);
            if (path == null) return false;
            try
            {
                using (var f = File.OpenRead(path))
                {
                    var h = new byte[16];
                    long pos = 0;
                    while (pos + 8 <= f.Length)
                    {
                        f.Position = pos;
                        if (Fill(f, h, 8) < 8) return false;
                        long size = (long)h[0] << 24 | (long)h[1] << 16 | (long)h[2] << 8 | h[3];
                        var type = Encoding.ASCII.GetString(h, 4, 4);
                        if (size == 1) { if (Fill(f, h, 8) < 8) return false; size = 0; for (int i = 0; i < 8; i++) size = size << 8 | h[i]; }
                        else if (size == 0) size = f.Length - pos;
                        if (size < 8) return false;
                        if (type == "moov")
                        {
                            var b = new byte[(int)Math.Min(size, 32 * 1024 * 1024)];
                            f.Position = pos;
                            var s = Encoding.ASCII.GetString(b, 0, Fill(f, b, b.Length));
                            return s.Contains("hvc1") || s.Contains("hev1") || s.Contains("dvh1") || s.Contains("dvhe");
                        }
                        pos += size;
                    }
                }
            }
            catch (IOException) { }
            return false;
        }

        static int Fill(Stream f, byte[] b, int n) { int have = 0; while (have < n) { int r = f.Read(b, have, n - have); if (r <= 0) break; have += r; } return have; }

        /// <summary>מוחק קבצים שלא בשימוש. inUse = ה-JSON של הגלריה וההגדרות; אם אחד חסר לא מוחקים כלום.</summary>
        public static void Clean(params string[] inUse)
        {
            try
            {
                if (inUse.Any(string.IsNullOrEmpty) || !Directory.Exists(Dir)) return;
                foreach (var f in Directory.GetFiles(Dir))
                {
                    if (File.GetLastWriteTimeUtc(f) > DateTime.UtcNow.AddDays(-1)) continue;
                    var name = Path.GetFileName(f);
                    if (inUse.Any(j => j.Contains(name))) continue;
                    try { File.Delete(f); Program.Log("media: removed " + name); } catch { }
                }
            }
            catch (Exception ex) { Program.Log("media clean: " + ex.Message); }
        }

        /// <summary>"bytes=a-b" → טווח. null = לא תקין (416).</summary>
        public static (long from, long to)? ParseRange(string h, long len)
        {
            var m = Regex.Match(h ?? "", @"^bytes=(\d{0,18})-(\d{0,18})$");
            if (!m.Success) return null;
            string a = m.Groups[1].Value, b = m.Groups[2].Value;
            if (a == "" && b == "") return null;
            long from, to = len - 1;
            if (a == "") from = Math.Max(0, len - long.Parse(b));
            else { from = long.Parse(a); if (b != "") to = Math.Min(to, long.Parse(b)); }
            if (from > to || from >= len) return null;
            return (from, to);
        }
    }

    sealed class MediaException : Exception { public MediaException(string m) : base(m) { } }
}
