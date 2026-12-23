using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using WinInfo = Nabiz.Native.WinInfo;

namespace Nabiz
{
    // Ölçüm döngüsü: verilerin toplanması (arka plan) ve ekrana uygulanması
    public partial class MainWindow
    {
        // ======================= ÖLÇÜM DÖNGÜSÜ =======================
        async void Tick(object sender, EventArgs e)
        {
            if (busy || paused) return;
            if (HiddenNow && mini == null) { LightTick(); return; }      // mini pencere açıksa tam ölçüm sürer
            busy = true;
            try
            {
                var sw = Stopwatch.StartNew();
                var snap = await Task.Run(() => Collect());
                sw.Stop();
                lastMs = sw.ElapsedMilliseconds;
                lastSnap = snap;
                DiskMon.IdleCheck();
                Apply(snap);
                UpdateMini(snap);
                if (tray.Visible || AppSettings.AnyAlert) Watch(snap.Cpu, snap.MemPct, snap.DiskRBps + snap.DiskWBps);

                if (page == "net" && AutoNet.IsChecked == true && (DateTime.UtcNow - lastNet).TotalSeconds >= 3)
                    LoadNet();
            }
            catch (Exception ex)
            {
                StatusText.Text = Loc.T("Ölçüm hatası: ") + ex.Message;
            }
            finally { busy = false; }
        }

        // Açılış: ilk ölçüm yalnızca karşılaştırma noktası olarak alınır (CPU, disk ve ağ yüzdeleri / hızları iki
        // ölçüm ister), ~0,3 sn sonra ilk gerçek değerler gelir. Eskiden ilk saniye her şey %0 görünüyordu.
        async void FirstTicks()
        {
            busy = true;
            try { await Task.Run(() => Collect()); }
            catch { }
            finally { busy = false; }
            await Task.Delay(300);
            Tick(null, null);
        }

        async void SlowLoop()
        {
            // İlk GPU değeri: diğer (WMI) ölçümleri beklemeden, açılıştan ~0,3 sn sonra hazır
            try
            {
                var g = await Task.Run(() => Hw.GpuOnly());
                if (g != null) slow = g;
            }
            catch { }
            while (true)
            {
                try
                {
                    // Gizliyken yalnızca bildirim alanı ipucu (GPU) ve sıcaklık uyarısı için, seyrek okunur
                    if (!paused && (!HiddenNow || tray.Visible || mini != null || AppSettings.AlertTemp))
                    {
                        Nvml.Detailed = page == "perf" && detailKind == "gpu" && !HiddenNow;      // saat, güç, fan: yalnızca GPU ayrıntısında
                        Native.SYSTEM_POWER_STATUS ps;
                        Nvml.OnBattery = Native.GetSystemPowerStatus(out ps) && ps.ACLineStatus == 0;
                        var d = await Task.Run(() => Hw.Slow());
                        slow = d;
                    }
                }
                catch { }
                bool live = page == "perf" || mini != null;
                await Task.Delay(HiddenNow && mini == null ? 5000 : Math.Max(live ? 1000 : 2000, AppSettings.Interval));
            }
        }

        // Öncelik sınıfı (GetPriorityClass) → adı
        static string PrioName(uint c)
        {
            switch (c)
            {
                case 0x40: return "Düşük";
                case 0x4000: return "Normalin altı";
                case 0x20: return "Normal";
                case 0x8000: return "Normalin üstü";
                case 0x80: return "Yüksek";
                case 0x100: return "Gerçek zamanlı";
                default: return "";
            }
        }

        // ---- Verilerin toplanması (arka plan iş parçacığında; arayüzü dondurmaz) ----
        // 4.1: her saniye ayrılan nesneler (işlem başına örnek, kümeler, sözlükler, ağ kartı bilgileri) kaldırıldı. İki örnek
        // takımı sırayla kullanılır: biri ekranda gösterilirken diğeri doldurulur.
        readonly List<Sample> samplesA = new List<Sample>(400), samplesB = new List<Sample>(400);
        readonly List<ProcState> tickStates = new List<ProcState>(400), freshStates = new List<ProcState>(64);
        long lastStamp;
        long pIdle, pKern, pUser;
        long[] coreIdle, coreTot, coreIdle0, coreTot0;
        bool coreInit;
        static readonly int ptSize = Marshal.SizeOf(typeof(Native.PROCESS_POWER_THROTTLING_STATE));

