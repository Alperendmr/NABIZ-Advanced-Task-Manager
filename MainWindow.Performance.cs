using System;
using System.Globalization;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Nabiz
{
    // Performans kartları, ayrıntı sayfaları, sıcaklıklar, diskler, sistem bilgisi
    public partial class MainWindow
    {
        // ======================= PERFORMANS KARTLARI =======================
        // ======================= SICAKLIK ROZETLERİ (4.0) =======================
        // İşlemci, ekran kartı ve disk kartlarının başlık satırında sağda küçük bir "54 °C" rozeti. Renk eşiğe göre
        // değişir (normal yeşil, ılık turuncu, sıcak kırmızı). Üzerine gelince kaynak ve ayrıntı (her kart / disk) yazar.
        // Değer yoksa (Windows bu donanım için sıcaklık vermiyorsa) rozet hiç görünmez. Bellek ve ağ kartı için Windows
        // bir sıcaklık kaynağı sunmaz.
        readonly Dictionary<string, Border> tempBadges = new Dictionary<string, Border>();
        readonly Dictionary<string, TextBlock> tempTexts = new Dictionary<string, TextBlock>();

        void BuildTempBadges()
        {
            foreach (var child in PerfGrid.Children)
            {
                var card = child as Border;
                var g = card == null ? null : card.Child as Grid;
                string kind = card == null ? null : card.Tag as string;
                if (g == null || (kind != "cpu" && kind != "gpu" && kind != "disk")) continue;
                var t = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                var b = new Border
                {
                    Child = t, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(7, 0, 7, 1),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, -2, 0, -2), Visibility = Visibility.Collapsed, Tag = -1
                };
                Grid.SetRow(b, 0);
                if (g.ColumnDefinitions.Count > 1) Grid.SetColumnSpan(b, g.ColumnDefinitions.Count);
                g.Children.Add(b);
                tempBadges[kind] = b;
                tempTexts[kind] = t;
            }
        }

        void SetTemp(string kind, double c, string tip)
        {
            Border b;
            if (!tempBadges.TryGetValue(kind, out b)) return;
            if (c <= 0 || !AppSettings.ShowTemps)
            {
                if (b.Visibility != Visibility.Collapsed) b.Visibility = Visibility.Collapsed;
                return;
            }
            string txt = string.Format("{0:0} °C", c);
            var t = tempTexts[kind];
            if (t.Text != txt) t.Text = txt;
            int lv = Temps.Level(kind, c);
            if (!(b.Tag is int) || (int)b.Tag != lv)
            {
                b.Tag = lv;
                string key = lv == 2 ? "hRed" : lv == 1 ? "hAmber" : "hGreen";
                t.SetResourceReference(TextBlock.ForegroundProperty, key);
                b.SetResourceReference(Border.BorderBrushProperty, key);
            }
            if (!Equals(b.ToolTip, tip)) b.ToolTip = tip;
            if (b.Visibility != Visibility.Visible) b.Visibility = Visibility.Visible;
        }

        void UpdateTemps()
        {
            var sl = slow;
            if (sl == null || tempBadges.Count == 0) return;
            // İşlemci kutusu: termal bölge (gerçek çekirdek sıcaklığı Windows'ta sürücüsüz okunamaz; ipucunda yazar)
            SetTemp("cpu", sl.TempC, Loc.T("Termal bölge sıcaklığı (anakartın bildirdiği; işlemci çekirdeğinin kendisi değil)") +
                "\n" + Loc.T("Kaynak") + ": " + (sl.TempSource == "acpi" ? "ACPI (WMI)" : Loc.T("Windows termal bölge sayacı")));
            // Ekran kartı: en sıcak kart; ipucunda her kart ve fan hızı
            var gtip = new System.Text.StringBuilder();
            gtip.Append(Loc.T("Kaynak")).Append(": ").Append(sl.GpuTempSource == "nvml" ? Loc.T("NVIDIA sürücüsü (NVML)") : Loc.T("Windows ekran sürücüsü"));
            foreach (var gt in sl.Gpus)
                if (gt.TempC > 0) gtip.Append("\n").Append(gt.Name).Append(": ").Append(string.Format("{0:0} °C", gt.TempC))
                    .Append(gt.FanRpm > 0 ? string.Format("  ·  " + Loc.T("Fan") + " {0} rpm", gt.FanRpm) : "");
            SetTemp("gpu", sl.GpuTempC, gtip.ToString());
            // Disk kartı: en sıcak disk; ipucunda her disk
            double dmax = -1;
            var dtip = new System.Text.StringBuilder();
            if (sl.DiskTemps != null)
                foreach (var kv in sl.DiskTemps.OrderBy(x => x.Key))
                {
                    dmax = Math.Max(dmax, kv.Value);
                    if (dtip.Length > 0) dtip.Append("\n");
                    dtip.Append(DiskTempLabel(kv.Key)).Append(": ").Append(string.Format("{0:0} °C", kv.Value));
                }
            SetTemp("disk", dmax, dtip.ToString());
        }

        string DiskTempLabel(int idx)
        {
            var ds = lastSnap != null ? lastSnap.Disks : null;
            var d = ds == null ? null : ds.FirstOrDefault(x => x.Index == idx);
            if (d != null) return DiskLabel(d);
            return Loc.T("Disk") + " " + idx;
        }

        static string TempText(double c) { return c > 0 ? string.Format("{0:0} °C", c) : "—"; }

        // ======================= FİZİKSEL DİSKLER (3.24) =======================
        // Birden çok fiziksel disk varsa DİSK (TÜMÜ) ayrıntısında, grafiğin hemen altında "Tümü" ve her disk için bir
        // kutucuk görünür: başlık "DİSK 0 (C:)", etkin süre, okuma / yazma ve küçük bir geçmiş grafiği. Kutucuğa
        // tıklayınca sayfa yenilenmeden o diske geçilir; büyük grafik ve alttaki bilgiler o diske göre değişir.
        // Kutucuk grafikleri sayfa görünmezken de beslenir, böylece bir diske geçince geçmişi hazırdır.
        sealed class DiskCardUi
        {
            public int Index;                 // -1 = tüm diskler
            public Border Card;
            public TextBlock Title, Val, Rw;
            public LineChart Chart;
        }
        readonly Dictionary<int, DiskCardUi> diskCards = new Dictionary<int, DiskCardUi>();
        int detDisk = -1;                // açık disk ayrıntısı: -1 = tüm diskler
        static readonly CultureInfo trUpper = new CultureInfo("tr-TR");
        string diskCardsSig = "";
        bool diskMulti;

        static string DiskLabel(DiskStat d)
        {
            return Loc.T("Disk") + " " + d.Index + (string.IsNullOrEmpty(d.Letters) ? "" : " (" + d.Letters + ")");
        }

        static string Upper(string t) { return t.ToUpper(Loc.Lang == "en" ? CultureInfo.InvariantCulture : trUpper); }

        string[] DiskInfoOf(int idx)
        {
            var h = hw;
            if (h == null || h.DiskInfo == null) return null;
            foreach (var r in h.DiskInfo)
                if (r != null && r.Length >= 4 && r[0] == idx.ToString(CultureInfo.InvariantCulture)) return r;
            return null;
        }

        DiskCardUi MakeDiskTile(int idx)
        {
            var c = new DiskCardUi { Index = idx };
            var card = new Border { Height = 108, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(14, 10, 14, 8), Cursor = Cursors.Hand, BorderThickness = new Thickness(1.5) };
            card.SetResourceReference(Border.BackgroundProperty, "CardBg");
            card.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
            card.MouseLeftButtonUp += (a, b) => { if (detailKind == "disk") SelectDetDisk(idx); };
            HookLift(card);
            card.MouseEnter += (a, b) => { if (detDisk != idx) card.SetResourceReference(Border.BorderBrushProperty, "CardHoverBorder"); };
            card.MouseLeave += (a, b) => PaintDiskTile(c);
            var g = new Grid();
            for (int i = 0; i < 3; i++) g.RowDefinitions.Add(new RowDefinition { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            var top = new DockPanel();
            c.Val = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            c.Val.SetResourceReference(TextBlock.ForegroundProperty, "TextStrong");
            DockPanel.SetDock(c.Val, Dock.Right);
            c.Title = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            c.Title.SetResourceReference(TextBlock.ForegroundProperty, "cDisk");
            top.Children.Add(c.Val);
            top.Children.Add(c.Title);
            c.Rw = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            c.Rw.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            c.Chart = new LineChart { AutoMax = true, Margin = new Thickness(0, 6, 0, 0), Capacity = DiskChart.Capacity, LineWidth = 1.5, IsHitTestVisible = false };
            c.Chart.LineColor = Th.C("cDisk");
            c.Chart.LineColor2 = Th.C("cDisk2");
            c.Chart.Fill = DiskChart.Fill;
            c.Chart.HoverFormat = HoverFor("disk");      // büyük grafiğe yüklenince fareyle değer gösterimi için
            Grid.SetRow(c.Rw, 1); Grid.SetRow(c.Chart, 2);
            g.Children.Add(top); g.Children.Add(c.Rw); g.Children.Add(c.Chart);
            card.Child = g;
            c.Card = card;
            PaintDiskTile(c);
            return c;
        }

        // Seçili kutucuk disk renginde çerçeveli, diğerleri ince kart çerçeveli
        void PaintDiskTile(DiskCardUi c)
        {
            if (c.Index == detDisk) c.Card.SetResourceReference(Border.BorderBrushProperty, "cDisk");
            else c.Card.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        }

        void UpdateDiskCards(Snapshot s)
        {
            var ds = s.Disks;
            bool multi = ds != null && ds.Count >= 2;
            if (multi != diskMulti)
            {
                diskMulti = multi;
                DiskTitle.Text = Loc.T(multi ? "DİSK (TÜMÜ)" : "DİSK");
            }
            bool inDetail = detailKind == "disk" && PageDetail.Visibility == Visibility.Visible;
            var vis = multi && detailKind == "disk" ? Visibility.Visible : Visibility.Collapsed;
            if (DetDisks.Visibility != vis)
            {
                DetDisks.Visibility = vis;
                DiskTabs.Visibility = detailKind == "disk" && !multi ? Visibility.Visible : Visibility.Collapsed;
                if (inDetail) SetDetChartHeight();
            }
            if (!multi) return;

            // Disk eklendi / çıkarıldıysa kutucuklar yeniden dizilir
            string sig = string.Join(",", ds.Select(x => x.Index + ":" + x.Letters));
            if (sig != diskCardsSig)
            {
                diskCardsSig = sig;
                var keep = new HashSet<int>(ds.Select(x => x.Index)) { -1 };
                foreach (var gone in diskCards.Keys.Where(dk => !keep.Contains(dk)).ToList()) diskCards.Remove(gone);
                DetDisks.Children.Clear();
                DiskCardUi all;
                if (!diskCards.TryGetValue(-1, out all)) { all = MakeDiskTile(-1); diskCards[-1] = all; }
                DetDisks.Children.Add(all.Card);
                foreach (var d in ds)
                {
                    DiskCardUi c;
                    if (!diskCards.TryGetValue(d.Index, out c)) { c = MakeDiskTile(d.Index); diskCards[d.Index] = c; }
                    DetDisks.Children.Add(c.Card);
                }
            }
            FitDetDisks();

            DiskCardUi t;
            if (diskCards.TryGetValue(-1, out t))
            {
                t.Chart.Push(s.DiskRBps / 1048576.0);
                t.Chart.Push2(s.DiskWBps / 1048576.0);
                if (inDetail)
                {
                    t.Title.Text = Upper(Loc.T("Tümü")) + "  ·  " + string.Format(Loc.T("{0} disk"), ds.Count);
                    t.Val.Text = Fmt.Pct(ds.Max(x => x.Active));
                    t.Rw.Text = Loc.T("Okuma") + " " + Fmt.Rate(s.DiskRBps) + "  ·  " + Loc.T("Yazma") + " " + Fmt.Rate(s.DiskWBps);
                }
            }
            foreach (var d in ds)
            {
                DiskCardUi c;
                if (!diskCards.TryGetValue(d.Index, out c)) continue;
                c.Chart.Push(d.R / 1048576.0);
                c.Chart.Push2(d.W / 1048576.0);
                if (!inDetail) continue;                 // yazılar yalnızca ayrıntı görünürken güncellenir
                double dtc;
                var dts = slow != null ? slow.DiskTemps : null;
                c.Title.Text = Upper(DiskLabel(d)) + (AppSettings.ShowTemps && dts != null && dts.TryGetValue(d.Index, out dtc) ? "  ·  " + TempText(dtc) : "");
                // Etkin süre her saniye %0 ile %100 arasında gidip gelebilir: sayı geçişi uygulanmaz, değer doğrudan yazılır
                c.Val.Text = Fmt.Pct(d.Active);
                c.Rw.Text = Loc.T("Okuma") + " " + Fmt.Rate(d.R) + "  ·  " + Loc.T("Yazma") + " " + Fmt.Rate(d.W);
                var info = DiskInfoOf(d.Index);
                c.Card.ToolTip = info == null ? null : info[1] + (info[3].Length > 0 ? "  ·  " + info[3] : "") + "  ·  " + info[2];
            }
        }

        // Ayrıntı açıkken başka bir diske (ya da Tümü'ne) geçiş: sayfa yeniden açılmaz, yalnızca içerik değişir
        void SelectDetDisk(int idx)
        {
            if (detailKind != "disk" || idx == detDisk) return;
            detDisk = idx;
            foreach (var c in diskCards.Values) PaintDiskTile(c);
            var src = ChartOf("disk");
            DetChart.Capacity = src.Capacity;
            DetChart.Load(src.Values);
            DetChart.Load2(src.Values2);
            DetTitle.Text = Loc.T("Disk");
            if (idx >= 0 && lastSnap != null && lastSnap.Disks != null)
            {
                var d = lastSnap.Disks.FirstOrDefault(x => x.Index == idx);
                if (d != null) DetTitle.Text = DiskLabel(d);
            }
            detKv.Clear();
            detRows.Clear();
            detTableKey = null;
            DetGrid.Columns.Clear();
            driveSel = null;
            DriveCard.Visibility = Visibility.Collapsed;
            LayoutDetBody(true);
            LayoutKv();
            if (lastSnap != null) UpdateDetail(lastSnap, false);
            FadeIn(DetBody);
            FadeIn(DetChart);
        }

        LineChart ChartOf(string k)
        {
            if (k == "disk" && detDisk >= 0)
            {
                DiskCardUi dc;
                if (diskCards.TryGetValue(detDisk, out dc)) return dc.Chart;
            }
            return k == "cpu" ? CpuChart : k == "ram" ? RamChart : k == "gpu" ? GpuChart : k == "disk" ? DiskChart : NetChart;
        }

        TextBlock TextOf(string k)
        {
            return k == "cpu" ? CpuText : k == "ram" ? RamText : k == "gpu" ? GpuText : k == "disk" ? DiskText : k == "sys" ? SysText : NetText;
        }

        static string KindTitle(string k)
        {
            return k == "cpu" ? "İşlemci (CPU)" : k == "ram" ? "Bellek (RAM)" : k == "gpu" ? "GPU" : k == "disk" ? "Disk" : k == "sys" ? "Sistem" : "Ağ";
        }

        static string KindKey(string k)
        {
            return k == "cpu" ? "cCpu" : k == "ram" ? "cRam" : k == "gpu" ? "cGpu" : k == "disk" ? "cDisk" : "cNet";
        }

        static Color KindColor(string k)
        {
            return Th.C(KindKey(k));
        }

        // Sağ tık menüsünün hangi karta ait olduğunu bulur
        static string CardKind(object sender)
        {
            DependencyObject d = sender as DependencyObject;
            while (d != null && !(d is ContextMenu))
            {
                var mi = d as MenuItem;
                d = mi != null ? mi.Parent : LogicalTreeHelper.GetParent(d);
            }
            var cm = d as ContextMenu;
            var fe = cm == null ? null : cm.PlacementTarget as FrameworkElement;
            return fe == null ? null : fe.Tag as string;
        }

        void CardMenu_Opened(object sender, RoutedEventArgs e)
        {
            var cm = (ContextMenu)sender;
            var fe = cm.PlacementTarget as FrameworkElement;
            string kind = fe == null ? null : fe.Tag as string;
            foreach (object o in cm.Items)
            {
                var mi = o as MenuItem;
                if (mi == null) continue;
                if ((mi.Tag as string) == "cores")
                {
                    mi.Visibility = kind == "cpu" ? Visibility.Visible : Visibility.Collapsed;
                    mi.IsChecked = showCores;
                }
            }
        }

        void Card_Click(object sender, MouseButtonEventArgs e)
        {
            OpenDetail((string)((FrameworkElement)sender).Tag);
        }

        void Detail_Click(object sender, RoutedEventArgs e)
        {
            string k = CardKind(sender);
            if (k != null) OpenDetail(k);
        }

        void DetailBack_Click(object sender, RoutedEventArgs e)
        {
            HideMemTip();
            detailKind = null;
            needDrives = false;
            DetChart.LineColor = Th.C("cCpu");
            SysScroll.Visibility = Visibility.Collapsed;
            DetChartCard.Visibility = Visibility.Visible;
            DetBody.Visibility = Visibility.Visible;
            if (lastSnap != null) FillPerfPage(lastSnap);
            ShowPage(PagePerf);
        }

        void Cores_Toggle(object sender, RoutedEventArgs e)
        {
            SetCoresVisible(((MenuItem)sender).IsChecked, true);
        }

        void Span_Click(object sender, RoutedEventArgs e)
        {
            int n = int.Parse((string)((MenuItem)sender).Tag);
            AppSettings.ChartSpan = n;
            AppSettings.Save();
            foreach (var c in AllCharts())
                c.Capacity = n;
            SyncSettingsUi();
        }

        void ChartReset_Click(object sender, RoutedEventArgs e)
        {
            string k = CardKind(sender);
            if (k == null) return;
            ChartOf(k).Clear();
            if (detailKind == k) DetChart.Clear();
        }

        void CopyValue_Click(object sender, RoutedEventArgs e)
        {
            string k = CardKind(sender);
            if (k == null) return;
            if (k == "disk") Copy(Loc.T("Okuma") + ": " + DiskText.Text + ", " + Loc.T("Yazma") + ": " + DiskWText.Text);
            else if (k == "net") Copy(Loc.T("İndirme") + ": " + NetText.Text + ", " + Loc.T("Yükleme") + ": " + NetUpText.Text);
            else Copy(TextOf(k).Text);
        }

        void OpenDetail(string kind)
        {
            // "disk:1" → 1 numaralı fiziksel diskin ayrıntısı; "disk" → tüm diskler
            detDisk = -1;
            if (kind != null && kind.StartsWith("disk:", StringComparison.Ordinal))
            {
                int di;
                if (int.TryParse(kind.Substring(5), out di)) detDisk = di;
                kind = "disk";
            }
            detailKind = kind;
            needDrives = kind == "disk";

            bool isSys = kind == "sys";
            SysScroll.Visibility = isSys ? Visibility.Visible : Visibility.Collapsed;
            DetChartCard.Visibility = isSys ? Visibility.Collapsed : Visibility.Visible;
            DetBody.Visibility = isSys ? Visibility.Collapsed : Visibility.Visible;
            NetTabs.Visibility = kind == "net" ? Visibility.Visible : Visibility.Collapsed;
            if (kind == "net")
            {
                netDetMode = "adp";
                suppressTab = true;
                NetTabAdp.IsChecked = true;
                suppressTab = false;
            }
            NetNote.Visibility = Visibility.Collapsed;
            netAdpFilter = null;
            netTabSig = "";
            driveSel = null;
            DriveCard.Visibility = Visibility.Collapsed;
            SizeDriveCard();
            NetAdpBar.Visibility = Visibility.Collapsed;
            netShowAll = false;
            DetGrid.SelectedItem = null;
            DetAllCores.Visibility = kind == "cpu" ? Visibility.Visible : Visibility.Collapsed;
            DetKernel.Visibility = kind == "cpu" ? Visibility.Visible : Visibility.Collapsed;
            loading = true; DetKernel.IsChecked = AppSettings.ShowKernel; loading = false;
            if (kind == "gpu" || kind == "sys") LoadMonitors();

            DetBar.SetResourceReference(Border.BackgroundProperty, isSys ? "cHist" : KindKey(kind));
            DetTitle.Text = Loc.T(KindTitle(kind));
            if (kind == "disk" && detDisk >= 0 && lastSnap != null && lastSnap.Disks != null)
            {
                var dsel = lastSnap.Disks.FirstOrDefault(x => x.Index == detDisk);
                if (dsel != null) DetTitle.Text = DiskLabel(dsel);
            }
            DetDisks.Visibility = kind == "disk" && diskMulti ? Visibility.Visible : Visibility.Collapsed;
            DiskTabs.Visibility = kind == "disk" && !diskMulti ? Visibility.Visible : Visibility.Collapsed;
            foreach (var dtile in diskCards.Values) PaintDiskTile(dtile);
            if (kind == "disk") SetDetChartHeight();

            // Bellek bileşimi çubuğunun yeri ayrıntı açılır açılmaz ayrılır (grafik sonradan zıplamaz);
            // değerler hemen arka planda okunur (LoadDetailExtras), eskiden bir sonraki ölçümü (1-2 sn) bekliyordu
            HideMemTip();
            memCompOn = false;
            MemComp.BeginAnimation(OpacityProperty, null);
            if (kind == "ram" && !MemPdh.Failed)
            {
                MemComp.Visibility = Visibility.Visible;
                MemComp.Opacity = 0;
                McUseT.Text = Loc.T("Kullanımda") + "  —";
                McModT.Text = Loc.T("Değiştirilmiş") + "  —";
                McStbT.Text = Loc.T("Beklemede") + "  —";
                McFreeT.Text = Loc.T("Boş") + "  —";
                DetChart.Margin = new Thickness(0, 40, 0, MemComp.ActualHeight > 0 ? Math.Ceiling(MemComp.ActualHeight) + 8 : 46);
            }
            else
            {
                MemComp.Visibility = Visibility.Collapsed;
                MemComp.Opacity = 1;
                DetChart.Margin = new Thickness(0, 40, 0, 0);
            }

            if (!isSys)
            {
                var src = ChartOf(kind);
                bool percent = kind == "cpu" || kind == "ram" || kind == "gpu";
                DetChart.Capacity = src.Capacity;
                DetChart.LineColor = KindColor(kind);
                DetChart.Max = percent ? 100 : 1;
                DetChart.AutoMax = !percent;
                DetChart.Load(src.Values);
                // Disk: okuma + yazma, Ağ: indirme + yükleme (ikinci seri kesik çizgi)
                bool two = kind == "disk" || kind == "net" || (kind == "cpu" && AppSettings.ShowKernel);
                DetChart.LineColor2 = Th.C(kind == "disk" ? "cDisk2" : kind == "cpu" ? "cCpu2" : "cNet2");
                DetChart.Load2(two ? src.Values2 : null);
                DetChart.HoverFormat = HoverFor(kind);
                DetChart.AxisFormat = kind == "disk" ? (Func<double, string>)(v => Fmt.Rate(v * 1048576.0))
                                    : kind == "net" ? (v => Fmt.NetRate(v * 1024.0)) : null;
            }

            // Önceki türün satırlarını bir kez temizle; sonraki güncellemeler yerinde yapılır
            detKv.Clear();
            detRows.Clear();
            detTableKey = null;
            DetGrid.Columns.Clear();

            ApplyDetCoresMode();
            LayoutDetBody(true);
            LayoutKv();
            if (lastSnap != null) UpdateDetail(lastSnap, false);
            ShowPage(PageDetail);
            LoadDetailExtras(kind);
        }

        // Yalnızca bir ayrıntı sayfasında gereken ek veriler (bellek bileşimi, disk yanıt süresi, sürücü tablosu)
        // normalde o ayrıntı açıkken her ölçümde okunur. Ayrıntı açılınca bir sonraki ölçümü beklemeden hemen,
        // arka planda okunur ve ekrana basılır. (Eskiden çubuk, yazılar ve sürücüler 1-2 sn geç geliyordu.)
        async void LoadDetailExtras(string kind)
        {
            if (kind != "ram" && kind != "disk") return;
            double mod = -1, stb = -1, fre = -1, lat = -1;
            List<string[]> drv = null;
            var io = lastDio;
            try
            {
                await Task.Run(() =>
                {
                    if (kind == "ram") MemPdh.Read(out mod, out stb, out fre);
                    else
                    {
                        lat = DiskLatency.Ms();
                        drv = DriveRows(io ?? DriveIo.Read(), DateTime.UtcNow);
                    }
                });
            }
            catch { return; }
            var s = lastSnap;
            if (s == null || detailKind != kind || PageDetail.Visibility != Visibility.Visible) return;
            if (kind == "ram")
            {
                if (s.MemModGb < 0) { s.MemModGb = mod; s.MemStbGb = stb; s.MemFreeGb = fre; }
            }
            else
            {
                if (s.DiskLatMs < 0) s.DiskLatMs = lat;
                if (s.Drives == null) s.Drives = drv;
            }
            UpdateDetail(s, false);
        }

        // ---- Bellek bileşimi çubuğu ----
        readonly double[] memParts = new double[4];       // GB: kullanımda, değiştirilmiş, beklemede, boş
        double memPartsTotal;
        bool memCompOn;
        int memTipIdx = -1;
        Popup memTip;
        Border memTipSw;
        TextBlock memTipTitle, memTipVal, memTipDesc;

        void ShowMemComp(bool on)
        {
            if (!on)
            {
                HideMemTip();
                if (MemComp.Visibility != Visibility.Collapsed)
                {
                    MemComp.Visibility = Visibility.Collapsed;
                    DetChart.Margin = new Thickness(0, 40, 0, 0);
                }
                return;
            }
            if (MemComp.Visibility != Visibility.Visible) MemComp.Visibility = Visibility.Visible;
            if (memCompOn) return;
            memCompOn = true;
            if (AppSettings.Anim == 0) { MemComp.Opacity = 1; return; }
            var fa = new DoubleAnimation(MemComp.Opacity, 1, Ms(200));
            fa.Completed += (a, b) => { MemComp.BeginAnimation(OpacityProperty, null); MemComp.Opacity = 1; };
            MemComp.BeginAnimation(OpacityProperty, fa);
        }

        // Grafik, çubuk ve açıklamanın gerçek yüksekliği kadar yukarıda biter (açıklama dar pencerede iki satır olabilir)
        void MemComp_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (MemComp.Visibility != Visibility.Visible) return;
            double bottom = Math.Ceiling(MemComp.ActualHeight) + 8;
            if (Math.Abs(DetChart.Margin.Bottom - bottom) > 0.5) DetChart.Margin = new Thickness(0, 40, 0, bottom);
        }

        static readonly string[] memNames = { "Kullanımda", "Değiştirilmiş", "Beklemede", "Boş" };
        static readonly string[] memDescs =
        {
            "İşlemlerin, sürücülerin ve Windows'un kullandığı bellek",
            "Diske yazılmayı bekleyen, başka iş için kullanılmadan önce kaydedilecek bellek",
            "Önbellek: gerekirse hemen boşaltılabilir, uygulamaları hızlandırır",
            "Hiç kullanılmayan bellek"
        };
        static readonly double[] memOpac = { 1, 0.6, 0.3, 0.55 };

        void EnsureMemTip()
        {
            if (memTip != null) return;
            memTipSw = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            memTipTitle = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            memTipTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextStrong");
            memTipVal = new TextBlock { FontSize = 12.5, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            memTipVal.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            memTipDesc = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 280, Margin = new Thickness(0, 5, 0, 0) };
            memTipDesc.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(memTipSw);
            head.Children.Add(memTipTitle);
            head.Children.Add(memTipVal);
            var sp = new StackPanel();
            sp.Children.Add(head);
            sp.Children.Add(memTipDesc);
            var bd = new Border { Child = sp, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 12, 8), BorderThickness = new Thickness(1) };
            bd.SetResourceReference(Border.BackgroundProperty, "MenuBg");
            bd.SetResourceReference(Border.BorderBrushProperty, "MenuBorder");
            memTip = new Popup { Child = bd, PlacementTarget = McBar, Placement = PlacementMode.Relative, AllowsTransparency = true,
                                 IsHitTestVisible = false, Focusable = false, StaysOpen = true };
        }

        void FillMemTip(int i)
        {
            if (memTip == null) return;
            if (i == 3)
            {
                memTipSw.Background = Brushes.Transparent;
                memTipSw.SetResourceReference(Border.BorderBrushProperty, "cRam");
                memTipSw.BorderThickness = new Thickness(1.2);
            }
            else
            {
                memTipSw.SetResourceReference(Border.BackgroundProperty, "cRam");
                memTipSw.BorderThickness = new Thickness(0);
            }
            memTipSw.Opacity = memOpac[i];
            double gb = memParts[i];
            memTipTitle.Text = Loc.T(memNames[i]);
            string amount = i == 1 ? (gb * 1024).ToString("0") + " MB" : gb.ToString("0.0") + " GB";
            memTipVal.Text = memPartsTotal > 0 ? amount + "   (" + Pct(gb * 100.0 / memPartsTotal) + ")" : amount;
            memTipDesc.Text = Loc.T(memDescs[i]);
        }

        void McBar_MouseMove(object sender, MouseEventArgs e)
        {
            var seg = e.OriginalSource as Border;
            string tag = seg == null ? null : seg.Tag as string;
            int i = tag == "use" ? 0 : tag == "mod" ? 1 : tag == "stb" ? 2 : tag == "free" ? 3 : -1;
            if (i < 0 || !memCompOn) { HideMemTip(); return; }
            EnsureMemTip();
            if (i != memTipIdx) { memTipIdx = i; FillMemTip(i); }
            var p = e.GetPosition(McBar);
            memTip.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var sz = memTip.Child.DesiredSize;
            double x = p.X + 14;
            if (x + sz.Width > McBar.ActualWidth) x = Math.Max(0, p.X - sz.Width - 14);
            memTip.HorizontalOffset = x;
            memTip.VerticalOffset = -sz.Height - 8;          // çubuğun üstünde: alttaki açıklamayı kapatmaz
            if (!memTip.IsOpen) memTip.IsOpen = true;
        }

        void McBar_MouseLeave(object sender, MouseEventArgs e) { HideMemTip(); }

        void HideMemTip()
        {
            memTipIdx = -1;
            if (memTip != null && memTip.IsOpen) memTip.IsOpen = false;
        }

        // Grafiğin üzerine gelince farenin yanında görünen yazı: zaman + o anki değer(ler)
        static string AgoText(int points)
        {
            double sec = points * AppSettings.Interval / 1000.0;
            if (points == 0) return Loc.T("Şimdi");
            if (sec < 60) return string.Format(Loc.T("{0:0} sn önce"), sec);
            return string.Format(Loc.T("{0} dk {1:00} sn önce"), (int)(sec / 60), (int)(sec % 60));
        }

        Func<double, double, int, string> HoverFor(string kind)
        {
            switch (kind)
            {
                case "cpu":
                    return (a, b, n) => AgoText(n) + "\n" + Loc.T("İşlemci") + ":  " + Pct(a)
                                        + (double.IsNaN(b) ? "" : "\n" + Loc.T("Çekirdek süresi") + ":  " + Pct(b));
                case "ram":
                    return (a, b, n) =>
                    {
                        var s = lastSnap;
                        string gb = s != null && s.MemTotalGb > 0 ? "   (" + (a / 100.0 * s.MemTotalGb).ToString("0.0") + " GB)" : "";
                        return AgoText(n) + "\n" + Loc.T("Bellek") + ":  " + Pct(a) + gb;
                    };
                case "gpu":
                    return (a, b, n) => AgoText(n) + "\nGPU:  " + Pct(a);
                case "disk":
                    return (a, b, n) => AgoText(n) + "\n" + Loc.T("Okuma") + ":  " + Fmt.Rate(a * 1048576.0)
                                        + (double.IsNaN(b) ? "" : "\n" + Loc.T("Yazma") + ":  " + Fmt.Rate(b * 1048576.0));
                case "net":
                    return (a, b, n) => AgoText(n) + "\n↓ " + Loc.T("İndirme") + ":  " + Fmt.NetRate(a * 1024.0)
                                        + (double.IsNaN(b) ? "" : "\n↑ " + Loc.T("Yükleme") + ":  " + Fmt.NetRate(b * 1024.0));
                default: return null;
            }
        }

        // Bağlı monitörler (WMI): GPU / Sistem ayrıntısı açılınca okunur, bir dakika geçerli sayılır. 4.1: açılışta iki kez
        // ve ayrıntı her açıldığında yeniden okunuyordu.
        long monAt = long.MinValue / 2;
        async void LoadMonitors()
        {
            if (Environment.TickCount64 - monAt < 60000) return;
            monAt = Environment.TickCount64;
            try
            {
                var m = await Task.Run(() => Hw.Monitors());
                if (m == null) return;
                monitors = m;
                sysBuilt = false;
                // Bir sonraki ölçümü beklemeden göster
                if (lastSnap != null && (detailKind == "gpu" || detailKind == "sys") && PageDetail.Visibility == Visibility.Visible)
                    UpdateDetail(lastSnap, false);
            }
            catch { }
        }

        // ======================= DUYARLI DÜZEN =======================
        void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateSidebar(false);
        }

        void Content_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double w = PageHost.ActualWidth;
            if (ChipsGrid != null)
            {
                int cc = w < 800 ? 3 : 6;
                if (ChipsGrid.Columns != cc) { ChipsGrid.Columns = cc; FadeIn(ChipsGrid); }
            }
            if (TreeOpenBtn != null)
            {
                // Dar pencerede ağaç düğmeleri yalnızca simgeye iner (ipucu yine açıklar)
                bool narrow = w < 820;
                TreeOpenBtn.Content = narrow ? "▾" : Loc.L("▾  Tümünü genişlet");
                TreeCloseBtn.Content = narrow ? "▸" : Loc.L("▸  Tümünü daralt");
            }
            if (HistChips != null)
            {
                // Uygulama geçmişi kutucukları: dar pencerede 3+2 düzenine geçer, yazılar sığar
                int hc = w < 760 ? 3 : 5;
                if (HistChips.Columns != hc) { HistChips.Columns = hc; FadeIn(HistChips); }
            }
            LayoutPerf();
            LayoutKv();
            LayoutSys();
        }

        // Düzen değiştiğinde (sütun sayısı vb.) kısa bir belirme animasyonu
        static void FadeIn(UIElement el)
        {
            if (AppSettings.Anim == 0 || !el.IsVisible) return;
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, Ms(240)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }

        void LayoutPerf()
        {
            if (PerfGrid == null || PerfScroll == null) return;
            double w = PageHost.ActualWidth;
            int cols = w >= 1000 ? 3 : w >= 640 ? 2 : 1;
            int n = Math.Max(1, PerfGrid.Children.Count);       // çekirdek görünümünde İşlemci kartı üst satırdadır
            int rows = (int)Math.Ceiling(n / (double)cols);
            double vw = PerfScroll.ViewportWidth > 0 ? PerfScroll.ViewportWidth : w;
            // Çıkıntı, alttaki İşlemci kartının (ilk sütun) ortasını gösterir
            CoresNotch.Margin = new Thickness(Math.Max(24, Math.Floor(vw / cols / 2) - 9), 0, 0, 3);
            if (PerfGrid.Columns != cols) FadeIn(PerfGrid);
            PerfGrid.Columns = cols;
            PerfGrid.Rows = rows;
            double vh = PerfScroll.ActualHeight;
            double rowH = 235;
            // Çekirdek kartı açıkken kartlar sabit yükseklikte kalır, sayfa kaydırılır
            PerfGrid.Height = showCores ? rows * rowH : Math.Max(vh > 0 ? vh - 2 : 0, rows * rowH);
            LayoutCores();
        }

        void LayoutKv()
        {
            double avail = DetKv.ActualWidth;
            if (avail <= 40) return;
            double full = Math.Max(160, avail - 12);
            kvFull = full;
            foreach (var k in detKv)
            {
                double nw = k.Wide ? full : Math.Min(172, full);
                if (Math.Abs(k.W - nw) > 0.5) k.W = nw;
            }
        }

        void LayoutSys()
        {
            if (SysPanel == null || SysScroll.Visibility != Visibility.Visible) return;
            double avail = SysScroll.ViewportWidth > 0 ? SysScroll.ViewportWidth : SysScroll.ActualWidth - 16;
            if (avail <= 100) return;
            int n = Math.Max(1, (int)(avail / 380));
            double w = Math.Floor(avail / n) - 12;
            foreach (FrameworkElement c in SysPanel.Children) c.Width = w;
        }

        // Yan menü: dar pencerede yalnızca simgeler
        void UpdateSidebar(bool force)
        {
            if (RootGrid == null || SideCol == null) return;
            double w = RootGrid.ActualWidth;
            if (w <= 0 && !force) return;
            bool narrow = AppSettings.Sidebar == "narrow" || (AppSettings.Sidebar == "auto" && w < 1120);
            if (narrow == compactSide && !force) return;
            compactSide = narrow;

            double target = narrow ? 68 : 240;
            if (AppSettings.Anim > 0 && !force && SideCol.ActualWidth > 0)
            {
                // Yan menü akıcı biçimde daralır / genişler
                SideCol.BeginAnimation(ColumnDefinition.WidthProperty, new GridLengthAnimation
                {
                    From = SideCol.ActualWidth,
                    To = target,
                    Easing = new CubicEase { EasingMode = EasingMode.EaseOut },
                    Duration = Ms(260)
                });
            }
            else
            {
                SideCol.BeginAnimation(ColumnDefinition.WidthProperty, null);
                SideCol.Width = new GridLength(target);
            }
            SideBorder.Padding = narrow ? new Thickness(8, 18, 8, 18) : new Thickness(14, 18, 14, 18);
            // Dar kenar çubuğunda yalnızca halkalı "N" işareti kalır
            SideTitle.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            SideSub.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            LogoRow.Margin = narrow ? new Thickness(0) : new Thickness(4, 0, 0, 0);
            LogoRow.HorizontalAlignment = narrow ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            AdminBadge.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;

            PauseChk.Content = narrow ? "" : Loc.T("Güncellemeyi duraklat");
            PauseChk.ToolTip = Loc.T("Güncellemeyi duraklat");
            TopChk.Content = narrow ? "" : Loc.T("Hep üstte tut");
            TopChk.ToolTip = Loc.T("Hep üstte tut");
            NewTaskBtn.Content = narrow ? "＋" : Loc.L("＋  Yeni görev çalıştır");
            NewTaskBtn.ToolTip = Loc.T("Yeni görev çalıştır");

            foreach (var rb in NavRadios())
            {
                var sp = rb.Content as StackPanel;
                if (sp == null || sp.Children.Count < 2) continue;
                var tb = sp.Children[sp.Children.Count - 1] as TextBlock;
                var dot = sp.Children[0] as FrameworkElement;
                if (tb == null) continue;
                tb.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
                if (dot != null) dot.Margin = narrow ? new Thickness(0) : new Thickness(0, 0, 14, 0);
                sp.HorizontalAlignment = narrow ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                rb.ToolTip = narrow ? tb.Text : null;
            }
            UpdateThemeUi();
        }

        IEnumerable<RadioButton> NavRadios()
        {
            var res = new List<RadioButton>();
            Action<DependencyObject> walk = null;
            walk = d =>
            {
                foreach (object o in LogicalTreeHelper.GetChildren(d))
                {
                    var rb = o as RadioButton;
                    if (rb != null && rb.GroupName == "Nav") res.Add(rb);
                    var dd = o as DependencyObject;
                    if (dd != null) walk(dd);
                }
            };
            walk(SideBorder);
            return res;
        }

        static KV K(string key, string value)
        {
            return new KV { Key = Loc.T(key), Value = Loc.T(value) };
        }

        static KV KW(string key, string value, double w)
        {
            return new KV { Key = Loc.T(key), Value = Loc.T(value), W = w, Wide = true };
        }

        static string[] Hdr(params string[] h) { return h; }

        List<string[]> TopRows(Snapshot s, Func<Sample, double> key)
        {
            var top = TopSamples(s.Samples, key, AppSettings.TopN);
            var res = new List<string[]>(top.Count);
            foreach (var a in top)
                res.Add(new[] { a.Name, a.Pid.ToString(), Fmt.Pct1(a.Cpu), Fmt.Bytes(a.MemMb * 1048576.0), Fmt.Rate(a.IoBps) });
            return res;
        }

        // En büyük n örnek (eşitlikte ada göre). 4.0: tüm listeyi her saniye sıralamak yerine yalnızca ilk n tutulur
        // (300 işlemden 10'unu seçmek için 300 öğelik sıralama yapılmaz).
        static List<Sample> TopSamples(List<Sample> src, Func<Sample, double> key, int n, Func<Sample, bool> where = null)
        {
            var top = new List<Sample>(n + 1);
            var keys = new List<double>(n + 1);
            if (n <= 0 || src == null) return top;
            foreach (var a in src)
            {
                if (where != null && !where(a)) continue;
                double k = key(a);
                if (top.Count == n)
                {
                    double lastK = keys[n - 1];
                    if (k < lastK || (k == lastK && string.Compare(a.Name, top[n - 1].Name, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                }
                int i = top.Count;
                while (i > 0 && (keys[i - 1] < k || (keys[i - 1] == k && string.Compare(top[i - 1].Name, a.Name, StringComparison.OrdinalIgnoreCase) > 0))) i--;
                top.Insert(i, a);
                keys.Insert(i, k);
                if (top.Count > n) { top.RemoveAt(n); keys.RemoveAt(n); }
            }
            return top;
        }

        // GPU ayrıntısının anlattığı kart: Windows'un birincil olarak bildirdiği, yoksa belleği en büyük olan. Her saniye
        // en yoğun karta atlamaz (kutucuklar yer değiştirmesin).
        static GpuCard MainGpu(SlowData sl, HwInfo h)
        {
            if (sl.Gpus.Count == 0) return null;
            GpuCard best = null;
            foreach (var g in sl.Gpus)
            {
                if (h != null && string.Equals(g.Name, h.GpuName, StringComparison.OrdinalIgnoreCase)) return g;
                if (best == null || g.MemTotalGb > best.MemTotalGb) best = g;
            }
            return best;
        }

        static int EngineRank(string t)
        {
            switch (t)
            {
                case "3D": return 0;
                case "Copy": return 1;
                case "VideoDecode": return 2;
                case "VideoEncode": return 3;
                case "Cuda": return 4;
                case "Compute_0": case "Compute 0": return 5;
                case "VideoProcessing": return 6;
                default: return t.StartsWith("Video", StringComparison.Ordinal) ? 7 : t.StartsWith("Compute", StringComparison.Ordinal) ? 8 : 9;
            }
        }

        static string EngineName(string t)
        {
            switch (t)
            {
                case "3D": return "3D motoru";
                case "Copy": return "Kopyalama motoru";
                case "VideoDecode": return "Video çözme";
                case "VideoEncode": return "Video kodlama";
                case "VideoProcessing": return "Video işleme";
                case "Cuda": return "CUDA";
                default: return t.Replace('_', ' ');
            }
        }

        // ---- Bir diski en çok kullanan işlemler (Windows olay izlemesinden, disk başına; yönetici izni gerekir) ----
        static readonly string[] diskProcHdr = { "İşlem", "PID", "Okuma", "Yazma", "Toplam okunan", "Toplam yazılan" };
        bool diskProcs;                      // tek diskli bilgisayarda "Sürücüler / İşlemler" seçimi (4.1)
        bool DiskShowsProcs { get { return detDisk >= 0 || (!diskMulti && diskProcs); } }

        void DiskTab_Checked(object sender, RoutedEventArgs e)
        {
            if (DriveCard == null) return;
            diskProcs = (string)((FrameworkElement)sender).Tag == "proc";
            driveSel = null;
            ShowDriveInfo(true);             // açık sürücü kutusu kapanır
            if (lastSnap != null && detailKind == "disk") UpdateDetail(lastSnap, false);
        }

        List<string[]> DiskProcRows(Snapshot s, int disk, List<KV> kv, out string title)
        {
            DiskMon.Use();
            int state = DiskMon.State;
            if (state == 2)
            {
                var top = new List<DiskMon.Stat>();
                foreach (var d in DiskMon.Last)
                    if (d.Disk == disk && map.ContainsKey(d.Pid)) top.Add(d);
                top.Sort((x, y) =>
                {
                    int c = (y.R + y.W).CompareTo(x.R + x.W);
                    return c != 0 ? c : (y.TotR + y.TotW).CompareTo(x.TotR + x.TotW);
                });
                int take = Math.Min(top.Count, Math.Max(AppSettings.TopN, 20));
                var rows = new List<string[]>(take);
                for (int i = 0; i < take; i++)
                {
                    var d = top[i];
                    rows.Add(new[] { map[d.Pid].Name, d.Pid.ToString(), Fmt.Rate(d.R), Fmt.Rate(d.W), Fmt.Bytes(d.TotR), Fmt.Bytes(d.TotW) });
                }
                if (kv != null && top.Count > 0 && top[0].R + top[0].W >= 1024)
                    kv.Add(KW("En çok kullanan", map[top[0].Pid].Name + "  (" + Fmt.Rate(top[0].R + top[0].W) + ")", 352));
                title = "BU DİSKİ EN ÇOK KULLANAN İŞLEMLER";
                NetNote.Visibility = Visibility.Collapsed;
                return rows;
            }
            // İzin yok / Windows olay vermiyor: işlemlerin tüm disklerdeki toplam G/Ç'si (diske göre ayrılamaz)
            title = "EN ÇOK G/Ç YAPAN İŞLEMLER (TÜM DİSKLER)";
            NetNote.Visibility = Visibility.Visible;
            NetNoteBtn.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;
            NetNoteText.Text = !isAdmin ? Loc.T(DiskNoteUser)
                : state == 1 ? Loc.T("Disk izleme başlatılıyor…")
                : state == 3 ? Loc.T("Windows disk olaylarını vermedi; işlemlerin tüm disklerdeki toplam G/Ç'si gösteriliyor.")
                : Loc.T("Disk izleme başlatılamadı; işlemlerin tüm disklerdeki toplam G/Ç'si gösteriliyor. Windows'un verdiği hata:") + " " +
                  (string.IsNullOrEmpty(DiskMon.Error) ? "—" : DiskMon.Error);
            var res = new List<string[]>();
            foreach (var a in TopSamples(s.Samples, x => x.IoBps, Math.Max(AppSettings.TopN, 20), x => x.IoBps > 0))
                res.Add(new[] { a.Name, a.Pid.ToString(), Fmt.Rate(a.ReadBps), Fmt.Rate(a.WriteBps), "—", "—" });
            return res;
        }

        // Ayrıntı sayfasını günceller. Listeler yerinde değiştirilir; sütunlar yalnızca tür değişince kurulur.
        // Düzen: en önemli bilgiler başta; kaydırmadan sığması için kutucuklar küçük ve yan yana dizilir.
        void UpdateDetail(Snapshot s, bool push)
        {
            if (detailKind == "sys") { UpdateSys(s); return; }

            var kv = new List<KV>();
            string[] hdr = null;
            List<string[]> rows = null;
            double v = 0, v2 = -1;
            var h = hw;
            var sl = slow;
            string tableTitle = "";

            switch (detailKind)
            {
                case "cpu":
                    v = s.Cpu;
                    if (AppSettings.ShowKernel) v2 = s.CpuKernel;
                    DetValue.Text = Fmt.Pct(s.Cpu);
                    kv.Add(KW("İşlemci", h != null && h.CpuName.Length > 0 ? h.CpuName : (cpuName.Length > 0 ? cpuName : "Bilinmiyor"), 352));
                    kv.Add(K("Kullanım", Fmt.Pct(s.Cpu)));
                    kv.Add(K("Çekirdek (kernel) süresi", Fmt.Pct(s.CpuKernel)));
                    if (s.CpuMhz > 0) kv.Add(K("Geçerli hız", string.Format("{0:0.00} GHz", s.CpuMhz / 1000.0)));
                    if (h != null && h.BaseGhz > 0) kv.Add(K("Taban hız", string.Format("{0:0.00} GHz", h.BaseGhz)));
                    // ACPI termal bölge: çoğu bilgisayarda anakart / yonga seti sensörüdür, işlemci çekirdek sıcaklığı DEĞİLDİR
                    // (çekirdek sıcaklığı yalnızca çekirdek sürücüsüyle okunabilir; Afterburner / HWiNFO bunu yükledikleri
                    // sürücüyle yapar). Yanlış anlaşılmasın diye adı açıkça yazılır.
                    if (sl.TempC > 0) kv.Add(K("Termal bölge sıcaklığı (ACPI)", string.Format("{0:0} °C", sl.TempC)));
                    else kv.Add(KW("Sıcaklık", Loc.T("Bu bilgisayar termal bölge sıcaklığı bildirmiyor. Gerçek çekirdek sıcaklığını Windows sürücüsüz vermez."), 352));
                    if (h != null)
                    {
                        if (h.Cores > 0) kv.Add(K("Çekirdekler", h.Cores.ToString()));
                        kv.Add(K("Mantıksal işlemciler", h.Logical.ToString()));
                    }
                    else kv.Add(K("Mantıksal işlemciler", cores.ToString()));
                    kv.Add(K("İşlemler", s.Samples.Count.ToString()));
                    kv.Add(K("İş parçacıkları", s.Threads.ToString("N0")));
                    kv.Add(K("Handles", s.Handles.ToString("N0")));
                    kv.Add(K("Açık kalma süresi", Fmt.Uptime(s.Uptime)));
                    if (h != null)
                    {
                        kv.Add(K("Yuvalar", h.Sockets.ToString()));
                        kv.Add(K("Sanallaştırma", h.Virt));
                        kv.Add(K("L1 önbellek", h.L1));
                        kv.Add(K("L2 önbellek", h.L2));
                        kv.Add(K("L3 önbellek", h.L3));
                    }
                    tableTitle = "EN ÇOK CPU KULLANAN İŞLEMLER";
                    hdr = Hdr("İşlem", "PID", "CPU", "Bellek", "Disk I/O");
                    rows = TopRows(s, a => a.Cpu);
                    break;

                case "ram":
                    v = s.MemPct;
                    DetValue.Text = Pct(s.MemPct) + string.Format("   ({0:0.0} / {1:0.0} GB)", s.MemUsedGb, s.MemTotalGb);
                    kv.Add(K("Kullanılan", string.Format("{0:0.0} GB", s.MemUsedGb)));
                    kv.Add(K("Kullanılabilir", string.Format("{0:0.0} GB", s.MemAvailGb)));
                    kv.Add(K("Toplam", string.Format("{0:0.0} GB", s.MemTotalGb)));
                    kv.Add(K("Kullanım oranı", Fmt.Pct(s.MemPct)));
                    if (h != null)
                    {
                        kv.Add(K("Bellek türü", h.RamType));
                        kv.Add(K("Hız", h.RamSpeed));
                        kv.Add(K("Kullanılan yuvalar", h.RamSlots));
                        kv.Add(K("Biçim faktörü", h.RamForm));
                    }
                    kv.Add(K("Taahhüt edilen", string.Format("{0:0.0} / {1:0.0} GB", s.PageUsedGb, s.PageTotalGb)));
                    kv.Add(K("Önbelleğe alınan", string.Format("{0:0.0} GB", s.CacheGb)));
                    if (s.MemModGb >= 0 && s.MemStbGb >= 0 && s.MemFreeGb >= 0)
                    {
                        // Görev Yöneticisi'ndeki bellek bileşimi: kullanımda + değiştirilmiş + beklemede + boş
                        double inUse = Math.Max(0, s.MemUsedGb - s.MemModGb);
                        memParts[0] = inUse; memParts[1] = s.MemModGb; memParts[2] = s.MemStbGb; memParts[3] = s.MemFreeGb;
                        memPartsTotal = s.MemTotalGb;
                        McUse.Width = new GridLength(Math.Max(0.001, inUse), GridUnitType.Star);
                        McMod.Width = new GridLength(Math.Max(0.001, s.MemModGb), GridUnitType.Star);
                        McStb.Width = new GridLength(Math.Max(0.001, s.MemStbGb), GridUnitType.Star);
                        McFree.Width = new GridLength(Math.Max(0.001, s.MemFreeGb), GridUnitType.Star);
                        McUseT.Text = Loc.T("Kullanımda") + "  " + inUse.ToString("0.0") + " GB";
                        McModT.Text = Loc.T("Değiştirilmiş") + "  " + (s.MemModGb * 1024).ToString("0") + " MB";
                        McStbT.Text = Loc.T("Beklemede") + "  " + s.MemStbGb.ToString("0.0") + " GB";
                        McFreeT.Text = Loc.T("Boş") + "  " + s.MemFreeGb.ToString("0.0") + " GB";
                        ShowMemComp(true);
                        if (memTipIdx >= 0) FillMemTip(memTipIdx);     // ipucu açıksa değeri de güncel kalsın
                        kv.Add(K("Beklemede (önbellek)", string.Format("{0:0.0} GB", s.MemStbGb)));
                        kv.Add(K("Değiştirilmiş", string.Format("{0:0} MB", s.MemModGb * 1024)));
                        kv.Add(K("Boş", string.Format("{0:0.0} GB", s.MemFreeGb)));
                    }
                    else if (MemPdh.Failed) ShowMemComp(false);
                    kv.Add(K("Disk belleği havuzu", string.Format("{0:0} MB", s.PagedPoolMb)));
                    kv.Add(K("Belleksiz havuz", string.Format("{0:0} MB", s.NonPagedPoolMb)));
                    if (h != null && h.RamInstalledGb > 0 && h.RamInstalledGb > s.MemTotalGb + 0.05)
                        kv.Add(K("Donanıma ayrılmış", string.Format("{0:0.0} GB", h.RamInstalledGb - s.MemTotalGb)));
                    if (h != null && h.Dimms.Count > 0)
                        foreach (var d in h.Dimms)
                            kv.Add(K(d[0], d[1] + "  " + d[2] + "\n" + d[3] + (d.Length > 4 && d[4].Length > 0 && d[4] != "-" ? "  " + d[4] : "")));
                    else if (h != null && h.RamModules != "-") kv.Add(KW("Modüller", h.RamModules, 352));
                    tableTitle = "EN ÇOK BELLEK KULLANAN İŞLEMLER";
                    hdr = Hdr("İşlem", "PID", "CPU", "Bellek", "Disk I/O");
                    rows = TopRows(s, a => a.MemMb);
                    break;

                case "gpu":
                {
                    double g = gpuKnown ? lastGpuVal : 0;
                    v = g;
                    DetValue.Text = gpuKnown ? Fmt.Pct(g) : Loc.T("Ölçülüyor…");
                    var card = MainGpu(sl, h);
                    if (h != null || card != null) kv.Add(KW("GPU", h != null && h.GpuName.Length > 1 ? h.GpuName : card != null ? card.Name : "-", 352));
                    kv.Add(K("Kullanım", gpuKnown ? Fmt.Pct(g) : "—"));
                    double gt = card != null && card.TempC > 0 ? card.TempC : sl.GpuTempC;
                    if (gt > 0) kv.Add(K("GPU sıcaklığı", TempText(gt)));
                    // 4.1: saat hızı, güç ve fan (NVIDIA: sürücüsünden; AMD / Intel: Windows ekran sürücüsü bildiriyorsa)
                    if (card != null)
                    {
                        if (card.CoreMhz > 0) kv.Add(K("Çekirdek saati", string.Format("{0:0} MHz", card.CoreMhz)));
                        if (card.MemMhz > 0) kv.Add(K("Bellek saati", string.Format("{0:0} MHz", card.MemMhz)));
                        if (card.PowerW > 0) kv.Add(K("Güç tüketimi", string.Format(card.PowerMaxW > 0 ? "{0:0} / {1:0} W" : "{0:0} W", card.PowerW, card.PowerMaxW)));
                        else if (card.PowerPct > 0) kv.Add(K("Güç tüketimi", Fmt.Pct(card.PowerPct)));
                    }
                    int rpm = card != null ? card.FanRpm : sl.GpuFanRpm, fan = card != null ? card.FanPct : -1;
                    if (rpm > 0 || fan >= 0) kv.Add(K("Fan hızı", (fan >= 0 ? Fmt.Pct(fan) : "") + (rpm > 0 && fan >= 0 ? "  ·  " : "") + (rpm > 0 ? rpm + " rpm" : "")));
                    if (sl.GpuMemUsedGb >= 0) kv.Add(K("Kullanılan GPU belleği", string.Format("{0:0.00} GB", sl.GpuMemUsedGb)));
                    if (sl.GpuSharedUsedGb >= 0) kv.Add(K("Kullanılan paylaşılan bellek", string.Format("{0:0.00} GB", sl.GpuSharedUsedGb)));
                    // 4.1: kartın hangi bölümü çalışıyor (Görev Yöneticisi'ndeki 3D / Kopyalama / Video çözme ... grafikleri)
                    if (card != null)
                        foreach (var en in card.Engines.OrderBy(x => EngineRank(x.Key)).ThenBy(x => x.Key, StringComparer.Ordinal).Take(6))
                            kv.Add(K(EngineName(en.Key), Fmt.Pct(en.Value)));
                    foreach (var gq in sl.Gpus)
                        if (card != null && gq != card)
                            kv.Add(KW(gq.Name, string.Join("  ·  ", new[] { gq.Util >= 0 ? Fmt.Pct(gq.Util) : null, gq.TempC > 0 ? TempText(gq.TempC) : null, gq.CoreMhz > 0 ? string.Format("{0:0} MHz", gq.CoreMhz) : null }.Where(q => q != null)), 352));
                    // Ölçüm kaynağı: NVIDIA'da sürücü (Afterburner / GPU-Z ile aynı), diğerlerinde Windows sayaçları
                    kv.Add(K("Ölçüm kaynağı", sl.GpuSource == "nvidia" ? "NVIDIA sürücüsü (NVML)" : "Windows GPU sayaçları"));
                    if (h != null)
                    {
                        if (h.GpuVramGb > 0) kv.Add(K("Ayrılmış GPU belleği", string.Format("{0:0.0} GB", h.GpuVramGb)));
                        kv.Add(K("Sürücü sürümü", h.GpuDriver));
                        kv.Add(K("Sürücü tarihi", h.GpuDriverDate));
                        kv.Add(K("Ekran", h.GpuMode));
                        for (int i = 1; i < h.Gpus.Count; i++)
                            kv.Add(KW("Ek ekran kartı", h.Gpus[i][0] + "  (" + h.Gpus[i][1] + ")", 352));
                    }
                    var mons = monitors;
                    if (mons != null)
                        for (int i = 0; i < mons.Count; i++)
                            kv.Add(KW(Loc.T("Monitör") + " " + (i + 1), mons[i][0] + "\n" + mons[i][1], 352));
                    if (!gpuKnown) kv.Add(KW("Not", "GPU kullanımı henüz okunamadı. Güncel bir ekran kartı sürücüsü gerekir.", 352));
                    var gpuMap = sl.GpuByPid;
                    var top = TopSamples(s.Samples, a => { double gv; return gpuMap.TryGetValue(a.Pid, out gv) ? gv : 0; }, AppSettings.TopN, a => gpuMap.ContainsKey(a.Pid));
                    tableTitle = "EN ÇOK GPU KULLANAN İŞLEMLER";
                    hdr = Hdr("İşlem", "PID", "GPU %", "GPU belleği");
                    rows = top.Select(a => new[]
                    {
                        a.Name, a.Pid.ToString(), Fmt.Pct1(sl.GpuByPid[a.Pid]),
                        sl.GpuMemByPid.ContainsKey(a.Pid) ? string.Format("{0:0} MB", sl.GpuMemByPid[a.Pid]) : "-"
                    }).ToList();
                    break;
                }

                case "disk":
                {
                    // Tek bir fiziksel diskin ayrıntısı (Performans'taki disk kartından açıldıysa)
                    var one = detDisk >= 0 && s.Disks != null ? s.Disks.FirstOrDefault(x => x.Index == detDisk) : null;
                    if (one != null)
                    {
                        v = one.R / 1048576.0;
                        v2 = one.W / 1048576.0;
                        DetValue.Text = Fmt.Pct(one.Active);
                        kv.Add(K("Etkin süre", Fmt.Pct(one.Active)));
                        kv.Add(K("Okuma", Fmt.Rate(one.R)));
                        kv.Add(K("Yazma", Fmt.Rate(one.W)));
                        kv.Add(K("Toplam disk hızı", Fmt.Rate(one.R + one.W)));
                        var inf = DiskInfoOf(one.Index);
                        if (inf != null)
                        {
                            kv.Add(KW("Model", inf[1], 352));
                            if (inf[3].Length > 0) kv.Add(K("Tür", inf[3]));
                            kv.Add(K("Kapasite", inf[2]));
                        }
                        kv.Add(K("Sürücüler", string.IsNullOrEmpty(one.Letters) ? "—" : one.Letters));
                        kv.Add(K("Disk numarası", one.Index.ToString()));
                        double oneT;
                        if (sl.DiskTemps != null && sl.DiskTemps.TryGetValue(one.Index, out oneT)) kv.Add(K("Sıcaklık", TempText(oneT)));
                        // 4.0: sürücü listesi "Tümü"nde zaten var; tek diskte bu diski EN ÇOK KULLANAN İŞLEMLER gösterilir
                        hdr = diskProcHdr;
                        rows = DiskProcRows(s, one.Index, kv, out tableTitle);
                        break;
                    }
                    v = s.DiskRBps / 1048576.0;
                    v2 = s.DiskWBps / 1048576.0;
                    DetValue.Text = Fmt.Rate(s.IoBps);
                    // Birden çok disk varken disk izleme "Tümü"nde de açılır: bir diske tıklayınca işlem listesi hazır olur
                    // (eskiden ancak diske tıklayınca başlıyor, ilk saniyeler boş / geç geliyordu)
                    if (s.Disks != null && s.Disks.Count >= 2) DiskMon.Use();
                    if (sl.DiskActive >= 0) kv.Add(K("Etkin süre", Fmt.Pct(sl.DiskActive)));
                    kv.Add(K("Okuma", Fmt.Rate(s.DiskRBps)));
                    kv.Add(K("Yazma", Fmt.Rate(s.DiskWBps)));
                    kv.Add(K("Toplam disk hızı", Fmt.Rate(s.DiskRBps + s.DiskWBps)));
                    if (s.DiskLatMs >= 0) kv.Add(K("Ortalama yanıt süresi", string.Format("{0:0.0} ms", s.DiskLatMs)));
                    kv.Add(K("İşlemlerin G/Ç hızı", Fmt.Rate(s.IoBps)));
                    Sample topIo = null;
                    foreach (var tio in s.Samples) if (topIo == null || tio.IoBps > topIo.IoBps) topIo = tio;
                    if (topIo != null) kv.Add(KW("En çok disk kullanan", topIo.Name + "  (" + Fmt.Rate(topIo.IoBps) + ")", 352));
                    // Birden çok disk: her diskin anlık durumu tek satırda
                    if (s.Disks != null && s.Disks.Count >= 2)
                        foreach (var dd in s.Disks)
                        {
                            double ddT;
                            string ddTemp = sl.DiskTemps != null && sl.DiskTemps.TryGetValue(dd.Index, out ddT) ? "  ·  " + TempText(ddT) : "";
                            kv.Add(KW(DiskLabel(dd), Pct(dd.Active) + "  ·  " + Loc.T("Okuma") + " " + Fmt.Rate(dd.R) + "  ·  " + Loc.T("Yazma") + " " + Fmt.Rate(dd.W) + ddTemp, 352));
                        }
                    if (h != null)
                        for (int i = 0; i < h.Disks.Count; i++)
                            kv.Add(KW("Disk " + i, h.Disks[i], 352));
                    if (DiskShowsProcs)
                    {
                        // 4.1: tek diskli bilgisayar, "İşlemler" görünümü
                        hdr = diskProcHdr;
                        rows = DiskProcRows(s, s.Disks != null && s.Disks.Count > 0 ? s.Disks[0].Index : 0, null, out tableTitle);
                        break;
                    }
                    if (NetNote.Visibility != Visibility.Collapsed) NetNote.Visibility = Visibility.Collapsed;
                    tableTitle = "SÜRÜCÜLER";
                    hdr = Hdr("Sürücü", "Okuma", "Yazma", "Doluluk", "Boş", "Toplam", "Ad", "Tür", "Biçim");
                    rows = s.Drives ?? new List<string[]>();
                    break;
                }

                default:
                    v = s.RxBps / 1024.0;
                    v2 = s.TxBps / 1024.0;
                    DetValue.Text = "↓ " + Fmt.NetRate(s.RxBps) + "    ↑ " + Fmt.NetRate(s.TxBps);
                    kv.Add(K("İndirme hızı", Fmt.NetRate(s.RxBps)));
                    kv.Add(K("Yükleme hızı", Fmt.NetRate(s.TxBps)));
                    kv.Add(K("Bağlantı hızı", s.NetSpeed));
                    kv.Add(K("Bağlantı türü", s.NetType));
                    kv.Add(KW("Bağdaştırıcı adı", s.NetName, 352));
                    kv.Add(K("IPv4 adresi", s.NetIp4));
                    kv.Add(KW("IPv6 adresi", s.NetIp6, 250));
                    kv.Add(K("MAC adresi", s.NetMac));
                    kv.Add(K("Aktif adaptör sayısı", s.Adapters.Count.ToString()));
                    if (NetMon.Running)
                    {
                        kv.Add(K("Uygulamalar ↓", Fmt.NetRate(s.NetRecvBps)));
                        kv.Add(K("Uygulamalar ↑", Fmt.NetRate(s.NetSentBps)));
                    }
                    BuildNetAdpTabs(s);
                    if (netDetMode == "app")
                    {
                        // Bağlantıların yerel IP adresinden hangi adaptörü kullandıkları bulunur
                        var ipOwner = new Dictionary<string, string>();
                        foreach (var ad in s.Adapters)
                            if (ad.Length > 7)
                                foreach (var ip in ad[7].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) ipOwner[ip] = ad[0];
                        var pidAdp = new Dictionary<int, HashSet<string>>();
                        foreach (var cn in netItems)
                        {
                            string an;
                            if (!ipOwner.TryGetValue(HostOf(cn.Local), out an)) continue;
                            HashSet<string> hs;
                            if (!pidAdp.TryGetValue(cn.Pid, out hs)) { hs = new HashSet<string>(); pidAdp[cn.Pid] = hs; }
                            hs.Add(an);
                        }
                        if ((DateTime.UtcNow - lastNet).TotalSeconds > 3) LoadNet();

                        if (netAdpFilter != null && NetMon.Running)
                        {
                            // Seçili kartın adreslerinden geçen GERÇEK trafik (işlem başına). Eskiden uygulamanın tüm
                            // trafiği, o kartta yalnızca bir UDP soketi açık diye (mDNS/SSDP) o kartın altına yazılıyordu.
                            var xAdr = new HashSet<IPAddress>();
                            foreach (var xAd in s.Adapters)
                                if (xAd[0] == netAdpFilter && xAd.Length > 7)
                                    foreach (var xIp in xAd[7].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                                    { IPAddress xPa; if (IPAddress.TryParse(xIp, out xPa)) xAdr.Add(xPa); }
                            var xCur = NetMon.TotalsFor(xAdr);
                            var xNow = DateTime.UtcNow;
                            double xSec = adpPrev != null && adpPrevKey == netAdpFilter ? Math.Max(0.2, (xNow - adpPrevAt).TotalSeconds) : 0;
                            var xNames = new Dictionary<int, string>();
                            foreach (var xSm in s.Samples) xNames[xSm.Pid] = xSm.Name;
                            var xList = new List<Tuple<string, int, double, double, long, long>>();
                            foreach (var xKv in xCur)
                            {
                                string xNm;
                                if (!xNames.TryGetValue(xKv.Key, out xNm)) continue;
                                long[] xPv;
                                double xRs = 0, xRr = 0;
                                if (xSec > 0 && adpPrev.TryGetValue(xKv.Key, out xPv))
                                {
                                    xRs = Math.Max(0, (xKv.Value[0] - xPv[0]) / xSec);
                                    xRr = Math.Max(0, (xKv.Value[1] - xPv[1]) / xSec);
                                }
                                xList.Add(Tuple.Create(xNm, xKv.Key, xRr, xRs, xKv.Value[1], xKv.Value[0]));
                            }
                            // Bu kartta kurulu bağlantısı olup henüz trafiği ölçülmemiş uygulamalar da listede (0 ile) görünür;
                            // kart seçilince liste boş kalmasın
                            var xHave = new HashSet<int>(xList.Select(xT => xT.Item2));
                            foreach (var xCn in netItems)
                            {
                                string xAn, xNm;
                                if (xHave.Contains(xCn.Pid) || !xNames.TryGetValue(xCn.Pid, out xNm)) continue;
                                if (xCn.Proto == null || !xCn.Proto.StartsWith("TCP") || string.IsNullOrEmpty(xCn.Remote)
                                    || xCn.Remote.StartsWith("0.0.0.0") || xCn.Remote.StartsWith("[::]") || xCn.Remote.StartsWith("*")) continue;
                                if (!ipOwner.TryGetValue(HostOf(xCn.Local), out xAn) || xAn != netAdpFilter) continue;
                                xHave.Add(xCn.Pid);
                                xList.Add(Tuple.Create(xNm, xCn.Pid, 0.0, 0.0, 0L, 0L));
                            }
                            adpPrev = xCur; adpPrevAt = xNow; adpPrevKey = netAdpFilter;
                            tableTitle = "BU KARTTAN GEÇEN UYGULAMA TRAFİĞİ";
                            hdr = Hdr("Uygulama", "PID", "Alınan", "Gönderilen", "Toplam alınan", "Toplam gönderilen", "Adaptör");
                            rows = xList.OrderByDescending(xT => xT.Item3 + xT.Item4).ThenByDescending(xT => xT.Item5 + xT.Item6).ThenBy(xT => xT.Item1, StringComparer.OrdinalIgnoreCase)
                                .Take(Math.Max(AppSettings.TopN, 20))
                                // İlk ölçümde hız henüz bilinmez ("-"); toplamlar açılıştan beri bilinir
                                .Select(xT => new[] { xT.Item1, xT.Item2.ToString(), xSec > 0 ? Fmt.NetRate(xT.Item3) : "-", xSec > 0 ? Fmt.NetRate(xT.Item4) : "-",
                                                      Fmt.Bytes(xT.Item5), Fmt.Bytes(xT.Item6), netAdpFilter })
                                .ToList();
                            NetNote.Visibility = Visibility.Collapsed;
                            break;
                        }

                        if (!NetMon.Running)
                        {
                            // 3.17: yönetici değilken. Uygulama başına bayt sayıları Windows'ta yalnızca yönetici izniyle (çekirdek
                            // olay izlemesi) okunabilir; eskiden tablo tamamen "—" ile doluyordu. Artık izinsiz okunabilen her şey
                            // gösterilir: kurulu bağlantı sayısı, dinleyen / UDP soketleri, en çok konuşulan uzak adres, adaptör.
                            var cNames = new Dictionary<int, string>();
                            foreach (var cSm in s.Samples) cNames[cSm.Pid] = cSm.Name;
                            var cPer = new Dictionary<int, int[]>();
                            var cRem = new Dictionary<int, Dictionary<string, int>>();
                            foreach (var cCn in netItems)
                            {
                                if (cCn.Pid <= 0) continue;
                                string cAn;
                                bool cKnown = ipOwner.TryGetValue(HostOf(cCn.Local), out cAn);
                                if (netAdpFilter != null && (!cKnown || cAn != netAdpFilter)) continue;
                                bool cUdp = cCn.Proto != null && cCn.Proto.StartsWith("UDP");
                                bool cWild = string.IsNullOrEmpty(cCn.Remote) || cCn.Remote.StartsWith("0.0.0.0") || cCn.Remote.StartsWith("[::]") || cCn.Remote.StartsWith("*");
                                int[] cE;
                                if (!cPer.TryGetValue(cCn.Pid, out cE)) { cE = new int[2]; cPer[cCn.Pid] = cE; }
                                if (cUdp || cWild) { cE[1]++; continue; }
                                cE[0]++;
                                Dictionary<string, int> cR;
                                if (!cRem.TryGetValue(cCn.Pid, out cR)) { cR = new Dictionary<string, int>(); cRem[cCn.Pid] = cR; }
                                string cH = HostOf(cCn.Remote);
                                int cN; cR.TryGetValue(cH, out cN); cR[cH] = cN + 1;
                            }
                            Func<int, string> cRemText = cPid =>
                            {
                                Dictionary<string, int> cRm;
                                if (!cRem.TryGetValue(cPid, out cRm) || cRm.Count == 0) return "-";
                                string cTop = cRm.OrderByDescending(cq => cq.Value).First().Key;
                                return cRm.Count > 1 ? cTop + "  (+" + (cRm.Count - 1) + ")" : cTop;
                            };
                            tableTitle = netAdpFilter == null ? "AĞ BAĞLANTISI OLAN UYGULAMALAR" : "BU KARTTA BAĞLANTISI OLAN UYGULAMALAR";
                            hdr = Hdr("Uygulama", "PID", "Kurulu bağlantı", "Dinleme / UDP", "Uzak adres", "Adaptör");
                            rows = cPer.Where(q => cNames.ContainsKey(q.Key))
                                .OrderByDescending(q => q.Value[0]).ThenByDescending(q => q.Value[1]).ThenBy(q => cNames[q.Key], StringComparer.OrdinalIgnoreCase)
                                .Take(Math.Max(AppSettings.TopN, 30))
                                .Select(q => new[]
                                {
                                    cNames[q.Key], q.Key.ToString(), q.Value[0].ToString(), q.Value[1].ToString(), cRemText(q.Key),
                                    pidAdp.ContainsKey(q.Key) ? string.Join(", ", pidAdp[q.Key].OrderBy(z => z)) : "-"
                                }).ToList();
                            NetNote.Visibility = Visibility.Visible;
                            UpdateNetNote();
                            break;
                        }

                        IEnumerable<Sample> src = s.Samples;
                        if (netAdpFilter != null)
                        {
                            // Yönetici değilken: yalnızca bu kartta KURULU TCP bağlantısı olan uygulamalar (hız bilinemez)
                            var xTcp = new HashSet<int>();
                            foreach (var xCn in netItems)
                            {
                                string xAn;
                                if (xCn.Proto != null && xCn.Proto.StartsWith("TCP") && ipOwner.TryGetValue(HostOf(xCn.Local), out xAn) && xAn == netAdpFilter
                                    && !string.IsNullOrEmpty(xCn.Remote) && !xCn.Remote.StartsWith("0.0.0.0") && !xCn.Remote.StartsWith("[::]") && !xCn.Remote.StartsWith("*"))
                                    xTcp.Add(xCn.Pid);
                            }
                            src = src.Where(a => xTcp.Contains(a.Pid));
                        }
                        else if (NetMon.Running)
                            src = src.Where(a => a.NetTotRecv + a.NetTotSent > 0);
                        else src = Enumerable.Empty<Sample>();

                        tableTitle = netAdpFilter == null ? "UYGULAMA BAŞINA AĞ KULLANIMI" : "BU KARTTA BAĞLANTISI OLAN UYGULAMALAR";
                        hdr = Hdr("Uygulama", "PID", "Alınan", "Gönderilen", "Toplam alınan", "Toplam gönderilen", "Adaptör");
                        rows = src.OrderByDescending(a => a.NetRecv + a.NetSent).ThenByDescending(a => a.NetTotRecv + a.NetTotSent).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                                .Take(Math.Max(AppSettings.TopN, 20))
                                .Select(a => new[]
                                {
                                    a.Name, a.Pid.ToString(),
                                    netAdpFilter != null ? "—" : Fmt.NetRate(a.NetRecv), netAdpFilter != null ? "—" : Fmt.NetRate(a.NetSent),
                                    netAdpFilter != null ? "—" : Fmt.Bytes(a.NetTotRecv), netAdpFilter != null ? "—" : Fmt.Bytes(a.NetTotSent),
                                    pidAdp.ContainsKey(a.Pid) ? string.Join(", ", pidAdp[a.Pid].OrderBy(q => q)) : "-"
                                }).ToList();
                        NetNote.Visibility = NetMon.Running || netAdpFilter != null ? Visibility.Collapsed : Visibility.Visible;
                    }
                    else
                    {
                        tableTitle = "AĞ ADAPTÖRLERİ  (satıra tıkla → uygulamalar)";
                        hdr = Hdr("Adaptör", "Alınan", "Gönderilen", "Tür", "Durum", "Hız", "IPv4");
                        rows = s.Adapters.Where(a => netShowAll || AdpMain(a)).ToList();
                        NetNote.Visibility = Visibility.Collapsed;
                    }
                    break;
            }

            DetTableTitle.Text = Loc.T(tableTitle);
            SetKv(kv);
            SetTable(detailKind == "net" ? "net-" + netDetMode + (netDetMode == "app" && !NetMon.Running ? "-conn" : "")
                   : detailKind == "disk" && DiskShowsProcs ? "disk-proc" : detailKind, hdr, rows);
            if (push) { DetChart.Push(v); if (v2 >= 0) DetChart.Push2(v2); }
        }

        void SetKv(List<KV> src)
        {
            for (int i = 0; i < src.Count; i++)
            {
                if (i < detKv.Count)
                {
                    detKv[i].Key = src[i].Key;
                    detKv[i].Value = src[i].Value;
                    detKv[i].Wide = src[i].Wide;
                    detKv[i].W = src[i].Wide ? kvFull : src[i].W;
                }
                else
                {
                    if (src[i].Wide) src[i].W = kvFull;
                    detKv.Add(src[i]);
                }
            }
            while (detKv.Count > src.Count) detKv.RemoveAt(detKv.Count - 1);
        }

        void SetTable(string key, string[] hdr, List<string[]> rows)
        {
            if (hdr == null)
            {
                DetTableCard.Visibility = Visibility.Collapsed;
                return;
            }
            DetTableCard.Visibility = Visibility.Visible;

            detKeyPid = hdr.Length > 1 && hdr[1] == "PID";
            if (detTableKey != key)
            {
                detTableKey = key;
                detHdr = hdr;
                detHiddenSig = null;
                DetGrid.Columns.Clear();
                detRows.Clear();
                int main = MainColumn(key);
                detMainCol = main;
                // Okuma + yazma / alınan + gönderilen çifti birlikte vurgulanır
                bool pair = key == "disk" || key == "disk-proc" || key == "net-adp" || key == "net-app";
                for (int i = 0; i < hdr.Length; i++)
                    DetGrid.Columns.Add(MakeDetColumn(hdr[i], i, i == main || (pair && main >= 0 && i == main + 1), FirstColMin(key)));
                FitDetColumns();
            }

            // Seçili satır (işlem / sürücü) her yenilemede korunur
            var selRow = DetGrid.SelectedItem as Row;
            string selKey = selRow == null ? null : selRow.Key;

            suppressDetSel = true;
            for (int i = 0; i < rows.Count; i++)
            {
                string k = RowKey(rows[i]);
                if (i < detRows.Count)
                {
                    if (detRows[i].Key == k) detRows[i].Update(rows[i]);
                    else
                    {
                        // Sıra değişti: satır nesnesi yerinde güncellenir (yeniden oluşturulup göz kırpmaz)
                        var nr = detRows[i];
                        nr.Key = k;
                        nr.Update(rows[i]);
                        nr.Icon = IconFor(rows[i]);
                    }
                }
                else detRows.Add(NewRow(rows[i], k));
            }
            while (detRows.Count > rows.Count) detRows.RemoveAt(detRows.Count - 1);
            if (selKey != null)
            {
                Row again = null;
                foreach (var r in detRows) if (r.Key == selKey) { again = r; break; }
                if (again != null && !ReferenceEquals(DetGrid.SelectedItem, again)) DetGrid.SelectedItem = again;
            }
            suppressDetSel = false;
            if (detailKind == "disk" && detDisk < 0) ShowDriveInfo(false);
        }

        Row NewRow(string[] r, string key)
        {
            return new Row(r) { Key = key, Icon = IconFor(r) };
        }

        ImageSource IconFor(string[] r)
        {
            int pid;
            ProcessItem it;
            if (detKeyPid && r.Length > 1 && int.TryParse(r[1], out pid) && map.TryGetValue(pid, out it)) return it.Icon;
            return null;
        }

        // Tablonun ana ölçüsü (kalın ve daha parlak gösterilir)
        static int MainColumn(string key)
        {
            switch (key)
            {
                case "cpu": return 2;
                case "ram": return 3;
                case "gpu": return 2;
                case "disk": return 1;
                case "disk-proc": return 2;
                case "net-app": return 2;
                case "net-app-conn": return 2;
                case "net-adp": return 1;
                default: return -1;
            }
        }

        // Sütun başlığına göre renk (Türkçe kaynak adları)
        static string ColumnColor(string h)
        {
            switch (h)
            {
                case "PID": return "TextDim";
                case "CPU": return "cCpu";
                case "Bellek": return "cRam";
                case "Disk I/O": case "Doluluk": case "Okuma": return "cDisk";
                case "Yazma": return "cDisk2";                          // grafikteki kesik çizginin rengi
                case "GPU %": case "GPU belleği": return "cGpu";
                case "Alınan": case "İndirme": return "cNet";
                case "Gönderilen": case "Yükleme": return "cNet2";
                case "Toplam alınan": case "Toplam gönderilen": return "vNet";
                case "Adaptör": case "Tür": case "Biçim": return "vType";
                case "Hız": case "IPv4": case "Ad": case "Uzak adres": return "Text2";
                case "Kurulu bağlantı": return "cNet";
                case "Dinleme / UDP": return "TextDim";
                case "Boş": return "hGreen";
                case "Toplam": return "vThread";
                case "Toplam okunan": case "Toplam yazılan": return "Text2";
                default: return "Text";
            }
        }

        int detMainCol = -1;
        string[] detHdr;
        string detHiddenSig;

        // Tablo dar kaldığında sağdaki az önemli sütunlar geçici olarak gizlenir (ad ve ana ölçü her zaman görünür);
        // böylece yazılar kesilmez, yatay kaydırmaya da gerek kalmaz.
        // Tablo dar kaldığında sağdaki sütunlar satırdan çıkar ama KAYBOLMAZ: her satırın altında küçük bir
        // ikinci satırda "Başlık değer" olarak görünür. Böylece her pencere boyutunda tüm sütunlar okunur.
        // (Eskiden gizlenen sütunlar yalnızca pencere büyütülünce görünüyordu.)
        void FitDetColumns()
        {
            if (DetGrid.Columns.Count == 0) return;
            double avail = DetGrid.ActualWidth - 22;
            if (avail <= 50) return;
            foreach (var c in DetGrid.Columns) c.Visibility = Visibility.Visible;
            Func<double> used = () => DetGrid.Columns.Where(c => c.Visibility == Visibility.Visible).Sum(c => ColumnFit.Wish(c));
            for (int i = DetGrid.Columns.Count - 1; i >= 1 && used() > avail; i--)
            {
                if (i == detMainCol) continue;
                if (DetGrid.Columns.Count(c => c.Visibility == Visibility.Visible) <= 2) break;
                DetGrid.Columns[i].Visibility = Visibility.Collapsed;
            }
            ColumnFit.Refresh(DetGrid);
            UpdateHiddenDetails();
        }

        void SetDetRowWidth()
        {
            double w = Math.Max(120, DetGrid.ActualWidth - (detKeyPid ? 44 : 14) - 10 - 22);
            object cur = Resources["DetRowW"];
            if (!(cur is double) || Math.Abs((double)cur - w) > 0.5) Resources["DetRowW"] = w;
        }

        void UpdateHiddenDetails()
        {
            SetDetRowWidth();
            var hidden = new List<int>();
            for (int i = 0; i < DetGrid.Columns.Count; i++)
                if (DetGrid.Columns[i].Visibility != Visibility.Visible) hidden.Add(i);
            string sig = detTableKey + ":" + string.Join(",", hidden);
            if (sig == detHiddenSig) return;
            detHiddenSig = sig;
            if (hidden.Count == 0 || detHdr == null)
            {
                DetGrid.RowDetailsVisibilityMode = DataGridRowDetailsVisibilityMode.Collapsed;
                DetGrid.RowDetailsTemplate = null;
                return;
            }
            // Satır altı: [Başlık değer]  [Başlık değer] ... (dar alanda alt satıra kayar)
            var wp = new FrameworkElementFactory(typeof(WrapPanel));
            wp.SetValue(FrameworkElement.MarginProperty, new Thickness(detKeyPid ? 44 : 14, 0, 10, 7));
            // Genişlik tablonunkiyle sınırlı: yoksa satır altı tek satırda sağa uzayıp kayboluyordu
            wp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            wp.SetResourceReference(FrameworkElement.MaxWidthProperty, "DetRowW");
            wp.SetValue(UIElement.IsHitTestVisibleProperty, false);
            foreach (int i in hidden)
            {
                if (i >= detHdr.Length) continue;
                var sp = new FrameworkElementFactory(typeof(StackPanel));
                sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
                sp.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 16, 1));
                var lab = new FrameworkElementFactory(typeof(TextBlock));
                lab.SetValue(TextBlock.TextProperty, Loc.L(detHdr[i]));
                lab.SetValue(TextBlock.FontSizeProperty, 11.0);
                lab.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 5, 0));
                lab.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
                var val = new FrameworkElementFactory(typeof(TextBlock));
                val.SetBinding(TextBlock.TextProperty, new Binding("[" + i + "]") { Mode = BindingMode.OneWay });
                val.SetValue(TextBlock.FontSizeProperty, 11.5);
                val.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
                val.SetValue(TextBlock.MaxWidthProperty, 360.0);
                val.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                val.SetResourceReference(TextBlock.ForegroundProperty, ColumnColor(detHdr[i]));
                sp.AppendChild(lab);
                sp.AppendChild(val);
                wp.AppendChild(sp);
            }
            DetGrid.RowDetailsTemplate = new DataTemplate { VisualTree = wp };
            DetGrid.RowDetailsVisibilityMode = DataGridRowDetailsVisibilityMode.Visible;
        }

        static double DetColWidth(string h)
        {
            switch (h)
            {
                case "PID": return 72;
                case "CPU": case "GPU %": case "Biçim": return 82;
                case "Doluluk": return 120;
                case "Okuma": case "Yazma": return 98;
                case "Bellek": case "Tür": case "Boş": case "Toplam": case "I/O": return 100;
                case "Durum": return 140;
                case "Disk I/O": case "GPU belleği": case "Hız": return 108;
                case "Alınan": case "Gönderilen": case "İndirme": case "Yükleme": return 110;
                case "Toplam alınan": case "Toplam gönderilen": return 135;
                case "IPv4": return 130;
                case "Ad": case "Adaptör": return 150;
                default: return Math.Max(90, h.Length * 8 + 30);
            }
        }

        // İlk sütunun en küçük genişliği: sürücü harfi kısa, adaptör adı orta, işlem adı (simgeyle) uzun
        static double FirstColMin(string key)
        {
            switch (key)
            {
                case "disk": return 74;
                case "net-adp": return 130;
                default: return 170;
            }
        }

        DataGridColumn MakeDetColumn(string h, int i, bool main, double firstMin)
        {
            // İlk sütun kalan alanı alır (en az 170 px); diğerleri başlığa ve tipik değere göre sabit genişlikte.
            // Alan yetmezse tablo yatay kayar, yazılar "…" olup kaybolmaz.
            var width = i == 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(DetColWidth(h));
            if (i == 0)
            {
                // İlk sütun: simge + kalın ad (ad kalan genişliği alır, sığmazsa "…")
                var sp = new FrameworkElementFactory(typeof(NameRow));
                sp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                var img = new FrameworkElementFactory(typeof(Image));
                img.SetBinding(Image.SourceProperty, new Binding("Icon"));
                img.SetValue(FrameworkElement.WidthProperty, 16.0);
                img.SetValue(FrameworkElement.HeightProperty, 16.0);
                img.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
                img.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                var tb = new FrameworkElementFactory(typeof(TextBlock));
                tb.SetBinding(TextBlock.TextProperty, new Binding("[0]"));
                tb.SetResourceReference(FrameworkElement.StyleProperty, "CellName");
                tb.SetBinding(FrameworkElement.ToolTipProperty, new Binding("[0]"));
                sp.AppendChild(img);
                sp.AppendChild(tb);
                return new DataGridTemplateColumn
                {
                    Header = Loc.L(h),
                    CellTemplate = new DataTemplate { VisualTree = sp },
                    Width = width,
                    MinWidth = firstMin,
                    CanUserSort = false
                };
            }
            if (h == "Doluluk")
            {
                // Doluluk: yüzde + ince çubuk (%75 üstü sarı, %90 üstü kırmızı)
                var dp = new FrameworkElementFactory(typeof(DockPanel));
                dp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                dp.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0));
                var tx = new FrameworkElementFactory(typeof(TextBlock));
                tx.SetBinding(TextBlock.TextProperty, new Binding("[" + i + "]"));
                tx.SetValue(DockPanel.DockProperty, Dock.Left);
                tx.SetValue(FrameworkElement.MinWidthProperty, 38.0);
                tx.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
                tx.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                tx.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
                tx.SetResourceReference(TextBlock.ForegroundProperty, "Text");
                var pb = new FrameworkElementFactory(typeof(ProgressBar));
                pb.SetResourceReference(FrameworkElement.StyleProperty, "UsageBar");
                // ProgressBar.Value varsayılan olarak çift yönlü bağlanır; satır salt okunur olduğu için tek yön zorunlu
                pb.SetBinding(ProgressBar.ValueProperty, new Binding("[" + i + "]") { Converter = PctConv.I, Mode = BindingMode.OneWay });
                pb.SetBinding(Control.ForegroundProperty, new Binding("[" + i + "]") { Converter = UsageBrushConv.I, Mode = BindingMode.OneWay });
                pb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                dp.AppendChild(tx);
                dp.AppendChild(pb);
                return new DataGridTemplateColumn
                {
                    Header = Loc.L(h),
                    CellTemplate = new DataTemplate { VisualTree = dp },
                    Width = width,
                    MinWidth = Math.Round(DetColWidth(h) * 0.85),
                    CanUserSort = false
                };
            }
            var st = new Style(typeof(TextBlock));
            st.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            st.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            st.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding("Text") { RelativeSource = RelativeSource.Self }));
            st.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(ColumnColor(h))));
            if (main)
            {
                st.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold));
                st.Setters.Add(new Setter(TextBlock.FontSizeProperty, 13.0));
            }
            else if (h != "PID") st.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            return new DataGridTextColumn
            {
                Header = Loc.L(h),
                Binding = new Binding("[" + i + "]"),
                Width = width,
                MinWidth = Math.Round(DetColWidth(h) * 0.85),    // değer sığmazsa sütun gizlenir, "…" ile kesilmez
                CanUserSort = false,
                ElementStyle = st
            };
        }

        string RowKey(string[] r)
        {
            return detKeyPid && r.Length > 1 ? r[0] + "|" + r[1] : (r.Length > 0 ? r[0] : "");
        }

        static string HostOf(string local)
        {
            if (string.IsNullOrEmpty(local)) return "";
            string h = local;
            int i = h.LastIndexOf(':');
            if (h.StartsWith("[")) { int j = h.IndexOf(']'); h = j > 0 ? h.Substring(1, j - 1) : h; }
            else if (i > 0) h = h.Substring(0, i);
            int pc = h.IndexOf('%');
            return pc > 0 ? h.Substring(0, pc) : h;
        }

        // Adaptör sekmeleri: Tümü + her ağ kartı (yalnızca Uygulamalar görünümünde)
        Dictionary<int, long[]> adpPrev;
        DateTime adpPrevAt;
        string adpPrevKey;

        bool netShowAll;     // sanal / boşta ağ kartları da gösterilsin mi

        // Asıl kartlar: fiziksel ya da internete çıkan (ayrıştırma Collect'te, 8. sıra)
        static bool AdpMain(string[] a) { return a.Length <= 8 || a[8] == "1"; }

        void BuildNetAdpTabs(Snapshot s)
        {
            var all = s.Adapters ?? new List<string[]>();
            int hidden = all.Count(a => !AdpMain(a));
            bool app = netDetMode == "app";
            bool show = detailKind == "net" && (app || hidden > 0);
            NetAdpBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            var list = all.Where(a => netShowAll || AdpMain(a) || a[0] == netAdpFilter).ToList();
            string sig = app + "|" + netShowAll + "|" + hidden + "|" + string.Join("|", list.Select(a => a[0]));
            if (sig == netTabSig) return;
            netTabSig = sig;
            if (netAdpFilter != null && !all.Any(a => a[0] == netAdpFilter)) netAdpFilter = null;
            suppressTab = true;
            NetAdpTabs.Children.Clear();
            if (app)
            {
                var names = new List<string> { "" };
                names.AddRange(list.Select(a => a[0]));
                foreach (var n in names)
                {
                    var rb = new RadioButton
                    {
                        GroupName = "NetAdp",
                        Tag = n,
                        Content = new TextBlock { Text = n.Length == 0 ? Loc.T("Tümü") : n, MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis },
                        ToolTip = n.Length == 0 ? null : n,
                        Margin = new Thickness(0, 0, 6, 0),
                        IsChecked = (netAdpFilter ?? "") == n
                    };
                    rb.SetResourceReference(FrameworkElement.StyleProperty, "SegBtn");
                    rb.Checked += NetAdp_Checked;
                    NetAdpTabs.Children.Add(rb);
                }
            }
            if (hidden > 0)
            {
                var tb = new Button
                {
                    Content = netShowAll ? Loc.T("Sanal kartları gizle") : string.Format(Loc.T("+{0} sanal / boşta kart"), hidden),
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0),
                    ToolTip = Loc.T("Hyper-V, VMware, VPN gibi sanal ya da internete çıkmayan ağ kartları")
                };
                tb.Click += NetVirt_Click;
                NetAdpTabs.Children.Add(tb);
            }
            suppressTab = false;
        }

        void NetVirt_Click(object sender, RoutedEventArgs e)
        {
            netShowAll = !netShowAll;
            netTabSig = "";
            if (lastSnap != null && detailKind == "net") UpdateDetail(lastSnap, false);
        }

        // Fare tekerleği kart şeridini yatay kaydırır
        void NetAdpBar_Wheel(object sender, MouseWheelEventArgs e)
        {
            NetAdpBar.ScrollToHorizontalOffset(NetAdpBar.HorizontalOffset - e.Delta / 3.0);
            e.Handled = NetAdpBar.ScrollableWidth > 0;
        }

        void NetAdp_Checked(object sender, RoutedEventArgs e)
        {
            if (suppressTab) return;
            string t = (string)((RadioButton)sender).Tag;
            netAdpFilter = t.Length == 0 ? null : t;
            if (lastSnap != null && detailKind == "net") UpdateDetail(lastSnap, false);
        }

        // Ağ ayrıntısı: Adaptörler / Uygulamalar sekmeleri
        void NetTab_Checked(object sender, RoutedEventArgs e)
        {
            if (suppressTab) return;
            netDetMode = (string)((RadioButton)sender).Tag;
            if (lastSnap != null && detailKind == "net") UpdateDetail(lastSnap, false);
        }

        // Adaptör satırına tıklayınca uygulama başına kullanım açılır
        void DetGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressDetSel) return;
            var row = DetGrid.SelectedItem as Row;
            if (detailKind == "net" && netDetMode == "adp" && row != null)
            {
                // Adaptör satırı: o adaptörü süzgeç yapıp Uygulamalar görünümüne geç
                netAdpFilter = row[0];
                netTabSig = "";
                DetGrid.SelectedItem = null;
                NetTabApp.IsChecked = true;
                return;
            }
            if (detailKind == "disk" && !DiskShowsProcs)        // işlem listesinde satır sürücü değildir
            {
                driveSel = row == null ? null : row[0];
                ShowDriveInfo(true);
            }
        }

        // "En çok kullanan" tablosunda bir satıra çift tıklayınca o işlem İşlemler sekmesinde seçilir
        void DetGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (!detKeyPid || FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null) return;
            var row = DetGrid.SelectedItem as Row;
            int pid;
            if (row == null || !int.TryParse(row[1], out pid)) return;
            RevealProc(pid);
        }

        // İşlemler sekmesine geçip işlemi seçer: süzgeçler temizlenir, daraltılmış üst gruplar açılır
        bool RevealProc(int pid)
        {
            ProcessItem it;
            if (!map.TryGetValue(pid, out it)) return false;
            SearchBox.Text = "";
            typeFilter = "all";
            TypeAll.IsChecked = true;
            if (it.TreeHidden)
            {
                for (var p = it.TreeParent; p != null; p = p.TreeParent) p.IsExpanded = true;
                UpdateTreeVisibility();
            }
            GoPage("proc");
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ProcGrid.SelectedItem = it;
                ProcGrid.ScrollIntoView(it);
                ProcGrid.Focus();
            }), DispatcherPriority.Background);
            return true;
        }

        // ---- Ayrıntı tablosu sağ tık menüsü ----
        void DetGrid_CtxOpening(object sender, ContextMenuEventArgs e)
        {
            var rowEl = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
            var row = rowEl == null ? null : rowEl.Item as Row;
            if (row == null) { e.Handled = true; return; }
            var cm = DetGrid.ContextMenu;
            cm.Items.Clear();

            if (detKeyPid)
            {
                int pid;
                ProcessItem it;
                if (!int.TryParse(row[1], out pid) || !map.TryGetValue(pid, out it)) { e.Handled = true; return; }
                cm.Items.Add(new MenuItem { Header = it.Name + "  (PID " + pid + ")", IsEnabled = false, FontWeight = FontWeights.SemiBold });
                cm.Items.Add(new Separator());
                AddDetItem(cm, "İşlemler sekmesinde göster", null, (a, b) => RevealProc(pid), "Çift tık");
                cm.Items.Add(new Separator());
                AddDetItem(cm, "Görevi sonlandır", it, EndTask_Click, "Del");
                AddDetItem(cm, "İşlem ağacını sonlandır", it, EndTree_Click, null);
                AddDetItem(cm, suspended.Contains(pid) ? "Devam ettir" : "Duraklat (askıya al)", it, SuspendToggle_Click, null);
                var pr = new MenuItem { Header = Loc.L("Öncelik") + "   (" + it.Priority + ")" };
                foreach (var t in new[] { new[] { "Gerçek zamanlı", "RealTime" }, new[] { "Yüksek", "High" }, new[] { "Normalin üstü", "AboveNormal" },
                                          new[] { "Normal", "Normal" }, new[] { "Normalin altı", "BelowNormal" }, new[] { "Düşük", "Idle" } })
                {
                    var mi = new MenuItem { Header = Loc.L(t[0]), Tag = t[1], IsCheckable = true, IsChecked = it.Priority == Loc.T(t[0]) };
                    mi.Click += (a, b) => RunFor(it, () => Priority_Click(a, b));
                    pr.Items.Add(mi);
                }
                cm.Items.Add(pr);
                cm.Items.Add(new Separator());
                AddDetItem(cm, "Dosya konumunu aç", it, OpenLoc_Click, null);
                AddDetItem(cm, "Özellikler", it, FileProps_Click, null);
                AddDetItem(cm, "Ağ bağlantılarını göster", it, ShowConns_Click, null);
                AddDetItem(cm, "Hizmetlere git", it, GoServices_Click, null);
                AddDetItem(cm, "İnternette ara", it, WebSearch_Click, null);
                cm.Items.Add(new Separator());
                AddDetItem(cm, "Adı kopyala", it, CopyName_Click, null);
                AddDetItem(cm, "Yolu kopyala", it, CopyPath_Click, null);
            }
            else if (detailKind == "disk")
            {
                driveSel = row[0];
                cm.Items.Add(new MenuItem { Header = row[0], IsEnabled = false, FontWeight = FontWeights.SemiBold });
                cm.Items.Add(new Separator());
                AddDetItem(cm, "Sürücüyü aç", null, DriveOpen_Click, null);
                AddDetItem(cm, "Özellikler", null, DriveProps_Click, null);
                AddDetItem(cm, "Disk Temizleme", null, DriveClean_Click, null);
                AddDetItem(cm, "Yolu kopyala", null, DriveCopy_Click, null);
            }
            else if (detailKind == "net" && netDetMode == "adp")
            {
                string name = row[0];
                cm.Items.Add(new MenuItem { Header = name, IsEnabled = false, FontWeight = FontWeights.SemiBold });
                cm.Items.Add(new Separator());
                AddDetItem(cm, "Bu adaptörü kullanan uygulamalar", null, (a, b) =>
                {
                    netAdpFilter = name; netTabSig = ""; NetTabApp.IsChecked = true;
                }, null);
                AddDetItem(cm, "IP adresini kopyala", null, (a, b) => Copy(row[6]), null);
                AddDetItem(cm, "Ağ bağlantıları paneli", null, (a, b) =>
                {
                    try { Process.Start(new ProcessStartInfo("ncpa.cpl") { UseShellExecute = true }); } catch { }
                }, null);
            }
            else { e.Handled = true; return; }
        }

        // Sağ tık satırı seçer ama adaptör satırındaki "uygulamalara geç" davranışını tetiklemez
        void DetGrid_RightClick(object sender, MouseButtonEventArgs e)
        {
            var row = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
            if (row == null) return;
            suppressDetSel = detailKind == "net";
            try { row.IsSelected = true; }
            finally { suppressDetSel = false; }
        }

        void AddDetItem(ContextMenu cm, string header, ProcessItem target, RoutedEventHandler action, string gesture)
        {
            var mi = new MenuItem { Header = Loc.L(header), InputGestureText = gesture ?? "" };
            mi.Click += (a, b) =>
            {
                if (target == null) action(a, b);
                else RunFor(target, () => action(a, b));
            };
            cm.Items.Add(mi);
        }

        // İşlem menüsünün komutunu, seçili işlem yerine verilen işlem için çalıştırır
        void RunFor(ProcessItem it, Action act)
        {
            selOverride = it;
            try { act(); }
            finally { selOverride = null; }
        }

        // ---- Ayrıntı sayfası düzeni: geniş pencerede yan yana, dar pencerede alt alta ----
        bool detStacked;

        void DetBody_SizeChanged(object sender, SizeChangedEventArgs e) { LayoutDetBody(false); FitDetDisks(); }

        // Disk kutucukları sayfa genişliğine göre tek sıraya (gerekirse iki sıraya) dizilir; her kutu en az ~190 px
        void FitDetDisks()
        {
            int n = DetDisks.Children.Count;
            if (n == 0) return;
            int cols = Math.Max(1, Math.Min(n, (int)Math.Floor(Math.Max(200, PageDetail.ActualWidth) / 190)));
            if (DetDisks.Columns != cols) DetDisks.Columns = cols;
        }

        // Grafik, sayfa yüksekliğinin yaklaşık üçte biri (en az 200, en çok 340 px)
        void SetDetChartHeight()
        {
            if (detailKind == "cpu" && detAllCores) { LayoutCores(); return; }
            double ph = PageDetail.ActualHeight;
            // Disk kutucukları görünüyorsa onların yeri düşülür; alttaki bilgilere yeterince yer kalsın
            if (DetDisks.Visibility == Visibility.Visible) ph -= DetDisks.ActualHeight > 0 ? DetDisks.ActualHeight + 10 : 118;
            double h = ph > 0 ? Math.Max(190, Math.Min(340, ph * 0.36)) : 230;
            if (Math.Abs(DetChartCard.Height - h) > 2) DetChartCard.Height = h;
        }

        void LayoutDetBody(bool force)
        {
            double w = DetBody.ActualWidth;
            if (w <= 0) return;
            // Bilgiler ve tablo yarı yarıya yan yana; yalnızca çok dar alanda alt alta geçilir
            bool stack = w < 600;
            if (stack == detStacked && !force) return;
            detStacked = stack;
            if (stack)
            {
                DetCol0.Width = new GridLength(1, GridUnitType.Star);
                DetCol1.Width = new GridLength(0);
                DetRow0.Height = new GridLength(0.8, GridUnitType.Star);
                DetRow1.Height = new GridLength(1.2, GridUnitType.Star);
                Grid.SetColumn(DetTableCard, 0);
                Grid.SetRow(DetTableCard, 1);
            }
            else
            {
                DetCol0.Width = new GridLength(1, GridUnitType.Star);
                DetCol1.Width = new GridLength(1, GridUnitType.Star);
                DetRow0.Height = new GridLength(1, GridUnitType.Star);
                DetRow1.Height = new GridLength(0);
                Grid.SetColumn(DetTableCard, 1);
                Grid.SetRow(DetTableCard, 0);
            }
            FadeIn(DetBody);
            LayoutKv();
        }

        // ---- Sürücü ayrıntıları ----
        readonly ObservableCollection<KV> driveKv = new ObservableCollection<KV>();

        sealed class DriveInfoRow { public string Title = "", Sub = ""; public List<KV> Kv = new List<KV>(); }

        static string DriveKind(DriveType t)
        {
            switch (t)
            {
                case DriveType.Fixed: return Loc.T("Sabit disk");
                case DriveType.Removable: return Loc.T("Çıkarılabilir disk");
                case DriveType.Network: return Loc.T("Ağ sürücüsü");
                case DriveType.CDRom: return "CD / DVD";
                case DriveType.Ram: return "RAM disk";
                default: return "—";
            }
        }

        static DriveInfoRow ReadDriveInfo(string root)
        {
            var r = new DriveInfoRow { Title = root };
            Action<string, string> add = (k, v) => r.Kv.Add(new KV { Key = Loc.T(k), Value = v });
            try
            {
                var di = new DriveInfo(root);
                bool ready = di.IsReady;
                if (ready && di.VolumeLabel.Length > 0) r.Title += "   " + di.VolumeLabel;
                r.Sub = DriveKind(di.DriveType) + (ready ? "  ·  " + di.DriveFormat : "");
                add("Kök yol", di.RootDirectory.FullName);
                add("Tür", DriveKind(di.DriveType));
                if (!ready) { add("Durum", Loc.T("Hazır değil")); return r; }
                add("Biçim", di.DriveFormat);
                add("Toplam", Fmt.Bytes(di.TotalSize));
                add("Kullanılan", Fmt.Bytes(di.TotalSize - di.TotalFreeSpace));
                add("Boş", Fmt.Bytes(di.TotalFreeSpace));
                add("Kullanıcıya açık boş alan", Fmt.Bytes(di.AvailableFreeSpace));
                var lab = new StringBuilder(261); var fs = new StringBuilder(261);
                uint ser, mc, fl;
                if (Native.GetVolumeInformation(di.RootDirectory.FullName, lab, 261, out ser, out mc, out fl, fs, 261))
                {
                    add("Birim seri no", (ser >> 16).ToString("X4") + "-" + (ser & 0xFFFF).ToString("X4"));
                    add("Sıkıştırma", Loc.T((fl & 0x10) != 0 ? "Destekleniyor" : "Yok"));
                    add("Şifreleme (EFS)", Loc.T((fl & 0x20000) != 0 ? "Destekleniyor" : "Yok"));
                    add("Salt okunur", Loc.T((fl & 0x80000) != 0 ? "Evet" : "Hayır"));          // FILE_READ_ONLY_VOLUME
                    add("En uzun dosya adı", mc.ToString());
                }
            }
            catch (Exception ex) { add("Hata", ex.Message); }
            return r;
        }

        async void ShowDriveInfo(bool reset)
        {
            if (DriveKv.ItemsSource == null) DriveKv.ItemsSource = driveKv;
            if (detailKind != "disk" || string.IsNullOrEmpty(driveSel))
            {
                if (DriveCard.Visibility != Visibility.Collapsed) { DriveCard.Visibility = Visibility.Collapsed; SizeDriveCard(); }
                return;
            }
            UpdateDriveLive();                          // okuma / yazma ve doluluk her ölçümde
            if (!reset && (DateTime.UtcNow - driveInfoAt).TotalSeconds < 3) return;
            driveInfoAt = DateTime.UtcNow;
            string root = driveSel;
            // 4.1: sürücü bilgisi arka planda okunur. Uyuyan sabit disk ya da yanıt vermeyen ağ sürücüsü birkaç saniye bekletebilir;
            // eskiden bu sürede pencere donuyordu.
            DriveInfoRow r;
            try { r = await Task.Run(() => ReadDriveInfo(root)); }
            catch { return; }
            if (driveSel != root || detailKind != "disk") return;          // bu arada başka sürücü / sayfa seçildi
            DriveTitle.Text = r.Title;
            DriveSub.Text = r.Sub;
            var kv = r.Kv;
            for (int i = 0; i < kv.Count; i++)
            {
                if (i < driveKv.Count) { driveKv[i].Key = kv[i].Key; driveKv[i].Value = kv[i].Value; }
                else driveKv.Add(kv[i]);
            }
            while (driveKv.Count > kv.Count) driveKv.RemoveAt(driveKv.Count - 1);
            bool wasHidden = DriveCard.Visibility != Visibility.Visible;
            DriveCard.Visibility = Visibility.Visible;
            SizeDriveCard();
            // Satır yükseklikleri yerleşimden sonra kesinleşir: bir kez daha ölç (tablonun üstü kesilmesin)
            if (wasHidden) _ = Dispatcher.BeginInvoke(new Action(() => { if (DriveCard.Visibility == Visibility.Visible) SizeDriveCard(); }), DispatcherPriority.Loaded);
            if (wasHidden)
            {
                DriveScroll.ScrollToTop();
                FadeIn(DriveCard);
            }
        }

        // Seçili sürücünün tablodaki satırından canlı değerler (tablo gizliyken de güncel kalır)
        void UpdateDriveLive()
        {
            Row r = null;
            foreach (var x in detRows) if (x.Key == driveSel) { r = x; break; }
            if (r == null) return;
            DriveRead.Text = r[1];
            DriveWrite.Text = r[2];
            double pct = PctConv.Parse(r[3]);
            if (Math.Abs(DriveBar.Value - pct) > 0.01) DriveBar.Value = pct;
            DriveBar.Foreground = UsageBrushConv.For(pct);
            string sp = string.Format(Loc.T("%{0:0} dolu   ·   {1} boş / {2}"), pct, r[4], r[5]);
            if (DriveSpace.Text != sp) DriveSpace.Text = sp;
            if (driveFull) DetTableTitle.Text = Loc.T("SÜRÜCÜLER") + "  ›  " + driveSel;
        }

        // Seçili sürücüye yeniden tıklayınca ayrıntılar kapanır
        void DetGrid_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (detailKind != "disk") return;
            var row = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
            if (row != null && row.IsSelected && e.ClickCount == 1)
            {
                DetGrid.SelectedItem = null;          // SelectionChanged → driveSel = null → kart kapanır
                e.Handled = true;
            }
        }

        void DriveClose_Click(object sender, RoutedEventArgs e) { DetGrid.SelectedItem = null; driveSel = null; ShowDriveInfo(true); }

        // Sürücü ayrıntısı açıkken:
        //  • Alan yetiyorsa tablo yalnızca satırları kadar yer kaplar, altındaki alanın tamamı ayrıntı kartına kalır.
        //  • Alan yetmiyorsa (küçük pencere) ayrıntı kartı tablonun yerini alır; ‹ düğmesiyle listeye dönülür.
        //    Eskiden tablo ile kart aynı dar alanı paylaşıyor, kart birkaç satırlık bir şeride sıkışıyordu.
        bool driveFull;

        void DetTableArea_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.HeightChanged && DriveCard.Visibility == Visibility.Visible) SizeDriveCard();
        }

        void SizeDriveCard()
        {
            bool open = DriveCard.Visibility == Visibility.Visible;
            if (!open)
            {
                DetGrid.Visibility = Visibility.Visible;
                DetGrid.ClearValue(FrameworkElement.MaxHeightProperty);
                DetGridRow.Height = new GridLength(1, GridUnitType.Star);
                DriveRow.Height = GridLength.Auto;
                if (driveFull)
                {
                    driveFull = false;
                    if (detailKind == "disk") { DetTableTitle.Text = Loc.T("SÜRÜCÜLER"); FadeIn(DetGrid); }
                }
                return;
            }
            double area = DetTableArea.ActualHeight;
            // Gerçek yükseklikler: satırlar altlarında gizli sütun satırı taşıyabilir (sabit 40 px varsayımı satırı kesiyordu)
            double headH = 40, rowsH = 0;
            var hp = FindChild<System.Windows.Controls.Primitives.DataGridColumnHeadersPresenter>(DetGrid, null);
            if (hp != null && hp.ActualHeight > 10) headH = hp.ActualHeight;
            for (int ri = 0; ri < DetGrid.Items.Count; ri++)
            {
                var rc = DetGrid.ItemContainerGenerator.ContainerFromIndex(ri) as DataGridRow;
                rowsH += rc != null && rc.ActualHeight > 10 ? rc.ActualHeight : (detHiddenSig != null && detHiddenSig.EndsWith(":") ? 40 : 64);
            }
            if (DetGrid.Items.Count == 0) rowsH = 40;
            double need = headH + rowsH + 8;
            // Kart için en az ~240 px kalmıyorsa tablo gizlenir (küçük sıçramalar olmasın diye 20 px pay)
            double room = area - need;
            bool full = area > 0 && (driveFull ? room < 260 : room < 240);
            bool changed = full != driveFull;
            driveFull = full;
            if (full)
            {
                DetGrid.Visibility = Visibility.Collapsed;
                DetGridRow.Height = new GridLength(0);
            }
            else
            {
                DetGrid.Visibility = Visibility.Visible;
                DetGrid.MaxHeight = Math.Max(90, need);
                DetGridRow.Height = GridLength.Auto;
            }
            DriveRow.Height = new GridLength(1, GridUnitType.Star);
            DriveBack.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
            DriveX.Visibility = full ? Visibility.Collapsed : Visibility.Visible;
            if (detailKind == "disk")
                DetTableTitle.Text = full ? Loc.T("SÜRÜCÜLER") + "  ›  " + driveSel : Loc.T("SÜRÜCÜLER");
            if (changed && !full) FadeIn(DetGrid);
        }

        void DriveOpen_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(driveSel)) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + driveSel + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { ShowErr(ex, "Sürücü açılamadı"); }
        }

        void DriveProps_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(driveSel)) return;
            try { Native.ShowFileProperties(driveSel, new WindowInteropHelper(this).Handle); }
            catch (Exception ex) { ShowErr(ex, "Özellikler açılamadı"); }
        }

        void DriveCopy_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(driveSel)) return;
            try { Clipboard.SetText(driveSel); } catch { }
        }

        void DriveClean_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(driveSel)) return;
            try { Process.Start(new ProcessStartInfo("cleanmgr.exe", "/d " + driveSel.Substring(0, 1)) { UseShellExecute = true }); }
            catch (Exception ex) { ShowErr(ex, "Disk Temizleme açılamadı"); }
        }

        // ======================= SİSTEM (CPU-Z benzeri) =======================
        Border SysCard(string title, string colorKey, double width, IEnumerable<string[]> rows)
        {
            var card = new Border { Width = width, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(16, 12, 16, 10) };
            card.SetResourceReference(Border.StyleProperty, "Card");
            var sp = new StackPanel();
            var head = new TextBlock { Text = Loc.Lang == "en" ? Loc.T(title).ToUpperInvariant() : Loc.T(title).ToUpper(new System.Globalization.CultureInfo("tr-TR")), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
            head.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
            sp.Children.Add(head);
            foreach (var r in rows)
            {
                bool live = r.Length > 2 && r[2] != null;
                if (!live && (r[1] == null || r[1].Length == 0 || r[1] == "-")) continue;
                var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var k = new TextBlock { Text = Loc.T(r[0]), FontSize = 11.5 };
                k.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
                var val = new TextBlock { Text = Loc.T(r[1]), FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
                val.SetResourceReference(TextBlock.ForegroundProperty, "Text");
                Grid.SetColumn(val, 1);
                g.Children.Add(k); g.Children.Add(val);
                sp.Children.Add(g);
                if (r.Length > 2 && r[2] != null) sysLive[r[2]] = val;
            }
            card.Child = sp;
            return card;
        }

        void BuildSys(Snapshot s)
        {
            var h = hw ?? new HwInfo();
            SysPanel.Children.Clear();
            sysLive.Clear();
            const double W = 400;

            SysPanel.Children.Add(SysCard("Sistem", "cCpu", W, new[]
            {
                new[] { "Model", h.PcModel },
                new[] { "İşletim sistemi", h.OsName },
                new[] { "Sürüm", h.OsVersion },
                new[] { "Mimari", h.OsArch },
                new[] { "Kurulum tarihi", h.OsInstall },
                new[] { "Bilgisayar adı", h.MachineName },
                new[] { "Kullanıcı", h.UserName },
                new[] { "Güvenli önyükleme", h.SecureBoot },
                new[] { "Açık kalma süresi", "", "uptime" },
            }));
            SysPanel.Children.Add(SysCard("Anakart ve BIOS", "cHist", W, new[]
            {
                new[] { "Anakart", h.Board },
                new[] { "Anakart sürümü", h.BoardVer },
                new[] { "BIOS üreticisi", h.BiosVendor },
                new[] { "BIOS sürümü", h.BiosVersion },
                new[] { "BIOS tarihi", h.BiosDate },
                new[] { "Önyükleme kipi", h.BiosMode },
            }));
            SysPanel.Children.Add(SysCard("İşlemci", "cNet", W, new[]
            {
                new[] { "Ad", h.CpuName.Length > 0 ? h.CpuName : cpuName },
                new[] { "Üretici", h.CpuVendor },
                new[] { "Yuva / Paket", h.CpuSocket },
                new[] { "Ailesi", h.CpuFamily },
                new[] { "Mimari", h.CpuArch },
                new[] { "Tanımlayıcı", h.CpuId },
                new[] { "Çekirdek / İş parçacığı", (h.Cores > 0 ? h.Cores.ToString() : "?") + " / " + (h.Logical > 0 ? h.Logical : cores) },
                new[] { "Taban hız", h.BaseGhz > 0 ? string.Format("{0:0.00} GHz", h.BaseGhz) : "" },
                new[] { "Geçerli hız", "", "mhz" },
                new[] { "Veri yolu hızı", h.CpuBusMhz > 0 ? string.Format("{0:0} MHz", h.CpuBusMhz) : "" },
                new[] { "Voltaj", h.CpuVolt > 0 ? string.Format("{0:0.00} V", h.CpuVolt) : "" },
                new[] { "Önbellek L1 / L2 / L3", h.L1 + " / " + h.L2 + " / " + h.L3 },
                new[] { "Sanallaştırma", h.Virt },
                new[] { "Komut kümeleri", h.CpuFeatures },
            }));
            var memRows = new List<string[]>
            {
                new[] { "Toplam", string.Format("{0:0.0} GB", s.MemTotalGb) },
                new[] { "Kullanılan", "", "mem" },
                new[] { "Tür / Hız", (h.RamType != "-" ? h.RamType : "") + (h.RamSpeed != "-" ? "  " + h.RamSpeed : "") },
                new[] { "Yuvalar", h.RamSlots },
                new[] { "Biçim faktörü", h.RamForm },
            };
            foreach (var d in h.Dimms)
                memRows.Add(new[] { d[0], d[1] + "  " + d[2] + "  " + d[3] + (d.Length > 4 ? "  " + d[4] : "") + (d.Length > 5 ? "  " + d[5] : "") });
            SysPanel.Children.Add(SysCard("Bellek", "cRam", W, memRows));

            var gRows = new List<string[]>();
            if (h.Gpus.Count == 0) gRows.Add(new[] { "GPU", h.GpuName });
            foreach (var g in h.Gpus) gRows.Add(new[] { g[0], g[1] + "   " + Loc.T("Sürücü") + " " + g[2] });
            gRows.Add(new[] { "Ekran", h.GpuMode });
            gRows.Add(new[] { "Sürücü tarihi", h.GpuDriverDate });
            SysPanel.Children.Add(SysCard("GPU", "cGpu", W, gRows));

            if (monitors != null && monitors.Count > 0)
            {
                var mRows = new List<string[]>();
                for (int i = 0; i < monitors.Count; i++) mRows.Add(new[] { Loc.T("Monitör") + " " + (i + 1), monitors[i][0] + "\n" + monitors[i][1] });
                SysPanel.Children.Add(SysCard("Monitörler", "cGpu", W, mRows));
            }

            var dRows = new List<string[]>();
            for (int i = 0; i < h.Disks.Count; i++) dRows.Add(new[] { "Disk " + i, h.Disks[i] });
            SysPanel.Children.Add(SysCard("Depolama", "cDisk", W, dRows));

            SysPanel.Children.Add(SysCard("Canlı durum", "cCpu", W, new[]
            {
                new[] { "İşlemler", "", "proc" },
                new[] { "İş parçacıkları", "", "thr" },
                new[] { "Handles", "", "hnd" },
                new[] { "Pil", "", "bat" },
                new[] { "Termal bölge sıcaklığı (ACPI)", "", "temp" },
                new[] { "GPU sıcaklığı", "", "gputemp" },
                new[] { "Ağ izleme", "", "netmon" },
            }));
            sysBuilt = true;
            LayoutSys();
        }

        void UpdateSys(Snapshot s)
        {
            if (!sysBuilt) BuildSys(s);
            var sl = slow;
            Action<string, string> set = (k, v) => { TextBlock t; if (sysLive.TryGetValue(k, out t)) t.Text = v; };
            set("uptime", string.Format(Loc.T("{0} gün {1} sa {2} dk"), s.Uptime.Days, s.Uptime.Hours, s.Uptime.Minutes));
            set("mhz", s.CpuMhz > 0 ? string.Format("{0:0.00} GHz", s.CpuMhz / 1000.0) : "—");
            set("mem", string.Format("{0:0.0} GB  ({1})", s.MemUsedGb, Pct(s.MemPct)));
            set("proc", s.Samples.Count.ToString());
            set("thr", s.Threads.ToString("N0"));
            set("hnd", s.Handles.ToString("N0"));
            set("bat", s.BatteryPct >= 0 ? Pct(s.BatteryPct) + "  (" + Loc.T(s.OnAc ? "prizde" : "pilde") + ")" : "—");
            set("temp", sl.TempC > 0 ? string.Format("{0:0} °C", sl.TempC) : "—");
            set("gputemp", sl.GpuTempC > 0 ? string.Format("{0:0} °C", sl.GpuTempC) : "—");
            set("netmon", NetMonState());
        }
    }
}
