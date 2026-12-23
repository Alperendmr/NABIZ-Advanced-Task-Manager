using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Nabiz
{
    // Sayfa geçişleri ve klavye kısayolları
    public partial class MainWindow
    {
        // ======================= SAYFA GEÇİŞİ =======================
        void Nav_Checked(object sender, RoutedEventArgs e)
        {
            string tag = (string)((RadioButton)sender).Tag;
            if (page == "proc" && tag != "proc")
            {
                SaveProcScroll();
                StopScrollAnim();
                HideSelJump();
                // 3.21: başka sekmeye geçince seçim kaldırılır; geri dönünce ilk açılıştaki gibi hiçbir işlem seçili olmaz
                selOverride = null;
                ProcGrid.SelectedItem = null;
                lastSel = null;
                procSelWasInView = false;
            }
            if (page == "svc" && tag != "svc" && svcOnly != null) { SetSvcOnly(null, ""); RefreshSvcView(); }     // dönüşte tüm liste
            page = tag;
            detailKind = null;
            needDrives = false;
            HideMemTip();
            UpdateOrderFreeze();

            FrameworkElement pg =
                tag == "proc" ? PageProcesses :
                tag == "perf" ? PagePerf :
                tag == "hist" ? PageHist :
                tag == "startup" ? PageStartup :
                tag == "users" ? PageUsers :
                tag == "net" ? PageNet :
                tag == "svc" ? PageServices : (FrameworkElement)PageSettings;

            FillPage(lastSnap);                    // yazılar sayfa görünmeden güncel değerleri alır
            if (tag == "perf") RefreshCoreLabels();
            ShowPage(pg);

            if (tag == "proc") Dispatcher.BeginInvoke(new Action(RestoreProcScroll), DispatcherPriority.Loaded);
            else if (tag == "startup") LoadStartup();
            else if (tag == "svc") LoadServicesSoft();
            else if (tag == "net") LoadNet();
            else if (tag == "set") UpdateSettingsInfo();
            if (!loading) AppSettings.LastPage = tag;      // "en son açık olan sayfa" ile başlamak için (kapanışta kaydedilir)
        }

        // Zaten seçili olan "Performans" sekmesine tekrar tıklayınca ayrıntı sayfasından geri döner
        void Nav_Click(object sender, RoutedEventArgs e)
        {
            string tag = (string)((RadioButton)sender).Tag;
            if (tag != "perf") return;
            if (PageDetail.Visibility == Visibility.Visible) DetailBack_Click(null, null);
            else if (PageDiag.Visibility == Visibility.Visible) DiagBack_Click(null, null);
        }

        void GoPage(string tag)
        {
            var rb = FindRadio(this, tag);
            if (rb != null) rb.IsChecked = true;
        }

        static RadioButton FindRadio(DependencyObject parent, string tag)
        {
            foreach (object o in LogicalTreeHelper.GetChildren(parent))
            {
                var d = o as DependencyObject;
                if (d == null) continue;
                var rb = d as RadioButton;
                if (rb != null && (rb.Tag as string) == tag && rb.GroupName == "Nav") return rb;
                var r = FindRadio(d, tag);
                if (r != null) return r;
            }
            return null;
        }

        // Ekran kartı donanım hızlandırması tam mı? (Tier 2) Yazılımla çizimde bitmap önbelleği kullanılmaz.
        static readonly bool gpuFull = (RenderCapability.Tier >> 16) >= 2;

        // 3.24: daha akıcı sayfa geçişi
        //  • Animasyon, yeni sayfanın yerleşimi ve ilk çizimi BİTTİKTEN sonra başlar. Eskiden ilk karede yerleşim
        //    (ve sekmenin veri yüklemesi) 100+ ms sürebiliyor, animasyon saati bu sırada ilerlediği için geçişin ilk
        //    yarısı atlanıyordu (takılma hissi). Artık sayfa bir kare görünmez çizilir, sonra hareket baştan oynar.
        //  • Geçiş boyunca sayfa ekran kartında tek bir resim olarak tutulur (BitmapCache): kayma / solma her karede
        //    yüzlerce öğeyi yeniden çizmek yerine tek resmi hareket ettirir. Geçiş bitince önbellek kaldırılır
        //    (yazılar yeniden tam keskinlikte çizilir).
        //  • Yumuşak yavaşlayan eğri (dördüncü derece) ve ekranın yenileme hızında oynatma (Frames.UseDisplayRate).
        int pageAnimSeq;

        void ShowPage(FrameworkElement target)
        {
            foreach (FrameworkElement p in PageHost.Children)
            {
                p.Visibility = (p == target) ? Visibility.Visible : Visibility.Collapsed;
                if (p != target && p.CacheMode != null) p.CacheMode = null;
            }

            int an = AppSettings.Anim;
            int seq = ++pageAnimSeq;
            target.BeginAnimation(OpacityProperty, null);
            target.Opacity = 1;
            target.RenderTransform = Transform.Identity;
            target.CacheMode = null;
            if (an == 0) return;

            target.Opacity = 0;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (seq != pageAnimSeq) return;                       // bu arada başka sayfaya geçildi
                if (target.Visibility != Visibility.Visible || !IsVisible) { target.Opacity = 1; return; }
                AnimatePageIn(target, an);
            }), DispatcherPriority.Loaded);
        }

        void AnimatePageIn(FrameworkElement target, int an)
        {
            var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            double dur = an == 2 ? 380 : 260;
            bool stagger = an == 2 && (target == PagePerf || target == PageProcesses || target == PageHist);
            BitmapCache cache = null;
            if (gpuFull && !stagger)
            {
                cache = new BitmapCache { SnapsToDevicePixels = true };
                target.CacheMode = cache;
            }
            string fx = AppSettings.PageFx;
            if (fx == "slide" || fx == "rise")
            {
                bool x = fx == "slide";
                double from = an == 2 ? 40 : 22;
                var tt = new TranslateTransform(x ? from : 0, x ? 0 : from);
                target.RenderTransform = tt;
                tt.BeginAnimation(x ? TranslateTransform.XProperty : TranslateTransform.YProperty,
                    new DoubleAnimation(from, 0, Ms(dur)) { EasingFunction = ease });
            }
            else if (fx == "zoom")
            {
                var st = new ScaleTransform(0.965, 0.965);
                target.RenderTransformOrigin = new Point(0.5, 0.3);
                target.RenderTransform = st;
                var z = new DoubleAnimation(0.965, 1, Ms(dur)) { EasingFunction = ease };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, z);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, z);
            }
            // Görünürlük hareketten biraz önce tamamlanır: içerik erken okunur, sonda yalnızca yumuşak oturma kalır
            var op = new DoubleAnimation(0, 1, Ms(dur * 0.7)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            var tgt = target;
            DispatcherTimer done = new DispatcherTimer(DispatcherPriority.Background) { Interval = Ms(dur + 30) };
            done.Tick += (a, b) =>
            {
                done.Stop();
                // Animasyon saatleri bırakılır, önbellek kaldırılır (başka bir geçiş başlamadıysa)
                if (tgt.Visibility != Visibility.Visible || tgt.Opacity < 0.999) return;
                if (cache != null && ReferenceEquals(tgt.CacheMode, cache)) tgt.CacheMode = null;
                tgt.BeginAnimation(OpacityProperty, null);
                tgt.Opacity = 1;
            };
            target.BeginAnimation(OpacityProperty, op);
            done.Start();

            // "Bol" modda kutucuklar sırayla belirir
            if (stagger)
            {
                if (target == PagePerf) Stagger(PerfGrid);
                else if (target == PageProcesses) Stagger(ChipsGrid);
                else if (target == PageHist) Stagger(HistChips);
            }
        }

        void Stagger(Panel panel)
        {
            if (panel == null) return;
            for (int i = 0; i < panel.Children.Count; i++)
            {
                var el = panel.Children[i];
                el.Opacity = 0;
                var anim = new DoubleAnimation(0, 1, Ms(320)) { BeginTime = Ms(70 * i) };
                anim.Completed += (a, b) => { el.BeginAnimation(OpacityProperty, null); el.Opacity = 1; };
                el.BeginAnimation(OpacityProperty, anim);
            }
        }

        void Top_Changed(object sender, RoutedEventArgs e)
        {
            Topmost = TopChk.IsChecked == true;
            if (loading) return;
            AppSettings.Top = Topmost;
            AppSettings.Save();
        }

        void Pause_Changed(object sender, RoutedEventArgs e)
        {
            paused = PauseChk.IsChecked == true;
            if (paused) StatusText.Text = Loc.T("Güncelleme duraklatıldı");
        }

        // ======================= KISAYOLLAR =======================
        static readonly string[] pageOrder = { "proc", "perf", "hist", "startup", "users", "net", "svc", "set" };

        // Açık sayfanın arama kutusu ve aramanın süzdüğü tablo
        TextBox PageSearch(out DataGrid grid)
        {
            grid = page == "proc" ? ProcGrid : page == "net" ? NetGrid : page == "svc" ? ServiceGrid
                 : page == "hist" ? (LogGrid.IsVisible ? LogGrid : HistGrid) : null;
            return page == "proc" ? SearchBox : page == "net" ? NetSearch : page == "svc" ? SvcSearch : page == "hist" ? HistSearch : null;
        }

        // Performans ayrıntısından ya da "Hızlı tanı"dan bir önceki sayfaya döner; geri dönülecek yer yoksa false (4.1)
        bool GoBack()
        {
            if (PageDetail.IsVisible) DetailBack_Click(null, null);
            else if (PageDiag.IsVisible) DiagBack_Click(null, null);
            else return false;
            return true;
        }

        // Esc'i açık menü, arama ya da yazarak bulma kullanmadıysa "geri" demektir
        void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && GoBack()) e.Handled = true;
        }

        void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.XButton1 && GoBack()) e.Handled = true;
        }

        void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Ctrl+1 … Ctrl+8: sayfalar; Ctrl+Tab / Ctrl+Shift+Tab: sonraki / önceki sayfa (4.1)
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
            {
                int k = e.Key >= Key.D1 && e.Key <= Key.D8 ? e.Key - Key.D1 : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad8 ? e.Key - Key.NumPad1 : -1;
                if (e.Key == Key.Tab)
                {
                    int d = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? pageOrder.Length - 1 : 1;
                    k = (Math.Max(0, Array.IndexOf(pageOrder, page)) + d) % pageOrder.Length;
                }
                if (k >= 0) { GoPage(pageOrder[k]); e.Handled = true; return; }
            }
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (e.Key == Key.F)
                {
                    // Her sayfa kendi arama kutusuna gider
                    DataGrid grid;
                    TextBox box = PageSearch(out grid);
                    if (box != null && box.IsVisible)
                    {
                        box.Focus();
                        box.SelectAll();
                        e.Handled = true;
                    }
                }
                else if (e.Key == Key.T)
                {
                    ThemeToggle_Click(null, null);
                    e.Handled = true;
                }
                else if (e.Key == Key.N)
                {
                    RunNew_Click(null, null);
                    e.Handled = true;
                }
                return;
            }

            if (e.Key == Key.F5)
            {
                if (page == "net") LoadNet();
                else if (page == "svc") LoadServices();
                else if (page == "startup") LoadStartup();
                else if (PageDiag.Visibility == Visibility.Visible) DiagAgain_Click(null, null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                // Arama kutusundayken Esc: aramayı temizler, tabloya döner (4.1: yalnızca İşlemler'de değil, her sayfada)
                DataGrid grid;
                TextBox box = PageSearch(out grid);
                if (box != null && box.IsKeyboardFocused)
                {
                    box.Text = "";
                    grid.Focus();
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Delete && page == "proc" && ProcGrid.IsKeyboardFocusWithin)
            {
                EndTask_Click(null, null);
                e.Handled = true;
            }
        }
    }
}
