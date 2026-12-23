using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace Nabiz
{
    // Donanım bilgisi (WMI üzerinden). Hepsi arka planda çalışır; hata olursa boş geçilir.
    public static class Hw
    {
        // Bağlı tüm monitörler: {başlık, ayrıntı}
        public static List<string[]> Monitors()
        {
            var res = new List<string[]>();
            // WMI: kullanıcı dostu ad ve fiziksel boyut (ürün koduna göre eşleşir)
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sizes = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorID"))
                using (var col = q.Get())
                    foreach (System.Management.ManagementObject o in col)
                    {
                        string inst = Convert.ToString(o["InstanceName"]);
                        var parts = inst.Split('\\');
                        if (parts.Length < 2) continue;
                        names[parts[1]] = (U16(o["ManufacturerName"]) + " " + U16(o["UserFriendlyName"])).Trim();
                        o.Dispose();
                    }
            }
            catch { }
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBasicDisplayParams"))
                using (var col = q.Get())
                    foreach (System.Management.ManagementObject o in col)
                    {
                        var parts = Convert.ToString(o["InstanceName"]).Split('\\');
                        if (parts.Length < 2) continue;
                        double w = Convert.ToDouble(o["MaxHorizontalImageSize"]), h = Convert.ToDouble(o["MaxVerticalImageSize"]);
                        if (w > 0 && h > 0) sizes[parts[1]] = Math.Sqrt(w * w + h * h) / 2.54;
                        o.Dispose();
                    }
            }
            catch { }

            for (int i = 0; i < 16; i++)
            {
                var dd = new Native.DISPLAY_DEVICE();
                dd.cb = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE));
                if (!Native.EnumDisplayDevices(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & 1) == 0) continue;           // masaüstüne bağlı değil
                bool primary = (dd.StateFlags & 4) != 0;
                var dm = new Native.DEVMODE();
                dm.dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.DEVMODE));
                bool ok = Native.EnumDisplaySettings(dd.DeviceName, -1, ref dm);

                var md = new Native.DISPLAY_DEVICE();
                md.cb = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE));
                string code = "", friendly = "";
                if (Native.EnumDisplayDevices(dd.DeviceName, 0, ref md, 0))
                {
                    var p = (md.DeviceID ?? "").Split('\\');
                    if (p.Length > 1) code = p[1];
                    friendly = md.DeviceString;
                }
                string nm;
                if (code.Length > 0 && names.TryGetValue(code, out nm) && nm.Length > 0) friendly = nm;
                if (string.IsNullOrEmpty(friendly)) friendly = dd.DeviceName;

                var det = new List<string>();
                if (ok)
                {
                    det.Add(string.Format("{0}×{1} @ {2} Hz", dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency));
                    det.Add(dm.dmBitsPerPel + " bit");
                }
                double inch;
                if (code.Length > 0 && sizes.TryGetValue(code, out inch)) det.Add(string.Format("{0:0.0}\"", inch));
                if (primary) det.Add(Loc.T("Ana monitör"));
                else if (ok)
                {
                    string where = dm.dmPositionX < 0 ? "Ana monitörün solunda" : dm.dmPositionX > 0 ? "Ana monitörün sağında"
                                 : dm.dmPositionY < 0 ? "Ana monitörün üstünde" : "Ana monitörün altında";
                    det.Add(Loc.T(where));
                }
                det.Add(dd.DeviceString);
                res.Add(new[] { friendly, string.Join("  •  ", det) });
            }
            return res;
        }

        static string U16(object o)
        {
            var a = o as ushort[];
            if (a == null) return "";
            var sb = new System.Text.StringBuilder();
            foreach (ushort c in a) { if (c == 0) break; sb.Append((char)c); }
            return sb.ToString();
        }

        // Okunan WMI nesneleri iş bitince topluca serbest bırakılır (COM nesneleri birikmesin)
        [ThreadStatic] static List<ManagementBaseObject> track;

        static List<ManagementBaseObject> Wmi(string scope, string query)
        {
            var res = new List<ManagementBaseObject>();
            try
            {
                using (var s = new ManagementObjectSearcher(scope, query))
                using (var col = s.Get())
                    foreach (ManagementBaseObject o in col) res.Add(o);
            }
            catch { }
            if (track != null) track.AddRange(res);
            return res;
        }

        static T Tracked<T>(Func<T> body)
        {
            var mine = new List<ManagementBaseObject>();
            var prev = track;
            track = mine;
            try { return body(); }
            finally
            {
                track = prev;
                foreach (var o in mine) { try { o.Dispose(); } catch { } }
            }
        }

        static string Str(ManagementBaseObject o, string p)
        {
            try { object v = o[p]; return v == null ? "" : Convert.ToString(v).Trim(); }
            catch { return ""; }
        }

        static double Num(ManagementBaseObject o, string p)
        {
            try { object v = o[p]; return v == null ? 0 : Convert.ToDouble(v); }
            catch { return 0; }
        }

        static string Dash(string v) { return string.IsNullOrWhiteSpace(v) ? "-" : v.Trim(); }

        // WMI tarih biçimi: 20240115000000.000000+000
        static string WmiDate(string v)
        {
            try
            {
                if (v == null || v.Length < 8) return "-";
                return v.Substring(6, 2) + "." + v.Substring(4, 2) + "." + v.Substring(0, 4);
            }
            catch { return "-"; }
        }

        // İşlemcinin desteklediği komut kümeleri
        static string Features()
        {
            var l = new List<string>();
            try
            {
                if (Native.IsProcessorFeaturePresent(10)) l.Add("SSE2");
                if (Native.IsProcessorFeaturePresent(13)) l.Add("SSE3");
                if (Native.IsProcessorFeaturePresent(36)) l.Add("SSSE3");
                if (Native.IsProcessorFeaturePresent(37)) l.Add("SSE4.1");
                if (Native.IsProcessorFeaturePresent(38)) l.Add("SSE4.2");
                if (Native.IsProcessorFeaturePresent(39)) l.Add("AVX");
                if (Native.IsProcessorFeaturePresent(40)) l.Add("AVX2");
                if (Native.IsProcessorFeaturePresent(41)) l.Add("AVX-512");
                if (Native.IsProcessorFeaturePresent(17)) l.Add("AES");
                if (Native.IsProcessorFeaturePresent(29)) l.Add("NX");
            }
            catch { }
            return l.Count > 0 ? string.Join(", ", l) : "-";
        }

        static string FmtKb(double kb)
        {
            if (kb <= 0) return "-";
            if (kb >= 1024) return string.Format("{0:0.#} MB", kb / 1024.0);
            return string.Format("{0:0} KB", kb);
        }

        static string RamType(int t)
        {
            switch (t)
            {
                case 20: return "DDR";
                case 21: return "DDR2";
                case 24: return "DDR3";
                case 26: return "DDR4";
                case 27: return "LPDDR";
                case 28: return "LPDDR2";
                case 29: return "LPDDR3";
                case 30: return "LPDDR4";
                case 34: return "DDR5";
                case 35: return "LPDDR5";
                default: return "-";
            }
        }

        static string RamForm(int f)
        {
            switch (f)
            {
                case 8: return "DIMM";
                case 12: return "SODIMM";
                case 0:
                case 2: return "-";
                default: return "Diğer";
            }
        }

        public static HwInfo Load(int logicalFallback)
        {
            return Tracked<HwInfo>(() => LoadCore(logicalFallback));
        }

        static HwInfo LoadCore(int logicalFallback)
        {
            var h = new HwInfo();
            h.Logical = logicalFallback;

            // ---- İşlemci ----
            // Yalnızca gereken alanlar istenir: "SELECT *" LoadPercentage'ı da ölçtürür ve sorguyu 1 saniyeden fazla bekletir
            var cpus = Wmi(@"root\cimv2", "SELECT Name,NumberOfCores,NumberOfLogicalProcessors,MaxClockSpeed,VirtualizationFirmwareEnabled,L2CacheSize,L3CacheSize,Manufacturer,SocketDesignation,Description,ProcessorId,ExtClock,CurrentVoltage,Architecture FROM Win32_Processor");
            if (cpus.Count > 0)
            {
                h.Sockets = cpus.Count;
                h.CpuName = Str(cpus[0], "Name");
                h.Cores = (int)cpus.Sum(c => Num(c, "NumberOfCores"));
                int lp = (int)cpus.Sum(c => Num(c, "NumberOfLogicalProcessors"));
                if (lp > 0) h.Logical = lp;
                h.BaseGhz = Num(cpus[0], "MaxClockSpeed") / 1000.0;
                string v = Str(cpus[0], "VirtualizationFirmwareEnabled");
                // Hyper-V / çekirdek yalıtımı (VBS) açıkken işlemci bu bayrağı "kapalı" bildirir; hipervizör çalışıyorsa
                // sanallaştırma kesinlikle açıktır (eskiden yanlışlıkla "Devre dışı" yazıyordu)
                bool virt = v.Equals("True", StringComparison.OrdinalIgnoreCase);
                if (!virt) try { virt = Native.IsProcessorFeaturePresent(21) || Wmi(@"root\cimv2", "SELECT HypervisorPresent FROM Win32_ComputerSystem").Any(o => Str(o, "HypervisorPresent").Equals("True", StringComparison.OrdinalIgnoreCase)); } catch { }
                if (v.Length > 0 || virt) h.Virt = virt ? "Etkin" : "Devre dışı";
                h.L2 = FmtKb(cpus.Sum(c => Num(c, "L2CacheSize")));
                h.L3 = FmtKb(cpus.Sum(c => Num(c, "L3CacheSize")));
                h.CpuVendor = Dash(Str(cpus[0], "Manufacturer"));
                h.CpuSocket = Dash(Str(cpus[0], "SocketDesignation"));
                h.CpuFamily = Dash(Str(cpus[0], "Description"));
                h.CpuId = Dash(Str(cpus[0], "ProcessorId"));
                h.CpuBusMhz = Num(cpus[0], "ExtClock");
                h.CpuVolt = Num(cpus[0], "CurrentVoltage") / 10.0;
                int arch = (int)Num(cpus[0], "Architecture");
                h.CpuArch = arch == 9 ? "x64" : arch == 12 ? "ARM64" : arch == 0 ? "x86" : arch == 5 ? "ARM" : "-";
            }
            h.CpuFeatures = Features();
            double l1 = 0, l2 = 0, l3 = 0;
            foreach (var c in Wmi(@"root\cimv2", "SELECT Level,InstalledSize FROM Win32_CacheMemory"))
            {
                int lv = (int)Num(c, "Level");
                double sz = Num(c, "InstalledSize");
                if (lv == 3) l1 += sz; else if (lv == 4) l2 += sz; else if (lv == 5) l3 += sz;
            }
            if (l1 > 0) h.L1 = FmtKb(l1);
            if (l2 > 0) h.L2 = FmtKb(l2);
            if (l3 > 0) h.L3 = FmtKb(l3);

            // ---- Bellek ----
            var mem = Wmi(@"root\cimv2", "SELECT * FROM Win32_PhysicalMemory");
            if (mem.Count > 0)
            {
                double spd = Num(mem[0], "ConfiguredClockSpeed");
                if (spd <= 0) spd = Num(mem[0], "Speed");
                if (spd > 0) h.RamSpeed = string.Format("{0:0} MT/s", spd);
                int type = (int)Num(mem[0], "SMBIOSMemoryType");
                if (type == 0) type = (int)Num(mem[0], "MemoryType");
                h.RamType = RamType(type);
                h.RamForm = RamForm((int)Num(mem[0], "FormFactor"));
                int slots = 0;
                var arr = Wmi(@"root\cimv2", "SELECT MemoryDevices FROM Win32_PhysicalMemoryArray");
                if (arr.Count > 0) slots = (int)arr.Sum(a => Num(a, "MemoryDevices"));
                h.RamSlots = slots > 0 ? mem.Count + " / " + slots : mem.Count.ToString();
                h.RamModules = string.Join(", ", mem.Select(m =>
                    string.Format("{0:0} GB {1}", Num(m, "Capacity") / 1073741824.0, Str(m, "Manufacturer")).Trim()));
                foreach (var m in mem)
                {
                    double sp = Num(m, "ConfiguredClockSpeed");
                    if (sp <= 0) sp = Num(m, "Speed");
                    int ty = (int)Num(m, "SMBIOSMemoryType");
                    if (ty == 0) ty = (int)Num(m, "MemoryType");
                    h.Dimms.Add(new[]
                    {
                        Dash(Str(m, "DeviceLocator")),
                        string.Format("{0:0.#} GB", Num(m, "Capacity") / 1073741824.0),
                        RamType(ty),
                        sp > 0 ? string.Format("{0:0} MT/s", sp) : "-",
                        Dash(Str(m, "Manufacturer")),
                        Dash(Str(m, "PartNumber"))
                    });
                }
            }
            try
            {
                long kb;
                if (Native.GetPhysicallyInstalledSystemMemory(out kb)) h.RamInstalledGb = kb / 1048576.0;
            }
            catch { }

            // ---- Diskler ----
            var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pd in Wmi(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName,MediaType,BusType FROM MSFT_PhysicalDisk"))
            {
                int mt = (int)Num(pd, "MediaType");
                int bus = (int)Num(pd, "BusType");
                string t = mt == 4 ? "SSD" : mt == 3 ? "HDD" : mt == 5 ? "SCM" : "";
                if (bus == 17) t = t.Length > 0 ? t + " (NVMe)" : "NVMe";
                types[Str(pd, "FriendlyName")] = t;
            }
            // 3.23: disk numarasına göre sıralı (Disk 0, Disk 1 …): disk başına kartlarla ve sayaçlarla aynı numara
            foreach (var d in Wmi(@"root\cimv2", "SELECT Index,Model,Size FROM Win32_DiskDrive").OrderBy(x => Num(x, "Index")))
            {
                string model = Str(d, "Model");
                string t;
                if (!types.TryGetValue(model, out t)) t = "";
                string size = Fmt.Bytes(Num(d, "Size"));
                string line = model + "  —  " + size;
                if (t.Length > 0) line += "  " + t;
                h.Disks.Add(line);
                h.DiskInfo.Add(new[] { ((int)Num(d, "Index")).ToString(CultureInfo.InvariantCulture), model, size, t });
            }

            // ---- Ekran kartı ----
            var gpus = Wmi(@"root\cimv2", "SELECT * FROM Win32_VideoController");
            ManagementBaseObject g = null;
            foreach (var x in gpus)
            {
                string n = Str(x, "Name");
                if (n.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (g == null || Num(x, "AdapterRAM") > Num(g, "AdapterRAM")) g = x;
            }
            if (g == null && gpus.Count > 0) g = gpus[0];
            if (g != null)
            {
                h.GpuName = Str(g, "Name");
                h.GpuDriver = Str(g, "DriverVersion");
                double w = Num(g, "CurrentHorizontalResolution"), hh = Num(g, "CurrentVerticalResolution");
                double hz = Num(g, "CurrentRefreshRate");
                if (w > 0) h.GpuMode = string.Format("{0:0} x {1:0} @ {2:0} Hz", w, hh, hz);
                h.GpuVramGb = Num(g, "AdapterRAM") / 1073741824.0;
                double reg = ReadVram(h.GpuName);
                if (reg > 0) h.GpuVramGb = reg / 1073741824.0;
                h.GpuDriverDate = WmiDate(Str(g, "DriverDate"));
            }
            foreach (var x in gpus)
            {
                string n = Str(x, "Name");
                double vr = ReadVram(n);
                if (vr <= 0) vr = Num(x, "AdapterRAM");
                h.Gpus.Add(new[] { n, vr > 0 ? string.Format("{0:0.0} GB", vr / 1073741824.0) : "-", Dash(Str(x, "DriverVersion")) });
            }

            // ---- Bilgisayar / Windows ----
            var cs = Wmi(@"root\cimv2", "SELECT Manufacturer,Model FROM Win32_ComputerSystem");
            if (cs.Count > 0) h.PcModel = (Str(cs[0], "Manufacturer") + " " + Str(cs[0], "Model")).Trim();
            var os = Wmi(@"root\cimv2", "SELECT Caption,BuildNumber,Version,OSArchitecture,InstallDate FROM Win32_OperatingSystem");
            if (os.Count > 0)
            {
                h.OsName = (Str(os[0], "Caption") + "  (build " + Str(os[0], "BuildNumber") + ")").Trim();
                h.OsVersion = Dash(Str(os[0], "Version"));
                h.OsArch = Dash(Str(os[0], "OSArchitecture"));
                h.OsInstall = WmiDate(Str(os[0], "InstallDate"));
            }
            var bb = Wmi(@"root\cimv2", "SELECT Manufacturer,Product,Version FROM Win32_BaseBoard");
            if (bb.Count > 0)
            {
                h.Board = Dash((Str(bb[0], "Manufacturer") + " " + Str(bb[0], "Product")).Trim());
                h.BoardVer = Dash(Str(bb[0], "Version"));
            }
            var bios = Wmi(@"root\cimv2", "SELECT Manufacturer,SMBIOSBIOSVersion,ReleaseDate FROM Win32_BIOS");
            if (bios.Count > 0)
            {
                h.BiosVendor = Dash(Str(bios[0], "Manufacturer"));
                h.BiosVersion = Dash(Str(bios[0], "SMBIOSBIOSVersion"));
                h.BiosDate = WmiDate(Str(bios[0], "ReleaseDate"));
            }
            h.MachineName = Environment.MachineName;
            h.UserName = Environment.UserName;
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                {
                    if (k == null) { h.BiosMode = "Legacy / BIOS"; h.SecureBoot = "-"; }
                    else
                    {
                        h.BiosMode = "UEFI";
                        object v = k.GetValue("UEFISecureBootEnabled");
                        h.SecureBoot = v != null && Convert.ToInt32(v) == 1 ? "Açık" : "Kapalı";
                    }
                }
            }
            catch { }

            return h;
        }

        // 4 GB üstü ekran belleği için kayıt defterinden okur
        static double ReadVram(string name)
        {
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11cd-bfc1-08002be10318}"))
                {
                    if (cls == null) return 0;
                    foreach (string sub in cls.GetSubKeyNames())
                    {
                        if (sub.Length != 4) continue;
                        using (var k = cls.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            string desc = k.GetValue("DriverDesc") as string;
                            if (desc == null || !string.Equals(desc, name, StringComparison.OrdinalIgnoreCase)) continue;
                            object v = k.GetValue("HardwareInformation.qwMemorySize");
                            if (v != null) return Convert.ToDouble(v);
                        }
                    }
                }
            }
            catch { }
            return 0;
        }

        // WMI "ham" sayaçların bir önceki değeri: yüzde, iki ölçüm arasındaki farktan hesaplanır.
        // (Eski sürüm hazır "formatlı" sayaçları sorguluyordu; bunlar tek seferlik sorgularda sık sık 0 döner.
        //  GPU'nun %0 görünmesi ve çizginin boş kalması bu yüzdendi.)
        static readonly Dictionary<string, double[]> prevRaw = new Dictionary<string, double[]>();
        static long stamp;
        static double lastGpu = -1;

        static double Pct(string key, double run, double ts)
        {
            double[] p;
            double res = -1;
            if (prevRaw.TryGetValue(key, out p))
            {
                if (ts > p[1] && run >= p[0]) res = Math.Max(0, Math.Min(100, (run - p[0]) / (ts - p[1]) * 100.0));
                p[0] = run; p[1] = ts;              // dizi yerinde güncellenir (her ölçümde yüzlerce yeni dizi ayrılmaz)
            }
            else prevRaw[key] = new[] { run, ts };
            return res;
        }

        static int PidOf(string name)
        {
            int i = name.IndexOf("pid_", StringComparison.Ordinal);
            if (i < 0) return -1;
            i += 4;
            int j = name.IndexOf('_', i);
            int pid;
            return j > i && int.TryParse(name.Substring(i, j - i), out pid) ? pid : -1;
        }

        // Açılışta GPU'yu hemen göstermek için yalnızca GPU ölçümü (PDH; WMI'yi beklemez)
        public static SlowData GpuOnly()
        {
            var d = new SlowData();
            try
            {
                d.Gpus = Temps.Gpus(false);
                if (GpuPdh.Read(d)) { lastGpu = d.GpuPct; return d; }
            }
            catch { }
            return null;
        }

        // Yavaş aralıkla (birkaç saniyede bir) toplanan ölçümler
        public static SlowData Slow()
        {
            return Tracked<SlowData>(SlowCore);
        }

        static long tempAt = long.MinValue / 2, gpuWmiAt = long.MinValue / 2;
        static double tempLast = -1;
        static int tempFails, gpuWmiFails;

        static SlowData SlowCore()
        {
            var d = new SlowData { Stamp = ++stamp };

            // Ekran kartları: sıcaklık, fan, saat (Temps.cs; sürücü kurmadan, yönetici izni gerekmeden)
            try { d.Gpus = Temps.Gpus(Nvml.Detailed); } catch { }

            // GPU kullanımı: önce PDH (hafif ve ilk ölçümde hazır), olmazsa WMI.
            bool ok = false;
            try { ok = GpuPdh.Read(d); if (ok) lastGpu = d.GpuPct; } catch { }
            // 4.1: GPU sayacı olmayan bilgisayarlarda (sanal makine, eski Windows, çok eski ekran kartı) WMI her saniye boşuna
            // sorgulanıyor, Windows'un WmiPrvSE işlemi sürekli çalışıyordu. Üç sonuçsuz denemeden sonra dakikada bir denenir.
            if (!ok && (gpuWmiFails < 3 || Environment.TickCount64 - gpuWmiAt > 60000))
            {
                gpuWmiAt = Environment.TickCount64;
                if (GpuWmi(d)) gpuWmiFails = 0; else gpuWmiFails++;
            }
            // İlk ölçümde fark alınamaz: son bilinen değeri koru (grafik 0'a düşmesin)
            if (d.GpuPct < 0 && lastGpu >= 0) d.GpuPct = lastGpu;

            // Disk etkin süresi: saniyelik disk ölçümünden (en meşgul fiziksel disk; ayrı sorgu yok)
            double a = PhysDisks.RecentMax();
            if (a >= 0) d.DiskActive = Math.Min(100, a);

            foreach (var g in d.Gpus)
            {
                if (g.TempC > 0 && d.GpuTempSource != "nvml" && g.TempC > d.GpuTempC) { d.GpuTempC = g.TempC; d.GpuTempSource = "wddm"; }
                d.GpuFanRpm = Math.Max(d.GpuFanRpm, g.FanRpm);
            }
            try { d.DiskTemps = Temps.Disks(); } catch { }

            // İşlemci kutusu: Windows'un termal bölge sayacı (ucuz, izin gerekmez); yoksa WMI (ACPI)
            double zc = -1;
            try { zc = Temps.Zone(); } catch { }
            if (zc > 0) { d.TempC = zc; d.TempSource = "zone"; }
            else
            {
                // WMI sorgusu pahalıdır: termal bölge yavaş değiştiği için 10 sn'de bir sorulur, arada son değer kullanılır.
                // Bilgisayar bu bilgiyi hiç vermiyorsa (3 boş / hatalı deneme) bir daha sorulmaz.
                if (tempFails < 3 && Environment.TickCount64 - tempAt >= 10000)
                {
                    tempAt = Environment.TickCount64;
                    try
                    {
                        double max = -1;
                        foreach (var o in Wmi(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"))
                        {
                            double c = Num(o, "CurrentTemperature") / 10.0 - 273.15;
                            if (c > 0 && c < 130) max = Math.Max(max, c);
                        }
                        if (max > 0) { tempLast = max; tempFails = 0; }
                        else tempFails++;
                    }
                    catch { tempFails++; }
                }
                if (tempLast > 0) { d.TempC = tempLast; d.TempSource = "acpi"; }
            }
            return d;
        }

        // Yedek yol: WMI'nin ham GPU sayaçları (yüzde, iki ölçüm arasındaki farktan). false: hiç veri yok
        static bool GpuWmi(SlowData d)
        {
            try
            {
                var eng = new Dictionary<string, double>();
                var seen = new HashSet<string>();
                foreach (var o in Wmi(@"root\cimv2", "SELECT Name,RunningTime,Timestamp_Sys100NS FROM Win32_PerfRawData_GPUPerformanceCounters_GPUEngine"))
                {
                    string n = Str(o, "Name");
                    if (n.Length == 0) continue;
                    seen.Add(n);
                    double u = Pct(n, Num(o, "RunningTime"), Num(o, "Timestamp_Sys100NS"));
                    if (u < 0) continue;
                    int l = n.IndexOf("luid_", StringComparison.Ordinal);
                    string ek = l >= 0 ? n.Substring(l) : n;
                    double cur;
                    eng.TryGetValue(ek, out cur);
                    eng[ek] = cur + u;
                    int pid = PidOf(n);
                    if (pid < 0) continue;
                    d.GpuByPid.TryGetValue(pid, out cur);
                    d.GpuByPid[pid] = Math.Min(100, Math.Max(cur, u));
                }
                foreach (string k in prevRaw.Keys.Where(k => !seen.Contains(k)).ToList()) prevRaw.Remove(k);
                if (seen.Count == 0) return false;
                if (eng.Count > 0) lastGpu = d.GpuPct = Math.Min(100, eng.Values.Max());

                double best = -1, shared = -1;
                foreach (var o in Wmi(@"root\cimv2", "SELECT DedicatedUsage,SharedUsage FROM Win32_PerfRawData_GPUPerformanceCounters_GPUAdapterMemory"))
                {
                    best = Math.Max(best, Num(o, "DedicatedUsage"));
                    shared = Math.Max(shared, Num(o, "SharedUsage"));
                }
                if (best >= 0) d.GpuMemUsedGb = best / 1073741824.0;
                if (shared >= 0) d.GpuSharedUsedGb = shared / 1073741824.0;
                foreach (var o in Wmi(@"root\cimv2", "SELECT Name,DedicatedUsage FROM Win32_PerfRawData_GPUPerformanceCounters_GPUProcessMemory"))
                {
                    int pid = PidOf(Str(o, "Name"));
                    if (pid < 0) continue;
                    double cur;
                    d.GpuMemByPid.TryGetValue(pid, out cur);
                    d.GpuMemByPid[pid] = cur + Num(o, "DedicatedUsage") / 1048576.0;
                }
                return true;
            }
            catch { return false; }
        }
    }

    // GPU ölçümleri (Görev Yöneticisi'nin kullandığı sayaçlar)
    static class GpuPdh
    {
        static readonly PdhMulti m = new PdhMulti(
            @"\GPU Engine(*)\Utilization Percentage",
            @"\GPU Adapter Memory(*)\Dedicated Usage",
            @"\GPU Adapter Memory(*)\Shared Usage",
            @"\GPU Process Memory(*)\Dedicated Usage") { RebuildSeconds = 30 };

        // "pid_1234_luid_0x00000000_0x0000ABCD_phys_0_eng_3_engtype_3D" (ad başına bir kez ayrıştırılır)
        sealed class Inst
        {
            public int Pid = -1;
            public string Luid = "", Engine = "", Type = "", Label = "";      // Engine: kart + motor (işlemden bağımsız)
        }
        static readonly Dictionary<string, Inst> parsed = new Dictionary<string, Inst>();

        static Inst Parse(string n)
        {
            Inst r;
            if (parsed.TryGetValue(n, out r)) return r;
            r = new Inst();
            int p = n.IndexOf("pid_", StringComparison.Ordinal);
            if (p >= 0)
            {
                int e = n.IndexOf('_', p + 4), pid;
                if (e > p + 4 && int.TryParse(n.Substring(p + 4, e - p - 4), out pid)) r.Pid = pid;
            }
            int l = n.IndexOf("luid_", StringComparison.Ordinal), ph = l >= 0 ? n.IndexOf("_phys_", l, StringComparison.Ordinal) : -1;
            if (l >= 0) r.Engine = n.Substring(l);
            string phys = "0";
            if (ph > l)
            {
                r.Luid = n.Substring(l, ph - l);
                int e = n.IndexOf('_', ph + 6);
                phys = e > 0 ? n.Substring(ph + 6, e - ph - 6) : n.Substring(ph + 6);
            }
            int t = n.IndexOf("engtype_", StringComparison.Ordinal);
            if (t >= 0) r.Type = n.Substring(t + 8);
            r.Label = "GPU " + phys + (r.Type.Length > 0 ? " - " + r.Type : "");
            if (parsed.Count > 6000) parsed.Clear();
            return parsed[n] = r;
        }

        // Kart → motor türleri (kullanılmasa da listelenir). Dakikada bir tüm örneklerden okunur.
        static readonly Dictionary<string, List<string>> types = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        static long typesAt = long.MinValue / 2;

        static readonly Dictionary<string, double> engSum = new Dictionary<string, double>();
        static readonly Dictionary<string, Inst> engInfo = new Dictionary<string, Inst>();
        static readonly Dictionary<int, KeyValuePair<Inst, double>> pidBest = new Dictionary<int, KeyValuePair<Inst, double>>();

        // true: GPU bilgisi PDH ile okundu (false ise eski WMI yoluna dönülür).
        // 4.1: kartın kullanımı Görev Yöneticisi gibi EN YÜKLÜ TEK MOTORDAN bulunur. Eskiden aynı türdeki motorlar toplanıyordu:
        // iki "Compute" motoru %60'ar çalışırken %100 görünüyordu.
        public static bool Read(SlowData d)
        {
            if (!m.Collect() || !m.Has(0)) return false;
            if (Environment.TickCount64 - typesAt > 60000)
            {
                typesAt = Environment.TickCount64;
                types.Clear();
                m.Each(0, (n, u) =>
                {
                    var i = Parse(n);
                    List<string> l;
                    if (!types.TryGetValue(i.Luid, out l)) types[i.Luid] = l = new List<string>();
                    if (i.Type.Length > 0 && !l.Contains(i.Type)) l.Add(i.Type);
                });
            }
            engSum.Clear(); engInfo.Clear(); pidBest.Clear();
            m.Each(0, (n, u) =>
            {
                if (u < 0) return;
                var i = Parse(n);
                double cur;
                engSum.TryGetValue(i.Engine, out cur);
                engSum[i.Engine] = cur + u;
                engInfo[i.Engine] = i;
                KeyValuePair<Inst, double> best;
                if (i.Pid >= 0 && (!pidBest.TryGetValue(i.Pid, out best) || u > best.Value)) pidBest[i.Pid] = new KeyValuePair<Inst, double>(i, u);
            }, true);

            // Kart başına en yüklü motor ve motor türlerinin kullanımı
            var luidMax = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var luidType = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);        // "luid|tür" → %
            foreach (var kv in engSum)
            {
                var i = engInfo[kv.Key];
                double cur, v = Math.Min(100, kv.Value);
                luidMax.TryGetValue(i.Luid, out cur);
                luidMax[i.Luid] = Math.Max(cur, v);
                string tk = i.Luid + "|" + i.Type;
                luidType.TryGetValue(tk, out cur);
                luidType[tk] = Math.Max(cur, v);
            }
            double total = 0;
            foreach (double v in luidMax.Values) total = Math.Max(total, v);
            foreach (var c in d.Gpus)
            {
                double v;
                c.Util = luidMax.TryGetValue(c.Luid, out v) ? v : 0;
                List<string> l;
                if (!types.TryGetValue(c.Luid, out l)) continue;
                foreach (string t in l) c.Engines.Add(new KeyValuePair<string, double>(t, luidType.TryGetValue(c.Luid + "|" + t, out v) ? v : 0));
            }

            // 3.22: NVIDIA kartta sürücünün ölçtüğü gerçek yük (MSI Afterburner / GPU-Z ile aynı kaynak).
            // 4.1: pilde çalışan çift ekran kartlı dizüstünde uyuyan NVIDIA kartı sorulmaz; soru kartı uyandırıp pili tüketiyordu.
            var scale = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            List<Nvml.Stat> nv = null;
            bool save = Nvml.OnBattery && d.Gpus.Count > 1;
            try { nv = Nvml.Read(l => { double w; return save && (!luidMax.TryGetValue(l, out w) || w <= 0); }); } catch { }
            if (nv != null && nv.Count > 0)
            {
                double best = -1;
                foreach (var st in nv)
                {
                    double w = 0;
                    var c = st.Luid == null ? null : d.Gpus.Find(x => string.Equals(x.Luid, st.Luid, StringComparison.OrdinalIgnoreCase));
                    if (st.Luid != null) luidMax.TryGetValue(st.Luid, out w);
                    if (st.Util >= 0)
                    {
                        best = Math.Max(best, st.Util);
                        if (st.Luid != null) luidMax[st.Luid] = st.Util;
                        // İşlem değerleri bu karta göre ölçeklenir: Windows %40 derken kart %80 meşgulse oyun da %80 görünür.
                        // Windows değeri çok küçükse (%5 altı) oran anlamsızlaşır, ölçeklenmez.
                        if (st.Luid != null && w >= 5) scale[st.Luid] = Math.Max(0.5, Math.Min(4, st.Util / w));
                    }
                    if (st.TempC > 0) { d.GpuTempC = Math.Max(d.GpuTempC, st.TempC); d.GpuTempSource = "nvml"; }
                    if (st.MemUsedGb >= 0) d.GpuVendorMemGb = Math.Max(d.GpuVendorMemGb, st.MemUsedGb);
                    if (c == null) continue;
                    if (st.Util >= 0) c.Util = st.Util;
                    if (st.TempC > 0) c.TempC = st.TempC;
                    if (st.CoreMhz > 0) c.CoreMhz = st.CoreMhz;
                    if (st.MemMhz > 0) c.MemMhz = st.MemMhz;
                    if (st.PowerW > 0) { c.PowerW = st.PowerW; c.PowerMaxW = st.PowerMaxW; }
                    if (st.FanPct >= 0) c.FanPct = st.FanPct;
                    c.MemUsedGb = st.MemUsedGb; c.MemTotalGb = st.MemTotalGb;
                }
                if (best >= 0)
                {
                    total = best;
                    foreach (double v in luidMax.Values) total = Math.Max(total, v);
                    d.GpuSource = "nvidia";
                }
            }
            d.GpuPct = Math.Min(100, total);

            foreach (var kv in pidBest)
            {
                double k;
                var i = kv.Value.Key;
                d.GpuByPid[kv.Key] = Math.Min(100, kv.Value.Value * (scale.TryGetValue(i.Luid, out k) ? k : 1));
                if (kv.Value.Value >= 0.05) d.GpuEngByPid[kv.Key] = i.Label;          // Görev Yöneticisi'ndeki "GPU motoru"
            }
            double ded = -1, shr = -1;
            m.Each(1, (n, v) => ded = Math.Max(ded, v));
            m.Each(2, (n, v) => shr = Math.Max(shr, v));
            // NVIDIA: sürücünün bildirdiği kullanılan bellek (Afterburner'daki "Memory usage" ile aynı)
            if (d.GpuVendorMemGb >= 0) d.GpuMemUsedGb = d.GpuVendorMemGb;
            else if (ded >= 0) d.GpuMemUsedGb = ded / 1073741824.0;
            if (shr >= 0) d.GpuSharedUsedGb = shr / 1073741824.0;
            m.Each(3, (n, v) =>
            {
                int pid = Parse(n).Pid;
                if (pid < 0) return;
                double cur;
                d.GpuMemByPid.TryGetValue(pid, out cur);
                d.GpuMemByPid[pid] = cur + v / 1048576.0;
            }, true);
            return true;
        }
    }

    // Donanım bilgisi önbelleği (%AppData%\Nabiz\hardware.cache). Açılışta WMI'yi (1-2 sn) beklemeden son bilinen
    // bilgiler gösterilir; taze bilgi arka planda okunup dosya güncellenir. Biçim: "alan=değer", listelerde "alan+=öğe".
    static class HwCache
    {
        const string Ver = "hw2";             // 3.23: diskler numara sırasında + DiskInfo

        static string Esc(string v) { return Uri.EscapeDataString(v ?? ""); }
        static string Unesc(string v)
        {
            try { return Uri.UnescapeDataString(v ?? ""); }
            catch { return v ?? ""; }
        }

        public static void Save(HwInfo h)
        {
            if (h == null) return;
            try
            {
                var sb = new StringBuilder();
                sb.Append("v=").Append(Ver).Append('\n');
                sb.Append("logical=").Append(Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
                foreach (var f in typeof(HwInfo).GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    object v = f.GetValue(h);
                    if (v == null) continue;
                    if (f.FieldType == typeof(string))
                        sb.Append(f.Name).Append('=').Append(Esc((string)v)).Append('\n');
                    else if (f.FieldType == typeof(int) || f.FieldType == typeof(double))
                        sb.Append(f.Name).Append('=').Append(Convert.ToString(v, CultureInfo.InvariantCulture)).Append('\n');
                    else if (f.FieldType == typeof(List<string>))
                        foreach (var it in (List<string>)v) sb.Append(f.Name).Append("+=").Append(Esc(it)).Append('\n');
                    else if (f.FieldType == typeof(List<string[]>))
                        foreach (var it in (List<string[]>)v)
                            sb.Append(f.Name).Append("+=").Append(string.Join(",", (it ?? new string[0]).Select(Esc))).Append('\n');
                }
                string path = AppSettings.HwPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                File.Move(tmp, path, true);
            }
            catch { }
        }

        public static HwInfo Load()
        {
            try
            {
                string path = AppSettings.HwPath;
                if (!File.Exists(path)) return null;
                var h = new HwInfo();
                bool ok = false;
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq), val = line.Substring(eq + 1);
                    if (key == "v") { if (val != Ver) return null; ok = true; continue; }
                    if (key == "logical")
                    {
                        // İşlemci değişmişse eski bilgi gösterilmez
                        int lc;
                        if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out lc) || lc != Environment.ProcessorCount) return null;
                        continue;
                    }
                    bool add = key.EndsWith("+", StringComparison.Ordinal);
                    if (add) key = key.Substring(0, key.Length - 1);
                    var f = typeof(HwInfo).GetField(key, BindingFlags.Public | BindingFlags.Instance);
                    if (f == null) continue;
                    if (add)
                    {
                        if (f.FieldType == typeof(List<string>)) ((List<string>)f.GetValue(h)).Add(Unesc(val));
                        else if (f.FieldType == typeof(List<string[]>)) ((List<string[]>)f.GetValue(h)).Add(val.Split(',').Select(Unesc).ToArray());
                    }
                    else if (f.FieldType == typeof(string)) f.SetValue(h, Unesc(val));
                    else if (f.FieldType == typeof(int))
                    {
                        int iv;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) f.SetValue(h, iv);
                    }
                    else if (f.FieldType == typeof(double))
                    {
                        double dv;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) f.SetValue(h, dv);
                    }
                }
                return ok ? h : null;
            }
            catch { return null; }
        }
    }
}
