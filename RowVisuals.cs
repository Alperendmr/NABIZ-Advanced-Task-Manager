using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nabiz
{
    // ---- Ad hücresi (4.1) ----
    // Öğeleri soldan sağa dizer; içindeki ilk yazı (TextBlock) kalan genişliği alır ve sığmazsa "…" ile kısalır.
    // Eskiden bu hücreler StackPanel'di: yazı sınırsız genişlikte ölçüldüğü için "…" hiç çıkmıyor, uzun adlar sütun
    // kenarında kesiliyordu; İşlemler'de ise ad sabit 190 pikselde kesiliyor, sütun genişletilse de tamamı görünmüyordu.
    public class NameRow : Panel
    {
        int Fill()
        {
            for (int i = 0; i < InternalChildren.Count; i++) if (InternalChildren[i] is TextBlock) return i;
            return -1;
        }

        protected override Size MeasureOverride(Size avail)
        {
            int fill = Fill();
            double used = 0, h = 0;
            var inf = new Size(double.PositiveInfinity, avail.Height);
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                if (i == fill) continue;
                var c = InternalChildren[i];
                c.Measure(inf);
                used += c.DesiredSize.Width;
                h = Math.Max(h, c.DesiredSize.Height);
            }
            if (fill >= 0)
            {
                var c = InternalChildren[fill];
                c.Measure(new Size(Math.Max(0, avail.Width - used), avail.Height));
                used += c.DesiredSize.Width;
                h = Math.Max(h, c.DesiredSize.Height);
            }
            return new Size(double.IsInfinity(avail.Width) ? used : Math.Min(used, avail.Width), h);
        }

        protected override Size ArrangeOverride(Size final)
        {
            double x = 0;
            foreach (UIElement c in InternalChildren)
            {
                double w = Math.Min(c.DesiredSize.Width, Math.Max(0, final.Width - x));
                c.Arrange(new Rect(x, 0, w, final.Height));
                x += c.DesiredSize.Width;
            }
            return final;
        }
    }

    // ---- Ağaç çizgileri (4.1) ----
    // İşlem ağacındaki dikey / yatay bağlantı çizgilerini tek öğede çizer. Eskiden her satırda iç içe ItemsControl, Grid ve
    // kenarlıklardan oluşan ~10 öğe vardı; liste kaydırılırken ve ağaç kurulurken en çok zamanı bunlar alıyordu.
    public class TreeLines : FrameworkElement
    {
        const double Col = 20;

        // ProcessItem.TreeVis: bit 0-5 derinlik, bit 6 son kardeş, bit 8+ üst seviyelerin devam eden çizgileri
        public static readonly DependencyProperty VisProperty = DependencyProperty.Register("Vis", typeof(int), typeof(TreeLines),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
        public int Vis { get { return (int)GetValue(VisProperty); } set { SetValue(VisProperty, value); } }

        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register("Stroke", typeof(Brush), typeof(TreeLines),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public Brush Stroke { get { return (Brush)GetValue(StrokeProperty); } set { SetValue(StrokeProperty, value); } }

        protected override Size MeasureOverride(Size a) { return new Size((Vis & 63) * Col, 0); }
        protected override Size ArrangeOverride(Size f) { return f; }

        protected override void OnRender(DrawingContext dc)
        {
            int v = Vis, depth = v & 63;
            double h = ActualHeight;
            if (depth == 0 || h <= 0 || Stroke == null) return;
            // Çizgiler ekran pikseline oturtulur (ölçek %125 / %150'de de net)
            double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double t = Math.Max(1, Math.Round(1.5 * s)) / s, x0 = Math.Round(8 * s) / s;
            for (int i = 0; i < depth - 1; i++)
                if ((v & (1 << (8 + i))) != 0) dc.DrawRectangle(Stroke, null, new Rect(i * Col + x0, 0, t, h));
            double x = (depth - 1) * Col + x0, mid = Math.Round(h / 2 * s) / s;
            bool last = (v & 64) != 0;
            dc.DrawRectangle(Stroke, null, new Rect(x, 0, t, last ? mid + t : h));
            dc.DrawRectangle(Stroke, null, new Rect(x + t, mid, Math.Max(0, depth * Col - x - t), t));
        }
    }

    // ---- Mini grafik (4.1) ----
    // İşlem ayrıntısındaki son 60 ölçümlük CPU / bellek çizgisi. Değerler ölçüm sırasında zaten tutulur; ayrıntı açılır
    // açılmaz geçmiş hazırdır.
    public class Spark : FrameworkElement
    {
        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register("Source", typeof(object), typeof(Spark),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public object Source { get { return GetValue(SourceProperty); } set { SetValue(SourceProperty, value); } }

        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register("Stroke", typeof(Brush), typeof(Spark),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public Brush Stroke { get { return (Brush)GetValue(StrokeProperty); } set { SetValue(StrokeProperty, value); } }

        public static readonly DependencyProperty GridProperty = DependencyProperty.Register("Grid", typeof(Brush), typeof(Spark),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public Brush Grid { get { return (Brush)GetValue(GridProperty); } set { SetValue(GridProperty, value); } }

        public string Kind { get; set; } = "cpu";       // cpu | mem

        // Yeni ölçüm geldi: yalnızca o an ekranda olan mini grafikler yeniden çizilir
        static event Action Ticked;
        public static void Tick() { var t = Ticked; if (t != null) t(); }

        public Spark()
        {
            IsVisibleChanged += (s, e) =>
            {
                Ticked -= Redraw;
                if (IsVisible) { Ticked += Redraw; Redraw(); }
            };
            Unloaded += (s, e) => Ticked -= Redraw;
        }

        void Redraw() { InvalidateVisual(); }

        // En yüksek değerin üstünde kalan ilk "yuvarlak" sınır
        static double Nice(double v)
        {
            if (v <= 0) return 1;
            double m = Math.Pow(10, Math.Floor(Math.Log10(v))), f = v / m;
            return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * m;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            var it = Source as ProcessItem;
            var st = it == null || it.S == null ? null : it.S.P;
            if (w < 8 || h < 8) return;
            if (Grid != null) dc.DrawRectangle(Grid, null, new Rect(0, h - 1, w, 1));
            if (st == null || Stroke == null) return;
            var src = Kind == "mem" ? st.HMem : st.HCpu;
            int n = st.HCount, pos = st.HPos;
            if (n < 2) return;
            double max = 0, min = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                double v = src[(pos - n + i + ProcState.Hist) % ProcState.Hist];
                if (v > max) max = v;
                if (v < min) min = v;
            }
            // CPU: 0'dan, en az %5 ölçeğiyle (boşta duran işlem dalgalı görünmesin). Bellek: değişim görünsün diye alt sınır yükselir.
            double lo = 0, hi;
            if (Kind == "mem")
            {
                double pad = Math.Max((max - min) * 0.25, Math.Max(1, max * 0.02));
                lo = Math.Max(0, min - pad); hi = max + pad;
            }
            else hi = Math.Max(5, Nice(max));
            double step = w / (ProcState.Hist - 1);
            var g = new StreamGeometry();
            var a = new StreamGeometry();
            using (var c = g.Open())
            using (var ca = a.Open())
            {
                for (int i = 0; i < n; i++)
                {
                    double v = src[(pos - n + i + ProcState.Hist) % ProcState.Hist];
                    var p = new Point(w - (n - 1 - i) * step, h - 1.5 - (v - lo) / (hi - lo) * (h - 3));
                    if (i == 0) { c.BeginFigure(p, false, false); ca.BeginFigure(new Point(p.X, h), true, true); ca.LineTo(p, false, false); }
                    else { c.LineTo(p, true, true); ca.LineTo(p, false, false); }
                }
                ca.LineTo(new Point(w, h), false, false);
            }
            g.Freeze(); a.Freeze();
            dc.PushOpacity(0.18);
            dc.DrawGeometry(Stroke, null, a);
            dc.Pop();
            var pen = new Pen(Stroke, 1.5) { LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(null, pen, g);
        }
    }
}
