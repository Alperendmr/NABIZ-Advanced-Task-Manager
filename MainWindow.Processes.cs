using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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

namespace Nabiz
{
    // İşlemler sayfası: ağaç, sıralama, seçim, komutlar, sütunlar
    public partial class MainWindow
    {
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

        // Ağaç: her işlem, aynı uygulamanın parçasıysa üst işleminin altına girer.
        // 4.1: ölçüye göre sıralarken her saniye çalışır; sözlük / küme / liste ayırmadan, değerler satırların içinde tutulur.
        readonly List<ProcessItem> treeRoots = new List<ProcessItem>(256), treeSeq = new List<ProcessItem>(400);
        int treeStamp, treeSeqNo;

        void RebuildTree(bool keepOrder = false)
        {
            treeKeepOrder = keepOrder;
            treeStamp++;
            treeSeqNo = 0;
            treeRoots.Clear();
            treeSeq.Clear();
            foreach (var it in items)
            {
                if (it.Kids != null) it.Kids.Clear();
                it.TreeParent = null;
            }
            foreach (var it in items)
            {
                ProcessItem par;
                if (it.ParentPid != 0 && it.ParentPid != it.Pid && map.TryGetValue(it.ParentPid, out par) && par.Created <= it.Created
                    && !launchers.Contains(par.Name) && SameApp(par, it))
                    (par.Kids ?? (par.Kids = new List<ProcessItem>())).Add(it);
                else treeRoots.Add(it);
            }

            // Ölçüye göre sıralarken her grup, KENDİ + TÜM ALT İŞLEMLERİNİN toplamıyla sıralanır (Görev Yöneticisi gibi).
            // Eski hata: açık grup yalnızca kendi değeriyle sıralanıyordu; 2 GB'lık alt işlemi olan "System" en alta düşüyordu.
            var own = keepOrder ? null : OwnMetric(treeSortPath);     // sıra korunurken ölçüye göre sıralanmaz
            treeBySub = own != null;
            if (treeBySub) foreach (var it in items) SumTree(it, own, 0);

            bool modeChanged = !ProcessItem.TreeMode;
            ProcessItem.TreeMode = true;
            SortSiblings(treeRoots);
            for (int i = 0; i < treeRoots.Count; i++) Place(treeRoots[i], 0, true, null);
            // Hiçbir köke bağlanamayanlar (ör. birbirini üst gösteren kayıtlar) kök olarak eklenir
            if (treeSeq.Count < items.Count)
                foreach (var it in items) if (it.DoneMark != treeStamp) Place(it, 0, true, null);
            if (modeChanged) foreach (var it in items) it.RaiseTree();
        }

        double SumTree(ProcessItem n, Func<ProcessItem, double> own, int depth)
        {
            if (n.SubMark == treeStamp || depth > 64) return n.Sub;
            n.SubMark = treeStamp;                       // önce işaretlenir: birbirini üst gösteren kayıtlarda döngüye girmez
            n.Sub = 0;
            double v = own(n);
            if (n.Kids != null) foreach (var c in n.Kids) v += SumTree(c, own, depth + 1);
            n.Sub = v;
            return v;
        }

