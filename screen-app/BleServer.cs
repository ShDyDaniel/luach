// השידור בבלוטוס (Windows 10/11, BLE בתפקיד "התקן") — רץ בתהליך הרקע, כך שעובד גם כשהלוח סגור.
// בלי צימוד ובלי שום חלון: המאפיינים פתוחים ברמת הבלוטוס, וכל ההגנה בהצפנה של BleLink.
// השם שמופיע בסריקה הוא שם המחשב ב-Windows (לא "לוח הקומה"), והאייפון מוצא את ההתקן לפי מזהה שירות אקראי.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
#if NETFRAMEWORK
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;
#endif

namespace LuachScreen
{
    static class BleServer
    {
        // מזהים אקראיים — זהים בדף (ble.js)
        public static readonly Guid ServiceId = new Guid("c3f1a8e2-5b7d-4e19-9a64-2d8b0f7e1c53");
        public static readonly Guid HelloId = new Guid("c3f1a8e2-5b7d-4e19-9a64-2d8b0f7e1c54");
        public static readonly Guid RxId = new Guid("c3f1a8e2-5b7d-4e19-9a64-2d8b0f7e1c55");
        public static readonly Guid TxId = new Guid("c3f1a8e2-5b7d-4e19-9a64-2d8b0f7e1c56");

        public static string Status { get; private set; } = "off";
        static bool started;

        public static void Start()
        {
            if (started) return;
            started = true;
            LocalServer.OnBroadcast += BleLink.Broadcast;
#if NETFRAMEWORK
            new Thread(() =>
            {
                while (true)
                {
                    try { if (Run().GetAwaiter().GetResult()) return; }
                    catch (Exception ex) { Status = "error: " + ex.Message; Program.Log("ble: " + ex); }
                    Thread.Sleep(60000); // אין מתאם / בלוטוס כבוי — מנסים שוב
                }
            }) { IsBackground = true, Name = "ble" }.Start();
#endif
        }

#if NETFRAMEWORK
        static GattServiceProvider provider;
        static GattLocalCharacteristic tx;
        static readonly Dictionary<string, GattSubscribedClient> subs = new Dictionary<string, GattSubscribedClient>();
        static readonly HashSet<string> watched = new HashSet<string>();

        static IBuffer Buf(byte[] b) { var w = new DataWriter(); w.WriteBytes(b); return w.DetachBuffer(); }
        static byte[] Bytes(IBuffer buf) { var b = new byte[buf.Length]; using (var r = DataReader.FromBuffer(buf)) r.ReadBytes(b); return b; }

        /// <summary>true = משדר (או שאין תמיכה בכלל — לא מנסים שוב).</summary>
        static async Task<bool> Run()
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter == null) { Status = "no adapter"; return false; }
            if (!adapter.IsLowEnergySupported || !adapter.IsPeripheralRoleSupported) { Status = "not supported"; Program.Log("ble: adapter has no peripheral role"); return true; }

            var res = await GattServiceProvider.CreateAsync(ServiceId);
            if (res.Error != BluetoothError.Success) { Status = "error: " + res.Error; Program.Log("ble: create " + res.Error); return false; }
            provider = res.ServiceProvider;

            var hello = await Char(HelloId, GattCharacteristicProperties.Read);
            var rx = await Char(RxId, GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse);
            tx = await Char(TxId, GattCharacteristicProperties.Notify);

            hello.ReadRequested += async (s, a) =>
            {
                var d = a.GetDeferral();
                try
                {
                    var req = await a.GetRequestAsync();
                    if (req == null) return;
                    var c = Client(a.Session);
                    int chunk = Math.Max(19, Math.Min(240, a.Session.MaxPduSize - 3 - 1));
                    c.NotifyChunk = chunk;
                    req.RespondWithValue(Buf(BleLink.Hello(c, chunk)));
                }
                catch (Exception ex) { Program.Log("ble read: " + ex.Message); }
                finally { d.Complete(); }
            };
            rx.WriteRequested += async (s, a) =>
            {
                var d = a.GetDeferral();
                try
                {
                    var req = await a.GetRequestAsync();
                    if (req == null) return;
                    var data = Bytes(req.Value);
                    if (req.Option == GattWriteOption.WriteWithResponse) req.Respond();
                    BleLink.OnChunk(Client(a.Session), data);
                }
                catch (Exception ex) { Program.Log("ble write: " + ex.Message); }
                finally { d.Complete(); }
            };
            tx.SubscribedClientsChanged += (s, a) =>
            {
                lock (subs)
                {
                    subs.Clear();
                    foreach (var sc in tx.SubscribedClients) subs[sc.Session.DeviceId.Id] = sc;
                }
            };

            provider.AdvertisementStatusChanged += (s, a) => { Status = a.Status.ToString(); Program.Log("ble: " + a.Status + (a.Error != BluetoothError.Success ? " " + a.Error : "")); };
            provider.StartAdvertising(new GattServiceProviderAdvertisingParameters { IsConnectable = true, IsDiscoverable = true });
            Status = "advertising";
            Program.Log("ble: advertising");
            return true;
        }

        static async Task<GattLocalCharacteristic> Char(Guid id, GattCharacteristicProperties props)
        {
            var r = await provider.Service.CreateCharacteristicAsync(id, new GattLocalCharacteristicParameters
            {
                CharacteristicProperties = props,
                ReadProtectionLevel = GattProtectionLevel.Plain,   // בלי צימוד (אין חלון על המסך) — ההצפנה ב-BleLink
                WriteProtectionLevel = GattProtectionLevel.Plain,
            });
            if (r.Error != BluetoothError.Success) throw new Exception("characteristic " + r.Error);
            return r.Characteristic;
        }

        static BleClient Client(GattSession session)
        {
            var id = session.DeviceId.Id;
            var c = BleLink.Find(id);
            if (c != null) return c;
            c = new BleClient { Id = id };
            c.SendChunk = ch => Notify(id, ch);
            BleLink.Add(c);
            lock (watched)
                if (watched.Add(id))
                    session.SessionStatusChanged += (s, a) =>
                    {
                        if (a.Status == GattSessionStatus.Closed) { BleLink.Remove(id); lock (watched) watched.Remove(id); lock (subs) subs.Remove(id); Program.Log("ble: phone disconnected"); }
                    };
            return c;
        }

        /// <summary>שולח חתיכה לאייפון אחד (מחכים לכל אחת — הסדר חשוב).</summary>
        static void Notify(string id, byte[] chunk)
        {
            GattSubscribedClient sc;
            lock (subs) subs.TryGetValue(id, out sc);
            if (sc == null)
            {
                foreach (var x in tx.SubscribedClients) if (x.Session.DeviceId.Id == id) sc = x;
                if (sc == null) return;
            }
            try { tx.NotifyValueAsync(Buf(chunk), sc).AsTask().Wait(5000); } catch { }
        }
#endif
    }
}
