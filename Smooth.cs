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
        // Step true dönerse iş sürüyor. Cancel: iş yarıda bırakılırsa (pencere küçültüldü / gizlendi, hata) çağrılır.
        // 4.1: eskiden yarıda kalan işin sahibine haber verilmiyordu; kaydırma sürerken pencere küçültülürse o listede
        // fare tekerleği uygulama kapanana kadar çalışmıyordu.
        struct Job { public Func<bool> Step; public Action Cancel; }
        static readonly List<Job> jobs = new List<Job>();
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        static bool hooked;
        static TimeSpan lastRt;
        static double frameNow;

        // Şu anki karenin zamanı (ms). Kare dışında çağrılırsa gerçek saat döner.
        public static double Now { get { return hooked ? frameNow : clock.Elapsed.TotalMilliseconds; } }
        public static double Clock { get { return clock.Elapsed.TotalMilliseconds; } }

        // Pencere önde mi (arka plandayken grafik kayması daha seyrek kareyle çizilir; oyun / video oynatılırken yük azalır)
        public static bool Active = true;

        public static void Add(Func<bool> step, Action cancel = null)
        {
            jobs.Add(new Job { Step = step, Cancel = cancel });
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
                var j = jobs[i];
                bool keep = false, broken = minimized;
                if (!minimized)
                    try { keep = j.Step(); } catch { broken = true; }
                if (keep && !broken) continue;
                jobs.RemoveAt(i);
                if (broken && j.Cancel != null) try { j.Cancel(); } catch { }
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

    // Yumuşak kaydırma: ScrollViewer'ın konumu canlandırılamadığı için her karede elle ilerletilir.
    //  • Tekerlek: her "tık"ta sayfayı birden atlatmak yerine ~0,2 sn'de, yavaşlayarak kaydırır. Art arda çevirmeler
    //    birikir (hedef ilerler). Yalnızca piksel kaydıran listelere / sayfalara uygulanır; satır satır kaydıran (eski
    //    tip) listelerde ve Ctrl / Shift basılıyken Windows'un davranışı korunur.
    //  • To(): kodun istediği kaydırmalar (seçili işlemi takip, "seçili işleme git"). 4.1: bunların ayrı bir motoru
    //    vardı; ikisi birleştirildi, "Animasyon hızı" ayarına da uyuyor.
    static class SmoothWheel
    {
        public static bool Enabled = true;
        sealed class St
        {
            public double From, Target, T0, Dur;
            public bool On;
            public Action Done;
            public void Finish()
            {
                On = false;
                var d = Done;
                Done = null;
                if (d != null) d();
            }
        }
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
            // Hızlı art arda çevirmelerde süre kısalır: liste parmağı izler, geride kalmaz
            Go(sv, st, target, st.On ? 140 : 200);
        }

        // Süren kaydırmayı olduğu yerde bırakır (kullanıcı kaydırma çubuğunu tuttu, sayfa değişti ...)
        public static void Stop(ScrollViewer sv)
        {
            St st;
            if (sv == null || !states.TryGetValue(sv, out st) || !st.On) return;
            st.From = st.Target = sv.VerticalOffset;
            st.T0 = -1e9;                                  // sonraki karede hareketsiz biter
        }

        // Kodun istediği yumuşak kaydırma; bitince (ya da kullanıcı tekerlekle devralınca) done çağrılır
        public static void To(ScrollViewer sv, double target, double ms, Action done)
        {
            target = Math.Max(0, Math.Min(sv.ScrollableHeight, target));
            var st = states.GetValue(sv, _ => new St());
            if (AppSettings.Anim == 0 || Math.Abs(target - sv.VerticalOffset) < 1)
            {
                sv.ScrollToVerticalOffset(target);
                st.Target = target; st.From = target;
                if (done != null) done();
                return;
            }
            Go(sv, st, target, ms);
            st.Done = done;
        }

        static void Go(ScrollViewer sv, St st, double target, double ms)
        {
            st.From = sv.VerticalOffset;
            st.Target = target;
            st.T0 = Frames.Now;
            st.Dur = Math.Max(1, ms * AppSettings.AnimSpeed);
            if (st.On)
            {
                var old = st.Done;                     // önceki istek yarıda devralındı
                st.Done = null;
                if (old != null) old();
                return;
            }
            st.On = true;
            var wr = new WeakReference<ScrollViewer>(sv);
            Frames.Add(() =>
            {
                ScrollViewer s;
                if (!wr.TryGetTarget(out s) || !s.IsVisible) { st.Finish(); return false; }
                double t = Math.Min(1, (Frames.Now - st.T0) / st.Dur);
                double u = 1 - t, k = 1 - u * u * u * u;            // yumuşak yavaşlama (dördüncü derece)
                double y = st.From + (st.Target - st.From) * k;
                if (Math.Abs(y - s.VerticalOffset) >= 0.25 || t >= 1) s.ScrollToVerticalOffset(t >= 1 ? st.Target : y);
                if (t < 1) return true;
                st.Finish();
                return false;
            }, st.Finish);
        }
    }
}
