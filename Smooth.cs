using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Nabiz
{
    // ---- Akıcılık yardımcıları ----
    // Ortak "kare saati": yalnızca bir şey hareket ederken CompositionTarget.Rendering'e bağlanır ve iş bitince ayrılır.
    // 3.24: kare sınırı (~30 kare/sn) kaldırıldı; ekranın yenileme hızında (60 / 120 / 144 / 165 Hz ...) çalışır.
    // Aynı karedeki tüm işler aynı zamanı (Now) kullanır, böylece hareketler kareye tam oturur, titremez.
    // Pencere simge durumundayken hiç çalışmaz (boşuna işlemci harcanmaz).
    static class Frames
    {
        static readonly List<Func<bool>> jobs = new List<Func<bool>>();    // true dönerse iş sürüyor
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        static bool hooked;
        static TimeSpan lastRt;
        static double frameNow;

        // Şu anki karenin zamanı (ms). Kare dışında çağrılırsa gerçek saat döner.
        public static double Now { get { return hooked ? frameNow : clock.Elapsed.TotalMilliseconds; } }
        public static double Clock { get { return clock.Elapsed.TotalMilliseconds; } }

        public static void Add(Func<bool> job)
        {
            jobs.Add(job);
            if (hooked) return;
            hooked = true;
            frameNow = clock.Elapsed.TotalMilliseconds;
            CompositionTarget.Rendering += OnFrame;
        }

        static void OnFrame(object sender, EventArgs e)
        {
            // WPF aynı kare için Rendering'i birden fazla kez çağırabilir: yalnızca yeni karede çalışılır
            var re = e as RenderingEventArgs;
            if (re != null)
            {
                if (re.RenderingTime == lastRt) return;
                lastRt = re.RenderingTime;
            }
            frameNow = clock.Elapsed.TotalMilliseconds;
            var w = Application.Current != null ? Application.Current.MainWindow : null;
            bool minimized = w != null && (w.WindowState == WindowState.Minimized || !w.IsVisible);
            for (int i = jobs.Count - 1; i >= 0; i--)
            {
                bool keep;
                try { keep = !minimized && jobs[i](); } catch { keep = false; }
                if (!keep) jobs.RemoveAt(i);
            }
            if (jobs.Count == 0)
            {
                CompositionTarget.Rendering -= OnFrame;
                hooked = false;
            }
        }

        // WPF animasyonları varsayılan olarak 60 kare/sn ile sınırlıdır. 60 Hz'den hızlı ekranlarda (120 / 144 / 165 Hz)
        // tüm geçişler ekranın kendi hızında oynatılsın diye varsayılan kare hızı ekran yenileme hızına çıkarılır.
        // Yalnızca bir animasyon oynarken kare üretilir; boştayken ek işlemci / ekran kartı yükü yoktur.
        public static int RefreshHz;
        public static void UseDisplayRate()
        {
            try
            {
                int hz = Native.DisplayHz();
                if (hz < 30 || hz > 1000) hz = 60;
                RefreshHz = Math.Min(hz, 240);
                if (RefreshHz > 60)
                    Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline),
                        new FrameworkPropertyMetadata { DefaultValue = (int?)RefreshHz });
            }
            catch { RefreshHz = 60; }
        }
    }

    // Fare tekerleğiyle yumuşak kaydırma: tekerlek her "tık"ta sayfayı birden atlatmak yerine ~0,18 sn'de, yavaşlayarak
    // kaydırır. Art arda çevirmeler birikir (hedef ilerler). Yalnızca piksel kaydıran listelere / sayfalara uygulanır;
    // satır satır kaydıran (eski tip) listelerde ve Ctrl / Shift basılıyken Windows'un davranışı korunur.
    static class SmoothWheel
    {
        public static bool Enabled = true;
        sealed class St { public double From, Target, T0, Dur; public bool On; }
        static readonly ConditionalWeakTable<ScrollViewer, St> states = new ConditionalWeakTable<ScrollViewer, St>();

        public static void Register()
        {
            EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnWheel));
        }

        static bool PixelScroll(ScrollViewer sv)
        {
            if (!sv.CanContentScroll) return true;
            var ic = sv.TemplatedParent as ItemsControl;
            return ic != null && VirtualizingPanel.GetScrollUnit(ic) == ScrollUnit.Pixel;
        }

        static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (!Enabled || AppSettings.Anim == 0 || e.Handled) return;
            var sv = sender as ScrollViewer;
            if (sv == null || sv.ScrollableHeight <= 0 || Keyboard.Modifiers != ModifierKeys.None || !PixelScroll(sv)) return;
            var st = states.GetValue(sv, _ => new St());
            double basis = st.On ? st.Target : sv.VerticalOffset;
            double step = 48 * Math.Max(1, SystemParameters.WheelScrollLines) / 3.0;   // Windows ayarına göre (~48 px / tık)
            double target = Math.Max(0, Math.Min(sv.ScrollableHeight, basis - e.Delta / 120.0 * step));
            if (Math.Abs(target - sv.VerticalOffset) < 0.5 && !st.On) return;          // kenarda: dış sayfa kaysın
            e.Handled = true;
            st.From = sv.VerticalOffset;
            st.Target = target;
            st.T0 = Frames.Now;
            // Hızlı art arda çevirmelerde süre kısalır: liste parmağı izler, geride kalmaz
            st.Dur = (st.On ? 140.0 : 200.0) * AppSettings.AnimSpeed;
            if (st.On) return;
            st.On = true;
            var wr = new WeakReference<ScrollViewer>(sv);
            Frames.Add(() =>
            {
                ScrollViewer s;
                if (!wr.TryGetTarget(out s) || !s.IsVisible) { st.On = false; return false; }
                double t = Math.Min(1, (Frames.Now - st.T0) / Math.Max(1, st.Dur));
                double k = 1 - Math.Pow(1 - t, 4);                  // yumuşak yavaşlama (dördüncü derece)
                double y = st.From + (st.Target - st.From) * k;
                if (Math.Abs(y - s.VerticalOffset) >= 0.25 || t >= 1) s.ScrollToVerticalOffset(t >= 1 ? st.Target : y);
                if (t >= 1) { st.On = false; return false; }
                return true;
            });
        }
    }
}