        Snapshot Collect()
        {
            long now = Stopwatch.GetTimestamp();
            double dt = lastStamp == 0 ? 1 : Math.Max(0.2, Stopwatch.GetElapsedTime(lastStamp, now).TotalSeconds);
            lastStamp = now;
            tickNo++;
            bool second = (tickNo & 1) == 1;
            var snap = new Snapshot { Dt = dt, Samples = second ? samplesB : samplesA };
            CollectProcs(snap, dt, second);
            CollectDisks(snap, dt);
            CollectCpuMem(snap);
            CollectNet(snap, dt);

            // Bellek bileşimi ve disk yanıt süresi yalnızca ilgili ayrıntı sayfası açıkken okunur
            string detK = detailKind;
            if (detK == "ram") try { MemPdh.Read(out snap.MemModGb, out snap.MemStbGb, out snap.MemFreeGb); } catch { }
            else if (detK == "disk") try { snap.DiskLatMs = DiskLatency.Ms(); } catch { }

            snap.Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
            return snap;
        }

        void CollectProcs(Snapshot snap, double dt, bool second)
        {
            // Tüm işlemler tek sistem çağrısıyla (yeniden kullanılan tampon)
            var procs = Native.SysProcs();
            if (procs.Count == 0) procs = Native.SysProcsFallback();
            Dictionary<int, WinInfo> wins = null;
            try { wins = Native.VisibleWindows(); } catch { }
            bool netOn = NetMon.Running;
            // Uzun ara (pencere tepside gizliydi): mini grafiklerin geçmişi baştan başlar
            bool gap = dt > Math.Max(6, AppSettings.Interval / 1000.0 * 4);
            var list = snap.Samples;
            list.Clear();
            tickStates.Clear();
            freshStates.Clear();

            foreach (var p in procs)
            {
                if (p.Pid == 0) { tickStates.Add(null); continue; }
                ProcState st;
                if (states.TryGetValue(p.Pid, out st) && st.Created != p.Created)
                {
                    NetMon.Forget(p.Pid);              // kimlik numarası başka bir işleme verilmiş: eski sayaçlar ona ait değil
                    st = null;
                }
                if (st == null)
                {
                    st = new ProcState(p);
                    states[p.Pid] = st;
                    freshStates.Add(st);
                }
                st.Seen = tickNo;
                tickStates.Add(st);
            }
            // Yol, kullanıcı, simge ve sürüm bilgisi yalnızca İLK KEZ görülen işlemler için okunur (yavaş; açılışta paralel)
            if (freshStates.Count >= 6) Parallel.ForEach(freshStates, ReadInfo);
            else foreach (var st in freshStates) ReadInfo(st);

            double io = 0, rd = 0, wr = 0, ns = 0, nr = 0;
            long th = 0, hd = 0;
            for (int i = 0; i < procs.Count; i++)
            {
                var st = tickStates[i];
                if (st == null) continue;
                WinInfo wi = null;
                if (wins != null) wins.TryGetValue(st.Pid, out wi);
                var x = Measure(st, procs[i], dt, second, gap, netOn, wi);
                list.Add(x);
                io += x.IoBps; rd += x.ReadBps; wr += x.WriteBps;
                ns += x.NetSent; nr += x.NetRecv;
                th += x.Threads; hd += x.Handles;
            }
            snap.IoBps = io; snap.ReadBps = rd; snap.WriteBps = wr;
            snap.NetSentBps = ns; snap.NetRecvBps = nr;
            snap.Threads = (int)th; snap.Handles = (int)hd;

            if (states.Count > list.Count)
                foreach (var kv in states)
                {
                    ProcState rm;
                    if (kv.Value.Seen != tickNo) states.TryRemove(kv.Key, out rm);
                }
        }

