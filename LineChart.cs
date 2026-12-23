using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Nabiz
{
    // Basit, paket gerektirmeyen canlı alan grafiği (tema renklerine uyar)
    public class LineChart : FrameworkElement
    {
        readonly List<double> vals = new List<double>();
        // İkinci seri (ör. disk YAZMA, ağ YÜKLEME): kesik çizgi, dolgusuz; birinci seriyle aynı ölçekte
        readonly List<double> vals2 = new List<double>();
        Color lineColor2 = Colors.Orange;
        Pen pen2;
        Pen pen;
        Brush fill;
        Color lineColor = Colors.DeepSkyBlue;
        int capacity = 60;

        public double Max { get; set; } = 100;
        public bool AutoMax { get; set; }
        public bool Fill { get; set; } = true;
        double lineWidth = 2;
        public double LineWidth { get { return lineWidth; } set { lineWidth = value; pen = null; InvalidateVisual(); } }
        public void ResetBrushes() { axisBrush = null; labelCache = null; pen = null; pen2 = null; hoverPen = null; ringPen = null; lastTip = null; InvalidateVisual(); }

        // ---- Fareyle üzerine gelince o anın değeri ----
        // HoverFormat(değer1, değer2 (yoksa NaN), kaç ölçüm önce) → farenin yanında gösterilecek yazı.
        // Biçim: ilk satır zaman ("Şimdi"), sonraki her satır bir seri ("Ad:  değer"). Kutuda her serinin
        // başına grafikteki çizgisinin küçük bir örneği çizilir: kalın düz çizgi = 1. seri, kesik çizgi = 2. seri.
        // Atanmamışsa grafik fareye tepki vermez.
        public Func<double, double, int, string> HoverFormat { get; set; }
        int hoverIdx = -1;
        Popup tip;
        Grid tipGrid;
        TextBlock tipHead;
        string lastTip;
        // Her seri satırı: çizgi örneği, ad, değer
        readonly List<FrameworkElement[]> tipRows = new List<FrameworkElement[]>();
        Pen hoverPen, ringPen;

        bool hovering;
        Point lastMouse;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (HoverFormat == null || vals.Count < 1) return;
            hovering = true;
            lastMouse = e.GetPosition(this);
            UpdateHover(lastMouse);
        }

        void UpdateHover(Point p)
        {
            if (HoverFormat == null || vals.Count < 1 || !IsVisible) { HideTip(); return; }
            double w = plotW > 1 ? plotW : ActualWidth;
            int back = (int)Math.Round((plotL + w - p.X) * (capacity - 1) / Math.Max(1, w));      // sağ kenar = şimdi
            int idx = vals.Count - 1 - Math.Max(0, back);
            if (idx < 0) { HideTip(); return; }
            if (idx != hoverIdx) { hoverIdx = idx; DrawNow(); }
            int i2 = vals2.Count - (vals.Count - idx);
            double v2 = i2 >= 0 && i2 < vals2.Count ? vals2[i2] : double.NaN;
            ShowTip(HoverFormat(vals[idx], v2, vals.Count - 1 - idx), p);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            HideTip();
        }

        // Pencere arka plana geçince (Alt+Tab) bilgi kutusu başka uygulamaların üstünde kalmasın. Aynı anda yalnızca bir
        // grafikte kutu açıktır; pencere tek yerden haber verir (4.1: her grafik pencereye ayrı ayrı bağlanıyor, silinen
        // disk / çekirdek kutucukları bellekte kalıyordu).
        static LineChart tipOwner;
        public static void HideAnyTip() { if (tipOwner != null) tipOwner.HideTip(); }

        void EnsureTip()
        {
            if (tip != null) return;
            tipGrid = new Grid();
            for (int i = 0; i < 3; i++) tipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tipGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            tipHead = new TextBlock { FontSize = 11, Margin = new Thickness(0, 0, 0, 5) };
            tipHead.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            Grid.SetColumnSpan(tipHead, 3);
            tipGrid.Children.Add(tipHead);
            var b = new Border { Child = tipGrid, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 12, 8), BorderThickness = new Thickness(1) };
            b.SetResourceReference(Border.BackgroundProperty, "MenuBg");
            b.SetResourceReference(Border.BorderBrushProperty, "MenuBorder");
            tip = new Popup { Child = b, PlacementTarget = this, Placement = PlacementMode.Relative, AllowsTransparency = true,
                              IsHitTestVisible = false, Focusable = false, StaysOpen = true };
        }

        // Çizgi örneği: 1. seri kalın düz çizgi (dolgu açıksa altında soluk alan), 2. seri kesik çizgi
        FrameworkElement MakeSwatch(int series)
        {
            var cv = new Canvas { Width = 26, Height = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true };
            if (series == 0)
            {
                var area = new System.Windows.Shapes.Rectangle { Width = 26, Height = 6, Tag = "area" };
                Canvas.SetTop(area, 6);
                cv.Children.Add(area);
            }
            var ln = new System.Windows.Shapes.Line { X1 = 1, Y1 = 6, X2 = 25, Y2 = 6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            cv.Children.Add(ln);
            return cv;
        }

        void PaintSwatch(FrameworkElement sw, int series)
        {
            var cv = sw as Canvas;
            if (cv == null) return;
            Color c = series == 0 ? lineColor : lineColor2;
            foreach (var ch in cv.Children)
            {
                var ln = ch as System.Windows.Shapes.Line;
                if (ln != null)
                {
                    ln.Stroke = new SolidColorBrush(c);
                    if (series == 0) { ln.StrokeThickness = Math.Max(2.5, lineWidth + 0.5); ln.StrokeDashArray = null; }
                    else { ln.StrokeThickness = Math.Max(1.5, lineWidth); ln.StrokeDashArray = new DoubleCollection { 3, 2 }; ln.StrokeStartLineCap = PenLineCap.Flat; ln.StrokeEndLineCap = PenLineCap.Flat; }
                }
                var r = ch as System.Windows.Shapes.Rectangle;
                if (r != null)
                {
                    r.Visibility = Fill ? Visibility.Visible : Visibility.Collapsed;
                    r.Fill = new LinearGradientBrush(Color.FromArgb(110, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
                }
            }
        }

        void SetTipText(string text)
        {
            if (text == lastTip) return;
            lastTip = text;
            var lines = (text ?? "").Split('\n');
            tipHead.Text = lines[0];
            int n = lines.Length - 1;
            while (tipRows.Count < n)
            {
                swatchKey = null;
                int i = tipRows.Count;
                tipGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var sw = MakeSwatch(i);
                var lab = new TextBlock { FontSize = 12, Margin = new Thickness(0, 1, 14, 1), VerticalAlignment = VerticalAlignment.Center };
                lab.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
                var val = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 1, 0, 1), VerticalAlignment = VerticalAlignment.Center };
                val.SetResourceReference(TextBlock.ForegroundProperty, "TextStrong");
                Grid.SetRow(sw, i + 1); Grid.SetRow(lab, i + 1); Grid.SetRow(val, i + 1);
                Grid.SetColumn(lab, 1); Grid.SetColumn(val, 2);
                tipGrid.Children.Add(sw); tipGrid.Children.Add(lab); tipGrid.Children.Add(val);
                tipRows.Add(new FrameworkElement[] { sw, lab, val });
            }
            for (int i = 0; i < tipRows.Count; i++)
            {
                var r = tipRows[i];
                bool on = i < n;
                var vis = on ? Visibility.Visible : Visibility.Collapsed;
                r[0].Visibility = on && i < 2 ? Visibility.Visible : Visibility.Hidden;
                if (!on) r[0].Visibility = Visibility.Collapsed;
                r[1].Visibility = vis; r[2].Visibility = vis;
                if (!on) continue;
                string ln = lines[i + 1];
                int k = ln.LastIndexOf(":  ", StringComparison.Ordinal);
                ((TextBlock)r[1]).Text = k > 0 ? ln.Substring(0, k) : ln;
                ((TextBlock)r[2]).Text = k > 0 ? ln.Substring(k + 3).Trim() : "";
            }
            // Çizgi örnekleri yalnızca renk / kalınlık / dolgu değişince yeniden boyanır
            string key = lineColor.ToString() + lineColor2.ToString() + (Fill ? "1" : "0") + lineWidth.ToString("0.0");
            if (key != swatchKey)
            {
                swatchKey = key;
                for (int i = 0; i < tipRows.Count && i < 2; i++) PaintSwatch(tipRows[i][0], i);
            }
        }
        string swatchKey;

        void ShowTip(string text, Point p)
        {
            EnsureTip();
            tipOwner = this;
            SetTipText(text);
            tip.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var sz = tip.Child.DesiredSize;
            double x = p.X + 16, y = p.Y + 14;
            if (x + sz.Width > ActualWidth) x = p.X - sz.Width - 12;      // sağ kenara taşmasın
            if (y + sz.Height > ActualHeight + 30) y = p.Y - sz.Height - 8;
            tip.HorizontalOffset = x;
            tip.VerticalOffset = y;
            if (!tip.IsOpen) tip.IsOpen = true;
        }

        void HideTip()
        {
            hovering = false;
            if (tip != null) tip.IsOpen = false;
            if (tipOwner == this) tipOwner = null;
            if (hoverIdx != -1) { hoverIdx = -1; DrawNow(); }
        }

        public int Capacity
        {
            get { return capacity; }
            set
            {
                capacity = Math.Max(10, value);
                if (vals.Count > capacity) vals.RemoveRange(0, vals.Count - capacity);
                if (vals2.Count > capacity) vals2.RemoveRange(0, vals2.Count - capacity);
                dropped = dropped2 = double.NaN;
                axisMax = double.NaN;
                InvalidateVisual();
            }
        }

        public Color LineColor2 { get { return lineColor2; } set { lineColor2 = value; pen2 = null; lastTip = null; InvalidateVisual(); } }
        public IList<double> Values2 { get { return vals2; } }

        public void Push2(double v)
        {
            vals2.Add(v);
            if (vals2.Count > capacity)
            {
                int n = vals2.Count - capacity;
                dropped2 = vals2[n - 1];
                vals2.RemoveRange(0, n);
            }
            Queue();
        }

        public void Load2(IEnumerable<double> source)
        {
            vals2.Clear();
            if (source != null) vals2.AddRange(source);
            if (vals2.Count > capacity) vals2.RemoveRange(0, vals2.Count - capacity);
            dropped2 = double.NaN;
            axisMax = double.NaN;
            InvalidateVisual();
        }

        public Color LineColor
        {
            get { return lineColor; }
            set
            {
                lineColor = value;
                pen = null;
                fill = null;
                lastTip = null;
                InvalidateVisual();
            }
        }

        public IList<double> Values { get { return vals; } }

        Brush gridBrush;
        Pen gridPen;

        // Ayarlar: arka plan ızgarası ve yumuşak eğri (tüm grafikler için)
        public static bool ShowGrid = true;

        // Yatay çizgilerin başındaki değer etiketleri (%25, %50, %75, %100 ya da hız birimleri).
        // Yüzde grafikleri (Max = 100) PercentFormat'ı kendiliğinden kullanır; diğerleri AxisFormat verirse etiketlenir.
        // Eksen yazı tipi her çizimde yeniden kurulmaz
        static readonly Typeface axisFace = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        public static Func<double, string> PercentFormat = v => Fmt.Pct(v);
        public Func<double, string> AxisFormat { get; set; }
        Brush axisBrush;
        FormattedText[] labelCache;
        double labelMax = double.NaN, labelPpd = 1, labelW;
        Func<double, string> labelFmt;
        Brush labelBrush;
        double plotL, plotT, plotW, plotH;       // çizim alanı (etiket şeridi ve üst / alt paylar dışında kalan bölge)
        public static bool Smooth = false;
        public static bool Gradient = true;      // dolgu: yukarıdan aşağı solan renk

        // Noktaları çizgi ya da yumuşak eğri (orta noktalardan geçen ikinci derece Bezier) olarak ekler
        // Yumuşatma: tekdüze (monoton) kübik eğri. Eğri ölçüm noktalarının TAM ÜZERİNDEN geçer ve tepe/dip
        // noktalarını aşmaz. (Eski yöntem noktaları yalnızca kontrol noktası olarak kullanıyordu; çizgi
        // gerçek değerlerin altından geçtiği için fareyle gösterilen noktalar çizginin dışında kalıyordu.)
        [ThreadStatic] static double[] slopeBuf, tanBuf;

        static void Trace(StreamGeometryContext c, List<Point> pts)
        {
            int n = pts.Count;
            if (!Smooth || n < 3)
            {
                for (int i = 1; i < n; i++) c.LineTo(pts[i], true, true);
                return;
            }
            if (slopeBuf == null || slopeBuf.Length < n) { slopeBuf = new double[n + 16]; tanBuf = new double[n + 16]; }
            double[] d = slopeBuf, m = tanBuf;
            for (int i = 0; i < n - 1; i++)
            {
                double dx = pts[i + 1].X - pts[i].X;
                d[i] = dx == 0 ? 0 : (pts[i + 1].Y - pts[i].Y) / dx;
            }
            m[0] = d[0];
            m[n - 1] = d[n - 2];
            for (int i = 1; i < n - 1; i++) m[i] = d[i - 1] * d[i] <= 0 ? 0 : (d[i - 1] + d[i]) / 2;
            // Fritsch–Carlson: aşmayı önlemek için teğetleri sınırla
            for (int i = 0; i < n - 1; i++)
            {
                if (d[i] == 0) { m[i] = 0; m[i + 1] = 0; continue; }
                double a = m[i] / d[i], b = m[i + 1] / d[i], h2 = a * a + b * b;
                if (h2 > 9)
                {
                    double t = 3 / Math.Sqrt(h2);
                    m[i] = t * a * d[i];
                    m[i + 1] = t * b * d[i];
                }
            }
            for (int i = 0; i < n - 1; i++)
            {
                var p0 = pts[i];
                var p1 = pts[i + 1];
                double third = (p1.X - p0.X) / 3;
                c.BezierTo(new Point(p0.X + third, p0.Y + m[i] * third),
                           new Point(p1.X - third, p1.Y - m[i + 1] * third), p1, true, true);
            }
        }

        // ---- Çizim katmanları (3.24) ----
        // Zemin (ızgara, eksen yazıları) OnRender'da çizilir. Çizgiler ayrı bir katmanda (seriesVis) durur; bu katman
        // çizim alanıyla kırpılmış bir kabın (host) içindedir. Akıcı kayma için artık her karede yeniden çizim
        // yapılmaz: yeni ölçüm gelince çizgiler bir kez çizilir ve katman, ekran kartında hesaplanan bir kaydırma
        // animasyonuyla (TranslateTransform) bir adım sola süzülür. İşlemci yükü neredeyse sıfırdır ve hareket
        // ekranın yenileme hızında (60 / 120 / 144 Hz ...) akar.
        readonly ContainerVisual host = new ContainerVisual();
        readonly DrawingVisual seriesVis = new DrawingVisual();
        readonly TranslateTransform flowTt = new TranslateTransform();
        Rect hostClip = Rect.Empty;

        protected override int VisualChildrenCount { get { return 1; } }
        protected override Visual GetVisualChild(int index)
        {
            if (index != 0) throw new ArgumentOutOfRangeException("index");
            return host;
        }

        public LineChart()
        {
            seriesVis.Transform = flowTt;
            host.Children.Add(seriesVis);
            AddVisualChild(host);
            // Gizliyken çizim yapılmaz; görünür olunca bir kez yeniden çizilir.
            // Gizlenince (sayfa değişimi, çekirdek görünümü) farenin yanındaki bilgi kutusu da kapanır, kayma durur.
            IsVisibleChanged += (s, e) =>
            {
                axisMax = double.NaN;                 // dönüşte ölçek geçişi oynatılmaz
                if (IsVisible) InvalidateVisual();
                else { HideTip(); StopFlow(); }
            };
        }

        // ---- Toplu çizim (4.1) ----
        // Eskiden her yeni değer (Push ve Push2 ayrı ayrı) kartın tamamını yeniden yerleştirip ızgarayı, eksen yazılarını
        // ve çizgileri baştan çiziyordu. Artık yeni değer yalnızca ÇİZGİ KATMANINI yeniler; ızgara ve yazılar ancak
        // ölçek / boyut / tema değişince çizilir. Aynı ölçümde değişen tüm grafikler tek seferde işlenir.
        static readonly List<LineChart> dirty = new List<LineChart>();
        static bool flushQueued;
        bool queued;

        void Queue()
        {
            if (queued || !IsVisible) return;         // gizliyse görünür olunca zaten çizilir
            queued = true;
            dirty.Add(this);
            if (flushQueued) return;
            flushQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Render, flush);
        }

        static readonly Action flush = Flush;
        static void Flush()
        {
            flushQueued = false;
            for (int i = 0; i < dirty.Count; i++)
            {
                var c = dirty[i];
                c.queued = false;
                if (!c.IsVisible) continue;
                // Çizgi ve kayma aynı anda başlar (ayrı karelere düşerse çizgi bir an geri sıçrardı)
                c.StartFlow();
                if (c.ScaleChanged()) c.InvalidateVisual();
                else c.DrawNow();
                if (c.hovering) c.UpdateHover(c.lastMouse);       // veri kaydıkça fare bilgisi de güncellenir
            }
            dirty.Clear();
        }

        double TargetMax()
        {
            return AutoMax ? NiceMax(Math.Max(1, Math.Max(MaxOf(vals), MaxOf(vals2)) * 1.15)) : Max;
        }

        bool ScaleChanged()
        {
            return double.IsNaN(axisMax) || TargetMax() != axisMax;
        }

        // ---- Ölçek geçişi (4.1) ----
        // Otomatik ölçekte (disk, ağ) üst sınır değişince çizgi bir anda zıplamaz, ~0,25 sn'de yeni ölçeğine oturur.
        // Eksen yazıları hemen yeni değerlerini alır (rakamlar sayarak değişmez).
        double axisMax = double.NaN, drawMax = 100, morphFrom, morphT0;
        bool morphing;

        void SetScale(double target)
        {
            if (target == axisMax) return;
            bool animate = !double.IsNaN(axisMax) && axisMax > 0 && target > 0 && AppSettings.Anim != 0 && IsVisible && ActualWidth >= 180 && vals.Count >= 3;
            axisMax = target;
            if (!animate) { drawMax = target; morphing = false; return; }
            morphFrom = drawMax;
            morphT0 = Frames.Clock;
            if (morphing) return;
            morphing = true;
            Frames.Add(MorphStep, () => { morphing = false; drawMax = axisMax; });
        }

        bool MorphStep()
        {
            if (!morphing || !IsVisible || double.IsNaN(axisMax)) { morphing = false; if (!double.IsNaN(axisMax)) drawMax = axisMax; return false; }
            double t = Math.Min(1, (Frames.Now - morphT0) / (260 * AppSettings.AnimSpeed));
            double u = 1 - t, k = 1 - u * u * u;
            // Oran üzerinden (logaritmik) ilerler: 1 → 100 gibi büyük değişimlerde de eşit hızda görünür
            drawMax = t >= 1 ? axisMax : morphFrom * Math.Pow(axisMax / morphFrom, k);
            DrawNow();
            if (t < 1) return true;
            morphing = false;
            return false;
        }

        // ---- Akıcı kayma ----
        // Eskiden her yeni ölçümde çizgi bir adım birden sola sıçrıyordu. Yeni değer sağdan kayarak gelir: katman
        // iki ölçüm arasındaki sürenin ~%90'ında bir adım sola süzülür. Yalnızca görünen ve yeterince geniş
        // grafiklerde (çekirdek kutucukları gibi küçükler hariç) uygulanır.
        public static bool Flow = true;
        double pushAt = -1, pushMs = 1000;
        // Grafikten düşen son değer: kayarken sol kenarda boşluk kalmasın diye bir adım solda çizilir
        double dropped = double.NaN, dropped2 = double.NaN;

        void StopFlow()
        {
            if (!flowTt.HasAnimatedProperties && flowTt.X == 0) return;
            flowTt.BeginAnimation(TranslateTransform.XProperty, null);
            flowTt.X = 0;
        }

        void StartFlow()
        {
            double step = plotW / Math.Max(1, capacity - 1);
            if (!Flow || AppSettings.Anim == 0 || ActualWidth < 180 || vals.Count < 3 || step < 0.5) { StopFlow(); return; }
            double ms = Math.Max(150, pushMs * 0.9);
            var an = new DoubleAnimation(step, 0, TimeSpan.FromMilliseconds(ms));
            Timeline.SetDesiredFrameRate(an, FlowRate(step * labelPpd * 1000 / ms));
            an.Freeze();
            flowTt.BeginAnimation(TranslateTransform.XProperty, an);
        }

        // Kayma saniyede yalnızca birkaç ekran pikselidir (kart grafiğinde ~6, ayrıntı grafiğinde ~20). 165 Hz ekranda her
        // kareyi çizmek, çizginin 1/30 piksel oynadığı (gözle görülemeyen) yüzlerce ara kare üretip işlemciyi boşa yoruyordu.
        // Artık kare hızı harekete göre seçilir: her karede en az 1/4 ekran pikseli ilerler, ekran yenilemesinin tam böleni
        // olur (titreme yapmaz). Sayfa geçişleri, kaydırma ve diğer animasyonlar ekranın tam hızında kalır.
        // Ekran kartı hızlandırması olmayan bilgisayarda (uzak masaüstü, sanal makine) her kareyi işlemci çizer: yarı hız yeter.
        static readonly bool softDraw = (RenderCapability.Tier >> 16) == 0;

        static int FlowRate(double pxPerSec)
        {
            int hz = Frames.RefreshHz > 0 ? Frames.RefreshHz : 60;
            bool half = softDraw || !Frames.Active;
            double need = Math.Max(half ? 12 : 20, pxPerSec * (half ? 2 : 4));
            int k = Math.Max(1, (int)(hz / need));
            return Math.Max(half ? 10 : 15, (int)Math.Ceiling(hz / (double)k));
        }

        public void Push(double v)
        {
            vals.Add(v);
            if (vals.Count > capacity)
            {
                int n = vals.Count - capacity;
                dropped = vals[n - 1];
                vals.RemoveRange(0, n);
            }
            double now = Frames.Clock, dt = now - pushAt;
            if (pushAt >= 0 && dt > 150 && dt < 10000) pushMs = pushMs * 0.7 + dt * 0.3;     // ölçüm aralığını öğren
            pushAt = now;
            Queue();
        }

        public void Clear()
        {
            vals.Clear();
            vals2.Clear();
            dropped = dropped2 = axisMax = double.NaN;
            StopFlow();
            InvalidateVisual();
        }

        public void Load(IEnumerable<double> source)
        {
            vals.Clear();
            vals.AddRange(source);
            if (vals.Count > capacity) vals.RemoveRange(0, vals.Count - capacity);
            dropped = axisMax = double.NaN;
            StopFlow();
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 2 || h < 2) return;
            // Fare olaylarının boş alanlarda da gelmesi için saydam zemin
            if (HoverFormat != null) dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

            // Arka plan ızgarası (temaya göre)
            Brush gb = TryFindResource("ChartGrid") as Brush;
            if (gridPen == null || !ReferenceEquals(gb, gridBrush))
            {
                gridBrush = gb;
                gridPen = new Pen(gb ?? new SolidColorBrush(Color.FromArgb(28, 128, 128, 128)), 1);
                gridPen.Freeze();
            }
            var grid = gridPen;

            double max = TargetMax();
            SetScale(max);

            // 3.18: eksen etiketleri artık çizim alanının İÇİNE yazılmıyor. Solda etiketler için ayrı bir şerit açılır,
            // her etiket kendi çizgisinin tam ortasına hizalanır (%100 üst çizgi, %0 alt çizgi), çizgiler eşit aralıklıdır.
            // Etiketlerin yarısı taşmasın diye çizim alanına üstten ve alttan küçük bir pay bırakılır. Küçük grafiklerde
            // (çekirdek kutucukları) etiket yoktur, grafik tüm alanı kullanır.
            plotL = 0; plotT = 0; plotW = w; plotH = h;
            FormattedText[] labels = null;
            var fmt = AxisFormat ?? (!AutoMax && Max == 100 ? PercentFormat : null);
            double ppd = 1;
            try { ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            if (fmt == null) labelPpd = ppd;
            if (fmt != null && h >= 80 && w >= 160)
            {
                if (axisBrush == null) axisBrush = TryFindResource("TextDim") as Brush ?? Brushes.Gray;
                // Etiketler yalnızca ölçek, biçim ya da DPI değişince yeniden ölçülür (her saniye 5 x grafik sayısı kadar
                // yazı ölçümü yapılmasın; çoğu zaman üst sınır aynı kalır)
                if (labelCache == null || labelMax != max || !ReferenceEquals(labelFmt, fmt) || labelPpd != ppd || !ReferenceEquals(labelBrush, axisBrush))
                {
                    labelCache = new FormattedText[5];
                    labelW = 0;
                    for (int i = 0; i <= 4; i++)
                    {
                        labelCache[i] = new FormattedText(fmt(max * (4 - i) / 4.0), System.Globalization.CultureInfo.CurrentCulture,
                                                          FlowDirection.LeftToRight, axisFace, 10, axisBrush, ppd);
                        labelW = Math.Max(labelW, labelCache[i].Width);
                    }
                    labelMax = max; labelFmt = fmt; labelPpd = ppd; labelBrush = axisBrush;
                }
                labels = labelCache;
                double lw = labelW;
                double pad = Math.Ceiling(labels[0].Height / 2) + 1;
                plotL = Math.Ceiling(lw) + 10;
                plotT = pad;
                plotW = Math.Max(1, w - plotL);
                plotH = Math.Max(1, h - 2 * pad);
            }

            if (ShowGrid || labels != null)
            {
                int from = labels != null ? 0 : 1, to = labels != null ? 4 : 3;
                for (int i = from; i <= to; i++)
                {
                    double y = Math.Round(plotT + plotH * i / 4) + 0.5;            // ekran pikseline oturan 1 px çizgi
                    if (ShowGrid || i == 4) dc.DrawLine(grid, new Point(plotL, y), new Point(w, y));
                    if (labels != null)
                    {
                        var ft = labels[i];
                        dc.PushOpacity(0.85);
                        dc.DrawText(ft, new Point(plotL - 8 - ft.Width, Math.Round(y - ft.Height / 2)));
                        dc.Pop();
                    }
                }
            }

            // Çizgi katmanı: çizim alanıyla kırpılır (kayarken sağdan giren / soldan çıkan kısım görünmez)
            var clip = new Rect(plotL, -6, Math.Max(0, w - plotL), h + 12);
            if (clip != hostClip)
            {
                hostClip = clip;
                var cg = new RectangleGeometry(clip);
                cg.Freeze();
                host.Clip = cg;
            }
            DrawNow();
        }

        // Yalnızca çizgi katmanı (yerleşim ve zemin çizimi olmadan)
        void DrawNow()
        {
            if (plotW < 2 || plotH < 2) return;            // henüz hiç yerleşmedi: OnRender çizer
            using (var dc = seriesVis.RenderOpen()) DrawSeries(dc, drawMax);
        }

        void DrawSeries(DrawingContext dc, double max)
        {
            if (vals.Count < 2) return;

            if (pen == null)
            {
                pen = new Pen(new SolidColorBrush(lineColor), lineWidth) { LineJoin = PenLineJoin.Round };
                pen.Freeze();
                Brush f;
                if (Gradient)
                    f = new LinearGradientBrush(Color.FromArgb(110, lineColor.R, lineColor.G, lineColor.B),
                                                Color.FromArgb(0, lineColor.R, lineColor.G, lineColor.B), 90);
                else
                    f = new SolidColorBrush(Color.FromArgb(55, lineColor.R, lineColor.G, lineColor.B));
                f.Freeze();
                fill = f;
            }

            // Grafik doluysa düşen son değer bir adım solda çizilir (kayarken sol kenar boş kalmaz)
            bool lead = vals.Count >= capacity && !double.IsNaN(dropped);
            var pts = ToPoints(vals, max, buf1, lead ? dropped : double.NaN);
            int off = lead ? 1 : 0;           // fare noktası için kaydırma

            if (Fill)
            {
                var area = new StreamGeometry();
                using (var c = area.Open())
                {
                    c.BeginFigure(new Point(pts[0].X, plotT + plotH), true, true);
                    c.LineTo(pts[0], false, false);
                    Trace(c, pts);
                    c.LineTo(new Point(pts[pts.Count - 1].X, plotT + plotH), false, false);
                }
                area.Freeze();
                dc.DrawGeometry(fill, null, area);
            }

            var line = new StreamGeometry();
            using (var c = line.Open())
            {
                c.BeginFigure(pts[0], false, false);
                Trace(c, pts);
            }
            line.Freeze();
            dc.DrawGeometry(null, pen, line);

            if (vals2.Count >= 2)
            {
                if (pen2 == null)
                {
                    pen2 = new Pen(new SolidColorBrush(lineColor2), Math.Max(1.5, lineWidth))
                    { LineJoin = PenLineJoin.Round, DashStyle = new DashStyle(new double[] { 3, 2 }, 0) };
                    pen2.Freeze();
                }
                var p2 = ToPoints(vals2, max, buf2, vals2.Count >= capacity ? dropped2 : double.NaN);
                var l2 = new StreamGeometry();
                using (var c = l2.Open())
                {
                    c.BeginFigure(p2[0], false, false);
                    Trace(c, p2);
                }
                l2.Freeze();
                dc.DrawGeometry(null, pen2, l2);
            }

            // Fare konumu: dikey çizgi ve noktalar
            if (hoverIdx >= 0 && hoverIdx + off < pts.Count)
            {
                if (hoverPen == null)
                {
                    var hb = TryFindResource("TextDim") as Brush ?? Brushes.Gray;
                    hoverPen = new Pen(hb, 1) { DashStyle = new DashStyle(new double[] { 2, 2 }, 0) };
                    hoverPen.Freeze();
                }
                if (ringPen == null)
                {
                    // Noktaların çevresinde kart renginde ince halka: çizginin üstünde net seçilir
                    var rb = TryFindResource("CardBg") as Brush ?? Brushes.Black;
                    ringPen = new Pen(rb, 2);
                    ringPen.Freeze();
                }
                var hp = pts[hoverIdx + off];
                dc.DrawLine(hoverPen, new Point(hp.X, plotT), new Point(hp.X, plotT + plotH));
                int i2 = vals2.Count - (vals.Count - hoverIdx);
                if (i2 >= 0 && i2 < vals2.Count && pen2 != null)
                {
                    double y2 = plotT + plotH - Math.Min(vals2[i2], max) / max * plotH;
                    dc.DrawEllipse(pen2.Brush, ringPen, new Point(hp.X, y2), 3.5, 3.5);
                }
                dc.DrawEllipse(pen.Brush, ringPen, hp, 4.5, 4.5);
            }
        }

        static double MaxOf(List<double> l)
        {
            double m = 0;
            for (int i = 0; i < l.Count; i++) if (l[i] > m) m = l[i];
            return m;
        }

        // Otomatik ölçekte üst sınır yuvarlak bir sayıya çıkarılır (çeyrek adımı 1 / 2 / 2,5 / 5 x 10^n);
        // böylece eksen etiketleri 1,3 MB/s gibi düzensiz değil 0,5 / 1 / 1,5 / 2 MB/s gibi eşit ve okunaklı olur.
        static double NiceMax(double raw)
        {
            double step = raw / 4;
            double mag = Math.Pow(10, Math.Floor(Math.Log10(step)));
            double f = step / mag;
            double nf = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
            return nf * mag * 4;
        }

        // Nokta listeleri her çizimde yeniden ayrılmaz (saniyede onlarca grafik çiziliyor)
        readonly List<Point> buf1 = new List<Point>(64), buf2 = new List<Point>(64);

        List<Point> ToPoints(List<double> src, double max, List<Point> pts, double lead)
        {
            pts.Clear();
            int n = src.Count;
            double step = plotW / (capacity - 1);
            if (!double.IsNaN(lead))
                pts.Add(new Point(plotL + plotW - step * n, plotT + plotH - Math.Min(lead, max) / max * plotH));
            for (int i = 0; i < n; i++)
            {
                double x = plotL + plotW - step * (n - 1 - i);
                double y = plotT + plotH - Math.Min(src[i], max) / max * plotH;
                pts.Add(new Point(x, y));
            }
            return pts;
        }
    }
}
