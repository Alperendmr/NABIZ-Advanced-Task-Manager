using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Nabiz
{
    // ---- Windows performans sayaçları (pdh.dll) ----
    // Birden çok sayacı tek sorguda okur. WMI'nin "PerfRawData" sınıflarına göre çok daha hafiftir (WmiPrvSE işlemini
    // meşgul etmez). Joker (*) içeren sayaçlar örnek adına göre dizi olarak okunur. Yeni örnekleri (yeni açılan işlemler)
    // kesin yakalamak için sorgu istenirse belirli aralıklarla yeniden kurulur; kurulurken iki örnek arka arkaya alındığı
    // için değerlerde boşluk oluşmaz.
    // 4.1: disk ve sürücü sayaçlarının ayrı ayrı kopyalanmış PDH kodu buraya toplandı. Örnek adları her saniye yeniden
    // metne çevrilmez (değişmediyse önceki metin kullanılır). Sayaç açılamazsa kalıcı olarak vazgeçilmez: Windows
    // açılırken sayaçlar henüz hazır olmayabiliyor, NABIZ o an başladıysa GPU / disk değerleri kapanana kadar boş kalıyordu.
    sealed unsafe class PdhMulti
    {
        [StructLayout(LayoutKind.Explicit, Size = 16)]
        struct FmtValue
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(8)] public double Double;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]        // x64 ve x86'da 24 bayt
        struct Item
        {
            [FieldOffset(0)] public char* Name;
            [FieldOffset(8)] public FmtValue V;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")]
        static extern uint PdhCloseQuery(IntPtr query);
        [DllImport("pdh.dll")]
        static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FmtValue value);
        [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", CharSet = CharSet.Unicode)]
        static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref int size, ref int count, IntPtr buffer);

        const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000;
        const uint PDH_MORE_DATA = 0x800007D2;

        readonly string[] paths;
        readonly IntPtr[] ctr;
        readonly string[][] names;         // sayaç başına, son okumadaki örnek adları
        readonly object gate = new object();
        IntPtr q, buf;
        int bufSize, tries;
        DateTime built, retryAt;
        bool failed, ready;

        public double RebuildSeconds;      // > 0: sorgu bu aralıkla yeniden kurulur
        public int PrimeMs = 250;          // kurulumdan sonra iki örnek arasındaki bekleme
        public bool Rate;                  // hız sayacı ("/sec", "%"): beklemesiz kurulumda ilk okuma anlamsızdır, atlanır

        public PdhMulti(params string[] paths)
        {
            this.paths = paths;
            ctr = new IntPtr[paths.Length];
            names = new string[paths.Length][];
        }

        public bool Failed { get { return failed; } }
        public bool Has(int i) { return ctr[i] != IntPtr.Zero; }

        bool Fail()
        {
            failed = true;
            ready = false;
            tries++;
            retryAt = DateTime.UtcNow.AddSeconds(30);
            if (q != IntPtr.Zero) { try { PdhCloseQuery(q); } catch { } q = IntPtr.Zero; }
            return false;
        }

        bool Build()
        {
            if (q != IntPtr.Zero) { PdhCloseQuery(q); q = IntPtr.Zero; }
            ready = false;
            if (PdhOpenQuery(null, IntPtr.Zero, out q) != 0) { q = IntPtr.Zero; return Fail(); }
            bool any = false;
            for (int i = 0; i < paths.Length; i++)
            {
                IntPtr c;
                ctr[i] = PdhAddEnglishCounter(q, paths[i], IntPtr.Zero, out c) == 0 ? c : IntPtr.Zero;
                any |= ctr[i] != IntPtr.Zero;
            }
            if (!any) return Fail();
            PdhCollectQueryData(q);
            if (PrimeMs > 0) System.Threading.Thread.Sleep(PrimeMs);
            built = DateTime.UtcNow;
            return true;
        }

        // Yeni örnek alır. false: sayaçlar yok ya da (henüz) okunamadı.
        public bool Collect()
        {
            lock (gate)
            {
                if (failed)
                {
                    if (tries >= 20 || DateTime.UtcNow < retryAt) return false;      // 30 sn'de bir, en çok 20 kez denenir
                    failed = false;
                }
                try
                {
                    if (q == IntPtr.Zero || (RebuildSeconds > 0 && (DateTime.UtcNow - built).TotalSeconds > RebuildSeconds))
                    {
                        if (!Build()) return false;
                        if (Rate && PrimeMs == 0) return false;
                    }
                    ready = PdhCollectQueryData(q) == 0;
                    if (ready) tries = 0;
                    return ready;
                }
                catch { return Fail(); }
            }
        }

        // Tek değerli sayaç; okunamazsa NaN
        public double Value(int i)
        {
            lock (gate)
            {
                if (!ready || ctr[i] == IntPtr.Zero) return double.NaN;
                uint type;
                FmtValue v;
                if (PdhGetFormattedCounterValue(ctr[i], PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out type, out v) != 0 || v.CStatus > 1) return double.NaN;
                return v.Double;
            }
        }

        // Joker sayaç: her örnek için (ad, değer).
        // skipZero: değeri 0 olan örnekler atlanır, adları hiç okunmaz (GPU motoru sayacında yüzlerce örnek vardır, çoğu 0'dır).
        public void Each(int i, Action<string, double> f, bool skipZero = false)
        {
            lock (gate)
            {
                if (!ready || ctr[i] == IntPtr.Zero) return;
                // Önce eldeki tamponla denenir; yetmezse büyütülür (her saniye iki kez sorulmaz)
                int size = bufSize, count = 0;
                uint r = PdhGetFormattedCounterArray(ctr[i], PDH_FMT_DOUBLE, ref size, ref count, buf);
                if (r == PDH_MORE_DATA)
                {
                    // Gereken boyut yalnızca boş tamponla sorulunca güvenilirdir (PDH belgesi)
                    size = 0; count = 0;
                    PdhGetFormattedCounterArray(ctr[i], PDH_FMT_DOUBLE, ref size, ref count, IntPtr.Zero);
                    if (size <= 0) return;
                    if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                    bufSize = Math.Max(size + size / 4, bufSize * 2);
                    buf = Marshal.AllocHGlobal(bufSize);
                    size = bufSize; count = 0;
                    r = PdhGetFormattedCounterArray(ctr[i], PDH_FMT_DOUBLE, ref size, ref count, buf);
                }
                if (r != 0 || count <= 0 || buf == IntPtr.Zero) return;
                var cache = names[i];
                if (cache == null || cache.Length < count) { Array.Resize(ref cache, count + 16); names[i] = cache; }
                var items = (Item*)buf;
                for (int k = 0; k < count; k++)
                {
                    if (items[k].V.CStatus > 1 || (skipZero && items[k].V.Double == 0)) continue;
                    char* p = items[k].Name;
                    if (p == null) continue;
                    string s = cache[k];
                    if (s == null || !Same(p, s)) cache[k] = s = new string(p);
                    f(s, items[k].V.Double);
                }
            }
        }

        static bool Same(char* p, string s)
        {
            int n = s.Length;
            for (int i = 0; i < n; i++) if (p[i] != s[i]) return false;
            return p[n] == '\0';
        }
    }

    // ---- Fiziksel disk başına ölçüm (3.23) ----
    // Görev Yöneticisi'nin disk başına grafiğinin kaynağı: "\PhysicalDisk(*)" sayaçları. Örnek adları "0 C:", "1 D: E:"
    // biçimindedir (disk numarası + o diskteki sürücü harfleri). Her ölçümde (saniyede bir) okunur, hafiftir.
    public sealed class DiskStat
    {
        public int Index;
        public string Letters = "";       // "C: D:"
        public double Active;             // etkin süre %
        public double R, W;               // bayt / sn
    }

    static class PhysDisks
    {
        static readonly PdhMulti m = new PdhMulti(
            @"\PhysicalDisk(*)\% Idle Time",
            @"\PhysicalDisk(*)\Disk Read Bytes/sec",
            @"\PhysicalDisk(*)\Disk Write Bytes/sec") { PrimeMs = 0, Rate = true };

        // Örnek adı → (disk numarası, harfler); ad başına bir kez ayrıştırılır
        static readonly Dictionary<string, (int, string)> parsed = new Dictionary<string, (int, string)>();

        static (int, string) Parse(string n)
        {
            (int, string) r;
            if (parsed.TryGetValue(n, out r)) return r;
            int sp = n.IndexOf(' '), idx;
            r = n != "_Total" && int.TryParse(sp > 0 ? n.Substring(0, sp) : n, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)
                ? (idx, sp > 0 ? n.Substring(sp + 1).Trim() : "") : (-1, "");
            if (parsed.Count > 200) parsed.Clear();
            return parsed[n] = r;
        }

        // Boş liste: sayaç yok ya da ilk ölçüm (fark için ikinci örnek gerekir)
        public static List<DiskStat> Read()
        {
            var res = new List<DiskStat>(4);
            if (!m.Collect()) return res;
            Func<string, DiskStat> get = n =>
            {
                var p = Parse(n);
                if (p.Item1 < 0) return null;
                foreach (var x in res) if (x.Index == p.Item1) return x;
                var d = new DiskStat { Index = p.Item1, Letters = p.Item2 };
                res.Add(d);
                return d;
            };
            m.Each(0, (n, v) => { var d = get(n); if (d != null) d.Active = 100 - Math.Min(100, Math.Max(0, v)); });
            m.Each(1, (n, v) => { var d = get(n); if (d != null) d.R = Math.Max(0, v); });
            m.Each(2, (n, v) => { var d = get(n); if (d != null) d.W = Math.Max(0, v); });
            res.Sort((a, b) => a.Index.CompareTo(b.Index));
            if (res.Count > 0)
            {
                double max = 0;
                foreach (var d in res) max = Math.Max(max, d.Active);
                lastMax = max;
                lastAt = Environment.TickCount64;
            }
            return res;
        }

        // En meşgul diskin son etkin süresi (3 sn'den eskiyse -1). Yavaş döngü aynı sayacı ayrıca sorgulamaz.
        static double lastMax = -1;
        static long lastAt = long.MinValue / 2;
        public static double RecentMax() { return Environment.TickCount64 - lastAt <= 3000 ? lastMax : -1; }
    }

    // Sürücü (C:, D: ...) başına okuma / yazma hızı. 4.1: yalnızca sürücü tablosu açıkken okunur (eskiden her saniye).
    static class DriveIo
    {
        static readonly PdhMulti m = new PdhMulti(
            @"\LogicalDisk(*)\Disk Read Bytes/sec",
            @"\LogicalDisk(*)\Disk Write Bytes/sec") { PrimeMs = 0, Rate = true };

        // "C:" → [okuma B/s, yazma B/s]; ilk çağrıda ya da okunamazsa boş sözlük
        public static Dictionary<string, double[]> Read()
        {
            var d = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            if (!m.Collect()) return d;
            for (int slot = 0; slot < 2; slot++)
            {
                int s = slot;
                m.Each(s, (n, v) =>
                {
                    if (n.Length != 2 || n[1] != ':') return;           // yalnızca sürücü harfleri
                    double[] a;
                    if (!d.TryGetValue(n, out a)) { a = new double[2]; d[n] = a; }
                    a[s] = Math.Max(0, v);
                });
            }
            return d;
        }
    }

    // Bellek bileşimi (Görev Yöneticisi'ndeki çubuk)
    static class MemPdh
    {
        static readonly PdhMulti m = new PdhMulti(
            @"\Memory\Modified Page List Bytes",
            @"\Memory\Standby Cache Reserve Bytes",
            @"\Memory\Standby Cache Normal Priority Bytes",
            @"\Memory\Standby Cache Core Bytes",
            @"\Memory\Free & Zero Page List Bytes") { PrimeMs = 0 };

        public static bool Failed { get { return m.Failed; } }

        // GB olarak: değiştirilmiş, beklemede, boş (okunamazsa -1)
        public static void Read(out double modGb, out double standbyGb, out double freeGb)
        {
            modGb = standbyGb = freeGb = -1;
            if (!m.Collect()) return;
            const double G = 1073741824.0;
            double mod = m.Value(0), s1 = m.Value(1), s2 = m.Value(2), s3 = m.Value(3), fr = m.Value(4);
            if (!double.IsNaN(mod)) modGb = mod / G;
            double sb = (double.IsNaN(s1) ? 0 : s1) + (double.IsNaN(s2) ? 0 : s2) + (double.IsNaN(s3) ? 0 : s3);
            if (!double.IsNaN(s1) || !double.IsNaN(s2)) standbyGb = sb / G;
            if (!double.IsNaN(fr)) freeGb = fr / G;
        }
    }

    // Ortalama disk yanıt süresi (ms); okunamazsa -1
    static class DiskLatency
    {
        static readonly PdhMulti m = new PdhMulti(@"\PhysicalDisk(_Total)\Avg. Disk sec/Transfer") { PrimeMs = 0, Rate = true };

        public static double Ms()
        {
            if (!m.Collect()) return -1;
            double v = m.Value(0);
            return double.IsNaN(v) ? -1 : v * 1000.0;
        }
    }

    // ---- İşlemcinin gerçek hızı (4.1) ----
    // Eskiden CallNtPowerInformation'ın "CurrentMhz" alanı gösteriliyordu; yeni işlemcilerde bu değer turbo hızını hiç
    // yansıtmaz, çoğu bilgisayarda hep taban hızda durur. Görev Yöneticisi'nin yöntemi: taban hız x "% Processor
    // Performance" sayacı (turbo'da %100'ü aşar: 3,6 GHz x %125 = 4,5 GHz).
    static class CpuClock
    {
        static readonly PdhMulti m = new PdhMulti(@"\Processor Information(_Total)\% Processor Performance") { PrimeMs = 0, Rate = true };

        public static double Mhz(int cores)
        {
            double max, cur;
            if (!Native.CpuMhz(cores, out max, out cur)) return 0;
            if (max > 0 && m.Collect())
            {
                double p = m.Value(0);
                if (!double.IsNaN(p) && p > 1 && p < 1000) return max * p / 100.0;
            }
            return cur;
        }
    }
}
