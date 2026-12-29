// רשת Wi-Fi עצמאית של המחשב, לשליטה מהאייפון בלי אינטרנט, בלי בלוטוס ובלי נתב.
// "נקודה חמה לניידים" של Windows 10 דורשת חיבור אינטרנט לשתף; כאן משתמשים ב-Wi-Fi Direct
// (Autonomous Group Owner + Legacy), שמופיע באייפון כרשת WPA2 רגילה וגם כשאין אינטרנט.
// רץ בתהליך הרקע. השם והסיסמה נקבעים בחלון Ctrl+Shift+Q ← "רשת לאייפון"; בהתחלה הם אקראיים.
// הסיסמה נשמרת מוצפנת (DPAPI) ולא נשלחת לענן ולא נכתבת ליומן.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
#if NETFRAMEWORK
using Windows.Devices.WiFiDirect;
using Windows.Security.Credentials;
#endif

namespace LuachScreen
{
    sealed class WifiConfig
    {
        public bool Enabled = true;
        public string Ssid = "", Password = "";

        static string FilePath => Path.Combine(Program.DataDir, "wifi.dat");
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("luach-wifi-v1");
        public static DateTime Stamp { get { try { return File.GetLastWriteTimeUtc(FilePath); } catch { return DateTime.MinValue; } } }

        /// <summary>null = תקין, אחרת הודעה לאדם.</summary>
        public static string Check(string ssid, string pw)
        {
            if (string.IsNullOrWhiteSpace(ssid) || Encoding.UTF8.GetByteCount(ssid) > 32) return "שם הרשת: עד 32 תווים באנגלית (16 בעברית)";
            if (pw == null || pw.Length < 8 || pw.Length > 63 || pw.Any(c => c < 32 || c > 126)) return "סיסמת הרשת: 8 עד 63 תווים, באנגלית ובמספרים";
            return null;
        }

        public static WifiConfig Load()
        {
            if (!File.Exists(FilePath)) return Create();
            try
            {
                var b = File.ReadAllBytes(FilePath);
#if NETFRAMEWORK
                b = ProtectedData.Unprotect(b, Entropy, DataProtectionScope.LocalMachine);
#endif
                var p = Encoding.UTF8.GetString(b).Split('\n');
                if (p.Length == 3 && Check(p[1], p[2]) == null) return new WifiConfig { Enabled = p[0] == "1", Ssid = p[1], Password = p[2] };
            }
            catch (IOException) { throw; } // נכתב ברגע זה — ננסה שוב, לא דורסים
            catch (Exception ex) { Program.Log("wifi config: " + ex.Message); }
            return Create();
        }

        static WifiConfig Create()
        {
            var c = new WifiConfig { Ssid = "NET-" + Pick("ABCDEFGHJKMNPQRSTUVWXYZ23456789", 4), Password = Pick("abcdefghjkmnpqrstuvwxyz23456789", 10) };
            c.Save();
            return c;
        }

        static string Pick(string chars, int n)
        {
            var sb = new StringBuilder(); var b = new byte[1]; int max = 256 - 256 % chars.Length;
            using (var rng = RandomNumberGenerator.Create())
                while (sb.Length < n) { rng.GetBytes(b); if (b[0] < max) sb.Append(chars[b[0] % chars.Length]); }
            return sb.ToString();
        }

        public void Save()
        {
            Directory.CreateDirectory(Program.DataDir);
            var b = Encoding.UTF8.GetBytes((Enabled ? "1" : "0") + "\n" + Ssid + "\n" + Password);
#if NETFRAMEWORK
            b = ProtectedData.Protect(b, Entropy, DataProtectionScope.LocalMachine);
#endif
            File.WriteAllBytes(FilePath, b);
        }
    }

    static class WifiAp
    {
        const string UsualAddress = "192.168.137.1"; // הרגיל ב-Windows; הכתובת בפועל נקראת מהמתאם

        /// <summary>כתובת המחשב ברשת שהוא יוצר.</summary>
        public static string CurrentAddress()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.Description.IndexOf("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !ua.Address.ToString().StartsWith("169.254.")) return ua.Address.ToString();
                }
            }
            catch { }
            return UsualAddress;
        }

        static string StatusFile => Path.Combine(Program.DataDir, "wifi-status.txt");
        static string status = "off";
        public static string Status
        {
            get => status;
            private set
            {
                if (status == value) return;
                status = value;
                Program.Log("wifi: " + value);
                try { File.WriteAllText(StatusFile, value); } catch { }
            }
        }

        /// <summary>המצב כפי שתהליך הרקע כתב אותו (חלון הלוח הוא תהליך נפרד).</summary>
        public static string ReadStatus() { try { return File.ReadAllText(StatusFile).Trim(); } catch { return ""; } }

        public static string Describe(string s)
        {
            if (s == "on") return "✓ הרשת פועלת";
            if (s == "off") return "הרשת כבויה";
            if (s == "starting" || s == "") return "מפעיל את הרשת…";
            if (s.Contains("RadioNotAvailable")) return "⚠ ה-Wi-Fi במחשב כבוי או שאין מתאם";
            if (s.Contains("UnsupportedHardware")) return "⚠ מתאם ה-Wi-Fi לא תומך ביצירת רשת";
            if (s.Contains("ResourceInUse")) return "⚠ ה-Wi-Fi תפוס (אולי הנקודה החמה של Windows פועלת)";
            return "⚠ " + s;
        }

        static bool started;
        public static void Start()
        {
            if (started) return;
            started = true;
            try { File.WriteAllText(StatusFile, status); } catch { }
#if NETFRAMEWORK
            new Thread(Loop) { IsBackground = true, Name = "wifi-ap" }.Start();
#endif
        }

