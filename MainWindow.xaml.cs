using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Nabiz
{
    public partial class MainWindow : Window
    {
        // ======================= ALANLAR =======================
        readonly int cores = Environment.ProcessorCount;
        readonly ObservableCollection<ProcessItem> items = new ObservableCollection<ProcessItem>();
        readonly Dictionary<int, ProcessItem> map = new Dictionary<int, ProcessItem>();
        readonly ConcurrentDictionary<int, ProcState> states = new ConcurrentDictionary<int, ProcState>();
        readonly HashSet<int> suspended = new HashSet<int>();
        readonly ListCollectionView view;
        readonly DispatcherTimer timer;

        // Ayrıntı sayfası (yerinde güncellenen listeler: ekran titremez)
        readonly ObservableCollection<KV> detKv = new ObservableCollection<KV>();
        readonly ObservableCollection<Row> detRows = new ObservableCollection<Row>();
        string detTableKey;

        // Diğer sayfalar
        readonly ObservableCollection<ServiceItem> svcItems = new ObservableCollection<ServiceItem>();
        readonly Dictionary<string, ServiceItem> svcMap = new Dictionary<string, ServiceItem>(StringComparer.OrdinalIgnoreCase);
        readonly ListCollectionView svcView;
        readonly ObservableCollection<ConnItem> netItems = new ObservableCollection<ConnItem>();
        readonly Dictionary<string, ConnItem> netMap = new Dictionary<string, ConnItem>();
        readonly ListCollectionView netView;
        readonly ObservableCollection<StartupItem> startItems = new ObservableCollection<StartupItem>();
        readonly ObservableCollection<UserRow> userRows = new ObservableCollection<UserRow>();
        readonly Dictionary<string, UserRow> userMap = new Dictionary<string, UserRow>();
        readonly Dictionary<string, HistAcc> histAcc = new Dictionary<string, HistAcc>(StringComparer.OrdinalIgnoreCase);
        readonly ObservableCollection<HistItem> histItems = new ObservableCollection<HistItem>();
        readonly Dictionary<string, HistItem> histMap = new Dictionary<string, HistItem>(StringComparer.OrdinalIgnoreCase);
        readonly ListCollectionView histView;

        bool busy, paused, loading = true, treeDirty, netBusy, showCores, isAdmin;
        internal static bool Elevated;             // NABIZ yönetici izniyle mi çalışıyor (UserShell)
        long lastMs;
        DateTime lastNet = DateTime.MinValue;
        Snapshot lastSnap;

        volatile HwInfo hw;
        volatile SlowData slow = new SlowData();

        string cpuName = "";
        string page = "proc";
        string detailKind;            // açık ayrıntı sayfası: cpu / ram / gpu / disk / net
        volatile bool needDrives;     // sürücü listesi sadece disk ayrıntısı açıkken okunur

        DateTime findMsgUntil = DateTime.MinValue;

        LineChart[] cardCoreCharts;         // kart içindeki çekirdek grafikleri
        TextBlock[] cardCoreLabels;
        LineChart[] detCoreCharts;          // ayrıntı sayfasındaki mantıksal işlemci grafikleri
        TextBlock[] detCoreLabels;
        bool detAllCores, compactSide;
        List<string[]> monitors;
        readonly HashSet<string> protoFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int selIdx = -1;
        int tickNo;
        DateTime gcAt = DateTime.UtcNow;

        // Belleği toparlar; pencere simge durumundaysa çalışma kümesi de Windows'a geri verilir
        static void TrimMemory(bool workingSet)
        {
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                if (workingSet) Native.EmptyWorkingSet(Native.GetCurrentProcess());
            }
            catch { }
        }
        string netAdpFilter;                 // null = tüm adaptörler
        string netTabSig = "";
        bool suppressDetSel, detKeyPid;
        string driveSel;
        DataGridRow downRow;
        bool downWasSelected;
        // Tıklama dizisi: dizinin ilk tıkında satır zaten seçili miydi? (hızlı art arda tıklamalar da aç/kapat yapar,
        // ama seçili olmayan satıra çift tıklamak ayrıntıyı açıp hemen kapatmaz)
        DataGridRow seqRow;
        bool seqStartSelected;
        ProcessItem lastSel;
        string treeSortPath = "Name";              // ağaç görünümünde kardeşlerin sıralandığı sütun
        ListSortDirection treeSortDir = ListSortDirection.Ascending;
        static readonly Dictionary<string, System.Reflection.PropertyInfo> propCache = new Dictionary<string, System.Reflection.PropertyInfo>();                 // ayrıntı durumunun hangi işleme ait olduğu
        List<string[]> drivesCache;          // sürücü listesi birkaç saniyede bir okunur
        Dictionary<string, double[]> lastDio; // son ölçümdeki sürücü başına okuma / yazma hızı
        DateTime drivesAt = DateTime.MinValue, driveInfoAt = DateTime.MinValue, histSavedAt = DateTime.UtcNow;
        int toolLen;
        double kvFull = 352;

        // Yeni durum alanları
        string typeFilter = "all";          // işlem türü süzgeci: all / app / bg / win
        string netDetMode = "adp";          // ağ ayrıntısı: adp (adaptörler) / app (uygulamalar)
        bool suppressTab, sysBuilt, settingsLoading;
        double lastGpuVal;
        bool gpuKnown;
        readonly Dictionary<string, TextBlock> sysLive = new Dictionary<string, TextBlock>();
        static readonly ConcurrentDictionary<string, string[]> verCache = new ConcurrentDictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        static readonly string WinDirS = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";     // "C:\\Windows.old" ile karışmasın diye sonu ters bölü
        static readonly HashSet<string> winProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "svchost", "dwm", "fontdrvhost", "sihost", "taskhostw", "RuntimeBroker", "conhost"
        };

        // Önce en yüksek değer gelsin diye ilk tıkta AZALAN sıralanan sütunlar
        static readonly HashSet<string> numericCols = new HashSet<string>
        {
            "Cpu", "MemMb", "IoMbs", "Threads", "Handles", "Pid", "Gpu", "GpuMemMb", "NetBps", "NetSent", "NetRecv",
            "NetTotSent", "NetTotRecv", "ReadMbs", "WriteMbs", "MemPct", "PrivMb", "PeakMb", "CpuSec", "Session", "Created", "PrioRank"
        };

        static readonly HashSet<string> critical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "csrss", "wininit", "winlogon", "smss", "services", "lsass", "system", "svchost", "dwm"
        };

        const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        // ======================= BAŞLANGIÇ =======================
        public MainWindow()
        {
            Loc.Lang = AppSettings.Lang;
            InitializeComponent();
            tray = new Tray(this);
            // Windows ile başlarken gizli açılış
            startHidden = AppSettings.StartMin && Environment.GetCommandLineArgs().Any(a => a == "--autostart");
            if (startHidden) { ShowActivated = false; ShowInTaskbar = false; WindowState = WindowState.Minimized; }
            RestorePlacement();
            Loaded += (a, b) =>
            {
                if (startHidden) { prevState = restoreMax ? WindowState.Maximized : WindowState.Normal; HideToTray(); }
                else UpdateTray();
            };
            // 3.22.1: pencere ilk çizildiğinde öne getirilir (yönetici kopyası Görev Zamanlayıcı'dan açıldığında
            // diğer programların arkasında kalıyordu)
            EventHandler firstShow = null;
            firstShow = (a, b) =>
            {
                ContentRendered -= firstShow;
                if (startHidden) return;
                BringToFront();
            };
            ContentRendered += firstShow;
            if (Application.Current != null) Application.Current.SessionEnding += (a, b) => reallyExit = true;
            isAdmin = Elevated = IsAdmin();
            ReadCpuInfo();
            BuildCores();

            if (!menuHooked)
            {
                menuHooked = true;
                EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(Menu_Opened));
            }

            // İşlem listesi: canlı sıralama sayesinde satırlar yerinde kayar, liste yanıp sönmez
            view = (ListCollectionView)CollectionViewSource.GetDefaultView(items);
            view.Filter = FilterProc;
            view.IsLiveFiltering = true;
            view.LiveFilteringProperties.Add("TypeKey");
            view.LiveFilteringProperties.Add("TreeHidden");
            view.IsLiveSorting = true;              // yalnızca etkin sıralama sütunu izlenir (SortBy)
            ProcGrid.ItemsSource = view;
            SortBy("Name", ListSortDirection.Ascending);
            // Seçili işlem düğmesi (SelJump) kaydırınca güncellenir; kullanıcı kaydırırsa yumuşak kaydırma durur
            ProcGrid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((a, b) => { if (!scrollAnimOn) UpdateSelJump(); }));
            ProcGrid.PreviewMouseWheel += (a, b) => StopScrollAnim();

            foreach (var g in Grids()) ColumnFit.Attach(g);
            ProcGrid.Resources["DetailsWidth"] = 900.0;
            ServiceGrid.Resources["SvcDetailsWidth"] = 900.0;
            DetKv.ItemsSource = detKv;
            DetGrid.ItemsSource = detRows;

            // Kartlardaki grafikler de fareyle üzerine gelince o anın değerini ve hangi çizginin ne olduğunu gösterir
            // Yatay çizgilerin başındaki değerler: yüzde grafiklerinde %25 / %50 / %75 / %100, disk ve ağda hız
            LineChart.PercentFormat = Pct;
            DiskChart.AxisFormat = v => Fmt.Rate(v * 1048576.0);
            NetChart.AxisFormat = v => Fmt.NetRate(v * 1024.0);
            CpuChart.HoverFormat = HoverFor("cpu");
            RamChart.HoverFormat = HoverFor("ram");
            GpuChart.HoverFormat = HoverFor("gpu");
            DiskChart.HoverFormat = HoverFor("disk");
            NetChart.HoverFormat = HoverFor("net");

            histView = (ListCollectionView)CollectionViewSource.GetDefaultView(histItems);
            histView.Filter = FilterHist;
            histView.IsLiveFiltering = true;
            histView.LiveFilteringProperties.Add("Running");
            histView.SortDescriptions.Add(new SortDescription("CpuSec", ListSortDirection.Descending));
            histView.IsLiveSorting = true;
            histView.LiveSortingProperties.Add("CpuSec");       // yalnızca etkin sıralama sütunu izlenir
            HistGrid.Sorting += (a, b) =>
            {
                string path = b.Column.SortMemberPath;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    histView.LiveSortingProperties.Clear();
                    if (!string.IsNullOrEmpty(path) && path != "Name") histView.LiveSortingProperties.Add(path);
                }), DispatcherPriority.Background);
            };
            HistGrid.ItemsSource = histView;
            foreach (var col in HistGrid.Columns)
                if (col.SortMemberPath == "CpuSec") col.SortDirection = ListSortDirection.Descending;
            LoadHistFile();

            UserGrid.ItemsSource = userRows;
            // Gerçek kullanıcılar üstte, Windows hesapları altta
            var uv = CollectionViewSource.GetDefaultView(userRows);
            uv.SortDescriptions.Add(new SortDescription("IsSys", ListSortDirection.Ascending));
            uv.SortDescriptions.Add(new SortDescription("MemMb", ListSortDirection.Descending));

            svcView = (ListCollectionView)CollectionViewSource.GetDefaultView(svcItems);
            svcView.Filter = FilterSvc;
            ServiceGrid.ItemsSource = svcView;

            netView = (ListCollectionView)CollectionViewSource.GetDefaultView(netItems);
            netView.Filter = FilterNet;
            NetGrid.ItemsSource = netView;

            StartupGrid.ItemsSource = startItems;

            // Kayıtlı ayarları ekrana yansıt (Ayarlar sayfası: SyncSettingsUi)
            TopChk.IsChecked = AppSettings.Top;
            Topmost = AppSettings.Top;

            BuildAccentSwatches();
            SyncSettingsUi();
            Accent.Apply(AppSettings.Accent);
            ApplyColumns();
            ApplyUi();
            UpdateSidebar(true);

            ApplyChartColors();
            UpdateThemeUi();
            UpdateSettingsInfo();

            loading = false;
            // 4.1: açılış sayfası ayarlardan seçilir (ya da en son açık olan sayfa)
            string startPg = AppSettings.StartPage == "last" ? AppSettings.LastPage : AppSettings.StartPage;
            if (Array.IndexOf(pageOrder, startPg) > 0) GoPage(startPg);
            else NavProc.IsChecked = true;
            if (AppSettings.TreeDefault) TreeChk.IsChecked = true;
            else RestoreSort();                     // ağaç açılınca Tree_Changed zaten uygular
            UpdateSelBar();
            if (Loc.Lang == "en") Loc.Walk(this);
            Loc.Case(this);                         // düğme, menü, sütun ve sayfa başlıklarında büyük harf düzeni
            if (AppSettings.Anim > 0 && AppSettings.StartFade)
            {
                // Açılışta içerik yumuşakça belirir ve hafifçe yükselir
                RootGrid.Opacity = 0;
                var rt = new TranslateTransform(0, 14);
                RootGrid.RenderTransform = rt;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                // 3.22: açılış geçişi kısaltıldı (450 → 220 ms): pencere daha erken "hazır" görünür
                var fa = new DoubleAnimation(0, 1, Ms(220));
                fa.Completed += (a, b) => { RootGrid.BeginAnimation(OpacityProperty, null); RootGrid.Opacity = 1; };
                RootGrid.BeginAnimation(OpacityProperty, fa);
                var ma = new DoubleAnimation(14, 0, Ms(280)) { EasingFunction = ease };
                ma.Completed += (a, b) => { RootGrid.RenderTransform = Transform.Identity; };   // animasyon saati bırakılır
                rt.BeginAnimation(TranslateTransform.YProperty, ma);
            }

            BuildTools();
            HookToolInputs();
            UpdateTermCmd();
            SetupTypeAhead();
            HookGridHeaders();
            LoadRules();
            HookCardHover();
            BuildTempBadges();
            PerfScroll.SizeChanged += (a, b) => LayoutPerf();
            DetChartCard.SizeChanged += (a, b) => { if (detAllCores) LayoutCores(); };
            PageDetail.SizeChanged += (a, b) => SetDetChartHeight();
            DetGrid.SizeChanged += (a, b) => { if (b.WidthChanged) FitDetColumns(); };
            DetTableArea.SizeChanged += (a, b) => { if (b.HeightChanged) SizeDriveCard(); };
            if (AppSettings.ShowCores) SetCoresVisible(true, false);
            DetKv.SizeChanged += (a, b) => LayoutKv();

            // İşlem başına ağ kullanımı (yönetici gerekir; olmazsa sessizce kapalı kalır)
            NetMon.Start();

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AppSettings.Interval) };
            timer.Tick += Tick;
            timer.Start();
            FirstTicks();

            // Donanım bilgisi (RAM hızı, önbellek, disk modeli vb.): son bilinen bilgiler diskten anında gelir,
            // taze bilgi arka planda WMI ile okunur (WMI 1-2 sn sürer; eskiden bu sürede kart alt yazıları boştu).
            hw = HwCache.Load();
            LoadHardware(hw != null);
            SlowLoop();
            PreloadServices();
            Deactivated += (a, b) => { HideMemTip(); LineChart.HideAnyTip(); Frames.Active = false; };
            Activated += (a, b) => Frames.Active = true;

            // Ayrıntı sayfalarında kullanılan sayaçlar önceden açılır: ilk açılışta değerler beklemeden gelir
            Task.Run(() =>
            {
                try { double m1, m2, m3; MemPdh.Read(out m1, out m2, out m3); } catch { }
                try { DiskLatency.Ms(); } catch { }
            });
        }

        async void LoadHardware(bool cached)
        {
            try
            {
                // Önbellek varsa tazeleme açılışın yoğun ilk saniyelerinden sonra yapılır
                if (cached) await Task.Delay(4000);
                var fresh = await Task.Run(() => Hw.Load(cores));
                if (fresh == null) return;
                hw = fresh;
                await Task.Run(() => HwCache.Save(fresh));
                LoadMonitors();                                       // monitörler de hazır olsun (GPU / Sistem ayrıntısı)
                if (lastSnap != null && detailKind != null && PageDetail.Visibility == Visibility.Visible) UpdateDetail(lastSnap, false);
            }
            catch { }
        }

        // Pencereyi öne getirir. Windows başka bir program öndeyken pencerenin kendini öne almasını engelleyebilir;
        // kısa bir "en üstte" geçişi pencereyi yine de görünür kılar (odağı zorla çalmaz, yalnızca üste çıkarır).
        void BringToFront()
        {
            try
            {
                if (WindowState == WindowState.Minimized) WindowState = restoreMax ? WindowState.Maximized : WindowState.Normal;
                Activate();
                var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (h != IntPtr.Zero && !Native.SetForegroundWindow(h) && !Topmost)
                {
                    Topmost = true;
                    Topmost = false;
                }
                Topmost = AppSettings.Top;
            }
            catch { }
        }

        internal static bool IsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // ---- Pencere konumu ve boyutu (Görev Yöneticisi gibi bir sonraki açılışta aynı yerde açılır) ----
        bool restoreMax;

        void RestorePlacement()
        {
            var f = (AppSettings.WinRect ?? "").Split(',');
            if (f.Length < 5) return;
            double l, t, w, h;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var ns = System.Globalization.NumberStyles.Float;
            if (!double.TryParse(f[0], ns, inv, out l) || !double.TryParse(f[1], ns, inv, out t) ||
                !double.TryParse(f[2], ns, inv, out w) || !double.TryParse(f[3], ns, inv, out h)) return;
            if (w < MinWidth || h < MinHeight) return;
            // Kayıtlı yer artık bağlı olmayan bir ekrandaysa (ör. ikinci monitör çıkarıldı) ortada açılır
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (l + 120 > vs.Right || t + 40 > vs.Bottom || l + w < vs.Left + 120 || t < vs.Top - 10) return;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l; Top = t;
            Width = Math.Min(w, vs.Width);
            Height = Math.Min(h, vs.Height);
            restoreMax = f[4] == "1";
            if (restoreMax && !startHidden) WindowState = WindowState.Maximized;
        }

        void SavePlacement()
        {
            try
            {
                Rect r = WindowState == WindowState.Normal && IsVisible ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
                if (r.IsEmpty || r.Width < 200 || r.Height < 200 || double.IsInfinity(r.Left)) return;
                bool max = WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && prevState == WindowState.Maximized);
                AppSettings.WinRect = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0},{1:0},{2:0},{3:0},{4}",
                    r.Left, r.Top, r.Width, r.Height, max ? "1" : "0");
                AppSettings.Save();
            }
            catch { }
        }

        void Window_Closing(object sender, CancelEventArgs e)
        {
            SavePlacement();
            // "Kapat" bildirim alanına gizler; gerçek çıkış tepsi menüsünden ya da Windows kapanırken
            if (!reallyExit && AppSettings.CloseToTray)
            {
                e.Cancel = true;
                HideToTray();
                if (!closeHintShown)
                {
                    closeHintShown = true;
                    tray.Balloon("NABIZ", Loc.T("Nabız arka planda çalışmaya devam ediyor. Kapatmak için simgeye sağ tıklayıp Çıkış'ı seçin."), false);
                }
                return;
            }
            try { if (hwndSrc != null) Native.UnregisterHotKey(hwndSrc.Handle, HotId); } catch { }
            try { tray.Dispose(); } catch { }
            try { if (mini != null) mini.Close(); } catch { }
            try { SaveHistFile(); } catch { }
            try { SaveColumns(); } catch { }               // sütun sırası ve genişlikleri hatırlansın
            try { NetMon.Stop(); } catch { }
            try { DiskMon.Stop(); } catch { }
            try { StopTool(); } catch { }
            try { ReleaseCpuLimits(); } catch { }          // sınırlanan uygulamalar sınırlı kalmasın
        }

        // Başlık çubuğunu temaya göre boyar (Windows 11)
        // Animasyon süresi: ayardaki hız çarpanıyla
        static TimeSpan Ms(double ms) { return TimeSpan.FromMilliseconds(ms * AppSettings.AnimSpeed); }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            if (WindowState != WindowState.Minimized) { prevState = WindowState; return; }
            if (AppSettings.MinToTray) Dispatcher.BeginInvoke(new Action(HideToTray), DispatcherPriority.Background);
            else Dispatcher.BeginInvoke(new Action(() => TrimMemory(true)), DispatcherPriority.ApplicationIdle);
        }

        void Window_SourceInitialized(object sender, EventArgs e)
        {
            IntPtr h = new WindowInteropHelper(this).Handle;
            ApplyTitleBar(h);
            hwndSrc = HwndSource.FromHwnd(h);
            if (AppSettings.Scale != 100)
            {
                ApplyRootDpi();
                TextOptions.SetTextFormattingMode(this, rootDpiOk ? TextFormattingMode.Display : TextFormattingMode.Ideal);
            }
            if (hwndSrc != null) hwndSrc.AddHook(WndHook);
            // Yönetici olarak çalışırken de ikinci kopyanın "öne gel" mesajı ulaşabilsin
            try { if (App.ShowMsg != 0) Native.ChangeWindowMessageFilterEx(h, (uint)App.ShowMsg, 1, IntPtr.Zero); } catch { }
            ApplyHotkey(false);
        }

        // ======================= BİLDİRİM ALANI, KISAYOL, UYARILAR =======================
        Tray tray;
        HwndSource hwndSrc;
        bool reallyExit, closeHintShown, startHidden;
        WindowState prevState = WindowState.Normal;
        const int HotId = 0x4E41;
        DateTime cpuHighSince = DateTime.MinValue, ramHighSince = DateTime.MinValue, alertLast = DateTime.MinValue;
        long lIdle, lKern, lUser;

        IntPtr WndHook(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
        {
            if (msg == 0x0312 && wp.ToInt32() == HotId) { HotkeyToggle(); handled = true; }      // WM_HOTKEY
            else if (msg != 0 && msg == App.ShowMsg) { ShowFromTray(); handled = true; }
            // "Sistemle aynı" teması: Windows'un açık / koyu ayarı değişince hemen uyulur (4.1; eskiden yeniden başlatmak gerekiyordu)
            else if (msg == 0x001A && lp != IntPtr.Zero && AppSettings.Theme == "system" && Marshal.PtrToStringUni(lp) == "ImmersiveColorSet")
                Dispatcher.BeginInvoke(new Action(() => { if (AppSettings.Theme == "system" && Th.IsDark == Th.SystemUsesLight()) SetTheme("system", false); }), DispatcherPriority.Background);
            return IntPtr.Zero;
        }

        void ApplyHotkey(bool report)
        {
            if (hwndSrc == null) return;
            IntPtr h = hwndSrc.Handle;
            Native.UnregisterHotKey(h, HotId);
            if (!AppSettings.Hotkey) return;
            // Ctrl(2) + Alt(1) + tekrar yok(0x4000) + N
            if (!Native.RegisterHotKey(h, HotId, 0x4003, 0x4E) && report)
                StatusText.Text = Loc.T("Ctrl + Alt + N başka bir uygulama tarafından kullanılıyor");
        }

        void HotkeyToggle()
        {
            if (IsVisible && WindowState != WindowState.Minimized && IsActive)
            {
                if (TrayWanted()) HideToTray();
                else WindowState = WindowState.Minimized;
            }
            else ShowFromTray();
        }

        // Pencere görünmüyor mu? (küçültülmüş ya da bildirim alanına gizlenmiş; açılış anı sayılmaz)
        bool HiddenNow { get { return WindowState == WindowState.Minimized || (!IsVisible && IsLoaded); } }

        bool TrayWanted()
        {
            return AppSettings.TrayIcon || AppSettings.MinToTray || AppSettings.CloseToTray || AppSettings.AnyAlert;
        }

        void UpdateTray()
        {
            tray.Show(TrayWanted() || (!IsVisible && IsLoaded));
        }

        void HideToTray()
        {
            if (IsVisible && WindowState != WindowState.Minimized) SavePlacement();
            tray.Show(true);
            Hide();
            Dispatcher.BeginInvoke(new Action(() => TrimMemory(true)), DispatcherPriority.ApplicationIdle);
        }

        public void ShowFromTray()
        {
            if (!IsVisible) Show();
            ShowInTaskbar = true;
            if (WindowState == WindowState.Minimized) WindowState = prevState;
            Activate();
            bool t = Topmost;                    // bazı durumlarda Windows öne getirmeye izin vermez; kısa bir hile
            Topmost = true; Topmost = t;
            Focus();
            UpdateTray();
            Tick(null, null);
        }

        public void TogglePauseFromTray() { PauseChk.IsChecked = PauseChk.IsChecked != true; }

        public void ExitFromTray()
        {
            reallyExit = true;
            Close();
        }

        // Pencere gizliyken yalnızca toplam CPU ve RAM okunur (çok hafif)
        void LightTick()
        {
            if (!tray.Visible && !AppSettings.AnyAlert) return;
            double cpu = 0;
            long idle, kern, user;
            if (Native.GetSystemTimes(out idle, out kern, out user))
            {
                long di = idle - lIdle, tot = (kern - lKern) + (user - lUser);
                bool firstRead = lKern == 0;
                lIdle = idle; lKern = kern; lUser = user;
                if (firstRead) return;
                cpu = tot <= 0 ? 0 : (tot - di) * 100.0 / tot;
            }
            var ms = new Native.MEMORYSTATUSEX { dwLength = msSize };
            double mem = Native.GlobalMemoryStatusEx(ref ms) ? ms.dwMemoryLoad : 0;
            double disk = 0;
            if (tray.Visible) foreach (var v in PhysDisks.Read()) disk += v.R + v.W;
            Watch(cpu, mem, disk);
        }

        static string Pct(double v) { return Fmt.Pct(v); }

        // ---- Bildirim alanı ipucu ve uyarılar ----
        // CPU / RAM: eşik 20 sn boyunca aşılırsa. Sıcaklık: donanım 20 sn boyunca çok sıcaksa. Disk: sürücü dolmak üzereyse.
        // Aynı tür uyarı en çok 5 dakikada bir gösterilir.
        DateTime tempHighSince = DateTime.MinValue, tempAlertAt = DateTime.MinValue, spaceAt = DateTime.MinValue;
        readonly HashSet<string> spaceWarned = new HashSet<string>();

        static bool Held(bool high, ref DateTime since, DateTime now)
        {
            if (!high) { since = DateTime.MinValue; return false; }
            if (since == DateTime.MinValue) since = now;
            return (now - since).TotalSeconds >= 20;
        }

        void Watch(double cpu, double mem, double diskBps)
        {
            var sl = slow;
            if (tray.Visible)
            {
                string gpu = sl.GpuPct >= 0 ? Pct(sl.GpuPct) : "—";
                tray.SetLoad(AppSettings.TrayCpu ? cpu : -1);
                tray.SetText("NABIZ\nCPU " + Pct(cpu) + "  ·  RAM " + Pct(mem) + "\nGPU " + gpu + "  ·  Disk " + Fmt.Rate(diskBps));
            }
            var now = DateTime.UtcNow;
            int th = AppSettings.AlertTh;
            bool cpuHigh = Held(AppSettings.Alerts && cpu >= th, ref cpuHighSince, now), ramHigh = Held(AppSettings.Alerts && mem >= th, ref ramHighSince, now);
            if ((cpuHigh || ramHigh) && (now - alertLast).TotalMinutes >= 5)
            {
                alertLast = now;
                AlertLoad(cpuHigh, cpuHigh ? cpu : mem);
            }
            if (AppSettings.AlertTemp)
            {
                string hot = HotPart(sl);
                if (Held(hot != null, ref tempHighSince, now) && (now - tempAlertAt).TotalMinutes >= 5)
                {
                    tempAlertAt = now;
                    tray.Balloon(Loc.T("Donanım çok ısındı"), hot + "\n" + Loc.T("Ayrıntılar için tıklayın."), true);
                }
            }
            if (AppSettings.AlertDisk && (now - spaceAt).TotalMinutes >= 5)
            {
                spaceAt = now;
                CheckSpace();
            }
        }

        // Çok sıcak parça: "Ekran kartı 91 °C"; yoksa null
        string HotPart(SlowData sl)
        {
            if (sl.GpuTempC >= 88) return Loc.T("Ekran kartı") + " " + TempText(sl.GpuTempC);
            if (sl.DiskTemps != null) foreach (var kv in sl.DiskTemps) if (kv.Value >= 72) return DiskTempLabel(kv.Key) + " " + TempText(kv.Value);
            if (sl.TempC >= 95) return Loc.T("Termal bölge") + " " + TempText(sl.TempC);
            return null;
        }

        async void AlertLoad(bool isCpu, double v)
        {
            string top = null;
            try { top = await TopNameAsync(isCpu); } catch { }
            tray.Balloon(Loc.T(isCpu ? "İşlemci kullanımı yüksek" : "Bellek kullanımı yüksek"),
                Loc.T("Şu an: ") + Pct(v) + (string.IsNullOrEmpty(top) ? "" : "\n" + Loc.T("En çok kullanan: ") + top) + "\n" + Loc.T("Ayrıntılar için tıklayın."), true);
        }

        // En çok kullanan işlem. 4.1: pencere gizliyken de bulunur (o sırada işlemler ölçülmediği için bir saniyelik kısa bir
        // ölçüm yapılır); eskiden gizliyken gelen uyarıda programın adı yoktu.
        async Task<string> TopNameAsync(bool byCpu)
        {
            var s = lastSnap;
            if (HiddenNow && mini == null)
            {
                if (busy) return null;
                busy = true;
                try
                {
                    await Task.Run(() => Collect());
                    await Task.Delay(1000);
                    s = await Task.Run(() => Collect());
                }
                finally { busy = false; }
            }
            if (s == null) return null;
            Sample top = null;
            foreach (var x in s.Samples) if (top == null || (byCpu ? x.Cpu > top.Cpu : x.MemMb > top.MemMb)) top = x;
            return top == null ? null : top.Name;
        }

        // Dolmak üzere olan sürücü (boş alan hem %8'in hem 20 GB'ın altında); sürücü başına bir kez uyarılır
        async void CheckSpace()
        {
            try
            {
                var low = await Task.Run(() => LowDrives());
                foreach (var d in low)
                    if (spaceWarned.Add(d.Item1))
                    {
                        tray.Balloon(string.Format(Loc.T("{0} sürücüsü dolmak üzere"), d.Item1), Loc.T("Boş alan: ") + Fmt.Bytes(d.Item2) + "  (" + Pct(d.Item3) + ")\n" + Loc.T("Ayrıntılar için tıklayın."), true);
                        break;
                    }
            }
            catch { }
        }

        // Boş alanı azalan sabit sürücüler: (ad, boş bayt, boş yüzde)
        static List<Tuple<string, double, double>> LowDrives()
        {
            var res = new List<Tuple<string, double, double>>();
            foreach (var d in DriveInfo.GetDrives())
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize < 8L << 30) continue;      // küçük kurtarma bölümleri sayılmaz
                    double free = d.TotalFreeSpace, pct = free * 100.0 / d.TotalSize;
                    if (pct < 8 && free < 20.0 * (1L << 30)) res.Add(Tuple.Create(d.Name.TrimEnd('\\'), free, pct));
                }
                catch { }
            return res;
        }

        void Alert_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            AppSettings.AlertTh = int.Parse((string)((RadioButton)sender).Tag);
            AppSettings.Save();
        }

        void AlertTest_Click(object sender, RoutedEventArgs e)
        {
            tray.Balloon("NABIZ", Loc.T("Bildirimler çalışıyor. Yüksek kullanım olduğunda burada uyarı göreceksiniz."), false);
            UpdateTray();
        }

        // Ayarları dosyaya yedekle / başka bilgisayardan geri yükle
        void SettingsExport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                AppSettings.Save();
                var d = new SaveFileDialog { FileName = "Nabiz-ayarlar.txt", Filter = Loc.T("Metin dosyası") + "|*.txt" };
                if (d.ShowDialog(this) != true) return;
                File.Copy(AppSettings.FilePath, d.FileName, true);
                StatusText.Text = Loc.T("Ayarlar kaydedildi: ") + d.FileName;
            }
            catch (Exception ex) { ShowErr(ex, "Ayarlar dışa aktarılamadı"); }
        }

        void SettingsImport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var d = new OpenFileDialog { Filter = Loc.T("Metin dosyası") + "|*.txt" };
                if (d.ShowDialog(this) != true) return;
                var lines = File.ReadAllLines(d.FileName);
                if (lines.Length == 0 || lines.Length > 500 || !lines.Any(l => l.StartsWith("theme=") || l.StartsWith("interval=")))
                {
                    MsgShow(this, "Bu dosya bir Nabız ayar dosyası değil.", "NABIZ", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                AppSettings.Import(lines);            // dil, pencere konumu gibi bu bilgisayara özgü değerler korunur
                AppSettings.Save();
                ReapplyAll(false);
                StatusText.Text = Loc.T("Ayarlar içe aktarıldı");
            }
            catch (Exception ex) { ShowErr(ex, "Ayarlar içe aktarılamadı"); }
        }

        void SettingsFolder_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start("explorer.exe", "\"" + System.IO.Path.GetDirectoryName(AppSettings.FilePath) + "\""); }
            catch (Exception ex) { ShowErr(ex, "Klasör açılamadı"); }
        }

        // Tüm ayarları ekrana yeniden uygula (sıfırlama ve içe aktarma sonrası)
        void ReapplyAll(bool resetCols)
        {
            SetTheme(AppSettings.Theme, false);
            Accent.Apply(AppSettings.Accent);
            MarkAccent();
            if (resetCols) ResetColumns(); else ApplyColumns();
            ApplyGridHidden();
            SyncSettingsUi();
            ApplyUi();
            UpdateSidebar(true);
            timer.Interval = TimeSpan.FromMilliseconds(AppSettings.Interval);
            loading = true;
            TopChk.IsChecked = AppSettings.Top;
            loading = false;
            RestoreSort();
            UpdateOrderFreeze();
            LoadRules();
            Topmost = AppSettings.Top;
            ApplyWindowFx(new WindowInteropHelper(this).Handle);
            ApplyHotkey(false);
            UpdateTray();
            if (AppSettings.ShowCores != (CpuExpandRow.Visibility == Visibility.Visible)) SetCoresVisible(AppSettings.ShowCores, false);
        }

        // Windows 11 pencere arka planı (Mica / Akrilik) ve köşe biçimi
        void ApplyWindowFx(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            int fx = AppSettings.WinFx == "mica" ? 2 : AppSettings.WinFx == "acrylic" ? 3 : AppSettings.WinFx == "tabbed" ? 4 : 1;
            // Sistem arka planı Windows 11 22H2 (yapı 22621) ve sonrasında var; eskilerde düz zemin kullanılır
            if (Environment.OSVersion.Version.Build < 22621) fx = 1;
            bool on = fx != 1;
            try
            {
                int corner = AppSettings.Corners == "square" ? 1 : AppSettings.Corners == "small" ? 3 : 2;
                Native.DwmSetWindowAttribute(h, 33, ref corner, 4);                      // köşe tercihi
                var src = HwndSource.FromHwnd(h);
                if (src != null && src.CompositionTarget != null)
                    src.CompositionTarget.BackgroundColor = on ? Colors.Transparent : Th.C("Bg");
                var m = on ? new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new Native.MARGINS();
                Native.DwmExtendFrameIntoClientArea(h, ref m);
                Native.DwmSetWindowAttribute(h, 38, ref fx, 4);                          // sistem arka planı
            }
            catch { on = false; }

            if (on)
            {
                // Zemin yarı saydam: Mica/Akrilik arkadan görünür, yazılar okunaklı kalır
                Background = Translucent("Bg", Th.IsDark ? (byte)0x8C : (byte)0x99);
                SideBorder.Background = Translucent("SideBg", Th.IsDark ? (byte)0x70 : (byte)0x80);
            }
            else
            {
                SetResourceReference(BackgroundProperty, "Bg");
                SideBorder.SetResourceReference(Border.BackgroundProperty, "SideBg");
            }
            UpdateClearTypeHint();
        }

        static Brush Translucent(string key, byte alpha) { return Translucent(Th.Raw(key), alpha); }

        static Brush Translucent(Color c, byte alpha)
        {
            var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        // Performans kartlarının üzerine gelince hafif büyüme
        void HookCardHover()
        {
            foreach (FrameworkElement c in PerfGrid.Children) HookLift(c);
        }

        // Kart: üzerine gelince hafifçe kalkar, basılınca yerine iner (dokunsal his), bırakınca geri kalkar
        static void HookLift(FrameworkElement c)
        {
            c.MouseEnter += (a, b) => LiftCard((FrameworkElement)a, AppSettings.HoverLift ? 1 : 0);
            c.MouseLeave += (a, b) => LiftCard((FrameworkElement)a, 0);
            c.PreviewMouseLeftButtonDown += (a, b) => LiftCard((FrameworkElement)a, 2);
            c.PreviewMouseLeftButtonUp += (a, b) =>
            {
                var fe = (FrameworkElement)a;
                LiftCard(fe, fe.IsMouseOver && AppSettings.HoverLift ? 1 : 0);
            };
        }

        // Kartın üzerine gelince hafifçe yukarı kalkması. Eskiden ölçeklenerek büyüyordu; ölçeklenen yazılar
        // piksel ızgarasından kayıp bulanık görünüyordu. Artık tam piksel kadar yukarı kayar, yazı net kalır.
        // state: 0 = yerinde, 1 = kalkık, 2 = basılı (1 px aşağıda)
        static void LiftCard(FrameworkElement c, int state)
        {
            var tt = c.RenderTransform as TranslateTransform;
            if (tt == null || tt.IsFrozen)
            {
                tt = new TranslateTransform();
                c.RenderTransform = tt;
            }
            double y = state == 1 ? -SnapDip(c, 3) : state == 2 ? SnapDip(c, 1) : 0;
            if (AppSettings.Anim == 0)
            {
                tt.BeginAnimation(TranslateTransform.YProperty, null);
                tt.Y = y;
                return;
            }
            var an = new DoubleAnimation(y, Ms(state == 2 ? 90 : state == 1 ? 170 : 230))
            { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut } };
            tt.BeginAnimation(TranslateTransform.YProperty, an);
        }

        // Arayüz ölçeği bulanıklığı: RootGrid'e LayoutTransform ile ölçek verildiğinde WPF yerleşimi ve yazı ölçülerini hâlâ
        // monitörün DPI'ına göre piksele yuvarlıyordu; ölçek sonrası her şey yarım piksellere düşüp yazılar bulanıklaşıyordu.
        // Pencerenin kök DPI'ı "monitör DPI x ölçek" yapılınca yuvarlama ve yazı ipuçlama (hinting) son boyuta göre yapılır.
        static double monDpiY = 1;
        bool rootDpiOk, rootDpiBusy;
        void ApplyRootDpi()
        {
            if (rootDpiBusy) return;
            var src = PresentationSource.FromVisual(this);
            if (src == null || src.CompositionTarget == null) return;
            rootDpiBusy = true;
            try
            {
                var m = src.CompositionTarget.TransformToDevice;
                if (m.M11 <= 0 || m.M22 <= 0) return;
                monDpiY = m.M22;
                double s = AppSettings.Scale / 100.0;
                var cur = VisualTreeHelper.GetDpi(this);
                if (Math.Abs(cur.DpiScaleX - m.M11 * s) > 0.001 || Math.Abs(cur.DpiScaleY - m.M22 * s) > 0.001)
                    VisualTreeHelper.SetRootDpi(this, new DpiScale(m.M11 * s, m.M22 * s));
                rootDpiOk = true;
            }
            catch { rootDpiOk = false; }
            finally { rootDpiBusy = false; }
        }

        // Pencere başka DPI'lı monitöre taşınınca Windows kök DPI'ı monitörünkine döndürür; ölçeği yeniden işle
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (rootDpiBusy || AppSettings.Scale == 100) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplyRootDpi();
                TextOptions.SetTextFormattingMode(this, rootDpiOk ? TextFormattingMode.Display : TextFormattingMode.Ideal);
            }), DispatcherPriority.Loaded);
        }

        // Verilen uzunluğu ekranın tam piksel sayısına yuvarlar (%125 / %150 ölçekte yazı yarım piksele kayıp bulanıklaşmasın)
        static double SnapDip(Visual v, double dip)
        {
            double sc = monDpiY;
            sc *= AppSettings.Scale / 100.0;
            if (sc <= 0) return dip;
            return Math.Max(1, Math.Round(dip * sc)) / sc;
        }

        // Sağ tık menülerinin açılışı: yumuşakça belirip hafifçe kayar; animasyonlar kapalıysa doğrudan açılır
        static bool menuHooked;
        static void Menu_Opened(object sender, RoutedEventArgs e)
        {
            var cm = sender as ContextMenu;
            if (cm == null) return;
            cm.ApplyTemplate();
            var bd = cm.Template == null ? null : cm.Template.FindName("mb", cm) as Border;
            if (bd == null) return;
            var tt = bd.RenderTransform as TranslateTransform;
            if (tt == null || tt.IsFrozen) { tt = new TranslateTransform(); bd.RenderTransform = tt; }
            if (AppSettings.Anim == 0)
            {
                bd.BeginAnimation(OpacityProperty, null); bd.Opacity = 1;
                tt.BeginAnimation(TranslateTransform.YProperty, null); tt.Y = 0;
                return;
            }
            bd.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(140)));
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-8, 0, Ms(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        void ApplyTitleBar(IntPtr h)
        {
            try
            {
                if (h == IntPtr.Zero) return;
                int dark = Th.IsDark ? 1 : 0;
                Native.DwmSetWindowAttribute(h, 20, ref dark, 4);                       // koyu mod
                bool fxOn = AppSettings.WinFx != "none" && Environment.OSVersion.Version.Build >= 22621;
                int caption = fxOn ? unchecked((int)0xFFFFFFFF) : Th.Bgr(Th.C("SideBg"));   // efekt açıkken sistem rengi
                Native.DwmSetWindowAttribute(h, 35, ref caption, 4);                    // başlık rengi
                int text = Th.Bgr(Th.C("Text"));
                Native.DwmSetWindowAttribute(h, 36, ref text, 4);                       // başlık yazısı
                int border = caption;
                Native.DwmSetWindowAttribute(h, 34, ref border, 4);                     // çerçeve rengi
            }
            catch { }
            ApplyWindowFx(h);
        }

        void ReadCpuInfo()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (k == null) return;
                    cpuName = ((k.GetValue("ProcessorNameString") as string) ?? "").Trim();
                }
            }
            catch { }
        }

        // "Tüm çekirdekler": her mantıksal işlemci için okunaklı bir kutucuk (üstte ad + yüzde, altta grafik).
        // Grafikler açılıştan itibaren beslenir; kutucuk açıldığında geçmiş hemen görünür (boş kalmaz).
        void BuildCores()
        {
            cardCoreCharts = new LineChart[cores];
            cardCoreLabels = new TextBlock[cores];
            for (int i = 0; i < cores; i++)
            {
                LineChart ch; TextBlock pct;
                CpuCoresPanel.Children.Add(MakeCoreTile(i, out ch, out pct));
                int core = i;
                ch.HoverFormat = (a, b, n) => AgoText(n) + "\nCPU " + core + ":  " + Pct(a);
                cardCoreCharts[i] = ch;
                cardCoreLabels[i] = pct;
            }
        }

        Border MakeCoreTile(int i, out LineChart chart, out TextBlock pct)
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var head = new DockPanel { Margin = new Thickness(8, 5, 8, 2), LastChildFill = true };
            pct = new TextBlock { Text = Pct(0), FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(6, 0, 0, 0) };
            pct.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            DockPanel.SetDock(pct, Dock.Right);
            var lab = new TextBlock { Text = "CPU " + i, FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            lab.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            head.Children.Add(pct);
            head.Children.Add(lab);
            g.Children.Add(head);

            chart = new LineChart { Max = 100, Capacity = AppSettings.ChartSpan, Fill = AppSettings.ChartFill, LineWidth = AppSettings.LineW, Margin = new Thickness(2, 0, 2, 2) };
            chart.LineColor = Th.C("cCpu");
            Grid.SetRow(chart, 1);
            g.Children.Add(chart);

            var b = new Border { CornerRadius = new CornerRadius(8), Margin = new Thickness(3), ClipToBounds = true, Height = 82, Child = g };
            b.SetResourceReference(Border.BackgroundProperty, "CoreTile");
            return b;
        }

        // Sütun sayısı genişliğe göre: her kutucuk en az ~125 px, en çok 12 sütun
        static int CoreColumns(double width, int n)
        {
            int c = (int)Math.Floor(Math.Max(0, width) / 125.0);
            return Math.Max(2, Math.Min(Math.Min(12, n), c));
        }

        void LayoutCores()
        {
            if (showCores)
            {
                double w = PerfScroll.ViewportWidth > 0 ? PerfScroll.ViewportWidth : PerfScroll.ActualWidth;
                // Kart tam genişlikte: kutucuklar yana yayılır (en çok 12 sütun)
                CpuCoresPanel.Columns = CoreColumns(w - 46, cores);
                int rows = (int)Math.Ceiling(cores / (double)CpuCoresPanel.Columns);
                CpuExpandRow.Height = 66 + rows * 88 + 18;
            }
            if (detCoreCharts != null && DetCoresPanel.Visibility == Visibility.Visible)
            {
                // Kart, altındaki Bilgiler ve En çok kullanan kutularına en az ~280 px bırakır.
                // 3.17: kutucuklar hiçbir zaman ezilmez. Eskiden küçük pencerede satır yüksekliği 64 px'e, kutucuk genişliği
                // 92 px'e kadar düşürülüyordu; 82 px'lik kutucuklar üst üste biniyor, grafikler sıkışıyordu. Artık her kutucuk
                // en az 110 px genişlik ve tam 88 px yükseklik alır; sığmayanlar kart içinde kaydırılır.
                double ph = PageDetail.ActualHeight;
                double width = Math.Max(200, DetChartCard.ActualWidth - 54);     // kaydırma çubuğuna da yer kalsın
                const double cellH = 88;
                int maxCols = Math.Max(2, Math.Min(cores, (int)Math.Floor(width / 110.0)));
                int colsW = Math.Min(maxCols, CoreColumns(width, cores));
                double room = ph > 0 ? Math.Max(64 + 2 * cellH, ph - 70 - 280) : 560;
                double maxCard = Math.Min(560, room);
                int fitRows = Math.Max(1, (int)Math.Floor((maxCard - 64) / cellH));
                int cols = Math.Min(maxCols, Math.Max(colsW, (int)Math.Ceiling(cores / (double)fitRows)));
                int rows = (int)Math.Ceiling(cores / (double)cols);
                double cardH = Math.Min(maxCard, 64 + rows * cellH);
                DetCoresPanel.Columns = cols;
                DetCoresPanel.Height = rows * cellH;
                if (Math.Abs(DetChartCard.Height - cardH) > 1) DetChartCard.Height = cardH;
            }
        }

        FrameworkElement cpuCard;      // Performans sayfasındaki İşlemci kartı

        FrameworkElement CpuCard()
        {
            if (cpuCard != null) return cpuCard;
            DependencyObject d = CpuChart;
            while (d != null)
            {
                var parent = LogicalTreeHelper.GetParent(d);
                if (parent == PerfGrid) { cpuCard = d as FrameworkElement; break; }
                d = parent;
            }
            return cpuCard;
        }

        // İşlemci kartı üst satıra taşınır; çekirdek kartı onun yanından, içinden çıkıyormuş gibi sağa doğru açılır
        void SetCoresVisible(bool on, bool save)
        {
            var card = CpuCard();
            if (card == null) return;
            showCores = on;
            var st = CoresCard.RenderTransform as ScaleTransform;
            if (st == null || st.IsFrozen) { st = new ScaleTransform(1, 1); CoresCard.RenderTransform = st; }

            if (on)
            {
                card.SetResourceReference(Border.BorderBrushProperty, "cCpu");
                CpuExpandRow.Visibility = Visibility.Visible;
                LayoutPerf();
                foreach (var c in cardCoreCharts) c.InvalidateVisual();
                RefreshCoreLabels();
                if (AppSettings.Anim > 0)
                {
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    // İşlemci kartının üstünden, aşağıdan yukarı doğru açılır
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, Ms(380)) { EasingFunction = ease });
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.05, 1, Ms(420)) { EasingFunction = ease });
                    CoresCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(300)));
                    CoresNotch.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(420)));
                }
            }
            else
            {
                Action finish = () =>
                {
                    if (showCores) return;                       // bu arada yeniden açıldıysa dokunma
                    CpuExpandRow.Visibility = Visibility.Collapsed;
                    card.ClearValue(Border.BorderBrushProperty);
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    CoresCard.BeginAnimation(OpacityProperty, null);
                    LayoutPerf();
                };
                if (AppSettings.Anim > 0 && CpuExpandRow.IsVisible)
                {
                    var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
                    var sx = new DoubleAnimation(1, 0.05, Ms(260)) { EasingFunction = ease };
                    sx.Completed += (a, b) => finish();
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, sx);
                    CoresCard.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, Ms(260)));
                }
                else finish();
            }
            if (save) { AppSettings.ShowCores = on; AppSettings.Save(); }
        }

        void CoresClose_Click(object sender, RoutedEventArgs e) { SetCoresVisible(false, true); }

        // Ayrıntı sayfası: aynı kutucuklar (ilk açılışta kurulur, kart grafiklerinin geçmişiyle doldurulur)
        void BuildDetCores()
        {
            if (detCoreCharts != null) return;
            detCoreCharts = new LineChart[cores];
            detCoreLabels = new TextBlock[cores];
            for (int i = 0; i < cores; i++)
            {
                LineChart ch; TextBlock pct;
                DetCoresPanel.Children.Add(MakeCoreTile(i, out ch, out pct));
                ch.Load(cardCoreCharts[i].Values);
                int core = i;
                ch.HoverFormat = (a, b, n) => AgoText(n) + "\nCPU " + core + ":  " + Pct(a);
                detCoreCharts[i] = ch;
                detCoreLabels[i] = pct;
            }
        }

        static void SetCorePct(TextBlock t, double v)
        {
            string txt = Fmt.Pct(v);
            if (t.Text != txt) t.Text = txt;
            var b = v >= 25 ? HeatConverter.CpuBrush(v) : Th.B("Text");
            if (!ReferenceEquals(t.Foreground, b)) t.Foreground = b;
        }

        void DetAllCores_Changed(object sender, RoutedEventArgs e)
        {
            detAllCores = DetAllCores.IsChecked == true;
            ApplyDetCoresMode();
        }

        void DetKernel_Changed(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            SetKernel(DetKernel.IsChecked == true);
        }

        // Çekirdek (kernel) süresi: işlemci grafiğinde ikinci, kesik çizgi
        void SetKernel(bool on)
        {
            AppSettings.ShowKernel = on;
            AppSettings.Save();
            if (!on) CpuChart.Load2(null);
            if (detailKind == "cpu") DetChart.Load2(on ? CpuChart.Values2 : null);
            loading = true;
            DetKernel.IsChecked = on;
            OptKernel.IsChecked = on;
            loading = false;
        }

        void ApplyDetCoresMode()
        {
            bool on = detAllCores && detailKind == "cpu";
            if (on) BuildDetCores();
            DetChart.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            DetCoresPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) { LayoutCores(); RefreshCoreLabels(); }
            else SetDetChartHeight();
        }

        // Çekirdek kutucuklarındaki yüzdeler görünüm açılır açılmaz son ölçümden doldurulur
        // (eskiden bir sonraki ölçüme kadar boş ya da eski değerde kalıyordu)
        void RefreshCoreLabels()
        {
            var s = lastSnap;
            if (s == null || s.CoreCpu == null) return;
            bool cardOn = showCores && page == "perf" && cardCoreLabels != null;
            bool detOn = detailKind == "cpu" && detAllCores && detCoreLabels != null;
            if (!cardOn && !detOn) return;
            for (int i = 0; i < cores && i < s.CoreCpu.Length; i++)
            {
                if (cardOn && i < cardCoreLabels.Length) SetCorePct(cardCoreLabels[i], s.CoreCpu[i]);
                if (detOn && i < detCoreLabels.Length) SetCorePct(detCoreLabels[i], s.CoreCpu[i]);
            }
        }

        // ======================= TEMA =======================
        void ApplyChartColors()
        {
            CpuChart.LineColor = Th.C("cCpu");
            CpuChart.LineColor2 = Th.C("cCpu2");
            RamChart.LineColor = Th.C("cRam");
            GpuChart.LineColor = Th.C("cGpu");
            DiskChart.LineColor = Th.C("cDisk");
            DiskChart.LineColor2 = Th.C("cDisk2");
            NetChart.LineColor = Th.C("cNet");
            NetChart.LineColor2 = Th.C("cNet2");
            if (detailKind == "cpu") DetChart.LineColor2 = Th.C("cCpu2");
            else if (detailKind == "disk") DetChart.LineColor2 = Th.C("cDisk2");
            else if (detailKind == "net") DetChart.LineColor2 = Th.C("cNet2");
            if (detailKind != null) DetChart.LineColor = KindColor(detailKind);
            else DetChart.LineColor = Th.C("cCpu");
            if (detCoreCharts != null)
                foreach (var c in detCoreCharts) c.LineColor = Th.C("cCpu");
            if (cardCoreCharts != null)
                foreach (var c in cardCoreCharts) c.LineColor = Th.C("cCpu");
            foreach (var dc in diskCards.Values) { dc.Chart.LineColor = Th.C("cDisk"); dc.Chart.LineColor2 = Th.C("cDisk2"); }
        }

        void SetTheme(string mode, bool save)
        {
            AppSettings.Theme = mode;
            Th.Apply(mode);
            Accent.Apply(AppSettings.Accent);
            ApplyChartColors();
            ApplyZebra();
            ApplyShadow();
            ApplyLook();
            ApplyTitleBar(new WindowInteropHelper(this).Handle);
            UpdateThemeUi();
            if (view != null) view.Refresh();   // renk dönüştürücüleri yeniden değerlendirilsin
            UpdateSelBar();
            if (save) AppSettings.Save();
        }

        void UpdateThemeUi()
        {
            bool old = loading;
            loading = true;
            ThemeBtn.Content = compactSide ? (Th.IsDark ? "☀" : "☾") : Loc.L(Th.IsDark ? "☀   Açık temaya geç" : "☾   Koyu temaya geç");
            ThemeBtn.ToolTip = Loc.T(Th.IsDark ? "☀   Açık temaya geç" : "☾   Koyu temaya geç");
            ThDark.IsChecked = AppSettings.Theme == "dark";
            ThLight.IsChecked = AppSettings.Theme == "light";
            ThSystem.IsChecked = AppSettings.Theme == "system";
            loading = old;
        }

        void ThemeToggle_Click(object sender, RoutedEventArgs e)
        {
            SetTheme(Th.IsDark ? "light" : "dark", true);
        }

        void Theme_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            SetTheme((string)((RadioButton)sender).Tag, true);
        }

        void StartPage_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            AppSettings.StartPage = (string)((RadioButton)sender).Tag;
            AppSettings.Save();
        }

        void Interval_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            int n = int.Parse((string)((RadioButton)sender).Tag);
            AppSettings.Interval = n;
            timer.Interval = TimeSpan.FromMilliseconds(n);
            AppSettings.Save();
        }

        void UpdateSettingsInfo()
        {
            AdminBadge.Text = Loc.T(isAdmin ? "●  Yönetici olarak çalışıyor" : "○  Standart kullanıcı");
            AdminBadge.SetResourceReference(TextBlock.ForegroundProperty, isAdmin ? "hGreen" : "TextDim");
            AdminInfo.Text = Loc.T(isAdmin
                ? "Şu an yönetici olarak çalışıyorsun. Tüm işlemleri ve hizmetleri yönetebilirsin."
                : "Şu an normal kullanıcı olarak çalışıyorsun. Bazı sistem işlemlerini sonlandırmak, hizmetleri yönetmek, sistem başlangıç kayıtlarını değiştirmek ve uygulama başına ağ kullanımını görmek için yönetici izni gerekir.");
            AdminBtn.IsEnabled = !isAdmin;

            var h = hw;
            var sb = new StringBuilder();
            var ver = typeof(MainWindow).Assembly.GetName().Version;
            sb.Append("NABIZ - Advanced Task Manager & Monitoring Tool\n");
            sb.Append(Loc.T("Sürüm") + " " + (ver == null ? "" : ver.Major + "." + ver.Minor + "." + ver.Build) + "  •  .NET 10 / WPF\n");
            if (h != null)
            {
                if (!string.IsNullOrEmpty(h.PcModel)) sb.Append(h.PcModel + "\n");
                if (!string.IsNullOrEmpty(h.OsName)) sb.Append(h.OsName + "\n");
            }
            sb.Append(Loc.T("Ağ izleme: ") + NetMonState() + (NetMon.Running && NetMon.Method.Length > 0 ? " (" + NetMon.Method + ")" : "") + "\n");
            if (Frames.RefreshHz > 0) sb.Append(Loc.T("Animasyon kare hızı: ") + Frames.RefreshHz + " Hz" + (gpuFull ? "" : "  •  " + Loc.T("yazılımla çizim")) + "\n");
            sb.Append(Loc.T("Ayar dosyası: ") + "%AppData%\\Nabiz\\settings.txt");
            AboutText.Text = sb.ToString();
        }

        // ======================= KİŞİSELLEŞTİRME =======================
        static readonly string[] accentColors =
        {
            "", "#4FC3F7", "#3B82F6", "#8B5CF6", "#EC4899", "#EF4444", "#F97316", "#EAB308", "#22C55E", "#14B8A6"
        };

        void BuildAccentSwatches()
        {
            AccentPanel.Children.Clear();
            foreach (string hex in accentColors)
            {
                var btn = new Button
                {
                    Width = 34,
                    Height = 34,
                    Margin = new Thickness(0, 0, 10, 8),
                    Padding = new Thickness(0),
                    Tag = hex,
                    ToolTip = hex.Length == 0 ? Loc.T("Temanın kendi rengi") : hex
                };
                var dot = new Border { CornerRadius = new CornerRadius(17), Width = 34, Height = 34 };
                if (hex.Length == 0)
                {
                    dot.SetResourceReference(Border.BackgroundProperty, "BtnBg");
                    dot.Child = new TextBlock
                    {
                        Text = "A",
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        FontWeight = FontWeights.Bold
                    };
                }
                else dot.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                btn.Template = SwatchTemplate();
                btn.Content = dot;
                btn.Click += (a, b) =>
                {
                    AppSettings.Accent = (string)((Button)a).Tag;
                    Accent.Apply(AppSettings.Accent);
                    AppSettings.Save();
                    MarkAccent();
                    UpdateSelBar();
                };
                AccentPanel.Children.Add(btn);
            }
            MarkAccent();
        }

        static ControlTemplate SwatchTemplate()
        {
            var t = new ControlTemplate(typeof(Button));
            var f = new FrameworkElementFactory(typeof(ContentPresenter));
            t.VisualTree = f;
            return t;
        }

        // Seçili rengin etrafına halka çizer
        void MarkAccent()
        {
            foreach (Button b in AccentPanel.Children)
            {
                var dot = b.Content as Border;
                if (dot == null) continue;
                bool on = (string)b.Tag == AppSettings.Accent;
                dot.BorderThickness = new Thickness(on ? 3 : 0);
                dot.BorderBrush = on ? Th.B("TextStrong") : Brushes.Transparent;
            }
        }

        // Ayarlar sayfasındaki onay kutuları: etiket (Tag) → AppSettings alanı
        static readonly Dictionary<string, string> optFields = new Dictionary<string, string>
        {
            ["chips"] = nameof(AppSettings.Chips), ["fill"] = nameof(AppSettings.ChartFill), ["tree"] = nameof(AppSettings.TreeDefault),
            ["hist"] = nameof(AppSettings.HistSave), ["zebra"] = nameof(AppSettings.Zebra), ["shadow"] = nameof(AppSettings.CardShadow),
            ["hoverlift"] = nameof(AppSettings.HoverLift), ["chartgrid"] = nameof(AppSettings.ChartGrid), ["flow"] = nameof(AppSettings.FlowCharts),
            ["temps"] = nameof(AppSettings.ShowTemps), ["smoothwheel"] = nameof(AppSettings.SmoothWheel), ["smooth"] = nameof(AppSettings.ChartSmooth),
            ["startfade"] = nameof(AppSettings.StartFade), ["cardborder"] = nameof(AppSettings.CardBorders), ["rowhover"] = nameof(AppSettings.RowHoverFx),
            ["gradient"] = nameof(AppSettings.ChartGradient), ["heat"] = nameof(AppSettings.Heat), ["gridlines"] = nameof(AppSettings.GridLines),
            ["bits"] = nameof(AppSettings.Bits), ["follow"] = nameof(AppSettings.Follow), ["details"] = nameof(AppSettings.AutoDetails),
            ["freezesort"] = nameof(AppSettings.FreezeSort), ["tray"] = nameof(AppSettings.TrayIcon), ["mintray"] = nameof(AppSettings.MinToTray),
            ["closetray"] = nameof(AppSettings.CloseToTray), ["hotkey"] = nameof(AppSettings.Hotkey), ["startmin"] = nameof(AppSettings.StartMin),
            ["alerts"] = nameof(AppSettings.Alerts), ["alerttemp"] = nameof(AppSettings.AlertTemp), ["alertdisk"] = nameof(AppSettings.AlertDisk),
            ["confirmend"] = nameof(AppSettings.ConfirmEnd), ["askeco"] = nameof(AppSettings.AskEco), ["kernel"] = nameof(AppSettings.ShowKernel),
            ["minonuse"] = nameof(AppSettings.MinOnUse), ["alwaysadmin"] = nameof(AppSettings.AlwaysAdmin), ["traycpu"] = nameof(AppSettings.TrayCpu)
        };

        // Seçenek düğmesi grubunun ayardaki değeri
        static object GroupValue(string g)
        {
            switch (g)
            {
                case "Lang": return AppSettings.Lang;
                case "Theme": return AppSettings.Theme;
                case "Sc": return AppSettings.Scale;
                case "Fs": return AppSettings.FontSize;
                case "Dn": return AppSettings.Density;
                case "An": return AppSettings.Anim;
                case "Cs": return AppSettings.ChartSpan;
                case "Iv": return AppSettings.Interval;
                case "Sb": return AppSettings.Sidebar;
                case "Rd": return AppSettings.Radius;
                case "Ff": return AppSettings.FontFam;
                case "Tn": return AppSettings.TopN;
                case "Lw": return AppSettings.LineW;
                case "Al": return AppSettings.AlertTh;
                case "Wf": return AppSettings.WinFx;
                case "Wc": return AppSettings.Corners;
                case "Pf": return AppSettings.PageFx;
                case "As": return AppSettings.AnimSpeed;
                case "Ca": return AppSettings.CardAlpha;
                case "Tm": return AppSettings.TextMode;
                case "Sp": return AppSettings.StartPage;
                default: return null;
            }
        }

        List<RadioButton> setRadios;
        List<CheckBox> setChecks;

        // Ayarlar sayfasını kayıtlı değerlere eşitler. Düğmeler sayfadan bir kez toplanır; sayısal gruplarda değere en yakın
        // düğme seçilir (4.1: eskiden her düğme için ayrı satır vardı, yeni eklenenler unutulabiliyordu).
        void SyncSettingsUi()
        {
            if (setRadios == null)
            {
                setRadios = new List<RadioButton>();
                setChecks = new List<CheckBox>();
                Action<DependencyObject> walk = null;
                walk = d =>
                {
                    foreach (object o in LogicalTreeHelper.GetChildren(d))
                    {
                        if (o is RadioButton) setRadios.Add((RadioButton)o);
                        else if (o is CheckBox) setChecks.Add((CheckBox)o);
                        else if (o is DependencyObject) walk((DependencyObject)o);
                    }
                };
                walk(PageSettings);
            }
            settingsLoading = true;
            foreach (var g in setRadios.GroupBy(r => r.GroupName))
            {
                object v = GroupValue(g.Key);
                if (v == null) continue;
                RadioButton hit = null;
                if (v is string) hit = g.FirstOrDefault(r => (string)r.Tag == (string)v);
                else
                {
                    double want = Convert.ToDouble(v), best = double.MaxValue;
                    foreach (var r in g)
                    {
                        double t = Math.Abs(double.Parse((string)r.Tag, Inv) - want);
                        if (t < best) { best = t; hit = r; }
                    }
                }
                if (hit != null) hit.IsChecked = true;
            }
            foreach (var c in setChecks)
            {
                string f;
                if (c.Tag is string && optFields.TryGetValue((string)c.Tag, out f)) c.IsChecked = AppSettings.GetFlag(f);
            }
            OptAuto.IsChecked = AutoStartOn();
            UserSysChk.IsChecked = AppSettings.UserSys;
            // Pencere arka planı Windows 11 22H2, köşe tercihi Windows 11 ister; eski sürümlerde seçenekler pasif görünür
            int osBuild = Environment.OSVersion.Version.Build;
            WfMica.IsEnabled = WfAcr.IsEnabled = WfTab.IsEnabled = osBuild >= 22621;
            WcRound.IsEnabled = WcSmall.IsEnabled = WcSquare.IsEnabled = osBuild >= 22000;
            settingsLoading = false;
        }

        DataGrid[] gridList;
        DataGrid[] Grids() { return gridList ?? (gridList = new[] { ProcGrid, DetGrid, HistGrid, LogGrid, StartupGrid, UserGrid, NetGrid, ServiceGrid }); }

        // Ölçek, yazı boyutu, satır yüksekliği, özet kutucukları, grafik ayarları
        void ApplyUi()
        {
            double sc = AppSettings.Scale / 100.0;
            RootGrid.LayoutTransform = sc == 1.0 ? Transform.Identity : new ScaleTransform(sc, sc);
            FontSize = AppSettings.FontSize;
            // Net yazı: %100 ölçekte yazılar ekran pikseline oturtulur (Display); ölçek değişince Ideal daha iyi sonuç verir.
            // Ölçeklenen Viewbox içindeki yazılar App.xaml'daki stil ile her zaman Ideal kipindedir.
            // 3.17: ölçek artık pencerenin DPI değerine de işlenir (ApplyRootDpi). Böylece yazılar ölçeklenmiş boyutta
            // ekran pikseline oturtulur ve %90-%150 arası her ölçekte %100'deki kadar net kalır.
            ApplyRootDpi();
            TextOptions.SetTextFormattingMode(this, AppSettings.Scale == 100 || rootDpiOk ? TextFormattingMode.Display : TextFormattingMode.Ideal);
            TextOptions.SetTextHintingMode(this, TextHintingMode.Fixed);
            FontFamily = new FontFamily(AppSettings.FontFam == "segoe" ? "Segoe UI" : AppSettings.FontFam == "consolas" ? "Consolas" : "Segoe UI Variable Text, Segoe UI");
            // Yazı boyutu / yazı tipi değişince sütunların en küçük genişlikleri yeniden ölçülür
            Dispatcher.BeginInvoke(new Action(() =>
            {
                foreach (var g in Grids()) ColumnFit.Refresh(g);
            }), DispatcherPriority.Loaded);

            double r = AppSettings.Radius == "sharp" ? 4 : AppSettings.Radius == "round" ? 22 : 14;
            var res = Application.Current.Resources;
            res["Radius"] = new CornerRadius(r);
            res["RadiusM"] = new CornerRadius(Math.Max(3, r * 0.85));
            res["RadiusS"] = new CornerRadius(Math.Max(3, r * 0.65));
            ApplyZebra();
            ApplyShadow();
            ApplyLook();
            Fx.SetAnim(this, AppSettings.Anim > 0);              // stillerdeki animasyonlar (menü kayması vb.)
            Fx.SetRowHover(this, AppSettings.RowHoverFx);        // tablo satırı vurgusu
            LineChart.ShowGrid = AppSettings.ChartGrid;
            LineChart.Smooth = AppSettings.ChartSmooth;
            // Akıcılık: "Animasyonlar: Kapalı" iken hepsi kapalıdır
            LineChart.Flow = AppSettings.FlowCharts && AppSettings.Anim > 0;
            SmoothWheel.Enabled = AppSettings.SmoothWheel && AppSettings.Anim > 0;
            LineChart.Gradient = AppSettings.ChartGradient;
            foreach (var ch in AllCharts()) ch.ResetBrushes();

            double rh = AppSettings.Density == "compact" ? 28 : AppSettings.Density == "comfy" ? 46 : 36;
            foreach (var g in Grids())
            {
                g.MinRowHeight = rh;
                g.GridLinesVisibility = AppSettings.GridLines ? DataGridGridLinesVisibility.Horizontal : DataGridGridLinesVisibility.None;
            }

            // Ayrıntı görünürlüğü tamamen koddan yönetilir (tablonun kipi hep "Collapsed"); "otomatik aç" ayarı
            // yalnızca yeni seçilen işlemin başlangıç durumunu belirler.
            if (lastAutoDetails != AppSettings.AutoDetails)
            {
                bool first = lastAutoDetails == null;
                lastAutoDetails = AppSettings.AutoDetails;
                var cur = ProcGrid.SelectedItem as ProcessItem;
                if (!first && cur != null) SetDetails(cur, AppSettings.AutoDetails);
            }
            ChipsGrid.Visibility = AppSettings.Chips ? Visibility.Visible : Visibility.Collapsed;

            foreach (var c in AllCharts())
            {
                c.Fill = AppSettings.ChartFill;
                c.LineWidth = AppSettings.LineW;
                c.Capacity = AppSettings.ChartSpan;
                c.InvalidateVisual();
            }
        }

        // Kart saydamlığı, kenarlıklar, satır vurgusu ve yazı yumuşatma (temanın renkleri üzerine uygulanır)
        void ApplyLook()
        {
            Th.Invalidate();
            var res = Application.Current.Resources;
            if (AppSettings.CardAlpha == "solid") { if (res.Contains("CardBg")) res.Remove("CardBg"); }
            else res["CardBg"] = Translucent(Th.Raw("CardBg"), AppSettings.CardAlpha == "glass" ? (byte)0x8C : (byte)0xCC);

            if (AppSettings.CardBorders) { if (res.Contains("CardBorder")) res.Remove("CardBorder"); }
            else res["CardBorder"] = Brushes.Transparent;

            // Satır vurgusu artık Fx.RowHover ile kapanır. Eskiden "RowHover" rengi saydam yapılıyordu; bu, seçim
            // düğmelerinin ve sütun başlıklarının vurgusunu da siliyor, şeritli satırların rengini de götürüyordu.
            if (res.Contains("RowHover")) res.Remove("RowHover");

            TextOptions.SetTextRenderingMode(this, AppSettings.TextMode == "gray" ? TextRenderingMode.Grayscale : TextRenderingMode.ClearType);
            UpdateClearTypeHint();
        }

        // Opak zeminde ClearType her katmanda açık kalsın (animasyonlu / opaklıklı öğelerde yazı gri ve bulanık olmasın).
        // Saydam kart ya da Mica/Akrilik zeminde zorlanmaz (saydam yüzeyde ClearType renk saçağı yapar).
        // Eskiden yalnızca pencere arka planı değişince güncelleniyordu; kart görünümü değişince eski hâlinde kalıyordu.
        void UpdateClearTypeHint()
        {
            bool fxOn = AppSettings.WinFx != "none" && Environment.OSVersion.Version.Build >= 22621;
            RenderOptions.SetClearTypeHint(RootGrid, !fxOn && AppSettings.CardAlpha == "solid" ? ClearTypeHint.Enabled : ClearTypeHint.Auto);
        }

        void ApplyShadow()
        {
            var res = Application.Current.Resources;
            if (!AppSettings.CardShadow) { if (res.Contains("CardFx")) res.Remove("CardFx"); return; }
            var fx = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = Th.IsDark ? 0.45 : 0.14,
                Color = Colors.Black,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
            };
            fx.Freeze();
            res["CardFx"] = fx;
        }

        void ApplyZebra()
        {
            Th.Invalidate();
            var zb = new SolidColorBrush(AppSettings.Zebra ? Color.FromArgb(Th.IsDark ? (byte)20 : (byte)16, 128, 128, 128) : Colors.Transparent);
            zb.Freeze();
            Application.Current.Resources["Zebra"] = zb;
        }

        IEnumerable<LineChart> AllCharts()
        {
            var l = new List<LineChart> { CpuChart, RamChart, GpuChart, DiskChart, NetChart, DetChart };
            if (detCoreCharts != null) l.AddRange(detCoreCharts);
            if (cardCoreCharts != null) l.AddRange(cardCoreCharts);
            foreach (var dc in diskCards.Values) l.Add(dc.Chart);
            return l;
        }

        void Lang_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            string lang = (string)((RadioButton)sender).Tag;
            if (lang == AppSettings.Lang) return;
            AppSettings.Lang = lang;
            AppSettings.Save();
            Loc.SetLang(lang);
            Loc.Walk(this);
            Loc.Case(this);
            foreach (var it in items) it.LangChanged();
            RefreshRulesUi();
            foreach (var g in Grids()) ColumnFit.Refresh(g);
            BuildAccentSwatches();
            tray.BuildMenu();
            sysBuilt = false;
            detTableKey = null;                 // tablo başlıkları yeni dilde yeniden kurulsun
            drivesCache = null;
            foreach (var ch in AllCharts()) ch.ResetBrushes();      // eksen yazıları ("%50" / "50%")
            // Hizmetler: görünen ad / açıklama / durum yeni dilde; açık ayrıntı kutusu yeniden doldurulur
            foreach (var sv in svcItems) sv.LangChanged();
            foreach (var hi in histItems) hi.LangChanged();
            histDay = DateTime.MinValue;                            // "Bugün" / "Şimdi" yazıları yeni dilde
            if (logView != null) logView.Refresh();
            if (mini != null) { ToggleMini(); ToggleMini(); }       // mini pencere yeni dilde yeniden açılır
            ApplySvcEnglish();
            UpdateSvcLangNote();
            if (SelSvc != null) LoadSvcDetails(SelSvc);
            BuildTools();
            UpdateSidebar(true);
            UpdateThemeUi();
            UpdateSettingsInfo();
            UpdateSelBar();
            if (lastSnap != null) Apply(lastSnap);
            StatusText.Text = "";
        }

        void Scale_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            AppSettings.Scale = int.Parse((string)((RadioButton)sender).Tag);
            AppSettings.Save();
            ApplyUi();
        }

        void FontSize_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            AppSettings.FontSize = int.Parse((string)((RadioButton)sender).Tag);
            AppSettings.Save();
            ApplyUi();
        }

        void Density_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            AppSettings.Density = (string)((RadioButton)sender).Tag;
            AppSettings.Save();
            ApplyUi();
        }

        void Fx_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            var rb = (RadioButton)sender;
            string t = (string)rb.Tag;
            switch (rb.GroupName)
            {
                case "Wf": AppSettings.WinFx = t; break;
                case "Wc": AppSettings.Corners = t; break;
                case "Pf": AppSettings.PageFx = t; break;
                case "As": AppSettings.AnimSpeed = double.Parse(t, System.Globalization.CultureInfo.InvariantCulture); break;
                case "Ca": AppSettings.CardAlpha = t; break;
                case "Tm": AppSettings.TextMode = t; break;
            }
            if (rb.GroupName == "Ca" || rb.GroupName == "Tm") ApplyLook();
            AppSettings.Save();
            if (rb.GroupName == "Wf" || rb.GroupName == "Wc") ApplyTitleBar(new WindowInteropHelper(this).Handle);
            if (rb.GroupName == "Pf" || rb.GroupName == "As") ShowPage(PageSettings);   // seçilen geçiş / hız hemen görünsün
        }

        void Layout_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            var rb = (RadioButton)sender;
            string t = (string)rb.Tag;
            switch (rb.GroupName)
            {
                case "Sb": AppSettings.Sidebar = t; break;
                case "Rd": AppSettings.Radius = t; break;
                case "Ff": AppSettings.FontFam = t; break;
                case "Tn": AppSettings.TopN = int.Parse(t); break;
                case "Lw": AppSettings.LineW = double.Parse(t, System.Globalization.CultureInfo.InvariantCulture); break;
            }
            AppSettings.Save();
            ApplyUi();
            UpdateSidebar(true);
            if (lastSnap != null && detailKind != null) UpdateDetail(lastSnap, false);
        }

        void Anim_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            AppSettings.Anim = int.Parse((string)((RadioButton)sender).Tag);
            AppSettings.Save();
            Fx.SetAnim(this, AppSettings.Anim > 0);
            ShowPage(PageSettings);                              // seçilen düzey hemen görünsün
        }

        void ChartSpan_Checked(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            AppSettings.ChartSpan = int.Parse((string)((RadioButton)sender).Tag);
            AppSettings.Save();
            ApplyUi();
        }

        void Opt_Changed(object sender, RoutedEventArgs e)
        {
            if (loading || settingsLoading) return;
            var cb = (CheckBox)sender;
            bool on = cb.IsChecked == true;
            string tag = (string)cb.Tag, field;
            if (optFields.TryGetValue(tag, out field)) AppSettings.SetFlag(field, on);
            switch (tag)
            {
                case "auto": SetAutoStart(on); break;
                case "temps": if (lastSnap != null) UpdateTemps(); break;
                case "freezesort": UpdateOrderFreeze(); break;
                case "kernel": SetKernel(on); break;
                case "hotkey": ApplyHotkey(true); break;
                case "startmin": if (AutoStartOn()) SetAutoStart(true); break;
                case "tray": case "mintray": case "closetray": case "alerts": case "alerttemp": case "alertdisk": UpdateTray(); break;
                case "traycpu": tray.SetLoad(-1); break;
                case "alwaysadmin":
                    // Açılınca (yönetici isek) UAC sorusuz başlatma görevi kurulur; kapatılınca silinir
                    if (on && IsAdmin()) Task.Run(() => AdminTask.Ensure());
                    else if (!on) Task.Run(() => AdminTask.Remove());
                    break;
            }
            AppSettings.Save();
            // Görünümü etkilemeyen seçeneklerde tüm arayüz (sütun ölçümleri, grafik fırçaları…) yeniden kurulmaz
            if (!nonUiOpts.Contains(tag)) ApplyUi();
            // Hücreler yerinde yenilenir; eskiden tüm liste sıfırlanıp yanıp sönüyor, kaydırma konumu kayboluyordu
            if (tag == "heat" || tag == "bits") foreach (var it in items) it.Touch("");
        }

        static readonly HashSet<string> nonUiOpts = new HashSet<string>
        {
            "hist", "auto", "tray", "mintray", "closetray", "hotkey", "startmin", "alerts", "confirmend", "askeco",
            "minonuse", "alwaysadmin", "traycpu", "follow", "freezesort", "kernel", "alerttemp", "alertdisk"
        };

        void ResetSettings_Click(object sender, RoutedEventArgs e)
        {
            if (MsgShow(this, "Tüm kişiselleştirme ayarları varsayılana döndürülsün mü?", "Onay",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (AppSettings.AlwaysAdmin) Task.Run(() => AdminTask.Remove());      // "her zaman yönetici" görevi geride kalmasın
            AppSettings.Reset();                                                  // dil, pencere konumu korunur
            AppSettings.Save();
            if (AutoStartOn()) SetAutoStart(true);
            ReapplyAll(true);
        }

        // Windows ile başlat (kullanıcı Run anahtarı)
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static bool AutoStartOn()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue("Nabiz") != null;
            }
            catch { return false; }
        }

        void SetAutoStart(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue("Nabiz", "\"" + Environment.ProcessPath + "\" --autostart");
                    else k.DeleteValue("Nabiz", false);
                }
            }
            catch (Exception ex) { ShowErr(ex, "Ayar kaydedilemedi"); }
        }

        void RunAdmin_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Görev Zamanlayıcı görevi kuruluysa Windows onay sormadan yönetici olarak açılır
                if (AdminTask.Run()) { reallyExit = true; Application.Current.Shutdown(); return; }
                var psi = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = true, Verb = "runas", Arguments = "--restart" };
                Process.Start(psi);
                reallyExit = true;
                Application.Current.Shutdown();
            }
            catch (Win32Exception) { /* kullanıcı izin penceresini iptal etti */ }
            catch (Exception ex) { ShowErr(ex, "Yeniden başlatılamadı"); }
        }
    }
}
