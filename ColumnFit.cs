using System;
using System.Collections.Specialized;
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
    // Sorun: sütunlar sabit piksel genişliğindeydi. Bir sütunun kenarı komşusunun üzerine sürüklenince
    //  - komşu sütun 0'a kadar daralıp "…" ile yazısı siliniyor,
    //  - ya da tablo büyüyüp sağdaki sütunlar ekranın dışına kayıyordu.
    //
    // Algoritma:
    //  1) Her sütuna, başlık yazısı + sıralama oku tam sığacak kadar EN KÜÇÜK genişlik verilir
    //     (başlık ölçülür; ilk/ad sütunu için daha geniş bir taban). Hiçbir sütun bunun altına inemez.
    //  2) Tüm sütunlar ORANSAL (yıldız) genişliğe çevrilir; oranlar mevcut piksel genişlikleridir.
    //     Böylece sütunların toplamı her zaman tablonun genişliğine eşittir: tablo büyümez, sağa taşmaz.
    //  3) Kullanıcı bir kenarı sürüklediğinde kazanılan alan SAĞDAKİ sütunlardan alınır; onlar en küçük
    //     genişliklerine inince sürükleme durur. Böylece hiçbir sütun yok olmaz.
    //  4) Pencere, sütunların en küçük genişlikleri toplamından da darsa tablo yatay kayar
    //     (yazıyı kesmek yerine).
    static class ColumnFit
    {
        public const double FirstMin = 150;

        public static void Register()
        {
            // 3.19: sütun kenarı sürükleme tamamen burada yapılır. WPF'nin oransal (yıldız) sütunlardaki kendi
            // yeniden boyutlandırması bazı durumlarda sütunu daraltmaya izin vermiyordu (kenar sola gitmiyordu) ve
            // genişletirken alanı uzaktaki sütunlardan da alabiliyordu. Sınıf işleyicisi tutamağın kendi işleyicisinden
            // ÖNCE çalışır; olay işlendi işaretlenince WPF'ninki devreye girmez.
            EventManager.RegisterClassHandler(typeof(Thumb), Thumb.DragDeltaEvent, new DragDeltaEventHandler(OnGripperDrag));
            EventManager.RegisterClassHandler(typeof(DataGrid), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, e) =>
            {
                var g = s as DataGrid;
                if (g == null || ReferenceEquals(g.Tag, "nofit")) return;
                Attach(g);
            }));
        }

        static readonly DependencyProperty AttachedProp =
            DependencyProperty.RegisterAttached("FitAttached", typeof(bool), typeof(ColumnFit), new PropertyMetadata(false));

        // XAML'de verilen en küçük genişlik (ölçülen değer bunun altına inmez)
        static readonly DependencyProperty BaseMinProp =
            DependencyProperty.RegisterAttached("FitBaseMin", typeof(double), typeof(ColumnFit), new PropertyMetadata(-1.0));

        public static void Attach(DataGrid g)
        {
            if ((bool)g.GetValue(AttachedProp)) { Normalize(g); return; }
            g.SetValue(AttachedProp, true);
            g.Columns.CollectionChanged += (s, e) =>
            {
                // Sütunlar koddan yeniden kurulunca (ayrıntı tabloları) bir kez düzenlenir
                g.Dispatcher.BeginInvoke(new Action(() => Normalize(g)), DispatcherPriority.Loaded);
            };
            Normalize(g);
        }

        // Kenar sürükleme kuralları:
        //  - Daraltma: sütun en küçük genişliğine kadar daralır, boşalan alan hemen SAĞINDAKİ sütuna verilir
        //    (en sağdaki sütunun sağ kenarı tablonun kenarıdır, oynamaz).
        //  - Genişletme: alan sağdaki sütunlardan, en yakından başlayarak, onların en küçük genişliklerine kadar alınır.
        //  - Sonuç piksel genişlikleri oran olarak yazılır; sütunların toplamı her zaman tablo genişliğidir.
        static void OnGripperDrag(object sender, DragDeltaEventArgs e)
        {
            var th = sender as Thumb;
            if (th == null || (th.Name != "PART_RightHeaderGripper" && th.Name != "PART_LeftHeaderGripper")) return;
            var hdr = th.TemplatedParent as DataGridColumnHeader;
            if (hdr == null || hdr.Column == null) return;
            DataGrid g = null;
            for (DependencyObject d = hdr; d != null && g == null; d = VisualTreeHelper.GetParent(d)) g = d as DataGrid;
            if (g == null || ReferenceEquals(g.Tag, "nofit") || !(bool)g.GetValue(AttachedProp) || !g.CanUserResizeColumns) return;

            var cols = g.Columns.Where(c => c.Visibility == Visibility.Visible).OrderBy(c => c.DisplayIndex).ToList();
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
                if (give <= 0) return;
                if (k + 1 >= cols.Count) return;                     // en sağ kenar tablonun kenarıdır, oynamaz
                int to = k + 1;
                w[k] -= give;
                w[to] += give;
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
            for (int i = 0; i < cols.Count; i++)
                cols[i].Width = new DataGridLength(Math.Max(1, Math.Round(w[i], 1)), DataGridLengthUnitType.Star);
        }

        // Yazı tipi / ölçek değişince en küçük genişlikler yeniden ölçülür
        public static void Refresh(DataGrid g) { Normalize(g); }

        public static void Normalize(DataGrid g)
        {
            if (g == null || g.Columns.Count == 0) return;
            double dip = 1;
            try { dip = VisualTreeHelper.GetDpi(g).PixelsPerDip; } catch { }
            var tf = new Typeface(g.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            double fs = Math.Max(12, g.FontSize);
            int first = g.Columns.Where(c => c.Visibility == Visibility.Visible).Select(c => c.DisplayIndex).DefaultIfEmpty(0).Min();
            foreach (var c in g.Columns)
            {
                string h = Convert.ToString(c.Header) ?? "";
                double text = 0;
                if (h.Length > 0)
                {
                    var ft = new FormattedText(h, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, fs, Brushes.Black, dip);
                    text = Math.Ceiling(ft.WidthIncludingTrailingWhitespace);
                }
                // Başlık dolgusu (12+8) + sıralama oku (9+6) + tutamak payı
                double baseMin = (double)c.GetValue(BaseMinProp);
                if (baseMin < 0) { baseMin = c.MinWidth; c.SetValue(BaseMinProp, baseMin); }
                double min = Math.Max(baseMin, text + 40);
                // İlk (ad) sütunu: kendine özgü en küçük genişlik verilmişse o kullanılır (ör. sürücü harfi kısa,
                // 150 px'e zorlanınca dar pencerede okuma / yazma sütunlarına yer kalmıyordu); verilmemişse geniş taban
                if (c.DisplayIndex == first && baseMin < 60) min = Math.Max(min, FirstMin);
                min = Math.Max(min, 56);
                if (Math.Abs(c.MinWidth - min) > 0.5) c.MinWidth = min;

                if (!c.Width.IsStar)
                {
                    double px = c.Width.IsAbsolute ? c.Width.Value : (c.ActualWidth > 0 ? c.ActualWidth : min);
                    c.Width = new DataGridLength(Math.Max(min, px), DataGridLengthUnitType.Star);
                }
                else if (c.Width.Value <= 2)
                {
                    // XAML'deki "*" (1 birim) diğer sütunlara göre çok küçük kalmasın: ad sütunu geniş başlar
                    c.Width = new DataGridLength(Math.Max(min, c.DisplayIndex == first ? 260 : 120), DataGridLengthUnitType.Star);
                }
            }
        }
    }
}
