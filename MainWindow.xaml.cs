using System;
using System.Globalization;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using WinInfo = Nabiz.Native.WinInfo;

namespace Nabiz
{
    public partial class MainWindow : Window
    {
        // ======================= ALANLAR =======================
        readonly int cores = Environment.ProcessorCount;
        readonly ObservableCollection<ProcessItem> items = new ObservableCollection<ProcessItem>();
        readonly Dictionary<int, ProcessItem> map = new Dictionary<int, ProcessItem>();
        readonly ConcurrentDictionary<int, ProcState> states = new ConcurrentDictionary<int, ProcState>();
        readonly Dictionary<string, IfPrev> ifPrev = new Dictionary<string, IfPrev>();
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
        readonly Dictionary<string, HistAcc> histAcc = new Dictionary<string, HistAcc>();
        readonly Dictionary<string, ImageSource> histIcons = new Dictionary<string, ImageSource>();
        readonly ObservableCollection<HistItem> histItems = new ObservableCollection<HistItem>();
        readonly Dictionary<string, HistItem> histMap = new Dictionary<string, HistItem>();
        readonly ListCollectionView histView;

        bool busy, paused, loading = true, treeDirty, netBusy, showCores, isAdmin;
        long lastMs;
        DateTime last = DateTime.UtcNow;
        DateTime lastNet = DateTime.MinValue;
        long pIdle, pKern, pUser;
        long[] prevCi, prevCt;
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
        static readonly System.Text.RegularExpressions.Regex FilterIf = new System.Text.RegularExpressions.Regex(
            @"-[^-]*(Filter|Scheduler|Npcap|NPCAP|Packet Driver)[^-]*-\d{4}$", System.Text.RegularExpressions.RegexOptions.Compiled);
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
        static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        static readonly HashSet<string> winProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "svchost", "dwm", "fontdrvhost", "sihost", "taskhostw", "RuntimeBroker", "conhost"
        };