        static void ReadInfo(ProcState st)
        {
            try
            {
                IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, st.Pid);
                if (h != IntPtr.Zero)
                {
                    try
                    {
                        var sb = new StringBuilder(1024);
                        int size = sb.Capacity;
                        if (Native.QueryFullProcessImageName(h, 0, sb, ref size)) st.Path = sb.ToString();
                        st.User = Native.GetProcessUser(h) ?? "";
                        bool wow;
                        if (Native.IsWow64Process(h, out wow)) st.Arch = wow ? "x86" : (Environment.Is64BitOperatingSystem ? "x64" : "x86");
                    }
                    finally { Native.CloseHandle(h); }
                }
                st.Icon = Icons.Get(st.Path, st.Name);
                if (st.Path.Length > 0)
                {
                    // Dosya sürüm bilgisi (yol başına bir kez okunur ve önbelleğe alınır)
                    var vi = verCache.GetOrAdd(st.Path, ReadVersion);
                    st.Desc = vi[0]; st.Company = vi[1]; st.Version = vi[2];
                }
                bool inWin = st.Path.StartsWith(WinDirS, StringComparison.OrdinalIgnoreCase) && !st.Name.Equals("explorer", StringComparison.OrdinalIgnoreCase);
                st.WinProc = inWin || winProcs.Contains(st.Name) || st.User.Contains("SYSTEM", StringComparison.OrdinalIgnoreCase)
                             || st.User.Contains("SERVICE", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
        }

        static string[] ReadVersion(string path)
        {
            try
            {
                var fv = FileVersionInfo.GetVersionInfo(path);
                string d = (fv.FileDescription ?? "").Trim(), c = (fv.CompanyName ?? "").Trim();
                string v = string.IsNullOrWhiteSpace(fv.ProductVersion) ? fv.FileVersion : fv.ProductVersion;
                return new[] { d, c, (v ?? "").Trim() };
            }
            catch { return new[] { "", "", "" }; }
        }

        // İşlemin bu ölçümdeki değerleri: CPU, disk ve bellek sistem görüntüsünden gelir (korumalı işlemler dahil, işlem açmadan)
        Sample Measure(ProcState st, Native.SysProc p, double dt, bool second, bool gap, bool netOn, WinInfo wi)
        {
            var x = second ? st.B : st.A;
            bool first = !st.Ready;
            st.Ready = true;

            x.CpuSec = p.CpuTicks / 1e7;
            x.Cpu = first ? 0 : Math.Max(0, Math.Min(100, (p.CpuTicks - st.CpuTicks) / 1e7 / dt / cores * 100.0));
            x.ReadBps = !first && p.Read >= st.Read ? (p.Read - st.Read) / dt : 0;
            x.WriteBps = !first && p.Write >= st.Write ? (p.Write - st.Write) / dt : 0;
            x.IoBps = x.ReadBps + x.WriteBps;
            st.CpuTicks = p.CpuTicks; st.Read = p.Read; st.Write = p.Write;

            // Bellek: Görev Yöneticisi ile aynı ölçü (özel çalışma kümesi)
            x.MemMb = (p.PrivateWs > 0 ? p.PrivateWs : p.WorkingSet) / 1048576.0;
            x.PrivMb = p.PrivateBytes / 1048576.0;
            x.PeakMb = p.PeakWs / 1048576.0;
            x.Threads = p.Threads;
            x.Handles = p.Handles;
            x.BasePrio = p.BasePriority;
            x.Suspended = p.Suspended;

            // Verimlilik modu birkaç saniyede bir sorulur (işlem yalnızca o zaman açılır)
            if (first || (tickNo + st.Pid) % 4 == 0) ReadEco(st);
            x.Eco = st.Eco;

            long nts, ntr;
            if (netOn && NetMon.TryGet(st.Pid, out nts, out ntr))
            {
                x.NetTotSent = nts; x.NetTotRecv = ntr;
                x.NetSent = first ? 0 : Math.Max(0, (nts - st.NetSent) / dt);
                x.NetRecv = first ? 0 : Math.Max(0, (ntr - st.NetRecv) / dt);
                st.NetSent = nts; st.NetRecv = ntr;
            }
            else x.NetSent = x.NetRecv = x.NetTotSent = x.NetTotRecv = 0;

            x.Type = wi != null ? "app" : st.WinProc ? "win" : "bg";
            x.WinTitle = wi != null ? wi.Title : "";
            x.Hwnd = wi != null ? wi.Hwnd : IntPtr.Zero;
            x.Hung = wi != null && wi.Hung;

            if (gap) st.HCount = 0;
            if (!first) st.PushHist(x.Cpu, x.MemMb);
            return x;
        }

        static void ReadEco(ProcState st)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, st.Pid);
            if (h == IntPtr.Zero) return;
            try
            {
                var pt = new Native.PROCESS_POWER_THROTTLING_STATE { Version = 1 };
                if (Native.GetProcessInformation(h, Native.ProcessPowerThrottling, ref pt, (uint)ptSize))
                    st.Eco = (pt.ControlMask & 1) != 0 && (pt.StateMask & 1) != 0;
            }
            catch { }
            finally { Native.CloseHandle(h); }
        }

        void CollectDisks(Snapshot snap, double dt)
        {
            // Disk kartı gerçek disk okuma/yazmasını gösterir (işlem I/O sayaçları ağ ve aygıt G/Ç'sini de içerir)
            snap.Disks = PhysDisks.Read();
            double r = 0, w = 0;
            foreach (var d in snap.Disks) { r += d.R; w += d.W; }
            Dictionary<string, double[]> dio = null;
            if (needDrives || snap.Disks.Count == 0) dio = DriveIo.Read();       // sürücü başına hız yalnızca gerektiğinde
            if (snap.Disks.Count == 0)
            {
                if (dio.Count > 0) foreach (var v in dio.Values) { r += v[0]; w += v[1]; }
                else { r = snap.ReadBps; w = snap.WriteBps; }
            }
            snap.DiskRBps = r; snap.DiskWBps = w;
            DiskMon.Tick(dt, r + w);                 // disk başına işlem G/Ç'si (yalnızca disk ayrıntısı açıkken çalışır)
            // Sürücü tablosu: boyut bilgisi birkaç saniyede bir, hız her ölçümde okunur
            if (needDrives) { lastDio = dio; snap.Drives = DriveRows(dio, DateTime.UtcNow); }
        }

