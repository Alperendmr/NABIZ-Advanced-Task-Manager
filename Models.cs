using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Win32;

namespace Nabiz
{
    // Değeri değişince arayüzü haberdar eden temel sınıf
    public class Notify : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        // 4.0: bildirim nesneleri özellik adı başına bir kez oluşturulur. Eskiden her değişimde yeni nesne ayrılıyordu
        // (işlem listesinde saniyede binlerce); çöp toplayıcının işi azalır.
        static readonly ConcurrentDictionary<string, PropertyChangedEventArgs> args =
            new ConcurrentDictionary<string, PropertyChangedEventArgs>(StringComparer.Ordinal);

        static PropertyChangedEventArgs Args(string name)
        {
            if (name == null) return new PropertyChangedEventArgs(null);
            PropertyChangedEventArgs a;
            if (args.TryGetValue(name, out a)) return a;
            return args.GetOrAdd(name, n => new PropertyChangedEventArgs(n));
        }

        // Değer gerçekten değiştiyse true döner (bağımlı özellikler yalnızca o zaman bildirilir)
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, Args(name));
            return true;
        }

        protected void Raise(string name)
        {
            PropertyChanged?.Invoke(this, Args(name));
        }
    }

    // ===================== AYARLAR (kalıcı) =====================
    public static class AppSettings
    {
        public static string Theme = "dark";   // dark / light / system
        public static int Interval = 1000;     // ms
        public static bool Top = false;
        public static string Lang = "tr";      // tr / en
        public static string Accent = "";      // boş = temanın kendi rengi, ya da #RRGGBB
        public static int Scale = 100;         // arayüz ölçeği (%)
        public static int FontSize = 12;       // yazı boyutu
        public static string Density = "normal"; // compact / normal / comfy
        public static int Anim = 2;            // 0 kapalı, 1 az, 2 bol
        public static bool Chips = true;       // işlemler sayfasındaki özet kutucukları
        public static bool ChartFill = true;   // grafiklerde alan dolgusu
        public static int ChartSpan = 60;      // grafik süresi (sn)
        public static string StartPage = "proc";
        public static bool TreeDefault = true;
        public static bool HistSave = true;    // uygulama geçmişini diske kaydet
        public static string HiddenCols = DefaultHidden;
        // Sonradan eklenen, varsayılanda gizli sütunlar: eski ayar dosyasında yoklarsa bir kez gizlenir
        public const string LateCols = "GpuEngine,PowerScore,PowerTrend";
        public const string DefaultHidden = "GpuEngine,PowerScore,PowerTrend,User,Type,Threads,Handles,WinTitle,GpuMemMb,NetSent,NetRecv,NetTotSent,NetTotRecv,ReadMbs,WriteMbs,MemPct,PrivMb,PeakMb,CpuSec,Created,ParentPid,Desc,Company,Version,Arch,Session,Path";   // gizli işlem sütunları (SortMemberPath listesi)
        public static string ColsVer = "";
        public static string ColLayout = "";
        public static string GridHidden = "";     // diğer tablolarda gizlenen sütunlar: "HistGrid:2,5;ServiceGrid:4"      // işlem sütunlarının sırası ve genişlikleri
        public static string Sidebar = "auto";    // auto / wide / narrow
        public static string Radius = "normal";   // sharp / normal / round
        public static string FontFam = "variable"; // variable / segoe / consolas
        public static bool Zebra = false;         // satırları şeritli göster
        // Seçili işlemi listede takip et (liste kendiliğinden kayar). 3.21: varsayılan KAPALI; ayar adı "follow2"
        // oldu ki eski sürümlerden kalan "açık" değeri taşınmasın (takip, listeyi istemeden aşağı çekiyordu).
        public static bool Follow = false;
        // İşlemler tablosunun son sıralaması (kapatıp açınca hatırlanır)
        public static string ProcSort = "Name";
        public static bool ProcSortDesc = false;
        public static bool Heat = true, GridLines = true, Bits = false;
        public static double LineW = 2;
        public static bool AutoDetails = true;    // satıra tıklayınca ayrıntı açılsın
        public static bool FreezeSort = true;     // ayrıntı açıkken liste yeniden sıralanmasın (açık kutu yer değiştirmesin)
        public static int TopN = 8;               // ayrıntı sayfalarındaki "en çok kullanan" satır sayısı
        public static bool ShowCores = false;
        // Efektler
        public static string WinFx = "none", Corners = "round", PageFx = "slide";
        public static double AnimSpeed = 1;
        public static bool UserSys = false;
        // Kullanım kolaylığı
        public static bool TrayIcon = false, MinToTray = false, CloseToTray = false, Hotkey = true, StartMin = false, Alerts = false;
        public static int AlertTh = 90;
        public static bool ConfirmEnd = false, TrayCpu = false;
        public static bool ShowKernel = false, MinOnUse = false, AlwaysAdmin = false, AskEco = false;
        public static string AdminTaskPath = "";  // yönetici görevinin (UAC sorusuz) kurulduğu exe yolu
        public static string Rules = "";          // uygulama kuralları: "ad|öncelik|verimlilik;..."
        public static string ColsSeen = "";       // kullanıcının gördüğü sonradan eklenen sütunlar
        public static string WinRect = "";        // pencere konumu ve boyutu: "sol,üst,genişlik,yükseklik,büyük"
        public static string CardAlpha = "solid", TextMode = "cleartype";
        public static bool CardBorders = true, RowHoverFx = true, ChartGradient = true;      // kullanıcılar: Windows hesaplarını ayrı göster
        public static bool FlowCharts = true, SmoothWheel = true;   // 3.23: akıcı grafik / tekerlek
        public static bool ShowTemps = true;                         // 4.0: performans kartlarında sıcaklık
        public static bool CardShadow = false, HoverLift = true, ChartGrid = true, ChartSmooth = false, StartFade = true;     // performans: tüm mantıksal işlemciler kartı

        static string Dir
        {
            get
            {
                return System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nabiz");
            }
        }

        public static string FilePath { get { return System.IO.Path.Combine(Dir, "settings.txt"); } }
        public static string HistPath { get { return System.IO.Path.Combine(Dir, "history.txt"); } }
        public static string HwPath { get { return System.IO.Path.Combine(Dir, "hardware.cache"); } }

        static bool B(string v) { return v == "1"; }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim();
                    string v = line.Substring(i + 1).Trim();
                    int n;
                    switch (k)
                    {
                        case "theme": if (v == "dark" || v == "light" || v == "system") Theme = v; break;
                        case "interval": if (int.TryParse(v, out n) && n >= 250 && n <= 10000) Interval = n; break;
                        case "top": Top = B(v); break;
                        case "lang": if (v == "tr" || v == "en") Lang = v; break;
                        case "accent": Accent = v; break;
                        case "scale": if (int.TryParse(v, out n) && n >= 80 && n <= 160) Scale = n; break;
                        case "fontsize": if (int.TryParse(v, out n) && n >= 10 && n <= 18) FontSize = n; break;
                        case "density": if (v == "compact" || v == "normal" || v == "comfy") Density = v; break;
                        case "anim": if (int.TryParse(v, out n) && n >= 0 && n <= 2) Anim = n; break;
                        case "chips": Chips = B(v); break;
                        case "chartfill": ChartFill = B(v); break;
                        case "chartspan": if (int.TryParse(v, out n) && n >= 30 && n <= 600) ChartSpan = n; break;
                        case "startpage": StartPage = v; break;
                        case "tree2": TreeDefault = B(v); break;
                        case "histsave": HistSave = B(v); break;
                        case "hiddencols": HiddenCols = v; break;
                        case "collayout": ColLayout = v; break;
                        case "gridhidden": GridHidden = v; break;
                        case "sidebar": if (v == "auto" || v == "wide" || v == "narrow") Sidebar = v; break;
                        case "radius": if (v == "sharp" || v == "normal" || v == "round") Radius = v; break;
                        case "fontfam": if (v == "variable" || v == "segoe" || v == "consolas") FontFam = v; break;
                        case "zebra": Zebra = B(v); break;
                        case "follow2": Follow = B(v); break;
                        case "procsort": if (v.Length > 0 && v.Length < 40) ProcSort = v; break;
                        case "procsortdesc": ProcSortDesc = B(v); break;
                        case "autodetails": AutoDetails = B(v); break;
                        case "freezesort": FreezeSort = B(v); break;
                        case "heat": Heat = B(v); break;
                        case "gridlines": GridLines = B(v); break;
                        case "bits": Bits = B(v); break;
                        case "linew": { double lw; if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out lw) && lw >= 1 && lw <= 4) LineW = lw; break; }
                        case "showcores": ShowCores = B(v); break;
                        case "winfx": WinFx = v; break;
                        case "corners": Corners = v; break;
                        case "pagefx": PageFx = v; break;
                        case "animspeed": { double sp; if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sp) && sp >= 0.3 && sp <= 3) AnimSpeed = sp; break; }
                        case "cardshadow": CardShadow = B(v); break;
                        case "usersys": UserSys = B(v); break;
                        case "trayicon": TrayIcon = B(v); break;
                        case "mintotray": MinToTray = B(v); break;
                        case "closetotray": CloseToTray = B(v); break;
                        case "hotkey": Hotkey = B(v); break;
                        case "startmin": StartMin = B(v); break;
                        case "alerts": Alerts = B(v); break;
                        case "confirmend": ConfirmEnd = B(v); break;
                        case "traycpu": TrayCpu = B(v); break;
                        case "showkernel": ShowKernel = B(v); break;
                        case "minonuse": MinOnUse = B(v); break;
                        case "alwaysadmin": AlwaysAdmin = B(v); break;
                        case "askeco": AskEco = B(v); break;
                        case "rules": Rules = v; break;
                        case "admintask": AdminTaskPath = v; break;
                        case "colsseen": ColsSeen = v; break;
                        case "winrect": WinRect = v; break;
                        case "alertth": { int t; if (int.TryParse(v, out t) && t >= 50 && t <= 99) AlertTh = t; break; }
                        case "cardalpha": CardAlpha = v; break;
                        case "textmode": TextMode = v; break;
                        case "cardborders": CardBorders = B(v); break;
                        case "rowhover": RowHoverFx = B(v); break;
                        case "chartgradient": ChartGradient = B(v); break;
                        case "hoverlift": HoverLift = B(v); break;
                        case "chartgrid": ChartGrid = B(v); break;
                        case "flowcharts": FlowCharts = B(v); break;
                        case "temps": ShowTemps = B(v); break;
                        case "smoothwheel": SmoothWheel = B(v); break;
                        case "chartsmooth": ChartSmooth = B(v); break;
                        case "startfade": StartFade = B(v); break;
                        case "topn": if (int.TryParse(v, out n) && n >= 3 && n <= 20) TopN = n; break;
                    }
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                if (!Directory.Exists(Dir)) Directory.CreateDirectory(Dir);
                File.WriteAllLines(FilePath, new[]
                {
                    "theme=" + Theme,
                    "interval=" + Interval,
                    "top=" + (Top ? "1" : "0"),
                    "lang=" + Lang,
                    "accent=" + Accent,
                    "scale=" + Scale,
                    "fontsize=" + FontSize,
                    "density=" + Density,
                    "anim=" + Anim,
                    "chips=" + (Chips ? "1" : "0"),
                    "chartfill=" + (ChartFill ? "1" : "0"),
                    "chartspan=" + ChartSpan,
                    "startpage=" + StartPage,
                    "tree2=" + (TreeDefault ? "1" : "0"),
                    "histsave=" + (HistSave ? "1" : "0"),
                    "hiddencols=" + HiddenCols,
                    "collayout=" + ColLayout,
                    "gridhidden=" + GridHidden,
                    "sidebar=" + Sidebar,
                    "radius=" + Radius,
                    "fontfam=" + FontFam,
                    "zebra=" + (Zebra ? "1" : "0"),
                    "follow2=" + (Follow ? "1" : "0"),
                    "procsort=" + ProcSort,
                    "procsortdesc=" + (ProcSortDesc ? "1" : "0"),
                    "autodetails=" + (AutoDetails ? "1" : "0"),
                    "freezesort=" + (FreezeSort ? "1" : "0"),
                    "heat=" + (Heat ? "1" : "0"),
                    "gridlines=" + (GridLines ? "1" : "0"),
                    "bits=" + (Bits ? "1" : "0"),
                    "linew=" + LineW.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "showcores=" + (ShowCores ? "1" : "0"),
                    "winfx=" + WinFx,
                    "corners=" + Corners,
                    "pagefx=" + PageFx,
                    "animspeed=" + AnimSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "cardshadow=" + (CardShadow ? "1" : "0"),
                    "usersys=" + (UserSys ? "1" : "0"),
                    "trayicon=" + (TrayIcon ? "1" : "0"),
                    "mintotray=" + (MinToTray ? "1" : "0"),
                    "closetotray=" + (CloseToTray ? "1" : "0"),
                    "hotkey=" + (Hotkey ? "1" : "0"),
                    "startmin=" + (StartMin ? "1" : "0"),
                    "alerts=" + (Alerts ? "1" : "0"),
                    "alertth=" + AlertTh,
                    "confirmend=" + (ConfirmEnd ? "1" : "0"),
                    "traycpu=" + (TrayCpu ? "1" : "0"),
                    "showkernel=" + (ShowKernel ? "1" : "0"),
                    "minonuse=" + (MinOnUse ? "1" : "0"),
                    "alwaysadmin=" + (AlwaysAdmin ? "1" : "0"),
                    "askeco=" + (AskEco ? "1" : "0"),
                    "rules=" + Rules,
                    "admintask=" + AdminTaskPath,
                    "colsseen=" + ColsSeen,
                    "winrect=" + WinRect,
                    "cardalpha=" + CardAlpha,
                    "textmode=" + TextMode,
                    "cardborders=" + (CardBorders ? "1" : "0"),
                    "rowhover=" + (RowHoverFx ? "1" : "0"),
                    "chartgradient=" + (ChartGradient ? "1" : "0"),
                    "hoverlift=" + (HoverLift ? "1" : "0"),
                    "chartgrid=" + (ChartGrid ? "1" : "0"),
                    "flowcharts=" + (FlowCharts ? "1" : "0"),
                    "temps=" + (ShowTemps ? "1" : "0"),
                    "smoothwheel=" + (SmoothWheel ? "1" : "0"),
                    "chartsmooth=" + (ChartSmooth ? "1" : "0"),
                    "startfade=" + (StartFade ? "1" : "0"),
                    "topn=" + TopN
                });
            }
            catch { }
        }

        public static void Reset()
        {
            Theme = "dark"; Interval = 1000; Top = false; Accent = ""; Scale = 100; FontSize = 12;
            Density = "normal"; Anim = 2; Chips = true; ChartFill = true; ChartSpan = 60;
            StartPage = "proc"; TreeDefault = true; HistSave = true; HiddenCols = DefaultHidden; ColLayout = ""; GridHidden = "";
            WinFx = "none"; Corners = "round"; PageFx = "slide"; AnimSpeed = 1;
            TrayIcon = false; MinToTray = false; CloseToTray = false; Hotkey = true; StartMin = false; Alerts = false; AlertTh = 90; ConfirmEnd = false; TrayCpu = false; ShowKernel = false; MinOnUse = false; AlwaysAdmin = false; AskEco = false; Rules = "";
            CardAlpha = "solid"; TextMode = "cleartype"; CardBorders = true; RowHoverFx = true; ChartGradient = true;
            CardShadow = false; HoverLift = true; ChartGrid = true; ChartSmooth = false; StartFade = true;
            FlowCharts = true; SmoothWheel = true; ShowTemps = true;
            Sidebar = "auto"; Radius = "normal"; FontFam = "variable"; Zebra = false; Follow = false; AutoDetails = true; FreezeSort = true; TopN = 8; Heat = true; GridLines = true; Bits = false; LineW = 2;
        }
    }

    // Biçimlendirme yardımcıları
    public static class Fmt
    {
        // Bayt/sn (disk ve genel)
        public static string Rate(double b)
        {
            if (b >= 1073741824) return string.Format("{0:0.00} GB/s", b / 1073741824.0);
            if (b >= 1048576) return string.Format("{0:0.0} MB/s", b / 1048576.0);
            if (b >= 1024) return string.Format("{0:0} KB/s", b / 1024.0);
            return string.Format("{0:0} B/s", b);
        }

        // Ağ hızı: ayara göre bayt/sn ya da bit/sn (yalnızca ağ değerlerinde kullanılır; disk etkilenmez)
        public static string NetRate(double b)
        {
            if (!AppSettings.Bits) return Rate(b);
            double bits = b * 8;
            if (bits >= 1e9) return string.Format("{0:0.00} Gbps", bits / 1e9);
            if (bits >= 1e6) return string.Format("{0:0.0} Mbps", bits / 1e6);
            if (bits >= 1e3) return string.Format("{0:0} Kbps", bits / 1e3);
            return string.Format("{0:0} bps", bits);
        }

        public static string Bytes(double b)
        {
            if (b >= 1099511627776.0) return string.Format("{0:0.0} TB", b / 1099511627776.0);
            if (b >= 1073741824.0) return string.Format("{0:0.0} GB", b / 1073741824.0);
            if (b >= 1048576.0) return string.Format("{0:0} MB", b / 1048576.0);
            return string.Format("{0:0} KB", b / 1024.0);
        }

        public static string Uptime(TimeSpan t)
        {
            if (Loc.Lang == "en") return string.Format("{0}d {1}h {2}m", t.Days, t.Hours, t.Minutes);
            return string.Format("{0}g {1}s {2}dk", t.Days, t.Hours, t.Minutes);
        }
    }

    // ===================== İŞLEMLER =====================
    // Tabloda görünen tek bir işlem
    public class ProcessItem : Notify
    {
        public int Pid { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public int ParentPid { get; set; }
        public long Created { get; set; }
        public ImageSource Icon { get; set; }
        public IntPtr Hwnd { get; set; }
        public bool DetLoaded { get; set; }
        bool showDetails;
        public bool ShowDetails { get { return showDetails; } set { Set(ref showDetails, value); } }
        public bool Placed;                       // ağaçta en az bir kez yerleştirildi (sıralama beklerken sıra korunur)
        public void Touch(string name) { Raise(name); }   // canlı sıralamayı yeniden tetiklemek için
        string typeKey = "bg";
        public string TypeKey { get { return typeKey; } set { Set(ref typeKey, value); } }

        double cpu, memMb, ioMbs, gpu, gpuMem, readMbs, writeMbs, memPct, privMb, peakMb, cpuSec;
        double netSent, netRecv, netTotSent, netTotRecv;
        int threads, handles, treeOrder, depth, childCount, session;
        string priority = "", user = "", status = "Çalışıyor", type = "", winTitle = "", arch = "";
        string desc = "", company = "", version = "", cmd = "", services = "", parentName = "";
        bool eco, isLast;

        public double Cpu { get { return cpu; } set { Set(ref cpu, value); } }
        public double MemMb { get { return memMb; } set { Set(ref memMb, value); } }
        public double IoMbs { get { return ioMbs; } set { Set(ref ioMbs, value); } }
        public double ReadMbs { get { return readMbs; } set { Set(ref readMbs, value); } }
        public double WriteMbs { get { return writeMbs; } set { Set(ref writeMbs, value); } }
        public double Gpu { get { return gpu; } set { if (Set(ref gpu, value)) Raise("GpuText"); } }      // 3.21: sütun GpuText'e bağlı; bildirilmezse değer sekme değişene kadar donuk kalıyordu
        public double GpuMemMb { get { return gpuMem; } set { Set(ref gpuMem, value); } }
        public double MemPct { get { return memPct; } set { Set(ref memPct, value); } }
        public double PrivMb { get { return privMb; } set { Set(ref privMb, value); } }
        public double PeakMb { get { return peakMb; } set { Set(ref peakMb, value); } }
        public double CpuSec { get { return cpuSec; } set { if (Set(ref cpuSec, value)) { Raise("CpuTimeText"); } } }
        public int Threads { get { return threads; } set { Set(ref threads, value); } }
        public int Handles { get { return handles; } set { Set(ref handles, value); } }
        public int Session { get { return session; } set { Set(ref session, value); } }
        public string Priority { get { return priority; } set { Set(ref priority, value); } }
        public string User { get { return user; } set { Set(ref user, value); } }
        public string Status { get { return status; } set { Set(ref status, value); } }
        public bool Eco { get { return eco; } set { Set(ref eco, value); } }
        public int TreeOrder { get { return treeOrder; } set { Set(ref treeOrder, value); } }
        // Ağacın son kurulumundaki gerçek sıra. TreeOrder (listenin canlı sıralama anahtarı) yalnızca satır GÖRÜNÜRKEN
        // buna eşitlenir; gizli satırın anahtarı değişince WPF onu süzgeci yok sayıp listeye geri ekliyordu (3.21.4).
        public int PendingOrder;

        // Uygulama / Arka plan / Windows işlemi
        public string Type { get { return type; } set { Set(ref type, value); } }
        public string WinTitle { get { return winTitle; } set { Set(ref winTitle, value); } }
        public string Arch { get { return arch; } set { Set(ref arch, value); } }
        public string Desc { get { return desc; } set { if (Set(ref desc, value)) Raise("Title"); } }
        // Ayrıntı başlığı: açıklama yoksa işlem adı (boş başlık kalmasın)
        public string Title { get { return string.IsNullOrWhiteSpace(desc) ? Name : desc; } }
        public string PathText { get { return string.IsNullOrEmpty(Path) ? Loc.T("— (korumalı işlem, yol okunamadı)") : Path; } }
        public string Company { get { return company; } set { Set(ref company, value); } }
        public string Version { get { return version; } set { Set(ref version, value); } }

        // Satır ayrıntısı için (seçilince tembel yüklenir)
        public string Cmd { get { return cmd; } set { Set(ref cmd, value); } }
        public string Services { get { return services; } set { Set(ref services, value); } }
        public string ParentName { get { return parentName; } set { if (Set(ref parentName, value)) { Raise("ParentText"); } } }

        // Ağ (ETW; yönetici gerekir). Bayt/sn.
        public double NetSent { get { return netSent; } set { if (Set(ref netSent, value)) { Raise("NetBps"); Raise("NetText"); Raise("NetSentText"); } } }
        public double NetRecv { get { return netRecv; } set { if (Set(ref netRecv, value)) { Raise("NetBps"); Raise("NetText"); Raise("NetRecvText"); } } }
        public double NetTotSent { get { return netTotSent; } set { if (Set(ref netTotSent, value)) { Raise("NetTotSentText"); Raise("NetTotal"); } } }
        public double NetTotRecv { get { return netTotRecv; } set { if (Set(ref netTotRecv, value)) { Raise("NetTotRecvText"); Raise("NetTotal"); } } }

        public double NetBps { get { return netSent + netRecv; } }
        public double NetTotal { get { return netTotSent + netTotRecv; } }
        public string NetText { get { return NetMon.Running ? Fmt.NetRate(netSent + netRecv) : "—"; } }
        public string NetSentText { get { return NetMon.Running ? Fmt.NetRate(netSent) : "—"; } }
        public string NetRecvText { get { return NetMon.Running ? Fmt.NetRate(netRecv) : "—"; } }
        public string NetTotSentText { get { return NetMon.Running ? Fmt.Bytes(netTotSent) : "—"; } }
        public string NetTotRecvText { get { return NetMon.Running ? Fmt.Bytes(netTotRecv) : "—"; } }
        public string GpuText { get { return gpu >= 0.05 ? gpu.ToString("0.0") : "0"; } }

        // Görev Yöneticisi'ndeki "GPU motoru" (ör. "GPU 0 - 3D")
        string gpuEngine = "";
        public string GpuEngine { get { return gpuEngine; } set { Set(ref gpuEngine, value ?? ""); } }

        // ---- Güç kullanımı (Görev Yöneticisi'ndeki gibi tahmini) ----
        // Puan: CPU % + GPU % ve disk/ağ etkinliğinin ağırlıklı toplamı. Eğilim: son ~2 dakikanın yumuşatılmış ortalaması.
        double power, powerTrend = -1;
        string powerText = "", powerTrendText = "";
        public double PowerScore { get { return power; } }
        public double PowerTrend { get { return powerTrend < 0 ? 0 : powerTrend; } }
        public string PowerText { get { return powerText; } }
        public string PowerTrendText { get { return powerTrendText; } }

        public void UpdatePower(double dtSec)
        {
            double score = cpu + gpu * 0.7 + ioMbs * 0.6 + (netSent + netRecv) / 1048576.0 * 2.0;
            if (Math.Abs(score - power) > 0.01) { power = score; Raise("PowerScore"); }
            double t = powerTrend < 0 ? score : powerTrend + (score - powerTrend) * Math.Min(1.0, dtSec / 120.0);
            if (Math.Abs(t - powerTrend) > 0.01) { powerTrend = t; Raise("PowerTrend"); }
            string a = PowerLevel(score), b = PowerLevel(t);
            if (a != powerText) { powerText = a; Raise("PowerText"); }
            if (b != powerTrendText) { powerTrendText = b; Raise("PowerTrendText"); }
        }

        public void ResetPowerText() { powerText = powerTrendText = ""; }

        static string PowerLevel(double s)
        {
            return Loc.T(s < 0.3 ? "Çok düşük" : s < 2 ? "Düşük" : s < 8 ? "Orta" : s < 20 ? "Yüksek" : "Çok yüksek");
        }

        public string CpuTimeText
        {
            get
            {
                var t = TimeSpan.FromSeconds(cpuSec);
                return string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds);
            }
        }

        public string StartText
        {
            get
            {
                try { return Created > 0 ? DateTime.FromFileTime(Created).ToString("dd.MM.yyyy HH:mm:ss") : ""; }
                catch { return ""; }
            }
        }

        public string ParentText
        {
            get { return ParentPid > 0 ? (string.IsNullOrEmpty(parentName) ? "" : parentName + " ") + "(" + ParentPid + ")" : ""; }
        }

        // ---- Ağaç görünümü ----
        public string Display { get { return Name; } }

        public int Depth
        {
            get { return depth; }
            set
            {
                if (depth == value) return;
                depth = value;
                Raise("Depth");
            }
        }

        public int ChildCount
        {
            get { return childCount; }
            set { if (childCount == value) return; childCount = value; Raise("ChildCount"); Raise("IsParent"); Raise("ChildBadge"); Raise("ArrowVisible"); Raise("ArrowGlyph"); Raise("ArrowTip"); }
        }

        public bool IsLast
        {
            get { return isLast; }
            set { if (isLast == value) return; isLast = value; Raise("IsLast"); }
        }

        // ---- Görünen ağaç (süzgeç ve aramaya göre) ----
        // Süzgeçte görünmeyen üst işlemler atlanır: satır, görünen en yakın üst işleme bağlanır.
        // Böylece "Arka plan" seçiliyken boşlukta sarkan çizgiler oluşmaz.
        int vdepth; bool vlast; bool[] guides = new bool[0];
        public int VDepth { get { return vdepth; } }
        public bool VLast { get { return vlast; } }
        // Üst seviyelerin dikey çizgileri (true: o seviyede altta başka kardeş var, çizgi devam eder)
        public bool[] Guides { get { return guides; } }
        public void SetVisual(int d, bool last, bool[] g)
        {
            if (g == null) g = new bool[0];
            if (d != vdepth) { vdepth = d; Raise("VDepth"); Raise("IsChild"); }
            if (last != vlast) { vlast = last; Raise("VLast"); }
            bool same = g.Length == guides.Length;
            for (int i = 0; same && i < g.Length; i++) same = g[i] == guides[i];
            if (!same) { guides = g; Raise("Guides"); }
        }

        // Genişlet / daralt oku (Windows Görev Yöneticisi gibi)
        public static bool TreeMode;
        public ProcessItem TreeParent;
        public bool ExpandInit;                  // varsayılan açık/kapalı durumu bir kez belirlenir
        bool expanded;
        public bool IsExpanded
        {
            get { return expanded; }
            set { if (expanded == value) return; expanded = value; Raise("IsExpanded"); Raise("ArrowGlyph"); Raise("ArrowTip"); }
        }
        public double ArrowSpace { get { return TreeMode ? 20 : 0; } }
        public bool ArrowVisible { get { return TreeMode && childCount > 0; } }
        // Alt işlemi olmayan satırda ok boş kalır ama yeri korunur (adlar hizalı durur)
        public string ArrowGlyph { get { return ArrowVisible ? (expanded ? "▾" : "▸") : ""; } }
        public string ArrowTip { get { return ArrowVisible ? Loc.T(expanded ? "Daralt" : "Genişlet") : null; } }
        public void RaiseTree() { Raise("ArrowSpace"); Raise("ArrowVisible"); Raise("ArrowGlyph"); Raise("ArrowTip"); }
        // Üst işlemlerden biri daraltılmışsa satır gizlenir
        public bool HiddenByParent
        {
            get
            {
                int guard = 0;
                for (var p = TreeParent; p != null && guard < 64; p = p.TreeParent, guard++) if (!p.expanded) return true;
                return false;
            }
        }
        // Daraltılmış bir grubun içinde kaldığı için gizli (canlı süzgeç bu özelliği izler)
        bool treeHidden;
        public bool TreeHidden { get { return treeHidden; } set { Set(ref treeHidden, value); } }
        public bool IsChild { get { return vdepth > 0; } }
        public bool IsParent { get { return childCount > 0; } }
        // Kapalı grupta tüm alt işlemlerin sayısı, açık grupta doğrudan alt işlem sayısı
        int groupCount;
        public int GroupCount { get { return groupCount; } set { if (Set(ref groupCount, value)) Raise("ChildBadge"); } }
        public string ChildBadge { get { return groupCount > 0 ? groupCount.ToString() : childCount > 0 ? childCount.ToString() : ""; } }
    }

    // Arka planda toplanan ham ölçüm
    public class Sample
    {
        public int Pid;
        public string Name;
        public string Path;
        public string User;
        public int ParentPid;
        public long Created;
        public ImageSource Icon;
        public double Cpu;
        public double CpuSec;
        public double MemMb;
        public double PrivMb;
        public double PeakMb;
        public double IoBps;
        public double ReadBps;
        public double WriteBps;
        public double NetSent;
        public double NetRecv;
        public double NetTotSent;
        public double NetTotRecv;
        public int Threads;
        public int Handles;
        public int Session;
        public string Priority;
        public bool Eco;
        public string Type;
        public string WinTitle;
        public IntPtr Hwnd;
        public string Arch;
        public string Desc;
        public string Company;
        public string Version;
    }

    // Bir önceki ölçümün hatırlanması (fark hesabı için)
    public class ProcState
    {
        public bool Init;
        public long Created;
        public long CpuTicks;
        public ulong Read;
        public ulong Write;
        public long NetSent;
        public long NetRecv;
        public string Path = "";
        public string User = "";
        public int ParentPid;
        public bool Eco;
        public ImageSource Icon;
        public string Arch = "";
        public string Desc = "";
        public string Company = "";
        public string Version = "";
        public bool InfoDone;
    }

    public class IfPrev
    {
        public long Rx;
        public long Tx;
    }

    public class Snapshot
    {
        public List<Sample> Samples;
        public double Dt = 1;
        public double Cpu;
        public double CpuMhz;
        public double[] CoreCpu;
        public double MemPct;
        public double MemUsedGb;
        public double MemTotalGb;
        public double MemAvailGb;
        public double PageUsedGb;
        public double PageTotalGb;
        public double CacheGb;
        public double PagedPoolMb;
        public double NonPagedPoolMb;
        // Fiziksel disk okuma / yazma (sürücü sayaçları); okunamazsa işlem toplamları
        public double DiskRBps, DiskWBps;
        public double CpuKernel;      // çekirdek (kernel) modunda geçen CPU yüzdesi
        // Bellek bileşimi (GB; okunamazsa -1) ve disk ortalama yanıt süresi (ms)
        public double MemModGb = -1, MemStbGb = -1, MemFreeGb = -1, DiskLatMs = -1;
        public double IoBps;
        public double ReadBps;
        public double WriteBps;
        public double RxBps;
        public double TxBps;
        public double NetSentBps;
        public double NetRecvBps;
        public int Threads;
        public int Handles;
        public int BatteryPct = -1;
        public bool OnAc = true;
        public TimeSpan Uptime;
        public List<string[]> Adapters;       // Ad, Alınan, Gönderilen, Tür, Durum, Hız, IPv4, adresler (gizli)
        public string NetName = "-", NetIp4 = "-", NetIp6 = "-", NetMac = "-", NetSpeed = "-", NetType = "-";
        public List<string[]> Drives;
        public List<DiskStat> Disks;                                 // fiziksel disk başına etkin süre / okuma / yazma
    }

    // Arka planda, yavaş aralıkla toplanan WMI ölçümleri (GPU, disk etkin süresi, sıcaklık)
    // Ayarlar sayfasındaki uygulama kuralı satırı
    public class RuleRow
    {
        public string Name { get; set; }
        public string Text { get; set; }
    }

    public class SlowData
    {
        public double GpuPct = -1;
        public double GpuMemUsedGb = -1;
        public double GpuSharedUsedGb = -1;
        public double DiskActive = -1;
        public double TempC = -1;                                    // ACPI termal bölge (anakart; işlemci çekirdeği değil)
        public double GpuTempC = -1;                                 // ekran kartı sıcaklığı (NVIDIA sürücüsü / Windows ekran sürücüsü)
        public string GpuTempSource = "";                            // "nvml" | "wddm"
        public int GpuFanRpm = -1;
        public List<Temps.GpuTemp> GpuTemps = new List<Temps.GpuTemp>();   // 4.0: her kartın sıcaklığı
        public Dictionary<int, double> DiskTemps = new Dictionary<int, double>();   // 4.0: fiziksel disk numarası → °C
        public string TempSource = "";                               // işlemci kutusu: "zone" (Windows sayacı) | "acpi" (WMI)
        public double GpuVendorMemGb = -1;                           // sürücünün bildirdiği kullanılan ekran belleği
        public string GpuSource = "windows";                         // "nvidia": yük sürücüden okundu
        public long Stamp;                                           // her yeni ölçümde artar
        public Dictionary<int, double> GpuByPid = new Dictionary<int, double>();
        public Dictionary<int, double> GpuMemByPid = new Dictionary<int, double>();   // MB
        public Dictionary<int, string> GpuEngByPid = new Dictionary<int, string>();    // "GPU 0 - 3D"
    }

    // Statik donanım bilgisi (açılışta bir kez okunur)
    public class HwInfo
    {
        public string CpuName = "";
        public string CpuVendor = "-", CpuSocket = "-", CpuFamily = "-", CpuArch = "-", CpuId = "-";
        public double CpuBusMhz, CpuVolt;
        public string CpuFeatures = "-";
        public int Sockets = 1;
        public int Cores;
        public int Logical;
        public double BaseGhz;
        public string Virt = "-";
        public string L1 = "-", L2 = "-", L3 = "-";

        public string RamSpeed = "-", RamType = "-", RamForm = "-", RamSlots = "-", RamModules = "-";
        public double RamInstalledGb;
        public List<string[]> Dimms = new List<string[]>();    // Yuva, Kapasite, Tür, Hız, Üretici, Parça no

        public List<string> Disks = new List<string>();
        public List<string[]> DiskInfo = new List<string[]>();       // [numara, model, kapasite, tür (SSD / HDD / NVMe)]

        public string GpuName = "-", GpuDriver = "-", GpuMode = "-", GpuDriverDate = "-";
        public double GpuVramGb;
        public List<string[]> Gpus = new List<string[]>();      // Ad, Bellek, Sürücü

        public string PcModel = "", OsName = "";
        public string Board = "-", BoardVer = "-", BiosVendor = "-", BiosVersion = "-", BiosDate = "-", BiosMode = "-";
        public string OsVersion = "-", OsArch = "-", OsInstall = "-", MachineName = "-", UserName = "-", SecureBoot = "-";
    }

    // ===================== DETAY SAYFASI SATIRLARI (yerinde güncellenir) =====================
    public class KV : Notify
    {
        string key = "", value = "";
        double w = 172;
        public bool Wide { get; set; }
        public string Key { get { return key; } set { Set(ref key, value); } }
        public string Value { get { return value; } set { Set(ref this.value, value); } }
        public double W { get { return w; } set { Set(ref w, value); } }   // kutucuk genişliği
    }

    // Sütun sayısı değişken, ekran titremesin diye yerinde güncellenen genel satır
    public class Row : Notify
    {
        string[] v;

        public string Key { get; set; }
        ImageSource icon;
        public ImageSource Icon { get { return icon; } set { if (!ReferenceEquals(icon, value)) { icon = value; Raise("Icon"); } } }

        public Row(string[] a) { v = (string[])a.Clone(); }

        public string this[int i] { get { return i >= 0 && i < v.Length ? v[i] : ""; } }

        public bool Same(string[] a)
        {
            if (a.Length != v.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != v[i]) return false;
            return true;
        }

        public void Update(string[] a)
        {
            bool ch = a.Length != v.Length;
            if (!ch)
                for (int i = 0; i < a.Length; i++)
                    if (a[i] != v[i]) { ch = true; break; }
            if (!ch) return;
            v = (string[])a.Clone();
            Raise("Item[]");
        }
    }

    // ===================== DİĞER SAYFALAR =====================
    public class ServiceItem : Notify
    {
        string status = "", startType = "", desc = "";
        int pid;
        public string Name { get; set; }
        // Görünen ad ve açıklama Windows'un dilinde gelir; İngilizce kipte Windows'un İngilizce kaynağı bulunduysa o gösterilir
        string disp = "", dispEn, descEn;
        public string DisplayName
        {
            get { return Loc.Lang == "en" && !string.IsNullOrEmpty(dispEn) ? dispEn : disp; }
            set { if (Set(ref disp, value ?? "")) Raise("DisplayName"); }
        }
        public void SetEnglish(string dn, string ds)
        {
            if (dn == disp) dn = null;
            if (ds == desc) ds = null;
            if (dn == dispEn && ds == descEn) return;
            dispEn = dn; descEn = ds;
            Raise("DisplayName"); Raise("DescText");
        }
        public bool HasEnglish { get { return !string.IsNullOrEmpty(dispEn) || !string.IsNullOrEmpty(descEn); } }
        // Dil değişince görünen metinler yeniden okunur
        public void LangChanged()
        {
            Raise("DisplayName"); Raise("DescText"); Raise("StatusText"); Raise("StartTypeText"); Raise("PidInfo");
            DetLoaded = false;
        }
        public ImageSource Icon { get; set; }
        public string Path { get; set; }
        public string Status { get { return status; } set { if (Set(ref status, value)) { Raise("IsRunning"); Raise("StatusText"); RaiseActions(); } } }
        public string StartType { get { return startType; } set { if (Set(ref startType, value)) { Raise("StartTypeText"); RaiseActions(); } } }
        // 3.21.4: düğmeler hizmetin durumuna göre etkin / soluk (çalışan hizmette "Başlat", duranda "Durdur" tıklanamaz)
        public bool CanStart { get { return status == "Durdu" && startType != "Devre dışı"; } }
        public bool CanStop { get { return status == "Çalışıyor" || status == "Duraklatıldı"; } }
        public bool CanRestart { get { return status == "Çalışıyor"; } }
        void RaiseActions() { Raise("CanStart"); Raise("CanStop"); Raise("CanRestart"); }
        public string Desc { get { return desc; } set { if (Set(ref desc, value)) Raise("DescText"); } }
        public bool IsRunning { get { return status == "Çalışıyor"; } }
        public string StatusText { get { return Loc.T(status); } }
        public string StartTypeText { get { return Loc.T(startType); } }
        public int Pid { get { return pid; } set { if (Set(ref pid, value)) { Raise("PidText"); Raise("PidInfo"); } } }
        public string PidText { get { return pid > 0 ? pid.ToString() : ""; } }

        // ---- Ayrıntı kutusu (tıklanınca, gerektiğinde bir kez yüklenir) ----
        string cmdLine = "…", account = "…", svcType = "…", dependsOn = "…", dependents = "…", procName = "";
        public bool DetLoaded;
        public string CmdLine { get { return cmdLine; } set { Set(ref cmdLine, value); } }
        public string Account { get { return account; } set { Set(ref account, value); } }
        public string SvcType { get { return svcType; } set { Set(ref svcType, value); } }
        public string DependsOn { get { return dependsOn; } set { Set(ref dependsOn, value); } }
        public string Dependents { get { return dependents; } set { Set(ref dependents, value); } }
        public string ProcName { get { return procName; } set { if (Set(ref procName, value)) Raise("PidInfo"); } }
        public string PidInfo { get { return pid > 0 ? pid + (procName.Length > 0 ? "  (" + procName + ")" : "") : "—"; } }
        public string DescText
        {
            get
            {
                string d = Loc.Lang == "en" && !string.IsNullOrEmpty(descEn) ? descEn : desc;
                return string.IsNullOrWhiteSpace(d) ? Loc.T("Açıklama yok") : d;
            }
        }

        // Hizmet Denetimi Yöneticisi'nden okunan ham yapılandırma (varsa ayrıntılar için WMI sorgusu gerekmez)
        public string RawCmd, RawAccount;
        public uint RawType;
        public bool HasRaw;
    }

    public class ConnItem : Notify
    {
        string state = "";
        public string Key { get; set; }
        public string Proto { get; set; }
        public string Local { get; set; }
        public string Remote { get; set; }
        public int Pid { get; set; }
        public string Proc { get; set; }
        public string Path { get; set; }
        public ImageSource Icon { get; set; }
        public string State { get { return state; } set { Set(ref state, value); } }
    }

    public class StartupItem : Notify
    {
        bool enabled = true;
        string impact = "Ölçülmedi";

        public string Key { get; set; }
        public string Name { get; set; }
        public string Command { get; set; }
        public string Source { get; set; }
        public string SourceText { get { return Loc.T(Source); } }      // "Kullanıcı (kayıt defteri)" vb. seçili dilde
        public string Publisher { get; set; }
        public string ExePath { get; set; }
        public ImageSource Icon { get; set; }

        public bool Enabled { get { return enabled; } set { if (Set(ref enabled, value)) { Raise("StatusText"); } } }
        public string StatusText { get { return Loc.T(enabled ? "Etkin" : "Devre dışı"); } }
        public string Impact { get { return impact; } set { if (Set(ref impact, value)) { Raise("ImpactText"); Raise("ImpactLevel"); } } }
        public string ImpactText { get { return Loc.T(impact); } }
        public int ImpactLevel { get { return impact == "Yüksek" ? 3 : impact == "Orta" ? 2 : impact == "Düşük" ? 1 : 0; } }

        public RegistryKey Hive;
        public string ApprovedName;
        public string ApprovedValue;
    }

    public class UserRow : Notify
    {
        int count;
        double cpu, memMb, disk, net;
        string desc = "", top = "";
        public string Name { get; set; }
        public bool IsSys { get; set; }
        public string Glyph { get { return IsSys ? "\uE770" : "\uE77B"; } }     // Windows / kişi simgesi
        public int Session { get; set; }                                     // oturum kimliği (bağlantıyı kes / oturumu kapat)
        public string Desc { get { return desc; } set { Set(ref desc, value); } }
        public string Top { get { return top; } set { Set(ref top, value); } }
        public int Count { get { return count; } set { Set(ref count, value); } }
        public double Cpu { get { return cpu; } set { Set(ref cpu, value); } }
        public double MemMb { get { return memMb; } set { if (Set(ref memMb, value)) Raise("MemText"); } }
        public double DiskBps { get { return disk; } set { if (Set(ref disk, value)) Raise("DiskText"); } }
        public double NetBps { get { return net; } set { if (Set(ref net, value)) Raise("NetText"); } }
        public string MemText { get { return memMb >= 1024 ? string.Format("{0:0.00} GB", memMb / 1024) : string.Format("{0:0} MB", memMb); } }
        public string DiskText { get { return Fmt.Rate(disk); } }
        public string NetText { get { return Fmt.NetRate(net); } }
    }

    // "Geçmiş" sayfası: işlem adına göre birikmiş kullanım (isteğe bağlı olarak diske kaydedilir)
    public class HistAcc
    {
        public double CpuSec;
        public double ReadMb;
        public double WriteMb;
        public double NetSentMb;
        public double NetRecvMb;
        public double PeakMemMb;
        public int Running;
        public string Path = "";
        public long FirstSeen;      // UTC ticks
        public long LastSeen;
        public long NetSentBase;    // ETW toplamları işlem bitince kaybolur; farklar işlem başına izlenir
    }

    public class HistItem : Notify
    {
        double cpuSec, readMb, writeMb, sentMb, recvMb, peakMem;
        int running;
        string last = "";
        public string Name { get; set; }
        public string Path { get; set; }
        public ImageSource Icon { get; set; }
        public double CpuSec { get { return cpuSec; } set { Set(ref cpuSec, value); } }
        public double ReadMb { get { return readMb; } set { if (Set(ref readMb, value)) { Raise("DiskMb"); } } }
        public double WriteMb { get { return writeMb; } set { if (Set(ref writeMb, value)) { Raise("DiskMb"); } } }
        public double DiskMb { get { return readMb + writeMb; } }
        public double SentMb { get { return sentMb; } set { if (Set(ref sentMb, value)) { Raise("NetMb"); } } }
        public double RecvMb { get { return recvMb; } set { if (Set(ref recvMb, value)) { Raise("NetMb"); } } }
        public double NetMb { get { return sentMb + recvMb; } }
        public double PeakMem { get { return peakMem; } set { Set(ref peakMem, value); } }
        public int Running { get { return running; } set { if (Set(ref running, value)) { Raise("State"); Raise("IsRunning"); } } }
        public bool IsRunning { get { return running > 0; } }
        public string State { get { return Loc.T(running > 0 ? "Çalışıyor" : "Çalışmıyor"); } }
        public string Last { get { return last; } set { Set(ref last, value); } }
    }
}