        // Önce en yüksek değer gelsin diye ilk tıkta AZALAN sıralanan sütunlar
        static readonly HashSet<string> numericCols = new HashSet<string>
        {
            "Cpu", "MemMb", "IoMbs", "Threads", "Handles", "Pid", "Gpu", "GpuMemMb", "NetBps", "NetSent", "NetRecv",
            "NetTotSent", "NetTotRecv", "ReadMbs", "WriteMbs", "MemPct", "PrivMb", "PeakMb", "CpuSec", "Session", "Created"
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
            isAdmin = IsAdmin();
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

            // Kayıtlı ayarları ekrana yansıt
            ThDark.IsChecked = AppSettings.Theme == "dark";
            ThLight.IsChecked = AppSettings.Theme == "light";
            ThSystem.IsChecked = AppSettings.Theme == "system";
            Iv500.IsChecked = AppSettings.Interval == 500;
            Iv1000.IsChecked = AppSettings.Interval == 1000;
            Iv2000.IsChecked = AppSettings.Interval == 2000;
            Iv5000.IsChecked = AppSettings.Interval == 5000;
            if (Iv500.IsChecked != true && Iv1000.IsChecked != true && Iv2000.IsChecked != true && Iv5000.IsChecked != true)
            {
                AppSettings.Interval = 1000;
                Iv1000.IsChecked = true;
            }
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
            NavProc.IsChecked = true;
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
            LoadMonitors();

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
            Deactivated += (a, b) => HideMemTip();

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
                var m = await Task.Run(() => Hw.Monitors());          // monitörler de hazır olsun (GPU / Sistem ayrıntısı)
                if (m != null) { monitors = m; sysBuilt = false; }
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
            return AppSettings.TrayIcon || AppSettings.MinToTray || AppSettings.CloseToTray || AppSettings.Alerts;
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
            if (!tray.Visible && !AppSettings.Alerts) return;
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
            var ms = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX)) };
            double mem = Native.GlobalMemoryStatusEx(ref ms) ? ms.dwMemoryLoad : 0;
            double disk = 0;
            if (tray.Visible) foreach (var v in DriveIo.Read().Values) disk += v[0] + v[1];
            Watch(cpu, mem, disk, null);
        }

        static string Pct(double v) { return Loc.Lang == "en" ? v.ToString("0") + "%" : "%" + v.ToString("0"); }

        // Bildirim alanı ipucu + yüksek kullanım uyarısı (20 sn eşik üstü, en fazla 5 dakikada bir)
        void Watch(double cpu, double mem, double diskBps, Func<bool, string> topOf)
        {
            if (tray.Visible)
            {
                var sl = slow;
                string gpu = sl != null && sl.GpuPct >= 0 ? Pct(sl.GpuPct) : "—";
                tray.SetLoad(AppSettings.TrayCpu ? cpu : -1);
                tray.SetText("NABIZ\nCPU " + Pct(cpu) + "  ·  RAM " + Pct(mem) + "\nGPU " + gpu + "  ·  Disk " + Fmt.Rate(diskBps));
            }
            if (!AppSettings.Alerts) { cpuHighSince = ramHighSince = DateTime.MinValue; return; }
            var now = DateTime.UtcNow;
            int th = AppSettings.AlertTh;
            if (cpu >= th) { if (cpuHighSince == DateTime.MinValue) cpuHighSince = now; } else cpuHighSince = DateTime.MinValue;
            if (mem >= th) { if (ramHighSince == DateTime.MinValue) ramHighSince = now; } else ramHighSince = DateTime.MinValue;
            string what = null; double v = 0; bool isCpu = false;
            if (cpuHighSince != DateTime.MinValue && (now - cpuHighSince).TotalSeconds >= 20) { what = Loc.T("İşlemci kullanımı yüksek"); v = cpu; isCpu = true; }
            else if (ramHighSince != DateTime.MinValue && (now - ramHighSince).TotalSeconds >= 20) { what = Loc.T("Bellek kullanımı yüksek"); v = mem; }
            if (what == null || (now - alertLast).TotalMinutes < 5) return;
            alertLast = now;
            string top = null;
            try { if (topOf != null) top = topOf(isCpu); } catch { }
            string text = Loc.T("Şu an: ") + Pct(v) + (string.IsNullOrEmpty(top) ? "" : "\n" + Loc.T("En çok kullanan: ") + top)
                        + "\n" + Loc.T("Ayrıntılar için tıklayın.");
            tray.Balloon(what, text, true);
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
                string lang = AppSettings.Lang;
                File.Copy(d.FileName, AppSettings.FilePath, true);
                AppSettings.Reset();
                AppSettings.Load();
                AppSettings.Lang = lang;              // dil değişikliği yeniden başlatma gerektirir, mevcut dil korunur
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
            ThDark.IsChecked = AppSettings.Theme == "dark";
            ThLight.IsChecked = AppSettings.Theme == "light";
            ThSystem.IsChecked = AppSettings.Theme == "system";
            Iv500.IsChecked = AppSettings.Interval == 500;
            Iv1000.IsChecked = AppSettings.Interval == 1000;
            Iv2000.IsChecked = AppSettings.Interval == 2000;
            Iv5000.IsChecked = AppSettings.Interval == 5000;
            TopChk.IsChecked = AppSettings.Top;
            loading = false;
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
                ch.HoverFormat = (a, b, n) => AgoText(n) + "\nCPU " + core + ":  %" + a.ToString("0");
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
            pct = new TextBlock { Text = "%0", FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(6, 0, 0, 0) };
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
                ch.HoverFormat = (a, b, n) => AgoText(n) + "\nCPU " + core + ":  %" + a.ToString("0");
                detCoreCharts[i] = ch;
                detCoreLabels[i] = pct;
            }
        }

        static void SetCorePct(TextBlock t, double v)
        {
            string txt = string.Format("%{0:0}", v);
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
            if (loading) return;
            SetTheme((string)((RadioButton)sender).Tag, true);
        }

        void Interval_Checked(object sender, RoutedEventArgs e)
        {
            if (loading) return;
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

        void SyncSettingsUi()
        {
            settingsLoading = true;
            LangTr.IsChecked = AppSettings.Lang == "tr";
            LangEn.IsChecked = AppSettings.Lang == "en";
            Sc90.IsChecked = AppSettings.Scale == 90;
            Sc100.IsChecked = AppSettings.Scale == 100;
            Sc110.IsChecked = AppSettings.Scale == 110;
            Sc125.IsChecked = AppSettings.Scale == 125;
            Sc150.IsChecked = AppSettings.Scale == 150;
            Fs11.IsChecked = AppSettings.FontSize == 11;
            Fs12.IsChecked = AppSettings.FontSize == 12;
            Fs13.IsChecked = AppSettings.FontSize == 13;
            Fs14.IsChecked = AppSettings.FontSize == 14;
            DnCompact.IsChecked = AppSettings.Density == "compact";
            DnNormal.IsChecked = AppSettings.Density == "normal";
            DnComfy.IsChecked = AppSettings.Density == "comfy";
            An0.IsChecked = AppSettings.Anim == 0;
            An1.IsChecked = AppSettings.Anim == 1;
            An2.IsChecked = AppSettings.Anim == 2;
            Cs60.IsChecked = AppSettings.ChartSpan == 60;
            Cs120.IsChecked = AppSettings.ChartSpan == 120;
            Cs300.IsChecked = AppSettings.ChartSpan == 300;
            OptChips.IsChecked = AppSettings.Chips;
            OptFill.IsChecked = AppSettings.ChartFill;
            OptTree.IsChecked = AppSettings.TreeDefault;
            OptHist.IsChecked = AppSettings.HistSave;
            OptAuto.IsChecked = AutoStartOn();
            OptTray.IsChecked = AppSettings.TrayIcon;
            OptMinTray.IsChecked = AppSettings.MinToTray;
            OptCloseTray.IsChecked = AppSettings.CloseToTray;
            OptHotkey.IsChecked = AppSettings.Hotkey;
            OptStartMin.IsChecked = AppSettings.StartMin;
            OptAlerts.IsChecked = AppSettings.Alerts;
            OptTrayCpu.IsChecked = AppSettings.TrayCpu;
            OptConfirmEnd.IsChecked = AppSettings.ConfirmEnd;
            OptAskEco.IsChecked = AppSettings.AskEco;
            OptKernel.IsChecked = AppSettings.ShowKernel;
            OptMinOnUse.IsChecked = AppSettings.MinOnUse;
            OptAlwaysAdmin.IsChecked = AppSettings.AlwaysAdmin;
            Al80.IsChecked = AppSettings.AlertTh == 80;
            Al90.IsChecked = AppSettings.AlertTh == 90;
            Al95.IsChecked = AppSettings.AlertTh == 95;
            SbAuto.IsChecked = AppSettings.Sidebar == "auto";
            SbWide.IsChecked = AppSettings.Sidebar == "wide";
            SbNarrow.IsChecked = AppSettings.Sidebar == "narrow";
            RdSharp.IsChecked = AppSettings.Radius == "sharp";
            RdNormal.IsChecked = AppSettings.Radius == "normal";
            RdRound.IsChecked = AppSettings.Radius == "round";
            FfVar.IsChecked = AppSettings.FontFam == "variable";
            FfSeg.IsChecked = AppSettings.FontFam == "segoe";
            FfCons.IsChecked = AppSettings.FontFam == "consolas";
            Tn5.IsChecked = AppSettings.TopN == 5;
            Tn8.IsChecked = AppSettings.TopN == 8;
            Tn12.IsChecked = AppSettings.TopN == 12;
            Tn20.IsChecked = AppSettings.TopN == 20;
            Lw1.IsChecked = AppSettings.LineW == 1.5;
            Lw2.IsChecked = AppSettings.LineW == 2;
            Lw3.IsChecked = AppSettings.LineW == 3;
            OptHeat.IsChecked = AppSettings.Heat;
            OptGrid.IsChecked = AppSettings.GridLines;
            OptBits.IsChecked = AppSettings.Bits;
            OptZebra.IsChecked = AppSettings.Zebra;
            UserSysChk.IsChecked = AppSettings.UserSys;
            // Pencere arka planı Windows 11 22H2, köşe tercihi Windows 11 ister; eski sürümlerde seçenekler pasif görünür
            int osBuild = Environment.OSVersion.Version.Build;
            WfMica.IsEnabled = WfAcr.IsEnabled = WfTab.IsEnabled = osBuild >= 22621;
            WcRound.IsEnabled = WcSmall.IsEnabled = WcSquare.IsEnabled = osBuild >= 22000;
            WfNone.IsChecked = AppSettings.WinFx == "none";
            WfMica.IsChecked = AppSettings.WinFx == "mica";
            WfAcr.IsChecked = AppSettings.WinFx == "acrylic";
            WfTab.IsChecked = AppSettings.WinFx == "tabbed";
            WcRound.IsChecked = AppSettings.Corners == "round";
            WcSmall.IsChecked = AppSettings.Corners == "small";
            WcSquare.IsChecked = AppSettings.Corners == "square";
            PfFade.IsChecked = AppSettings.PageFx == "fade";
            PfSlide.IsChecked = AppSettings.PageFx == "slide";
            PfRise.IsChecked = AppSettings.PageFx == "rise";
            PfZoom.IsChecked = AppSettings.PageFx == "zoom";
            AsFast.IsChecked = AppSettings.AnimSpeed < 0.9;
            AsNormal.IsChecked = AppSettings.AnimSpeed >= 0.9 && AppSettings.AnimSpeed <= 1.2;
            AsSlow.IsChecked = AppSettings.AnimSpeed > 1.2;
            OptShadow.IsChecked = AppSettings.CardShadow;
            OptHoverLift.IsChecked = AppSettings.HoverLift;
            OptChartGrid.IsChecked = AppSettings.ChartGrid;
            OptFlow.IsChecked = AppSettings.FlowCharts;
            OptTemps.IsChecked = AppSettings.ShowTemps;
            OptSmoothWheel.IsChecked = AppSettings.SmoothWheel;
            OptSmooth.IsChecked = AppSettings.ChartSmooth;
            OptStartFade.IsChecked = AppSettings.StartFade;
            CaSolid.IsChecked = AppSettings.CardAlpha == "solid";
            CaSoft.IsChecked = AppSettings.CardAlpha == "soft";
            CaGlass.IsChecked = AppSettings.CardAlpha == "glass";
            TmClear.IsChecked = AppSettings.TextMode != "gray";
            TmGray.IsChecked = AppSettings.TextMode == "gray";
            OptCardBorder.IsChecked = AppSettings.CardBorders;
            OptRowHover.IsChecked = AppSettings.RowHoverFx;
            OptGradient.IsChecked = AppSettings.ChartGradient;
            OptFollow.IsChecked = AppSettings.Follow;
            OptDetails.IsChecked = AppSettings.AutoDetails;
            OptFreeze.IsChecked = AppSettings.FreezeSort;
            settingsLoading = false;
        }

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
                foreach (var g in new[] { ProcGrid, DetGrid, HistGrid, StartupGrid, UserGrid, NetGrid, ServiceGrid }) ColumnFit.Refresh(g);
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
            foreach (var g in new[] { ProcGrid, HistGrid, UserGrid, ServiceGrid, NetGrid, StartupGrid, DetGrid })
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
            foreach (var it in items) it.ResetPowerText();
            RefreshRulesUi();
            foreach (var g in new[] { ProcGrid, DetGrid, HistGrid, StartupGrid, UserGrid, NetGrid, ServiceGrid }) ColumnFit.Refresh(g);
            BuildAccentSwatches();
            tray.BuildMenu();
            sysBuilt = false;
            detTableKey = null;                 // tablo başlıkları yeni dilde yeniden kurulsun
            // Hizmetler: görünen ad / açıklama / durum yeni dilde; açık ayrıntı kutusu yeniden doldurulur
            foreach (var sv in svcItems) sv.LangChanged();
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
            switch ((string)cb.Tag)
            {
                case "chips": AppSettings.Chips = on; break;
                case "fill": AppSettings.ChartFill = on; break;
                case "tree": AppSettings.TreeDefault = on; break;
                case "hist": AppSettings.HistSave = on; break;
                case "zebra": AppSettings.Zebra = on; break;
                case "shadow": AppSettings.CardShadow = on; break;
                case "hoverlift": AppSettings.HoverLift = on; break;
                case "chartgrid": AppSettings.ChartGrid = on; break;
                case "flow": AppSettings.FlowCharts = on; break;
                case "temps": AppSettings.ShowTemps = on; if (lastSnap != null) UpdateTemps(); break;
                case "smoothwheel": AppSettings.SmoothWheel = on; break;
                case "smooth": AppSettings.ChartSmooth = on; break;
                case "startfade": AppSettings.StartFade = on; break;
                case "cardborder": AppSettings.CardBorders = on; break;
                case "rowhover": AppSettings.RowHoverFx = on; break;
                case "gradient": AppSettings.ChartGradient = on; break;
                case "heat": AppSettings.Heat = on; break;
                case "gridlines": AppSettings.GridLines = on; break;
                case "bits": AppSettings.Bits = on; break;
                case "follow": AppSettings.Follow = on; break;
                case "details": AppSettings.AutoDetails = on; break;
                case "freezesort": AppSettings.FreezeSort = on; UpdateOrderFreeze(); break;
                case "auto": SetAutoStart(on); break;
                case "tray": AppSettings.TrayIcon = on; break;
                case "mintray": AppSettings.MinToTray = on; break;
                case "closetray": AppSettings.CloseToTray = on; break;
                case "hotkey": AppSettings.Hotkey = on; break;
                case "startmin": AppSettings.StartMin = on; break;
                case "alerts": AppSettings.Alerts = on; break;
                case "confirmend": AppSettings.ConfirmEnd = on; break;
                case "askeco": AppSettings.AskEco = on; break;
                case "kernel": SetKernel(on); break;
                case "minonuse": AppSettings.MinOnUse = on; break;
                case "alwaysadmin":
                    AppSettings.AlwaysAdmin = on;
                    // Açılınca (yönetici isek) UAC sorusuz başlatma görevi kurulur; kapatılınca silinir
                    if (on && IsAdmin()) Task.Run(() => AdminTask.Ensure());
                    else if (!on) Task.Run(() => AdminTask.Remove());
                    break;
                case "traycpu": AppSettings.TrayCpu = on; tray.SetLoad(-1); break;
            }
            string tg0 = (string)cb.Tag;
            if (tg0 == "tray" || tg0 == "mintray" || tg0 == "closetray" || tg0 == "alerts") UpdateTray();
            if (tg0 == "hotkey") ApplyHotkey(true);
            if (tg0 == "startmin" && AutoStartOn()) SetAutoStart(true);
            AppSettings.Save();
            // Görünümü etkilemeyen seçeneklerde tüm arayüz (sütun ölçümleri, grafik fırçaları…) yeniden kurulmaz
            if (!nonUiOpts.Contains(tg0)) ApplyUi();
            string tg = (string)cb.Tag;
            // Hücreler yerinde yenilenir; eskiden tüm liste sıfırlanıp yanıp sönüyor, kaydırma konumu kayboluyordu
            if (tg == "heat" || tg == "bits") foreach (var it in items) it.Touch("");
        }

        static readonly HashSet<string> nonUiOpts = new HashSet<string>
        {
            "hist", "auto", "tray", "mintray", "closetray", "hotkey", "startmin", "alerts", "confirmend", "askeco",
            "minonuse", "alwaysadmin", "traycpu", "follow", "freezesort", "kernel"
        };

        void ResetSettings_Click(object sender, RoutedEventArgs e)
        {
            if (MsgShow(this, "Tüm kişiselleştirme ayarları varsayılana döndürülsün mü?", "Onay",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            string lang = AppSettings.Lang;
            AppSettings.Reset();
            AppSettings.Lang = lang;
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

            ShowPage(pg);

            if (tag == "proc") UpdateSelBar();
            if (tag == "proc")
                Dispatcher.BeginInvoke(new Action(RestoreProcScroll), DispatcherPriority.Loaded);

            if (tag == "startup") LoadStartup();
            else if (tag == "svc") LoadServicesSoft();
            else if (tag == "net") LoadNet();
            else if (tag == "hist") SyncHist();
            else if (tag == "users") { if (lastSnap != null) SyncUsers(lastSnap); }
            else if (tag == "perf") { RefreshCoreLabels(); UpdateTemps(); }
            else if (tag == "set") UpdateSettingsInfo();
        }

        // Zaten seçili olan "Performans" sekmesine tekrar tıklayınca ayrıntı sayfasından geri döner
        void Nav_Click(object sender, RoutedEventArgs e)
        {
            string tag = (string)((RadioButton)sender).Tag;
            if (tag == "perf" && PageDetail.Visibility == Visibility.Visible) DetailBack_Click(null, null);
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
        void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (e.Key == Key.F)
                {
                    // Her sayfa kendi arama kutusuna gider
                    TextBox box = page == "proc" ? SearchBox : page == "net" ? NetSearch : page == "svc" ? SvcSearch : page == "hist" ? HistSearch : null;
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
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused)
            {
                SearchBox.Text = "";
                ProcGrid.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && page == "proc" && ProcGrid.IsKeyboardFocusWithin)
            {
                EndTask_Click(null, null);
                e.Handled = true;
            }
        }

        // ======================= ÖLÇÜM DÖNGÜSÜ =======================
        async void Tick(object sender, EventArgs e)
        {
            if (busy || paused) return;
            if (HiddenNow && mini == null) { LightTick(); return; }      // mini pencere açıksa tam ölçüm sürer
            busy = true;
            try
            {
                var sw = Stopwatch.StartNew();
                var snap = await Task.Run(() => Collect());
                sw.Stop();
                lastMs = sw.ElapsedMilliseconds;
                lastSnap = snap;
                DiskMon.IdleCheck();
                Apply(snap);
                UpdateMini(snap);
                if (tray.Visible || AppSettings.Alerts)
                {
                    var smp = snap.Samples;
                    // En çok kullanan işlem yalnızca uyarı gerçekten gösterilecekse bulunur
                    Watch(snap.Cpu, snap.MemPct, snap.ReadBps + snap.WriteBps, cpuHigh => smp == null || smp.Count == 0 ? null
                        : (cpuHigh ? smp.OrderByDescending(q => q.Cpu) : smp.OrderByDescending(q => q.MemMb)).First().Name);
                }

                if (page == "net" && AutoNet.IsChecked == true && (DateTime.UtcNow - lastNet).TotalSeconds >= 3)
                    LoadNet();
            }
            catch (Exception ex)
            {
                StatusText.Text = Loc.T("Ölçüm hatası: ") + ex.Message;
            }
            finally { busy = false; }
        }

        // Açılış: ilk ölçüm yalnızca karşılaştırma noktası olarak alınır (CPU, disk ve ağ yüzdeleri / hızları iki
        // ölçüm ister), ~0,3 sn sonra ilk gerçek değerler gelir. Eskiden ilk saniye her şey %0 görünüyordu.
        async void FirstTicks()
        {
            busy = true;
            try { await Task.Run(() => Collect()); }
            catch { }
            finally { busy = false; }
            await Task.Delay(300);
            Tick(null, null);
        }

        async void SlowLoop()
        {
            // İlk GPU değeri: diğer (WMI) ölçümleri beklemeden, açılıştan ~0,3 sn sonra hazır
            try
            {
                var g = await Task.Run(() => Hw.GpuOnly());
                if (g != null) slow = g;
            }
            catch { }
            while (true)
            {
                try
                {
                    // Gizliyken yalnızca bildirim alanı ipucu için (GPU) ve seyrek okunur
                    if (!paused && (!HiddenNow || tray.Visible))
                    {
                        var d = await Task.Run(() => Hw.Slow());
                        slow = d;
                    }
                }
                catch { }
                bool perfPage = page == "perf";
                await Task.Delay(HiddenNow ? 5000 : Math.Max(perfPage ? 1000 : 2000, AppSettings.Interval));
            }
        }

        // İşlemin temel önceliği → öncelik sınıfı adı
        static string BasePrioName(int b)
        {
            if (b <= 0) return "";
            if (b <= 4) return "Düşük";
            if (b <= 6) return "Normalin altı";
            if (b <= 8) return "Normal";
            if (b <= 10) return "Normalin üstü";
            if (b < 16) return "Yüksek";
            return "Gerçek zamanlı";
        }

        static string PrioName(uint c)
        {
            switch (c)
            {
                case 0x40: return "Düşük";
                case 0x4000: return "Normalin altı";
                case 0x20: return "Normal";
                case 0x8000: return "Normalin üstü";
                case 0x80: return "Yüksek";
                case 0x100: return "Gerçek zamanlı";
                default: return "";
            }
        }

        // Arka plan iş parçacıklarında çalışır (arayüzü dondurmaz)
        Snapshot Collect()
        {
            var t0 = DateTime.UtcNow;
            double dt = Math.Max(0.2, (t0 - last).TotalSeconds);
            last = t0;

            // Tüm işlemler tek sistem çağrısıyla (yeniden kullanılan tampon; her saniye yüzlerce nesne üretilmez)
            var procs = Native.SysProcs();
            if (procs.Count == 0) procs = Native.SysProcsFallback();
            var alive = new HashSet<int>();
            foreach (var p in procs) alive.Add(p.Pid);
            var bag = new ConcurrentBag<Sample>();
            int ptSize = Marshal.SizeOf(typeof(Native.PROCESS_POWER_THROTTLING_STATE));
            Dictionary<int, WinInfo> wins = null;
            try { wins = Native.VisibleWindows(); } catch { }
            if (wins == null) wins = new Dictionary<int, WinInfo>();
            bool netOn = NetMon.Running;
            tickNo++;

            // 4.0: işlem başına iş çoğunlukla birkaç toplama / çıkarmadır; her saniye tüm işlemler için iş parçacığı havuzunu
            // uyandırmak (Parallel.ForEach) bu küçük işten pahalıydı. Artık yalnızca İLK KEZ görülen işlemler (yol, simge,
            // sürüm bilgisi okunur; yavaş) paralel işlenir, diğerleri tek iş parçacığında sırayla.
            Action<Native.SysProc> work = p =>
            {
                try
                {
                    int pid = p.Pid;
                    if (pid == 0) return;

                    ProcState st = states.GetOrAdd(pid, _ => new ProcState());
                    bool first = !st.Init;

                    // Aynı PID başka bir işleme verilmişse sayaçları sıfırla
                    if (st.Init && st.Created != 0 && p.Created != 0 && st.Created != p.Created)
                    {
                        st.CpuTicks = 0; st.Read = 0; st.Write = 0;
                        st.Path = ""; st.User = ""; st.Icon = null; st.InfoDone = false;
                        first = true;
                    }
                    st.Created = p.Created;
                    st.ParentPid = p.Parent;

                    // CPU ve disk: sistem görüntüsünden (korumalı işlemler dahil, işlem açmadan)
                    double cpu = 0, readBps = 0, writeBps = 0;
                    double cpuSec = p.CpuTicks / 1e7;
                    if (!first) cpu = (p.CpuTicks - st.CpuTicks) / 1e7 / dt / cores * 100.0;
                    st.CpuTicks = p.CpuTicks;
                    if (!first)
                    {
                        if (p.Read >= st.Read) readBps = (p.Read - st.Read) / dt;
                        if (p.Write >= st.Write) writeBps = (p.Write - st.Write) / dt;
                    }
                    st.Read = p.Read;
                    st.Write = p.Write;

                    // İşlem yalnızca ilk görüldüğünde (yol, kullanıcı, simge) ve birkaç saniyede bir (verimlilik modu) açılır
                    bool ecoDue = first || (tickNo + pid) % 4 == 0;
                    if (first || ecoDue)
                    {
                        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                        if (h != IntPtr.Zero)
                        {
                            try
                            {
                                var pt = new Native.PROCESS_POWER_THROTTLING_STATE { Version = 1 };
                                if (Native.GetProcessInformation(h, Native.ProcessPowerThrottling, ref pt, (uint)ptSize))
                                    st.Eco = (pt.ControlMask & 1) != 0 && (pt.StateMask & 1) != 0;
                                if (first)
                                {
                                    var sb = new StringBuilder(1024);
                                    int size = sb.Capacity;
                                    if (Native.QueryFullProcessImageName(h, 0, sb, ref size)) st.Path = sb.ToString();
                                    st.User = Native.GetProcessUser(h);
                                    st.Icon = Icons.Get(st.Path, p.Name);
                                    bool wow;
                                    if (Native.IsWow64Process(h, out wow)) st.Arch = wow ? "x86" : (Environment.Is64BitOperatingSystem ? "x64" : "x86");
                                }
                            }
                            finally { Native.CloseHandle(h); }
                        }
                        else if (first) st.Icon = Icons.Get("", p.Name);
                    }
                    st.Init = true;

                    // Dosya sürüm bilgisi (yol başına bir kez okunur ve önbelleğe alınır)
                    if (!st.InfoDone && !string.IsNullOrEmpty(st.Path))
                    {
                        st.InfoDone = true;
                        string[] vi = verCache.GetOrAdd(st.Path, fp =>
                        {
                            try
                            {
                                var fv = FileVersionInfo.GetVersionInfo(fp);
                                string d = string.IsNullOrWhiteSpace(fv.FileDescription) ? "" : fv.FileDescription.Trim();
                                string c = string.IsNullOrWhiteSpace(fv.CompanyName) ? "" : fv.CompanyName.Trim();
                                string v = string.IsNullOrWhiteSpace(fv.ProductVersion) ? (fv.FileVersion ?? "") : fv.ProductVersion;
                                return new[] { d, c, v.Trim() };
                            }
                            catch { return new[] { "", "", "" }; }
                        });
                        st.Desc = vi[0]; st.Company = vi[1]; st.Version = vi[2];
                    }

                    double netS = 0, netR = 0, totS = 0, totR = 0;
                    long ntS, ntR;
                    if (netOn && NetMon.TryGet(pid, out ntS, out ntR))      // sayaçlar kopyalanmadan doğrudan okunur
                    {
                        totS = ntS; totR = ntR;
                        if (!first)
                        {
                            netS = Math.Max(0, (ntS - st.NetSent) / dt);
                            netR = Math.Max(0, (ntR - st.NetRecv) / dt);
                        }
                        st.NetSent = ntS; st.NetRecv = ntR;
                    }

                    cpu = Math.Max(0, Math.Min(100, cpu));

                    // Bellek: Görev Yöneticisi ile aynı ölçü (özel çalışma kümesi)
                    double mem = (p.PrivateWs > 0 ? p.PrivateWs : p.WorkingSet) / 1048576.0;
                    string pname = p.Name;
                    WinInfo wi;
                    bool hasWin = wins.TryGetValue(pid, out wi);
                    string type;
                    bool inWin = !string.IsNullOrEmpty(st.Path) && !string.IsNullOrEmpty(WinDir)
                        && st.Path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)
                        && !pname.Equals("explorer", StringComparison.OrdinalIgnoreCase);
                    if (hasWin && !inWin) type = "app";
                    else if (inWin || winProcs.Contains(pname) || (st.User ?? "").IndexOf("SYSTEM", StringComparison.OrdinalIgnoreCase) >= 0
                             || (st.User ?? "").IndexOf("SERVICE", StringComparison.OrdinalIgnoreCase) >= 0) type = hasWin ? "app" : "win";
                    else type = hasWin ? "app" : "bg";

                    bag.Add(new Sample
                    {
                        Pid = pid,
                        Name = pname,
                        Path = st.Path,
                        User = st.User,
                        ParentPid = st.ParentPid,
                        Created = st.Created,
                        Icon = st.Icon,
                        Cpu = cpu,
                        MemMb = mem,
                        ReadBps = readBps,
                        WriteBps = writeBps,
                        IoBps = readBps + writeBps,
                        Threads = p.Threads,
                        Handles = p.Handles,
                        Priority = BasePrioName(p.BasePriority),
                        Eco = st.Eco,
                        CpuSec = cpuSec,
                        PrivMb = p.PrivateBytes / 1048576.0,
                        PeakMb = p.PeakWs / 1048576.0,
                        Session = p.Session,
                        NetSent = netS,
                        NetRecv = netR,
                        NetTotSent = totS,
                        NetTotRecv = totR,
                        Type = type,
                        WinTitle = hasWin ? wi.Title : "",
                        Hwnd = hasWin ? wi.Hwnd : IntPtr.Zero,
                        Arch = st.Arch,
                        Desc = st.Desc,
                        Company = st.Company,
                        Version = st.Version
                    });
                }
                catch { }
            };

            List<Native.SysProc> fresh = null;
            foreach (var p in procs)
            {
                ProcState st0;
                bool isNew = p.Pid != 0 && (!states.TryGetValue(p.Pid, out st0) || !st0.Init || (st0.Created != 0 && p.Created != 0 && st0.Created != p.Created));
                if (isNew) (fresh ?? (fresh = new List<Native.SysProc>())).Add(p);
                else work(p);
            }
            if (fresh != null)
            {
                if (fresh.Count >= 6) Parallel.ForEach(fresh, work);           // açılışta / çok sayıda yeni işlemde
                else foreach (var p in fresh) work(p);
            }

            foreach (var dead in states.Keys.Where(k => !alive.Contains(k)).ToList())
            {
                ProcState rm;
                states.TryRemove(dead, out rm);
            }

            var snap = new Snapshot { Samples = bag.ToList(), Dt = dt };
            // Toplamlar tek geçişte (eskiden her toplam için liste ayrı ayrı dolaşılıyordu)
            {
                double io = 0, rd = 0, wr = 0, ns = 0, nr = 0;
                long th = 0, hd = 0;
                foreach (var a in snap.Samples)
                {
                    io += a.IoBps; rd += a.ReadBps; wr += a.WriteBps;
                    ns += a.NetSent; nr += a.NetRecv;
                    th += a.Threads; hd += a.Handles;
                }
                snap.IoBps = io; snap.ReadBps = rd; snap.WriteBps = wr;
                snap.NetSentBps = ns; snap.NetRecvBps = nr;
                snap.Threads = (int)th; snap.Handles = (int)hd;
            }
            // Disk kartı gerçek disk okuma/yazmasını gösterir (işlem I/O sayaçları ağ ve aygıt G/Ç'yi de içerir)
            var dio = DriveIo.Read();
            lastDio = dio;
            snap.Disks = PhysDisks.Read();
            if (DiskMon.Running)                    // 4.0: disk başına işlem G/Ç'si (yalnızca disk ayrıntısı açıkken çalışır)
            {
                double dsum = 0;
                if (snap.Disks != null) foreach (var pdk in snap.Disks) dsum += pdk.R + pdk.W;
                DiskMon.Tick(dt, dsum);
            }
            else DiskMon.Tick(dt, 0);
            if (dio.Count > 0)
            {
                foreach (var dv0 in dio.Values) { snap.DiskRBps += dv0[0]; snap.DiskWBps += dv0[1]; }
            }
            else { snap.DiskRBps = snap.ReadBps; snap.DiskWBps = snap.WriteBps; }

            // Toplam CPU
            long idle, kernT, userT;
            if (Native.GetSystemTimes(out idle, out kernT, out userT))
            {
                long di = idle - pIdle, dk = kernT - pKern, du = userT - pUser;
                pIdle = idle; pKern = kernT; pUser = userT;
                long tot = dk + du;
                snap.Cpu = tot <= 0 ? 0 : (tot - di) * 100.0 / tot;
                snap.CpuKernel = tot <= 0 ? 0 : Math.Max(0, Math.Min(snap.Cpu, (dk - di) * 100.0 / tot));   // çekirdek süresi boşta süreyi de içerir
            }
            snap.CpuMhz = Native.GetCpuCurrentMhz(cores);

            // Çekirdek başına CPU
            var coreCpu = new double[cores];
            long[] ci, ct;
            if (Native.GetPerCoreTimes(cores, out ci, out ct))
            {
                if (prevCi != null)
                {
                    for (int i = 0; i < cores; i++)
                    {
                        long di = ci[i] - prevCi[i];
                        long dtot = ct[i] - prevCt[i];
                        coreCpu[i] = dtot <= 0 ? 0 : Math.Max(0, Math.Min(100, (dtot - di) * 100.0 / dtot));
                    }
                }
                prevCi = ci;
                prevCt = ct;
            }
            snap.CoreCpu = coreCpu;

            // RAM
            var ms = new Native.MEMORYSTATUSEX();
            ms.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
            if (Native.GlobalMemoryStatusEx(ref ms))
            {
                snap.MemPct = ms.dwMemoryLoad;
                snap.MemTotalGb = ms.ullTotalPhys / 1073741824.0;
                snap.MemAvailGb = ms.ullAvailPhys / 1073741824.0;
                snap.MemUsedGb = snap.MemTotalGb - snap.MemAvailGb;
                snap.PageTotalGb = ms.ullTotalPageFile / 1073741824.0;
                snap.PageUsedGb = (ms.ullTotalPageFile - ms.ullAvailPageFile) / 1073741824.0;
            }

            // Önbellek, havuzlar
            Native.PERFORMANCE_INFORMATION pi;
            if (Native.GetPerformanceInfo(out pi, Marshal.SizeOf(typeof(Native.PERFORMANCE_INFORMATION))))
            {
                double ps = pi.PageSize.ToUInt64();
                snap.CacheGb = pi.SystemCache.ToUInt64() * ps / 1073741824.0;
                snap.PagedPoolMb = pi.KernelPaged.ToUInt64() * ps / 1048576.0;
                snap.NonPagedPoolMb = pi.KernelNonpaged.ToUInt64() * ps / 1048576.0;
            }

            // Pil
            Native.SYSTEM_POWER_STATUS sps;
            if (Native.GetSystemPowerStatus(out sps))
            {
                snap.BatteryPct = sps.BatteryLifePercent == 255 ? -1 : sps.BatteryLifePercent;
                snap.OnAc = sps.ACLineStatus == 1;
            }

            // Ağ adaptörleri
            // Toplam hız yalnızca GERÇEK ağ kartlarından hesaplanır. Sanal kartlar (Hyper-V/WSL vEthernet, VPN...)
            // fiziksel kartın trafiğini bir kez daha gösterir; eskiden toplama eklenip değerler iki katına çıkıyordu
            // ve hiç kullanılmayan kart da kullanılıyormuş gibi görünüyordu.
            var adapters = new List<string[]>();
            double rxTotal = 0, txTotal = 0, rxAll = 0, txAll = 0;
            bool anyHw = false;
            bool primaryDone = false;
            var localIps = new HashSet<IPAddress>();
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up) continue;
                    if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    // "...-WFP Native MAC Layer LightWeight Filter-0000", "...-Npcap Packet Driver (NPCAP)-0000" gibi
                    // süzgeç katmanları ayrı kart değildir (aynı trafiği bir daha sayıyordu)
                    if (FilterIf.IsMatch(n.Name)) continue;
                    try
                    {
                        var props = n.GetIPProperties();
                        int idx = 0;
                        try { var p4 = props.GetIPv4Properties(); if (p4 != null) idx = p4.Index; } catch { }
                        if (idx == 0) try { var p6 = props.GetIPv6Properties(); if (p6 != null) idx = p6.Index; } catch { }
                        long rxB, txB;
                        bool hw;
                        if (!Native.IfStats(idx, out rxB, out txB, out hw))
                        {
                            var st = n.GetIPv4Statistics();
                            rxB = st.BytesReceived; txB = st.BytesSent;
                            hw = n.NetworkInterfaceType == NetworkInterfaceType.Ethernet || n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                        }
                        double rxr = 0, txr = 0;
                        IfPrev pv;
                        if (ifPrev.TryGetValue(n.Id, out pv) && rxB >= pv.Rx && txB >= pv.Tx)
                        {
                            rxr = (rxB - pv.Rx) / dt;
                            txr = (txB - pv.Tx) / dt;
                        }
                        ifPrev[n.Id] = new IfPrev { Rx = rxB, Tx = txB };
                        rxAll += rxr; txAll += txr;
                        if (hw) { anyHw = true; rxTotal += rxr; txTotal += txr; }

                        string ip4 = "", ip6 = "";
                        foreach (var ua in props.UnicastAddresses)
                        {
                            localIps.Add(ua.Address);
                            if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip4.Length == 0)
                                ip4 = ua.Address.ToString();
                            else if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                                     && !ua.Address.IsIPv6LinkLocal && ip6.Length == 0)
                                ip6 = ua.Address.ToString();
                        }

                        bool hasGw = false;
                        foreach (var gw in props.GatewayAddresses)
                            if (gw.Address != null && !gw.Address.Equals(IPAddress.Any) && !gw.Address.Equals(IPAddress.IPv6Any)) { hasGw = true; break; }

                        string speed = n.Speed > 0 ? string.Format("{0:0} Mbps", n.Speed / 1000000.0) : "-";
                        var allIps = new List<string>();
                        foreach (var ua in props.UnicastAddresses) allIps.Add(ua.Address.ToString().Split('%')[0]);
                        string state = !hw ? Loc.T("Sanal") : hasGw ? Loc.T("İnternet bağlantısı") : Loc.T("Yerel / boşta");
                        // Adaptör, Alınan, Gönderilen, Tür, Durum, Hız, IPv4, adresler (gizli, 7. sıra)
                        // 8. sıra: asıl kart mı (fiziksel ya da internete çıkan); sanal / boşta olanlar varsayılan gizli
                        adapters.Add(new[] { n.Name, Fmt.NetRate(rxr), Fmt.NetRate(txr), n.NetworkInterfaceType.ToString(), state, speed,
                            ip4.Length > 0 ? ip4 : "-", string.Join(";", allIps), hw || hasGw ? "1" : "0" });

                        if ((hasGw && hw && !primaryDone) || snap.NetName == "-")
                        {
                            snap.NetName = n.Name;
                            snap.NetIp4 = ip4.Length > 0 ? ip4 : "-";
                            snap.NetIp6 = ip6.Length > 0 ? ip6 : "-";
                            snap.NetSpeed = speed;
                            snap.NetType = n.NetworkInterfaceType.ToString();
                            string mac = n.GetPhysicalAddress().ToString();
                            snap.NetMac = mac.Length == 12
                                ? string.Join("-", Enumerable.Range(0, 6).Select(i => mac.Substring(i * 2, 2)))
                                : "-";
                            if (hasGw && hw) primaryDone = true;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            if (!anyHw) { rxTotal = rxAll; txTotal = txAll; }      // yalnızca sanal kart varsa (ör. sanal makine içinde)
            NetMon.SetLocalIps(localIps);
            snap.Adapters = adapters.OrderByDescending(a => a[8]).ToList();     // asıl kartlar önce (sıra korunur)
            snap.RxBps = rxTotal;
            snap.TxBps = txTotal;

            // Bellek bileşimi ve disk yanıt süresi yalnızca ilgili ayrıntı sayfası açıkken okunur
            string detK = detailKind;
            if (detK == "ram")
            {
                try { MemPdh.Read(out snap.MemModGb, out snap.MemStbGb, out snap.MemFreeGb); } catch { }
            }
            else if (detK == "disk")
            {
                try { snap.DiskLatMs = DiskLatency.Ms(); } catch { }
            }

            // Sürücüler (yalnızca disk ayrıntısı açıkken). Boyut bilgisi birkaç saniyede bir, I/O hızı her ölçümde okunur.
            if (needDrives) snap.Drives = DriveRows(dio, t0);

            snap.Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
            return snap;
        }

        // Sürücü tablosu satırları: Sürücü, Okuma, Yazma, Doluluk, Boş, Toplam, Ad, Tür, Biçim
        // (dar tabloda sağdan sola gizlenir: okuma / yazma ve doluluk en son kaybolur)
        List<string[]> DriveRows(Dictionary<string, double[]> io, DateTime t0)
        {
            var cache = drivesCache;
            if (cache == null || (t0 - drivesAt).TotalSeconds >= 3)
            {
                var stat = new List<string[]>();
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady) continue;
                        if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                        double total = d.TotalSize, free = d.TotalFreeSpace;
                        stat.Add(new[]
                        {
                            d.Name, string.IsNullOrWhiteSpace(d.VolumeLabel) ? "-" : d.VolumeLabel,
                            string.Format("%{0:0}", total <= 0 ? 0 : (total - free) * 100.0 / total),
                            Fmt.Bytes(free), Fmt.Bytes(total),
                            Loc.T(d.DriveType == DriveType.Fixed ? "Sabit" : "Çıkarılabilir"), d.DriveFormat
                        });
                    }
                    catch { }
                }
                cache = stat;
                drivesCache = stat;
                drivesAt = t0;
            }
            var rows = new List<string[]>(cache.Count);
            foreach (var dc in cache)
            {
                double[] dv = null;
                if (io != null) io.TryGetValue(dc[0].TrimEnd('\\'), out dv);
                double dr = dv == null ? 0 : dv[0], dw = dv == null ? 0 : dv[1];
                rows.Add(new[] { dc[0], Fmt.Rate(dr), Fmt.Rate(dw), dc[2], dc[3], dc[4], dc[1], dc[5], dc[6] });
            }
            return rows;
        }

        // Arayüz iş parçacığında çalışır
        void Apply(Snapshot s)
        {
            // Seçili satır şu an ekrandaysa, yeniden sıralamadan sonra da ekranda tutulur.
            // Kullanıcı listeyi başka yere kaydırdıysa zorla geri götürülmez.
            bool follow = AppSettings.Follow && page == "proc" && SelRowInView();
            followY = follow ? SelRowTop() : double.NaN;          // seçili satırın ekrandaki yeri (sıralamadan önce)
            bool structural = false;
            var sl0 = slow;
            var seen = new HashSet<int>();
            List<ProcessItem> newItems = null;
            foreach (var x in s.Samples)
            {
                seen.Add(x.Pid);
                ProcessItem it;
                if (!map.TryGetValue(x.Pid, out it))
                {
                    it = new ProcessItem
                    {
                        Pid = x.Pid, Name = x.Name, Path = x.Path, ParentPid = x.ParentPid,
                        Created = x.Created, Icon = x.Icon, User = x.User
                    };
                    ProcessItem pp;
                    if (x.ParentPid != 0 && map.TryGetValue(x.ParentPid, out pp)) it.ParentName = pp.Name;
                    map[x.Pid] = it;
                    items.Add(it);
                    structural = true;
                    if (rules.Count > 0) (newItems ?? (newItems = new List<ProcessItem>())).Add(it);
                }
                // Ağaçta grup satırlarının CPU/bellek/disk/ağ/GPU değerleri AggregateGroups'ta (toplam) yazılır;
                // burada önce kendi değeri yazılsaydı her saniye iki kez değişip sıralamayı oynatırdı.
                bool grp = ProcessItem.TreeMode && it.ChildCount > 0;
                if (!grp) { it.Cpu = Math.Round(x.Cpu, 1); it.MemMb = Math.Round(x.MemMb, 1); }
                if (!grp) it.MemPct = s.MemTotalGb > 0 ? Math.Round(x.MemMb / (s.MemTotalGb * 1024.0) * 100.0, 1) : 0;
                it.PrivMb = Math.Round(x.PrivMb, 1);
                it.PeakMb = Math.Round(x.PeakMb, 1);
                if (!grp) it.IoMbs = Math.Round(x.IoBps / 1048576.0, 2);
                it.ReadMbs = Math.Round(x.ReadBps / 1048576.0, 2);
                it.WriteMbs = Math.Round(x.WriteBps / 1048576.0, 2);
                it.CpuSec = Math.Round(x.CpuSec, 1);
                it.Threads = x.Threads;
                it.Handles = x.Handles;
                it.Session = x.Session;
                it.Priority = Loc.T(x.Priority);
                it.Eco = x.Eco;
                if (!grp) { it.NetSent = x.NetSent; it.NetRecv = x.NetRecv; }
                it.NetTotSent = x.NetTotSent;
                it.NetTotRecv = x.NetTotRecv;
                double g;
                if (!grp) it.Gpu = sl0.GpuByPid.TryGetValue(x.Pid, out g) ? Math.Round(g, 1) : 0;
                double gm;
                it.GpuMemMb = sl0.GpuMemByPid.TryGetValue(x.Pid, out gm) ? Math.Round(gm, 0) : 0;
                string ge;
                it.GpuEngine = sl0.GpuEngByPid.TryGetValue(x.Pid, out ge) ? ge : "";
                // Pencere sonradan açılınca (ör. yüklenen oyun) uygulama kendi grubuna taşınsın
                if (ProcessItem.TreeMode && !string.IsNullOrEmpty(it.TypeKey) && it.TypeKey != x.Type && (it.TypeKey == "app" || x.Type == "app")) treeDirty = true;
                it.TypeKey = x.Type;
                if (string.IsNullOrEmpty(it.Path) && !string.IsNullOrEmpty(x.Path))
                {
                    it.Path = x.Path;
                    if (ProcessItem.TreeMode && it.ParentPid != 0) treeDirty = true;     // grup kararı artık yola göre verilebilir
                }
                it.Type = Loc.T(x.Type == "app" ? "Uygulama" : x.Type == "win" ? "Windows işlemi" : "Arka plan işlemi");
                it.WinTitle = x.WinTitle;
                it.Hwnd = x.Hwnd;
                if (string.IsNullOrEmpty(it.Arch)) it.Arch = x.Arch;
                if (string.IsNullOrEmpty(it.Desc)) { it.Desc = x.Desc; it.Company = x.Company; it.Version = x.Version; }
                if (it.Icon == null || (x.Icon != null && !ReferenceEquals(it.Icon, x.Icon))) it.Icon = x.Icon;
                it.Status = Loc.T(suspended.Contains(x.Pid) ? "Askıda" : (x.Eco ? "Verimlilik modu" : "Çalışıyor"));
            }
            List<int> gonePids = null;
            foreach (var pid in map.Keys)
                if (!seen.Contains(pid)) (gonePids ?? (gonePids = new List<int>())).Add(pid);
            if (gonePids != null)
            {
                foreach (var pid in gonePids)
                {
                    items.Remove(map[pid]);
                    map.Remove(pid);
                    suspended.Remove(pid);
                }
                NetMon.Forget(gonePids);            // kapanan işlemlerin ağ sayaçları bellekte birikmesin (tek geçişte)
                structural = true;
            }

            foreach (var it in items)
            {
                ProcessItem pp;
                if (it.ParentPid != 0 && map.TryGetValue(it.ParentPid, out pp) && it.ParentName != pp.Name) it.ParentName = pp.Name;
            }

            if (TreeChk.IsChecked == true)
            {
                AggregateGroups(s, sl0);               // kapalı grup satırı tüm alt işlemlerin toplamını gösterir
                // Sıralama bekletilirken ağaç yalnızca işlem açılıp kapandığında, var olan sıra korunarak kurulur
                if (structural || treeDirty || (treeSortPath != "Name" && !orderFrozen))
                {
                    RebuildTree(orderFrozen && !treeDirty);
                    treeDirty = false;
                    UpdateTreeVisibility();             // canlı süzgeç: tüm liste yenilenmez, titreme olmaz
                    if (structural) AggregateGroups(s, sl0);
                }
            }

            // Güç kullanımı ve eğilimi (grup satırlarında grubun toplamından)
            double pdt = AppSettings.Interval / 1000.0;
            foreach (var it in items) it.UpdatePower(pdt);

            // Uygulama kuralları: yeni açılan işlemlere kayıtlı öncelik / verimlilik modu uygulanır
            if (newItems != null) ApplyRules(newItems);

            AccumulateHist(s);
            if (page == "hist") SyncHist();
            if (page == "users") SyncUsers(s);

            // Grafikler
            var h = hw;
            var sl = slow;
            CpuChart.Push(s.Cpu);
            if (AppSettings.ShowKernel) CpuChart.Push2(s.CpuKernel);
            RamChart.Push(s.MemPct);
            DiskChart.Push(s.DiskRBps / 1048576.0);
            DiskChart.Push2(s.DiskWBps / 1048576.0);
            UpdateDiskCards(s);
            NetChart.Push(s.RxBps / 1024.0);
            NetChart.Push2(s.TxBps / 1024.0);
            double gpuNow = lastGpuVal;
            if (sl.GpuPct >= 0) { gpuNow = sl.GpuPct; lastGpuVal = gpuNow; gpuKnown = true; }
            if (gpuKnown) GpuChart.Push(gpuNow);

            if (s.CoreCpu != null)
            {
                // Grafikler her zaman beslenir (görünmezken çizilmez, maliyeti yok denecek kadar az)
                bool cardOn = showCores && page == "perf";
                bool detOn = detailKind == "cpu" && detAllCores;
                for (int i = 0; i < cores && i < s.CoreCpu.Length; i++)
                {
                    double v = s.CoreCpu[i];
                    cardCoreCharts[i].Push(v);
                    if (detCoreCharts != null) detCoreCharts[i].Push(v);
                    if (cardOn) SetCorePct(cardCoreLabels[i], v);
                    if (detOn) SetCorePct(detCoreLabels[i], v);
                }
            }

            // Performans kartları
            // 4.0: sayılar doğrudan yazılır. 3.23'teki sayı geçiş efekti değeri her saniye ara rakamlardan geçirerek
            // "sayıyor" gibi gösteriyordu (hata gibi görünüyordu); kaldırıldı.
            CpuText.Text = string.Format("%{0:0}", s.Cpu);
            if (page == "perf") UpdateTemps();      // rozetler yalnızca Performans sayfasında görünür
            var cpuParts = new List<string>();
            if (s.CpuMhz > 0) cpuParts.Add(string.Format("{0:0.00} GHz", s.CpuMhz / 1000.0));
            if (h != null && h.Cores > 0) cpuParts.Add(string.Format(Loc.T("{0} çekirdek, {1} mantıksal"), h.Cores, h.Logical));
            else cpuParts.Add(cores + Loc.T(" mantıksal işlemci"));
            CpuSub.Text = string.Join("   •   ", cpuParts);

            double ramUsed = s.MemUsedGb, ramTot = s.MemTotalGb;
            RamText.Text = string.Format("%{0:0}   ({1:0.0} / {2:0.0} GB)", s.MemPct, ramUsed, ramTot);
            var ramParts = new List<string>();
            if (h != null)
            {
                if (h.RamType != "-") ramParts.Add(h.RamType);
                if (h.RamSpeed != "-") ramParts.Add(h.RamSpeed);
                if (h.RamSlots != "-") ramParts.Add(h.RamSlots + Loc.T(" yuva"));
            }
            RamSub.Text = string.Join("   •   ", ramParts);

            if (gpuKnown) GpuText.Text = string.Format("%{0:0}", gpuNow);
            else GpuText.Text = "…";
            var gpuParts = new List<string>();
            if (h != null && h.GpuName != "-") gpuParts.Add(h.GpuName);
            if (sl.GpuMemUsedGb >= 0) gpuParts.Add(string.Format(Loc.T("{0:0.0} GB bellek kullanımda"), sl.GpuMemUsedGb));
            GpuSub.Text = string.Join("   •   ", gpuParts);

            DiskText.Text = Fmt.Rate(s.DiskRBps);
            DiskWText.Text = Fmt.Rate(s.DiskWBps);
            var diskParts = new List<string>();
            if (sl.DiskActive >= 0) diskParts.Add(string.Format(Loc.T("Etkin süre %{0:0}"), sl.DiskActive));
            diskParts.Add(Loc.T("İşlemlerin G/Ç'si ") + Fmt.Rate(s.IoBps));
            if (s.Disks != null && s.Disks.Count >= 2) diskParts.Insert(0, string.Format(Loc.T("{0} disk"), s.Disks.Count));   // ayrıntıda her disk ayrı
            DiskSub.Text = string.Join("   •   ", diskParts);

            NetText.Text = Fmt.NetRate(s.RxBps);
            NetUpText.Text = Fmt.NetRate(s.TxBps);
            NetSub.Text = s.NetName == "-" ? Loc.T("Bağlantı yok") : s.NetName + "   •   " + s.NetIp4;

            SysText.Text = Fmt.Uptime(s.Uptime);
            var sys = new StringBuilder();
            sys.Append(string.Format(Loc.T("İşlem: {0}   •   İş parçacığı: {1}") + "\n", s.Samples.Count, s.Threads));
            sys.Append(string.Format("Handles: {0:N0}\n", s.Handles));
            if (s.BatteryPct >= 0) sys.Append(string.Format(Loc.T("Pil: %{0}{1}") + "\n", s.BatteryPct, Loc.T(s.OnAc ? " (şarjda / prizde)" : " (pilde)")));
            if (sl.TempC > 0) sys.Append(string.Format(Loc.T("Termal bölge (ACPI): {0:0} °C") + "\n", sl.TempC));
            if (sl.GpuTempC > 0) sys.Append(string.Format(Loc.T("GPU sıcaklığı: {0:0} °C") + "\n", sl.GpuTempC));
            if (h != null && !string.IsNullOrEmpty(h.PcModel)) sys.Append(h.PcModel + "\n");
            if (h != null && !string.IsNullOrEmpty(h.OsName)) sys.Append(h.OsName);
            SysSub.Text = sys.ToString().TrimEnd();

            // İşlemler sayfası kutucukları
            ChipCpu.Text = string.Format("%{0:0}", s.Cpu);
            ChipRam.Text = string.Format("%{0:0}", s.MemPct);
            ChipDisk.Text = Loc.T("Okuma") + "  " + Fmt.Rate(s.DiskRBps) + "\n" + Loc.T("Yazma") + "  " + Fmt.Rate(s.DiskWBps);
            ChipGpu.Text = gpuKnown ? string.Format("%{0:0}", gpuNow) : "…";
            ChipNet.Text = "↓ " + Fmt.NetRate(s.RxBps) + "\n↑ " + Fmt.NetRate(s.TxBps);
            ChipProc.Text = s.Samples.Count.ToString();

            Sample topCpu = null, topMem = null;
            foreach (var a in s.Samples)
            {
                if (topCpu == null || a.Cpu > topCpu.Cpu) topCpu = a;
                if (topMem == null || a.MemMb > topMem.MemMb) topMem = a;
            }
            if (topCpu != null && topMem != null)
                TopText.Text = string.Format(Loc.T("En çok CPU: {0} (%{1:0.0})      En çok RAM: {2} ({3:0} MB)      •  Ayrıntı için karta tıkla, seçenekler için sağ tıkla"),
                    topCpu.Name, topCpu.Cpu, topMem.Name, topMem.MemMb);

            if (DateTime.UtcNow > findMsgUntil)
                StatusText.Text = string.Format(Loc.T("Yenileme: {0:0.#} sn   •   Ölçüm süresi: {1} ms   •   Açık kalma süresi: {2}"),
                    AppSettings.Interval / 1000.0, lastMs, Fmt.Uptime(s.Uptime));

            if (page == "proc")
            {
                UpdateSelBar();
                UpdateProcCount();
                Dispatcher.BeginInvoke(new Action(FollowSelected), DispatcherPriority.Background);
            }

            // Bellek bakımı: birkaç dakikada bir büyük nesne yığını sıkıştırılır (parçalanıp şişmesin)
            if ((DateTime.UtcNow - gcAt).TotalMinutes >= 3)
            {
                gcAt = DateTime.UtcNow;
                TrimMemory(false);
            }

            // Uygulama geçmişi beş dakikada bir diske yazılır (program beklenmedik kapanırsa kaybolmasın)
            if ((DateTime.UtcNow - histSavedAt).TotalMinutes >= 5)
            {
                histSavedAt = DateTime.UtcNow;
                try { SaveHistFile(); } catch { }
            }

            if (detailKind != null && PageDetail.Visibility == Visibility.Visible)
                UpdateDetail(s, true);
        }

        // ======================= İŞLEM AĞACI =======================
        // Başka uygulamaları başlatan "kabuk / sistem" işlemleri. Görev Yöneticisi'ndeki gibi bunların başlattığı
        // uygulamalar altlarına eklenmez; her uygulama yalnızca KENDİ alt işlemleriyle ayrı bir grup olur.
        // (Eski hata: Masaüstünden açılan her program — Steam, Spotify, Visual Studio… — explorer'ın altına diziliyordu.)
        static readonly HashSet<string> launchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "System", "Registry", "Idle", "Secure System", "smss", "csrss", "wininit", "winlogon", "services",
            "svchost", "lsass", "userinit", "sihost", "taskhostw", "taskeng", "dwm", "fontdrvhost", "RuntimeBroker",
            "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "ApplicationFrameHost",
            "dllhost", "WmiPrvSE", "ctfmon", "TextInputHost", "LockApp", "spoolsv", "SearchIndexer", "MsMpEng",
            "SecurityHealthService", "WUDFHost", "audiodg", "smartscreen", "Widgets", "WidgetService"
        };

        // 3.21.2: "Her uygulama ayrı" kuralı. Eskiden bir işlemin başlattığı HER işlem onun altına giriyordu:
        // Visual Studio'dan açılan Chrome, Steam'den açılan oyun, terminalden açılan program başka bir uygulamanın
        // grubunda görünüyordu. Artık alt işlem üst işlemin altına yalnızca AYNI UYGULAMANIN parçasıysa girer:
        //  - aynı program (chrome altında chrome), ya da bilinen yardımcı (konsol penceresi, çökme raporlayıcı, WebView2);
        //  - kendi penceresi olan farklı bir program her zaman AYRI uygulamadır;
        //  - penceresi olmayan farklı program, yalnızca aynı kurulum klasöründense (ör. Visual Studio içindeki MSBuild,
        //    ServiceHub) gruba girer. Windows klasöründeki programlar yalnızca kendisiyle eşleşir (cmd altında powershell olmaz).
        static readonly HashSet<string> appHelpers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "conhost", "OpenConsole", "WerFault", "WerFaultSecure", "crashpad_handler", "msedgewebview2",
            "CefSharp.BrowserSubprocess", "QtWebEngineProcess", "UnityCrashHandler64", "UnityCrashHandler32"
        };

        static bool SameApp(ProcessItem par, ProcessItem it)
        {
            if (string.Equals(par.Name, it.Name, StringComparison.OrdinalIgnoreCase)) return true;
            if (appHelpers.Contains(it.Name)) return true;
            if (it.TypeKey == "app") return false;                 // kendi penceresi var: ayrı uygulama
            string a = AppRoot(par.Path), b = AppRoot(it.Path);
            if (a == null || b == null) return true;               // yol okunamadı: eski davranış
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // Programın "kurulum kökü": Program Files\Üretici, AppData\Local\Programs\Uygulama, oyun kitaplığında oyunun klasörü…
        static readonly Dictionary<string, string> appRootCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string[] appBases;
        static string winDir;

        static string AppRoot(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string r;
            if (appRootCache.TryGetValue(path, out r)) return r;
            r = AppRootCore(path.Replace('/', '\\'));
            if (appRootCache.Count > 4000) appRootCache.Clear();
            appRootCache[path] = r;
            return r;
        }

        static string AppRootCore(string p)
        {
            string dir;
            try { dir = System.IO.Path.GetDirectoryName(p); } catch { return null; }
            if (string.IsNullOrEmpty(dir)) return null;
            // Oyun kitaplıkları: her oyun kendi klasörüdür (Steam / Epic'in altına girmez)
            foreach (var lib in new[] { @"\steamapps\common\", @"\Epic Games\", @"\GOG Galaxy\Games\", @"\XboxGames\" })
            {
                int k = p.IndexOf(lib, StringComparison.OrdinalIgnoreCase);
                if (k >= 0)
                {
                    int e = p.IndexOf('\\', k + lib.Length);
                    return e > 0 ? p.Substring(0, e) : dir;
                }
            }
            if (appBases == null)
            {
                Func<Environment.SpecialFolder, string> f = sf => { try { return Environment.GetFolderPath(sf).TrimEnd('\\'); } catch { return ""; } };
                string la = f(Environment.SpecialFolder.LocalApplicationData);
                winDir = f(Environment.SpecialFolder.Windows);
                appBases = new[]
                {
                    la.Length > 0 ? la + @"\Programs" : "", la, f(Environment.SpecialFolder.ApplicationData),
                    f(Environment.SpecialFolder.ProgramFiles), f(Environment.SpecialFolder.ProgramFilesX86),
                    f(Environment.SpecialFolder.CommonApplicationData)
                }.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Length).ToArray();
            }
            if (!string.IsNullOrEmpty(winDir) && p.StartsWith(winDir + @"\", StringComparison.OrdinalIgnoreCase)) return p;   // yalnızca kendisi
            foreach (var bs in appBases)
            {
                if (!p.StartsWith(bs + @"\", StringComparison.OrdinalIgnoreCase)) continue;
                int e = p.IndexOf('\\', bs.Length + 1);
                if (e < 0) return dir;
                string first = p.Substring(bs.Length + 1, e - bs.Length - 1);
                // Ortak klasörlerde bir alt düzey daha alınır (WindowsApps\Paket, Common Files\Üretici, Microsoft\Teams)
                if (first.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase) || first.Equals("Common Files", StringComparison.OrdinalIgnoreCase)
                    || first.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) || first.Equals("Packages", StringComparison.OrdinalIgnoreCase))
                {
                    int e2 = p.IndexOf('\\', e + 1);
                    return e2 > 0 ? p.Substring(0, e2) : dir;
                }
                return p.Substring(0, e);
            }
            // Diğer sürücü / klasörler: sürücü + iki klasör düzeyi (D:\Oyunlar\X)
            int s1 = p.IndexOf('\\', 3);
            if (s1 < 0) return dir;
            int s2 = p.IndexOf('\\', s1 + 1);
            return s2 > 0 ? p.Substring(0, s2) : dir;
        }

        void RebuildTree(bool keepOrder = false)
        {
            treeKeepOrder = keepOrder;
            var children = new Dictionary<int, List<ProcessItem>>();
            var roots = new List<ProcessItem>();
            foreach (var it in items)
            {
                ProcessItem par;
                if (it.ParentPid != 0 && it.ParentPid != it.Pid && map.TryGetValue(it.ParentPid, out par) && par.Created <= it.Created
                    && !launchers.Contains(par.Name) && SameApp(par, it))
                {
                    List<ProcessItem> list;
                    if (!children.TryGetValue(par.Pid, out list)) { list = new List<ProcessItem>(); children[par.Pid] = list; }
                    list.Add(it);
                }
                else roots.Add(it);
            }

            // Ölçüye göre sıralarken her grup, KENDİ + TÜM ALT İŞLEMLERİNİN toplamıyla sıralanır (Görev Yöneticisi gibi).
            // Eski hata: açık grup yalnızca kendi değeriyle sıralanıyordu; 2 GB'lık alt işlemi olan "System" en alta düşüyordu.
            subtotal = null;
            var own = OwnMetric(treeSortPath);
            if (own != null)
            {
                subtotal = new Dictionary<ProcessItem, double>();
                var busy = new HashSet<ProcessItem>();
                Func<ProcessItem, double> sum = null;
                sum = n =>
                {
                    double v;
                    if (subtotal.TryGetValue(n, out v)) return v;
                    if (!busy.Add(n)) return 0;                 // döngü koruması
                    v = own(n);
                    List<ProcessItem> cl;
                    if (children.TryGetValue(n.Pid, out cl)) foreach (var c in cl) v += sum(c);
                    subtotal[n] = v;
                    return v;
                };
                foreach (var it in items) sum(it);
            }
            if (keepOrder) subtotal = null;               // sıra korunurken ölçüye göre sıralanmaz

            int order = 0;
            bool modeChanged = !ProcessItem.TreeMode;
            ProcessItem.TreeMode = true;
            var done = new HashSet<ProcessItem>();
            foreach (var it in items) it.TreeParent = null;
            Action<ProcessItem, int, bool, ProcessItem> visit = null;
            visit = (node, depth, last, tpar) =>
            {
                if (!done.Add(node)) return;          // döngüye karşı koruma (PID yeniden kullanımı)
                node.Placed = true;
                node.TreeParent = tpar;
                node.PendingOrder = order++;          // görünür olunca TreeOrder'a yazılır (UpdateTreeVisibility)
                node.Depth = depth;
                node.IsLast = last;
                List<ProcessItem> ch;
                if (children.TryGetValue(node.Pid, out ch))
                {
                    node.ChildCount = ch.Count;
                    // Gruplar Görev Yöneticisi'ndeki gibi kapalı başlar (her uygulama tek satır, oku tıklayınca açılır)
                    if (!node.ExpandInit)
                    {
                        node.ExpandInit = true;
                        node.IsExpanded = false;
                    }
                    var sorted = SortSiblings(ch);
                    for (int i = 0; i < sorted.Count; i++) visit(sorted[i], depth + 1, i == sorted.Count - 1, node);
                }
                else node.ChildCount = 0;
            };
            foreach (var r in SortSiblings(roots)) visit(r, 0, true, null);
            // Hiçbir köke bağlanamayanlar (ör. birbirini üst gösteren kayıtlar) kök olarak eklenir
            foreach (var it in items.Where(q => !done.Contains(q)).OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase).ToList())
                visit(it, 0, true, null);
            if (modeChanged) foreach (var it in items) it.RaiseTree();
        }

        void ToggleGroup(ProcessItem pi, bool open)
        {
            if (pi.ChildCount == 0 || pi.IsExpanded == open) return;
            pi.IsExpanded = open;
            UpdateTreeVisibility();
            if (lastSnap != null) AggregateGroups(lastSnap, slow);
            UpdateProcCount();
        }

        void TreeAll_Click(object sender, RoutedEventArgs e)
        {
            if (TreeChk.IsChecked != true) return;
            bool open = (string)((FrameworkElement)sender).Tag == "open";
            foreach (var it in items) if (it.ChildCount > 0) it.IsExpanded = open;
            UpdateTreeVisibility();
            if (lastSnap != null) AggregateGroups(lastSnap, slow);
            UpdateProcCount();
        }

        void ResetTree()
        {
            ProcessItem.TreeMode = false;
            foreach (var it in items) { it.Depth = 0; it.ChildCount = 0; it.IsLast = false; it.TreeParent = null; it.RaiseTree(); }
            UpdateTreeVisibility();
            // Grup toplamları bırakılır, her satır hemen kendi değerine döner (bir sonraki yenilemeyi beklemeden)
            var snap = lastSnap;
            if (snap == null) return;
            var sl = slow;
            foreach (var x in snap.Samples)
            {
                ProcessItem it;
                if (!map.TryGetValue(x.Pid, out it)) continue;
                double g;
                it.Cpu = Math.Round(x.Cpu, 1); it.MemMb = Math.Round(x.MemMb, 1);
                it.IoMbs = Math.Round(x.IoBps / 1048576.0, 2); it.NetSent = x.NetSent; it.NetRecv = x.NetRecv;
                it.Gpu = sl != null && sl.GpuByPid.TryGetValue(x.Pid, out g) ? Math.Round(g, 1) : 0;
            }
        }

        // Daraltılmış grupların alt işlemleri gizlenir (canlı süzgeç TreeHidden'ı izler)
        // 3.21.4 hata düzeltmesi: "Tümünü daralt" sonrası Bellek / CPU gibi her saniye değişen bir sütuna göre
        // sıralayınca ağaç her saniye yeniden kuruluyor, gizli (daraltılmış gruptaki) satırların sıra anahtarı da
        // değişiyordu. WPF'nin canlı süzme + canlı sıralama birlikteyken, süzgeçte gizli bir öğenin sıralama anahtarı
        // değişince onu listeye geri eklemesi yüzünden tüm gruplar "açılıyor", sonraki sıralama değişikliklerinde
        // liste bozuluyordu. Artık gizli satırın anahtarına dokunulmaz; satır önce görünür yapılır, sonra anahtarı
        // güncellenir. Ek güvenlik: liste beklenen satır sayısını göstermiyorsa bir kez baştan süzülür.
        void UpdateTreeVisibility()
        {
            bool on = ProcessItem.TreeMode;
            foreach (var it in items)
            {
                bool h = on && HiddenInTree(it);
                if (h) { it.TreeHidden = true; continue; }          // gizliyken sıra anahtarı değişmez
                it.TreeHidden = false;
                if (on && it.TreeOrder != it.PendingOrder) it.TreeOrder = it.PendingOrder;
            }
            if (!on) foreach (var it in items) it.GroupCount = 0;
            UpdateTreeLayout();
            CheckProcView();

            // Seçili işlem kapanan bir grubun içinde kaldıysa, seçim görünen grup satırına taşınır
            var sel = Sel;
            if (on && sel != null && sel.TreeHidden)
            {
                ProcessItem rep = GroupTop(sel);
                if (rep != null) Dispatcher.BeginInvoke(new Action(() => { ProcGrid.SelectedItem = rep; UpdateSelJump(); }), DispatcherPriority.Background);   // liste zorla kaydırılmaz
            }
        }

        // Grup satırı (alt işlemi olan her satır) açık da kapalı da olsa KENDİSİ + TÜM ALT İŞLEMLERİNİN toplamını gösterir.
        // Eski davranış: grup açılınca yalnızca kendi değerine düşüyordu (Explorer 3,6 GB → 184 MB), kafa karıştırıyordu.
        // Rozetteki sayı da tüm alt işlemlerin sayısıdır. Sıralama da aynı toplamlarla yapılır (RebuildTree).
        // Her saniye yeniden ayrılmasın diye tekrar kullanılan tablolar (bellek ve çöp toplama yükü azalır)
        readonly Dictionary<int, Sample> aggByPid = new Dictionary<int, Sample>(512);
        readonly Dictionary<ProcessItem, double[]> aggAcc = new Dictionary<ProcessItem, double[]>(128);
        readonly Stack<double[]> aggPool = new Stack<double[]>();

        void AggregateGroups(Snapshot s, SlowData sl)
        {
            if (!ProcessItem.TreeMode) return;
            var byPid = aggByPid;
            byPid.Clear();
            foreach (var x in s.Samples) byPid[x.Pid] = x;
            var acc = aggAcc;
            foreach (var arr in acc.Values) aggPool.Push(arr);
            acc.Clear();
            foreach (var it in items)
            {
                if (it.TreeParent == null) continue;
                Sample x;
                if (!byPid.TryGetValue(it.Pid, out x)) continue;
                double g;
                sl.GpuByPid.TryGetValue(x.Pid, out g);
                int d = 0;
                for (var p = it.TreeParent; p != null && d < 64; p = p.TreeParent, d++)
                {
                    double[] a;
                    if (!acc.TryGetValue(p, out a))
                    {
                        a = aggPool.Count > 0 ? aggPool.Pop() : new double[7];
                        Array.Clear(a, 0, 7);
                        acc[p] = a;
                    }
                    a[0] += x.Cpu; a[1] += x.MemMb; a[2] += x.IoBps; a[3] += x.NetSent; a[4] += x.NetRecv; a[5] += g; a[6] += 1;
                }
            }
            foreach (var it in items)
            {
                double[] a;
                Sample own;
                if (!byPid.TryGetValue(it.Pid, out own)) continue;
                if (!acc.TryGetValue(it, out a))
                {
                    if (it.GroupCount != 0)
                    {
                        // Artık grup değil: kendi değerlerine dön
                        it.GroupCount = 0;
                        double g0;
                        it.Cpu = Math.Round(own.Cpu, 1); it.MemMb = Math.Round(own.MemMb, 1);
                        it.IoMbs = Math.Round(own.IoBps / 1048576.0, 2); it.NetSent = own.NetSent; it.NetRecv = own.NetRecv;
                        it.Gpu = sl.GpuByPid.TryGetValue(own.Pid, out g0) ? Math.Round(g0, 1) : 0;
                    }
                    continue;
                }
                double g;
                sl.GpuByPid.TryGetValue(it.Pid, out g);
                it.Cpu = Math.Round(Math.Min(100, own.Cpu + a[0]), 1);
                it.MemMb = Math.Round(own.MemMb + a[1], 1);
                it.MemPct = s.MemTotalGb > 0 ? Math.Round(it.MemMb / (s.MemTotalGb * 1024.0) * 100.0, 1) : 0;
                it.IoMbs = Math.Round((own.IoBps + a[2]) / 1048576.0, 2);
                it.NetSent = own.NetSent + a[3];
                it.NetRecv = own.NetRecv + a[4];
                it.Gpu = Math.Round(Math.Min(100, g + a[5]), 1);
                it.GroupCount = (int)a[6];
            }
        }

        void Tree_Changed(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            if (TreeChk.IsChecked == true)
            {
                treeSortPath = "Name";
                treeSortDir = ListSortDirection.Ascending;
                RebuildTree();
                UpdateTreeVisibility();
                if (lastSnap != null) AggregateGroups(lastSnap, slow);
                SortBy("TreeOrder", ListSortDirection.Ascending);
            }
            else
            {
                ResetTree();
                treeSortPath = "Name";
                treeSortDir = ListSortDirection.Ascending;
                SortBy("Name", ListSortDirection.Ascending);
            }
            RestoreSort();                          // ağaç açılıp kapansa da kullanıcının sıralaması korunur
            UpdateProcCount();
        }

        // ======================= İŞLEMLER SAYFASI =======================
        // İşlem ya da üst işlemlerinden biri seçili türe uyuyor mu?
        bool PassType(ProcessItem it)
        {
            if (typeFilter == "all") return true;
            int g = 0;
            for (var p = it; p != null && g < 64; p = p.TreeParent, g++)
                if (p.TypeKey == typeFilter) return true;
            return false;
        }

        // Görünen (türü uyan) ve kapalı bir üst grup varsa satır gizlenir.
        // Süzgeçte görünmeyen kapalı bir üst işlem, altındakileri gizlememeli (eski hata: Chrome açılmıyordu).
        bool HiddenInTree(ProcessItem it)
        {
            int g = 0;
            for (var p = it.TreeParent; p != null && g < 64; p = p.TreeParent, g++)
                if (!p.IsExpanded && PassType(p)) return true;
            return false;
        }

        // Görünen satırlara göre girinti, bağlantı çizgileri ve "son kardeş" bilgisi hesaplanır.
        // Süzgeçte görünmeyen üst işlemler atlanır; arama yapılırken liste düz gösterilir.
        void UpdateTreeLayout()
        {
            bool on = ProcessItem.TreeMode;
            bool search = SearchBox != null && !string.IsNullOrWhiteSpace(SearchBox.Text);
            if (!on || search)
            {
                foreach (var it in items) it.SetVisual(0, false, null);
                return;
            }
            var ordered = items.OrderBy(q => q.PendingOrder).ToList();
            var vis = new HashSet<ProcessItem>();
            foreach (var it in ordered) if (!it.TreeHidden && PassType(it)) vis.Add(it);
            var kids = new Dictionary<ProcessItem, List<ProcessItem>>();
            var roots = new List<ProcessItem>();
            foreach (var it in ordered)
            {
                if (!vis.Contains(it)) { it.SetVisual(0, false, null); continue; }
                var p = it.TreeParent;
                int g = 0;
                while (p != null && !vis.Contains(p) && g++ < 64) p = p.TreeParent;
                if (p == null) { roots.Add(it); continue; }
                List<ProcessItem> l;
                if (!kids.TryGetValue(p, out l)) { l = new List<ProcessItem>(); kids[p] = l; }
                l.Add(it);
            }
            var stack = new Stack<Tuple<ProcessItem, int, bool, bool[]>>();
            for (int i = roots.Count - 1; i >= 0; i--) stack.Push(Tuple.Create(roots[i], 0, true, new bool[0]));
            int guard = 0;
            while (stack.Count > 0 && guard++ < 100000)
            {
                var t = stack.Pop();
                var node = t.Item1;
                node.SetVisual(t.Item2, t.Item3, t.Item4);
                List<ProcessItem> ch;
                if (!kids.TryGetValue(node, out ch)) continue;
                // Çocukların dikey çizgileri: bu düğüm kök değilse ve altında kardeşi varsa çizgisi devam eder
                bool[] cg = t.Item2 == 0 ? t.Item4 : t.Item4.Concat(new[] { !t.Item3 }).ToArray();
                for (int i = ch.Count - 1; i >= 0; i--) stack.Push(Tuple.Create(ch[i], t.Item2 + 1, i == ch.Count - 1, cg));
            }
        }

        // Görünüm, süzgeçten geçmesi gereken kadar satır gösteriyor mu? (WPF'nin canlı süzme hatasına karşı güvenlik ağı)
        void CheckProcView()
        {
            if (view == null || !ProcessItem.TreeMode) return;
            try
            {
                int want = 0;
                foreach (var it in items) if (FilterProc(it)) want++;
                if (view.Count != want) view.Refresh();
            }
            catch { }
        }

        // Kapalı ve görünen en üstteki grup (toplamların gösterileceği satır)
        ProcessItem GroupTop(ProcessItem it)
        {
            ProcessItem top = null;
            int g = 0;
            for (var p = it.TreeParent; p != null && g < 64; p = p.TreeParent, g++)
                if (!p.IsExpanded && PassType(p)) top = p;
            return top;
        }

        bool FilterProc(object o)
        {
            var p = (ProcessItem)o;
            // Ağaçta, türü uyan bir işlemin alt işlemleri de görünür (ör. Uygulamalar'da Chrome'un arka plan alt işlemleri)
            if (typeFilter != "all" && p.TypeKey != typeFilter && !(ProcessItem.TreeMode && PassType(p))) return false;
            string q = SearchBox == null ? "" : SearchBox.Text;
            if (p.TreeHidden && string.IsNullOrWhiteSpace(q)) return false;
            if (string.IsNullOrWhiteSpace(q)) return true;
            q = q.Trim();
            return p.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || p.Pid.ToString().Contains(q)
                || (p.User ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (p.Path ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (p.WinTitle ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (p.Desc ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void TypeFilter_Checked(object sender, RoutedEventArgs e)
        {
            typeFilter = (string)((RadioButton)sender).Tag;
            if (view == null) return;
            UpdateTreeVisibility();             // gizlilik türe göre değişir
            if (lastSnap != null && ProcessItem.TreeMode) AggregateGroups(lastSnap, slow);
            view.Refresh();
            UpdateProcCount();
        }

        void UpdateProcCount()
        {
            if (view == null) return;
            ProcCount.Text = view.Count + " / " + items.Count + " " + Loc.T("işlem");
        }

        void Search_Changed(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (ProcessItem.TreeMode) UpdateTreeLayout();      // aramada liste düz, girintisiz
            if (view != null) view.Refresh();
            UpdateProcCount();
        }

        // Ayrıntı tablolarındaki sağ tık menüsü, işlem menüsünün komutlarını bu geçici hedefle yeniden kullanır
        ProcessItem selOverride;
        ProcessItem Sel { get { return selOverride ?? ProcGrid.SelectedItem as ProcessItem; } }

        void ProcGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(UpdateSelJump), DispatcherPriority.Background);
            var it = Sel;
            // Seçimi kaybeden satırın kendi ayrıntı ayarı temizlenir (geri dönüştürülen satırlara taşınmasın)
            foreach (var o in e.RemovedItems)
            {
                var r = o as ProcessItem;
                if (r == null || ReferenceEquals(r, it)) continue;
                var rc = ProcGrid.ItemContainerGenerator.ContainerFromItem(r) as DataGridRow;
                if (rc == null) continue;
                rc.ClearValue(DataGridRow.DetailsVisibilityProperty);
                // Kapanış animasyonu yarıda kaldıysa kutu küçük ölçekte takılı kalmasın
                var ob = FindChild<Border>(rc, q => q.Name == "dt");
                if (ob != null) ResetDetailsAnim(ob);
            }
            if (it != null)
            {
                // Başka bir işlem seçildiyse varsayılan davranışa dön; aynı işlem yeniden seçildiyse son durumu koru
                if (!ReferenceEquals(it, lastSel))
                {
                    detAnimToken++;
                    it.ShowDetails = AppSettings.AutoDetails;
                    lastSel = it;
                    if (it.ShowDetails) OpenDetails(it); else ApplyDetails(it, null);
                }
                else ApplyDetails(it, null);
                if (!it.DetLoaded) LoadProcDetails(it);
                selIdx = view.IndexOf(it);
            }
            else selIdx = -1;
            UpdateOrderFreeze();
            UpdateSelBar();
        }

        bool? lastAutoDetails;

        // Ayrıntı alanı yalnızca yeni bir işlem seçildiğinde (ya da kapalıyken yeniden açıldığında) açılarak belirir
        int detAnimPid = -1;
        int detAnimToken;
        void Details_Loaded(object sender, RoutedEventArgs e)
        {
            var b = sender as Border;
            var it = DetailsItem(b) as ProcessItem;
            if (it == null || it.Pid != detAnimPid) return;
            detAnimPid = -1;
            AnimateDetails(b, true, null);
        }

        // Ayrıntı kutusu görünür olduğu anda (ekrana çizilmeden önce) açılış animasyonu başlar. Eskiden yalnızca
        // Loaded olayına bakılıyordu; kapatılıp yeniden açılan kutuda bu olay gelmediği için animasyon oynamıyordu.
        void Details_VisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(e.NewValue is bool) || !(bool)e.NewValue) return;
            var b = sender as Border;
            var it = DetailsItem(b) as ProcessItem;
            if (it == null || it.Pid != detAnimPid) return;
            detAnimPid = -1;
            AnimateDetails(b, true, null);
        }

        // Ayrıntı kutusunun ait olduğu satırın öğesi (şablon yeni kurulurken DataContext henüz gelmemiş olabilir)
        static object DetailsItem(FrameworkElement b)
        {
            if (b == null) return null;
            var row = FindParent<DataGridRow>(b);
            return row != null && row.Item != null ? row.Item : b.DataContext;
        }

        // Ayrıntı kutusunun açılma / kapanma animasyonu (dikey olarak açılır, kapanırken katlanır)
        void AnimateDetails(Border b, bool open, Action done)
        {
            var st = b.LayoutTransform as ScaleTransform;
            if (st == null || st.IsFrozen) { st = new ScaleTransform(1, 1); b.LayoutTransform = st; }
            if (AppSettings.Anim == 0)
            {
                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                b.BeginAnimation(OpacityProperty, null);
                st.ScaleY = 1;
                b.Opacity = 1;
                if (done != null) done();
                return;
            }
            var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
            if (open)
            {
                // Temel değer de 0: animasyon saati ilk kez işlemeden çizilen karede kutu tam açık görünüp "flaş" yapmaz
                st.ScaleY = 0;
                b.Opacity = 0;
            }
            var a = open ? new DoubleAnimation(0, 1, Ms(220)) { EasingFunction = ease }
                         : new DoubleAnimation(st.ScaleY, 0, Ms(150)) { EasingFunction = ease };
            if (done != null) a.Completed += (s, e) => done();
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            b.BeginAnimation(OpacityProperty, open ? new DoubleAnimation(0, 1, Ms(300)) : new DoubleAnimation(b.Opacity, 0, Ms(130)));
        }

        // Satırdaki ayrıntı kutusu (şablondaki "dt")
        Border DetailsBorder(ProcessItem it)
        {
            var row = ProcGrid.ItemContainerGenerator.ContainerFromItem(it) as DataGridRow;
            if (row == null) return null;
            return FindChild<Border>(row, b => b.Name == "dt");
        }

        static T FindChild<T>(DependencyObject root, Func<T, bool> pred) where T : DependencyObject
        {
            if (root == null) return null;
            var q = new Queue<DependencyObject>();
            q.Enqueue(root);
            int guard = 0;
            while (q.Count > 0 && guard++ < 5000)
            {
                var d = q.Dequeue();
                var t = d as T;
                if (t != null && (pred == null || pred(t))) return t;
                int n = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(d) : 0;
                for (int i = 0; i < n; i++) q.Enqueue(VisualTreeHelper.GetChild(d, i));
            }
            return null;
        }

        // Satır kapsayıcısı oluşturulurken (kaydırma / geri dönüştürme) doğru ayrıntı durumu uygulanır
        void ProcGrid_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            e.Row.ClearValue(DataGridRow.DetailsVisibilityProperty);
            var it = e.Row.Item as ProcessItem;
            if (it != null && ReferenceEquals(it, ProcGrid.SelectedItem)) ApplyDetails(it, e.Row);
        }

        // Satırın ayrıntı görünürlüğü. Tablonun kipi hep "Collapsed"; yalnızca seçili satıra, ayrıntısı açıksa
        // yerel "Visible" değeri yazılır. (Eski hata: açmak için yerel değer siliniyordu; WPF bu durumda tablonun
        // kipine bakmadan varsayılan "kapalı"ya döndüğü için üçüncü tıkta ayrıntı bir daha açılmıyordu.)
        void ApplyDetails(ProcessItem it, DataGridRow row)
        {
            if (row == null) row = ProcGrid.ItemContainerGenerator.ContainerFromItem(it) as DataGridRow;
            if (row == null) return;
            bool show = it.ShowDetails && ReferenceEquals(it, ProcGrid.SelectedItem);
            if (show) { if (row.DetailsVisibility != Visibility.Visible) row.DetailsVisibility = Visibility.Visible; }
            else row.ClearValue(DataGridRow.DetailsVisibilityProperty);
        }

        // Ayrıntı alanı tablonun görünen genişliğine sığdırılır (sütunlar ne kadar geniş olursa olsun)
        void ProcGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double w = Math.Max(320, ProcGrid.ActualWidth - 26);
            object cur = ProcGrid.Resources["DetailsWidth"];
            if (!(cur is double) || Math.Abs((double)cur - w) > 1) ProcGrid.Resources["DetailsWidth"] = w;
        }

        // Seçili satıra TEKRAR tıklayınca ayrıntı kapanır / açılır
        void ProcGrid_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var src = e.OriginalSource as DependencyObject;
            downRow = null;
            for (var d = src; d != null && !(d is DataGridRow); d = (d is Visual || d is System.Windows.Media.Media3D.Visual3D) ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                var fe = d as FrameworkElement;
                if (fe != null && fe.Tag is string && (string)fe.Tag == "arrow")
                {
                    var pi = fe.DataContext as ProcessItem;
                    if (pi != null) ToggleGroup(pi, !pi.IsExpanded);
                    e.Handled = true;
                    return;
                }
            }
            downRow = FindParent<DataGridRow>(src);
            // Bir tıklama dizisinin ilk tıkında satır zaten seçiliyse, dizinin her tıkı ayrıntıyı aç/kapat yapar
            // (hızlı art arda tıklamalar da çalışır). Seçili olmayan satıra çift tıklamak ise ayrıntıyı açıp
            // ikinci tıkta hemen kapatmaz.
            if (e.ClickCount == 1 || !ReferenceEquals(downRow, seqRow))
            {
                seqRow = downRow;
                seqStartSelected = downRow != null && downRow.IsSelected;
            }
            downWasSelected = downRow != null && downRow.IsSelected && seqStartSelected && ReferenceEquals(downRow, seqRow)
                              && FindParent<DataGridDetailsPresenter>(src) == null;
        }

        void ProcGrid_MouseUp(object sender, MouseButtonEventArgs e)
        {
            var src = e.OriginalSource as DependencyObject;
            if (FindParent<DataGridDetailsPresenter>(src) != null || FindParent<ScrollBar>(src) != null) return;
            var row = FindParent<DataGridRow>(src);
            if (row == null || row != downRow || !downWasSelected || !row.IsSelected) return;
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;   // çoklu seçim tıkı
            var it = row.Item as ProcessItem;
            if (it != null) SetDetails(it, !it.ShowDetails);
        }

        // Ayrıntıları açar / kapatır (satırın kendi değeri, genel kipten önceliklidir)
        void SetDetails(ProcessItem it, bool show)
        {
            bool was = it.ShowDetails;
            it.ShowDetails = show;
            int token = ++detAnimToken;
            if (ReferenceEquals(it, ProcGrid.SelectedItem))
            {
                if (show) OpenDetails(it);
                else
                {
                    var b = DetailsBorder(it);
                    if (b != null && b.IsVisible && was && AppSettings.Anim != 0)
                    {
                        // Kapanırken önce katlanır, sonra gizlenir; sıralama da kutu kapandıktan sonra sürer
                        AnimateDetails(b, false, () =>
                        {
                            if (token != detAnimToken) return;        // bu arada yeniden açıldı / seçim değişti
                            ApplyDetails(it, null);
                            ResetDetailsAnim(b);
                            UpdateOrderFreeze();
                        });
                        return;
                    }
                    if (b != null) ResetDetailsAnim(b);
                    ApplyDetails(it, null);
                }
            }
            UpdateOrderFreeze();
        }

        // Seçili satırın ayrıntısını açar. Şablon daha önce yüklendiyse Loaded olayı tekrar gelmez;
        // açılış animasyonu o durumda burada başlatılır, yoksa Details_Loaded'da.
        void OpenDetails(ProcessItem it)
        {
            var b = DetailsBorder(it);
            if (b != null && b.IsVisible)
            {
                // Kapanış animasyonu sürerken yeniden açıldı: kutu hâlâ görünür, görünürlük olayı gelmez
                detAnimPid = -1;
                ResetDetailsAnim(b);
                AnimateDetails(b, true, null);
                ApplyDetails(it, null);
                return;
            }
            if (b != null) ResetDetailsAnim(b);
            // Kutu görünür olduğu anda Details_VisibleChanged (yeni kurulan şablonda Details_Loaded) animasyonu oynatır
            detAnimPid = it.Pid;
            ApplyDetails(it, null);
        }

        static void ResetDetailsAnim(Border b)
        {
            var st = b.LayoutTransform as ScaleTransform;
            if (st != null && !st.IsFrozen) { st.BeginAnimation(ScaleTransform.ScaleYProperty, null); st.ScaleY = 1; }
            b.BeginAnimation(OpacityProperty, null);
            b.Opacity = 1;
        }

        // Seçili satır ekranın görünen kısmında mı?
        bool SelRowInView()
        {
            var it = Sel;
            if (it == null) return false;
            var row = ProcGrid.ItemContainerGenerator.ContainerFromItem(it) as DataGridRow;
            if (row == null || !row.IsVisible) return false;
            try
            {
                var top = row.TransformToAncestor(ProcGrid).Transform(new Point(0, 0)).Y;
                double head = double.IsNaN(ProcGrid.ColumnHeaderHeight) ? 40 : ProcGrid.ColumnHeaderHeight;
                return top + Math.Min(row.ActualHeight, 30) > head && top < ProcGrid.ActualHeight - 10;
            }
            catch { return false; }
        }

        // İşlemler sekmesine geri dönünce tablo, ayrılırken bakılan yeri gösterir.
        // Sorun: sayfa gizliyken tablo boyutsuz kalıyor, satırlar arka planda yeniden sıralanıyordu; sanal (yalnızca
        // görünen satırları üreten) listede kaydırma konumu piksel olarak saklandığı için geri dönüldüğünde liste
        // "alakasız biraz aşağıdan" açılıyordu; seçili satır varsa ekranda olmasa bile ona atlanıyordu.
        // Artık ayrılırken: en üstteyse en üst; değilse en üstte görünen satır (çapa) ve seçili satırın görünüp
        // görünmediği saklanır. Dönüşte en üst / seçili satır (yalnızca ekrandaydıysa) / çapa satırı geri getirilir.
        object procAnchor;
        double procAnchorDy;
        bool procAtTop = true, procSelWasInView;

        ScrollViewer ProcScroll() { return FindChild<ScrollViewer>(ProcGrid, x => true); }

        double ProcHeaderBottom()
        {
            var hp = FindChild<DataGridColumnHeadersPresenter>(ProcGrid, x => true);
            if (hp == null || !hp.IsVisible) return 40;
            try { return hp.TransformToAncestor(ProcGrid).Transform(new Point(0, hp.ActualHeight)).Y; } catch { return hp.ActualHeight; }
        }

        void SaveProcScroll()
        {
            try
            {
                var sv = ProcScroll();
                procAtTop = sv == null || sv.VerticalOffset < 1;
                procSelWasInView = SelRowInView();
                procAnchor = null;
                if (procAtTop || !ProcGrid.IsVisible) return;
                double hb = ProcHeaderBottom();
                var hit = VisualTreeHelper.HitTest(ProcGrid, new Point(Math.Min(60, ProcGrid.ActualWidth / 2), hb + 2));
                DependencyObject d = hit != null ? hit.VisualHit : null;
                while (d != null && !(d is DataGridRow)) d = d is Visual ? VisualTreeHelper.GetParent(d) : null;
                var row = d as DataGridRow;
                if (row == null) return;
                procAnchor = row.Item;
                procAnchorDy = row.TransformToAncestor(ProcGrid).Transform(new Point(0, 0)).Y - hb;
            }
            catch { procAnchor = null; }
        }

        void RestoreProcScroll()
        {
            if (page != "proc") return;
            try
            {
                var sv = ProcScroll();
                if (sv == null) return;
                if (procSelWasInView && Sel != null && ProcGrid.Items.Contains(Sel))
                {
                    if (!SelRowInView()) ProcGrid.ScrollIntoView(Sel);
                    return;
                }
                if (procAtTop || procAnchor == null || !ProcGrid.Items.Contains(procAnchor))
                {
                    if (procAtTop) sv.ScrollToVerticalOffset(0);
                    return;
                }
                var anchor = procAnchor;
                ProcGrid.ScrollIntoView(anchor);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (page != "proc") return;
                    var row = ProcGrid.ItemContainerGenerator.ContainerFromItem(anchor) as DataGridRow;
                    if (row == null || !row.IsVisible) return;
                    try
                    {
                        double top = row.TransformToAncestor(ProcGrid).Transform(new Point(0, 0)).Y - ProcHeaderBottom();
                        double fix = top - procAnchorDy;
                        if (Math.Abs(fix) > 0.5) sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset + fix));
                    }
                    catch { }
                }), DispatcherPriority.Loaded);
            }
            catch { }
        }

        // ---- Seçili işlemi takip (3.20) ----
        // Eskiden seçili satır sıralamayla ekrandan çıkınca liste bir anda ona atlıyordu (ScrollIntoView).
        // Artık:
        //  1) "Takip et" açıksa ve satır sıralamadan önce ekrandaysa, liste YUMUŞAKÇA (~0,25 sn) kayar ve seçili
        //     satır tam bıraktığın yere geri gelir: gözün aynı yerde kalır, yalnızca çevresindeki satırlar değişir.
        //     Satır ekranda kaldıysa hiç kaydırılmaz.
        //  2) Satır ekranda değilse (sen başka yere kaydırdıysan ya da takip kapalıysa) liste zorla kaydırılmaz;
        //     tablonun altında / üstünde "↓ devenv · Seçili işlem aşağıda" düğmesi belirir, tıklayınca ona gidilir.
        double followY = double.NaN;

        double SelRowTop()
        {
            var it = Sel;
            if (it == null) return double.NaN;
            var row = ProcGrid.ItemContainerGenerator.ContainerFromItem(it) as DataGridRow;
            if (row == null || !row.IsVisible) return double.NaN;
            try { return row.TransformToAncestor(ProcGrid).Transform(new Point(0, 0)).Y; } catch { return double.NaN; }
        }

        void FollowSelected()
        {
            double y0 = followY;
            followY = double.NaN;
            var it = Sel;
            if (it == null) { selIdx = -1; UpdateSelJump(); return; }
            int idx = view.IndexOf(it);
            if (idx < 0) { UpdateSelJump(); return; }
            if (idx != selIdx)
            {
                selIdx = idx;
                if (!double.IsNaN(y0) && !SelRowInView()) PinSelected(it, y0);
            }
            UpdateSelJump();
        }

        // Seçili satırı y0 yüksekliğine (sıralamadan önceki yerine) getirir
        void PinSelected(ProcessItem it, double y0)
        {
            var sv = ProcScroll();
            if (sv == null) return;
            double y = SelRowTop();
            if (!double.IsNaN(y)) { SmoothScroll(sv, sv.VerticalOffset + (y - y0)); return; }
            // Satır çok uzağa gitti (henüz oluşturulmadı): önce getirilir, sonra aynı yüksekliğe oturtulur
            ProcGrid.ScrollIntoView(it);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Sel != it) return;
                double y2 = SelRowTop();
                if (!double.IsNaN(y2) && Math.Abs(y2 - y0) > 1) sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset + (y2 - y0)));
                UpdateSelJump();
            }), DispatcherPriority.Loaded);
        }

        // Yumuşak kaydırma: ScrollViewer'ın konumu canlandırılamadığı için her karede elle ilerletilir
        ScrollViewer scrollAnimSv;
        double scrollAnimFrom, scrollAnimTo;
        DateTime scrollAnimStart;
        bool scrollAnimOn;

        void SmoothScroll(ScrollViewer sv, double to)
        {
            to = Math.Max(0, Math.Min(sv.ScrollableHeight, to));
            if (AppSettings.Anim == 0 || Math.Abs(to - sv.VerticalOffset) < 1) { StopScrollAnim(); sv.ScrollToVerticalOffset(to); return; }
            scrollAnimSv = sv;
            scrollAnimFrom = sv.VerticalOffset;
            scrollAnimTo = to;
            scrollAnimStart = DateTime.UtcNow;
            if (!scrollAnimOn) { scrollAnimOn = true; CompositionTarget.Rendering += ScrollAnimStep; }
            HideSelJump();
        }

        void ScrollAnimStep(object sender, EventArgs e)
        {
            if (scrollAnimSv == null) { StopScrollAnim(); return; }
            double t = Math.Min(1, (DateTime.UtcNow - scrollAnimStart).TotalMilliseconds / (AppSettings.Anim == 2 ? 340.0 : 240.0));
            double k = 1 - Math.Pow(1 - t, 3);                       // yavaşlayarak durur
            scrollAnimSv.ScrollToVerticalOffset(scrollAnimFrom + (scrollAnimTo - scrollAnimFrom) * k);
            if (t >= 1) { StopScrollAnim(); UpdateSelJump(); }
        }

        void StopScrollAnim()
        {
            if (!scrollAnimOn) return;
            scrollAnimOn = false;
            CompositionTarget.Rendering -= ScrollAnimStep;
        }

        // Seçili satır yukarıda mı aşağıda mı (satır oluşturulmamış olabilir: sıra numarasıyla karşılaştırılır)
        bool SelIsBelow()
        {
            double y = SelRowTop();
            if (!double.IsNaN(y)) return y > ProcGrid.ActualHeight / 2;
            try
            {
                double hb = ProcHeaderBottom();
                var hit = VisualTreeHelper.HitTest(ProcGrid, new Point(Math.Min(60, ProcGrid.ActualWidth / 2), hb + 2));
                DependencyObject d = hit != null ? hit.VisualHit : null;
                while (d != null && !(d is DataGridRow)) d = d is Visual ? VisualTreeHelper.GetParent(d) : null;
                var top = d as DataGridRow;
                if (top != null) return ProcGrid.Items.IndexOf(Sel) > ProcGrid.Items.IndexOf(top.Item);
            }
            catch { }
            return true;
        }

        bool selJumpShown;

        void UpdateSelJump()
        {
            if (SelJump == null) return;
            var it = Sel;
            if (page != "proc" || it == null || !ProcGrid.IsVisible || scrollAnimOn || !ProcGrid.Items.Contains(it) || SelRowInView())
            {
                HideSelJump();
                return;
            }
            bool below = SelIsBelow();
            SelJumpText.Text = (below ? "↓   " : "↑   ") + it.Name + "   ·   " + Loc.T(below ? "Seçili işlem aşağıda" : "Seçili işlem yukarıda");
            SelJump.VerticalAlignment = below ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            if (selJumpShown) return;
            selJumpShown = true;
            SelJump.Visibility = Visibility.Visible;
            if (AppSettings.Anim == 0) { SelJump.BeginAnimation(OpacityProperty, null); SelJump.Opacity = 1; }
            else SelJump.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(180)));
        }

        void HideSelJump()
        {
            if (SelJump == null || !selJumpShown) return;
            selJumpShown = false;
            SelJump.BeginAnimation(OpacityProperty, null);
            SelJump.Opacity = 0;
            SelJump.Visibility = Visibility.Collapsed;
        }

        // Düğmeye tıklanınca seçili işlem tablonun ortasına yumuşakça getirilir
        void SelJump_Click(object sender, MouseButtonEventArgs e)
        {
            var it = Sel;
            var sv = ProcScroll();
            if (it == null || sv == null) return;
            HideSelJump();
            Func<double> center = () => ProcHeaderBottom() + Math.Max(0, (ProcGrid.ActualHeight - ProcHeaderBottom()) / 2 - 20);
            double y = SelRowTop();
            if (!double.IsNaN(y)) { SmoothScroll(sv, sv.VerticalOffset + (y - center())); return; }
            ProcGrid.ScrollIntoView(it);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                double y2 = SelRowTop();
                if (!double.IsNaN(y2)) SmoothScroll(sv, sv.VerticalOffset + (y2 - center()));
                UpdateSelJump();
            }), DispatcherPriority.Loaded);
        }

        // İşlemin komut satırı: önce doğrudan (anında), okunamazsa WMI ile
        static string CmdLineOf(int pid)
        {
            if (pid <= 4) return "";                     // Boşta / System: komut satırı yok
            string cmd = Native.CommandLine(pid);
            if (cmd != null) return cmd;
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId=" + pid))
                    using (var col = q.Get()) foreach (System.Management.ManagementObject o in col) { cmd = Convert.ToString(o["CommandLine"]) ?? ""; o.Dispose(); }
            }
            catch { }
            return cmd ?? "";
        }

        // Komut satırı ve hizmetler yalnızca satır açılınca okunur
        async void LoadProcDetails(ProcessItem it)
        {
            it.DetLoaded = true;
            int pid = it.Pid;
            try
            {
                var r = await Task.Run(() =>
                {
                    string cmd = CmdLineOf(pid), svc = "";
                    // İşlemin barındırdığı hizmetler: doğrudan SCM'den (WMI yalnızca o başarısız olursa)
                    var nat = Native.Services(false);
                    if (nat != null) svc = string.Join(", ", nat.Where(x => x.Pid == pid).Select(x => x.DisplayName));
                    else
                    try
                    {
                        var names = new List<string>();
                        using (var q = new System.Management.ManagementObjectSearcher("SELECT DisplayName FROM Win32_Service WHERE ProcessId=" + pid))
                            using (var col = q.Get()) foreach (System.Management.ManagementObject o in col) { names.Add(Convert.ToString(o["DisplayName"])); o.Dispose(); }
                        svc = string.Join(", ", names);
                    }
                    catch { }
                    return Tuple.Create(cmd, svc);
                });
                it.Cmd = r.Item1.Length > 0 ? r.Item1 : Loc.T("— (okunamadı; yönetici izni gerekebilir)");
                it.Services = r.Item2.Length > 0 ? r.Item2 : "—";
            }
            catch { it.DetLoaded = false; }
        }

        // Sütun başlığına tıklayınca: sayısal sütunlar önce AZALAN (en yüksek üstte), sonra ARTAN sıralanır.
        // Başlıkta yön oku görünür.
        void ProcGrid_Sorting(object sender, DataGridSortingEventArgs e)
        {
            e.Handled = true;
            var col = e.Column;
            string path = col.SortMemberPath;
            if (string.IsNullOrEmpty(path)) return;

            bool numeric = numericCols.Contains(path);
            ListSortDirection dir;
            if (col.SortDirection == null) dir = numeric ? ListSortDirection.Descending : ListSortDirection.Ascending;
            else dir = col.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;

            // 3.21: seçilen sıralama kaydedilir; uygulama kapatılıp açılınca aynı sütun ve yönle başlar
            AppSettings.ProcSort = path;
            AppSettings.ProcSortDesc = dir == ListSortDirection.Descending;
            AppSettings.Save();
            ApplySort(path, dir);
        }

        // Kayıtlı sıralamayı uygular (açılışta ve ağaç görünümü açılıp kapanınca)
        void RestoreSort()
        {
            string path = AppSettings.ProcSort;
            if (string.IsNullOrEmpty(path)) path = "Name";
            if (path != "Name" && !ProcGrid.Columns.Any(c => c.SortMemberPath == path)) path = "Name";
            var dir = AppSettings.ProcSortDesc ? ListSortDirection.Descending : ListSortDirection.Ascending;
            if (path == "Name" && dir == ListSortDirection.Ascending && treeSortPath == "Name" && treeSortDir == dir) return;   // zaten böyle
            ApplySort(path, dir);
        }

        void ApplySort(string path, ListSortDirection dir)
        {
            if (TreeChk.IsChecked == true)
            {
                // Ağaç bozulmaz: gruplar ve her grubun içi seçilen sütuna göre sıralanır (Görev Yöneticisi gibi)
                treeSortPath = path;
                treeSortDir = dir;
                RebuildTree();
                UpdateTreeVisibility();
                SortBy("TreeOrder", ListSortDirection.Ascending);
                foreach (var c in ProcGrid.Columns)
                    c.SortDirection = (c.SortMemberPath == path) ? (ListSortDirection?)dir : null;
                return;
            }
            SortBy(path, dir);
        }

        Dictionary<ProcessItem, double> subtotal;   // ağaç sıralaması için alt ağaç toplamları

        // Toplanabilir ölçülerde işlemin YALNIZCA KENDİ değeri (grup satırında gösterilen toplam değil)
        Func<ProcessItem, double> OwnMetric(string path)
        {
            var snap = lastSnap;
            if (snap == null) return null;
            var byPid = new Dictionary<int, Sample>(snap.Samples.Count);
            foreach (var x in snap.Samples) byPid[x.Pid] = x;
            var sl = slow;
            Func<Func<Sample, double>, Func<ProcessItem, double>> f = sel => it =>
            {
                Sample x;
                return byPid.TryGetValue(it.Pid, out x) ? sel(x) : 0;
            };
            switch (path)
            {
                case "Cpu": return f(x => x.Cpu);
                case "MemMb": case "MemPct": return f(x => x.MemMb);
                case "ReadMbs": return f(x => x.ReadBps);
                case "WriteMbs": return f(x => x.WriteBps);
                case "IoMbs": return f(x => x.IoBps);
                case "NetBps": return f(x => x.NetSent + x.NetRecv);
                case "NetSent": return f(x => x.NetSent);
                case "NetRecv": return f(x => x.NetRecv);
                case "NetTotSent": return f(x => x.NetTotSent);
                case "NetTotRecv": return f(x => x.NetTotRecv);
                case "Threads": return f(x => x.Threads);
                case "Handles": return f(x => x.Handles);
                case "PrivMb": return f(x => x.PrivMb);
                case "CpuSec": return f(x => x.CpuSec);
                case "Gpu":
                    return it => { double g; return sl.GpuByPid.TryGetValue(it.Pid, out g) ? g : 0; };
                default: return null;
            }
        }

        // Ağaçta kardeşlerin sırası
        bool treeKeepOrder;

        List<ProcessItem> SortSiblings(IEnumerable<ProcessItem> list)
        {
            // Sıralama bekletiliyor: eski yerleri korunur, yeni gelen işlemler grubun sonuna eklenir
            if (treeKeepOrder)
                return list.OrderBy(q => q.Placed ? 0 : 1).ThenBy(q => q.Placed ? q.PendingOrder : 0)
                           .ThenBy(q => q.Name, StringComparer.OrdinalIgnoreCase).ThenBy(q => q.Pid).ToList();
            if (subtotal != null)
            {
                Func<ProcessItem, double> k = q => { double v; return subtotal.TryGetValue(q, out v) ? v : 0; };
                var o = treeSortDir == ListSortDirection.Descending ? list.OrderByDescending(k) : list.OrderBy(k);
                return o.ThenBy(q => q.Name, StringComparer.OrdinalIgnoreCase).ThenBy(q => q.Pid).ToList();
            }
            if (treeSortPath == "Name")
            {
                var byName = list.OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase).ThenBy(q => q.Pid);
                return (treeSortDir == ListSortDirection.Descending ? list.OrderByDescending(q => q.Name, StringComparer.OrdinalIgnoreCase).ThenBy(q => q.Pid) : byName).ToList();
            }
            System.Reflection.PropertyInfo pi;
            if (!propCache.TryGetValue(treeSortPath, out pi))
            {
                pi = typeof(ProcessItem).GetProperty(treeSortPath);
                propCache[treeSortPath] = pi;
            }
            if (pi == null) return list.OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase).ToList();
            Func<ProcessItem, object> key = q => pi.GetValue(q);
            var cmp = Comparer<object>.Create((a, b) =>
            {
                if (a is string || b is string) return StringComparer.CurrentCultureIgnoreCase.Compare(a as string ?? "", b as string ?? "");
                return Comparer<object>.Default.Compare(a, b);
            });
            var ord = treeSortDir == ListSortDirection.Descending ? list.OrderByDescending(key, cmp) : list.OrderBy(key, cmp);
            return ord.ThenBy(q => q.Name, StringComparer.OrdinalIgnoreCase).ThenBy(q => q.Pid).ToList();
        }

        void SortBy(string path, ListSortDirection dir)
        {
            curSortPath = path;
            using (view.DeferRefresh())
            {
                view.SortDescriptions.Clear();
                view.SortDescriptions.Add(new SortDescription(path, dir));
                if (path != "Name") view.SortDescriptions.Add(new SortDescription("Name", ListSortDirection.Ascending));
                ApplyLiveSort();
            }
            foreach (var c in ProcGrid.Columns)
                c.SortDirection = (c.SortMemberPath == path) ? (ListSortDirection?)dir : null;
            UpdateFrozenTag();
        }

        string curSortPath = "Name";
        bool orderFrozen;

        // Canlı sıralama yalnızca değişebilen etkin sütunu izler (her sütunu izlemek çok pahalıydı).
        // Sıralama bekletilirken hiç değişmeyen "Pid" izlenir: satırlar yerinde kalır, yeni işlemler yine doğru yere girer.
        // Ağaç görünümünde sıra "TreeOrder" ile gelir; bekletme orada RebuildTree'nin kardeş sırasını korumasıyla yapılır.
        void ApplyLiveSort()
        {
            if (view == null) return;
            view.LiveSortingProperties.Clear();
            if (curSortPath == "Name") return;
            view.LiveSortingProperties.Add(orderFrozen && curSortPath != "TreeOrder" ? "Pid" : curSortPath);
        }

        // Seçili işlemin ayrıntıları açıkken liste yeniden sıralanmaz; açık kutu "flaş" gibi yer değiştirmez.
        // Ayrıntı kapanınca, seçim değişince ya da ayar kapatılınca sıralama kaldığı yerden sürer.
        // 4.0: İşlemler sayfası görünmezken de sıralama bekletilir. Eskiden başka sayfadayken (Performans vb.) her saniye
        // yüzlerce satır canlı sıralamayla yer değiştiriyor, ağaç görünümünde ağaç her saniye baştan kuruluyordu: kimsenin
        // görmediği liste için işlemci harcanıyordu. Değerler yine her saniye güncellenir; sayfaya dönünce liste bir kez,
        // sayfa çizilmeden önce sıralanır.
        bool awayFrozen;

        void UpdateOrderFreeze()
        {
            var it = ProcGrid.SelectedItem as ProcessItem;
            bool away = page != "proc";
            bool want = away || (AppSettings.FreezeSort && it != null && it.ShowDetails);
            bool wasAway = awayFrozen;
            awayFrozen = away;
            if (want == orderFrozen) { UpdateFrozenTag(); return; }
            orderFrozen = want;
            ApplyLiveSort();
            if (!want)
            {
                if (ProcessItem.TreeMode)
                {
                    treeDirty = true;                                  // sonraki ölçümde ağaç yeniden sıralanır
                    if (wasAway && items.Count > 0)
                    {
                        // Sayfaya dönüş: ağaç hemen (sayfa görünmeden) güncel sırayla kurulur, bir saniye eski sıra görünmez
                        RebuildTree(false);
                        treeDirty = false;
                        UpdateTreeVisibility();
                    }
                }
                else if (curSortPath != "Name" && curSortPath != "Pid")
                    foreach (var p in items) p.Touch(curSortPath);   // bekleme sırasında kayan değerler yerine oturur
            }
            UpdateFrozenTag();
        }

        void UpdateFrozenTag()
        {
            if (FrozenTag == null) return;
            string path = ProcessItem.TreeMode ? treeSortPath : curSortPath;
            bool show = orderFrozen && path != "Name" && path != "Pid" && path != "Created";
            FrozenTag.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        void FrozenTag_Click(object sender, RoutedEventArgs e)
        {
            var it = ProcGrid.SelectedItem as ProcessItem;
            if (it != null && it.ShowDetails) SetDetails(it, false);
            else UpdateOrderFreeze();
        }

        // ---- Klavyeyle ad yazarak işlemi bulma ----
        void ProcGrid_KeyDown(object sender, KeyEventArgs e)
        {
            if (ProcessItem.TreeMode && Sel != null && (e.Key == Key.Right || e.Key == Key.Left))
            {
                // Ağaçta ← daralt / üst işleme git, → genişlet
                var it = Sel;
                if (e.Key == Key.Right && it.ChildCount > 0 && !it.IsExpanded) { ToggleGroup(it, true); e.Handled = true; }
                else if (e.Key == Key.Left && it.ChildCount > 0 && it.IsExpanded) { ToggleGroup(it, false); e.Handled = true; }
                else if (e.Key == Key.Left && it.TreeParent != null)
                {
                    ProcGrid.SelectedItem = it.TreeParent;
                    ProcGrid.ScrollIntoView(it.TreeParent);
                    e.Handled = true;
                }
            }
        }

        // ---- Adını yazarak bulma (tüm tablolar) ----
        readonly List<TypeAhead> typeAheads = new List<TypeAhead>();

        void SetupTypeAhead()
        {
            // İşlemler: daraltılmış grupların içindekiler de bulunur (grup açılır). Uygulamalar arka plan ve
            // Windows işlemlerinden önce gelir: "s" → Spotify / Steam, svchost değil.
            typeAheads.Add(new TypeAhead(ProcGrid,
                () =>
                {
                    bool search = SearchBox != null && !string.IsNullOrWhiteSpace(SearchBox.Text);
                    if (search) return view.Cast<object>();
                    return items.Where(p => typeFilter == "all" || p.TypeKey == typeFilter || (ProcessItem.TreeMode && PassType(p))).Cast<object>();
                },
                o => ((ProcessItem)o).Name,
                o => { var p = (ProcessItem)o; return new[] { p.WinTitle, p.Desc }; },
                o =>
                {
                    var p = (ProcessItem)o;
                    int t = p.TypeKey == "app" ? 0 : p.TypeKey == "bg" ? 2 : 4;
                    if (p.TreeHidden) t += 1;                       // görünen satır, gizli kardeşinden önce
                    return t * 1000 + Math.Min(999, p.VDepth * 10 + p.Depth);
                },
                o => SelectFound((ProcessItem)o)));
            typeAheads.Add(new TypeAhead(ServiceGrid, null, o => ((ServiceItem)o).Name,
                o => { var v = (ServiceItem)o; return new[] { v.DisplayName }; }, null, null));
            typeAheads.Add(new TypeAhead(HistGrid, null, o => ((HistItem)o).Name, null, null, null));
            typeAheads.Add(new TypeAhead(StartupGrid, null, o => ((StartupItem)o).Name,
                o => { var v = (StartupItem)o; return new[] { v.Publisher }; }, null, null));
            typeAheads.Add(new TypeAhead(UserGrid, null, o => ((UserRow)o).Name, null, null, null));
            typeAheads.Add(new TypeAhead(NetGrid, null, o => ((ConnItem)o).Proc,
                o => { var v = (ConnItem)o; return new[] { v.Remote, v.Local }; }, null, null));
        }

        void SelectFound(ProcessItem hit)
        {
            // Kapalı bir grubun içindeyse üst gruplar açılır
            bool opened = false;
            int g = 0;
            for (var p = hit.TreeParent; p != null && g < 64; p = p.TreeParent, g++)
                if (!p.IsExpanded && p.ChildCount > 0) { p.IsExpanded = true; opened = true; }
            if (opened)
            {
                UpdateTreeVisibility();
                if (lastSnap != null) AggregateGroups(lastSnap, slow);
                UpdateProcCount();
            }
            findMsgUntil = DateTime.UtcNow.AddSeconds(2);
            ProcGrid.SelectedItem = hit;
            ProcGrid.ScrollIntoView(hit);
            try { ProcGrid.CurrentCell = new DataGridCellInfo(hit, ProcGrid.Columns[0]); } catch { }
            StatusText.Text = Loc.T("Bulunan: ") + hit.Name + " (PID " + hit.Pid + ")";
        }

        // Seçili işlemin özeti (alttaki renkli çubuk)
        string selSig;

        void UpdateSelBar()
        {
            var s = Sel;
            // Değişiklik yoksa satır yeniden oluşturulmaz (her saniye onlarca nesne üretmesin)
            string sig = s == null ? Loc.Lang : string.Concat(s.Pid, "|", s.Cpu, "|", s.MemMb, "|", s.IoMbs, "|", s.NetBps, "|", s.Gpu, "|", Loc.Lang, "|", Th.IsDark, "|", AppSettings.Accent);
            if (sig == selSig) return;
            selSig = sig;
            SelText.Inlines.Clear();
            if (s == null)
            {
                SelText.Inlines.Add(new Run(Loc.T("Bir işlem seçmek için satıra tıkla, seçenekler için sağ tıkla. Adını yazarak da işlem bulabilirsin."))
                { Foreground = Th.B("TextDim") });
                return;
            }
            SelText.Inlines.Add(new Run(Loc.T("SEÇİLİ") + "   ") { Foreground = Th.B("Accent"), FontWeight = FontWeights.SemiBold, FontSize = 11 });
            SelText.Inlines.Add(new Run(s.Name) { Foreground = Th.B("TextStrong"), FontWeight = FontWeights.SemiBold });
            SelText.Inlines.Add(new Run("     PID " + s.Pid) { Foreground = Th.B("vThread") });
            SelText.Inlines.Add(new Run(string.Format("     CPU %{0:0.0}", s.Cpu)) { Foreground = HeatConverter.CpuBrush(s.Cpu) });
            SelText.Inlines.Add(new Run(string.Format("     RAM {0:0} MB", s.MemMb)) { Foreground = Th.B("cRam") });
            SelText.Inlines.Add(new Run(string.Format("     Disk {0:0.00} MB/s", s.IoMbs)) { Foreground = Th.B("cDisk") });
            if (NetMon.Running) SelText.Inlines.Add(new Run("     " + Loc.T("Ağ") + " " + Fmt.NetRate(s.NetBps)) { Foreground = Th.B("vNet") });
            if (s.Gpu >= 0.05) SelText.Inlines.Add(new Run(string.Format("     GPU %{0:0.0}", s.Gpu)) { Foreground = Th.B("vGpu") });
            if (!string.IsNullOrEmpty(s.Path))
                SelText.Inlines.Add(new Run("     " + s.Path) { Foreground = Th.B("TextFaint") });
        }

        static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null)
            {
                var t = d as T;
                if (t != null) return t;
                d = (d is Visual || d is System.Windows.Media.Media3D.Visual3D) ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        void Grid_RightClick(object sender, MouseButtonEventArgs e)
        {
            var row = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
            if (row != null) row.IsSelected = true;
        }

        // Menü yalnızca bir SATIR üzerinde açılır. Sütun başlığına sağ tık: işlem tablosunda sütun seçici açılır.
        void Grid_CtxOpening(object sender, ContextMenuEventArgs e)
        {
            var src = e.OriginalSource as DependencyObject;
            var row = FindParent<DataGridRow>(src);
            if (row != null) return;
            e.Handled = true;
            var hdr = FindParent<DataGridColumnHeader>(src);
            if (hdr != null && sender == ProcGrid) ShowColumnMenu(hdr, PlacementMode.Bottom);
        }

        static MessageBoxResult MsgShow(Window w, string text, string title, MessageBoxButton b, MessageBoxImage i)
        {
            return MessageBox.Show(w, Loc.T(text), Loc.T(title), b, i);
        }

        void ShowErr(Exception ex, string title)
        {
            string extra = isAdmin ? "" : "\n\n" + Loc.T("Bazı işlemler için programı yönetici olarak çalıştırmak gerekir (Ayarlar › Yönetici olarak yeniden başlat).");
            // Kendi fırlattığımız Türkçe iletiler de seçili dilde görünsün (Windows'un iletileri zaten sistem dilinde)
            MessageBox.Show(this, Loc.T(ex.Message) + extra, Loc.T(title), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        void WithProc(Action<Process> action)
        {
            var s = Sel;
            if (s == null) return;
            try
            {
                using (var p = Process.GetProcessById(s.Pid)) action(p);
            }
            catch (Exception ex)
            {
                ShowErr(ex, "İşlem yapılamadı");
            }
        }

        bool Confirm(ProcessItem s)
        {
            if (!critical.Contains(s.Name))
            {
                if (!AppSettings.ConfirmEnd) return true;
                return MessageBox.Show(this, string.Format(Loc.T("“{0}” sonlandırılsın mı? Kaydedilmemiş veriler kaybolabilir."), s.Name),
                    Loc.T("Onay"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            }
            return MessageBox.Show(this, s.Name + Loc.T(" bir sistem işlemi. Değiştirmek Windows'u kararsız yapabilir veya çökertebilir. Devam edilsin mi?"),
                Loc.T("Uyarı"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }

        static void Copy(string text)
        {
            try { Clipboard.SetText(text); } catch { }
        }

        void ProcMenu_Opened(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            string cur = s == null ? "" : s.Priority;
            PrIdle.IsChecked = cur == Loc.T("Düşük");
            PrBelow.IsChecked = cur == Loc.T("Normalin altı");
            PrNormal.IsChecked = cur == Loc.T("Normal");
            PrAbove.IsChecked = cur == Loc.T("Normalin üstü");
            PrHigh.IsChecked = cur == Loc.T("Yüksek");
            PrReal.IsChecked = cur == Loc.T("Gerçek zamanlı");
            MiPrio.Header = cur.Length > 0 ? Loc.L("Öncelik") + "   (" + cur + ")" : Loc.L("Öncelik");
            MiEco.IsChecked = s != null && s.Eco;
            MiSuspend.Header = Loc.L((s != null && suspended.Contains(s.Pid)) ? "Devam ettir" : "Duraklat (askıya al)");
            MiDetails.Header = Loc.L(s != null && s.ShowDetails ? "Ayrıntıları gizle" : "Ayrıntıları göster");
            AppRule r;
            MiRule.Header = s != null && rules.TryGetValue(s.Name, out r)
                ? Loc.L("Kuralı kaldır") + "   (" + RuleText(r) + ")"
                : Loc.L("Bu uygulama için hatırla");
        }

        // ======================= UYGULAMA KURALLARI =======================
        // Bir uygulamanın önceliği ve verimlilik modu adına göre kaydedilir; o adla açılan her işleme uygulanır.
        sealed class AppRule { public string Name; public int Prio; public bool Eco; }
        readonly Dictionary<string, AppRule> rules = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);

        void LoadRules()
        {
            rules.Clear();
            foreach (var part in (AppSettings.Rules ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var f = part.Split('|');
                if (f.Length < 3 || f[0].Length == 0) continue;
                int pr;
                int.TryParse(f[1], out pr);
                rules[f[0]] = new AppRule { Name = f[0], Prio = pr, Eco = f[2] == "1" };
            }
            RefreshRulesUi();
        }

        void SaveRules()
        {
            AppSettings.Rules = string.Join(";", rules.Values.Select(r => r.Name + "|" + r.Prio + "|" + (r.Eco ? "1" : "0")));
            AppSettings.Save();
            RefreshRulesUi();
        }

        string RuleText(AppRule r)
        {
            string t = r.Prio != 0 ? Loc.T(PrioName((uint)r.Prio)) : "";
            if (r.Eco) t = (t.Length > 0 ? t + " + " : "") + Loc.T("Verimlilik modu");
            return t.Length > 0 ? t : Loc.T("Normal");
        }

        void RefreshRulesUi()
        {
            if (RulesList == null) return;
            var rows = rules.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .Select(r => new RuleRow { Name = r.Name, Text = Loc.T("Her açılışta: ") + RuleText(r) }).ToList();
            RulesList.ItemsSource = rows;
            RulesEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Rule_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            if (rules.Remove(s.Name))
            {
                SaveRules();
                StatusText.Text = Loc.T("Kural kaldırıldı: ") + s.Name;
                return;
            }
            int prio = 0;
            try { using (var p = Process.GetProcessById(s.Pid)) prio = (int)p.PriorityClass; } catch { }
            if (prio == (int)ProcessPriorityClass.RealTime) prio = (int)ProcessPriorityClass.High;   // gerçek zamanlı kendiliğinden uygulanmaz
            var r = new AppRule { Name = s.Name, Prio = prio, Eco = s.Eco };
            rules[s.Name] = r;
            SaveRules();
            StatusText.Text = string.Format(Loc.T("Kural kaydedildi: {0} her açıldığında → {1}"), s.Name, RuleText(r));
            findMsgUntil = DateTime.UtcNow.AddSeconds(4);
        }

        void RuleRemove_Click(object sender, RoutedEventArgs e)
        {
            var name = ((FrameworkElement)sender).Tag as string;
            if (name != null && rules.Remove(name)) SaveRules();
        }

        void ApplyRules(List<ProcessItem> list)
        {
            foreach (var it in list)
            {
                AppRule r;
                if (!rules.TryGetValue(it.Name, out r)) continue;
                IntPtr h = Native.OpenProcess(Native.PROCESS_SET_INFORMATION | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, it.Pid);
                if (h == IntPtr.Zero) continue;
                try
                {
                    if (r.Eco)
                    {
                        var st = new Native.PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = 1, StateMask = 1 };
                        if (Native.SetProcessInformation(h, Native.ProcessPowerThrottling, ref st, (uint)Marshal.SizeOf(typeof(Native.PROCESS_POWER_THROTTLING_STATE))))
                            it.Eco = true;
                        Native.SetPriorityClass(h, 0x40u);
                    }
                    else if (r.Prio != 0) Native.SetPriorityClass(h, (uint)r.Prio);
                }
                catch { }
                finally { Native.CloseHandle(h); }
            }
        }

        void EndTask_Click(object sender, RoutedEventArgs e)
        {
            if (Sel == null || !Confirm(Sel)) return;
            WithProc(p => p.Kill());
        }

        void EndTree_Click(object sender, RoutedEventArgs e)
        {
            if (Sel == null || !Confirm(Sel)) return;
            WithProc(p => p.Kill(true));
        }

        void EndSameName_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null || !Confirm(s)) return;
            int count = items.Count(x => string.Equals(x.Name, s.Name, StringComparison.OrdinalIgnoreCase));
            if (MessageBox.Show(this, string.Format(Loc.T("“{0}” adlı {1} işlem sonlandırılacak. Devam edilsin mi?"), s.Name, count),
                Loc.T("Onay"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            string err = null;
            foreach (var p in Process.GetProcessesByName(s.Name))
            {
                try { p.Kill(); }
                catch (Exception ex) { err = ex.Message; }
                finally { p.Dispose(); }
            }
            if (err != null) ShowErr(new Exception(err), "Bazı işlemler sonlandırılamadı");
        }

        void SuspendToggle_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            if (suspended.Contains(s.Pid))
            {
                bool done = false;
                WithProc(p =>
                {
                    int r = Native.NtResumeProcess(p.Handle);
                    if (r != 0) throw new InvalidOperationException(Loc.T("İşlem devam ettirilemedi") + " (0x" + r.ToString("X") + ").");
                    done = true;
                });
                if (!done) return;
                suspended.Remove(s.Pid);
                s.Status = Loc.T(s.Eco ? "Verimlilik modu" : "Çalışıyor");
            }
            else
            {
                if (!Confirm(s)) return;
                bool ok = true;
                WithProc(p =>
                {
                    try
                    {
                        int r = Native.NtSuspendProcess(p.Handle);
                        if (r != 0) throw new InvalidOperationException(Loc.T("İşlem duraklatılamadı") + " (0x" + r.ToString("X") + ").");
                    }
                    catch { ok = false; throw; }
                });
                if (ok) { suspended.Add(s.Pid); s.Status = Loc.T("Askıda"); }
            }
        }

        // Verimlilik modu (EcoQoS + düşük öncelik) — Windows 11 Görev Yöneticisi'ndeki gibi
        void Eco_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            // Görev Yöneticisi'ndeki "verimlilik modunu uygulamadan önce sor" seçeneği
            if (!s.Eco && AppSettings.AskEco &&
                MsgShow(this, "Verimlilik modu bu işlemin önceliğini düşürür ve işlemciyi tasarruflu kullanır. Bazı uygulamalar yavaşlayabilir ya da kararsız çalışabilir. Uygulansın mı?",
                    "Verimlilik modu", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                bool on = !s.Eco;
                IntPtr h = Native.OpenProcess(Native.PROCESS_SET_INFORMATION | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, s.Pid);
                if (h == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    var st = new Native.PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = 1, StateMask = on ? 1u : 0u };
                    if (!Native.SetProcessInformation(h, Native.ProcessPowerThrottling, ref st, (uint)Marshal.SizeOf(typeof(Native.PROCESS_POWER_THROTTLING_STATE))))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    Native.SetPriorityClass(h, on ? 0x40u : 0x20u);
                }
                finally { Native.CloseHandle(h); }
                s.Eco = on;
            }
            catch (Exception ex) { ShowErr(ex, "Verimlilik modu ayarlanamadı"); }
        }

        void Priority_Click(object sender, RoutedEventArgs e)
        {
            ProcessPriorityClass pc;
            string tag = (string)((MenuItem)sender).Tag;
            if (!Enum.TryParse(tag, out pc)) return;
            var s = Sel;
            if (s == null) return;
            if (pc == ProcessPriorityClass.RealTime &&
                MsgShow(this, "Gerçek zamanlı öncelik sistemi kilitleyebilir. Yine de uygulansın mı?", "Uyarı",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            WithProc(p => p.PriorityClass = pc);
        }

        void Affinity_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            Process p;
            long mask;
            try
            {
                p = Process.GetProcessById(s.Pid);
                mask = (long)p.ProcessorAffinity;
            }
            catch (Exception ex) { ShowErr(ex, "Benzeşim okunamadı"); return; }

            int n = Math.Min(cores, 64);
            var win = new Window
            {
                Title = Loc.T("Benzeşim") + " — " + s.Name,
                Width = 440,
                SizeToContent = SizeToContent.Height,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false
            };
            win.SetResourceReference(Control.BackgroundProperty, "Bg");
            win.SetResourceReference(Control.ForegroundProperty, "Text");
            win.SourceInitialized += (a, b) => ApplyTitleBar(new WindowInteropHelper(win).Handle);

            var root = new StackPanel { Margin = new Thickness(22) };
            root.Children.Add(new TextBlock
            {
                Text = Loc.T("Bu işlemin çalışabileceği işlemci çekirdeklerini seç:"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });
            var wrap = new WrapPanel();
            var boxes = new List<CheckBox>();
            for (int i = 0; i < n; i++)
            {
                var cb = new CheckBox
                {
                    Content = Loc.T("Çekirdek") + " " + i,
                    IsChecked = (mask & (1L << i)) != 0,
                    Width = 120,
                    Margin = new Thickness(0, 0, 0, 10)
                };
                boxes.Add(cb);
                wrap.Children.Add(cb);
            }
            root.Children.Add(wrap);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var ok = new Button { Content = Loc.T("Tamam"), Style = (Style)FindResource("AccentBtn") };
            var cancel = new Button { Content = Loc.T("İptal"), Margin = new Thickness(8, 0, 0, 0) };
            ok.Click += (a, b) =>
            {
                long m = 0;
                for (int i = 0; i < boxes.Count; i++)
                    if (boxes[i].IsChecked == true) m |= 1L << i;
                if (m == 0)
                {
                    MsgShow(win, "En az bir çekirdek seçmelisin.", "Benzeşim", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                try
                {
                    p.ProcessorAffinity = (IntPtr)m;
                    win.DialogResult = true;
                }
                catch (Exception ex2) { ShowErr(ex2, "Benzeşim ayarlanamadı"); }
            };
            cancel.Click += (a, b) => { win.DialogResult = false; };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            root.Children.Add(btns);
            win.Content = root;
            try { win.ShowDialog(); }
            finally { p.Dispose(); }
        }

        async void Dump_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            var d = new SaveFileDialog { Filter = Loc.T("Bellek dökümü") + "|*.dmp", FileName = s.Name + "_" + s.Pid + ".dmp" };
            if (d.ShowDialog() != true) return;
            string file = d.FileName;
            int pid = s.Pid;
            StatusText.Text = Loc.T("Bellek dökümü oluşturuluyor… (büyük işlemlerde biraz sürebilir)");
            findMsgUntil = DateTime.UtcNow.AddSeconds(60);
            try
            {
                await Task.Run(() =>
                {
                    using (var p = Process.GetProcessById(pid))
                    using (var fs = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.Write))
                    {
                        if (!Native.MiniDumpWriteDump(p.Handle, (uint)pid, fs.SafeFileHandle, 2, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                    }
                });
                findMsgUntil = DateTime.MinValue;
                MessageBox.Show(this, Loc.T("Döküm kaydedildi:") + "\n" + file, Loc.T("Bellek dökümü"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                findMsgUntil = DateTime.MinValue;
                ShowErr(ex, "Döküm oluşturulamadı");
            }
        }

        void ShowConns_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            NetSearch.Text = s.Pid.ToString();
            NetViewConns.IsChecked = true;
            GoPage("net");
        }

        // Yeniden başlat: kapatıp aynı program ve parametrelerle yeniden açar (donan Gezgin, takılan uygulama için)
        async void RestartProc_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null || string.IsNullOrEmpty(s.Path) || !File.Exists(s.Path)) { StatusText.Text = Loc.T("Bu işlemin dosyası bulunamadı, yeniden başlatılamaz"); return; }
            if (critical.Contains(s.Name)) { Confirm(s); return; }
            if (!Confirm(s)) return;
            string path = s.Path, name = s.Name;
            int pid = s.Pid;
            bool explorer = string.Equals(name, "explorer", StringComparison.OrdinalIgnoreCase);
            try
            {
                string args = await Task.Run(() => ArgsOf(CmdLineOf(pid)));
                await Task.Run(() =>
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                });
                if (explorer)
                {
                    // Windows Gezgini çoğu zaman kendini yeniden açar; açmadıysa biz başlatırız (fazladan klasör penceresi açılmasın)
                    await Task.Delay(2000);
                    if (Process.GetProcessesByName("explorer").Length == 0) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
                else Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(path) });
                StatusText.Text = Loc.T("Yeniden başlatıldı: ") + name;
            }
            catch (Exception ex) { ShowErr(ex, "Yeniden başlatılamadı"); }
        }

        // Komut satırından program yolunu ayırıp parametreleri döndürür
        static string ArgsOf(string cmd)
        {
            cmd = (cmd ?? "").Trim();
            if (cmd.Length == 0) return "";
            if (cmd[0] == '"')
            {
                int q = cmd.IndexOf('"', 1);
                return q < 0 ? "" : cmd.Substring(q + 1).Trim();
            }
            int sp = cmd.IndexOf(' ');
            return sp < 0 ? "" : cmd.Substring(sp + 1).Trim();
        }

        void Resmon_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("resmon.exe") { UseShellExecute = true }); } catch (Exception ex) { ShowErr(ex, "Açılamadı"); }
        }

        // ---- Mini pencere ----
        MiniWindow mini;
        void Mini_Click(object sender, RoutedEventArgs e) { ToggleMini(); }

        public void ToggleMini()
        {
            if (mini != null) { mini.Close(); return; }
            mini = new MiniWindow(this);
            mini.Closed += (a, b) => mini = null;
            mini.Show();
            UpdateMini(lastSnap);
        }

        void UpdateMini(Snapshot s)
        {
            if (mini == null || s == null) return;
            var sl = slow;
            mini.Update(Pct(s.Cpu), Pct(s.MemPct) + "  ·  " + s.MemUsedGb.ToString("0.0") + " GB",
                sl != null && sl.GpuPct >= 0 ? Pct(sl.GpuPct) : "—",
                Loc.T("Oku ") + Fmt.Rate(s.DiskRBps) + "  " + Loc.T("Yaz ") + Fmt.Rate(s.DiskWBps),
                "↓ " + Fmt.NetRate(s.RxBps) + "  ↑ " + Fmt.NetRate(s.TxBps));
        }

        void OpenLoc_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null || string.IsNullOrEmpty(s.Path)) return;
            try { Process.Start("explorer.exe", "/select,\"" + s.Path + "\""); } catch { }
        }

        void FileProps_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            if (string.IsNullOrEmpty(s.Path) || !File.Exists(s.Path))
            {
                StatusText.Text = Loc.T("Bu işlemin dosya yolu okunamadı (yönetici gerekebilir).");
                findMsgUntil = DateTime.UtcNow.AddSeconds(4);
                return;
            }
            try
            {
                IntPtr owner = new WindowInteropHelper(this).Handle;
                if (!Native.ShowFileProperties(s.Path, owner))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }
            catch (Exception ex) { ShowErr(ex, "Özellikler açılamadı"); }
        }

        void CopyPath_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null || string.IsNullOrEmpty(s.Path)) return;
            Copy(s.Path);
        }

        void CopyPid_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            Copy(s.Pid.ToString());
        }

        void WebSearch_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            OpenWeb(s.Name + " process");
        }

        static void OpenWeb(string query)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://www.google.com/search?q=" + Uri.EscapeDataString(query))
                { UseShellExecute = true });
            }
            catch { }
        }

        static string Csv(string v)
        {
            if (v == null) return "";
            if (v.IndexOf(';') >= 0 || v.IndexOf('"') >= 0) return "\"" + v.Replace("\"", "\"\"") + "\"";
            return v;
        }

        void ExportCsv_Click(object sender, RoutedEventArgs e)
        {
            var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "islemler.csv" };
            if (d.ShowDialog() != true) return;
            var sb = new StringBuilder();
            sb.AppendLine("Ad;PID;Kullanici;Durum;CPU %;Bellek MB;Disk MB/s;Is parcacigi;Tutamac;Oncelik;Yol");
            foreach (ProcessItem p in view)
                sb.AppendLine(string.Join(";", new[]
                {
                    Csv(p.Name), p.Pid.ToString(), Csv(p.User), Csv(p.Status), p.Cpu.ToString(), p.MemMb.ToString(),
                    p.IoMbs.ToString(), p.Threads.ToString(), p.Handles.ToString(), Csv(p.Priority), Csv(p.Path)
                }));
            try { File.WriteAllText(d.FileName, sb.ToString(), new UTF8Encoding(true)); }
            catch (Exception ex) { ShowErr(ex, "Dosya yazılamadı"); }
        }

        // Sütun seçici
        static string ColKey(DataGridColumn c) { return c.SortMemberPath ?? ""; }

        // Varsayılan sütun sırası ve genişlikleri (açılışta bir kez kaydedilir; "varsayılana dön" için)
        Dictionary<string, Tuple<int, DataGridLength>> colDefaults;
        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        // Kayıtlı gizli sütunları, sırayı ve genişlikleri tabloya uygular
        void ApplyColumns()
        {
            if (colDefaults == null)
            {
                colDefaults = new Dictionary<string, Tuple<int, DataGridLength>>();
                foreach (var col in ProcGrid.Columns)
                    if (ColKey(col).Length > 0) colDefaults[ColKey(col)] = Tuple.Create(col.DisplayIndex, col.Width);
            }
            var hidden = new HashSet<string>((AppSettings.HiddenCols ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            // Sonradan eklenen sütunlar eski ayar dosyalarında yoktur: kullanıcı onları ilk kez görüyorsa gizli başlarlar
            var seenCols = new HashSet<string>((AppSettings.ColsSeen ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            bool colsChanged = false;
            foreach (var lc in AppSettings.LateCols.Split(','))
                if (seenCols.Add(lc)) { hidden.Add(lc); colsChanged = true; }
            if (colsChanged)
            {
                AppSettings.HiddenCols = string.Join(",", hidden);
                AppSettings.ColsSeen = string.Join(",", seenCols);
                AppSettings.Save();
            }
            foreach (var col in ProcGrid.Columns)
            {
                string k = ColKey(col);
                if (k == "Name") { col.Visibility = Visibility.Visible; continue; }
                col.Visibility = hidden.Contains(k) ? Visibility.Collapsed : Visibility.Visible;
            }

            // Sıra ve genişlik: "Anahtar:sıra:genişlik;..."
            var byKey = ProcGrid.Columns.Where(c => ColKey(c).Length > 0).ToDictionary(ColKey);
            var order = new List<Tuple<int, DataGridColumn>>();
            foreach (string part in (AppSettings.ColLayout ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var f = part.Split(':');
                DataGridColumn col;
                if (f.Length < 2 || !byKey.TryGetValue(f[0], out col)) continue;
                int idx;
                if (int.TryParse(f[1], out idx)) order.Add(Tuple.Create(idx, col));
                double w;
                // Kayıtlı genişlik oran olarak uygulanır (sütunlar tabloya sığar, taşmaz)
                if (f.Length > 2 && double.TryParse(f[2], System.Globalization.NumberStyles.Float, Inv, out w) && w >= 30 && w <= 3000)
                    col.Width = new DataGridLength(w, DataGridLengthUnitType.Star);
            }
            int n = ProcGrid.Columns.Count;
            foreach (var t in order.OrderBy(t => t.Item1))
                try { t.Item2.DisplayIndex = Math.Max(0, Math.Min(n - 1, t.Item1)); } catch { }
            ColumnFit.Normalize(ProcGrid);
        }

        void SaveColumns()
        {
            AppSettings.HiddenCols = string.Join(",", ProcGrid.Columns.Where(c => c.Visibility != Visibility.Visible && ColKey(c).Length > 0).Select(ColKey));
            AppSettings.ColLayout = string.Join(";", ProcGrid.Columns.Where(c => ColKey(c).Length > 0).Select(c =>
                ColKey(c) + ":" + c.DisplayIndex + ":" + (c.ActualWidth > 0 ? c.ActualWidth.ToString("0", Inv) : "")));
            AppSettings.Save();
        }

        void ResetColumns()
        {
            AppSettings.HiddenCols = AppSettings.DefaultHidden;
            AppSettings.ColLayout = "";
            if (colDefaults != null)
            {
                foreach (var col in ProcGrid.Columns)
                {
                    Tuple<int, DataGridLength> d;
                    if (colDefaults.TryGetValue(ColKey(col), out d)) col.Width = d.Item2;
                }
                foreach (var kv in colDefaults.OrderBy(k => k.Value.Item1))
                {
                    var col = ProcGrid.Columns.FirstOrDefault(c => ColKey(c) == kv.Key);
                    if (col != null) try { col.DisplayIndex = kv.Value.Item1; } catch { }
                }
            }
            ApplyColumns();
            AppSettings.Save();
        }

        void ProcGrid_ColumnReordered(object sender, DataGridColumnEventArgs e) { SaveColumns(); }

        void Columns_Click(object sender, RoutedEventArgs e)
        {
            if (MenuToggled(sender)) return;
            ShowColumnMenu((UIElement)sender, PlacementMode.Bottom);
        }

        // Sütun seçici: menü açık kalır, uzun liste kaydırılır, en az bir veri sütunu görünür kalır
        // Açılır menü düğmeleri ("Sütunlar ▾"): menü açıkken düğmeye yeniden basınca menü kapanır, baştan açılmaz.
        // Menü dışına basmak menüyü fare basıldığı anda kapatır, ardından düğmenin Click'i gelir; bu yüzden aynı düğmeden
        // az önce kapanan menü yeniden açılmaz.
        static ContextMenu menuOpen;
        static object menuOwner;
        static DateTime menuClosedAt;
        static void TrackMenu(ContextMenu cm, object target)
        {
            menuOpen = cm;
            cm.Closed += (a, b) =>
            {
                menuOwner = target;
                menuClosedAt = DateTime.UtcNow;
                if (menuOpen == cm) menuOpen = null;
            };
        }
        static bool MenuToggled(object target)
        {
            if (menuOpen != null && menuOpen.IsOpen && menuOpen.PlacementTarget == target) { menuOpen.IsOpen = false; return true; }
            if (menuOwner == target && (DateTime.UtcNow - menuClosedAt).TotalMilliseconds < 400) { menuOwner = null; return true; }
            return false;
        }

        void ShowColumnMenu(UIElement target, PlacementMode mode)
        {
            var cm = new ContextMenu { PlacementTarget = target, Placement = mode, MaxHeight = 560 };
            cm.Items.Add(new MenuItem { Header = Loc.L("Görüntülenecek sütunlar"), IsEnabled = false, FontWeight = FontWeights.SemiBold });
            cm.Items.Add(new Separator());
            var checks = new List<MenuItem>();
            foreach (var col in ProcGrid.Columns.OrderBy(c => c.DisplayIndex))
            {
                if (ColKey(col) == "Name" || ColKey(col).Length == 0) continue;
                var mi = new MenuItem
                {
                    Header = Loc.T(Convert.ToString(col.Header)),
                    IsCheckable = true,
                    IsChecked = col.Visibility == Visibility.Visible,
                    Tag = col,
                    StaysOpenOnClick = true
                };
                mi.Click += (a, b) =>
                {
                    var m = (MenuItem)a;
                    var c = (DataGridColumn)m.Tag;
                    c.Visibility = m.IsChecked ? Visibility.Visible : Visibility.Collapsed;
                    SaveColumns();
                };
                checks.Add(mi);
                cm.Items.Add(mi);
            }
            cm.Items.Add(new Separator());
            var all = new MenuItem { Header = Loc.L("Tümünü göster"), StaysOpenOnClick = true };
            all.Click += (a, b) =>
            {
                foreach (var mi in checks) { mi.IsChecked = true; ((DataGridColumn)mi.Tag).Visibility = Visibility.Visible; }
                SaveColumns();
            };
            cm.Items.Add(all);
            var reset = new MenuItem { Header = Loc.L("Varsayılan sütunlara dön") };
            reset.Click += (a, b) => ResetColumns();
            cm.Items.Add(reset);
            TrackMenu(cm, target);
            cm.IsOpen = true;
        }

        // ---- Diğer tablolarda sütun seçici (başlığa sağ tık ya da "Sütunlar" düğmesi) ----
        DataGrid[] OtherGrids() { return new[] { HistGrid, ServiceGrid, StartupGrid, UserGrid, NetGrid }; }

        void HookGridHeaders()
        {
            foreach (var g in OtherGrids())
            {
                var grid = g;
                grid.PreviewMouseRightButtonUp += (s, e) =>
                {
                    var h = FindParent<DataGridColumnHeader>(e.OriginalSource as DependencyObject);
                    if (h == null || h.Column == null) return;
                    e.Handled = true;
                    ShowGridColumnMenu(grid, h);
                };
            }
            ApplyGridHidden();
        }

        void GridCols_Click(object sender, RoutedEventArgs e)
        {
            if (MenuToggled(sender)) return;
            var fe = (FrameworkElement)sender;
            var g = FindName((string)fe.Tag) as DataGrid;
            if (g != null) ShowGridColumnMenu(g, fe);
        }

        void ShowGridColumnMenu(DataGrid g, UIElement target)
        {
            var cm = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom, MaxHeight = 520 };
            cm.Items.Add(new MenuItem { Header = Loc.L("Görüntülenecek sütunlar"), IsEnabled = false, FontWeight = FontWeights.SemiBold });
            cm.Items.Add(new Separator());
            var checks = new List<MenuItem>();
            for (int i = 1; i < g.Columns.Count; i++)                 // ilk sütun (ad) hep görünür
            {
                var col = g.Columns[i];
                string h = Convert.ToString(col.Header);
                if (string.IsNullOrWhiteSpace(h)) continue;
                var mi = new MenuItem { Header = h, IsCheckable = true, IsChecked = col.Visibility == Visibility.Visible, Tag = col, StaysOpenOnClick = true };
                mi.Click += (a, b) =>
                {
                    var m = (MenuItem)a;
                    ((DataGridColumn)m.Tag).Visibility = m.IsChecked ? Visibility.Visible : Visibility.Collapsed;
                    SaveGridHidden();
                };
                checks.Add(mi);
                cm.Items.Add(mi);
            }
            cm.Items.Add(new Separator());
            var all = new MenuItem { Header = Loc.L("Tümünü göster"), StaysOpenOnClick = true };
            all.Click += (a, b) =>
            {
                foreach (var mi in checks) { mi.IsChecked = true; ((DataGridColumn)mi.Tag).Visibility = Visibility.Visible; }
                SaveGridHidden();
            };
            cm.Items.Add(all);
            TrackMenu(cm, target);
            cm.IsOpen = true;
        }

        void SaveGridHidden()
        {
            var parts = new List<string>();
            foreach (var g in OtherGrids())
            {
                var idx = new List<string>();
                for (int i = 1; i < g.Columns.Count; i++) if (g.Columns[i].Visibility != Visibility.Visible) idx.Add(i.ToString());
                if (idx.Count > 0) parts.Add(g.Name + ":" + string.Join(",", idx));
            }
            AppSettings.GridHidden = string.Join(";", parts);
            AppSettings.Save();
        }

        void ApplyGridHidden()
        {
            var hid = new Dictionary<string, HashSet<int>>();
            foreach (var part in (AppSettings.GridHidden ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split(':');
                if (kv.Length != 2) continue;
                var set = new HashSet<int>();
                foreach (var n in kv[1].Split(',')) { int k; if (int.TryParse(n, out k)) set.Add(k); }
                hid[kv[0]] = set;
            }
            foreach (var g in OtherGrids())
            {
                HashSet<int> set;
                hid.TryGetValue(g.Name, out set);
                for (int i = 1; i < g.Columns.Count; i++)
                    g.Columns[i].Visibility = set != null && set.Contains(i) ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        // ---- Yeni menü işlemleri ----
        void ToggleDetails_Click(object sender, RoutedEventArgs e)
        {
            var it = Sel;
            if (it != null) SetDetails(it, !it.ShowDetails);
        }

        void SwitchTo_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            if (s.Hwnd == IntPtr.Zero)
            {
                StatusText.Text = Loc.T("Bu işlemin görünür bir penceresi yok.");
                findMsgUntil = DateTime.UtcNow.AddSeconds(3);
                return;
            }
            if (Native.IsIconic(s.Hwnd)) Native.ShowWindow(s.Hwnd, 9);
            Native.SetForegroundWindow(s.Hwnd);
            if (AppSettings.MinOnUse) WindowState = WindowState.Minimized;     // Görev Yöneticisi'ndeki "kullanınca küçült"
        }

        async void GoServices_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            int pid = s.Pid;
            GoPage("svc");
            await LoadServicesAsync();          // ilk açılışta liste henüz boştu: "bulunamadı" hatası buradan geliyordu
            SvcSearch.Text = "";
            var hit = svcItems.FirstOrDefault(x => x.Pid == pid);
            if (hit != null)
            {
                ServiceGrid.SelectedItem = hit;
                ServiceGrid.ScrollIntoView(hit);
            }
            else
            {
                StatusText.Text = Loc.T("Bu işleme ait hizmet bulunamadı.");
                findMsgUntil = DateTime.UtcNow.AddSeconds(3);
            }
        }

        void Modules_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            try
            {
                var lines = new List<string>();
                using (var p = Process.GetProcessById(s.Pid))
                    foreach (ProcessModule m in p.Modules)
                    {
                        string v = "";
                        try { v = m.FileVersionInfo.FileVersion ?? ""; } catch { }
                        lines.Add(m.ModuleName + "\t" + v + "\t" + m.FileName);
                    }
                var w = new Window
                {
                    Title = s.Name + " – " + Loc.T("Yüklü modüller") + " (" + lines.Count + ")",
                    Width = 900,
                    Height = 560,
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Background = Th.B("Bg")
                };
                var tb = new TextBox
                {
                    Text = string.Join("\n", lines.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)),
                    IsReadOnly = true,
                    FontFamily = new FontFamily("Consolas"),
                    Background = Th.B("CardBg"),
                    Foreground = Th.B("Text2"),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(14),
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                };
                w.Content = tb;
                w.Show();
            }
            catch (Exception ex) { ShowErr(ex, "Modüller okunamadı (yönetici gerekebilir)"); }
        }

        void OpenCmd_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            try
            {
                string dir = string.IsNullOrEmpty(s.Path) ? null : System.IO.Path.GetDirectoryName(s.Path);
                Process.Start(new ProcessStartInfo("cmd.exe") { WorkingDirectory = dir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), UseShellExecute = true });
            }
            catch (Exception ex) { ShowErr(ex, "Açılamadı"); }
        }

        void CopyName_Click(object sender, RoutedEventArgs e) { var s = Sel; if (s != null) Copy(s.Name); }

        void CopyCmd_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s != null) Copy(string.IsNullOrEmpty(s.Cmd) ? (s.Path ?? "") : s.Cmd);
        }

        void CopyRow_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            var parts = new List<string>();
            foreach (var c in ProcGrid.Columns.Where(x => x.Visibility == Visibility.Visible).OrderBy(x => x.DisplayIndex))
            {
                string h = Convert.ToString(c.Header);
                string v = "";
                var tc = c as DataGridTextColumn;
                if (tc != null)
                {
                    var b = tc.Binding as Binding;
                    if (b != null)
                    {
                        var pi = typeof(ProcessItem).GetProperty(b.Path.Path);
                        if (pi != null) v = Convert.ToString(pi.GetValue(s));
                    }
                }
                else if (ColKey(c) == "Name") v = s.Name;
                else if (ColKey(c) == "Cpu") v = s.Cpu.ToString("0.0");
                else if (ColKey(c) == "MemMb") v = s.MemMb.ToString("0.0");
                else if (ColKey(c) == "IoMbs") v = s.IoMbs.ToString("0.00");
                parts.Add(Loc.T(h) + ": " + v);
            }
            Copy(string.Join("   ", parts));
        }

        // Yeni görev çalıştır (Ctrl+N)
        void RunNew_Click(object sender, RoutedEventArgs e)
        {
            var w = new Window
            {
                Title = Loc.T("Yeni görev çalıştır"),
                Width = 480,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Th.B("Bg"),
                ShowInTaskbar = false
            };
            var sp = new StackPanel { Margin = new Thickness(20) };
            sp.Children.Add(new TextBlock
            {
                Text = Loc.T("Açmak istediğin program, klasör ya da belge adını yaz:"),
                Foreground = Th.B("Text2"),
                Margin = new Thickness(0, 0, 0, 10),
                TextWrapping = TextWrapping.Wrap
            });
            var box = new TextBox { Padding = new Thickness(8, 6, 8, 6), FontSize = 14 };
            sp.Children.Add(box);
            var adm = new CheckBox
            {
                Content = Loc.T("Bu görevi yönetici ayrıcalıklarıyla oluştur"),
                Margin = new Thickness(0, 12, 0, 0),
                Foreground = Th.B("Text2")
            };
            sp.Children.Add(adm);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var ok = new Button { Content = Loc.T("Çalıştır"), Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var browse = new Button { Content = Loc.T("Gözat…"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = Loc.T("İptal"), Padding = new Thickness(14, 6, 14, 6), IsCancel = true };
            row.Children.Add(ok); row.Children.Add(browse); row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            browse.Click += (a, b) =>
            {
                var d = new OpenFileDialog { Filter = Loc.T("Programlar") + "|*.exe;*.bat;*.cmd;*.msc;*.lnk|" + Loc.T("Tümü") + "|*.*" };
                if (d.ShowDialog(w) == true) box.Text = d.FileName;
            };
            ok.Click += (a, b) =>
            {
                string cmd = box.Text.Trim();
                if (cmd.Length == 0) return;
                try
                {
                    var psi = new ProcessStartInfo(cmd) { UseShellExecute = true };
                    if (adm.IsChecked == true) psi.Verb = "runas";
                    Process.Start(psi);
                    w.Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(w, ex.Message, Loc.T("Başlatılamadı"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            w.Loaded += (a, b) => box.Focus();
            w.ShowDialog();
        }

        // ======================= UYGULAMA GEÇMİŞİ =======================
        DateTime histSince = DateTime.Now;

        // Her saniye yeniden ayrılmasın diye tekrar kullanılan tablolar (3.21.4: eskiden her ölçümde iki sözlük ve
        // işlem adı başına yeni bir dizi ayrılıyordu; saniyede ~250 dizi çöp toplayıcıya gidiyordu)
        readonly Dictionary<string, double[]> histTick = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> histPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Stack<double[]> histPool = new Stack<double[]>();

        void AccumulateHist(Snapshot s)
        {
            // [0] cpu sn, [1] okuma MB, [2] yazma MB, [3] gönderilen MB, [4] alınan MB, [5] bellek toplamı, [6] adet
            var tick = histTick;
            var paths = histPaths;
            foreach (var arr in tick.Values) histPool.Push(arr);
            tick.Clear();
            paths.Clear();
            foreach (var x in s.Samples)
            {
                double[] a;
                if (!tick.TryGetValue(x.Name, out a))
                {
                    if (histPool.Count > 0) { a = histPool.Pop(); Array.Clear(a, 0, a.Length); }
                    else a = new double[7];
                    tick[x.Name] = a;
                }
                a[0] += x.Cpu / 100.0 * cores * s.Dt;
                a[1] += x.ReadBps * s.Dt / 1048576.0;
                a[2] += x.WriteBps * s.Dt / 1048576.0;
                a[3] += x.NetSent * s.Dt / 1048576.0;
                a[4] += x.NetRecv * s.Dt / 1048576.0;
                a[5] += x.MemMb;
                a[6] += 1;
                if (!string.IsNullOrEmpty(x.Path) && !paths.ContainsKey(x.Name)) paths[x.Name] = x.Path;
                ImageSource ic;
                if (!histIcons.TryGetValue(x.Name, out ic) || ic == null) histIcons[x.Name] = x.Icon;
            }
            long now = DateTime.UtcNow.Ticks;
            foreach (var kv in tick)
            {
                HistAcc h;
                if (!histAcc.TryGetValue(kv.Key, out h)) { h = new HistAcc { FirstSeen = now }; histAcc[kv.Key] = h; }
                h.CpuSec += kv.Value[0];
                h.ReadMb += kv.Value[1];
                h.WriteMb += kv.Value[2];
                h.NetSentMb += kv.Value[3];
                h.NetRecvMb += kv.Value[4];
                if (kv.Value[5] > h.PeakMemMb) h.PeakMemMb = kv.Value[5];
                h.Running = (int)kv.Value[6];
                h.LastSeen = now;
                string pth;
                if (paths.TryGetValue(kv.Key, out pth)) h.Path = pth;
            }
            foreach (var kv in histAcc)
                if (!tick.ContainsKey(kv.Key)) kv.Value.Running = 0;
        }

        static string HistLast(HistAcc h)
        {
            if (h.Running > 0) return Loc.T("Şimdi");
            try { return new DateTime(h.LastSeen, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm"); }
            catch { return ""; }
        }

        void SyncHist()
        {
            foreach (var kv in histAcc)
            {
                HistItem hi;
                if (!histMap.TryGetValue(kv.Key, out hi))
                {
                    ImageSource ic;
                    histIcons.TryGetValue(kv.Key, out ic);
                    if (ic == null) ic = Icons.Get(kv.Value.Path, kv.Key);
                    hi = new HistItem { Name = kv.Key, Icon = ic, Path = kv.Value.Path };
                    histMap[kv.Key] = hi;
                    histItems.Add(hi);
                }
                hi.CpuSec = Math.Round(kv.Value.CpuSec, 1);
                hi.ReadMb = Math.Round(kv.Value.ReadMb, 1);
                hi.WriteMb = Math.Round(kv.Value.WriteMb, 1);
                hi.SentMb = Math.Round(kv.Value.NetSentMb, 1);
                hi.RecvMb = Math.Round(kv.Value.NetRecvMb, 1);
                hi.PeakMem = Math.Round(kv.Value.PeakMemMb, 0);
                hi.Running = kv.Value.Running;
                hi.Last = HistLast(kv.Value);
                if (string.IsNullOrEmpty(hi.Path) && !string.IsNullOrEmpty(kv.Value.Path)) hi.Path = kv.Value.Path;
            }

            HsApps.Text = histAcc.Count.ToString();
            HsRun.Text = histAcc.Values.Count(x => x.Running > 0) + " " + Loc.T("çalışıyor");
            double cpu = histAcc.Values.Sum(x => x.CpuSec);
            HsCpu.Text = cpu >= 3600 ? string.Format("{0:0.0} {1}", cpu / 3600, Loc.T("sa")) : cpu >= 60 ? string.Format("{0:0.0} {1}", cpu / 60, Loc.T("dk")) : string.Format("{0:0} {1}", cpu, Loc.T("sn"));
            HsDisk.Text = Fmt.Bytes(histAcc.Values.Sum(x => x.ReadMb + x.WriteMb) * 1048576.0);
            HsNet.Text = NetMon.Running ? Fmt.Bytes(histAcc.Values.Sum(x => x.NetSentMb + x.NetRecvMb) * 1048576.0) : "—";
            HsSince.Text = histSince.ToString("dd.MM HH:mm");
        }

        bool FilterHist(object o)
        {
            var h = (HistItem)o;
            if (HistOnlyRun != null && HistOnlyRun.IsChecked == true && h.Running <= 0) return false;
            string q = HistSearch == null ? "" : HistSearch.Text;
            if (string.IsNullOrWhiteSpace(q)) return true;
            return h.Name.IndexOf(q.Trim(), StringComparison.OrdinalIgnoreCase) >= 0
                || (h.Path ?? "").IndexOf(q.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void HistSearch_Changed(object sender, TextChangedEventArgs e)
        {
            HistSearchHint.Visibility = string.IsNullOrEmpty(HistSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (histView != null) histView.Refresh();
        }

        void HistFilter_Changed(object sender, RoutedEventArgs e)
        {
            if (histView != null) histView.Refresh();
        }

        HistItem HistSel { get { return HistGrid.SelectedItem as HistItem; } }

        void HistGo_Click(object sender, RoutedEventArgs e)
        {
            var h = HistSel;
            if (h == null) return;
            GoPage("proc");
            SearchBox.Text = h.Name;
        }

        void HistOpenLoc_Click(object sender, RoutedEventArgs e)
        {
            var h = HistSel;
            if (h == null || string.IsNullOrEmpty(h.Path) || !File.Exists(h.Path)) return;
            try { Process.Start("explorer.exe", "/select,\"" + h.Path + "\""); } catch { }
        }

        void HistCopy_Click(object sender, RoutedEventArgs e)
        {
            var h = HistSel;
            if (h != null) Copy(h.Name);
        }

        void HistRemove_Click(object sender, RoutedEventArgs e)
        {
            var h = HistSel;
            if (h == null) return;
            histAcc.Remove(h.Name);
            histMap.Remove(h.Name);
            histItems.Remove(h);
            SyncHist();
        }

        void HistReset_Click(object sender, RoutedEventArgs e)
        {
            if (MsgShow(this, "Tüm uygulama geçmişi silinsin mi?", "Onay", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            histAcc.Clear();
            histMap.Clear();
            histItems.Clear();
            histSince = DateTime.Now;
            try { if (File.Exists(AppSettings.HistPath)) File.Delete(AppSettings.HistPath); } catch { }
            SyncHist();
        }

        void HistExport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "nabiz-uygulama-gecmisi.csv" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(";", new[] { "Uygulama", "Durum", "CPU süresi (sn)", "Disk okuma (MB)", "Disk yazma (MB)", "Ağ gönderilen (MB)", "Ağ alınan (MB)", "En yüksek bellek (MB)", "Son görülme", "Yol" }.Select(Loc.T).Select(Csv)));
                foreach (HistItem h in histView)
                    sb.AppendLine(string.Join(";", new[]
                    {
                        h.Name, h.State, h.CpuSec.ToString("0.0"), h.ReadMb.ToString("0.0"), h.WriteMb.ToString("0.0"),
                        h.SentMb.ToString("0.0"), h.RecvMb.ToString("0.0"), h.PeakMem.ToString("0"), h.Last, h.Path ?? ""
                    }.Select(Csv)));
                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                StatusText.Text = Loc.T("Dışa aktarıldı: ") + dlg.FileName;
                findMsgUntil = DateTime.UtcNow.AddSeconds(4);
            }
            catch (Exception ex) { ShowErr(ex, "Dışa aktarılamadı"); }
        }

        // history.txt: her satır  ad \t yol \t cpu \t okuma \t yazma \t gönderilen \t alınan \t bellek \t ilk \t son
        void SaveHistFile()
        {
            if (!AppSettings.HistSave) return;
            var sb = new StringBuilder();
            sb.AppendLine("#since\t" + histSince.ToBinary());
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var kv in histAcc)
            {
                var h = kv.Value;
                sb.AppendLine(string.Join("\t", new[]
                {
                    kv.Key.Replace('\t', ' '), (h.Path ?? "").Replace('\t', ' '),
                    h.CpuSec.ToString("0.###", ci), h.ReadMb.ToString("0.###", ci), h.WriteMb.ToString("0.###", ci),
                    h.NetSentMb.ToString("0.###", ci), h.NetRecvMb.ToString("0.###", ci), h.PeakMemMb.ToString("0", ci),
                    h.FirstSeen.ToString(ci), h.LastSeen.ToString(ci)
                }));
            }
            File.WriteAllText(AppSettings.HistPath, sb.ToString(), Encoding.UTF8);
        }

        void LoadHistFile()
        {
            if (!AppSettings.HistSave) return;
            try
            {
                if (!File.Exists(AppSettings.HistPath)) return;
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                foreach (string line in File.ReadAllLines(AppSettings.HistPath, Encoding.UTF8))
                {
                    if (line.Length == 0) continue;
                    var f = line.Split('\t');
                    if (f[0] == "#since")
                    {
                        long bin;
                        if (f.Length > 1 && long.TryParse(f[1], out bin)) histSince = DateTime.FromBinary(bin);
                        continue;
                    }
                    if (f.Length < 10) continue;
                    var h = new HistAcc { Path = f[1] };
                    double d;
                    long l;
                    if (double.TryParse(f[2], System.Globalization.NumberStyles.Float, ci, out d)) h.CpuSec = d;
                    if (double.TryParse(f[3], System.Globalization.NumberStyles.Float, ci, out d)) h.ReadMb = d;
                    if (double.TryParse(f[4], System.Globalization.NumberStyles.Float, ci, out d)) h.WriteMb = d;
                    if (double.TryParse(f[5], System.Globalization.NumberStyles.Float, ci, out d)) h.NetSentMb = d;
                    if (double.TryParse(f[6], System.Globalization.NumberStyles.Float, ci, out d)) h.NetRecvMb = d;
                    if (double.TryParse(f[7], System.Globalization.NumberStyles.Float, ci, out d)) h.PeakMemMb = d;
                    if (long.TryParse(f[8], out l)) h.FirstSeen = l;
                    if (long.TryParse(f[9], out l)) h.LastSeen = l;
                    histAcc[f[0]] = h;
                }
                SyncHist();
            }
            catch { }
        }

        // ======================= KULLANICILAR =======================
        // Windows'un kendi hesapları (hizmetler, sürücü ana bilgisayarı, masaüstü yöneticisi, erişilemeyen sistem işlemleri)
        static bool IsSystemAccount(string u)
        {
            if (string.IsNullOrEmpty(u)) return true;
            string n = u.Contains("\\") ? u.Substring(u.LastIndexOf('\\') + 1) : u;
            return n.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase)
                || n.Equals("LOCAL SERVICE", StringComparison.OrdinalIgnoreCase)
                || n.Equals("NETWORK SERVICE", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("UMFD-", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("DWM-", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("Font Driver Host", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("Window Manager", StringComparison.OrdinalIgnoreCase);
        }

        static string SystemAccountDesc(string u)
        {
            if (string.IsNullOrEmpty(u)) return "Korumalı sistem işlemleri (hesabı okunamadı)";
            if (u.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase)) return "Windows çekirdeği ve en yetkili hizmetler";
            if (u.IndexOf("LOCAL SERVICE", StringComparison.OrdinalIgnoreCase) >= 0) return "Ağa erişmeyen Windows hizmetleri";
            if (u.IndexOf("NETWORK SERVICE", StringComparison.OrdinalIgnoreCase) >= 0) return "Ağ kullanan Windows hizmetleri";
            if (u.StartsWith("UMFD-", StringComparison.OrdinalIgnoreCase)) return "Yazı tipi sürücüsü (oturum başına bir tane)";
            if (u.StartsWith("DWM-", StringComparison.OrdinalIgnoreCase)) return "Masaüstü pencere yöneticisi (ekran çizimi)";
            return "Windows hesabı";
        }

        void UserSys_Changed(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            AppSettings.UserSys = UserSysChk.IsChecked == true;
            AppSettings.Save();
            if (lastSnap != null) SyncUsers(lastSnap);
        }

        void SyncUsers(Snapshot s)
        {
            string me = Environment.UserName;
            bool split = AppSettings.UserSys;
            string sysKey = Loc.T("Windows (sistem)");
            Func<string, string> keyOf = u =>
            {
                if (IsSystemAccount(u)) return split ? (string.IsNullOrEmpty(u) ? Loc.T("(bilinmiyor)") : u) : sysKey;
                return u;
            };
            var groups = s.Samples.GroupBy(x => keyOf(x.User)).ToList();
            var seen = new HashSet<string>();
            foreach (var g in groups)
            {
                seen.Add(g.Key);
                UserRow ur;
                if (!userMap.TryGetValue(g.Key, out ur))
                {
                    bool sys = g.Key == sysKey || IsSystemAccount(g.Key) || g.Key == Loc.T("(bilinmiyor)");
                    ur = new UserRow { Name = g.Key, IsSys = sys };
                    userMap[g.Key] = ur;
                    userRows.Add(ur);
                }
                ur.Count = g.Count();
                ur.Cpu = Math.Round(g.Sum(x => x.Cpu), 1);
                ur.MemMb = Math.Round(g.Sum(x => x.MemMb), 0);
                ur.DiskBps = g.Sum(x => x.IoBps);
                ur.NetBps = g.Sum(x => x.NetSent + x.NetRecv);
                Sample top = null;
                foreach (var x in g) if (top == null || x.Cpu > top.Cpu) top = x;
                ur.Top = top == null ? "" : string.Format("{0}  (%{1:0.0})", top.Name, top.Cpu);
                if (ur.IsSys)
                    ur.Desc = g.Key == sysKey
                        ? Loc.T("Hizmetler, SYSTEM, DWM, UMFD ve korumalı işlemler bir arada")
                        : Loc.T(SystemAccountDesc(g.Key == Loc.T("(bilinmiyor)") ? "" : g.Key));
                else
                {
                    var sess = g.Select(x => x.Session).Distinct().OrderBy(q => q).ToList();
                    ur.Session = sess.FirstOrDefault(q => q > 0);
                    string who = string.Equals(g.Key, me, StringComparison.OrdinalIgnoreCase) ? Loc.T("Siz") : Loc.T("Başka bir kullanıcı");
                    ur.Desc = who + "  •  " + Loc.T("Oturum") + " " + string.Join(", ", sess);
                }
            }
            foreach (var name in userMap.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                userRows.Remove(userMap[name]);
                userMap.Remove(name);
            }
        }

        // ---- Kullanıcılar sayfası işlemleri (Görev Yöneticisi gibi) ----
        UserRow SelUser { get { return UserGrid.SelectedItem as UserRow; } }

        void UserMenu_Opened(object sender, RoutedEventArgs e)
        {
            var u = SelUser;
            bool real = u != null && !u.IsSys && u.Session > 0;
            MiUserDisc.IsEnabled = real;
            MiUserOff.IsEnabled = real;
        }

        void UserProcs_Click(object sender, RoutedEventArgs e)
        {
            var u = SelUser;
            if (u == null) return;
            NavProc.IsChecked = true;
            SearchBox.Text = u.IsSys && u.Name == Loc.T("Windows (sistem)") ? "SYSTEM" : u.Name;
            SearchBox.Focus();
        }

        void UserDisconnect_Click(object sender, RoutedEventArgs e)
        {
            var u = SelUser;
            if (u == null || u.Session <= 0) return;
            if (MessageBox.Show(this, string.Format(Loc.T("“{0}” kullanıcısının bağlantısı kesilsin mi? Açık programları çalışmaya devam eder, oturum kilit ekranına döner."), u.Name),
                    Loc.T("Bağlantıyı kes"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!Native.WTSDisconnectSession(IntPtr.Zero, u.Session, false))
                ShowErr(new Win32Exception(Marshal.GetLastWin32Error()), "Bağlantı kesilemedi");
        }

        void UserLogoff_Click(object sender, RoutedEventArgs e)
        {
            var u = SelUser;
            if (u == null || u.Session <= 0) return;
            bool me = string.Equals(u.Name, Environment.UserName, StringComparison.OrdinalIgnoreCase);
            string msg = me
                ? Loc.T("Kendi oturumunuz kapatılacak. Kaydedilmemiş tüm çalışmalarınız kaybolabilir. Devam edilsin mi?")
                : string.Format(Loc.T("“{0}” kullanıcısının oturumu kapatılsın mı? O kullanıcının kaydedilmemiş verileri kaybolabilir."), u.Name);
            if (MessageBox.Show(this, msg, Loc.T("Oturumu kapat"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            if (!Native.WTSLogoffSession(IntPtr.Zero, u.Session, false))
                ShowErr(new Win32Exception(Marshal.GetLastWin32Error()), "Oturum kapatılamadı");
        }

        void UserManage_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:otherusers") { UseShellExecute = true }); }
            catch
            {
                try { Process.Start(new ProcessStartInfo("netplwiz.exe") { UseShellExecute = true }); } catch (Exception ex) { ShowErr(ex, "Açılamadı"); }
            }
        }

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
            if (sl.GpuTemps != null)
                foreach (var gt in sl.GpuTemps)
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
                    t.Val.Text = string.Format("%{0:0}", ds.Max(x => x.Active));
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
                c.Val.Text = string.Format("%{0:0}", d.Active);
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
                    return (a, b, n) => AgoText(n) + "\n" + Loc.T("İşlemci") + ":  %" + a.ToString("0")
                                        + (double.IsNaN(b) ? "" : "\n" + Loc.T("Çekirdek süresi") + ":  %" + b.ToString("0"));
                case "ram":
                    return (a, b, n) =>
                    {
                        var s = lastSnap;
                        string gb = s != null && s.MemTotalGb > 0 ? "   (" + (a / 100.0 * s.MemTotalGb).ToString("0.0") + " GB)" : "";
                        return AgoText(n) + "\n" + Loc.T("Bellek") + ":  %" + a.ToString("0") + gb;
                    };
                case "gpu":
                    return (a, b, n) => AgoText(n) + "\nGPU:  %" + a.ToString("0");
                case "disk":
                    return (a, b, n) => AgoText(n) + "\n" + Loc.T("Okuma") + ":  " + Fmt.Rate(a * 1048576.0)
                                        + (double.IsNaN(b) ? "" : "\n" + Loc.T("Yazma") + ":  " + Fmt.Rate(b * 1048576.0));
                case "net":
                    return (a, b, n) => AgoText(n) + "\n↓ " + Loc.T("İndirme") + ":  " + Fmt.NetRate(a * 1024.0)
                                        + (double.IsNaN(b) ? "" : "\n↑ " + Loc.T("Yükleme") + ":  " + Fmt.NetRate(b * 1024.0));
                default: return null;
            }
        }

        async void LoadMonitors()
        {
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
                res.Add(new[] { a.Name, a.Pid.ToString(), string.Format("%{0:0.0}", a.Cpu), Fmt.Bytes(a.MemMb * 1048576.0), Fmt.Rate(a.IoBps) });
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
                    DetValue.Text = string.Format("%{0:0}", s.Cpu);
                    kv.Add(KW("İşlemci", h != null && h.CpuName.Length > 0 ? h.CpuName : (cpuName.Length > 0 ? cpuName : "Bilinmiyor"), 352));
                    kv.Add(K("Kullanım", string.Format("%{0:0}", s.Cpu)));
                    kv.Add(K("Çekirdek (kernel) süresi", string.Format("%{0:0}", s.CpuKernel)));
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
                    DetValue.Text = string.Format("%{0:0}   ({1:0.0} / {2:0.0} GB)", s.MemPct, s.MemUsedGb, s.MemTotalGb);
                    kv.Add(K("Kullanılan", string.Format("{0:0.0} GB", s.MemUsedGb)));
                    kv.Add(K("Kullanılabilir", string.Format("{0:0.0} GB", s.MemAvailGb)));
                    kv.Add(K("Toplam", string.Format("{0:0.0} GB", s.MemTotalGb)));
                    kv.Add(K("Kullanım oranı", string.Format("%{0:0}", s.MemPct)));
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
                    DetValue.Text = gpuKnown ? string.Format("%{0:0}", g) : Loc.T("Ölçülüyor…");
                    if (h != null) kv.Add(KW("GPU", h.GpuName, 352));
                    kv.Add(K("Kullanım", gpuKnown ? string.Format("%{0:0}", g) : "—"));
                    // Ölçüm kaynağı: NVIDIA'da sürücü (Afterburner / GPU-Z ile aynı), diğerlerinde Windows sayaçları
                    kv.Add(K("Ölçüm kaynağı", sl.GpuSource == "nvidia" ? "NVIDIA sürücüsü (NVML)" : "Windows GPU sayaçları"));
                    if (sl.GpuTempC > 0) kv.Add(K("GPU sıcaklığı", string.Format("{0:0} °C", sl.GpuTempC)));
                    if (sl.GpuFanRpm > 0) kv.Add(K("Fan hızı", sl.GpuFanRpm + " rpm"));
                    if (sl.GpuTemps != null && sl.GpuTemps.Count(gc => gc.TempC > 0) > 1)
                        foreach (var gq in sl.GpuTemps) if (gq.TempC > 0) kv.Add(KW(gq.Name, TempText(gq.TempC), 352));
                    if (sl.GpuMemUsedGb >= 0) kv.Add(K("Kullanılan GPU belleği", string.Format("{0:0.00} GB", sl.GpuMemUsedGb)));
                    if (sl.GpuSharedUsedGb >= 0) kv.Add(K("Kullanılan paylaşılan bellek", string.Format("{0:0.00} GB", sl.GpuSharedUsedGb)));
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
                        a.Name, a.Pid.ToString(), string.Format("%{0:0.0}", sl.GpuByPid[a.Pid]),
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
                        DetValue.Text = string.Format("%{0:0}", one.Active);
                        kv.Add(K("Etkin süre", string.Format("%{0:0}", one.Active)));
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
                        // (Windows olay izlemesinden, disk başına; yönetici izni gerekir)
                        DiskMon.Use();
                        int dmState = DiskMon.State;
                        hdr = Hdr("İşlem", "PID", "Okuma", "Yazma", "Toplam okunan", "Toplam yazılan");
                        if (dmState == 2)
                        {
                            var dmRows = new List<DiskMon.Stat>();
                            foreach (var dms in DiskMon.Last)
                                if (dms.Disk == one.Index && map.ContainsKey(dms.Pid)) dmRows.Add(dms);
                            dmRows.Sort((dmA, dmB) =>
                            {
                                int dmC = (dmB.R + dmB.W).CompareTo(dmA.R + dmA.W);
                                return dmC != 0 ? dmC : (dmB.TotR + dmB.TotW).CompareTo(dmA.TotR + dmA.TotW);
                            });
                            int dmTake = Math.Min(dmRows.Count, Math.Max(AppSettings.TopN, 20));
                            rows = new List<string[]>(dmTake);
                            for (int dmI = 0; dmI < dmTake; dmI++)
                            {
                                var dmS = dmRows[dmI];
                                rows.Add(new[] { map[dmS.Pid].Name, dmS.Pid.ToString(), Fmt.Rate(dmS.R), Fmt.Rate(dmS.W), Fmt.Bytes(dmS.TotR), Fmt.Bytes(dmS.TotW) });
                            }
                            if (dmRows.Count > 0 && dmRows[0].R + dmRows[0].W >= 1024)
                                kv.Add(KW("En çok kullanan", map[dmRows[0].Pid].Name + "  (" + Fmt.Rate(dmRows[0].R + dmRows[0].W) + ")", 352));
                            tableTitle = "BU DİSKİ EN ÇOK KULLANAN İŞLEMLER";
                            NetNote.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            // İzin yok / Windows olay vermiyor: işlemlerin tüm disklerdeki toplam G/Ç'si (diske göre ayrılamaz)
                            rows = TopSamples(s.Samples, a => a.ReadBps + a.WriteBps, Math.Max(AppSettings.TopN, 20), a => a.ReadBps + a.WriteBps > 0)
                                .Select(a => new[] { a.Name, a.Pid.ToString(), Fmt.Rate(a.ReadBps), Fmt.Rate(a.WriteBps), "—", "—" }).ToList();
                            tableTitle = "EN ÇOK G/Ç YAPAN İŞLEMLER (TÜM DİSKLER)";
                            NetNote.Visibility = Visibility.Visible;
                            NetNoteBtn.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;
                            NetNoteText.Text = !isAdmin ? Loc.T(DiskNoteUser)
                                : dmState == 1 ? Loc.T("Disk izleme başlatılıyor…")
                                : dmState == 3 ? Loc.T("Windows disk olaylarını vermedi; işlemlerin tüm disklerdeki toplam G/Ç'si gösteriliyor.")
                                : Loc.T("Disk izleme başlatılamadı; işlemlerin tüm disklerdeki toplam G/Ç'si gösteriliyor. Windows'un verdiği hata:") + " " +
                                  (string.IsNullOrEmpty(DiskMon.Error) ? "—" : DiskMon.Error);
                        }
                        break;
                    }
                    v = s.DiskRBps / 1048576.0;
                    v2 = s.DiskWBps / 1048576.0;
                    DetValue.Text = Fmt.Rate(s.IoBps);
                    if (NetNote.Visibility != Visibility.Collapsed) NetNote.Visibility = Visibility.Collapsed;
                    // Birden çok disk varken disk izleme "Tümü"nde de açılır: bir diske tıklayınca işlem listesi hazır olur
                    // (eskiden ancak diske tıklayınca başlıyor, ilk saniyeler boş / geç geliyordu)
                    if (s.Disks != null && s.Disks.Count >= 2) DiskMon.Use();
                    if (sl.DiskActive >= 0) kv.Add(K("Etkin süre", string.Format("%{0:0}", sl.DiskActive)));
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
                            kv.Add(KW(DiskLabel(dd), string.Format("%{0:0}  ·  ", dd.Active) + Loc.T("Okuma") + " " + Fmt.Rate(dd.R) + "  ·  " + Loc.T("Yazma") + " " + Fmt.Rate(dd.W) + ddTemp, 352));
                        }
                    if (h != null)
                        for (int i = 0; i < h.Disks.Count; i++)
                            kv.Add(KW("Disk " + i, h.Disks[i], 352));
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
                        foreach (var cn in netItems.ToList())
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
                            foreach (var xCn in netItems.ToList())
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
                            foreach (var cCn in netItems.ToList())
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
                            foreach (var xCn in netItems.ToList())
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
                   : detailKind == "disk" && detDisk >= 0 ? "disk-proc" : detailKind, hdr, rows);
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
            Func<double> used = () => DetGrid.Columns.Where(c => c.Visibility == Visibility.Visible)
                                                     .Sum(c => c.Width.IsAbsolute ? c.Width.Value : c.MinWidth);
            for (int i = DetGrid.Columns.Count - 1; i >= 1 && used() > avail; i--)
            {
                if (i == detMainCol) continue;
                if (DetGrid.Columns.Count(c => c.Visibility == Visibility.Visible) <= 2) break;
                DetGrid.Columns[i].Visibility = Visibility.Collapsed;
            }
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
            SetDetRowWidth();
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
                // İlk sütun: simge + kalın ad
                var sp = new FrameworkElementFactory(typeof(StackPanel));
                sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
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
            if (detailKind == "disk" && detDisk < 0)            // tek diskte tablo işlem listesidir (sürücü değil)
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
                AddDetItem(cm, "IP adresini kopyala", null, (a, b) => Copy(row[3]), null);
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

        void ShowDriveInfo(bool reset)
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
            var kv = new List<KV>();
            try
            {
                var di = new DriveInfo(root);
                DriveTitle.Text = root + (di.IsReady && di.VolumeLabel.Length > 0 ? "   " + di.VolumeLabel : "");
                string kind = Loc.T(di.DriveType == DriveType.Fixed ? "Sabit disk" : di.DriveType == DriveType.Removable ? "Çıkarılabilir disk" : di.DriveType.ToString());
                DriveSub.Text = kind + (di.IsReady ? "  ·  " + di.DriveFormat : "");
                kv.Add(new KV { Key = Loc.T("Kök yol"), Value = di.RootDirectory.FullName });
                kv.Add(new KV { Key = Loc.T("Tür"), Value = di.DriveType.ToString() });
                if (di.IsReady)
                {
                    kv.Add(new KV { Key = Loc.T("Biçim"), Value = di.DriveFormat });
                    kv.Add(new KV { Key = Loc.T("Toplam"), Value = Fmt.Bytes(di.TotalSize) });
                    kv.Add(new KV { Key = Loc.T("Kullanılan"), Value = Fmt.Bytes(di.TotalSize - di.TotalFreeSpace) });
                    kv.Add(new KV { Key = Loc.T("Boş"), Value = Fmt.Bytes(di.TotalFreeSpace) });
                    kv.Add(new KV { Key = Loc.T("Kullanıcıya açık boş alan"), Value = Fmt.Bytes(di.AvailableFreeSpace) });
                    var lab = new StringBuilder(261); var fs = new StringBuilder(261);
                    uint ser, mc, fl;
                    if (Native.GetVolumeInformation(di.RootDirectory.FullName, lab, 261, out ser, out mc, out fl, fs, 261))
                    {
                        kv.Add(new KV { Key = Loc.T("Birim seri no"), Value = (ser >> 16).ToString("X4") + "-" + (ser & 0xFFFF).ToString("X4") });
                        kv.Add(new KV { Key = Loc.T("Sıkıştırma"), Value = Loc.T((fl & 0x10) != 0 ? "Destekleniyor" : "Yok") });
                        kv.Add(new KV { Key = Loc.T("Şifreleme (EFS)"), Value = Loc.T((fl & 0x20000) != 0 ? "Destekleniyor" : "Yok") });
                        kv.Add(new KV { Key = Loc.T("Salt okunur"), Value = Loc.T((fl & 1) != 0 ? "Evet" : "Hayır") });
                        kv.Add(new KV { Key = Loc.T("En uzun dosya adı"), Value = mc.ToString() });
                    }
                }
                else kv.Add(new KV { Key = Loc.T("Durum"), Value = Loc.T("Hazır değil") });
            }
            catch (Exception ex) { DriveTitle.Text = root; DriveSub.Text = ""; kv.Add(new KV { Key = Loc.T("Hata"), Value = ex.Message }); }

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
            if (wasHidden) Dispatcher.BeginInvoke(new Action(() => { if (DriveCard.Visibility == Visibility.Visible) SizeDriveCard(); }), DispatcherPriority.Loaded);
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
            set("mem", string.Format("{0:0.0} GB  (%{1:0})", s.MemUsedGb, s.MemPct));
            set("proc", s.Samples.Count.ToString());
            set("thr", s.Threads.ToString("N0"));
            set("hnd", s.Handles.ToString("N0"));
            set("bat", s.BatteryPct >= 0 ? string.Format("%{0}  ({1})", s.BatteryPct, Loc.T(s.OnAc ? "prizde" : "pilde")) : "—");
            set("temp", sl.TempC > 0 ? string.Format("{0:0} °C", sl.TempC) : "—");
            set("gputemp", sl.GpuTempC > 0 ? string.Format("{0:0} °C", sl.GpuTempC) : "—");
            set("netmon", NetMonState());
        }

        // ======================= BAŞLANGIÇ UYGULAMALARI =======================
        void StartupRefresh_Click(object sender, RoutedEventArgs e) { LoadStartup(); }

        // Son BIOS süresi (Görev Yöneticisi'ndeki gibi): HKLM\...\Session Manager\Power → FwPOSTTime (ms)
        void ShowBiosTime()
        {
            string t = "—";
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power"))
                {
                    object v = k == null ? null : k.GetValue("FwPOSTTime");
                    if (v is int && (int)v > 0) t = ((int)v / 1000.0).ToString("0.0") + " " + Loc.T("sn");
                }
            }
            catch { }
            BiosText.Text = Loc.T("Son BIOS süresi: ") + t;
        }

        async void LoadStartup()
        {
            ShowBiosTime();
            var cur = StartupGrid.SelectedItem as StartupItem;
            string keep = cur == null ? null : cur.Key;
            try
            {
                var list = await Task.Run(() => ReadStartup());
                startItems.Clear();
                foreach (var it in list) startItems.Add(it);
                if (keep != null)
                {
                    var again = startItems.FirstOrDefault(x => x.Key == keep);
                    if (again != null) StartupGrid.SelectedItem = again;
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = Loc.T("Başlangıç uygulamaları okunamadı: ") + ex.Message;
            }
        }

        List<StartupItem> ReadStartup()
        {
            const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
            var list = new List<StartupItem>();
            AddRun(list, Registry.CurrentUser, run, "Run", "Kullanıcı (kayıt defteri)");
            AddRun(list, Registry.LocalMachine, run, "Run", "Sistem (kayıt defteri)");
            AddRun(list, Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", "Sistem 32 bit (kayıt defteri)");
            AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, "Başlangıç klasörü (kullanıcı)");
            AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, "Başlangıç klasörü (ortak)");

            foreach (var it in list)
            {
                string exe = it.ExePath ?? "";
                it.Icon = Icons.Get(File.Exists(exe) ? exe : "");
                it.Publisher = Publisher(exe);
                it.Impact = Impact(exe);
            }
            return list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static bool IsApproved(RegistryKey hive, string approvedName, string valueName)
        {
            try
            {
                using (var a = hive.OpenSubKey(ApprovedPath + approvedName))
                {
                    var v = a == null ? null : a.GetValue(valueName) as byte[];
                    if (v != null && v.Length > 0 && (v[0] & 1) == 1) return false;
                }
            }
            catch { }
            return true;
        }

        void AddRun(List<StartupItem> list, RegistryKey hive, string sub, string approvedName, string source)
        {
            try
            {
                using (var k = hive.OpenSubKey(sub))
                {
                    if (k == null) return;
                    foreach (var n in k.GetValueNames())
                    {
                        if (string.IsNullOrEmpty(n)) continue;
                        string cmd = Convert.ToString(k.GetValue(n));
                        list.Add(new StartupItem
                        {
                            Key = source + "|" + n,
                            Name = n,
                            Command = cmd,
                            Source = source,
                            Hive = hive,
                            ApprovedName = approvedName,
                            ApprovedValue = n,
                            Enabled = IsApproved(hive, approvedName, n),
                            ExePath = ExtractExe(cmd)
                        });
                    }
                }
            }
            catch { }
        }

        void AddFolder(List<StartupItem> list, string dir, RegistryKey hive, string source)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir))
                {
                    string fn = System.IO.Path.GetFileName(f);
                    if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new StartupItem
                    {
                        Key = source + "|" + fn,
                        Name = System.IO.Path.GetFileNameWithoutExtension(fn),
                        Command = f,
                        Source = source,
                        Hive = hive,
                        ApprovedName = "StartupFolder",
                        ApprovedValue = fn,
                        Enabled = IsApproved(hive, "StartupFolder", fn),
                        ExePath = ResolveLnk(f)
                    });
                }
            }
            catch { }
        }

        static string ExtractExe(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return "";
            string c = Environment.ExpandEnvironmentVariables(cmd.Trim());
            if (c.StartsWith("\""))
            {
                int end = c.IndexOf('"', 1);
                if (end > 1) return c.Substring(1, end - 1);
                return c.Trim('"');
            }
            int i = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (i > 0) return c.Substring(0, i + 4);
            int sp = c.IndexOf(' ');
            return sp > 0 ? c.Substring(0, sp) : c;
        }

        static string ResolveLnk(string file)
        {
            try
            {
                if (!file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return file;
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return file;
                dynamic shell = Activator.CreateInstance(t);
                dynamic sc = shell.CreateShortcut(file);
                string target = sc.TargetPath;
                return string.IsNullOrEmpty(target) ? file : target;
            }
            catch { return file; }
        }

        static string Publisher(string exe)
        {
            try
            {
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return "";
                var vi = FileVersionInfo.GetVersionInfo(exe);
                string c = vi.CompanyName;
                if (string.IsNullOrWhiteSpace(c)) c = vi.ProductName;
                return (c ?? "").Trim();
            }
            catch { return ""; }
        }

        // Tahmini başlangıç etkisi: uygulama çalışıyorsa toplam CPU süresi ve disk I/O'sine bakılır
        string Impact(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return "Ölçülmedi";
            double cpu = 0, io = 0;
            bool found = false;
            foreach (var st in states.Values)
            {
                if (!string.IsNullOrEmpty(st.Path) && string.Equals(st.Path, exe, StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    cpu += st.CpuTicks / 1e7;
                    io += (double)st.Read + (double)st.Write;
                }
            }
            if (!found) return "Ölçülmedi";
            if (cpu > 1.0 || io > 3 * 1048576.0) return "Yüksek";
            if (cpu > 0.3 || io > 300 * 1024.0) return "Orta";
            return "Düşük";
        }

        void SetStartup(StartupItem s, bool enable)
        {
            try
            {
                using (var k = s.Hive.CreateSubKey(ApprovedPath + s.ApprovedName))
                {
                    var data = new byte[12];
                    data[0] = (byte)(enable ? 2 : 3);
                    k.SetValue(s.ApprovedValue, data, RegistryValueKind.Binary);
                }
                s.Enabled = enable;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message + "\n\n" + Loc.T("Sistem girişleri için programı yönetici olarak çalıştır."),
                    Loc.T("Değiştirilemedi"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        StartupItem SelStartup { get { return StartupGrid.SelectedItem as StartupItem; } }

        void ToggleStartup_Click(object sender, RoutedEventArgs e)
        {
            var s = SelStartup;
            if (s != null) SetStartup(s, !s.Enabled);
        }

        void StartupEnable_Click(object sender, RoutedEventArgs e)
        {
            var s = SelStartup;
            if (s != null) SetStartup(s, true);
        }

        void StartupDisable_Click(object sender, RoutedEventArgs e)
        {
            var s = SelStartup;
            if (s != null) SetStartup(s, false);
        }

        void StartupOpenLoc_Click(object sender, RoutedEventArgs e)
        {
            var s = SelStartup;
            if (s == null) return;
            string p = File.Exists(s.ExePath ?? "") ? s.ExePath : s.Command;
            if (!File.Exists(p ?? "")) return;
            try { Process.Start("explorer.exe", "/select,\"" + p + "\""); } catch { }
        }

        void StartupCopy_Click(object sender, RoutedEventArgs e)
        {
            var s = SelStartup;
            if (s != null) Copy(s.Command);
        }

        void StartupWeb_Click(object sender, RoutedEventArgs e)
        {
            var s = SelStartup;
            if (s != null) OpenWeb(s.Name + " startup program");
        }

        // ======================= HİZMETLER =======================
        bool FilterSvc(object o)
        {
            var s = (ServiceItem)o;
            string q = SvcSearch == null ? "" : SvcSearch.Text;
            if (string.IsNullOrWhiteSpace(q)) return true;
            q = q.Trim();
            return s.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (s.DisplayName ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (s.Desc ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (s.Pid > 0 && s.Pid.ToString() == q);
        }

        void SvcSearch_Changed(object sender, TextChangedEventArgs e)
        {
            SvcSearchHint.Visibility = string.IsNullOrEmpty(SvcSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (svcView != null) svcView.Refresh();
        }

        static string SvcStatusTr(ServiceControllerStatus s)
        {
            switch (s)
            {
                case ServiceControllerStatus.Running: return "Çalışıyor";
                case ServiceControllerStatus.Stopped: return "Durdu";
                case ServiceControllerStatus.Paused: return "Duraklatıldı";
                case ServiceControllerStatus.StartPending: return "Başlıyor";
                case ServiceControllerStatus.StopPending: return "Duruyor";
                default: return s.ToString();
            }
        }

        static string StartTypeTr(ServiceStartMode m)
        {
            switch (m)
            {
                case ServiceStartMode.Automatic: return "Otomatik";
                case ServiceStartMode.Manual: return "Elle";
                case ServiceStartMode.Disabled: return "Devre dışı";
                case ServiceStartMode.Boot: return "Önyükleme";
                case ServiceStartMode.System: return "Sistem";
                default: return m.ToString();
            }
        }

        // Aynı anda tek okuma yapılır; bekleyen çağıranlar aynı görevi bekler
        Task svcTask;

        void LoadServices() { LoadServicesAsync(); }

        // Sekmeye geçişte: liste zaten doluysa hemen gösterilir; son okuma 5 sn'den yeniyse yeniden okunmaz
        // (sekmeler arasında hızlı gidip gelirken her seferinde 300 hizmet baştan okunmasın)
        DateTime svcLoadedAt = DateTime.MinValue;
        void LoadServicesSoft()
        {
            if (svcItems.Count > 0 && (DateTime.UtcNow - svcLoadedAt).TotalSeconds < 5) return;
            LoadServicesAsync();
        }

        // Açılıştan birkaç saniye sonra, uygulama boştayken hizmet listesi arka planda hazırlanır;
        // Hizmetler sekmesine ilk tıklayışta liste beklemeden görünür
        async void PreloadServices()
        {
            try
            {
                await Task.Delay(5000);
                if (svcItems.Count == 0 && !HiddenNow) await LoadServicesAsync();
            }
            catch { }
        }

        Task LoadServicesAsync()
        {
            if (svcTask == null || svcTask.IsCompleted) svcTask = LoadServicesCore();
            return svcTask;
        }

        async Task LoadServicesCore()
        {
            try
            {
                var known = new HashSet<string>(svcMap.Keys, StringComparer.OrdinalIgnoreCase);
                var fresh = await Task.Run(() =>
                {
                    var list = new List<ServiceItem>();
                    // Önce doğrudan Hizmet Denetimi Yöneticisi (hızlı: onlarca ms); olmazsa eski yol (WMI)
                    var nat = Native.Services(true);
                    if (nat != null && nat.Count > 0)
                    {
                        foreach (var n in nat)
                        {
                            list.Add(new ServiceItem
                            {
                                Name = n.Name,
                                DisplayName = n.DisplayName,
                                Status = SvcStatusTr((ServiceControllerStatus)n.State),
                                StartType = n.StartType >= 0 ? StartTypeTr((ServiceStartMode)n.StartType) : "",
                                Pid = n.Pid,
                                Path = ExtractExe(n.Path ?? ""),
                                Desc = n.Desc ?? "",
                                RawCmd = n.Path ?? "",
                                RawAccount = n.Account ?? "",
                                RawType = n.Type,
                                HasRaw = n.HasConfig
                            });
                        }
                    }
                    else list = LoadServicesWmi();
                    // Simgeler yalnızca listede henüz olmayan hizmetler için (var olanlar kendi simgesini korur)
                    foreach (var f in list)
                        if (!known.Contains(f.Name))
                            f.Icon = Icons.Get(!string.IsNullOrEmpty(f.Path) && File.Exists(f.Path) ? f.Path : "", f.Name);
                    return list;
                });

                // Yerinde birleştir: seçim, kaydırma konumu ve sıralama korunur
                var names = new HashSet<string>(fresh.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
                // İlk yüklemede (liste boşken) tablo listeden geçici olarak ayrılır, ~300 hizmet eklenip yeniden bağlanır:
                // eskiden her eklemede tablo yeniden ölçülüp çiziliyordu, sayfa geç geliyordu.
                // (3.21'deki "DeferRefresh" yolu, tablo ekleme sırasında listeye eriştiği için hata veriyordu.)
                bool detach = svcItems.Count == 0 && fresh.Count > 20 && ReferenceEquals(ServiceGrid.ItemsSource, svcView);
                if (detach) ServiceGrid.ItemsSource = null;
                try
                {
                foreach (var old in svcItems.Where(o => !names.Contains(o.Name)).ToList())
                {
                    svcItems.Remove(old);
                    svcMap.Remove(old.Name);
                }
                foreach (var f in fresh)
                {
                    ServiceItem ex;
                    if (svcMap.TryGetValue(f.Name, out ex))
                    {
                        ex.Status = f.Status;
                        ex.StartType = f.StartType;
                        ex.DisplayName = f.DisplayName;
                        ex.Pid = f.Pid;
                        if (!string.IsNullOrEmpty(f.Desc)) ex.Desc = f.Desc;
                        if (f.HasRaw) { ex.RawCmd = f.RawCmd; ex.RawAccount = f.RawAccount; ex.RawType = f.RawType; ex.HasRaw = true; }
                    }
                    else
                    {
                        svcMap[f.Name] = f;
                        svcItems.Add(f);
                    }
                }
                }
                finally { if (detach) ServiceGrid.ItemsSource = svcView; }
                svcLoadedAt = DateTime.UtcNow;
                ApplySvcEnglish();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Loc.T("Hizmetler okunamadı"));
            }
        }

        // Ağ uyarısı: yönetici değilken "yönetici olarak başlat"; yönetici olduğu hâlde izleme açılamadıysa
        // Windows'un verdiği hata gösterilir (sebep görünmeden "—" kalmasın)
        const string NetNoteUser = "Uygulama başına ağ hızını (alınan / gönderilen) Windows yalnızca yönetici izniyle verir. Şu an izinsiz okunabilen bağlantı bilgileri gösteriliyor.";
        const string DiskNoteUser = "Bir işlemin hangi diske ne kadar okuyup yazdığını Windows yalnızca yönetici izniyle verir. Şu an işlemlerin tüm disklerdeki toplam G/Ç'si gösteriliyor.";
        void UpdateNetNote()
        {
            bool adm = isAdmin;
            NetNoteBtn.Visibility = adm ? Visibility.Collapsed : Visibility.Visible;
            NetNoteText.Text = adm
                ? Loc.T("Yönetici izni var ama Windows ağ izlemeyi başlatmadı; birkaç saniyede bir yeniden deneniyor. Windows'un verdiği hata:") + " " +
                  (string.IsNullOrEmpty(NetMon.Error) ? "—" : NetMon.Error)
                : Loc.T(NetNoteUser);
        }

        string NetMonState()
        {
            if (NetMon.Running) return Loc.T("etkin");
            if (isAdmin) return Loc.T("başlatılamadı") + (string.IsNullOrEmpty(NetMon.Error) ? "" : " (" + NetMon.Error + ")");
            return Loc.T("kapalı (yönetici gerekir)");
        }

        // İngilizce kipte hizmetlerin Windows'tan İngilizce görünen adı / açıklaması (bir kez sorulur, hatırlanır)
        readonly Dictionary<string, string[]> svcEnMap = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> svcEnAsked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool svcEnBusy;

        async void ApplySvcEnglish()
        {
            if (Loc.Lang != "en" || svcItems.Count == 0 || svcEnBusy) return;
            var names = svcItems.Select(x => x.Name).Where(n => !svcEnAsked.Contains(n)).ToList();
            if (names.Count > 0)
            {
                svcEnBusy = true;
                try
                {
                    var r = await Task.Run(() => Native.ServiceTextsEn(names));
                    foreach (var n in names) svcEnAsked.Add(n);
                    foreach (var kv in r) svcEnMap[kv.Key] = kv.Value;
                }
                catch { }
                finally { svcEnBusy = false; }
            }
            foreach (var it in svcItems)
            {
                string[] v;
                if (svcEnMap.TryGetValue(it.Name, out v)) it.SetEnglish(v[0], v[1]);
            }
            UpdateSvcLangNote();
        }

        // Windows'ta İngilizce dil kaynağı yoksa hizmet adları / açıklamaları Windows'un dilinde kalır; bu durum
        // hizmetler sayfasında bir satırla açıklanır (sebepsiz "çeviri eksik" sanılmasın)
        void UpdateSvcLangNote()
        {
            if (SvcLangNote == null) return;
            bool show = Loc.Lang == "en" && svcItems.Count > 20 && svcEnAsked.Count > 0
                        && svcItems.Count(x => x.HasEnglish) < svcItems.Count / 4;
            SvcLangNote.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        // Eski yol: WMI (Win32_Service) + ServiceController. Yalnızca doğrudan okuma başarısız olursa kullanılır.
        static List<ServiceItem> LoadServicesWmi()
        {
            var wmi = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher("SELECT Name, ProcessId, PathName, Description FROM Win32_Service"))
                    using (var col = q.Get()) foreach (System.Management.ManagementObject o in col)
                    {
                        wmi[Convert.ToString(o["Name"])] = new[]
                        {
                            Convert.ToString(o["ProcessId"]), Convert.ToString(o["PathName"]), Convert.ToString(o["Description"])
                        };
                        o.Dispose();
                    }
            }
            catch { }
            var list = new List<ServiceItem>();
            foreach (var x in ServiceController.GetServices())
            using (x)
            {
                string st = "";
                try { st = StartTypeTr(x.StartType); } catch { }
                string[] w;
                wmi.TryGetValue(x.ServiceName, out w);
                int pid = 0;
                string exe = "";
                string desc = "";
                if (w != null)
                {
                    int.TryParse(w[0], out pid);
                    exe = ExtractExe(w[1] ?? "");
                    desc = w[2] ?? "";
                }
                list.Add(new ServiceItem
                {
                    Name = x.ServiceName,
                    DisplayName = x.DisplayName,
                    Status = SvcStatusTr(x.Status),
                    StartType = st,
                    Pid = pid,
                    Path = exe,
                    Desc = desc
                });
            }
            return list;
        }

        // Hizmet türü (SCM bayrakları) → ayrıntı kutusundaki metnin anahtarı
        static string SvcTypeName(uint t)
        {
            if ((t & 0x10) != 0) return "Own Process";
            if ((t & 0x20) != 0) return "Share Process";
            if ((t & 0x1) != 0) return "Kernel Driver";
            if ((t & 0x2) != 0) return "File System Driver";
            return "";
        }

        ServiceItem SelSvc { get { return ServiceGrid.SelectedItem as ServiceItem; } }

        // ---- Hizmet ayrıntı kutusu ----
        string svcAnim;

        // Ayrıntı kutusu tablonun görünen genişliğinde kalır (sütunlar ne kadar geniş olursa olsun)
        void ServiceGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double w = Math.Max(320, ServiceGrid.ActualWidth - 26);
            object cur = ServiceGrid.Resources["SvcDetailsWidth"];
            if (!(cur is double) || Math.Abs((double)cur - w) > 1) ServiceGrid.Resources["SvcDetailsWidth"] = w;
        }

        void Svc_SelChanged(object sender, SelectionChangedEventArgs e)
        {
            svcClosing = null;
            var sv = SelSvc;
            if (sv == null) return;
            svcAnim = sv.Name;
            // Tablo ayrıntı kutusunu seçimle aynı anda (bu olaydan önce) görünür yapar; kutu daha önce kurulduysa
            // açılış animasyonu burada başlar (henüz ekrana çizilmedi). İlk kez kurulan kutuyu SvcDetails_Loaded oynatır.
            var srow = ServiceGrid.ItemContainerGenerator.ContainerFromItem(sv) as DataGridRow;
            var sb = srow == null ? null : FindChild<Border>(srow, x => x.Name == "sdt");
            if (sb != null && sb.IsVisible)
            {
                svcAnim = null;
                ResetDetailsAnim(sb);
                AnimateDetails(sb, true, null);
            }
            if (!sv.DetLoaded) LoadSvcDetails(sv);
        }

        ServiceItem svcClosing;     // kapanış animasyonu süren hizmet

        // Seçili satıra yeniden tıklayınca ayrıntı kutusu kapanır (kutunun içine tıklamak kapatmaz)
        void Svc_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var src = e.OriginalSource as DependencyObject;
            if (FindParent<DataGridDetailsPresenter>(src) != null) return;
            if (FindParent<DataGridColumnHeader>(src) != null) return;
            var row = FindParent<DataGridRow>(src);
            if (row == null || !row.IsSelected || e.ClickCount != 1) return;
            e.Handled = true;
            var sv = row.Item as ServiceItem;
            var b = FindChild<Border>(row, x => x.Name == "sdt");
            if (sv != null && ReferenceEquals(svcClosing, sv))
            {
                // Kapanırken yeniden tıklandı: kutu açık kalır
                svcClosing = null;
                if (b != null) { ResetDetailsAnim(b); AnimateDetails(b, true, null); }
                return;
            }
            if (b != null && b.IsVisible && AppSettings.Anim != 0)
            {
                // İşlemlerdeki gibi önce katlanır, sonra seçim kalkar
                svcClosing = sv;
                AnimateDetails(b, false, () =>
                {
                    if (!ReferenceEquals(svcClosing, sv)) return;
                    svcClosing = null;
                    if (ReferenceEquals(ServiceGrid.SelectedItem, sv)) ServiceGrid.SelectedItem = null;
                    ResetDetailsAnim(b);
                });
            }
            else ServiceGrid.SelectedItem = null;
        }

        void SvcDetails_Loaded(object sender, RoutedEventArgs e)
        {
            var b = sender as Border;
            var sv = DetailsItem(b) as ServiceItem;
            if (sv == null || sv.Name != svcAnim) return;
            svcAnim = null;
            AnimateDetails(b, true, null);
        }

        // Hizmet ayrıntısı kapatılıp yeniden açılınca da animasyonla açılır (Loaded olayı yeniden gelmez)
        void SvcDetails_VisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(e.NewValue is bool) || !(bool)e.NewValue) return;
            var b = sender as Border;
            var sv = DetailsItem(b) as ServiceItem;
            if (sv == null || sv.Name != svcAnim) return;
            svcAnim = null;
            AnimateDetails(b, true, null);
        }

        void SvcCopyCmd_Click(object sender, RoutedEventArgs e)
        {
            var sv = SelSvc;
            if (sv != null) Copy(sv.CmdLine);
        }

        static string AccountText(string a)
        {
            if (string.IsNullOrEmpty(a)) return "—";
            string l = a.ToLowerInvariant();
            if (l == "localsystem") return Loc.T("Yerel Sistem (LocalSystem)");
            if (l.EndsWith("localservice")) return Loc.T("Yerel Hizmet (LocalService)");
            if (l.EndsWith("networkservice")) return Loc.T("Ağ Hizmeti (NetworkService)");
            return a;
        }

        static string SvcTypeText(string t)
        {
            switch (t ?? "")
            {
                case "Own Process": return Loc.T("Kendi işleminde çalışır");
                case "Share Process": return Loc.T("Ortak işlemde çalışır (svchost)");
                case "Kernel Driver": return Loc.T("Çekirdek sürücüsü");
                case "File System Driver": return Loc.T("Dosya sistemi sürücüsü");
                case "": return "—";
                default: return t;
            }
        }

        async void LoadSvcDetails(ServiceItem sv)
        {
            sv.DetLoaded = true;
            string name = sv.Name;
            bool raw = sv.HasRaw;
            string rawCmd = sv.RawCmd ?? "", rawAcc = sv.RawAccount ?? "";
            uint rawType = sv.RawType;
            var r = await Task.Run(() =>
            {
                string path = "", acc = "", type = "", dep = "", deps = "";
                if (raw) { path = rawCmd; acc = rawAcc; type = SvcTypeName(rawType); }
                else
                try
                {
                    using (var q = new System.Management.ManagementObjectSearcher(
                        "SELECT PathName, StartName, ServiceType FROM Win32_Service WHERE Name='" + name.Replace("\\", "\\\\").Replace("'", "\\'") + "'"))
                    using (var col = q.Get())
                        foreach (System.Management.ManagementObject o in col)
                        {
                            path = Convert.ToString(o["PathName"]) ?? "";
                            acc = Convert.ToString(o["StartName"]) ?? "";
                            type = Convert.ToString(o["ServiceType"]) ?? "";
                            o.Dispose();
                        }
                }
                catch { }
                try
                {
                    using (var sc = new System.ServiceProcess.ServiceController(name))
                    {
                        // Hizmet adları (kısa ad) alınır; görünen adlar arayüzde seçili dile göre eşlenir
                        dep = string.Join("|", sc.ServicesDependedOn.Select(x => x.ServiceName + "\t" + x.DisplayName));
                        deps = string.Join("|", sc.DependentServices.Select(x => x.ServiceName + "\t" + x.DisplayName));
                    }
                }
                catch { }
                return new[] { path, acc, type, dep, deps };
            });
            sv.CmdLine = r[0].Length > 0 ? r[0] : (string.IsNullOrEmpty(sv.Path) ? "—" : sv.Path);
            sv.Account = AccountText(r[1]);
            sv.SvcType = SvcTypeText(r[2]);
            Func<string, string> names = lst => string.Join(", ", lst.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).Select(x =>
            {
                var sp = x.Split('\t');
                ServiceItem so;
                return svcMap.TryGetValue(sp[0], out so) ? so.DisplayName : (sp.Length > 1 ? sp[1] : sp[0]);
            }));
            sv.DependsOn = r[3].Length > 0 ? names(r[3]) : Loc.T("Yok");
            sv.Dependents = r[4].Length > 0 ? names(r[4]) : Loc.T("Yok");
            ProcessItem pi;
            sv.ProcName = sv.Pid > 0 && map.TryGetValue(sv.Pid, out pi) ? pi.Name : "";
        }

        void GoSvcProc_Click(object sender, RoutedEventArgs e)
        {
            var sv = SelSvc;
            if (sv == null) return;
            if (sv.Pid <= 0 || !RevealProc(sv.Pid))
            {
                StatusText.Text = Loc.T("Bu hizmet şu an çalışmıyor.");
                findMsgUntil = DateTime.UtcNow.AddSeconds(3);
            }
        }

        void SvcOpenLoc_Click(object sender, RoutedEventArgs e)
        {
            var sv = SelSvc;
            if (sv == null || string.IsNullOrEmpty(sv.Path) || !File.Exists(sv.Path)) return;
            try { Process.Start("explorer.exe", "/select,\"" + sv.Path + "\""); } catch { }
        }

        async void ServiceOp(string op)
        {
            var s = SelSvc;
            if (s == null) return;
            try
            {
                await Task.Run(() =>
                {
                    using (var c = new ServiceController(s.Name))
                    {
                        var wait = TimeSpan.FromSeconds(20);
                        if (op == "start")
                        {
                            c.Start();
                            c.WaitForStatus(ServiceControllerStatus.Running, wait);
                        }
                        else if (op == "stop")
                        {
                            c.Stop();
                            c.WaitForStatus(ServiceControllerStatus.Stopped, wait);
                        }
                        else
                        {
                            if (c.Status == ServiceControllerStatus.Running)
                            {
                                c.Stop();
                                c.WaitForStatus(ServiceControllerStatus.Stopped, wait);
                            }
                            c.Start();
                            c.WaitForStatus(ServiceControllerStatus.Running, wait);
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                ShowErr(ex, "Hizmet işlemi başarısız");
            }
            LoadServices();
        }

        // Kısayol / eski düğme yoluyla gelse bile anlamsız işlem yapılmaz (çalışana başlat, durana durdur)
        void SvcStart_Click(object sender, RoutedEventArgs e) { var s = SelSvc; if (s != null && s.CanStart) ServiceOp("start"); }
        void SvcStop_Click(object sender, RoutedEventArgs e) { var s = SelSvc; if (s != null && s.CanStop) ServiceOp("stop"); }
        void SvcRestart_Click(object sender, RoutedEventArgs e) { var s = SelSvc; if (s != null && s.CanRestart) ServiceOp("restart"); }
        void SvcRefresh_Click(object sender, RoutedEventArgs e) { LoadServices(); }

        void SvcMenu_Opened(object sender, RoutedEventArgs e)
        {
            var s = SelSvc;
            // Sağ tık menüsünde de yalnızca anlamlı işlemler tıklanabilir
            SvcMiStart.IsEnabled = s != null && s.CanStart;
            SvcMiStop.IsEnabled = s != null && s.CanStop;
            SvcMiRestart.IsEnabled = s != null && s.CanRestart;
            string t = s == null ? "" : s.StartType;
            StAuto.IsChecked = t == "Otomatik";
            StManual.IsChecked = t == "Elle";
            StDisabled.IsChecked = t == "Devre dışı";
        }

        async void SvcStartType_Click(object sender, RoutedEventArgs e)
        {
            var s = SelSvc;
            if (s == null) return;
            string mode = (string)((MenuItem)sender).Tag;
            try
            {
                var res = await Task.Run(() => RunHidden("sc.exe", "config \"" + s.Name + "\" start= " + mode));
                if (res.Item1 != 0)
                    throw new InvalidOperationException(res.Item1 == 5
                        ? Loc.T("Erişim reddedildi. Programı yönetici olarak çalıştır.")
                        : Loc.T("Başlangıç türü değiştirilemedi (kod ") + res.Item1 + ").\n" + res.Item2.Trim());
            }
            catch (Exception ex) { ShowErr(ex, "Başlangıç türü değiştirilemedi"); }
            LoadServices();
        }

        static Tuple<int, string> RunHidden(string file, string args)
        {
            var psi = new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return Tuple.Create(p.ExitCode, o);
            }
        }

        void SvcConsole_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("services.msc") { UseShellExecute = true }); } catch { }
        }

        void SvcCopyName_Click(object sender, RoutedEventArgs e)
        {
            var s = SelSvc;
            if (s != null) Copy(s.Name);
        }

        void SvcCopyDisplay_Click(object sender, RoutedEventArgs e)
        {
            var s = SelSvc;
            if (s != null) Copy(s.DisplayName);
        }

        void SvcWeb_Click(object sender, RoutedEventArgs e)
        {
            var s = SelSvc;
            if (s != null) OpenWeb(s.DisplayName + " Windows service");
        }

        // ======================= AĞ BAĞLANTILARI =======================
        void NetRefresh_Click(object sender, RoutedEventArgs e) { LoadNet(); }

        bool FilterNet(object o)
        {
            var c = (ConnItem)o;
            if (protoFilter.Count > 0 && !protoFilter.Contains(c.Proto)) return false;
            string q = NetSearch == null ? "" : NetSearch.Text;
            if (string.IsNullOrWhiteSpace(q)) return true;
            q = q.Trim();
            return c.Pid.ToString() == q
                || (c.Proc ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (c.Local ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (c.Remote ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Protokol düğmeleri: seçilenler yalnızca gösterilir; hiçbiri seçili değilse hepsi görünür
        void ProtoFilter_Click(object sender, RoutedEventArgs e)
        {
            var tb = (System.Windows.Controls.Primitives.ToggleButton)sender;
            string p = (string)tb.Tag;
            if (tb.IsChecked == true) protoFilter.Add(p); else protoFilter.Remove(p);
            ProtoHint.Text = protoFilter.Count == 0 ? "" : Loc.T("yalnızca seçili protokoller gösteriliyor");
            if (netView != null) netView.Refresh();
        }

        void UpdateProtoCounts()
        {
            TgTcp.Content = "TCP  " + netItems.Count(x => x.Proto == "TCP");
            TgUdp.Content = "UDP  " + netItems.Count(x => x.Proto == "UDP");
            TgTcp6.Content = "TCPv6  " + netItems.Count(x => x.Proto == "TCPv6");
            TgUdp6.Content = "UDPv6  " + netItems.Count(x => x.Proto == "UDPv6");
        }

        void NetSearch_Changed(object sender, TextChangedEventArgs e)
        {
            NetSearchHint.Visibility = string.IsNullOrEmpty(NetSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (netView != null) netView.Refresh();
        }

        // ======================= AĞ ARAÇLARI =======================
        Process toolProc;
        System.Threading.CancellationTokenSource toolCts;
        static bool oemReg;

        void NetView_Checked(object sender, RoutedEventArgs e)
        {
            if (NetToolsPanel == null) return;
            bool tools = (string)((RadioButton)sender).Tag == "tools";
            NetToolsPanel.Visibility = tools ? Visibility.Visible : Visibility.Collapsed;
            NetCtl.Visibility = tools ? Visibility.Collapsed : Visibility.Visible;
            NetProtoBar.Visibility = tools ? Visibility.Collapsed : Visibility.Visible;
            NetGrid.Visibility = tools ? Visibility.Collapsed : Visibility.Visible;
        }

        string dnsRec = "A";
        int pingN = 4;

        void DnsPick_Click(object sender, RoutedEventArgs e) { ToolDns.Text = (string)((FrameworkElement)sender).Tag; }
        void DnsRec_Checked(object sender, RoutedEventArgs e) { dnsRec = (string)((FrameworkElement)sender).Tag; UpdateTermCmd(); }
        void PingN_Checked(object sender, RoutedEventArgs e) { pingN = int.Parse((string)((FrameworkElement)sender).Tag); UpdateTermCmd(); }

        // Seçili aracın Komut İstemi'ndeki karşılığı (girdiler değiştikçe güncellenir)
        string TermCmd()
        {
            if (curTool == null) return "";
            string host = ToolHost == null ? "" : (ToolHost.Text ?? "").Trim();
            if (host.Length == 0) host = Loc.T("<hedef>");
            string dns = ToolDns == null ? "" : (ToolDns.Text ?? "").Trim();
            string port = ToolPort == null ? "" : (ToolPort.Text ?? "").Trim();
            bool noRes = ToolNoResolve != null && ToolNoResolve.IsChecked == true;
            switch (curMode)
            {
                case "ping": return pingN == 0 ? "ping -t " + host : "ping -n " + pingN + " " + host;
                case "tracert": return "tracert " + (noRes ? "-d " : "") + host;
                case "nslookup": return "nslookup -type=" + dnsRec + " " + host + (dns.Length > 0 ? " " + dns : "");
                case "port": return "powershell Test-NetConnection " + host + " -Port " + port;
                case "ipsum": return "ipconfig";
                case "ipconfig": return "ipconfig /all";
                case "wifi": return "netsh wlan show interfaces";
                case "wifiprof": return "netsh wlan show profiles";
                case "flushdns": return "ipconfig /flushdns";
                default: return "";
            }
        }

        void UpdateTermCmd()
        {
            if (ToolTerm == null) return;
            ToolTerm.Text = TermCmd();
        }

        void TermCopy_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(TermCmd()); StatusText.Text = Loc.T("Komut kopyalandı"); } catch { }
        }

        void HookToolInputs()
        {
            ToolHost.TextChanged += (a, b) => UpdateTermCmd();
            ToolPort.TextChanged += (a, b) => UpdateTermCmd();
            ToolDns.TextChanged += (a, b) => UpdateTermCmd();
            ToolNoResolve.Checked += (a, b) => UpdateTermCmd();
            ToolNoResolve.Unchecked += (a, b) => UpdateTermCmd();
        }

        void ToolHost_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) ToolRun_Click(sender, e);
        }

        // ---- Araç tanımları: her araç yalnızca gereken girdileri gösterir ve ne işe yaradığını anlatır ----
        class ToolDef
        {
            public string Id, Icon, Title, Short, Desc, Help;
            public bool Host, Port, Dns, Rec, Count, NoRes;
            public string[][] Modes;          // { görünen ad, iç komut }
        }

        ToolDef[] toolDefs;
        ToolDef curTool;
        string curMode;
        readonly List<string> runLines = new List<string>();

        void BuildTools()
        {
            // Sade araç listesi: günlük hayatta gerçekten gereken 7 araç. Her birinin Komut İstemi karşılığı da gösterilir.
            toolDefs = new[]
            {
                new ToolDef { Id = "ping", Icon = "📶", Title = "İnternet var mı?", Short = "Bir siteye ulaşabiliyor muyum?  (ping)",
                    Desc = "Hedefe küçük paketler gönderir, geri gelip gelmediğine ve ne kadar sürdüğüne bakar.",
                    Help = "Yanıt geliyorsa bağlantı var. Süre (ms) düşükse iyi: 50 ms altı çok iyi. \"Zaman aşımı\" bağlantı yok demektir. Önce \"Modemim\" ile evdeki ağı, sonra google.com ile interneti deneyin.",
                    Host = true, Count = true, Modes = new[] { new[] { "Ping", "ping" } } },
                new ToolDef { Id = "trace", Icon = "🧭", Title = "Nerede yavaşlıyor?", Short = "Bağlantının geçtiği duraklar  (tracert)",
                    Desc = "Paketin hedefe giderken uğradığı her durağı (modem, servis sağlayıcı...) sırayla gösterir.",
                    Help = "Süre bir durakta birden artıyorsa yavaşlık oradan başlıyor. Yıldız (*) o durağın cevap vermediğini gösterir; sonraki satırlar geliyorsa sorun değildir.",
                    Host = true, NoRes = true, Modes = new[] { new[] { "Başlat", "tracert" } } },
                new ToolDef { Id = "dns", Icon = "🔎", Title = "Site adresini bul", Short = "Alan adının IP adresi  (nslookup)",
                    Desc = "Bir sitenin adının hangi IP adresine karşılık geldiğini sorar. İsterseniz başka bir DNS sunucusuna sorabilirsiniz.",
                    Help = "Sonuçta adres(ler) görünüyorsa sorun yok. Kendi DNS'inizde adres çıkmıyor ama Cloudflare/Google'da çıkıyorsa, sorun DNS ayarınızdadır.",
                    Host = true, Rec = true, Dns = true, Modes = new[] { new[] { "Sorgula", "nslookup" } } },
                new ToolDef { Id = "port", Icon = "🚪", Title = "Port açık mı?", Short = "Oyun, uzak masaüstü, site erişimi  (Test-NetConnection)",
                    Desc = "Hedefteki bir TCP portuna bağlanmayı dener.",
                    Help = "\"AÇIK\" ise bu bilgisayardan o hizmete ulaşılabiliyor. \"Kurulamadı\" ise port kapalı, güvenlik duvarı engelliyor ya da hizmet çalışmıyor.",
                    Host = true, Port = true, Modes = new[] { new[] { "Dene", "port" } } },
                new ToolDef { Id = "myinfo", Icon = "🖥", Title = "IP adresim", Short = "IP, modem ve DNS adresleri  (ipconfig)",
                    Desc = "Bu bilgisayarın IP adresini, modeminizin adresini (ağ geçidi) ve DNS sunucularını gösterir.",
                    Help = "\"IPv4 Adresi\" bilgisayarınızın evdeki adresi, \"Varsayılan Ağ Geçidi\" modeminizin adresidir.",
                    Modes = new[] { new[] { "Özet", "ipsum" }, new[] { "Tüm ayrıntılar", "ipconfig" } } },
                new ToolDef { Id = "wifi", Icon = "📡", Title = "Wi-Fi durumu", Short = "Sinyal gücü ve bağlantı hızı  (netsh wlan)",
                    Desc = "Bağlı olduğunuz kablosuz ağın sinyal gücünü ve hızını gösterir.",
                    Help = "\"Sinyal\" %70 üzerindeyse iyidir. Buradaki hız modemle aranızdaki hızdır, internet hızınız değildir.",
                    Modes = new[] { new[] { "Bağlantı durumu", "wifi" }, new[] { "Kayıtlı ağlar", "wifiprof" } } },
                new ToolDef { Id = "dnscache", Icon = "🧹", Title = "Site açılmıyor", Short = "DNS önbelleğini temizle  (ipconfig /flushdns)",
                    Desc = "Windows'un hatırladığı eski site adreslerini siler.",
                    Help = "Bir site açılmıyor ya da eski adrese gidiyorsa ilk denenecek şeydir. Zararsızdır.",
                    Modes = new[] { new[] { "Temizle", "flushdns" } } },
            };

            ToolList.Children.Clear();
            foreach (var t in toolDefs)
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var ic = new TextBlock { Text = t.Icon, FontSize = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
                var sp = new StackPanel();
                var tt = new TextBlock { Text = Loc.T(t.Title), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
                tt.SetResourceReference(TextBlock.ForegroundProperty, "TextStrong");
                var st = new TextBlock { Text = Loc.T(t.Short), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
                st.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
                sp.Children.Add(tt);
                sp.Children.Add(st);
                Grid.SetColumn(sp, 1);
                g.Children.Add(ic);
                g.Children.Add(sp);
                var rb = new RadioButton { GroupName = "ToolSel", Content = g, Tag = t };
                rb.SetResourceReference(FrameworkElement.StyleProperty, "ToolItem");
                rb.Checked += (a, b) => SelectTool((ToolDef)((RadioButton)a).Tag);
                ToolList.Children.Add(rb);
            }
            ((RadioButton)ToolList.Children[0]).IsChecked = true;
        }

        void SelectTool(ToolDef t)
        {
            curTool = t;
            ToolTitle.Text = t.Icon + "  " + Loc.T(t.Title);
            ToolDesc.Text = Loc.T(t.Desc);
            ToolHelp.Text = "💡 " + Loc.T(t.Help);
            InHost.Visibility = t.Host ? Visibility.Visible : Visibility.Collapsed;
            InPort.Visibility = t.Port ? Visibility.Visible : Visibility.Collapsed;
            InDns.Visibility = t.Dns ? Visibility.Visible : Visibility.Collapsed;
            InRec.Visibility = t.Rec ? Visibility.Visible : Visibility.Collapsed;
            InCount.Visibility = t.Count ? Visibility.Visible : Visibility.Collapsed;
            ToolNoResolve.Visibility = t.NoRes ? Visibility.Visible : Visibility.Collapsed;

            ToolModes.Children.Clear();
            curMode = t.Modes[0][1];
            InMode.Visibility = t.Modes.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (t.Modes.Length > 1)
                foreach (var m in t.Modes)
                {
                    var rb = new RadioButton { GroupName = "ToolMode", Content = Loc.L(m[0]), Tag = m[1], IsChecked = m[1] == curMode };
                    rb.SetResourceReference(FrameworkElement.StyleProperty, "SegSmall");
                    rb.Checked += (a, b) => { curMode = (string)((RadioButton)a).Tag; UpdateTermCmd(); };
                    ToolModes.Children.Add(rb);
                }
            ToolRunBtn.Content = "▶  " + Loc.L(t.Modes.Length == 1 ? t.Modes[0][0] : "Çalıştır");
            FadeIn(ToolTitle.Parent as UIElement);
            UpdateTermCmd();
        }

        void ToolRun_Click(object sender, RoutedEventArgs e)
        {
            if (curTool != null) RunTool(curMode);
        }

        void HostPick_Click(object sender, RoutedEventArgs e)
        {
            string t = (string)((FrameworkElement)sender).Tag;
            if (t == "gateway")
            {
                t = "";
                try
                {
                    foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        var gw = n.GetIPProperties().GatewayAddresses
                                  .FirstOrDefault(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                        if (gw != null) { t = gw.Address.ToString(); break; }
                    }
                }
                catch { }
                if (t.Length == 0) { AppendTool(Loc.T("Varsayılan ağ geçidi bulunamadı.") + "\n"); return; }
            }
            ToolHost.Text = t;
        }

        void PortPick_Click(object sender, RoutedEventArgs e) { ToolPort.Text = (string)((FrameworkElement)sender).Tag; }

        void SetToolSummary(string text)
        {
            ToolSummary.Text = text;
            ToolSummaryBox.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            if (!string.IsNullOrEmpty(text)) FadeIn(ToolSummaryBox);
        }

        // Komut çıktısından anlaşılır bir özet çıkarır (Türkçe / İngilizce Windows)
        void Summarize(string tool, int exitCode)
        {
            var lines = runLines.ToList();
            string sum = null;
            if (tool == "ping")
            {
                var times = new List<int>();
                int fail = 0;
                foreach (var l in lines)
                {
                    if (l.IndexOf("TTL=", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(l, @"[=<](\d+)\s*ms", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        times.Add(m.Success ? int.Parse(m.Groups[1].Value) : 0);
                    }
                    else if (System.Text.RegularExpressions.Regex.IsMatch(l, "zaman aşımı|timed out|ulaşılamıyor|unreachable|başarısız|failure", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) fail++;
                }
                int total = times.Count + fail;
                if (total == 0) sum = lines.Any(l => l.IndexOf("bulunamadı", StringComparison.OrdinalIgnoreCase) >= 0 || l.IndexOf("could not find", StringComparison.OrdinalIgnoreCase) >= 0)
                        ? Loc.T("✖ Hedef adı bulunamadı. Adı kontrol edin ya da DNS sorgusu aracını deneyin.") : null;
                else if (times.Count == 0) sum = Loc.T("✖ Hiç yanıt gelmedi: hedef kapalı, ping'i engelliyor ya da internet bağlantısı yok.");
                else
                {
                    double avg = times.Average();
                    int loss = (int)Math.Round(100.0 * fail / total);
                    string q = avg < 50 ? Loc.T("bağlantı iyi") : avg < 120 ? Loc.T("bağlantı orta") : Loc.T("bağlantı yavaş");
                    sum = string.Format(Loc.T("{0} {1}/{2} yanıt  •  ortalama {3:0} ms  •  en yüksek {4} ms  →  {5}"),
                        loss == 0 ? "✔" : "⚠", times.Count, total, avg, times.Max(), q);
                    if (loss > 0) sum += string.Format(Loc.T("  •  %{0} paket kaybı"), loss);
                }
            }
            else if (tool == "tracert" || tool == "pathping")
            {
                var hops = lines.Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*\d+\s")).ToList();
                int stars = hops.Count(l => l.Count(ch => ch == '*') >= 3);
                if (hops.Count > 0)
                    sum = string.Format(Loc.T("Hedefe {0} durakta ulaşıldı; {1} durak yanıt vermedi (*)."), hops.Count, stars);
            }
            else if (tool == "nslookup")
            {
                int idx = lines.FindIndex(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*(Name|Ad|Adı)\s*:", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                var found = new List<string>();
                if (idx >= 0)
                    foreach (var l in lines.Skip(idx))
                        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l, @"\b\d{1,3}(\.\d{1,3}){3}\b|\b[0-9a-fA-F]{1,4}(:[0-9a-fA-F]{0,4}){2,7}\b"))
                            if (!found.Contains(m.Value)) found.Add(m.Value);
                if (dnsRec == "A" || dnsRec == "AAAA")
                    sum = found.Count > 0 ? Loc.T("✔ Bulunan adresler: ") + string.Join(", ", found.Take(8))
                                          : Loc.T("✖ Adres bulunamadı (alan adı yok ya da bu kayıt türü tanımlı değil).");
            }
            else if (tool == "flushdns") sum = exitCode == 0 ? Loc.T("✔ DNS önbelleği temizlendi.") : Loc.T("✖ Temizlenemedi (yönetici olarak çalıştırmayı deneyin).");
            SetToolSummary(sum);
        }

        void ToolClear_Click(object sender, RoutedEventArgs e) { ToolOut.Clear(); toolLen = 0; }

        void ToolCopy_Click(object sender, RoutedEventArgs e)
        {
            try { if (ToolOut.Text.Length > 0) Clipboard.SetText(ToolOut.Text); } catch { }
        }

        void ToolStop_Click(object sender, RoutedEventArgs e) { StopTool(); AppendTool("\n" + Loc.T("— durduruldu —") + "\n"); }

        void StopTool()
        {
            try { if (toolCts != null) toolCts.Cancel(); } catch { }
            try { if (toolProc != null && !toolProc.HasExited) toolProc.Kill(true); } catch { }
        }

        void AppendTool(string s)
        {
            ToolOut.AppendText(s);
            toolLen += s.Length;
            if (toolLen > 200000)
            {
                string t = ToolOut.Text;
                ToolOut.Text = t.Substring(Math.Max(0, t.Length - 100000));
                toolLen = ToolOut.Text.Length;
            }
            ToolOut.ScrollToEnd();
        }

        // Yalnızca alan adı / IP karakterlerine izin verilir (komut satırına kötü girdi sızmasın)
        static bool ValidHost(string h)
        {
            if (string.IsNullOrWhiteSpace(h) || h.Length > 253) return false;
            foreach (char ch in h)
                if (!(char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' || ch == ':' || ch == '_' || ch == '[' || ch == ']' || ch == '%')) return false;
            return true;
        }

        async void RunTool(string tool)
        {
            StopTool();
            string host = (ToolHost.Text ?? "").Trim();
            string exe = null;
            string[] args = null;
            if (tool == "ncpa")
            {
                try { Process.Start(new ProcessStartInfo("ncpa.cpl") { UseShellExecute = true }); } catch (Exception ex) { AppendTool(Loc.T("Hata: ") + ex.Message + "\n"); }
                return;
            }
            bool needHost = tool == "ping" || tool == "tracert" || tool == "pathping" || tool == "nslookup" || tool == "port" || tool == "http";
            if (needHost && !ValidHost(host))
            {
                AppendTool(Loc.T("Geçerli bir alan adı veya IP adresi yazın.") + "\n");
                return;
            }
            string dns = (ToolDns.Text ?? "").Trim();
            if (tool == "nslookup" && dns.Length > 0 && !ValidHost(dns))
            {
                AppendTool(Loc.T("DNS sunucusu geçersiz.") + "\n");
                return;
            }
            bool noRes = ToolNoResolve.IsChecked == true;
            switch (tool)
            {
                case "ping": exe = "ping.exe"; args = pingN == 0 ? new[] { "-t", host } : new[] { "-n", pingN.ToString(), host }; break;
                case "tracert": exe = "tracert.exe"; args = noRes ? new[] { "-d", "-h", "30", host } : new[] { "-h", "30", host }; break;
                case "pathping": exe = "pathping.exe"; args = noRes ? new[] { "-n", "-q", "25", host } : new[] { "-q", "25", host }; break;
                case "nslookup":
                    exe = "nslookup.exe";
                    args = dns.Length > 0 ? new[] { "-type=" + dnsRec, host, dns } : new[] { "-type=" + dnsRec, host };
                    break;
                case "wifiprof": exe = "netsh.exe"; args = new[] { "wlan", "show", "profiles" }; break;
                case "stats": exe = "netstat.exe"; args = new[] { "-e", "-s" }; break;
                case "proxy": exe = "netsh.exe"; args = new[] { "winhttp", "show", "proxy" }; break;
                case "ipconfig": exe = "ipconfig.exe"; args = new[] { "/all" }; break;
                case "ipsum": exe = "ipconfig.exe"; args = new string[0]; break;
                case "dnscache": exe = "ipconfig.exe"; args = new[] { "/displaydns" }; break;
                case "flushdns": exe = "ipconfig.exe"; args = new[] { "/flushdns" }; break;
                case "arp": exe = "arp.exe"; args = new[] { "-a" }; break;
                case "route": exe = "route.exe"; args = new[] { "print" }; break;
                case "wifi": exe = "netsh.exe"; args = new[] { "wlan", "show", "interfaces" }; break;
            }

            var cts = new System.Threading.CancellationTokenSource();
            toolCts = cts;
            runLines.Clear();
            SetToolSummary(null);
            AppendTool("\n> " + (exe != null ? exe + " " + string.Join(" ", args)
                : tool == "port" ? Loc.T("Port testi") + " " + host + ":" + ToolPort.Text
                : tool == "http" ? Loc.T("HTTP testi") + " https://" + host
                : Loc.T("Genel IP adresi")) + "\n");

            try
            {
                if (tool == "port")
                {
                    int port;
                    if (!int.TryParse(ToolPort.Text.Trim(), out port) || port < 1 || port > 65535) { AppendTool(Loc.T("Geçerli bir port yazın (1-65535).") + "\n"); return; }
                    var sw = Stopwatch.StartNew();
                    using (var cl = new System.Net.Sockets.TcpClient())
                    {
                        var t = cl.ConnectAsync(host, port);
                        var done = await Task.WhenAny(t, Task.Delay(4000, cts.Token));
                        string r;
                        if (done == t && !t.IsFaulted && cl.Connected)
                            r = "✔ " + string.Format(Loc.T("{0}:{1} bağlantısı AÇIK  ({2} ms)"), host, port, sw.ElapsedMilliseconds);
                        else
                            r = "✖ " + string.Format(Loc.T("{0}:{1} bağlantısı KURULAMADI (kapalı, engelli ya da zaman aşımı)"), host, port);
                        AppendTool(r + "\n");
                        SetToolSummary(r);
                    }
                    return;
                }
                if (tool == "http")
                {
                    var handler = new System.Net.Http.HttpClientHandler { AllowAutoRedirect = true };
                    using (var http = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) })
                    {
                        http.DefaultRequestHeaders.UserAgent.ParseAdd("Nabiz/3.4");
                        var sw = Stopwatch.StartNew();
                        using (var resp = await http.GetAsync("https://" + host, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cts.Token))
                        {
                            sw.Stop();
                            int code = (int)resp.StatusCode;
                            SetToolSummary(string.Format("{0} {1} {2}  •  {3} ms  →  {4}", code < 400 ? "✔" : "✖", code, resp.ReasonPhrase, sw.ElapsedMilliseconds,
                                Loc.T(code < 300 ? "site çalışıyor" : code < 400 ? "yönlendiriyor" : code < 500 ? "erişim / sayfa sorunu" : "sitenin sunucusunda sorun")));
                            var sb = new StringBuilder();
                            sb.AppendLine(string.Format("{0} {1}   ({2} ms)", (int)resp.StatusCode, resp.ReasonPhrase, sw.ElapsedMilliseconds));
                            if (resp.RequestMessage != null && resp.RequestMessage.RequestUri != null)
                                sb.AppendLine(Loc.T("Son adres: ") + resp.RequestMessage.RequestUri);
                            sb.AppendLine("HTTP " + resp.Version);
                            foreach (var hd in resp.Headers) sb.AppendLine(hd.Key + ": " + string.Join(", ", hd.Value));
                            foreach (var hd in resp.Content.Headers) sb.AppendLine(hd.Key + ": " + string.Join(", ", hd.Value));
                            AppendTool(sb.ToString());
                        }
                    }
                    return;
                }
                if (tool == "pubip")
                {
                    using (var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(6) })
                    {
                        string ip = await http.GetStringAsync("https://api.ipify.org");
                        AppendTool(Loc.T("Genel IP adresiniz: ") + ip.Trim() + "\n");
                        SetToolSummary("✔ " + Loc.T("Genel IP adresiniz: ") + ip.Trim());
                    }
                    return;
                }

                if (!oemReg) { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); oemReg = true; }
                Encoding enc;
                try { enc = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage); } catch { enc = Encoding.UTF8; }
                var psi = new ProcessStartInfo(exe)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = enc,
                    StandardErrorEncoding = enc
                };
                foreach (var a in args) psi.ArgumentList.Add(a);
                var p = Process.Start(psi);
                toolProc = p;
                DataReceivedEventHandler onData = (s, ev) =>
                {
                    if (ev.Data == null || cts.IsCancellationRequested) return;
                    string line = ev.Data;
                    Dispatcher.BeginInvoke(new Action(() => { runLines.Add(line); AppendTool(line + "\n"); }));
                };
                p.OutputDataReceived += onData;
                p.ErrorDataReceived += onData;
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                await Task.Run(() => p.WaitForExit());
                int exit = -1;
                try { exit = p.ExitCode; } catch { }
                if (ReferenceEquals(toolProc, p)) toolProc = null;
                p.Dispose();
                // Çıktı satırları kuyrukta işlendikten sonra özet çıkarılır
                if (!cts.IsCancellationRequested)
                    await Dispatcher.InvokeAsync(() => Summarize(tool, exit), DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested) AppendTool(Loc.T("Hata: ") + ex.Message + "\n");
            }
        }

        async void LoadNet()
        {
            if (netBusy) return;
            netBusy = true;
            lastNet = DateTime.UtcNow;
            bool only = OnlyEstab.IsChecked == true;
            // Ad, yol ve simge zaten bilinen işlemlerden alınır (her bağlantı için işlem açılmaz)
            var known = new Dictionary<int, ProcessItem>(map);
            try
            {
                var list = await Task.Run(() => ReadNet(only, known));

                // Yerinde birleştir: liste yanıp sönmez, seçim kaybolmaz
                var fresh = new HashSet<string>();
                foreach (var c in list)
                {
                    fresh.Add(c.Key);
                    ConnItem ex;
                    if (netMap.TryGetValue(c.Key, out ex)) ex.State = c.State;
                    else { netMap[c.Key] = c; netItems.Add(c); }
                }
                for (int i = netItems.Count - 1; i >= 0; i--)
                {
                    if (!fresh.Contains(netItems[i].Key))
                    {
                        netMap.Remove(netItems[i].Key);
                        netItems.RemoveAt(i);
                    }
                }
                UpdateProtoCounts();
            }
            catch (Exception ex)
            {
                StatusText.Text = Loc.T("Bağlantılar okunamadı: ") + ex.Message;
            }
            finally { netBusy = false; }
        }

        // Windows IP Yardımcısı tablolarından okunur: netstat başlatılmaz, durum adları Windows diline göre değişmez
        static List<ConnItem> ReadNet(bool only, Dictionary<int, ProcessItem> known)
        {
            var res = new List<ConnItem>();
            var extra = new Dictionary<int, Tuple<string, string, ImageSource>>();
            foreach (var c in Native.Connections())
            {
                if (only && c.State != "ESTABLISHED") continue;
                string name, path;
                ImageSource icon;
                ProcessItem pi;
                if (known.TryGetValue(c.Pid, out pi))
                {
                    name = pi.Name; path = pi.Path ?? ""; icon = pi.Icon;
                }
                else
                {
                    Tuple<string, string, ImageSource> e;
                    if (!extra.TryGetValue(c.Pid, out e))
                    {
                        string ip = "";
                        try { ip = Native.ImagePath(c.Pid) ?? ""; } catch { }
                        string nm = c.Pid == 0 ? "System Idle" : c.Pid == 4 ? "System"
                                  : ip.Length > 0 ? System.IO.Path.GetFileNameWithoutExtension(ip) : "?";
                        e = Tuple.Create(nm, ip, Icons.Get(ip, nm));
                        extra[c.Pid] = e;
                    }
                    name = e.Item1; path = e.Item2; icon = e.Item3;
                }
                res.Add(new ConnItem
                {
                    Key = c.Proto + "|" + c.Local + "|" + c.Remote + "|" + c.Pid,
                    Proto = c.Proto,
                    Local = c.Local,
                    Remote = c.Remote,
                    State = c.State,
                    Pid = c.Pid,
                    Proc = name,
                    Path = path,
                    Icon = icon
                });
            }
            return res.OrderBy(r => r.Proc, StringComparer.OrdinalIgnoreCase).ToList();
        }

        ConnItem SelConn { get { return NetGrid.SelectedItem as ConnItem; } }

        void NetGoProc_Click(object sender, RoutedEventArgs e)
        {
            var c = SelConn;
            if (c == null) return;
            RevealProc(c.Pid);
        }

        void NetKill_Click(object sender, RoutedEventArgs e)
        {
            var c = SelConn;
            if (c == null) return;
            ProcessItem it;
            if (map.TryGetValue(c.Pid, out it) && !Confirm(it)) return;
            if (MessageBox.Show(this, string.Format(Loc.T("“{0}” (PID {1}) sonlandırılsın mı?"), c.Proc, c.Pid), Loc.T("Onay"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                using (var p = Process.GetProcessById(c.Pid)) p.Kill();
            }
            catch (Exception ex) { ShowErr(ex, "İşlem sonlandırılamadı"); }
        }

        static bool ParseV4(string s, out uint addr, out uint port)
        {
            addr = 0; port = 0;
            if (string.IsNullOrEmpty(s) || s.IndexOf('[') >= 0) return false;
            int i = s.LastIndexOf(':');
            if (i <= 0) return false;
            IPAddress ip;
            int p;
            if (!IPAddress.TryParse(s.Substring(0, i), out ip)) return false;
            if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
            if (!int.TryParse(s.Substring(i + 1), out p)) return false;
            addr = BitConverter.ToUInt32(ip.GetAddressBytes(), 0);
            port = (uint)(((p & 0xFF) << 8) | ((p >> 8) & 0xFF));   // ağ bayt sırası
            return true;
        }

        void NetClose_Click(object sender, RoutedEventArgs e)
        {
            var c = SelConn;
            if (c == null) return;
            uint la, lp, ra, rp;
            if (c.Proto != "TCP" || !ParseV4(c.Local, out la, out lp) || !ParseV4(c.Remote, out ra, out rp))
            {
                MsgShow(this, "Yalnızca IPv4 TCP bağlantıları kesilebilir.", "Bağlantı kesilemez",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var row = new Native.MIB_TCPROW { dwState = 12, dwLocalAddr = la, dwLocalPort = lp, dwRemoteAddr = ra, dwRemotePort = rp };
            int r = Native.SetTcpEntry(ref row);
            if (r != 0)
                MessageBox.Show(this, r == 5 ? Loc.T("Erişim reddedildi. Programı yönetici olarak çalıştır.") : Loc.T("Bağlantı kesilemedi (hata ") + r + ").",
                    Loc.T("Bağlantı kesilemedi"), MessageBoxButton.OK, MessageBoxImage.Warning);
            else LoadNet();
        }

        void NetOpenLoc_Click(object sender, RoutedEventArgs e)
        {
            var c = SelConn;
            if (c == null) return;
            ProcessItem it;
            if (map.TryGetValue(c.Pid, out it) && !string.IsNullOrEmpty(it.Path))
                try { Process.Start("explorer.exe", "/select,\"" + it.Path + "\""); } catch { }
        }

        void NetCopyLocal_Click(object sender, RoutedEventArgs e)
        {
            var c = SelConn;
            if (c != null) Copy(c.Local);
        }

        void NetCopyRemote_Click(object sender, RoutedEventArgs e)
        {
            var c = SelConn;
            if (c != null) Copy(c.Remote);
        }

        void NetWeb_Click(object sender, RoutedEventArgs e)
        {
            var c = SelConn;
            if (c == null) return;
            string r = c.Remote ?? "";
            int i = r.LastIndexOf(':');
            if (i > 0) r = r.Substring(0, i);
            r = r.Trim('[', ']');
            if (r.Length == 0 || r == "*" || r == "0.0.0.0" || r == "::") return;
            OpenWeb(r);
        }
    }
}