        void CollectCpuMem(Snapshot snap)
        {
            long idle, kernT, userT;
            if (Native.GetSystemTimes(out idle, out kernT, out userT))
            {
                long di = idle - pIdle, dk = kernT - pKern, du = userT - pUser;
                pIdle = idle; pKern = kernT; pUser = userT;
                long tot = dk + du;
                snap.Cpu = tot <= 0 ? 0 : (tot - di) * 100.0 / tot;
                snap.CpuKernel = tot <= 0 ? 0 : Math.Max(0, Math.Min(snap.Cpu, (dk - di) * 100.0 / tot));   // çekirdek süresi boşta süreyi de içerir
            }
            if (page == "perf") snap.CpuMhz = CpuClock.Mhz(cores);       // yalnızca Performans sayfasında yazar

            // Çekirdek başına CPU
            var coreCpu = new double[cores];
            if (coreIdle == null) { coreIdle = new long[cores]; coreTot = new long[cores]; coreIdle0 = new long[cores]; coreTot0 = new long[cores]; }
            if (Native.GetPerCoreTimes(coreIdle, coreTot))
            {
                if (coreInit)
                    for (int i = 0; i < cores; i++)
                    {
                        long di = coreIdle[i] - coreIdle0[i], dtot = coreTot[i] - coreTot0[i];
                        coreCpu[i] = dtot <= 0 ? 0 : Math.Max(0, Math.Min(100, (dtot - di) * 100.0 / dtot));
                    }
                coreInit = true;
                var a = coreIdle; coreIdle = coreIdle0; coreIdle0 = a;
                var b = coreTot; coreTot = coreTot0; coreTot0 = b;
            }
            snap.CoreCpu = coreCpu;

            // RAM
            var ms = new Native.MEMORYSTATUSEX { dwLength = msSize };
            if (Native.GlobalMemoryStatusEx(ref ms))
            {
                snap.MemPct = ms.dwMemoryLoad;
                snap.MemTotalGb = ms.ullTotalPhys / 1073741824.0;
                snap.MemAvailGb = ms.ullAvailPhys / 1073741824.0;
                snap.MemUsedGb = snap.MemTotalGb - snap.MemAvailGb;
                snap.PageTotalGb = ms.ullTotalPageFile / 1073741824.0;
                snap.PageUsedGb = (ms.ullTotalPageFile - ms.ullAvailPageFile) / 1073741824.0;
            }

            // Önbellek, havuzlar
            Native.PERFORMANCE_INFORMATION pi;
            if (Native.GetPerformanceInfo(out pi, piSize))
            {
                double ps = pi.PageSize.ToUInt64();
                snap.CacheGb = pi.SystemCache.ToUInt64() * ps / 1073741824.0;
                snap.PagedPoolMb = pi.KernelPaged.ToUInt64() * ps / 1048576.0;
                snap.NonPagedPoolMb = pi.KernelNonpaged.ToUInt64() * ps / 1048576.0;
            }

            // Pil
            Native.SYSTEM_POWER_STATUS sps;
            if (Native.GetSystemPowerStatus(out sps))
            {
                snap.BatteryPct = sps.BatteryLifePercent == 255 ? -1 : sps.BatteryLifePercent;
                snap.OnAc = sps.ACLineStatus == 1;
                Nvml.OnBattery = snap.BatteryPct >= 0 && !snap.OnAc;
            }
        }
        static readonly uint msSize = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
        static readonly int piSize = Marshal.SizeOf(typeof(Native.PERFORMANCE_INFORMATION));

