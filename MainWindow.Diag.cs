using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Microsoft.Win32;
namespace Nabiz
{
    // Hızlı tanı: "bilgisayarım neden yavaş?" (4.1)
    // Zaten ölçülen değerlerin son ~30 saniyelik ortalaması ve birkaç Windows ayarı denetlenir; bulunanlar önem sırasına göre,
    // sade cümlelerle ve ilgili sayfaya götüren düğmeyle listelenir. Hiçbir şey kendiliğinden değiştirilmez.
    public partial class MainWindow
    {
        sealed class Finding
        {
            public int Level;                   // 0 iyi, 1 bilgi, 2 dikkat, 3 sorun
            public string Title, Text, ActText;
            public Action Act;
        }

        // Son ölçümlerin disk etkin süresi (grafikte yalnızca MB/s tutuluyor)
        readonly double[] actRing = new double[30];
        int actPos, actCount;
        void PushActive(double v)
        {
            if (v < 0) return;
            actRing[actPos] = v;
            actPos = (actPos + 1) % actRing.Length;
            if (actCount < actRing.Length) actCount++;
        }

        static double Avg(IList<double> l, int last)
        {
            int n = Math.Min(last, l.Count);
            if (n == 0) return 0;
            double t = 0;
            for (int i = l.Count - n; i < l.Count; i++) t += l[i];
            return t / n;
        }

        double AvgActive()
        {
            double t = 0;
            for (int i = 0; i < actCount; i++) t += actRing[i];
            return actCount == 0 ? 0 : t / actCount;
        }

        // Ada göre toplanmış, son ~30 ölçümün ortalaması: "chrome %34, MsMpEng %12"
        List<KeyValuePair<string, double>> TopApps(bool mem, int n)
        {
            var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items)
            {
                if (it.S == null || it.Pid <= 4 && !mem) continue;
                double v = 0;
                var p = it.S.P;
                if (mem) v = it.S.MemMb;
                else
                {
                    int c = Math.Min(30, p.HCount);
                    for (int i = 1; i <= c; i++) v += p.HCpu[(p.HPos - i + ProcState.Hist) % ProcState.Hist];
                    v = c == 0 ? 0 : v / c;
                }
                double cur;
                d.TryGetValue(it.Name, out cur);
                d[it.Name] = cur + v;
            }
            return d.OrderByDescending(k => k.Value).Take(n).ToList();
        }