        void Place(ProcessItem node, int depth, bool last, ProcessItem parent)
        {
            if (node.DoneMark == treeStamp) return;      // döngüye karşı koruma
            node.DoneMark = treeStamp;
            node.Placed = true;
            node.TreeParent = parent;
            node.PendingOrder = treeSeqNo++;             // görünür olunca TreeOrder'a yazılır (UpdateTreeVisibility)
            node.Depth = depth;
            node.IsLast = last;
            treeSeq.Add(node);
            var ch = node.Kids;
            if (ch == null || ch.Count == 0) { node.ChildCount = 0; return; }
            node.ChildCount = ch.Count;
            // Gruplar Görev Yöneticisi'ndeki gibi kapalı başlar (her uygulama tek satır, oku tıklayınca açılır)
            if (!node.ExpandInit) { node.ExpandInit = true; node.IsExpanded = false; }
            if (ch.Count > 1) SortSiblings(ch);
            for (int i = 0; i < ch.Count; i++) Place(ch[i], depth + 1, i == ch.Count - 1, node);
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
            if (lastSnap == null) return;
            foreach (var it in items) { OwnValues(it, lastSnap, slow); SetStatus(it, it.S != null && it.S.Hung); }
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
        int aggStamp;

        void AggregateGroups(Snapshot s, SlowData sl)
        {
            if (!ProcessItem.TreeMode) return;
            int m = ++aggStamp;
            foreach (var it in items)
            {
                var x = it.S;
                if (it.TreeParent == null || x == null) continue;
                double g;
                sl.GpuByPid.TryGetValue(it.Pid, out g);
                int d = 0;
                for (var p = it.TreeParent; p != null && d < 64; p = p.TreeParent, d++)
                {
                    if (p.AggMark != m) { p.AggMark = m; p.ACpu = p.AMem = p.AIo = p.ASent = p.ARecv = p.AGpu = 0; p.ACount = 0; p.AHung = false; }
                    p.ACpu += x.Cpu; p.AMem += x.MemMb; p.AIo += x.IoBps; p.ASent += x.NetSent; p.ARecv += x.NetRecv; p.AGpu += g; p.ACount++;
                    if (x.Hung) p.AHung = true;
                }
            }
            foreach (var it in items)
            {
                var own = it.S;
                if (own == null) continue;
                if (it.AggMark != m)
                {
                    if (it.GroupCount != 0) { it.GroupCount = 0; OwnValues(it, s, sl); SetStatus(it, own.Hung); }      // artık grup değil: kendi değerlerine dön
                    continue;
                }
                double g;
                sl.GpuByPid.TryGetValue(it.Pid, out g);
                it.Cpu = Math.Round(Math.Min(100, own.Cpu + it.ACpu), 1);
                it.MemMb = Math.Round(own.MemMb + it.AMem, 1);
                it.MemPct = s.MemTotalGb > 0 ? Math.Round(it.MemMb / (s.MemTotalGb * 1024.0) * 100.0, 1) : 0;
                it.IoMbs = Math.Round((own.IoBps + it.AIo) / 1048576.0, 2);
                it.NetSent = own.NetSent + it.ASent;
                it.NetRecv = own.NetRecv + it.ARecv;
                it.Gpu = Math.Round(Math.Min(100, g + it.AGpu), 1);
                it.GroupCount = it.ACount;
                if (it.AHung && !own.Hung && !it.IsExpanded) SetStatus(it, true);       // kapalı grubun içinde yanıt vermeyen işlem var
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
                foreach (var it in items) it.SetVisual(0, false, 0);
                return;
            }
            // Sıra RebuildTree'den hazır gelir (treeSeq); görünen satırlar en yakın görünen üst satıra bağlanır
            int m = ++visStamp;
            visRoots.Clear();
            foreach (var it in treeSeq)
            {
                if (it.VisKids != null) it.VisKids.Clear();
                if (!it.TreeHidden && PassType(it)) it.VisMark = m;
            }
            foreach (var it in treeSeq)
            {
                if (it.VisMark != m) { it.SetVisual(0, false, 0); continue; }
                var p = it.TreeParent;
                int g = 0;
                while (p != null && p.VisMark != m && g++ < 64) p = p.TreeParent;
                if (p == null) visRoots.Add(it);
                else (p.VisKids ?? (p.VisKids = new List<ProcessItem>())).Add(it);
            }
            foreach (var r in visRoots) LayoutNode(r, 0, true, 0);
        }
        readonly List<ProcessItem> visRoots = new List<ProcessItem>(256);
        int visStamp;

        static void LayoutNode(ProcessItem n, int depth, bool last, int guides)
        {
            n.SetVisual(depth, last, guides);
            var ch = n.VisKids;
            if (ch == null || depth > 60) return;
            // Alt satırların dikey çizgileri: bu satır kök değilse ve altında kardeşi varsa çizgisi devam eder
            int cg = depth > 0 && depth <= 22 && !last ? guides | (1 << (depth - 1)) : guides;
            for (int i = 0; i < ch.Count; i++) LayoutNode(ch[i], depth + 1, i == ch.Count - 1, cg);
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
            double w = Math.Max(320, ProcGrid.ActualWidth - 22);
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

        // Listeyi yumuşakça istenen konuma getirir (ortak kaydırma motoru: Smooth.cs)
        bool scrollAnimOn;
        void StopScrollAnim()
        {
            if (!scrollAnimOn) return;
            scrollAnimOn = false;
            SmoothWheel.Stop(ProcScroll());
        }

        void SmoothScroll(ScrollViewer sv, double to)
        {
            scrollAnimOn = true;
            HideSelJump();
            SmoothWheel.To(sv, to, AppSettings.Anim == 2 ? 340 : 240, () => { scrollAnimOn = false; UpdateSelJump(); });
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
            // Ucuz denetimler önce: listede arama (Contains) yalnızca satır ekranda değilse yapılır (her kaydırma karesinde çağrılır)
            if (page != "proc" || it == null || !ProcGrid.IsVisible || scrollAnimOn || SelRowInView() || !ProcGrid.Items.Contains(it))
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
                // Dijital imza: dosyanın tamamı okunur; listede hızlıca gezinirken her satır için başlatılmaz
                string path = it.Path;
                if (it.Signature.Length > 0) return;
                it.Signature = "…";
                await Task.Delay(350);
                if (!it.ShowDetails) { it.Signature = ""; it.DetLoaded = false; return; }
                it.Signature = TrustText(await Task.Run(() => Trust.Check(path)));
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
            if (path == "Priority") path = "PrioRank";              // 4.0 ve öncesinin kaydı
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

        // Toplanabilir ölçülerde işlemin YALNIZCA KENDİ değeri (grup satırında gösterilen toplam değil)
        Func<ProcessItem, double> OwnMetric(string path)
        {
            if (lastSnap == null) return null;
            switch (path)
            {
                case "Cpu": return it => it.S == null ? 0 : it.S.Cpu;
                case "MemMb": case "MemPct": return it => it.S == null ? 0 : it.S.MemMb;
                case "ReadMbs": return it => it.S == null ? 0 : it.S.ReadBps;
                case "WriteMbs": return it => it.S == null ? 0 : it.S.WriteBps;
                case "IoMbs": return it => it.S == null ? 0 : it.S.IoBps;
                case "NetBps": return it => it.S == null ? 0 : it.S.NetSent + it.S.NetRecv;
                case "NetSent": return it => it.S == null ? 0 : it.S.NetSent;
                case "NetRecv": return it => it.S == null ? 0 : it.S.NetRecv;
                case "NetTotSent": return it => it.S == null ? 0 : it.S.NetTotSent;
                case "NetTotRecv": return it => it.S == null ? 0 : it.S.NetTotRecv;
                case "Threads": return it => it.S == null ? 0 : it.S.Threads;
                case "Handles": return it => it.S == null ? 0 : it.S.Handles;
                case "PrivMb": return it => it.S == null ? 0 : it.S.PrivMb;
                case "CpuSec": return it => it.S == null ? 0 : it.S.CpuSec;
                case "Gpu": return it => { double g; return slow.GpuByPid.TryGetValue(it.Pid, out g) ? g : 0; };
                default: return null;
            }
        }

        // Ağaçta kardeşlerin sırası (liste yerinde sıralanır). Eşitlikte ada, sonra kimlik numarasına bakılır: sıra hiç oynamaz.
        bool treeKeepOrder, treeBySub;
        Comparison<ProcessItem> cmpSub, cmpKeep, cmpName, cmpProp;
        Func<ProcessItem, object> sortKey;

        static int ByName(ProcessItem a, ProcessItem b)
        {
            int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : a.Pid.CompareTo(b.Pid);
        }

        void SortSiblings(List<ProcessItem> list)
        {
            if (list.Count < 2) return;
            // Sıralama bekletiliyor: eski yerleri korunur, yeni gelen işlemler grubun sonuna eklenir
            if (treeKeepOrder)
            {
                list.Sort(cmpKeep ?? (cmpKeep = (a, b) =>
                {
                    if (a.Placed != b.Placed) return a.Placed ? -1 : 1;
                    int c = a.Placed ? a.PendingOrder.CompareTo(b.PendingOrder) : 0;
                    return c != 0 ? c : ByName(a, b);
                }));
                return;
            }
            if (treeBySub)
            {
                list.Sort(cmpSub ?? (cmpSub = (a, b) =>
                {
                    int c = treeSortDir == ListSortDirection.Descending ? b.Sub.CompareTo(a.Sub) : a.Sub.CompareTo(b.Sub);
                    return c != 0 ? c : ByName(a, b);
                }));
                return;
            }
            System.Reflection.PropertyInfo pi = null;
            if (treeSortPath != "Name" && !propCache.TryGetValue(treeSortPath, out pi)) propCache[treeSortPath] = pi = typeof(ProcessItem).GetProperty(treeSortPath);
            if (pi == null)
            {
                list.Sort(cmpName ?? (cmpName = (a, b) =>
                {
                    int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    if (treeSortDir == ListSortDirection.Descending) c = -c;
                    return c != 0 ? c : a.Pid.CompareTo(b.Pid);
                }));
                return;
            }
            sortKey = q => pi.GetValue(q);
            list.Sort(cmpProp ?? (cmpProp = (a, b) =>
            {
                object x = sortKey(a), y = sortKey(b);
                int c = x is string || y is string ? StringComparer.CurrentCultureIgnoreCase.Compare(x as string ?? "", y as string ?? "")
                                                   : Comparer<object>.Default.Compare(x, y);
                if (treeSortDir == ListSortDirection.Descending) c = -c;
                return c != 0 ? c : ByName(a, b);
            }));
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
                    return t * 1000 + Math.Min(999, (p.TreeVis & 63) * 10 + p.Depth);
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
            SelText.Inlines.Add(new Run("     CPU " + Fmt.Pct1(s.Cpu)) { Foreground = HeatConverter.CpuBrush(s.Cpu) });
            SelText.Inlines.Add(new Run(string.Format("     RAM {0:0} MB", s.MemMb)) { Foreground = Th.B("cRam") });
            SelText.Inlines.Add(new Run(string.Format("     Disk {0:0.00} MB/s", s.IoMbs)) { Foreground = Th.B("cDisk") });
            if (NetMon.Running) SelText.Inlines.Add(new Run("     " + Loc.T("Ağ") + " " + Fmt.NetRate(s.NetBps)) { Foreground = Th.B("vNet") });
            if (s.Gpu >= 0.05) SelText.Inlines.Add(new Run("     GPU " + Fmt.Pct1(s.Gpu)) { Foreground = Th.B("vGpu") });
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
            return Dlg.Show(w, Loc.T(text), Loc.T(title), b, i);
        }

        void ShowErr(Exception ex, string title)
        {
            string extra = isAdmin ? "" : "\n\n" + Loc.T("Bazı işlemler için programı yönetici olarak çalıştırmak gerekir (Ayarlar › Yönetici olarak yeniden başlat).");
            // Kendi fırlattığımız Türkçe iletiler de seçili dilde görünsün (Windows'un iletileri zaten sistem dilinde)
            Dlg.Show(this, Loc.T(ex.Message) + extra, Loc.T(title), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        void WithProc(Action<Process> action)
        {
            var s = Sel;
            if (s == null) return;
            try
            {
                using (var p = Process.GetProcessById(s.Pid))
                {
                    if (!SameProcess(p, s)) throw new InvalidOperationException(Loc.T("Bu işlem zaten kapanmış."));
                    action(p);
                }
            }
            catch (ArgumentException) { ShowErr(new InvalidOperationException(Loc.T("Bu işlem zaten kapanmış.")), "İşlem yapılamadı"); }
            catch (Exception ex) { ShowErr(ex, "İşlem yapılamadı"); }
        }

        // Windows kapanan işlemin numarasını (PID) yenisine verebilir: işlem yapmadan önce başlangıç zamanı karşılaştırılır,
        // yanlış program sonlandırılmasın
        static bool SameProcess(Process p, ProcessItem s)
        {
            if (s.Created <= 0) return true;
            try { return Math.Abs(p.StartTime.ToFileTimeUtc() - s.Created) < TimeSpan.TicksPerSecond; }
            catch { return true; }                      // korumalı işlem: zaman okunamıyor, asıl işlem zaten izin hatası verir
        }

        bool Confirm(ProcessItem s)
        {
            if (!critical.Contains(s.Name))
            {
                if (!AppSettings.ConfirmEnd) return true;
                return Dlg.Show(this, string.Format(Loc.T("“{0}” sonlandırılsın mı? Kaydedilmemiş veriler kaybolabilir."), s.Name),
                    Loc.T("Onay"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            }
            return Dlg.Show(this, s.Name + Loc.T(" bir sistem işlemi. Değiştirmek Windows'u kararsız yapabilir veya çökertebilir. Devam edilsin mi?"),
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
            MiSuspend.Header = Loc.L(s != null && IsSuspended(s) ? "Devam ettir" : "Duraklat (askıya al)");
            MiClose.IsEnabled = s != null && s.Hwnd != IntPtr.Zero;
            MiSwitch.IsEnabled = MiClose.IsEnabled;
            UpdateSvcMenu(s);
            CpuJob cj = null;
            int lim = s != null && cpuLimits.TryGetValue(s.Pid, out cj) ? cj.Pct : 0;
            MiCpuLimit.Header = Loc.L("CPU kullanımını sınırla") + (lim > 0 ? "   (" + Pct(lim) + ")" : "");
            foreach (var o in MiCpuLimit.Items)
            {
                var mi = o as MenuItem;
                if (mi != null) mi.IsChecked = int.Parse((string)mi.Tag) == lim;
            }
            MiDetails.Header = Loc.L(s != null && s.ShowDetails ? "Ayrıntıları gizle" : "Ayrıntıları göster");
            AppRule r;
            MiRule.Header = s != null && rules.TryGetValue(s.Name, out r)
                ? Loc.L("Kuralı kaldır") + "   (" + RuleText(r) + ")"
                : Loc.L("Bu uygulama için hatırla");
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
            if (critical.Contains(s.Name))
            {
                Dlg.Show(this, s.Name + ": " + Loc.T("Windows'un çalışması için gereken bu işlem yeniden başlatılamaz."), Loc.T("Uyarı"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!Confirm(s)) return;
            string path = s.Path, name = s.Name;
            int pid = s.Pid;
            bool explorer = string.Equals(name, "explorer", StringComparison.OrdinalIgnoreCase);
            try
            {
                string args = await Task.Run(() => ArgsOf(CmdLineOf(pid)));
                bool admin = false;
                await Task.Run(() =>
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        if (!SameProcess(p, s)) throw new InvalidOperationException("Bu işlem zaten kapanmış.");
                        try { admin = Native.IsElevated(p.Handle); } catch { }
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
                // Eskiden hangi izinle çalışıyorsa yine o izinle açılır
                else if (admin) Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(path) });
                else UserShell.Start(path, args, System.IO.Path.GetDirectoryName(path));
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
                (sl != null && sl.GpuPct >= 0 ? Pct(sl.GpuPct) : "—") + (sl != null && AppSettings.ShowTemps && sl.GpuTempC > 0 ? "  ·  " + TempText(sl.GpuTempC) : ""),
                Loc.T("Okuma ") + Fmt.Rate(s.DiskRBps) + "  " + Loc.T("Yazma ") + Fmt.Rate(s.DiskWBps),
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
                UserShell.Start("https://www.google.com/search?q=" + Uri.EscapeDataString(query));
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
            if (seenCols.Add("w41"))
            {
                // 4.1'e ilk geçiş: eski sürümün bozuk hesapladığı sütun genişlikleri bir kez bırakılır (sıra ve gizleme korunur).
                // Uygulama geçmişinden "Çalışan sayısı" sütunu kalktı (sayı Durum'da yazar): gizli sütun numaraları kaydırılır.
                colsChanged = true;
                AppSettings.ColLayout = string.Join(";", (AppSettings.ColLayout ?? "").Split(';').Select(x => string.Join(":", x.Split(':').Take(2))));
                AppSettings.GridHidden = string.Join(";", (AppSettings.GridHidden ?? "").Split(';').Select(x =>
                    !x.StartsWith("HistGrid:", StringComparison.Ordinal) ? x
                    : "HistGrid:" + string.Join(",", x.Substring(9).Split(',').Where(i => i != "8").Select(i => i == "9" ? "8" : i))));
            }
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
                    if (colDefaults.TryGetValue(ColKey(col), out d)) col.Width = new DataGridLength(d.Item2.Value, DataGridLengthUnitType.Star);     // ağırlık olarak alınır (ColumnFit)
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
                    ColumnFit.Refresh(ProcGrid);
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
                ColumnFit.Refresh(ProcGrid);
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
                    ColumnFit.Refresh(g);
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
                ColumnFit.Refresh(g);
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
                ColumnFit.Refresh(g);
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

    }
}
