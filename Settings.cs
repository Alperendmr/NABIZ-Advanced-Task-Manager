using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace Nabiz
{
    // ===================== AYARLAR (kalıcı) =====================
    // Ayar dosyası: %AppData%\Nabiz\settings.txt ("anahtar=değer" satırları).
    // 4.1: her ayar yalnızca bir kez, aşağıdaki tabloda tanımlanır; yükleme, kaydetme ve "varsayılanlara dön" bu tabloyu
    // kullanır. Eskiden üç ayrı liste vardı ve bazı ayarlar (sıralama, çekirdek görünümü ...) sıfırlamada unutulmuştu.
    public static class AppSettings
    {
        // Görünüm
        public static string Theme = "dark";      // dark / light / system
        public static string Lang = "tr";         // tr / en
        public static string Accent = "";         // boş = temanın kendi rengi, ya da #RRGGBB
        public static int Scale = 100;            // arayüz ölçeği (%)
        public static int FontSize = 12;          // yazı boyutu
        public static string Density = "normal";  // compact / normal / comfy
        public static string Sidebar = "auto";    // auto / wide / narrow
        public static string Radius = "normal";   // sharp / normal / round
        public static string FontFam = "variable";   // variable / segoe / consolas
        public static string CardAlpha = "solid", TextMode = "cleartype";
        public static bool CardBorders = true, CardShadow = false, HoverLift = true, RowHoverFx = true;
        public static bool Zebra = false, Heat = true, GridLines = true, Bits = false;

        // Animasyon ve efektler
        public static int Anim = 2;               // 0 kapalı, 1 az, 2 bol
        public static double AnimSpeed = 1;
        public static string WinFx = "none", Corners = "round", PageFx = "slide";
        public static bool FlowCharts = true, SmoothWheel = true, StartFade = true;

        // Grafikler ve Performans sayfası
        public static int ChartSpan = 60;         // grafik süresi (ölçüm sayısı)
        public static bool ChartFill = true, ChartGradient = true, ChartGrid = true, ChartSmooth = false;
        public static double LineW = 2;
        public static bool ShowTemps = true, ShowCores = false, ShowKernel = false;
        public static int TopN = 8;               // ayrıntı sayfalarındaki "en çok kullanan" satır sayısı

        // İşlemler sayfası
        public static bool Chips = true;          // özet kutucukları
        public static bool TreeDefault = true;
        // Sonradan eklenen, varsayılanda gizli sütunlar: eski ayar dosyasında yoklarsa bir kez gizlenir
        public const string LateCols = "GpuEngine,PowerScore,PowerTrend";
        public const string DefaultHidden = "GpuEngine,PowerScore,PowerTrend,User,Type,Threads,Handles,WinTitle,GpuMemMb,NetSent,NetRecv,NetTotSent,NetTotRecv,ReadMbs,WriteMbs,MemPct,PrivMb,PeakMb,CpuSec,Created,ParentPid,Desc,Company,Version,Arch,Session,Path";
        public static string HiddenCols = DefaultHidden;   // gizli sütunlar (SortMemberPath listesi)
        public static string ColLayout = "";      // sütunların sırası ve genişlikleri
        public static string ColsSeen = "";       // kullanıcının gördüğü sonradan eklenen sütunlar
        public static string GridHidden = "";     // diğer tablolarda gizlenen sütunlar: "HistGrid:2,5;ServiceGrid:4"
        public static string ProcSort = "Name";   // tablonun son sıralaması (kapatıp açınca hatırlanır)
        public static bool ProcSortDesc = false;
        // Seçili işlemi listede takip et. 3.21: varsayılan KAPALI; ayar adı "follow2" oldu ki eski sürümlerden kalan
        // "açık" değeri taşınmasın (takip, listeyi istemeden aşağı çekiyordu).
        public static bool Follow = false;
        public static bool AutoDetails = true;    // satıra tıklayınca ayrıntı açılsın
        public static bool FreezeSort = true;     // ayrıntı açıkken liste yeniden sıralanmasın (açık kutu yer değiştirmesin)
        public static bool ConfirmEnd = false, MinOnUse = false, AskEco = false;
        public static string Rules = "";          // uygulama kuralları: "ad|öncelik|verimlilik|cpu;..."

        // Genel
        public static int Interval = 1000;        // ms
        public static bool Top = false;
        public static string StartPage = "proc";  // açılışta gösterilecek sayfa; "last" = en son açık olan
        public static string LastPage = "proc";
        public static bool HistSave = true;       // uygulama geçmişini diske kaydet
        public static bool UserSys = false;       // Kullanıcılar: Windows hesaplarını ayrı göster
        public static bool TrayIcon = false, MinToTray = false, CloseToTray = false, TrayCpu = false, Hotkey = true, StartMin = false;
        public static bool Alerts = false, AlertTemp = false, AlertDisk = false;
        public static int AlertTh = 90;
        public static bool AlwaysAdmin = false;
        public static string AdminTaskPath = "";  // yönetici görevinin (UAC sorusuz) kurulduğu exe yolu
        public static string WinRect = "";        // pencere konumu ve boyutu: "sol,üst,genişlik,yükseklik,büyük"
        public static string MiniPos = "";        // mini pencerenin konumu: "sol,üst"

        public static bool AnyAlert { get { return Alerts || AlertTemp || AlertDisk; } }

        // ---- Tablo ----
        sealed class Opt
        {
            public string Key;
            public FieldInfo F;
            public object Def;
            public string[] Allowed;             // metin: izin verilen değerler (null = hepsi)
            public double Min = double.MinValue, Max = double.MaxValue;
            public bool Keep;                    // "varsayılanlara dön" bu ayara dokunmaz
        }
        static readonly List<Opt> opts = new List<Opt>(96);
        static readonly Dictionary<string, Opt> byKey = new Dictionary<string, Opt>(96), byField = new Dictionary<string, Opt>(96);

        static Opt Add(string key, string field)
        {
            var f = typeof(AppSettings).GetField(field, BindingFlags.Public | BindingFlags.Static);
            var o = new Opt { Key = key, F = f, Def = f.GetValue(null) };
            opts.Add(o);
            byKey[key] = o;
            byField[field] = o;
            return o;
        }
        static void Str(string key, string field, string allowed = null) { var o = Add(key, field); if (allowed != null) o.Allowed = allowed.Split('|'); }
        static void Num(string key, string field, double min, double max) { var o = Add(key, field); o.Min = min; o.Max = max; }
        static void Flag(string key, string field) { Add(key, field); }
        static void Own(string key, string field) { Add(key, field).Keep = true; }

        static AppSettings()
        {
            Str("theme", nameof(Theme), "dark|light|system");
            Num("interval", nameof(Interval), 250, 10000);
            Flag("top", nameof(Top));
            Own("lang", nameof(Lang)); byKey["lang"].Allowed = new[] { "tr", "en" };
            Str("accent", nameof(Accent));
            Num("scale", nameof(Scale), 80, 160);
            Num("fontsize", nameof(FontSize), 10, 18);
            Str("density", nameof(Density), "compact|normal|comfy");
            Num("anim", nameof(Anim), 0, 2);
            Flag("chips", nameof(Chips));
            Flag("chartfill", nameof(ChartFill));
            Num("chartspan", nameof(ChartSpan), 30, 600);
            Str("startpage", nameof(StartPage), "proc|perf|hist|startup|users|net|svc|set|last");
            Own("lastpage", nameof(LastPage));
            Flag("tree2", nameof(TreeDefault));
            Flag("histsave", nameof(HistSave));
            Str("hiddencols", nameof(HiddenCols));
            Str("collayout", nameof(ColLayout));
            Str("gridhidden", nameof(GridHidden));
            Str("sidebar", nameof(Sidebar), "auto|wide|narrow");
            Str("radius", nameof(Radius), "sharp|normal|round");
            Str("fontfam", nameof(FontFam), "variable|segoe|consolas");
            Flag("zebra", nameof(Zebra));
            Flag("follow2", nameof(Follow));
            Str("procsort", nameof(ProcSort));
            Flag("procsortdesc", nameof(ProcSortDesc));
            Flag("autodetails", nameof(AutoDetails));
            Flag("freezesort", nameof(FreezeSort));
            Flag("heat", nameof(Heat));
            Flag("gridlines", nameof(GridLines));
            Flag("bits", nameof(Bits));
            Num("linew", nameof(LineW), 1, 4);
            Flag("showcores", nameof(ShowCores));
            Str("winfx", nameof(WinFx), "none|mica|acrylic|tabbed");
            Str("corners", nameof(Corners), "round|small|square");
            Str("pagefx", nameof(PageFx), "fade|slide|rise|zoom");
            Num("animspeed", nameof(AnimSpeed), 0.3, 3);
            Flag("cardshadow", nameof(CardShadow));
            Flag("usersys", nameof(UserSys));
            Flag("trayicon", nameof(TrayIcon));
            Flag("mintotray", nameof(MinToTray));
            Flag("closetotray", nameof(CloseToTray));
            Flag("hotkey", nameof(Hotkey));
            Flag("startmin", nameof(StartMin));
            Flag("alerts", nameof(Alerts));
            Num("alertth", nameof(AlertTh), 50, 99);
            Flag("alerttemp", nameof(AlertTemp));
            Flag("alertdisk", nameof(AlertDisk));
            Flag("confirmend", nameof(ConfirmEnd));
            Flag("traycpu", nameof(TrayCpu));
            Flag("showkernel", nameof(ShowKernel));
            Flag("minonuse", nameof(MinOnUse));
            Flag("alwaysadmin", nameof(AlwaysAdmin));
            Flag("askeco", nameof(AskEco));
            Str("rules", nameof(Rules));
            Own("admintask", nameof(AdminTaskPath));
            Own("colsseen", nameof(ColsSeen));
            Own("winrect", nameof(WinRect));
            Own("minipos", nameof(MiniPos));
            Str("cardalpha", nameof(CardAlpha), "solid|soft|glass");
            Str("textmode", nameof(TextMode), "cleartype|gray");
            Flag("cardborders", nameof(CardBorders));
            Flag("rowhover", nameof(RowHoverFx));
            Flag("chartgradient", nameof(ChartGradient));
            Flag("hoverlift", nameof(HoverLift));
            Flag("chartgrid", nameof(ChartGrid));
            Flag("flowcharts", nameof(FlowCharts));
            Flag("temps", nameof(ShowTemps));
            Flag("smoothwheel", nameof(SmoothWheel));
            Flag("chartsmooth", nameof(ChartSmooth));
            Flag("startfade", nameof(StartFade));
            Num("topn", nameof(TopN), 3, 20);
        }

        // Ayarlar sayfası alan adıyla okur / yazar
        public static bool GetFlag(string field) { return (bool)byField[field].F.GetValue(null); }
        public static void SetFlag(string field, bool on) { byField[field].F.SetValue(null, on); }

        // ---- Dosya ----
        static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nabiz"); } }
        public static string FilePath { get { return Path.Combine(Dir, "settings.txt"); } }
        public static string HistPath { get { return Path.Combine(Dir, "history.txt"); } }
        public static string HwPath { get { return Path.Combine(Dir, "hardware.cache"); } }

        static string saved;                       // dosyadaki son içerik (değişmediyse yeniden yazılmaz)

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    Opt o;
                    if (i > 0 && byKey.TryGetValue(line.Substring(0, i).Trim(), out o)) Parse(o, line.Substring(i + 1).Trim());
                }
            }
            catch { }
        }

        // Başka bir dosyadan (yedek) yükler; bu bilgisayara özgü değerlere (dil, pencere konumu ...) dokunmaz
        public static void Import(string[] lines)
        {
            Reset();
            foreach (string line in lines)
            {
                int i = line.IndexOf('=');
                Opt o;
                if (i > 0 && byKey.TryGetValue(line.Substring(0, i).Trim(), out o) && !o.Keep) Parse(o, line.Substring(i + 1).Trim());
            }
        }

        static void Parse(Opt o, string v)
        {
            if (o.Def is bool) { o.F.SetValue(null, v == "1"); return; }
            if (o.Def is string)
            {
                if (o.Allowed == null || Array.IndexOf(o.Allowed, v) >= 0) o.F.SetValue(null, v);
                return;
            }
            double d;
            if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) || d < o.Min || d > o.Max) return;
            o.F.SetValue(null, o.Def is int ? (object)(int)d : d);
        }

        public static void Save()
        {
            var sb = new StringBuilder(4096);
            foreach (var o in opts)
            {
                object v = o.F.GetValue(null);
                sb.Append(o.Key).Append('=').Append(v is bool ? ((bool)v ? "1" : "0") : Convert.ToString(v, CultureInfo.InvariantCulture)).Append("\r\n");
            }
            string t = sb.ToString();
            if (t == saved) return;
            if (WriteSafe(FilePath, t)) saved = t;
        }

        // Dosyayı önce yanına yazar, sonra yerine koyar. 4.1: eskiden doğrudan üzerine yazılıyordu; o anda elektrik kesilir ya
        // da bilgisayar kapanırsa dosya boş / yarım kalıyor, tüm ayarlar (ya da uygulama geçmişi) kayboluyordu.
        public static bool WriteSafe(string path, string text)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                File.Move(tmp, path, true);
                return true;
            }
            catch { return false; }
        }

        public static void Reset()
        {
            foreach (var o in opts) if (!o.Keep) o.F.SetValue(null, o.Def);
        }
    }
}
