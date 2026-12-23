using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace Nabiz
{
    // ---- Bir işlemin yaşamı boyunca değişmeyen bilgileri ve bir önceki ölçümün sayaçları ----
    // 4.1: aynı kimlik numarası (PID) başka bir işleme verilirse kayıt baştan oluşturulur. Eskiden yalnızca sayaçlar
    // sıfırlanıyordu; NABIZ saatlerce tepside kaldıktan sonra yeni bir işlem, eski işlemin adı ve simgesiyle görünebiliyordu.
    public sealed class ProcState
    {
        public const int Hist = 60;                    // ayrıntıdaki mini grafikler: son 60 ölçüm

        public readonly int Pid, ParentPid, Session;
        public readonly long Created;
        public readonly string Name;
        public readonly Sample A, B;                   // iki örnek sırayla kullanılır (biri ekranda gösterilirken diğeri doldurulur)

        public string Path = "", User = "", Arch = "", Desc = "", Company = "", Version = "";
        public ImageSource Icon;
        public bool WinProc;                           // Windows'un kendi işlemi (klasörü / hesabı / adı)
        public bool Ready;                             // ilk ölçümü yapıldı (yol, simge okundu)
        public int Seen;                               // en son hangi ölçümde görüldü

        public long CpuTicks, NetSent, NetRecv;
        public ulong Read, Write;
        public bool Eco;

        public readonly float[] HCpu = new float[Hist], HMem = new float[Hist];
        public int HPos, HCount;

        public HistAcc Acc;                            // uygulama geçmişindeki satırı (her ölçümde adla aranmaz)

        internal ProcState(Native.SysProc p)
        {
            Pid = p.Pid; ParentPid = p.Parent; Session = p.Session; Created = p.Created; Name = p.Name;
            A = new Sample(this); B = new Sample(this);
        }

        public void PushHist(double cpu, double mem)
        {
            HCpu[HPos] = (float)cpu;
            HMem[HPos] = (float)mem;
            HPos = (HPos + 1) % Hist;
            if (HCount < Hist) HCount++;
        }
    }

    // Tek ölçümdeki değerler. Değişmeyen bilgiler P'den okunur.
    // 4.1: her saniye işlem başına yeni nesne ayrılmaz; ProcState'teki iki örnek sırayla yeniden doldurulur.
    public sealed class Sample
    {
        public readonly ProcState P;
        public Sample(ProcState p) { P = p; }

        public int Pid { get { return P.Pid; } }
        public string Name { get { return P.Name; } }
        public string Path { get { return P.Path; } }
        public string User { get { return P.User; } }
        public int ParentPid { get { return P.ParentPid; } }
        public long Created { get { return P.Created; } }
        public ImageSource Icon { get { return P.Icon; } }
        public string Arch { get { return P.Arch; } }
        public string Desc { get { return P.Desc; } }
        public string Company { get { return P.Company; } }
        public string Version { get { return P.Version; } }
        public int Session { get { return P.Session; } }

        public double Cpu, CpuSec, MemMb, PrivMb, PeakMb, IoBps, ReadBps, WriteBps;
        public double NetSent, NetRecv, NetTotSent, NetTotRecv;
        public int Threads, Handles, BasePrio;
        public string Type = "bg", WinTitle = "";
        public IntPtr Hwnd;
        public bool Eco, Hung, Suspended;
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
        ImageSource icon;
        public ImageSource Icon { get { return icon; } set { Set(ref icon, value); } }
        public IntPtr Hwnd { get; set; }
        public bool DetLoaded { get; set; }
        bool showDetails;
        public bool ShowDetails { get { return showDetails; } set { Set(ref showDetails, value); } }
        public void Touch(string name) { Raise(name); }   // canlı sıralamayı yeniden tetiklemek için
        string typeKey = "bg";
        public string TypeKey { get { return typeKey; } set { Set(ref typeKey, value); } }

        // ---- Ölçüm ve ağaç hesabının çalışma alanları (ekrana bağlı değil) ----
        // 4.1: ağaç her kurulduğunda sözlükler, kümeler ve listeler baştan ayrılıyordu; artık değerler satırın kendisinde durur.
        // "...Mark" alanları kaçıncı hesaba ait olduklarını söyler (sıfırlama turu gerekmez).
        public Sample S;                               // son ölçüm
        public int Mark;                               // en son hangi ölçümde görüldü
        public bool Placed;                            // ağaçta en az bir kez yerleştirildi (sıralama beklerken sıra korunur)
        public List<ProcessItem> Kids, VisKids;        // doğrudan alt işlemler / görünen ağaçtaki alt satırlar
        public double Sub;                             // alt ağaç toplamı (sıralama ölçüsü)
        public int SubMark, DoneMark, VisMark, AggMark, ACount;
        public double ACpu, AMem, AIo, ASent, ARecv, AGpu;
        public bool AHung;

        double cpu, memMb, ioMbs, gpu, gpuMem, readMbs, writeMbs, memPct, privMb, peakMb, cpuSec;
        double netSent, netRecv, netTotSent, netTotRecv;
        int threads, handles, treeOrder, childCount, session, statusLevel, prioRank;
        string user = "", status = "Çalışıyor", type = "", winTitle = "", arch = "";
        string desc = "", company = "", version = "", cmd = "", services = "", parentName = "", signature = "";
        bool eco;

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
        // Öncelik: sayısı saklanır (4.1: sütun harf sırasıyla değil, önceliğe göre sıralanır); adı yalnızca ekrana yazılırken bulunur
        public int PrioRank { get { return prioRank; } set { if (Set(ref prioRank, value)) Raise("Priority"); } }
        public string Priority { get { return Loc.T(PrioName(prioRank)); } }
        static string PrioName(int b)
        {
            return b <= 0 ? "" : b <= 4 ? "Düşük" : b <= 6 ? "Normalin altı" : b <= 8 ? "Normal" : b <= 10 ? "Normalin üstü" : b < 16 ? "Yüksek" : "Gerçek zamanlı";
        }
        public string User { get { return user; } set { Set(ref user, value); } }
        public string Status { get { return status; } set { Set(ref status, value); } }
        // Durum sütununun rengi: 0 normal, 1 verimlilik modu, 2 askıda, 3 yanıt vermiyor
        public int StatusLevel { get { return statusLevel; } set { Set(ref statusLevel, value); } }
        public bool Eco { get { return eco; } set { Set(ref eco, value); } }
        public int TreeOrder { get { return treeOrder; } set { Set(ref treeOrder, value); } }
        // Ağacın son kurulumundaki gerçek sıra. TreeOrder (listenin canlı sıralama anahtarı) yalnızca satır GÖRÜNÜRKEN
        // buna eşitlenir; gizli satırın anahtarı değişince WPF onu süzgeci yok sayıp listeye geri ekliyordu (3.21.4).
        public int PendingOrder;

        // Uygulama / Arka plan / Windows işlemi
        public string Type { get { return type; } set { Set(ref type, value); } }
        public string WinTitle { get { return winTitle; } set { if (Set(ref winTitle, value)) RaiseExtra(); } }
        public string Arch { get { return arch; } set { Set(ref arch, value); } }
        public string Desc { get { return desc; } set { if (Set(ref desc, value)) Raise("Title"); } }
        // Ayrıntı başlığı: açıklama yoksa işlem adı (boş başlık kalmasın)
        public string Title { get { return string.IsNullOrWhiteSpace(desc) ? Name : desc; } }
        public string PathText { get { return string.IsNullOrEmpty(Path) ? Loc.T("— (korumalı işlem, yol okunamadı)") : Path; } }
        public string Company { get { return company; } set { Set(ref company, value); } }
        public string Version { get { return version; } set { Set(ref version, value); } }

        // Satır ayrıntısı için (seçilince tembel yüklenir)
        public string Cmd { get { return cmd; } set { Set(ref cmd, value); } }
        public string Services { get { return services; } set { if (Set(ref services, value)) RaiseExtra(); } }
        // Ayrıntının son satırı: hizmet barındıran işlemde hizmetleri, diğerlerinde pencere başlığı
        bool HasServices { get { return services.Length > 1; } }
        public string ExtraLabel { get { return Loc.T(HasServices ? "Hizmetler" : "Pencere başlığı"); } }
        public string ExtraText { get { return HasServices ? services : winTitle.Length > 0 ? winTitle : "—"; } }
        void RaiseExtra() { Raise("ExtraLabel"); Raise("ExtraText"); }
        public string Signature { get { return signature; } set { Set(ref signature, value); } }      // dijital imza (ayrıntı açılınca denetlenir)
        public void RaiseNet() { foreach (var n in netNames) Raise(n); }       // ağ izleme açılınca / kapanınca "—" yazıları yenilenir
        static readonly string[] netNames = { "NetText", "NetSentText", "NetRecvText", "NetTotSentText", "NetTotRecvText" };
        public string ParentName { get { return parentName; } set { if (Set(ref parentName, value)) { Raise("ParentText"); } } }

        // Ağ (ETW; yönetici gerekir). Bayt/sn.
        public double NetSent { get { return netSent; } set { if (Set(ref netSent, value)) { Raise("NetBps"); Raise("NetText"); Raise("NetSentText"); } } }
        public double NetRecv { get { return netRecv; } set { if (Set(ref netRecv, value)) { Raise("NetBps"); Raise("NetText"); Raise("NetRecvText"); } } }
        public double NetTotSent { get { return netTotSent; } set { if (Set(ref netTotSent, value)) { Raise("NetTotSentText"); } } }
        public double NetTotRecv { get { return netTotRecv; } set { if (Set(ref netTotRecv, value)) { Raise("NetTotRecvText"); } } }

        public double NetBps { get { return netSent + netRecv; } }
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
        double power, powerTrend = -1, trendShown = -1;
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
            // 4.1: ortalama her ölçümde ilerler, yalnızca bildirim eşiğe bağlıdır. Eskiden küçük adımlar hiç yazılmadığı için
            // sakinleşen bir uygulamanın eğilimi "Çok düşük"e inemeyip bir değerde takılı kalıyordu.
            powerTrend = t;
            if (Math.Abs(t - trendShown) > 0.01) { trendShown = t; Raise("PowerTrend"); }
            string a = PowerLevel(score), b = PowerLevel(t);
            if (a != powerText) { powerText = a; Raise("PowerText"); }
            if (b != powerTrendText) { powerTrendText = b; Raise("PowerTrendText"); }
        }

        public void LangChanged() { powerText = powerTrendText = ""; Raise("Priority"); Raise("ArrowTip"); Raise("ParentText"); }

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
            get { return ParentPid > 0 ? (parentName.Length > 0 ? parentName : Loc.T("kapanmış")) + " (" + ParentPid + ")" : ""; }
        }

        // ---- Ağaç görünümü ----
        public string Display { get { return Name; } }

        // Yalnızca kodun kullandığı değerler; hiçbir görsel bağlı olmadığı için değişiklik bildirimi de yapılmaz
        public int Depth;
        public bool IsLast;

        public int ChildCount
        {
            get { return childCount; }
            set { if (childCount == value) return; childCount = value; Raise("IsParent"); Raise("ChildBadge"); Raise("ArrowVisible"); Raise("ArrowGlyph"); Raise("ArrowTip"); }
        }

        // ---- Görünen ağaç (süzgeç ve aramaya göre) ----
        // Süzgeçte görünmeyen üst işlemler atlanır: satır, görünen en yakın üst işleme bağlanır.
        // Böylece "Arka plan" seçiliyken boşlukta sarkan çizgiler oluşmaz.
        // Tek sayıda paketlenir (TreeLines çizer): bit 0-5 derinlik, bit 6 "son kardeş", bit 8'den sonrası üst seviyelerin
        // devam eden dikey çizgileri. (4.1: eskiden satır başına bir dizi ve ~10 ayrı görsel öğe vardı.)
        int treeVis;
        public int TreeVis { get { return treeVis; } }
        public void SetVisual(int depth, bool last, int guides)
        {
            int v = Math.Min(depth, 63) | (last ? 64 : 0) | (guides << 8);
            if (v == treeVis) return;
            bool wasChild = IsChild;
            treeVis = v;
            Raise("TreeVis");
            if (wasChild != IsChild) Raise("IsChild");
        }

        // Genişlet / daralt oku (Windows Görev Yöneticisi gibi)
        public static bool TreeMode;
        public ProcessItem TreeParent;
        public bool ExpandInit;                  // varsayılan açık/kapalı durumu bir kez belirlenir
        bool expanded;
        public bool IsExpanded
        {
            get { return expanded; }
            set { if (expanded == value) return; expanded = value; Raise("ArrowGlyph"); Raise("ArrowTip"); }
        }
        public double ArrowSpace { get { return TreeMode ? 20 : 0; } }
        public bool ArrowVisible { get { return TreeMode && childCount > 0; } }
        // Alt işlemi olmayan satırda ok boş kalır ama yeri korunur (adlar hizalı durur)
        public string ArrowGlyph { get { return ArrowVisible ? (expanded ? "▾" : "▸") : ""; } }
        public string ArrowTip { get { return ArrowVisible ? Loc.T(expanded ? "Daralt" : "Genişlet") : null; } }
        public void RaiseTree() { Raise("ArrowSpace"); Raise("ArrowVisible"); Raise("ArrowGlyph"); Raise("ArrowTip"); }
        // Daraltılmış bir grubun içinde kaldığı için gizli (canlı süzgeç bu özelliği izler)
        bool treeHidden;
        public bool TreeHidden { get { return treeHidden; } set { Set(ref treeHidden, value); } }
        public bool IsChild { get { return (treeVis & 63) > 0; } }
        public bool IsParent { get { return childCount > 0; } }
        // Kapalı grupta tüm alt işlemlerin sayısı, açık grupta doğrudan alt işlem sayısı
        int groupCount;
        public int GroupCount { get { return groupCount; } set { if (Set(ref groupCount, value)) Raise("ChildBadge"); } }
        public string ChildBadge { get { return groupCount > 0 ? groupCount.ToString() : childCount > 0 ? childCount.ToString() : ""; } }
    }
}
