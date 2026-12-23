using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Nabiz
{
    // ---- Disk başına işlem G/Ç'si (4.0) ----
    // Hangi işlemin HANGİ fiziksel diske ne kadar okuyup yazdığını Windows yalnızca olay izlemeyle (ETW) verir.
    // İşlem sayaçları (Görev Yöneticisi'nin "Disk" sütunu) diske göre ayrılmaz; ağ ve aygıt G/Ç'sini de içerir.
    // Burada Windows'un "Microsoft-Windows-Kernel-Disk" sağlayıcısı dinlenir: her disk okuma / yazmasında disk
    // numarası, bayt sayısı ve isteği yapan iş parçacığı gelir; iş parçacığından işlem bulunur.
    //  • Yalnızca gerektiğinde çalışır: disk ayrıntısı (birden çok disk varken) açılınca başlar, 60 sn kullanılmazsa
    //    kendiliğinden kapanır (boşuna olay toplanmaz).
    //  • Yönetici izni gerekir; yoksa Running = false kalır ve arayüz tüm disklerin toplam G/Ç'sine döner.
    //
    // 4.0 düzeltmesi (veriler geç geliyor, grafikle örtüşmüyordu; özellikle sistem diski olmayan disklerde):
    //  1) Windows olayları bir tampon dolunca ya da ancak zamanlayıcıyla teslim eder. Az kullanılan diskte tampon geç
    //     dolduğu için olaylar gecikip toplu geliyordu. Artık tampon 200 ms'de bir ve her ölçümden hemen önce boşaltılır.
    //  2) Hızlar yumuşatılıyordu (birkaç saniyelik gecikme). Artık grafik gibi son ölçüm aralığının gerçek hızı yazılır.
    //  3) Dosyaya yazılan veri önce Windows önbelleğine gider; diske birkaç saniye sonra Windows'un "tembel yazıcısı"
    //     (System işlemi) yazar. Bu yüzden yazmalar "System"e çıkıyordu. Artık hangi işlemin hangi dosyaya yazdığı da
    //     izlenir (Microsoft-Windows-Kernel-File, yalnızca yazma olayları) ve System'in yaptığı disk yazması, o dosyaya
    //     en son yazan işleme bağlanır (Kaynak İzleyicisi'ndeki gibi).
    public static class DiskMon
    {
        public sealed class Stat
        {
            public int Disk, Pid;
            public double R, W;          // bayt/sn (son ölçüm aralığı)
            public long TotR, TotW;      // izleme başladığından beri bayt
        }

        public static volatile bool Running;
        public static volatile string Error = "";
        public static volatile Stat[] Last = new Stat[0];

        static readonly Guid KernelDisk = new Guid("C7BDE69A-E1E0-4177-B6EF-283AD1525271");
        static readonly Guid KernelFile = new Guid("EDD08927-9CC4-4E65-B970-C2560FB5C289");
        const ulong KernelFileWrite = 0x200;        // KERNEL_FILE_KEYWORD_WRITE
        const string SessionName = "NABIZ-DiskMon";
        static TraceEventSession session;
        static volatile bool starting, stopping;
        static DateTime lastUse = DateTime.MinValue, startedAt, failedAt = DateTime.MinValue;
        static long events;                 // Kernel-Disk'ten gelen tüm olaylar
        static double pdhBytes;             // izleme başladığından beri performans sayaçlarının gördüğü disk trafiği
        static Timer flusher;

        // Olay iş parçacığı yazar, ölçüm iş parçacığı devralır (kilitle değiş tokuş)
        static readonly object gate = new object();
        static Dictionary<long, long[]> acc = new Dictionary<long, long[]>(), spare = new Dictionary<long, long[]>();

        // ---- Durum ----
        // 0 kapalı, 1 başlıyor, 2 çalışıyor, 3 çalışıyor ama Windows olay vermiyor (diskte trafik olduğu hâlde)
        public static int State
        {
            get
            {
                if (starting) return 1;
                if (!Running) return 0;
                if (Interlocked.Read(ref events) > 0) return 2;
                // Hiç olay gelmemesi ancak disklerde gerçekten trafik varsa sorundur (boşta duran diskte olay olmaz).
                // Eskiden ilk 10 sn olay gelmeyince (ör. o an hiçbir disk kullanılmıyorsa) "olay vermedi" yazıyordu.
                return (DateTime.UtcNow - startedAt).TotalSeconds > 10 && pdhBytes > 8 * 1048576.0 ? 3 : 2;
            }
        }

        // Arayüz, disk ayrıntısı görünürken her ölçümde çağırır
        public static void Use()
        {
            lastUse = DateTime.UtcNow;
            if (Running || starting || session != null) return;
            if (!string.IsNullOrEmpty(Error) && (DateTime.UtcNow - failedAt).TotalSeconds < 30) return;   // izin yoksa her saniye denenmez
            Start();
        }

        // Her ölçümde: uzun süre kullanılmadıysa kapat
        public static void IdleCheck()
        {
            if ((Running || session != null) && !starting && (DateTime.UtcNow - lastUse).TotalSeconds > 60) Stop();
        }

        static void Start()
        {
            starting = true;
            stopping = false;
            new Thread(() =>                         // kendi iş parçacığında (4.1; bkz. NetMon.Start)
            {
                TraceEventSession s = null;
                try
                {
                    s = new TraceEventSession(SessionName);
                    s.StopOnDispose = true;
                    s.BufferSizeMB = 4;
                    var reg = new RegisteredTraceEventParser(s.Source);
                    reg.All += OnEvent;
                    s.EnableProvider(KernelDisk, TraceEventLevel.Verbose, ulong.MaxValue);
                    try { s.EnableProvider(KernelFile, TraceEventLevel.Verbose, KernelFileWrite); } catch { }   // olmazsa yalnızca disk olayları
                    session = s;
                    lock (gate) { acc.Clear(); }
                    lock (rates) { rates.Clear(); idleSince.Clear(); }
                    Interlocked.Exchange(ref events, 0);
                    pdhBytes = 0;
                    tidPid.Clear();
                    foPid.Clear();
                    tidReset = DateTime.UtcNow;
                    startedAt = DateTime.UtcNow;
                    Running = true;
                    Error = "";
                    starting = false;
                    flusher = new Timer(_ => Flush(), null, 200, 200);
                    s.Source.Process();          // olaylar gelirken burada bekler
                }
                catch (Exception ex)
                {
                    Error = ex.Message;
                    failedAt = DateTime.UtcNow;
                    try { if (s != null) s.Dispose(); } catch { }
                }
                finally
                {
                    var f = flusher;
                    flusher = null;
                    if (f != null) try { f.Dispose(); } catch { }
                    starting = false;
                    Running = false;
                    if (ReferenceEquals(session, s)) session = null;
                    Last = new Stat[0];
                }
            }) { IsBackground = true, Name = "DiskMon" }.Start();
        }

        public static void Stop()
        {
            stopping = true;
            var f = flusher;
            flusher = null;
            if (f != null) try { f.Dispose(); } catch { }
            try { if (session != null) session.Dispose(); } catch { }
            session = null;
            Running = false;
            Last = new Stat[0];
        }

        // ---- Tampon boşaltma (ControlTrace / EVENT_TRACE_CONTROL_FLUSH) ----
        [DllImport("advapi32.dll", EntryPoint = "ControlTraceW", CharSet = CharSet.Unicode)]
        static extern uint ControlTrace(ulong handle, string sessionName, IntPtr properties, uint controlCode);

        static IntPtr flushBuf;
        static int flushBusy;

        static void Flush()
        {
            if (!Running || stopping) return;
            if (Interlocked.Exchange(ref flushBusy, 1) == 1) return;
            try
            {
                // EVENT_TRACE_PROPERTIES (120 bayt) + oturum adı ve dosya adı için yer
                const int propSize = 120, total = propSize + 2048;
                if (flushBuf == IntPtr.Zero) flushBuf = Marshal.AllocHGlobal(total);
                for (int i = 0; i < total; i += 4) Marshal.WriteInt32(flushBuf, i, 0);
                Marshal.WriteInt32(flushBuf, 0, total);                             // Wnode.BufferSize
                Marshal.WriteInt32(flushBuf, 44, 0x00020000);                       // Wnode.Flags = WNODE_FLAG_TRACED_GUID
                bool x64 = IntPtr.Size == 8;
                Marshal.WriteInt32(flushBuf, x64 ? 112 : 108, propSize + 1024);     // LogFileNameOffset
                Marshal.WriteInt32(flushBuf, x64 ? 116 : 112, propSize);            // LoggerNameOffset
                ControlTrace(0, SessionName, flushBuf, 3);                          // 3 = EVENT_TRACE_CONTROL_FLUSH
            }
            catch { }
            finally { Interlocked.Exchange(ref flushBusy, 0); }
        }

        // ---- Olaylar ----
        // Olay kimliği başına alan sırası (her olayda alan adı aranmaz)
        sealed class Idx { public int Kind, Disk = -1, Size = -1, Tid = -1, Fo = -1; }
        static readonly Dictionary<int, Idx> diskIdx = new Dictionary<int, Idx>();
        static readonly Dictionary<int, Idx> fileIdx = new Dictionary<int, Idx>();

        static Idx Info(TraceEvent d, Dictionary<int, Idx> cache, bool file)
        {
            int id = (int)d.ID;
            Idx x;
            if (cache.TryGetValue(id, out x)) return x;
            x = new Idx();
            var names = d.PayloadNames ?? new string[0];
            for (int i = 0; i < names.Length; i++)
            {
                string n = names[i] ?? "";
                if (x.Disk < 0 && n.Equals("DiskNumber", StringComparison.OrdinalIgnoreCase)) x.Disk = i;
                else if (x.Size < 0 && (n.Equals("TransferSize", StringComparison.OrdinalIgnoreCase) || n.Equals("IOSize", StringComparison.OrdinalIgnoreCase))) x.Size = i;
                else if (x.Tid < 0 && n.IndexOf("ThreadId", StringComparison.OrdinalIgnoreCase) >= 0) x.Tid = i;
                else if (x.Fo < 0 && n.Equals("FileObject", StringComparison.OrdinalIgnoreCase)) x.Fo = i;
            }
            string en = (d.EventName ?? "") + " " + (d.TaskName ?? "");
            if (file)
            {
                // Kernel-File: 16 = Write (yalnızca dosya nesnesi → işlem eşlemesi için)
                x.Kind = (id == 16 || en.IndexOf("Write", StringComparison.OrdinalIgnoreCase) >= 0) && x.Fo >= 0 ? 2 : 0;
            }
            else
            {
                // Kernel-Disk: 10 = DiskRead, 11 = DiskWrite; başka sürümlerde kimlik farklıysa olay adından anlaşılır
                if (id == 10) x.Kind = 1;
                else if (id == 11) x.Kind = 2;
                else if (en.IndexOf("Flush", StringComparison.OrdinalIgnoreCase) >= 0) x.Kind = 0;
                else if (en.IndexOf("Read", StringComparison.OrdinalIgnoreCase) >= 0) x.Kind = 1;
                else if (en.IndexOf("Write", StringComparison.OrdinalIgnoreCase) >= 0) x.Kind = 2;
                if (x.Disk < 0 || x.Size < 0) x.Kind = 0;
            }
            if (cache.Count < 128) cache[id] = x;
            return x;
        }

        static ulong U64(object o)
        {
            if (o == null) return 0;
            if (o is ulong) return (ulong)o;
            if (o is long) return unchecked((ulong)(long)o);
            if (o is uint) return (uint)o;
            if (o is int) return unchecked((uint)(int)o);
            string t = o.ToString();
            ulong v;
            if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                ulong.TryParse(t.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out v)) return v;
            return ulong.TryParse(t, out v) ? v : 0;
        }

        static void OnEvent(TraceEvent d)
        {
            try
            {
                if (stopping) return;
                Guid g = d.ProviderGuid;
                if (g == KernelFile) { OnFileWrite(d); return; }
                if (g != KernelDisk) return;
                Interlocked.Increment(ref events);
                var x = Info(d, diskIdx, false);
                if (x.Kind == 0) return;
                long size = Convert.ToInt64(d.PayloadValue(x.Size));
                if (size <= 0) return;
                int disk = Convert.ToInt32(d.PayloadValue(x.Disk));
                int tid = x.Tid >= 0 ? Convert.ToInt32(d.PayloadValue(x.Tid)) : d.ThreadID;
                int pid = PidOf(tid, d.ProcessID);
                // System'in (tembel yazıcı / önbellek) yaptığı G/Ç: dosyaya en son yazan işleme bağlanır
                if ((pid == 4 || pid < 0) && x.Fo >= 0 && foPid.Count > 0)
                {
                    FoOwner o;
                    if (foPid.TryGetValue(U64(d.PayloadValue(x.Fo)), out o) && DateTime.UtcNow.Ticks - o.Ticks < TimeSpan.TicksPerMinute * 2)
                        pid = o.Pid;
                }
                if (pid < 0) return;
                long key = ((long)disk << 32) | (uint)pid;
                lock (gate)
                {
                    long[] a;
                    if (!acc.TryGetValue(key, out a)) { a = new long[2]; acc[key] = a; }
                    a[x.Kind == 1 ? 0 : 1] += size;
                }
            }
            catch { }
        }

        // Dosya nesnesi → ona en son yazan işlem (yalnızca olay iş parçacığında kullanılır)
        struct FoOwner { public int Pid; public long Ticks; }
        static readonly Dictionary<ulong, FoOwner> foPid = new Dictionary<ulong, FoOwner>();

        static void OnFileWrite(TraceEvent d)
        {
            var x = Info(d, fileIdx, true);
            if (x.Kind == 0) return;
            int pid = d.ProcessID;
            if (pid <= 4 && x.Tid >= 0) pid = PidOf(Convert.ToInt32(d.PayloadValue(x.Tid)), pid);
            if (pid <= 4) return;                       // System'in kendi yazmaları eşlemeye girmez
            ulong fo = U64(d.PayloadValue(x.Fo));
            if (fo == 0) return;
            if (foPid.Count > 50000) foPid.Clear();
            foPid[fo] = new FoOwner { Pid = pid, Ticks = DateTime.UtcNow.Ticks };
        }

        // İş parçacığı → işlem. Disk olayı işlem tamamlanınca (rastgele bir iş parçacığında) yazıldığı için olay
        // başlığındaki işlem kimliği güvenilmez; isteği yapan iş parçacığının işlemi sorulur (önbellekli).
        static readonly Dictionary<int, int> tidPid = new Dictionary<int, int>();
        static DateTime tidReset;

        static int PidOf(int tid, int hdrPid)
        {
            if (tid <= 0) return hdrPid > 0 ? hdrPid : -1;
            if ((DateTime.UtcNow - tidReset).TotalSeconds > 30 || tidPid.Count > 20000)
            {
                tidPid.Clear();          // iş parçacığı kimlikleri yeniden kullanılır: önbellek arada bir boşaltılır
                tidReset = DateTime.UtcNow;
            }
            int pid;
            if (tidPid.TryGetValue(tid, out pid)) return pid;
            pid = Native.ThreadPid(tid);
            if (pid < 0) pid = hdrPid > 0 ? hdrPid : -1;     // iş parçacığı çoktan bitmişse
            tidPid[tid] = pid;
            return pid;
        }

        // ---- Hızlar (ölçüm iş parçacığında, saniyede bir) ----
        static readonly Dictionary<long, Stat> rates = new Dictionary<long, Stat>();
        static readonly Dictionary<long, double> idleSince = new Dictionary<long, double>();
        static double clock;

        // diskBps: performans sayaçlarının bu aralıkta gördüğü toplam disk hızı (olay gelmiyor mu denetimi için)
        public static void Tick(double dt, double diskBps)
        {
            if (!Running) { if (Last.Length > 0) Last = new Stat[0]; return; }
            // Aralığın son olayları da bu ölçüme girsin: tampon boşaltılır, olay iş parçacığına çok kısa süre tanınır
            // (performans sayaçları da şu an okundu; iki ölçüm aynı zaman aralığını kapsar, grafikle örtüşür)
            Flush();
            Thread.Sleep(15);
            pdhBytes += Math.Max(0, diskBps) * dt;
            Dictionary<long, long[]> cur;
            lock (gate)
            {
                cur = acc;
                acc = spare;
            }
            clock += dt;
            lock (rates)
            {
                foreach (var kv in cur)
                {
                    Stat st;
                    if (!rates.TryGetValue(kv.Key, out st))
                    {
                        st = new Stat { Disk = (int)(kv.Key >> 32), Pid = (int)(kv.Key & 0xFFFFFFFF) };
                        rates[kv.Key] = st;
                    }
                    st.TotR += kv.Value[0];
                    st.TotW += kv.Value[1];
                }
                List<long> drop = null;
                var outList = new Stat[rates.Count];
                int n = 0;
                foreach (var kv in rates)
                {
                    long[] a;
                    double r = 0, w = 0;
                    if (cur.TryGetValue(kv.Key, out a)) { r = a[0] / dt; w = a[1] / dt; }
                    var st = kv.Value;
                    st.R = r;                            // grafikle aynı: son aralığın gerçek hızı
                    st.W = w;
                    if (r + w > 0) idleSince.Remove(kv.Key);
                    else
                    {
                        double t0;
                        if (!idleSince.TryGetValue(kv.Key, out t0)) idleSince[kv.Key] = clock;
                        else if (clock - t0 > 15) { (drop ?? (drop = new List<long>())).Add(kv.Key); continue; }   // 15 sn sessiz işlem listeden çıkar
                    }
                    outList[n++] = new Stat { Disk = st.Disk, Pid = st.Pid, R = r, W = w, TotR = st.TotR, TotW = st.TotW };
                }
                if (drop != null) foreach (var k in drop) { rates.Remove(k); idleSince.Remove(k); }
                if (n != outList.Length) Array.Resize(ref outList, n);
                Last = outList;
            }
            cur.Clear();
            lock (gate) { spare = cur; }
        }
    }
}
