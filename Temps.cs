using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Nabiz
{
    // ---- Donanım sıcaklıkları (4.0) ----
    // Sürücü kurmadan, Windows'un kendi verdiği kaynaklardan okunur (yönetici izni gerekmez):
    //  • Ekran kartı: NVIDIA'da sürücü (NVML, Hardware.cs). Diğer kartlarda Görev Yöneticisi'nin kullandığı kaynak:
    //    D3DKMTQueryAdapterInfo / KMTQAITYPE_ADAPTERPERFDATA (WDDM 2.4+ sürücü; AMD, Intel, NVIDIA). Fan hızı da gelir.
    //  • Diskler: IOCTL_STORAGE_QUERY_PROPERTY / StorageDeviceTemperatureProperty (NVMe ve çoğu SATA SSD / HDD).
    //  • İşlemci: Windows'un "Thermal Zone Information" sayacı (ACPI termal bölge). Bu, anakartın bildirdiği bölge
    //    sıcaklığıdır; gerçek çekirdek sıcaklığı Windows tarafından verilmez (çekirdek sıcaklığı için çekirdek
    //    sürücüsü gerekir, Windows 11 bu tür sürücülerin çoğunu güvenlik nedeniyle engeller).
    //  • Bellek (RAM) ve ağ kartı için Windows bir sıcaklık kaynağı sunmaz.
    // Sıcaklıklar yavaş değiştiği için seyrek okunur (GPU 2 sn, işlemci 5 sn, disk 15 sn); arada son değer kullanılır.
    // Bir ekran kartının canlı değerleri (bilinmeyenler -1)
    public sealed class GpuCard
    {
        public string Luid, Name;
        public double TempC = -1, CoreMhz = -1, MemMhz = -1, PowerW = -1, PowerMaxW = -1, PowerPct = -1, Util = -1, MemUsedGb = -1, MemTotalGb = -1;
        public int FanRpm = -1, FanPct = -1;
        public List<KeyValuePair<string, double>> Engines = new List<KeyValuePair<string, double>>();      // motor adı → %
        public GpuCard Copy()
        {
            var g = (GpuCard)MemberwiseClone();
            g.Engines = new List<KeyValuePair<string, double>>();
            return g;
        }
    }

    public static class Temps
    {
        // ---------------- İşlemci / termal bölge ----------------
        static readonly PdhMulti zone = new PdhMulti(
            @"\Thermal Zone Information(*)\High Precision Temperature",
            @"\Thermal Zone Information(*)\Temperature") { PrimeMs = 0 };
        static DateTime zoneAt = DateTime.MinValue;
        static double zoneLast = -1;

        // En sıcak termal bölge (°C); yoksa -1
        public static double Zone()
        {
            if ((DateTime.UtcNow - zoneAt).TotalSeconds < 5) return zoneLast;
            zoneAt = DateTime.UtcNow;
            try
            {
                if (zone.Failed || !zone.Collect()) return zoneLast;
                double max = -1;
                bool hp = zone.Has(0);
                zone.Each(hp ? 0 : 1, (n, v) =>
                {
                    double c = (hp ? v / 10.0 : v) - 273.15;      // onda bir Kelvin / Kelvin → °C
                    if (c > 1 && c < 130) max = Math.Max(max, c);
                });
                zoneLast = max;
            }
            catch { }
            return zoneLast;
        }

        // ---------------- Ekran kartı (D3DKMT) ----------------
        [StructLayout(LayoutKind.Sequential)]
        struct OPENADAPTERFROMLUID { public uint LuidLow; public int LuidHigh; public uint hAdapter; }

        [StructLayout(LayoutKind.Sequential)]
        struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pData; public uint DataSize; }

        [StructLayout(LayoutKind.Sequential)]
        struct CLOSEADAPTER { public uint hAdapter; }

        // D3DKMT_ADAPTER_PERFDATA (64 bayt)
        [StructLayout(LayoutKind.Sequential)]
        struct ADAPTER_PERFDATA
        {
            public uint PhysicalAdapterIndex;
            public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
            public uint FanRPM, Power, Temperature;       // Temperature: onda bir °C
            public byte PowerStateOverride;
        }

        [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref OPENADAPTERFROMLUID p);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO p);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER p);

        // D3DKMT_NODE_PERFDATA: bir GPU motorunun saat hızı (Hz) ve gerilimi
        [StructLayout(LayoutKind.Sequential)]
        struct NODE_PERFDATA
        {
            public uint NodeOrdinal, PhysicalAdapterIndex;
            public ulong Frequency, MaxFrequency, MaxFrequencyOC;
            public uint Voltage, VoltageMax, VoltageMaxOC;
            public ulong MaxTransitionLatency;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ADAPTERADDRESS { public uint Bus, Device, Function; }

        static List<Dxgi.Adapter> adapters;
        static long adaptersAt, gpuAt = long.MinValue / 2;
        static List<GpuCard> gpuLast = new List<GpuCard>();
        static bool gpuBroken;

        // Takılı ekran kartları (iki dakikada bir yeniden okunur; PCI yuva numarasıyla: NVIDIA sürücüsüyle eşlemek için)
        internal static List<Dxgi.Adapter> Adapters()
        {
            long now = Environment.TickCount64;
            var a = adapters;
            if (a != null && now - adaptersAt < 120000) return a;
            a = Dxgi.Adapters();
            foreach (var x in a)
            {
                ADAPTERADDRESS ad;
                if (!gpuBroken && Query(x, 6, out ad, default(ADAPTERADDRESS))) x.Bus = (int)ad.Bus;      // KMTQAITYPE_ADAPTERADDRESS
            }
            adapters = a;
            adaptersAt = now;
            return a;
        }

        static bool Query<T>(Dxgi.Adapter a, int type, out T res, T init) where T : struct
        {
            res = init;
            try
            {
                var op = new OPENADAPTERFROMLUID { LuidLow = a.LuidLow, LuidHigh = a.LuidHigh };
                if (D3DKMTOpenAdapterFromLuid(ref op) != 0) return false;
                int size = Marshal.SizeOf<T>();
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(init, buf, false);
                    var q = new QUERYADAPTERINFO { hAdapter = op.hAdapter, Type = type, pData = buf, DataSize = (uint)size };
                    if (D3DKMTQueryAdapterInfo(ref q) != 0) return false;
                    res = Marshal.PtrToStructure<T>(buf);
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                    var cl = new CLOSEADAPTER { hAdapter = op.hAdapter };
                    D3DKMTCloseAdapter(ref cl);
                }
            }
            catch (EntryPointNotFoundException) { gpuBroken = true; return false; }      // eski Windows
            catch (DllNotFoundException) { gpuBroken = true; return false; }
        }

        // Her ekran kartının sıcaklığı, fanı ve (detail: GPU ayrıntısı açıkken) saat / güç değerleri. Sürücü vermiyorsa -1 kalır.
        public static List<GpuCard> Gpus(bool detail)
        {
            long now = Environment.TickCount64;
            if (now - gpuAt < (detail ? 900 : 2000)) return Clone(gpuLast);
            gpuAt = now;
            try
            {
                var res = new List<GpuCard>();
                foreach (var a in Adapters())
                {
                    var g = new GpuCard { Luid = a.Luid, Name = a.Name };
                    res.Add(g);
                    ADAPTER_PERFDATA pd;
                    if (gpuBroken || !Query(a, 62, out pd, default(ADAPTER_PERFDATA))) continue;                 // KMTQAITYPE_ADAPTERPERFDATA
                    double c = pd.Temperature / 10.0;
                    if (c > 1 && c < 150) g.TempC = c;
                    if (pd.FanRPM > 0 && pd.FanRPM < 20000) g.FanRpm = (int)pd.FanRPM;
                    if (!detail) continue;
                    if (pd.MemoryFrequency > 1000000) g.MemMhz = pd.MemoryFrequency / 1e6;
                    if (pd.Power > 0 && pd.Power <= 2000) g.PowerPct = pd.Power / 10.0;                          // onda bir yüzde
                    NODE_PERFDATA nd;
                    if (Query(a, 61, out nd, default(NODE_PERFDATA)) && nd.Frequency > 1000000) g.CoreMhz = nd.Frequency / 1e6;   // 0. motor: 3D
                }
                gpuLast = res;
            }
            catch { }
            return Clone(gpuLast);
        }

        static List<GpuCard> Clone(List<GpuCard> l)
        {
            var r = new List<GpuCard>(l.Count);
            foreach (var g in l) r.Add(g.Copy());
            return r;
        }

        // ---------------- Diskler (IOCTL) ----------------
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int ret, IntPtr ov);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll")]
        static extern bool GetDevicePowerState(IntPtr h, out bool on);

        static DateTime diskAt = DateTime.MinValue, probeAt = DateTime.MinValue;
        static Dictionary<int, double> diskLast = new Dictionary<int, double>();
        static readonly HashSet<int> noTemp = new HashSet<int>();      // sıcaklık vermeyen diskler bir daha sorulmaz
        static List<int> drives = new List<int>();

        // Fiziksel disk numarası → °C (vermeyen diskler listede yok)
        public static Dictionary<int, double> Disks()
        {
            if ((DateTime.UtcNow - diskAt).TotalSeconds < 15) return diskLast;
            diskAt = DateTime.UtcNow;
            try
            {
                if ((DateTime.UtcNow - probeAt).TotalMinutes > 1)
                {
                    // Takılı diskler dakikada bir yeniden yoklanır (USB disk takılıp çıkarılabilir)
                    probeAt = DateTime.UtcNow;
                    var list = new List<int>();
                    for (int i = 0; i < 24; i++)
                    {
                        IntPtr h = Open(i);
                        if (h == IntPtr.Zero) continue;
                        CloseHandle(h);
                        list.Add(i);
                    }
                    drives = list;
                    noTemp.Clear();
                }
                var res = new Dictionary<int, double>();
                foreach (int i in drives)
                {
                    if (noTemp.Contains(i)) continue;
                    double c = DiskTemp(i);
                    if (c > 0) res[i] = c;
                    else if (c != Asleep) noTemp.Add(i);
                }
                diskLast = res;
            }
            catch { }
            return diskLast;
        }

        static IntPtr Open(int i)
        {
            // Erişim hakkı 0: yalnızca aygıt bilgisi sorulur (yönetici izni gerekmez, diske dokunulmaz)
            IntPtr h = CreateFile(@"\\.\PhysicalDrive" + i, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            return h == new IntPtr(-1) ? IntPtr.Zero : h;
        }

        const double Asleep = -2;

        static double DiskTemp(int i)
        {
            IntPtr h = Open(i);
            if (h == IntPtr.Zero) return -1;
            try
            {
                // Uyuyan sabit diske sıcaklık sorulmaz: soru diski uyandırır / hiç uyutmazdı (4.1)
                bool on;
                if (GetDevicePowerState(h, out on) && !on) return Asleep;
                // STORAGE_PROPERTY_QUERY { PropertyId = 52 (StorageDeviceTemperatureProperty), QueryType = 0 (standart) }
                var q = new byte[12];
                BitConverter.GetBytes(52).CopyTo(q, 0);
                var o = new byte[512];
                int ret;
                if (!DeviceIoControl(h, 0x2D1400, q, q.Length, o, o.Length, out ret, IntPtr.Zero) || ret < 28) return -1;   // IOCTL_STORAGE_QUERY_PROPERTY
                // STORAGE_TEMPERATURE_DATA_DESCRIPTOR: InfoCount @12, TemperatureInfo[] @24 (her biri 16 bayt, Temperature @+2)
                int count = BitConverter.ToUInt16(o, 12);
                double max = -1;
                for (int k = 0; k < count && 24 + k * 16 + 4 <= ret; k++)
                {
                    short t = BitConverter.ToInt16(o, 24 + k * 16 + 2);
                    if (t > 0 && t < 120) max = Math.Max(max, t);
                }
                return max;
            }
            catch { return -1; }
            finally { CloseHandle(h); }
        }

        // Renk seviyesi: 0 normal, 1 ılık (dikkat), 2 sıcak. Eşikler donanıma göre.
        public static int Level(string kind, double c)
        {
            if (c <= 0) return 0;
            double warm, hot;
            switch (kind)
            {
                case "gpu": warm = 75; hot = 85; break;
                case "disk": warm = 55; hot = 68; break;
                default: warm = 70; hot = 85; break;      // işlemci / termal bölge
            }
            return c >= hot ? 2 : c >= warm ? 1 : 0;
        }
    }
}
