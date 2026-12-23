using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nabiz
{
    // Tüm tablolar için sütun genişliği düzeni.
    //
    //  1) Her sütuna, başlık yazısı + sıralama oku tam sığacak kadar EN KÜÇÜK genişlik verilir (ad sütununa daha geniş bir
    //     taban). Hiçbir sütun bunun altına inemez.
    //  2) Sütunlar tablonun genişliğini tam doldurur: kalan alan, sütunların ağırlığına (tasarım genişliği ya da kullanıcının
    //     verdiği genişlik) göre paylaştırılır. Tablo sağa taşmaz, sağında boşluk da kalmaz.
    //  3) Kenar sürüklenince kazanılan alan SAĞDAKİ sütunlardan alınır; onlar en küçük genişliğe inince sürükleme durur.
    //  4) Pencere, en küçük genişliklerin toplamından da darsa tablo yatay kayar (yazıyı kesmek yerine).
    //
    // 4.1: paylaştırma artık burada hesaplanır ve sütunlara tam piksel genişliği yazılır. Eskiden WPF'nin oransal ("*") sütunları
    // kullanılıyordu; WPF bunları yalnızca genişlik FARKI kadar düzeltir, baştan hesaplamaz: tablo henüz görünmezken yapılan
    // ilk hesap yanlış kalıyor, sütunların sağında boşluk ya da gereksiz bir yatay kaydırma çubuğu oluşuyordu.
    static class ColumnFit
    {
        public const double FirstMin = 150;

        public static void Register()
        {
            // Sütun kenarı sürükleme de tamamen burada yapılır (3.19): sınıf işleyicisi tutamağın kendi işleyicisinden ÖNCE
            // çalışır; olay işlendi işaretlenince WPF'ninki devreye girmez.
            EventManager.RegisterClassHandler(typeof(Thumb), Thumb.DragDeltaEvent, new DragDeltaEventHandler(OnGripperDrag));
        }

        static readonly DependencyProperty AttachedProp =
            DependencyProperty.RegisterAttached("FitAttached", typeof(bool), typeof(ColumnFit), new PropertyMetadata(false));
        // XAML'de verilen en küçük genişlik (ölçülen değer bunun altına inmez)
        static readonly DependencyProperty BaseMinProp =
            DependencyProperty.RegisterAttached("FitBaseMin", typeof(double), typeof(ColumnFit), new PropertyMetadata(-1.0));
        // Kalan alanın paylaşımındaki ağırlık: tasarım genişliği, kayıtlı genişlik ya da kullanıcının sürükleyerek verdiği
        static readonly DependencyProperty WeightProp =
            DependencyProperty.RegisterAttached("FitWeight", typeof(double), typeof(ColumnFit), new PropertyMetadata(0.0));

        // Tabloyu bu düzene bağlar. Her tablo için bir kez çağrılır (WPF, "Loaded" olayını sınıf işleyicisine her zaman vermez;
        // eskiden bazı tablolar bu yüzden hiç bağlanmıyordu).
        public static void Attach(DataGrid g)
        {
            if (!(bool)g.GetValue(AttachedProp))
            {
                g.SetValue(AttachedProp, true);
                // Sütunlar koddan yeniden kurulunca (ayrıntı tabloları) ya da yeri değişince (ilk sütunun tabanı geniştir)
                g.Columns.CollectionChanged += (s, e) => Later(g);
                g.ColumnReordered += (s, e) => Later(g);
                // Görünen genişlik değişti: pencere boyutu, dikey kaydırma çubuğunun belirmesi, sayfanın ilk gösterilişi
                g.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) =>
                {
                    if (e.ViewportWidthChange != 0 && ReferenceEquals(e.OriginalSource, Scroller(g))) Fit(g);
                }));
            }
            Normalize(g);
        }

        static void Later(DataGrid g) { g.Dispatcher.BeginInvoke(new Action(() => Normalize(g)), DispatcherPriority.Loaded); }

        static ScrollViewer Scroller(DataGrid g) { return g.Template == null ? null : g.Template.FindName("DG_ScrollViewer", g) as ScrollViewer; }

        static List<DataGridColumn> Shown(DataGrid g)
        {
            return g.Columns.Where(c => c.Visibility == Visibility.Visible).OrderBy(c => c.DisplayIndex >= 0 ? c.DisplayIndex : g.Columns.IndexOf(c)).ToList();
        }

        // Sütunun rahat okunduğu genişlik (yer varken hangi sütunların gösterileceğine karar vermek için)
        public static double Wish(DataGridColumn c)
        {
            double w = (double)c.GetValue(WeightProp);
            if (w <= 0) w = c.Width.IsAbsolute ? c.Width.Value : 0;
            return c.Width.IsStar || c.DisplayIndex == 0 ? Math.Max(c.MinWidth, 60) : Math.Max(c.MinWidth, w);
        }

        // Kenar sürükleme kuralları:
        //  - Daraltma: sütun en küçük genişliğine kadar daralır, boşalan alan hemen SAĞINDAKİ sütuna verilir
        //    (en sağdaki sütunun sağ kenarı tablonun kenarıdır, oynamaz).
        //  - Genişletme: alan sağdaki sütunlardan, en yakından başlayarak, onların en küçük genişliklerine kadar alınır.
        static void OnGripperDrag(object sender, DragDeltaEventArgs e)
        {
            var th = sender as Thumb;
            if (th == null || (th.Name != "PART_RightHeaderGripper" && th.Name != "PART_LeftHeaderGripper")) return;
            var hdr = th.TemplatedParent as DataGridColumnHeader;
            if (hdr == null || hdr.Column == null) return;
            DataGrid g = null;
            for (DependencyObject d = hdr; d != null && g == null; d = VisualTreeHelper.GetParent(d)) g = d as DataGrid;
            if (g == null || !(bool)g.GetValue(AttachedProp) || !g.CanUserResizeColumns) return;

            var cols = Shown(g);
            int k = cols.IndexOf(hdr.Column);
            if (th.Name == "PART_LeftHeaderGripper") k--;            // sol tutamak = önceki sütunun sağ kenarı
            if (k < 0 || k >= cols.Count) return;
            if (!cols[k].CanUserResize) return;
            e.Handled = true;

            double dx = e.HorizontalChange;
            if (Math.Abs(dx) < 0.5) return;
            var w = cols.Select(c => Math.Max(c.MinWidth, c.ActualWidth)).ToArray();
            if (dx < 0)
            {
                double give = Math.Min(-dx, w[k] - cols[k].MinWidth);
                if (give <= 0 || k + 1 >= cols.Count) return;        // en sağ kenar tablonun kenarıdır, oynamaz
                w[k] -= give;
                w[k + 1] += give;
            }
            else
            {
                double need = dx, got = 0;
                for (int i = k + 1; i < cols.Count && need > 0.01; i++)
                {
                    double take = Math.Min(need, Math.Max(0, w[i] - cols[i].MinWidth));
                    w[i] -= take; need -= take; got += take;
                }
                if (got <= 0) return;
                w[k] += got;
            }
            for (int i = 0; i < cols.Count; i++) { cols[i].SetValue(WeightProp, w[i]); Put(cols[i], w[i]); }
        }

        static void Put(DataGridColumn c, double w)
        {
            if (!c.Width.IsAbsolute || Math.Abs(c.Width.Value - w) > 0.05) c.Width = new DataGridLength(w);
        }

        // Yazı tipi / ölçek / görünen sütunlar değişince
        public static void Refresh(DataGrid g) { Normalize(g); }

        // En küçük genişlikleri ölçer, yeni verilmiş genişlikleri ağırlık olarak alır ve alanı paylaştırır
        public static void Normalize(DataGrid g)
        {
            if (g == null || g.Columns.Count == 0) return;
            double dip = 1;
            try { dip = VisualTreeHelper.GetDpi(g).PixelsPerDip; } catch { }
            var tf = new Typeface(g.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            double fs = Math.Max(12, g.FontSize);
            // Tablo henüz hiç gösterilmediyse sütunların sıra numarası (DisplayIndex) -1'dir. Eskiden bu durumda HER sütun "ilk
            // sütun" sayılıp en az 150 px yapılıyordu: Uygulama geçmişi ve Kullanıcılar tabloları ekrana sığmıyor, İşlemler'de
            // de dar kalması gereken PID / CPU sütunları ad sütununun yerini alıyordu (4.1).
            var firstCol = Shown(g).FirstOrDefault();
            foreach (var c in g.Columns)
            {
                string h = Convert.ToString(c.Header) ?? "";
                double text = 0;
                if (h.Length > 0)
                    text = Math.Ceiling(new FormattedText(h, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, fs, Brushes.Black, dip).WidthIncludingTrailingWhitespace);
                double baseMin = (double)c.GetValue(BaseMinProp);
                if (baseMin < 0) { baseMin = c.MinWidth; c.SetValue(BaseMinProp, baseMin); }
                double min = Math.Max(Math.Max(56, baseMin), text + 36);       // başlık dolgusu (12+8) + sıralama oku (9+5) + küçük pay
                // İlk (ad) sütunu: kendine özgü en küçük genişlik verilmişse o kullanılır (ör. sürücü harfi kısadır)
                if (c == firstCol && baseMin < 60) min = Math.Max(min, FirstMin);
                if (Math.Abs(c.MinWidth - min) > 0.5) c.MinWidth = min;

                double wt = (double)c.GetValue(WeightProp);
                if (c.Width.IsStar)
                {
                    // "*" (1 birim): kalan alanı alan sütun. Büyük değer: ayarlardan gelen kayıtlı genişlik
                    c.SetValue(WeightProp, c.Width.Value > 2 ? c.Width.Value : c == firstCol ? 260.0 : 150.0);
                    if (c.Width.Value <= 2) c.Width = new DataGridLength(Math.Max(min, 1));
                }
                else if (wt <= 0) c.SetValue(WeightProp, c.Width.IsAbsolute ? c.Width.Value : Math.Max(c.ActualWidth, min));
            }
            Fit(g);
        }

        static void Fit(DataGrid g)
        {
            var sv = Scroller(g);
            if (sv == null || sv.ViewportWidth < 60) return;                  // henüz görünmüyor: ilk gösterilişte yapılır
            var cols = Shown(g);
            if (cols.Count == 0) return;
            // Satırların solundaki seçim çizgisi (4 px) sütun alanından düşülür
            double off = g.CellsPanelHorizontalOffset > 0 ? g.CellsPanelHorizontalOffset : 4;
            double avail = Math.Floor(sv.ViewportWidth - off), sumW = 0;
            var w = new double[cols.Count];
            var open = new List<int>(cols.Count);
            for (int i = 0; i < cols.Count; i++) { open.Add(i); sumW += Weight(cols[i]); }
            // Payı en küçük genişliğinin altında kalan sütunlar tabanlarını alır, kalan alan diğerlerine yeniden paylaştırılır
            for (bool again = true; again && open.Count > 0; )
            {
                again = false;
                double unit = Math.Max(0, avail) / Math.Max(1, sumW);
                for (int n = open.Count - 1; n >= 0; n--)
                {
                    var c = cols[open[n]];
                    if (Weight(c) * unit >= c.MinWidth) continue;
                    w[open[n]] = Math.Ceiling(c.MinWidth);
                    avail -= w[open[n]];
                    sumW -= Weight(c);
                    open.RemoveAt(n);
                    again = true;
                }
                if (!again) foreach (int i in open) w[i] = Math.Floor(Weight(cols[i]) * unit);
            }
            // Yuvarlamadan artan birkaç piksel ilk açık sütuna (genelde ad)
            if (open.Count > 0) w[open[0]] += Math.Max(0, avail - open.Sum(i => w[i]));
            for (int i = 0; i < cols.Count; i++) Put(cols[i], w[i]);
            // Sütunlar sığıyorsa yatay çubuk hiç çıkmaz (4.1.1: süzgeç değişince, kapanan ayrıntı kutusunun genişliği yüzünden bir an
            // gereksiz çubuk beliriyordu). Pencere sütunların en küçük hâline bile dar gelirse çubuk yine gelir.
            var bar = w.Sum() + off <= sv.ViewportWidth + 1 ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
            if (g.HorizontalScrollBarVisibility != bar) g.HorizontalScrollBarVisibility = bar;
            if (bar == ScrollBarVisibility.Hidden && sv.HorizontalOffset > 0) sv.ScrollToHorizontalOffset(0);
        }

        static double Weight(DataGridColumn c) { return Math.Max(1, (double)c.GetValue(WeightProp)); }
    }
}
