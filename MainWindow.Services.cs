using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Nabiz
{
    // Hizmetler sayfası
    public partial class MainWindow
    {
        // ======================= HİZMETLER =======================
        bool FilterSvc(object o)
        {
            var s = (ServiceItem)o;
            if (svcOnly != null) return svcOnly.Contains(s.Name);
            if (svcFilter == "run" ? !s.IsRunning : svcFilter == "stop" ? s.IsRunning : svcFilter == "third" && s.IsMicrosoft) return false;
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
            if (svcHold) return;
            SetSvcOnly(null, "");               // aramaya başlanınca "yalnızca şu işlemin hizmetleri" görünümü biter
            RefreshSvcView();
        }

        // Tümü / Çalışan / Duran / Microsoft dışı (4.1). "Microsoft dışı": başka firmaların kurduğu hizmetler; bir sorun
        // ararken ilk bakılacak yer (msconfig'deki "Tüm Microsoft hizmetlerini gizle" gibi)
        string svcFilter = "all";
        void SvcFilter_Checked(object sender, RoutedEventArgs e)
        {
            svcFilter = (string)((FrameworkElement)sender).Tag;
            if (svcHold || svcView == null) return;
            SetSvcOnly(null, "", false);
            RefreshSvcView();
        }

        void RefreshSvcView()
        {
            if (svcView == null) return;
            svcView.Refresh();
            UpdateSvcCount();
        }

        void UpdateSvcCount()
        {
            if (SvcCount != null) SvcCount.Text = svcItems.Count == 0 ? "" : string.Format(Loc.T("{0} / {1} hizmet   •   {2} çalışıyor"), svcView.Count, svcItems.Count, svcItems.Count(x => x.IsRunning));
        }

        // exe → yayıncı (dosya başına bir kez okunur)
        static readonly ConcurrentDictionary<string, string> pubCache = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string CachedPublisher(string exe) { return string.IsNullOrEmpty(exe) ? "" : pubCache.GetOrAdd(exe, p => Publisher(p)); }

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
        DateTime svcLoadedAt = DateTime.MinValue, svcFullAt = DateTime.MinValue;
        void LoadServicesSoft()
        {
            UpdateSvcCount();
            if (svcItems.Count > 0 && (DateTime.UtcNow - svcLoadedAt).TotalSeconds < 5) return;
            _ = RefreshSvcStates();
        }

        // 4.1.1: yalnızca durum ve PID tek sistem çağrısıyla yenilenir. Tam okuma ~300 hizmetin her birini ayrı ayrı açıp
        // yolunu, hesabını, açıklamasını okur; bunlar değişmediği için dakikada bir ya da hizmet eklenip silinince yapılır.
        async Task RefreshSvcStates()
        {
            if (svcItems.Count == 0 || (svcTask != null && !svcTask.IsCompleted) || (DateTime.UtcNow - svcFullAt).TotalSeconds > 60) { await LoadServicesAsync(); return; }
            if ((DateTime.UtcNow - svcLoadedAt).TotalSeconds < 1) return;
            var l = await Task.Run(() => Native.Services(false));
            if (l == null || l.Count != svcItems.Count || l.Exists(x => !svcMap.ContainsKey(x.Name))) { await LoadServicesAsync(); return; }
            bool changed = false;
            foreach (var n in l)
            {
                var ex = svcMap[n.Name];
                string st = SvcStatusTr((ServiceControllerStatus)n.State);
                if (ex.Status == st && ex.Pid == n.Pid) continue;
                ex.Status = st;
                ex.Pid = n.Pid;
                changed = true;
            }
            svcLoadedAt = DateTime.UtcNow;
            if (changed) RefreshSvcView();
        }

        // ======================= İŞLEMDEN HİZMETE GİT =======================
        // İşlemin barındırdığı hizmetler. how: 1 kendisi, 2 grubundaki alt işlemler, 3 aynı programın klasöründeki hizmetler
        // (uygulama ile hizmeti çoğu zaman ayrı işlemlerdir; hizmet o an kapalı da olabilir)
        List<ServiceItem> ServicesOf(ProcessItem it, out int how)
        {
            how = 1;
            var res = svcItems.Where(x => x.Pid > 0 && x.Pid == it.Pid).ToList();
            if (res.Count > 0) return res;
            how = 2;
            var kids = new HashSet<int>(Family(it).Select(k => k.Pid));
            if (kids.Count > 0) res = svcItems.Where(x => x.Pid > 0 && kids.Contains(x.Pid)).ToList();
            if (res.Count > 0) return res;
            how = 3;
            string path = it.Path ?? "";
            if (path.Length == 0 || path.StartsWith(WinDirS, StringComparison.OrdinalIgnoreCase)) return res;
            string dir = System.IO.Path.GetDirectoryName(path) ?? "";
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (dir.Length <= 3 || dir.Equals(pf, StringComparison.OrdinalIgnoreCase) || dir.Equals(pf86, StringComparison.OrdinalIgnoreCase)) return res;
            return svcItems.Where(x => (x.Path ?? "").StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
        }

        // Sağ tık menüsü: hizmetin adı ya da sayısı yazar, hizmet yoksa seçenek sönük olur
        async void UpdateSvcMenu(ProcessItem it)
        {
            MiSvc.Header = Loc.L("Hizmetlere git");
            MiSvc.IsEnabled = it != null;
            if (it == null) return;
            if (svcItems.Count > 0) SvcMenuText(it);
            try { await RefreshSvcStates(); } catch { return; }          // liste eskiyse sessizce yenilenir, yazı düzeltilir
            if (MiSvc.IsVisible && ReferenceEquals(Sel, it)) SvcMenuText(it);
        }

        void SvcMenuText(ProcessItem it)
        {
            int how;
            var l = ServicesOf(it, out how);
            MiSvc.IsEnabled = l.Count > 0;
            MiSvc.Header = l.Count == 1 ? Loc.L("Hizmete git") + "   (" + l[0].Name + ")"
                : Loc.L("Hizmetlere git") + "   (" + (l.Count == 0 ? Loc.T("hizmeti yok") : l.Count.ToString()) + ")";
        }

        async void GoServices_Click(object sender, RoutedEventArgs e)
        {
            var it = Sel;
            if (it == null) return;
            string from = page;
            try { await RefreshSvcStates(); } catch { }
            if (page != from) return;                                    // beklerken başka sayfaya geçildi
            int how;
            var hits = ServicesOf(it, out how);
            if (hits.Count == 0) { Say(it.Name + ": " + Loc.T("Bu işleme ait hizmet bulunamadı."), 4); return; }      // boş yere sayfa değiştirilmez

            // Tek hizmet tam listede seçilir. Birden çoksa (svchost) dağınık durmasınlar diye yalnızca onlar listelenir.
            svcHold = true;
            try { SvcSearch.Text = ""; SvcFAll.IsChecked = true; svcFilter = "all"; }
            finally { svcHold = false; }
            SetSvcOnly(hits.Count > 1 ? hits : null, how == 3 ? it.Name : it.Name + "  ·  PID " + it.Pid);
            RefreshSvcView();
            GoPage("svc");
            var first = svcView.Cast<ServiceItem>().FirstOrDefault(x => hits.Contains(x)) ?? hits[0];
            _ = Dispatcher.BeginInvoke(new Action(() => RevealSvc(first)), System.Windows.Threading.DispatcherPriority.Loaded);
            string names = string.Join(", ", hits.Take(4).Select(x => x.DisplayName)) + (hits.Count > 4 ? " …" : "");
            Say((how == 3 ? it.Name + ": " + Loc.T("aynı programa ait hizmet") : it.Name + " (PID " + it.Pid + ")") + "  →  " + names, 6);
        }

        // "Yalnızca şu işlemin hizmetleri" görünümü; null: tüm liste
        HashSet<string> svcOnly;
        bool svcHold;

        void SetSvcOnly(List<ServiceItem> l, string who, bool recheck = true)
        {
            if (l == null && svcOnly == null) return;
            // Bu görünümde hiçbir süzgeç seçili görünmez; bitince (başka süzgece tıklanmadıysa) "Tümü" yeniden seçilir
            svcHold = true;
            try
            {
                if (l != null) SvcFAll.IsChecked = false;
                else if (recheck) SvcFAll.IsChecked = true;
            }
            finally { svcHold = false; }
            svcOnly = l == null ? null : new HashSet<string>(l.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
            SvcOnlyBtn.Visibility = l == null ? Visibility.Collapsed : Visibility.Visible;
            SvcOnlyBtn.Content = who + "   ✕";
        }

        void SvcOnly_Click(object sender, RoutedEventArgs e)
        {
            if (svcOnly == null) return;
            var keep = SelSvc;
            SetSvcOnly(null, "");
            RefreshSvcView();
            if (keep != null) Dispatcher.BeginInvoke(new Action(() => RevealSvc(keep)), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // Hizmeti seçer, satırı ve altında açılan ayrıntıyı görünür alana getirir
        async void RevealSvc(ServiceItem sv)
        {
            if (page != "svc" || !svcItems.Contains(sv)) return;
            ServiceGrid.SelectedItem = sv;
            ServiceGrid.ScrollIntoView(sv);
            ServiceGrid.UpdateLayout();
            ServiceGrid.Focus();
            AlignSvc(sv, false);
            // Ayrıntı kutusu açılırken büyür; listenin sonundaki hizmette yer ancak açıldıktan sonra oluşur
            await Task.Delay(AppSettings.Anim == 0 ? 60 : (int)(220 * AppSettings.AnimSpeed) + 150);
            if (page == "svc" && ReferenceEquals(SelSvc, sv)) AlignSvc(sv, true);
        }

        void AlignSvc(ServiceItem sv, bool smooth)
        {
            var row = ServiceGrid.ItemContainerGenerator.ContainerFromItem(sv) as DataGridRow;
            var view = FindChild<ScrollViewer>(ServiceGrid, x => true);
            var body = FindChild<DataGridRowsPresenter>(ServiceGrid, x => true);
            if (row == null || view == null || body == null) return;
            double y = row.TranslatePoint(new Point(0, 0), body).Y;
            if (smooth && y >= 0 && y + row.ActualHeight <= body.ActualHeight) return;           // tamamı zaten görünüyor
            double target = view.VerticalOffset + y - Math.Min(72, Math.Max(0, body.ActualHeight - row.ActualHeight));       // üstünde iki satır kalır
            SmoothWheel.Stop(view);
            if (smooth) SmoothWheel.To(view, target, 200, null);
            else view.ScrollToVerticalOffset(Math.Max(0, target));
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
                    {
                        f.Publisher = CachedPublisher(f.Path);
                        if (!known.Contains(f.Name)) f.Icon = Icons.Get(f.Path, f.Name);
                    }
                    return list;
                });

                // Yerinde birleştir: seçim, kaydırma konumu ve sıralama korunur
                var names = new HashSet<string>(fresh.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
                // İlk yüklemede (liste boşken) tablo listeden geçici olarak ayrılır, ~300 hizmet eklenip yeniden bağlanır:
                // eskiden her eklemede tablo yeniden ölçülüp çiziliyordu, sayfa geç geliyordu.
                // (3.21'deki "DeferRefresh" yolu, tablo ekleme sırasında listeye eriştiği için hata veriyordu.)
                bool detach = svcItems.Count == 0 && fresh.Count > 20 && ReferenceEquals(ServiceGrid.ItemsSource, svcView);
                bool changed = svcItems.Count == 0;          // hiçbir şey değişmediyse tablo yeniden süzülüp sıralanmaz (4.1.1)
                if (detach) ServiceGrid.ItemsSource = null;
                try
                {
                    foreach (var old in svcItems.Where(o => !names.Contains(o.Name)).ToList())
                    {
                        svcItems.Remove(old);
                        svcMap.Remove(old.Name);
                        changed = true;
                    }
                    foreach (var f in fresh)
                    {
                        ServiceItem ex;
                        if (svcMap.TryGetValue(f.Name, out ex))
                        {
                            changed |= ex.Status != f.Status || ex.StartType != f.StartType || ex.Pid != f.Pid || ex.Publisher != f.Publisher;
                            ex.Status = f.Status;
                            ex.StartType = f.StartType;
                            ex.DisplayName = f.DisplayName;
                            ex.Pid = f.Pid;
                            ex.Publisher = f.Publisher;
                            if (!string.IsNullOrEmpty(f.Desc)) ex.Desc = f.Desc;
                            if (f.HasRaw) { ex.RawCmd = f.RawCmd; ex.RawAccount = f.RawAccount; ex.RawType = f.RawType; ex.HasRaw = true; }
                        }
                        else
                        {
                            svcMap[f.Name] = f;
                            svcItems.Add(f);
                            changed = true;
                        }
                    }
                }
                finally { if (detach) ServiceGrid.ItemsSource = svcView; }
                svcLoadedAt = svcFullAt = DateTime.UtcNow;
                if (changed) RefreshSvcView(); else UpdateSvcCount();
                ApplySvcEnglish();
            }
            catch (Exception ex)
            {
                // Liste arka planda da hazırlanır: pencere açılıp işi bölmesin, durum satırında yazsın
                Say(Loc.T("Hizmetler okunamadı") + ": " + ex.Message, 6);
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
            double w = Math.Max(320, ServiceGrid.ActualWidth - 22);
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
            if (sv != null) ShowInFolder(sv.Path);
        }

        bool svcOp;

        async void ServiceOp(string op)
        {
            var s = SelSvc;
            if (s == null || svcOp) return;
            svcOp = true;
            string name = s.Name, disp = s.DisplayName;
            try
            {
                // Durdurmak, bu hizmete bağlı çalışan hizmetleri de durdurur: önce sorulur. Yeniden başlatmada onlar da geri
                // başlatılır (4.1; eskiden kapalı kalıyorlardı, ör. ağ hizmeti yeniden başlatılınca ona bağlı olanlar).
                List<string> deps = null;
                if (op != "start")
                {
                    deps = await Task.Run(() =>
                    {
                        try
                        {
                            using (var c = new ServiceController(name))
                                return c.DependentServices.Where(d => d.Status == ServiceControllerStatus.Running).Select(d => d.ServiceName).ToList();
                        }
                        catch { return new List<string>(); }
                    });
                    if (deps.Count > 0)
                    {
                        ServiceItem di;
                        string names = string.Join(", ", deps.Take(8).Select(d => svcMap.TryGetValue(d, out di) ? di.DisplayName : d)) + (deps.Count > 8 ? " …" : "");
                        if (Dlg.Show(this, string.Format(Loc.T(op == "stop" ? "“{0}” durdurulursa ona bağlı şu hizmetler de durur:" : "“{0}” yeniden başlatılırken ona bağlı şu hizmetler de durup yeniden başlar:"), disp)
                            + "\n\n" + names + "\n\n" + Loc.T("Devam edilsin mi?"), Loc.T("Onay"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    }
                }
                Say(Loc.T(op == "start" ? "Başlatılıyor: " : op == "stop" ? "Durduruluyor: " : "Yeniden başlatılıyor: ") + disp + " …", 45);
                await Task.Run(() =>
                {
                    var wait = TimeSpan.FromSeconds(20);
                    using (var c = new ServiceController(name))
                    {
                        if (op != "start" && c.Status != ServiceControllerStatus.Stopped)
                        {
                            c.Stop();
                            c.WaitForStatus(ServiceControllerStatus.Stopped, wait);
                        }
                        if (op == "stop") return;
                        c.Start();
                        c.WaitForStatus(ServiceControllerStatus.Running, wait);
                    }
                    if (deps != null)
                        for (int i = deps.Count - 1; i >= 0; i--)           // Windows bağımlıları ters başlatma sırasıyla verir
                            try { using (var d = new ServiceController(deps[i])) if (d.Status == ServiceControllerStatus.Stopped) d.Start(); } catch { }
                });
                Say(Loc.T(op == "stop" ? "Hizmet durduruldu: " : "Hizmet çalışıyor: ") + disp, 4);
            }
            catch (Exception ex)
            {
                findMsgUntil = DateTime.MinValue;
                ShowErr(ex, "Hizmet işlemi başarısız");
            }
            finally { svcOp = false; }
            if (svcTask != null) try { await svcTask; } catch { }      // işlem sürerken başlamış eski okuma bitsin, güncel durum okunsun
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
    }
}