        // Yoğun çalıştığında kullanıcıyı şaşırtan Windows işlemleri ve ne yaptıkları
        static readonly Dictionary<string, string> knownBusy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MsMpEng"] = "Windows Güvenlik (virüs taraması) çalışıyor. Tarama bitince kendiliğinden durur.",
            ["TiWorker"] = "Windows güncellemesi kuruluyor. Bitmesini beklemek yeterli.",
            ["TrustedInstaller"] = "Windows güncellemesi kuruluyor. Bitmesini beklemek yeterli.",
            ["SearchIndexer"] = "Windows arama dizini oluşturuluyor. İlk günlerde ve çok dosya kopyalayınca olur, sonra durur.",
            ["CompatTelRunner"] = "Windows uyumluluk (telemetri) taraması çalışıyor. Kısa sürede biter.",
            ["OneDrive"] = "OneDrive dosyaları eşitliyor. Bitince yavaşlama geçer.",
            ["wuauclt"] = "Windows güncellemeleri denetleniyor / indiriliyor.",
            ["NGen"] = ".NET bileşenleri hazırlanıyor. Kısa sürede biter.",
            ["mscorsvw"] = ".NET bileşenleri hazırlanıyor. Kısa sürede biter."
        };

        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

        static Guid PowerPlan()
        {
            try
            {
                IntPtr p;
                if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0 || p == IntPtr.Zero) return Guid.Empty;
                try { return Marshal.PtrToStructure<Guid>(p); } finally { LocalFree(p); }
            }
            catch { return Guid.Empty; }
        }

        static bool RebootPending()
        {
            foreach (string k in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
                                         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending" })
                try { using (var r = Registry.LocalMachine.OpenSubKey(k)) if (r != null) return true; } catch { }
            return false;
        }

        // Ölçülen değerlerden çıkan bulgular (hemen hazır; arayüz iş parçacığında)
        List<Finding> LiveFindings(Snapshot s, SlowData sl)
        {
            var res = new List<Finding>();
            Action<int, string, string, string, Action> add = (lv, t, x, at, act) => res.Add(new Finding { Level = lv, Title = t, Text = x, ActText = at, Act = act });
            Action showProc = () => { GoPage("proc"); ApplySort("Cpu", ListSortDirection.Descending); };
            Action showMem = () => { GoPage("proc"); ApplySort("MemMb", ListSortDirection.Descending); };

            // İşlemci
            double cpu = Avg(CpuChart.Values, 30);
            var top = TopApps(false, 3);
            string who = string.Join(", ", top.Where(k => k.Value >= 1).Select(k => k.Key + " " + Pct(k.Value)));
            if (cpu >= 60) add(cpu >= 85 ? 3 : 2, string.Format(Loc.T("İşlemci yoğun: son 30 saniyede ortalama {0}"), Pct(cpu)),
                (who.Length > 0 ? Loc.T("En çok kullananlar: ") + who + ". " : "") + Loc.T("Kullanmadığın programı kapatmak ya da sağ tıklayıp CPU kullanımını sınırlamak rahatlatır."), "İşlemleri göster", showProc);
            else add(0, Loc.T("İşlemci") + ": " + Pct(cpu), null, null, null);
            foreach (var k in top)
            {
                string why;
                if (k.Value >= 8 && knownBusy.TryGetValue(k.Key, out why)) add(1, k.Key + " " + Pct(k.Value), Loc.T(why), null, null);
            }
            var h = hw;
            if (h != null && h.BaseGhz > 0 && s.CpuMhz > 0 && cpu >= 50 && s.CpuMhz < h.BaseGhz * 1000 * 0.7)
                add(2, string.Format(Loc.T("İşlemci yavaşlatılmış: {0:0.0} GHz (taban hızı {1:0.0} GHz)"), s.CpuMhz / 1000, h.BaseGhz),
                    Loc.T("Yük altındayken taban hızının altına inmesi genelde ısınmadan ya da güç ayarından olur. Fanı ve soğutucuyu, dizüstünde şarj aletini kontrol et."), null, null);

            // Bellek
            double commit = s.PageTotalGb > 0 ? s.PageUsedGb * 100 / s.PageTotalGb : 0;
            string memWho = string.Join(", ", TopApps(true, 3).Select(k => k.Key + " " + Fmt.Bytes(k.Value * 1048576.0)));
            if (s.MemPct >= 80) add(s.MemPct >= 90 ? 3 : 2, string.Format(Loc.T("Bellek dolu: {0} ({1:0.0} / {2:0.0} GB)"), Pct(s.MemPct), s.MemUsedGb, s.MemTotalGb),
                Loc.T("En çok kullananlar: ") + memWho + ". " + Loc.T("Bellek dolunca Windows diske taşır ve her şey yavaşlar; büyük programları / sekmeleri kapat."), "İşlemleri göster", showMem);
            else add(0, Loc.T("Bellek") + ": " + Pct(s.MemPct), null, null, null);
            if (commit >= 92) add(3, Loc.T("Sanal bellek (taahhüt) dolmak üzere: ") + Pct(commit),
                Loc.T("Dolarsa programlar \"bellek yetersiz\" diyerek kapanabilir. Program kapat ya da disk belleği dosyasını büyüt."), "İşlemleri göster", showMem);

            // Disk
            double act = AvgActive();
            if (act >= 70)
            {
                Sample io = null;
                foreach (var x in s.Samples) if (io == null || x.IoBps > io.IoBps) io = x;
                add(act >= 85 ? 3 : 2, string.Format(Loc.T("Disk sürekli meşgul: etkin süre ortalama {0}"), Pct(act)),
                    (io != null && io.IoBps > 102400 ? Loc.T("Şu an en çok kullanan: ") + io.Name + " (" + Fmt.Rate(io.IoBps) + "). " : "") + Loc.T("Kopyalama, güncelleme ya da tarama bitince geçer; geçmiyorsa disk ayrıntısından hangi programın kullandığına bak."),
                    "Disk ayrıntısı", () => OpenDetail("disk"));
            }
            else add(0, Loc.T("Disk etkin süresi") + ": " + Pct(act), null, null, null);

            // Sıcaklık
            string hot = null;
            int hl = 0;
            Action<string, string, double> heat = (kind, name, c) =>
            {
                int lv = Temps.Level(kind, c);
                if (lv == 0) return;
                hl = Math.Max(hl, lv);
                hot = (hot == null ? "" : hot + ", ") + name + " " + TempText(c);
            };
            heat("gpu", Loc.T("ekran kartı"), sl.GpuTempC);
            if (sl.DiskTemps != null) foreach (var kv in sl.DiskTemps) heat("disk", DiskTempLabel(kv.Key), kv.Value);
            heat("cpu", Loc.T("termal bölge"), sl.TempC);
            if (hot != null) add(hl == 2 ? 3 : 1, Loc.T(hl == 2 ? "Donanım çok sıcak: " : "Donanım ılık: ") + hot,
                Loc.T(hl == 2 ? "Isınan parça kendini korumak için yavaşlar. Hava akışını, toz durumunu ve fanları kontrol et." : "Yük altında normaldir; sürekli böyleyse hava akışını kontrol et."), "Performans", () => GoPage("perf"));
            else if (sl.GpuTempC > 0 || sl.TempC > 0 || (sl.DiskTemps != null && sl.DiskTemps.Count > 0)) add(0, Loc.T("Sıcaklıklar normal"), null, null, null);

            // Yanıt vermeyenler
            var hung = items.Where(i => i.S != null && i.S.Hung && !IsSuspended(i)).ToList();
            if (hung.Count > 0)
            {
                var first = hung[0];
                add(3, Loc.T("Yanıt vermeyen program: ") + string.Join(", ", hung.Select(i => i.Name).Distinct().Take(4)),
                    Loc.T("Birkaç saniye bekle; düzelmezse sonlandırabilirsin (kaydedilmemiş veriler kaybolur)."), "Göster", () => RevealProc(first.Pid));
            }
            else add(0, Loc.T("Yanıt vermeyen program yok"), null, null, null);

            // Ekran kartı
            if (gpuKnown)
            {
                double gpu = Avg(GpuChart.Values, 30);
                if (gpu >= 90) add(1, string.Format(Loc.T("Ekran kartı tam yükte: ortalama {0}"), Pct(gpu)), Loc.T("Oyun, video işleme ya da yapay zekâ kullanırken normaldir. Masaüstünde böyleyse hangi programın kullandığına bak."), "GPU ayrıntısı", () => OpenDetail("gpu"));
                else add(0, Loc.T("Ekran kartı") + ": " + Pct(gpu), null, null, null);
            }

            // Açık kalma süresi
            if (s.Uptime.TotalDays >= 7) add(s.Uptime.TotalDays >= 14 ? 2 : 1, string.Format(Loc.T("Bilgisayar {0} gündür yeniden başlatılmadı"), (int)s.Uptime.TotalDays),
                Loc.T("\"Yeniden başlat\" belleği ve sürücüleri tazeler. \"Bilgisayarı kapat\" hızlı başlatma açıkken aynı işi görmez."), null, null);
            return res;
        }

        // Windows ayarları, sürücüler, başlangıç programları (arka planda)
        List<Finding> SystemFindings()
        {
            var res = new List<Finding>();
            var low = LowDrives();
            foreach (var d in low)
                res.Add(new Finding { Level = d.Item3 < 4 ? 3 : 2, Title = string.Format(Loc.T("{0} sürücüsü dolmak üzere"), d.Item1) + ": " + Fmt.Bytes(d.Item2) + " " + Loc.T("boş") + " (" + Pct(d.Item3) + ")",
                    Text = Loc.T("Boş alan azalınca Windows güncellenemez ve SSD'ler yavaşlar. Disk Temizleme ya da Depolama ayarlarından yer aç."), ActText = "Depolama ayarları",
                    Act = () => { try { Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true }); } catch { } } });
            if (low.Count == 0) res.Add(new Finding { Title = Loc.T("Sürücülerde yeterli boş alan var") });

            int on = 0;
            try { on = ReadStartup().Count(x => x.Enabled); } catch { }
            if (on >= 8) res.Add(new Finding { Level = on >= 15 ? 2 : 1, Title = string.Format(Loc.T("Windows ile birlikte {0} program açılıyor"), on),
                Text = Loc.T("Her biri açılışı uzatır ve bellek kullanır. İhtiyacın olmayanları kapatabilirsin; programlar silinmez, yalnızca kendiliğinden açılmaz."), ActText = "Başlangıç uygulamaları", Act = () => GoPage("startup") });
            else res.Add(new Finding { Title = string.Format(Loc.T("Başlangıçta {0} program açılıyor"), on) });

            if (RebootPending()) res.Add(new Finding { Level = 2, Title = Loc.T("Windows güncellemesi yeniden başlatma bekliyor"), Text = Loc.T("Yeniden başlatana kadar güncelleme yarım kalır, arka planda işlemci ve disk kullanabilir.") });

            Native.SYSTEM_POWER_STATUS ps;
            bool saver = Native.GetSystemPowerStatus(out ps) && ps.SystemStatusFlag == 1;
            if (saver || PowerPlan() == new Guid("a1841308-3541-4fab-bc81-f71556f20b4a"))
                res.Add(new Finding { Level = 2, Title = Loc.T(saver ? "Pil / enerji tasarrufu açık" : "Güç planı: Güç tasarrufu"), Text = Loc.T("İşlemci bilerek yavaş çalıştırılıyor. Hız gerektiğinde Dengeli ya da Yüksek performans planına geç."), ActText = "Güç ayarları",
                    Act = () => { try { Process.Start(new ProcessStartInfo("ms-settings:powersleep") { UseShellExecute = true }); } catch { } } });
            else res.Add(new Finding { Title = Loc.T("Güç planı işlemciyi yavaşlatmıyor") });
            return res;
        }

        // ---- Sayfa ----
        bool diagBusy;

        void Diag_Click(object sender, RoutedEventArgs e) { OpenDiag(); }
        void Health_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; OpenDiag(); }     // SİSTEM kartındaki durum satırı

        async void OpenDiag()
        {
            if (page != "perf") GoPage("perf");
            detailKind = null;
            needDrives = false;
            if (PageDiag.Visibility != Visibility.Visible) ShowPage(PageDiag);
            await RunDiag();
        }

        async void DiagAgain_Click(object sender, RoutedEventArgs e) { await RunDiag(); }

        void DiagBack_Click(object sender, RoutedEventArgs e)
        {
            if (lastSnap != null) FillPerfPage(lastSnap);
            ShowPage(PagePerf);
        }

        async Task RunDiag()
        {
            var s = lastSnap;
            if (diagBusy || s == null) return;
            diagBusy = true;
            try
            {
                DiagList.Children.Clear();
                DiagOk.Children.Clear();
                DiagHead("Accent", "…", Loc.T("İnceleniyor…"), "");
                var list = LiveFindings(s, slow);
                list.AddRange(await Task.Run(() => SystemFindings()));
                ShowFindings(list);
            }
            catch (Exception ex) { DiagHead("hAmber", "!", Loc.T("İnceleme tamamlanamadı"), ex.Message); }
            finally { diagBusy = false; }
        }

        void DiagHead(string color, string mark, string title, string sub)
        {
            DiagMark.Text = mark;
            DiagMark.SetResourceReference(TextBlock.ForegroundProperty, color);
            DiagRing.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, color);
            DiagTitle.Text = title;
            DiagSub.Text = sub;
        }

        static string LevelColor(int lv) { return lv == 3 ? "hRed" : lv == 2 ? "hAmber" : lv == 1 ? "Accent" : "hGreen"; }

        void ShowFindings(List<Finding> list)
        {
            var bad = list.Where(f => f.Level > 0).OrderByDescending(f => f.Level).ToList();
            int worst = bad.Count == 0 ? 0 : bad[0].Level, serious = bad.Count(f => f.Level >= 2);
            if (serious == 0) DiagHead("hGreen", "✔", Loc.T("Belirgin bir sorun görünmüyor"), Loc.T(bad.Count == 0 ? "Son 30 saniyelik değerler ve Windows ayarları normal." : "Aşağıdakiler yalnızca bilgi amaçlı."));
            else DiagHead(LevelColor(worst), "!", string.Format(Loc.T(serious == 1 ? "{0} konu dikkat istiyor" : "{0} konu dikkat istiyor "), serious).TrimEnd(), Loc.T("En önemlisi en üstte. Hiçbir şey kendiliğinden değiştirilmez."));
            DiagList.Children.Clear();
            int k = 0;
            foreach (var f in bad)
            {
                var card = new Border { Padding = new Thickness(18, 13, 14, 14), Margin = new Thickness(6, 0, 6, 10), BorderThickness = new Thickness(4, 0, 0, 0), CornerRadius = new CornerRadius(12) };
                card.SetResourceReference(Border.BackgroundProperty, "CardBg");
                card.SetResourceReference(Border.BorderBrushProperty, LevelColor(f.Level));
                var d = new DockPanel();
                if (f.Act != null)
                {
                    var act = f.Act;
                    var b = Dlg.Btn(Loc.T(f.ActText) + "  →", null, (x, y) => act());
                    b.Margin = new Thickness(16, 0, 0, 0);
                    b.VerticalAlignment = VerticalAlignment.Center;
                    b.Padding = new Thickness(12, 7, 12, 7);
                    DockPanel.SetDock(b, Dock.Right);
                    d.Children.Add(b);
                }
                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(Dlg.Text(f.Title, "TextStrong", 14, true));
                if (!string.IsNullOrEmpty(f.Text))
                {
                    var t = Dlg.Text(f.Text, "Text2", 12.5);
                    t.Margin = new Thickness(0, 4, 0, 0);
                    sp.Children.Add(t);
                }
                d.Children.Add(sp);
                card.Child = d;
                DiagList.Children.Add(card);
                if (AppSettings.Anim != 0)
                {
                    card.Opacity = 0;
                    card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(220)) { BeginTime = Ms(45 * k++) });
                }
            }
            DiagOk.Children.Clear();
            foreach (var f in list.Where(x => x.Level == 0))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 6) };
                var m = Dlg.Text("✔", "hGreen", 12, true);
                m.Margin = new Thickness(0, 0, 7, 0);
                row.Children.Add(m);
                row.Children.Add(Dlg.Text(f.Title, "Text2", 12.5));
                DiagOk.Children.Add(row);
            }
            DiagOkCard.Visibility = DiagOk.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- Sistem kartındaki kısa durum satırı ----
        long spaceCheckAt = long.MinValue / 2;
        volatile string lowDrive;

        void UpdateHealth(Snapshot s)
        {
            if (Environment.TickCount64 - spaceCheckAt > 120000)
            {
                spaceCheckAt = Environment.TickCount64;
                Task.Run(() => { try { var l = LowDrives(); lowDrive = l.Count > 0 ? l[0].Item1 : null; } catch { } });
            }
            string msg = null;
            int lv = 0;
            ProcessItem hung = null;
            foreach (var it in items) if (it.S != null && it.S.Hung) { hung = it; break; }
            double cpu = Avg(CpuChart.Values, 20), act = AvgActive();
            string hot = HotPart(slow);
            if (hung != null) { msg = hung.Name + " " + Loc.T("yanıt vermiyor"); lv = 3; }
            else if (hot != null) { msg = Loc.T("Çok sıcak: ") + hot; lv = 3; }
            else if (s.MemPct >= 90) { msg = Loc.T("Bellek neredeyse dolu"); lv = 3; }
            else if (cpu >= 85) { msg = Loc.T("İşlemci sürekli yoğun"); lv = 3; }
            else if (act >= 85) { msg = Loc.T("Disk sürekli meşgul"); lv = 2; }
            else if (lowDrive != null) { msg = string.Format(Loc.T("{0} sürücüsü dolmak üzere"), lowDrive); lv = 2; }
            else msg = Loc.T("Her şey yolunda");
            if (HealthText.Text == msg && HealthDot.Tag is int && (int)HealthDot.Tag == lv) return;
            HealthText.Text = msg;
            HealthDot.Tag = lv;
            HealthDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, LevelColor(lv));
        }
    }
}
