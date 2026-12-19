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
            var cpus = Wmi(@"root\cimv2", "SELECT * FROM Win32_Processor");
            if (cpus.Count > 0)
            {
                h.Sockets = cpus.Count;
                h.CpuName = Str(cpus[0], "Name");
                h.Cores = (int)cpus.Sum(c => Num(c, "NumberOfCores"));
                int lp = (int)cpus.Sum(c => Num(c, "NumberOfLogicalProcessors"));
                if (lp > 0) h.Logical = lp;
                h.BaseGhz = Num(cpus[0], "MaxClockSpeed") / 1000.0;
                string v = Str(cpus[0], "VirtualizationFirmwareEnabled");
                if (v.Length > 0) h.Virt = v.Equals("True", StringComparison.OrdinalIgnoreCase) ? "Etkin" : "Devre dışı";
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

        static string LuidOf(string name)
        {
            int i = name.IndexOf("luid_", StringComparison.Ordinal);
            if (i < 0) return "";
            int j = name.IndexOf("_phys", i, StringComparison.Ordinal);
            return j > i ? name.Substring(i, j - i) : "";
        }

        // Açılışta GPU'yu hemen göstermek için yalnızca GPU ölçümü (PDH; WMI'yi beklemez)
        public static SlowData GpuOnly()
        {
            var d = new SlowData();
            try
            {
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

        static DateTime tempAt = DateTime.MinValue;
        static double tempLast = -1;
        static int tempFails;

        static SlowData SlowCore()
        {
            var d = new SlowData();
            d.Stamp = ++stamp;

            // GPU kullanımı: önce PDH (hafif ve ilk ölçümde hazır), olmazsa WMI.
            // Eski sürüm yalnızca WMI kullanıyordu: ilk ölçüm farkı alınamadığı için açılışta birkaç saniye
            // GPU değeri gelmiyor ("—" görünüyor), her ölçümde de WmiPrvSE işlemcisini yoruyordu.
            bool gpuPdh = false;
            try { gpuPdh = GpuPdh.Read(d); if (gpuPdh) lastGpu = d.GpuPct; } catch { }
            if (!gpuPdh)
            try
            {
                var byType = new Dictionary<string, double>();
                var pidType = new Dictionary<int, Dictionary<string, double>>();
                var seen = new HashSet<string>();
                bool any = false;
                foreach (var o in Wmi(@"root\cimv2",
                    "SELECT Name,RunningTime,Timestamp_Sys100NS FROM Win32_PerfRawData_GPUPerformanceCounters_GPUEngine"))
                {
                    string n = Str(o, "Name");
                    if (n.Length == 0) continue;
                    any = true;
                    seen.Add("g|" + n);
                    double u = Pct("g|" + n, Num(o, "RunningTime"), Num(o, "Timestamp_Sys100NS"));
                    if (u < 0) continue;
                    int i = n.IndexOf("engtype_", StringComparison.Ordinal);
                    string t = (i >= 0 ? n.Substring(i) : n) + "|" + LuidOf(n);
                    double cur;
                    byType.TryGetValue(t, out cur);
                    byType[t] = cur + u;

                    int pid = PidOf(n);
                    if (pid >= 0)
                    {
                        Dictionary<string, double> m;
                        if (!pidType.TryGetValue(pid, out m)) { m = new Dictionary<string, double>(); pidType[pid] = m; }
                        double c2;
                        m.TryGetValue(t, out c2);
                        m[t] = c2 + u;
                    }
                }
                foreach (string k in prevRaw.Keys.Where(k => k.StartsWith("g|") && !seen.Contains(k)).ToList()) prevRaw.Remove(k);

                if (any)
                {
                    if (byType.Count > 0)
                    {
                        d.GpuPct = Math.Min(100, byType.Values.Max());
                        lastGpu = d.GpuPct;
                    }
                    foreach (var kv in pidType)
                        d.GpuByPid[kv.Key] = Math.Min(100, kv.Value.Values.Max());
                }
                else
                {
                    // Ham sayaç yoksa (eski sürücü / Windows) formatlı sayaca dön
                    var f = new Dictionary<string, double>();
                    foreach (var o in Wmi(@"root\cimv2",
                        "SELECT Name,UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine"))
                    {
                        string n = Str(o, "Name");
                        int i = n.IndexOf("engtype_", StringComparison.Ordinal);
                        string t = i >= 0 ? n.Substring(i) : n;
                        double cur;
                        f.TryGetValue(t, out cur);
                        f[t] = cur + Num(o, "UtilizationPercentage");
                    }
                    if (f.Count > 0) { d.GpuPct = Math.Min(100, f.Values.Max()); lastGpu = d.GpuPct; }
                }
            }
            catch { }

            // İlk ölçümde fark alınamaz: son bilinen değeri koru (grafik 0'a düşmesin)
            if (d.GpuPct < 0 && lastGpu >= 0) d.GpuPct = lastGpu;

            if (!gpuPdh)
            try
            {
                double best = -1, shared = -1;
                foreach (var o in Wmi(@"root\cimv2",
                    "SELECT DedicatedUsage,SharedUsage FROM Win32_PerfRawData_GPUPerformanceCounters_GPUAdapterMemory"))
                {
                    best = Math.Max(best, Num(o, "DedicatedUsage"));
                    shared = Math.Max(shared, Num(o, "SharedUsage"));
                }
                if (best >= 0) d.GpuMemUsedGb = best / 1073741824.0;
                if (shared >= 0) d.GpuSharedUsedGb = shared / 1073741824.0;
            }
            catch { }

            // İşlem başına GPU belleği
            if (!gpuPdh)
            try
            {
                foreach (var o in Wmi(@"root\cimv2",
                    "SELECT Name,DedicatedUsage FROM Win32_PerfRawData_GPUPerformanceCounters_GPUProcessMemory"))
                {
                    int pid = PidOf(Str(o, "Name"));
                    if (pid < 0) continue;
                    double cur;
                    d.GpuMemByPid.TryGetValue(pid, out cur);
                    d.GpuMemByPid[pid] = cur + Num(o, "DedicatedUsage") / 1048576.0;
                }
            }
            catch { }

            // Disk etkin süresi: Görev Yöneticisi'nin kullandığı performans sayacı (PDH), en meşgul fiziksel disk.
            // PDH açılamazsa WMI'nin hazır sayacına dönülür.
            try
            {
                double a = PhysDisks.RecentMax();        // 3.23: saniyelik disk ölçümünden (ayrı sorgu yok)
                if (a < 0) a = DiskPdh.ActiveMax();
                if (a < 0)
                {
                    var r = Wmi(@"root\cimv2",
                        "SELECT Name,PercentIdleTime FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk");
                    foreach (var o in r)
                    {
                        if (Str(o, "Name") == "_Total") continue;
                        a = Math.Max(a, 100.0 - Num(o, "PercentIdleTime"));
                    }
                }
                if (a >= 0) d.DiskActive = Math.Max(0, Math.Min(100, a));
            }
            catch { }

            // 4.0: ekran kartı ve disk sıcaklıkları (Temps.cs; sürücü kurmadan, yönetici izni gerekmeden)
            try
            {
                var gts = Temps.Gpus();
                d.GpuTemps = gts;
                foreach (var g in gts)
                {
                    if (g.TempC > 0 && d.GpuTempSource != "nvml" && g.TempC > d.GpuTempC) { d.GpuTempC = g.TempC; d.GpuTempSource = "wddm"; }
                    if (g.FanRpm > 0) d.GpuFanRpm = Math.Max(d.GpuFanRpm, g.FanRpm);
                }
            }
            catch { }
            try { d.DiskTemps = Temps.Disks(); } catch { }

            // İşlemci kutusu: Windows'un termal bölge sayacı (ucuz, izin gerekmez); yoksa WMI (ACPI)
            double zc = -1;
            try { zc = Temps.Zone(); } catch { }
            if (zc > 0) { d.TempC = zc; d.TempSource = "zone"; return d; }

            // Sıcaklık (her bilgisayarda yok; yönetici izni gerekebilir)
            // 4.0: WMI sorgusu pahalıdır (WmiPrvSE işlemcisi): termal bölge yavaş değiştiği için 10 sn'de bir sorulur,
            // arada son değer kullanılır. Bilgisayar bu bilgiyi hiç vermiyorsa (3 boş / hatalı deneme) bir daha sorulmaz.
            if (tempFails < 3 && (DateTime.UtcNow - tempAt).TotalSeconds >= 10)
            {
                tempAt = DateTime.UtcNow;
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

            return d;
        }
    }

    // Windows performans sayaçları (pdh.dll): "\\PhysicalDisk(*)\\% Idle Time" → etkin süre = 100 - boşta
    static class DiskPdh
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        struct FmtValue
        {
            [System.Runtime.InteropServices.FieldOffset(0)] public uint CStatus;
            [System.Runtime.InteropServices.FieldOffset(8)] public double Double;
        }

        [System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr query);

        [System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);

        [System.Runtime.InteropServices.DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);

        [System.Runtime.InteropServices.DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref int size, ref int count, IntPtr buffer);

        const uint PDH_FMT_DOUBLE = 0x200;
        const uint PDH_MORE_DATA = 0x800007D2;

        static IntPtr query, counter;
        static bool failed;

        // Tüm fiziksel disklerin en yüksek etkin süresi (%); okunamazsa -1
        public static double ActiveMax()
        {
            if (failed) return -1;
            try
            {
                if (query == IntPtr.Zero)
                {
                    if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { failed = true; return -1; }
                    if (PdhAddEnglishCounter(query, @"\PhysicalDisk(*)\% Idle Time", IntPtr.Zero, out counter) != 0) { failed = true; return -1; }
                    PdhCollectQueryData(query);         // ilk örnek: fark için gerekli
                    return -1;
                }
                if (PdhCollectQueryData(query) != 0) return -1;
                int size = 0, count = 0;
                uint r = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, ref count, IntPtr.Zero);
                if (r != PDH_MORE_DATA || size <= 0) return -1;
                IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
                try
                {
                    if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, ref count, buf) != 0) return -1;
                    const int itemSize = 24;              // ad işaretçisi (+ hizalama) + PDH_FMT_COUNTERVALUE (16 bayt, 8'e hizalı)
                    double best = -1;
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr item = buf + i * itemSize;
                        string name = System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(item)) ?? "";
                        if (name == "_Total") continue;
                        var v = System.Runtime.InteropServices.Marshal.PtrToStructure<FmtValue>(item + 8);
                        if (v.CStatus > 1) continue;      // 0 / 1 = geçerli veri
                        best = Math.Max(best, 100.0 - Math.Min(100, Math.Max(0, v.Double)));
                    }
                    return best;
                }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
            }
            catch { failed = true; return -1; }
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
            @"\PhysicalDisk(*)\Disk Write Bytes/sec") { PrimeMs = 0 };
        static bool primed;

        public static List<DiskStat> Read()
        {
            var res = new List<DiskStat>();
            if (m.Failed || !m.Collect()) return res;
            if (!primed) { primed = true; return res; }        // ilk iki örnek arka arkaya alındı: değerler anlamsız
            var map = new Dictionary<string, DiskStat>(StringComparer.OrdinalIgnoreCase);
            Func<string, DiskStat> get = n =>
            {
                if (string.IsNullOrEmpty(n) || n == "_Total") return null;
                DiskStat d;
                if (map.TryGetValue(n, out d)) return d;
                int sp = n.IndexOf(' ');
                int idx;
                if (!int.TryParse(sp > 0 ? n.Substring(0, sp) : n, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)) return null;
                d = new DiskStat { Index = idx, Letters = sp > 0 ? n.Substring(sp + 1).Trim() : "" };
                map[n] = d;
                return d;
            };
            m.Each(0, (n, v) => { var d = get(n); if (d != null) d.Active = 100 - Math.Min(100, Math.Max(0, v)); });
            m.Each(1, (n, v) => { var d = get(n); if (d != null) d.R = Math.Max(0, v); });
            m.Each(2, (n, v) => { var d = get(n); if (d != null) d.W = Math.Max(0, v); });
            res.AddRange(map.Values.OrderBy(x => x.Index));
            if (res.Count > 0) { lastMax = res.Max(x => x.Active); lastAt = DateTime.UtcNow; }
            return res;
        }

        // En meşgul diskin son etkin süresi (3 sn'den eskiyse -1). Yavaş döngü artık aynı sayacı ayrıca sorgulamaz.
        static double lastMax = -1;
        static DateTime lastAt = DateTime.MinValue;
        public static double RecentMax() { return (DateTime.UtcNow - lastAt).TotalSeconds <= 3 ? lastMax : -1; }
    }

    // Sürücü (C:, D: ...) başına okuma / yazma hızı: "\LogicalDisk(*)\Disk Read/Write Bytes/sec"
    static class DriveIo
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        struct FmtValue
        {
            [System.Runtime.InteropServices.FieldOffset(0)] public uint CStatus;
            [System.Runtime.InteropServices.FieldOffset(8)] public double Double;
        }

        [System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [System.Runtime.InteropServices.DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);
        [System.Runtime.InteropServices.DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref int size, ref int count, IntPtr buffer);

        const uint PDH_FMT_DOUBLE = 0x200;
        const uint PDH_MORE_DATA = 0x800007D2;
        static IntPtr query, cRead, cWrite;
        static bool failed;
        static readonly object gate = new object();

        // "C:" → [okuma B/s, yazma B/s]; ilk çağrıda ya da okunamazsa boş sözlük
        public static Dictionary<string, double[]> Read()
        {
            var d = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            if (failed) return d;
            lock (gate)
            {
                try
                {
                    if (query == IntPtr.Zero)
                    {
                        if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0 ||
                            PdhAddEnglishCounter(query, @"\LogicalDisk(*)\Disk Read Bytes/sec", IntPtr.Zero, out cRead) != 0 ||
                            PdhAddEnglishCounter(query, @"\LogicalDisk(*)\Disk Write Bytes/sec", IntPtr.Zero, out cWrite) != 0)
                        { failed = true; return d; }
                        PdhCollectQueryData(query);
                        return d;
                    }
                    if (PdhCollectQueryData(query) != 0) return d;
                    Fill(cRead, d, 0);
                    Fill(cWrite, d, 1);
                }
                catch { failed = true; }
            }
            return d;
        }

        static void Fill(IntPtr counter, Dictionary<string, double[]> d, int slot)
        {
            int size = 0, count = 0;
            uint r = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, ref count, IntPtr.Zero);
            if (r != PDH_MORE_DATA || size <= 0) return;
            IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try
            {
                if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, ref count, buf) != 0) return;
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = buf + i * 24;
                    string name = System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(item)) ?? "";
                    if (name.Length != 2 || name[1] != ':') continue;           // yalnızca sürücü harfleri
                    var v = System.Runtime.InteropServices.Marshal.PtrToStructure<FmtValue>(item + 8);
                    if (v.CStatus > 1) continue;
                    double[] a;
                    if (!d.TryGetValue(name, out a)) { a = new double[2]; d[name] = a; }
                    a[slot] = Math.Max(0, v.Double);
                }
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
        }
    }

    // ---- Birden çok PDH sayacını tek sorguda okuyan yardımcı ----
    // WMI'nin "PerfRawData" sınıflarına göre çok daha hafiftir (WmiPrvSE işlemini meşgul etmez).
    // Joker (*) içeren sayaçlar örnek adına göre dizi olarak okunur. Yeni örnekleri (yeni açılan işlemler)
    // kesin yakalamak için sorgu istenirse belirli aralıklarla yeniden kurulur; kurulurken iki örnek
    // arka arkaya alındığı için değerlerde boşluk oluşmaz.
    sealed class PdhMulti
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        struct FmtValue
        {
            [System.Runtime.InteropServices.FieldOffset(0)] public uint CStatus;
            [System.Runtime.InteropServices.FieldOffset(8)] public double Double;
        }

        [System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [System.Runtime.InteropServices.DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);
        [System.Runtime.InteropServices.DllImport("pdh.dll")]
        static extern uint PdhCloseQuery(IntPtr query);
        [System.Runtime.InteropServices.DllImport("pdh.dll")]
        static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FmtValue value);
        [System.Runtime.InteropServices.DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref int size, ref int count, IntPtr buffer);

        const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000;
        const uint PDH_MORE_DATA = 0x800007D2;

        readonly string[] paths;
        readonly IntPtr[] ctr;
        readonly object gate = new object();
        IntPtr q, buf;
        int bufSize;
        DateTime built;
        bool failed, ready;

        public double RebuildSeconds;      // > 0: sorgu bu aralıkla yeniden kurulur
        public int PrimeMs = 250;          // kurulumdan sonra iki örnek arasındaki bekleme

        public PdhMulti(params string[] paths)
        {
            this.paths = paths;
            ctr = new IntPtr[paths.Length];
        }

        public bool Failed { get { return failed; } }
        public bool Has(int i) { return ctr[i] != IntPtr.Zero; }

        void Build()
        {
            if (q != IntPtr.Zero) { PdhCloseQuery(q); q = IntPtr.Zero; }
            ready = false;
            if (PdhOpenQuery(null, IntPtr.Zero, out q) != 0) { failed = true; q = IntPtr.Zero; return; }
            bool any = false;
            for (int i = 0; i < paths.Length; i++)
            {
                IntPtr c;
                ctr[i] = PdhAddEnglishCounter(q, paths[i], IntPtr.Zero, out c) == 0 ? c : IntPtr.Zero;
                any |= ctr[i] != IntPtr.Zero;
            }
            if (!any) { failed = true; PdhCloseQuery(q); q = IntPtr.Zero; return; }
            PdhCollectQueryData(q);
            if (PrimeMs > 0) System.Threading.Thread.Sleep(PrimeMs);
            built = DateTime.UtcNow;
        }

        // Yeni örnek alır. false: sayaçlar yok ya da okunamadı.
        public bool Collect()
        {
            lock (gate)
            {
                if (failed) return false;
                try
                {
                    if (q == IntPtr.Zero || (RebuildSeconds > 0 && (DateTime.UtcNow - built).TotalSeconds > RebuildSeconds)) Build();
                    if (failed || q == IntPtr.Zero) return false;
                    ready = PdhCollectQueryData(q) == 0;
                    return ready;
                }
                catch { failed = true; return false; }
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
        // skipZero: değeri 0 olan örnekler atlanır, adları hiç okunmaz. 4.0: GPU motoru sayacında yüzlerce / binlerce örnek
        // (işlem x motor) vardır ve çoğu 0'dır; eskiden her saniye hepsinin adı metne çevrilip ayrıştırılıyordu.
        public void Each(int i, Action<string, double> f, bool skipZero = false)
        {
            lock (gate)
            {
                if (!ready || ctr[i] == IntPtr.Zero) return;
                int size = 0, count = 0;
                uint r = PdhGetFormattedCounterArray(ctr[i], PDH_FMT_DOUBLE, ref size, ref count, IntPtr.Zero);
                if (r != PDH_MORE_DATA || size <= 0) return;
                if (size > bufSize)
                {
                    if (buf != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
                    bufSize = Math.Max(size, bufSize * 2);
                    buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(bufSize);
                }
                if (PdhGetFormattedCounterArray(ctr[i], PDH_FMT_DOUBLE, ref size, ref count, buf) != 0) return;
                for (int k = 0; k < count; k++)
                {
                    IntPtr item = buf + k * 24;          // ad işaretçisi + PDH_FMT_COUNTERVALUE (x64 ve x86'da 24 bayt)
                    var v = System.Runtime.InteropServices.Marshal.PtrToStructure<FmtValue>(item + 8);
                    if (v.CStatus > 1 || (skipZero && v.Double == 0)) continue;
                    string name = System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(item)) ?? "";
                    f(name, v.Double);
                }
            }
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

        static string EngineName(string inst)
        {
            // "pid_1234_luid_0x..._phys_0_eng_3_engtype_3D" → "GPU 0 - 3D"
            int i = inst.IndexOf("engtype_", StringComparison.Ordinal);
            string t = i >= 0 ? inst.Substring(i + 8) : "";
            int p = inst.IndexOf("phys_", StringComparison.Ordinal);
            string phys = "0";
            if (p >= 0)
            {
                int e = inst.IndexOf('_', p + 5);
                phys = e > p + 5 ? inst.Substring(p + 5, e - p - 5) : inst.Substring(p + 5);
            }
            return "GPU " + phys + (t.Length > 0 ? " - " + t : "");
        }

        // true: GPU bilgisi PDH ile okundu (false ise eski WMI yoluna dönülür)
        public static bool Read(SlowData d)
        {
            if (m.Failed || !m.Collect() || !m.Has(0)) return false;
            var byType = new Dictionary<string, double>();
            var pidType = new Dictionary<int, Dictionary<string, double>>();
            m.Each(0, (n, u) =>
            {
                if (u < 0) return;
                int i = n.IndexOf("engtype_", StringComparison.Ordinal);
                string luid = LuidKey(n);
                string t = (i >= 0 ? n.Substring(i) : n) + "|" + luid;
                double cur;
                byType.TryGetValue(t, out cur);
                byType[t] = cur + u;
                int pid = PidOf(n);
                if (pid < 0) return;
                Dictionary<string, double> mm;
                if (!pidType.TryGetValue(pid, out mm)) { mm = new Dictionary<string, double>(); pidType[pid] = mm; }
                string en = luid + "\n" + EngineName(n);
                double c2;
                mm.TryGetValue(en, out c2);
                mm[en] = c2 + u;
            }, true);

            // Kart başına Windows'un en yüklü motoru (Görev Yöneticisi'nin gösterdiği değer)
            var luidMax = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in byType)
            {
                string l = kv.Key.Substring(kv.Key.LastIndexOf('|') + 1);
                double cur;
                luidMax.TryGetValue(l, out cur);
                luidMax[l] = Math.Max(cur, kv.Value);
            }

            // 3.22: NVIDIA kartta sürücünün ölçtüğü gerçek yük (MSI Afterburner / GPU-Z ile aynı kaynak)
            var scale = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            double total = luidMax.Count > 0 ? luidMax.Values.Max() : 0;
            List<Nvml.Stat> nv = null;
            try { nv = Nvml.Read(); } catch { }
            if (nv != null && nv.Count > 0)
            {
                var perLuid = new Dictionary<string, double>(luidMax, StringComparer.OrdinalIgnoreCase);
                double unmapped = -1;
                foreach (var st in nv)
                {
                    if (st.Util < 0) continue;
                    if (st.Luid != null)
                    {
                        double w;
                        luidMax.TryGetValue(st.Luid, out w);
                        perLuid[st.Luid] = st.Util;
                        // İşlem değerleri bu karta göre ölçeklenir: Windows %40 derken kart %80 meşgulse oyun da %80 görünür.
                        // Windows değeri çok küçükse (%5 altı) oran anlamsızlaşır, ölçeklenmez.
                        if (w >= 5) scale[st.Luid] = Math.Max(0.5, Math.Min(4, st.Util / w));
                    }
                    else unmapped = Math.Max(unmapped, st.Util);
                    if (st.TempC > 0) { d.GpuTempC = Math.Max(d.GpuTempC, st.TempC); d.GpuTempSource = "nvml"; }
                    if (st.MemUsedGb >= 0) d.GpuVendorMemGb = Math.Max(d.GpuVendorMemGb, st.MemUsedGb);
                }
                total = Math.Max(perLuid.Count > 0 ? perLuid.Values.Max() : 0, unmapped);
                d.GpuSource = "nvidia";
            }
            d.GpuPct = Math.Min(100, total);

            foreach (var kv in pidType)
            {
                var best = kv.Value.OrderByDescending(x => x.Value).First();
                int sep = best.Key.IndexOf('\n');
                string luid = sep >= 0 ? best.Key.Substring(0, sep) : "";
                string eng = sep >= 0 ? best.Key.Substring(sep + 1) : best.Key;
                double k;
                double v = best.Value * (scale.TryGetValue(luid, out k) ? k : 1);
                d.GpuByPid[kv.Key] = Math.Min(100, v);
                if (best.Value >= 0.05) d.GpuEngByPid[kv.Key] = eng;          // Görev Yöneticisi'ndeki "GPU motoru"
            }
            double ded = -1, shr = -1;
            m.Each(1, (n, v) => ded = Math.Max(ded, v));
            m.Each(2, (n, v) => shr = Math.Max(shr, v));
            if (ded >= 0) d.GpuMemUsedGb = ded / 1073741824.0;
            // NVIDIA: sürücünün bildirdiği kullanılan bellek (Afterburner'daki "Memory usage" ile aynı)
            if (d.GpuVendorMemGb >= 0) d.GpuMemUsedGb = d.GpuVendorMemGb;
            if (shr >= 0) d.GpuSharedUsedGb = shr / 1073741824.0;
            m.Each(3, (n, v) =>
            {
                int pid = PidOf(n);
                if (pid < 0) return;
                double cur;
                d.GpuMemByPid.TryGetValue(pid, out cur);
                d.GpuMemByPid[pid] = cur + v / 1048576.0;
            }, true);
            return true;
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

        // "..._luid_0x00000000_0x0000ABCD_phys_0_..." → "luid_0x00000000_0x0000ABCD"
        static string LuidKey(string n)
        {
            int l = n.IndexOf("luid_", StringComparison.Ordinal);
            int ph = l >= 0 ? n.IndexOf("_phys", l, StringComparison.Ordinal) : -1;
            return l >= 0 && ph > l ? n.Substring(l, ph - l) : "";
        }
    }

    // Bellek bileşimi (Görev Yöneticisi'ndeki çubuk) ve disk yanıt süresi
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

    static class DiskLatency
    {
        static readonly PdhMulti m = new PdhMulti(@"\PhysicalDisk(_Total)\Avg. Disk sec/Transfer") { PrimeMs = 0 };

        // Ortalama yanıt süresi (ms); okunamazsa -1
        public static double Ms()
        {
            if (!m.Collect()) return -1;
            double v = m.Value(0);
            return double.IsNaN(v) ? -1 : v * 1000.0;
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