        // Ağ kartları. Toplam hız yalnızca GERÇEK ağ kartlarından hesaplanır: sanal kartlar (Hyper-V/WSL vEthernet, VPN...)
        // fiziksel kartın trafiğini bir kez daha gösterir; eskiden toplama eklenip değerler iki katına çıkıyordu.
        void CollectNet(Snapshot snap, double dt)
        {
            var nics = NetAdapters.Read(dt);
            double rx = 0, tx = 0, rxAll = 0, txAll = 0;
            bool anyHw = false;
            NetAdapters.Nic main = null;
            foreach (var n in nics)
            {
                rxAll += n.RxBps; txAll += n.TxBps;
                if (n.Hw) { anyHw = true; rx += n.RxBps; tx += n.TxBps; }
                if (main == null || (!(main.HasGw && main.Hw) && n.HasGw && n.Hw)) main = n;
            }
            snap.RxBps = anyHw ? rx : rxAll;               // yalnızca sanal kart varsa (ör. sanal makine içinde) onlar sayılır
            snap.TxBps = anyHw ? tx : txAll;
            if (main != null)
            {
                snap.NetName = main.Name; snap.NetIp4 = main.Ip4; snap.NetIp6 = main.Ip6; snap.NetMac = main.Mac;
                snap.NetSpeed = main.Speed; snap.NetType = main.Type;
            }
            // Satırlar: Adaptör, Alınan, Gönderilen, Tür, Durum, Hız, IPv4, tüm adresler (gizli, 7. sıra),
            // 8. sıra: asıl kart mı (fiziksel ya da internete çıkan). Asıl kartlar önce gelir; sanal / boşta olanlar varsayılan gizli.
            var rows = new List<string[]>(nics.Length);
            for (int pass = 0; pass < 2; pass++)
                foreach (var n in nics)
                {
                    bool asil = n.Hw || n.HasGw;
                    if (asil != (pass == 0)) continue;
                    rows.Add(new[] { n.Name, Fmt.NetRate(n.RxBps), Fmt.NetRate(n.TxBps), Loc.T(n.Type),
                        Loc.T(!n.Hw ? "Sanal" : n.HasGw ? "İnternet bağlantısı" : "Yerel / boşta"), n.Speed, n.Ip4, n.Ips, asil ? "1" : "0" });
                }
            snap.Adapters = rows;
        }