#if NETFRAMEWORK
        static WiFiDirectAdvertisementPublisher publisher;
        static WiFiDirectConnectionListener listener;
        static readonly Dictionary<string, WiFiDirectDevice> devices = new Dictionary<string, WiFiDirectDevice>();
        static volatile bool dead;

        static void Loop()
        {
            var stamp = DateTime.MinValue;
            DateTime retryAt = DateTime.MinValue;
            while (true)
            {
                try
                {
                    var now = WifiConfig.Stamp;
                    bool changed = now != stamp;
                    if (changed || (dead && DateTime.UtcNow >= retryAt))
                    {
                        var cfg = WifiConfig.Load();
                        stamp = WifiConfig.Stamp;
                        StopAp();
                        dead = false;
                        retryAt = DateTime.UtcNow.AddSeconds(30); // נכשל (Wi-Fi כבוי, הדונגל נותק) — מנסים שוב
                        if (cfg.Enabled) StartAp(cfg); else Status = "off";
                    }
                }
                catch (Exception ex) { Status = "error: " + ex.Message; dead = true; }
                Thread.Sleep(3000);
            }
        }

        static void StartAp(WifiConfig cfg)
        {
            // המאזין חייב להיות פעיל לפני הפרסום; בלי לאשר כל טלפון (FromIdAsync) הוא לא מקבל כתובת
            listener = new WiFiDirectConnectionListener();
            listener.ConnectionRequested += OnConnection;

            var p = new WiFiDirectAdvertisementPublisher();
            p.Advertisement.IsAutonomousGroupOwnerEnabled = true;
            p.Advertisement.LegacySettings.IsEnabled = true;
            p.Advertisement.LegacySettings.Ssid = cfg.Ssid;
            p.Advertisement.LegacySettings.Passphrase = new PasswordCredential { Password = cfg.Password };
            p.StatusChanged += (s, a) =>
            {
                if (!ReferenceEquals(s, publisher) && !ReferenceEquals(p, publisher)) return; // פרסום ישן שהוחלף
                if (a.Status == WiFiDirectAdvertisementPublisherStatus.Started) Status = "on";
                else if (a.Status == WiFiDirectAdvertisementPublisherStatus.Aborted) { Status = "error: " + a.Error; dead = true; }
                else if (a.Status == WiFiDirectAdvertisementPublisherStatus.Stopped) dead = true;
            };
            publisher = p;
            if (!Status.StartsWith("error")) Status = "starting";
            p.Start();
        }

        static void StopAp()
        {
            var p = publisher; publisher = null;
            try { p?.Stop(); } catch { }
            if (listener != null) { try { listener.ConnectionRequested -= OnConnection; } catch { } listener = null; }
            lock (devices) { foreach (var d in devices.Values) try { d.Dispose(); } catch { } devices.Clear(); }
            if (p != null) Thread.Sleep(1500);
        }

        static async void OnConnection(WiFiDirectConnectionListener sender, WiFiDirectConnectionRequestedEventArgs args)
        {
            try
            {
                using (var req = args.GetConnectionRequest())
                {
                    var id = req.DeviceInformation.Id;
                    var dev = await WiFiDirectDevice.FromIdAsync(id);
                    if (dev == null) { Program.Log("wifi: phone was not accepted"); return; }
                    lock (devices)
                    {
                        if (devices.TryGetValue(id, out var old) && !ReferenceEquals(old, dev)) try { old.Dispose(); } catch { }
                        devices[id] = dev; // חייבים להחזיק את האובייקט — אחרת Windows מנתק
                    }
                    dev.ConnectionStatusChanged += (d, _) =>
                    {
                        if (d.ConnectionStatus != WiFiDirectConnectionStatus.Disconnected) return;
                        lock (devices) if (devices.TryGetValue(id, out var cur) && ReferenceEquals(cur, dev)) devices.Remove(id);
                        try { dev.Dispose(); } catch { }
                        Program.Log("wifi: phone disconnected");
                    };
                    Program.Log("wifi: phone connected");
                }
            }
            catch (Exception ex) { Program.Log("wifi connection: " + ex.Message); }
        }
#endif
    }
}
