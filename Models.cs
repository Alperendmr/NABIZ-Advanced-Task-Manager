using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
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

    // Biçimlendirme yardımcıları
    public static class Fmt
    {
        // Yüzde: Türkçede "%12", İngilizcede "12%" yazılır. 0-100 arası metinler bir kez üretilir (saniyede onlarca kez yazılıyor)
        static readonly string[] pctTr = new string[101], pctEn = new string[101];
        public static string Pct(double v)
        {
            bool en = Loc.Lang == "en";
            int i = (int)Math.Round(double.IsNaN(v) ? 0 : v, MidpointRounding.AwayFromZero);
            if (i < 0 || i > 100) return en ? i + "%" : "%" + i;
            var a = en ? pctEn : pctTr;
            return a[i] ?? (a[i] = en ? i + "%" : "%" + i);
        }

        // Ondalıklı yüzde: "%3,4" / "3.4%"
        public static string Pct1(double v)
        {
            string t = v.ToString("0.0");
            return Loc.Lang == "en" ? t + "%" : "%" + t;
        }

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

        // Süre: "4,2 sn", "3 dk 12 sn", "2 sa 5 dk"
        public static string Span(double sec)
        {
            if (sec < 60) return sec.ToString(sec >= 0.05 && sec < 10 ? "0.0" : "0") + " " + Loc.T("sn");
            var t = TimeSpan.FromSeconds(sec);
            if (t.TotalMinutes < 60) return (int)t.TotalMinutes + " " + Loc.T("dk") + " " + t.Seconds + " " + Loc.T("sn");
            return (int)t.TotalHours + " " + Loc.T("sa") + " " + t.Minutes + " " + Loc.T("dk");
        }

        public static string Uptime(TimeSpan t)
        {
            if (Loc.Lang == "en") return string.Format("{0}d {1}h {2}m", t.Days, t.Hours, t.Minutes);
            return string.Format("{0}g {1}s {2}dk", t.Days, t.Hours, t.Minutes);
        }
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
        public List<GpuCard> Gpus = new List<GpuCard>();             // her kartın sıcaklığı, saati, gücü, motorları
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
        string publisher = "";
        public string Publisher { get { return publisher; } set { if (Set(ref publisher, value ?? "")) Raise("PublisherText"); } }
        public string PublisherText { get { return publisher.Length > 0 ? publisher : "—"; } }
        public bool IsMicrosoft { get { return publisher.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0; } }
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
        public string StoreKey;                 // Mağaza uygulaması: durumunun tutulduğu kayıt anahtarı (HKCU)
        public int StoreState;                  // 0 kapalı, 1 kullanıcı kapattı, 2 açık, 3 / 4 ilkeyle kapalı / açık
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
        public string Name;
        public ImageSource Icon;
        public int Mark;            // en son hangi ölçümde görüldü
        public double MemNow;       // o ölçümde aynı adlı işlemlerin toplam belleği
        public bool Gone;           // listeden kaldırıldı (işlemlerin tuttuğu başvuru geçersiz)
    }

    // İşlem günlüğü satırı: hangi program ne zaman açıldı / kapandı
    public class LogItem
    {
        public DateTime Time { get; set; }
        public bool Start { get; set; }
        public string Name { get; set; }
        public int Pid { get; set; }
        public string Path { get; set; }
        public string User { get; set; }
        public string Parent { get; set; }
        public ImageSource Icon { get; set; }
        public double Sec { get; set; }                  // açık kaldığı süre (yalnızca kapananlarda; bilinmiyorsa -1)
        public string TimeText { get { return Time.Date == DateTime.Today ? Time.ToString("HH:mm:ss") : Time.ToString("dd.MM HH:mm:ss"); } }
        public string KindText { get { return Loc.T(Start ? "Başladı" : "Kapandı"); } }
        public string DurText
        {
            get
            {
                return Start || Sec < 0 ? "" : Fmt.Span(Sec);
            }
        }
    }

    public class HistItem : Notify
    {
        double cpuSec, readMb, writeMb, sentMb, recvMb, peakMem;
        int running;
        string last = "";
        public string Name { get; set; }
        public string Path { get; set; }
        public ImageSource Icon { get; set; }
        public double CpuSec { get { return cpuSec; } set { if (Set(ref cpuSec, value)) Raise("CpuText"); } }
        public double ReadMb { get { return readMb; } set { if (Set(ref readMb, value)) Raise("ReadText"); } }
        public double WriteMb { get { return writeMb; } set { if (Set(ref writeMb, value)) Raise("WriteText"); } }
        public double SentMb { get { return sentMb; } set { if (Set(ref sentMb, value)) Raise("SentText"); } }
        public double RecvMb { get { return recvMb; } set { if (Set(ref recvMb, value)) Raise("RecvText"); } }
        public double PeakMem { get { return peakMem; } set { if (Set(ref peakMem, value)) Raise("PeakText"); } }
        public int Running { get { return running; } set { if (Set(ref running, value)) { Raise("State"); Raise("IsRunning"); } } }
        public bool IsRunning { get { return running > 0; } }
        // 4.1: değerler birimiyle yazılır ("1,4 GB"); başlıklar kısaldığı için tablo pencereye sığar
        public string CpuText { get { return Fmt.Span(cpuSec); } }
        public string ReadText { get { return Size(readMb); } }
        public string WriteText { get { return Size(writeMb); } }
        public string SentText { get { return Size(sentMb); } }
        public string RecvText { get { return Size(recvMb); } }
        public string PeakText { get { return Size(peakMem); } }
        static string Size(double mb) { return mb < 0.05 ? "0" : mb < 10 ? mb.ToString("0.0") + " MB" : Fmt.Bytes(mb * 1048576.0); }
        public string State { get { return Loc.T(running > 0 ? "Çalışıyor" : "Çalışmıyor") + (running > 1 ? " (" + running + ")" : ""); } }
        public string Last { get { return last; } set { Set(ref last, value); } }
        // "Son görülme" sütununun sıralaması (4.1: tarih yazısına göre değil, zamana göre; çalışanlar en yeni sayılır).
        // Çalışmayan ve değeri değişmeyen satırın yeniden hesaplanmaması için de kullanılır.
        long seenAt;
        public long SeenAt { get { return seenAt; } set { Set(ref seenAt, value); } }
        public void LangChanged() { Raise("CpuText"); Raise("State"); }
    }
}