        // Sürücü tablosu satırları: Sürücü, Okuma, Yazma, Doluluk, Boş, Toplam, Ad, Tür, Biçim
        // (dar tabloda sağdan sola gizlenir: okuma / yazma ve doluluk en son kaybolur)
        List<string[]> DriveRows(Dictionary<string, double[]> io, DateTime t0)
        {
            var cache = drivesCache;
            if (cache == null || (t0 - drivesAt).TotalSeconds >= 3)
            {
                var stat = new List<string[]>();
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        // Önce tür: bağlantısı kopmuş bir ağ sürücüsüne "hazır mı" diye sormak saniyelerce bekletebilir
                        if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                        if (!d.IsReady) continue;
                        double total = d.TotalSize, free = d.TotalFreeSpace;
                        stat.Add(new[]
                        {
                            d.Name, string.IsNullOrWhiteSpace(d.VolumeLabel) ? "-" : d.VolumeLabel,
                            Fmt.Pct(total <= 0 ? 0 : (total - free) * 100.0 / total),
                            Fmt.Bytes(free), Fmt.Bytes(total),
                            Loc.T(d.DriveType == DriveType.Fixed ? "Sabit" : "Çıkarılabilir"), d.DriveFormat
                        });
                    }
                    catch { }
                }
                cache = stat;
                drivesCache = stat;
                drivesAt = t0;
            }
            var rows = new List<string[]>(cache.Count);
            foreach (var dc in cache)
            {
                double[] dv = null;
                if (io != null) io.TryGetValue(dc[0].TrimEnd('\\'), out dv);
                double dr = dv == null ? 0 : dv[0], dw = dv == null ? 0 : dv[1];
                rows.Add(new[] { dc[0], Fmt.Rate(dr), Fmt.Rate(dw), dc[2], dc[3], dc[4], dc[1], dc[5], dc[6] });
            }
            return rows;
        }

        // ---- Ekrana uygulama (arayüz iş parçacığında) ----
        void Apply(Snapshot s)
        {
            // Seçili satır şu an ekrandaysa, yeniden sıralamadan sonra da ekranda tutulur.
            // Kullanıcı listeyi başka yere kaydırdıysa zorla geri götürülmez.
            bool follow = AppSettings.Follow && page == "proc" && SelRowInView();
            followY = follow ? SelRowTop() : double.NaN;          // seçili satırın ekrandaki yeri (sıralamadan önce)

            ApplyProcs(s);
            AccumulateHist(s);
            ApplyCharts(s);
            FillPage(s);
            Spark.Tick();

            if (DateTime.UtcNow > findMsgUntil)
                StatusText.Text = string.Format(Loc.T("Yenileme: {0:0.#} sn   •   Ölçüm süresi: {1} ms   •   Açık kalma süresi: {2}"),
                    AppSettings.Interval / 1000.0, lastMs, Fmt.Uptime(s.Uptime));

            if (page == "proc") Dispatcher.BeginInvoke(new Action(FollowSelected), DispatcherPriority.Background);

            // Bellek bakımı: birkaç dakikada bir büyük nesne yığını sıkıştırılır (parçalanıp şişmesin)
            if ((DateTime.UtcNow - gcAt).TotalMinutes >= 3)
            {
                gcAt = DateTime.UtcNow;
                TrimMemory(false);
            }

            // Uygulama geçmişi beş dakikada bir diske yazılır (program beklenmedik kapanırsa kaybolmasın)
            if ((DateTime.UtcNow - histSavedAt).TotalMinutes >= 5)
            {
                histSavedAt = DateTime.UtcNow;
                try { SaveHistFile(); } catch { }
            }

            if (detailKind != null && PageDetail.Visibility == Visibility.Visible) UpdateDetail(s, true);
        }

        bool lastNetOn;

        // İşlem satırları: yeniler eklenir, kapananlar çıkar, değerler yerinde güncellenir
        void ApplyProcs(Snapshot s)
        {
            bool structural = false, initial = items.Count == 0;
            var sl = slow;
            int mark = tickNo;
            List<ProcessItem> newItems = null;
            foreach (var x in s.Samples)
            {
                ProcessItem it;
                if (map.TryGetValue(x.Pid, out it) && it.Created != x.Created)
                {
                    RemoveProc(items.IndexOf(it), it);           // aynı kimlik numarası artık başka bir işlemin
                    it = null;
                }
                if (it == null)
                {
                    it = new ProcessItem
                    {
                        Pid = x.Pid, Name = x.Name, Path = x.Path, ParentPid = x.ParentPid,
                        Created = x.Created, Icon = x.Icon, User = x.User, Session = x.Session, Arch = x.Arch,
                        Desc = x.Desc, Company = x.Company, Version = x.Version, TypeKey = x.Type
                    };
                    map[x.Pid] = it;
                    items.Add(it);
                    structural = true;
                    if (!initial) LogProc(it, true);
                    if (rules.Count > 0 || cpuLimits.Count > 0) (newItems ?? (newItems = new List<ProcessItem>())).Add(it);
                }
                it.S = x;
                it.Mark = mark;
                // Ağaçta grup satırlarının CPU/bellek/disk/ağ/GPU değerleri AggregateGroups'ta (toplam) yazılır;
                // burada önce kendi değeri yazılsaydı her saniye iki kez değişip sıralamayı oynatırdı.
                if (!(ProcessItem.TreeMode && it.ChildCount > 0)) OwnValues(it, s, sl);
                it.PrivMb = Math.Round(x.PrivMb, 1);
                it.PeakMb = Math.Round(x.PeakMb, 1);
                it.ReadMbs = Math.Round(x.ReadBps / 1048576.0, 2);
                it.WriteMbs = Math.Round(x.WriteBps / 1048576.0, 2);
                it.CpuSec = Math.Round(x.CpuSec, 1);
                it.Threads = x.Threads;
                it.Handles = x.Handles;
                it.PrioRank = x.BasePrio;
                it.Eco = x.Eco;
                it.NetTotSent = x.NetTotSent;
                it.NetTotRecv = x.NetTotRecv;
                double gm;
                it.GpuMemMb = sl.GpuMemByPid.TryGetValue(x.Pid, out gm) ? Math.Round(gm, 0) : 0;
                string ge;
                it.GpuEngine = sl.GpuEngByPid.TryGetValue(x.Pid, out ge) ? ge : "";
                // Pencere sonradan açılınca (ör. yüklenen oyun) uygulama kendi grubuna taşınsın
                if (it.TypeKey != x.Type)
                {
                    if (ProcessItem.TreeMode && (it.TypeKey == "app" || x.Type == "app")) treeDirty = true;
                    it.TypeKey = x.Type;
                }
                it.Type = Loc.T(x.Type == "app" ? "Uygulama" : x.Type == "win" ? "Windows işlemi" : "Arka plan işlemi");
                it.WinTitle = x.WinTitle;
                it.Hwnd = x.Hwnd;
                SetStatus(it, x.Hung);
            }
            List<int> gone = null;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var it = items[i];
                if (it.Mark == mark) continue;
                (gone ?? (gone = new List<int>())).Add(it.Pid);
                LogProc(it, false);
                RemoveProc(i, it);
            }
            if (gone != null)
            {
                NetMon.Forget(gone);            // kapanan işlemlerin ağ sayaçları bellekte birikmesin (tek geçişte)
                structural = true;
            }
            if (structural)
                foreach (var it in items)
                {
                    ProcessItem pp;
                    if (it.ParentPid != 0 && it.ParentName.Length == 0 && map.TryGetValue(it.ParentPid, out pp) && pp.Created <= it.Created) it.ParentName = pp.Name;
                }
            bool netOn = NetMon.Running;
            if (netOn != lastNetOn) { lastNetOn = netOn; foreach (var it in items) it.RaiseNet(); }

            if (TreeChk.IsChecked == true)
            {
                AggregateGroups(s, sl);                // grup satırı tüm alt işlemlerin toplamını gösterir
                // Sıralama bekletilirken ağaç yalnızca işlem açılıp kapandığında, var olan sıra korunarak kurulur
                if (structural || treeDirty || (treeSortPath != "Name" && !orderFrozen))
                {
                    RebuildTree(orderFrozen && !treeDirty);
                    treeDirty = false;
                    UpdateTreeVisibility();             // canlı süzgeç: tüm liste yenilenmez, titreme olmaz
                    if (structural) AggregateGroups(s, sl);
                }
            }

            // Güç kullanımı ve eğilimi (grup satırlarında grubun toplamından)
            foreach (var it in items) it.UpdatePower(s.Dt);

            // Uygulama kuralları: yeni açılan işlemlere kayıtlı öncelik / verimlilik modu uygulanır
            if (newItems != null) ApplyRules(newItems);
        }

        void RemoveProc(int index, ProcessItem it)
        {
            if (index >= 0) items.RemoveAt(index);
            map.Remove(it.Pid);
            suspended.Remove(it.Pid);
            ForgetCpuLimit(it.Pid);
        }

        // Satırın kendi (alt işlemler hariç) değerleri
        static void OwnValues(ProcessItem it, Snapshot s, SlowData sl)
        {
            var x = it.S;
            if (x == null) return;
            it.Cpu = Math.Round(x.Cpu, 1);
            it.MemMb = Math.Round(x.MemMb, 1);
            it.MemPct = s.MemTotalGb > 0 ? Math.Round(x.MemMb / (s.MemTotalGb * 1024.0) * 100.0, 1) : 0;
            it.IoMbs = Math.Round(x.IoBps / 1048576.0, 2);
            it.NetSent = x.NetSent; it.NetRecv = x.NetRecv;
            double g;
            it.Gpu = sl != null && sl.GpuByPid.TryGetValue(x.Pid, out g) ? Math.Round(g, 1) : 0;
        }

        // Durum: yanıt vermiyor > askıda > CPU sınırı > verimlilik modu > çalışıyor
        void SetStatus(ProcessItem it, bool hung)
        {
            var x = it.S;
            bool susp = suspended.Contains(it.Pid) || (x != null && x.Suspended);
            CpuJob lim = null;
            if (cpuLimits.Count > 0) cpuLimits.TryGetValue(it.Pid, out lim);
            int lv = susp ? 2 : hung ? 3 : it.Eco || lim != null ? 1 : 0;
            it.StatusLevel = lv;
            it.Status = lv == 1 && lim != null ? "CPU ≤ " + Pct(lim.Pct) : Loc.T(lv == 3 ? "Yanıt vermiyor" : lv == 2 ? "Askıda" : lv == 1 ? "Verimlilik modu" : "Çalışıyor");
        }

        // Grafikler her sayfada beslenir (görünmezken çizilmez); sayfaya geçince geçmiş hazırdır
        void ApplyCharts(Snapshot s)
        {
            var sl = slow;
            CpuChart.Push(s.Cpu);
            if (AppSettings.ShowKernel) CpuChart.Push2(s.CpuKernel);
            RamChart.Push(s.MemPct);
            DiskChart.Push(s.DiskRBps / 1048576.0);
            DiskChart.Push2(s.DiskWBps / 1048576.0);
            UpdateDiskCards(s);
            NetChart.Push(s.RxBps / 1024.0);
            NetChart.Push2(s.TxBps / 1024.0);
            if (sl.GpuPct >= 0) { lastGpuVal = sl.GpuPct; gpuKnown = true; }
            if (gpuKnown) GpuChart.Push(lastGpuVal);
            PushActive(sl.DiskActive);

            if (s.CoreCpu == null) return;
            bool cardOn = showCores && page == "perf", detOn = detailKind == "cpu" && detAllCores;
            for (int i = 0; i < cores && i < s.CoreCpu.Length; i++)
            {
                double v = s.CoreCpu[i];
                cardCoreCharts[i].Push(v);
                if (detCoreCharts != null) detCoreCharts[i].Push(v);
                if (cardOn) SetCorePct(cardCoreLabels[i], v);
                if (detOn) SetCorePct(detCoreLabels[i], v);
            }
        }

        // Yazılar yalnızca GÖRÜNEN sayfa için üretilir (4.1: eskiden her saniye tüm sayfaların yazıları yenileniyordu).
        // Sayfa açılırken de hemen çağrılır, böylece eski değerler görünmez.
        void FillPage(Snapshot s)
        {
            if (s == null) return;
            switch (page)
            {
                case "proc": FillProcPage(s); break;
                case "perf": if (detailKind == null) FillPerfPage(s); break;
                case "hist": if (histLog) UpdateLogInfo(); else SyncHist(); break;
                case "users": SyncUsers(s); break;
            }
        }

        void FillProcPage(Snapshot s)
        {
            ChipCpu.Text = Pct(s.Cpu);
            ChipRam.Text = Pct(s.MemPct);
            ChipGpu.Text = gpuKnown ? Pct(lastGpuVal) : "…";
            ChipDisk.Text = Loc.T("Okuma") + "  " + Fmt.Rate(s.DiskRBps) + "\n" + Loc.T("Yazma") + "  " + Fmt.Rate(s.DiskWBps);
            ChipNet.Text = "↓ " + Fmt.NetRate(s.RxBps) + "\n↑ " + Fmt.NetRate(s.TxBps);
            ChipProc.Text = s.Samples.Count.ToString();
            UpdateSelBar();
            UpdateProcCount();
        }

        static string Dots(params string[] parts)
        {
            return string.Join("   •   ", parts.Where(p => !string.IsNullOrEmpty(p) && p != "-"));
        }

        void FillPerfPage(Snapshot s)
        {
            var h = hw;
            var sl = slow;
            UpdateTemps();
            CpuText.Text = Pct(s.Cpu);
            CpuSub.Text = Dots(s.CpuMhz > 0 ? string.Format("{0:0.00} GHz", s.CpuMhz / 1000.0) : null,
                h != null && h.Cores > 0 ? string.Format(Loc.T("{0} çekirdek, {1} mantıksal"), h.Cores, h.Logical) : cores + Loc.T(" mantıksal işlemci"));

            RamText.Text = Pct(s.MemPct) + string.Format("   ({0:0.0} / {1:0.0} GB)", s.MemUsedGb, s.MemTotalGb);
            RamSub.Text = h == null ? "" : Dots(h.RamType, h.RamSpeed, h.RamSlots != "-" ? h.RamSlots + Loc.T(" yuva") : null);

            GpuText.Text = gpuKnown ? Pct(lastGpuVal) : "…";
            GpuSub.Text = Dots(h == null ? null : h.GpuName, sl.GpuMemUsedGb >= 0 ? string.Format(Loc.T("{0:0.0} GB bellek kullanımda"), sl.GpuMemUsedGb) : null);

            DiskText.Text = Fmt.Rate(s.DiskRBps);
            DiskWText.Text = Fmt.Rate(s.DiskWBps);
            DiskSub.Text = Dots(s.Disks != null && s.Disks.Count >= 2 ? string.Format(Loc.T("{0} disk"), s.Disks.Count) : null,       // ayrıntıda her disk ayrı
                sl.DiskActive >= 0 ? Loc.T("Etkin süre") + " " + Pct(sl.DiskActive) : null, Loc.T("İşlemlerin G/Ç'si ") + Fmt.Rate(s.IoBps));

            NetText.Text = Fmt.NetRate(s.RxBps);
            NetUpText.Text = Fmt.NetRate(s.TxBps);
            NetSub.Text = s.NetName == "-" ? Loc.T("Bağlantı yok") : Dots(s.NetName, s.NetIp4);

            SysText.Text = Fmt.Uptime(s.Uptime);
            var sys = new StringBuilder();
            sys.Append(string.Format(Loc.T("İşlem: {0}   •   İş parçacığı: {1}"), s.Samples.Count, s.Threads));
            sys.Append("\nHandles: ").Append(s.Handles.ToString("N0"));
            if (s.BatteryPct >= 0) sys.Append('\n').Append(Loc.T("Pil")).Append(": ").Append(Pct(s.BatteryPct)).Append(Loc.T(s.OnAc ? " (şarjda / prizde)" : " (pilde)"));
            if (h != null && !string.IsNullOrEmpty(h.PcModel)) sys.Append('\n').Append(h.PcModel);
            if (h != null && !string.IsNullOrEmpty(h.OsName)) sys.Append('\n').Append(h.OsName);
            SysSub.Text = sys.ToString();
            UpdateHealth(s);

            Sample topCpu = null, topMem = null;
            foreach (var a in s.Samples)
            {
                if (topCpu == null || a.Cpu > topCpu.Cpu) topCpu = a;
                if (topMem == null || a.MemMb > topMem.MemMb) topMem = a;
            }
            if (topCpu != null)
                TopText.Text = string.Format(Loc.T("En çok CPU: {0} ({1})      En çok RAM: {2} ({3:0} MB)      •  Ayrıntı için karta tıkla, seçenekler için sağ tıkla"),
                    topCpu.Name, Fmt.Pct1(topCpu.Cpu), topMem.Name, topMem.MemMb);
        }
    }
}
