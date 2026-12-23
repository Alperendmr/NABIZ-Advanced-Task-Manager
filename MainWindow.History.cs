using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace Nabiz
{
    // Uygulama geçmişi ve kullanıcılar sayfaları
    public partial class MainWindow
    {
        // ======================= UYGULAMA GEÇMİŞİ =======================
        DateTime histSince = DateTime.Now;

        // İşlem adına göre birikmiş kullanım. 4.1: her işlem kendi geçmiş satırını hatırlar; saniyede bir ada göre arama ve
        // ara tablolar kalktı.
        void AccumulateHist(Snapshot s)
        {
            long now = DateTime.UtcNow.Ticks;
            int mark = tickNo;
            double dt = s.Dt, cpuK = cores * dt / 100.0, mb = dt / 1048576.0;
            foreach (var x in s.Samples)
            {
                var h = x.P.Acc;
                if (h == null || h.Gone)
                {
                    if (!histAcc.TryGetValue(x.Name, out h)) histAcc[x.Name] = h = new HistAcc { FirstSeen = now };
                    h.Name = x.Name;
                    if (h.Icon == null) h.Icon = x.Icon;
                    if (string.IsNullOrEmpty(h.Path)) h.Path = x.Path;
                    x.P.Acc = h;
                }
                if (h.Mark != mark) { h.Mark = mark; h.Running = 0; h.MemNow = 0; h.LastSeen = now; }
                h.CpuSec += x.Cpu * cpuK;
                h.ReadMb += x.ReadBps * mb;
                h.WriteMb += x.WriteBps * mb;
                h.NetSentMb += x.NetSent * mb;
                h.NetRecvMb += x.NetRecv * mb;
                h.MemNow += x.MemMb;
                if (h.MemNow > h.PeakMemMb) h.PeakMemMb = h.MemNow;
                h.Running++;
            }
            foreach (var h in histAcc.Values) if (h.Mark != mark) h.Running = 0;
        }

        // ---- İşlem günlüğü (4.1) ----
        // Açılıp kapanan her program saatiyle kaydedilir: "az önce ekranda ne belirdi?", "bu program ne zamandır açıktı?"
        // Yalnızca bellekte tutulur (son 2000 olay). Pencere tepside gizliyken ölçüm yapılmaz; o sırada açılan ve hâlâ çalışan
        // programlar gerçek başlangıç saatleriyle, dönüşte eklenir.
        readonly ObservableCollection<LogItem> logItems = new ObservableCollection<LogItem>();
        ListCollectionView logView;
        bool histLog;

        void LogProc(ProcessItem it, bool start)
        {
            DateTime at = DateTime.Now, born = DateTime.MinValue;
            try { if (it.Created > 0) born = DateTime.FromFileTime(it.Created); } catch { }
            if (start && born > DateTime.MinValue && born <= at) at = born;
            ProcessItem pp;
            logItems.Insert(0, new LogItem
            {
                Time = at, Start = start, Name = it.Name, Pid = it.Pid, Path = it.Path, User = it.User, Icon = it.Icon,
                Parent = it.ParentName.Length > 0 ? it.ParentName : map.TryGetValue(it.ParentPid, out pp) ? pp.Name : "",
                Sec = !start && born > DateTime.MinValue ? (at - born).TotalSeconds : -1
            });
            if (logItems.Count > 2000) logItems.RemoveAt(logItems.Count - 1);
        }

        bool FilterLog(object o)
        {
            string q = HistSearch.Text.Trim();
            var l = (LogItem)o;
            return q.Length == 0 || l.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (l.Path ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                || (l.Parent ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) || l.Pid.ToString() == q;
        }

        // "Toplam kullanım" / "İşlem günlüğü"
        void HistView_Checked(object sender, RoutedEventArgs e)
        {
            if (LogGrid == null) return;
            histLog = (string)((FrameworkElement)sender).Tag == "log";
            if (logView == null)
            {
                logView = new ListCollectionView(logItems) { Filter = FilterLog };
                LogGrid.ItemsSource = logView;
            }
            var on = histLog ? Visibility.Visible : Visibility.Collapsed;
            var off = histLog ? Visibility.Collapsed : Visibility.Visible;
            LogGrid.Visibility = LogInfo.Visibility = on;
            HistGrid.Visibility = HistChips.Visibility = HistOnlyRun.Visibility = HistColsBtn.Visibility = off;
            HistSearch_Changed(null, null);
            FadeIn(histLog ? (UIElement)LogGrid : HistGrid);
            FillPage(lastSnap);
        }

        void UpdateLogInfo()
        {
            int st = 0;
            var hour = DateTime.Now.AddHours(-1);
            foreach (var l in logItems) { if (l.Time < hour) break; if (l.Start) st++; }
            LogInfo.Text = logItems.Count == 0 ? Loc.T("Henüz olay yok. NABIZ açıkken başlayan ve kapanan programlar burada saatiyle listelenir.")
                : string.Format(Loc.T("{0} olay   •   son bir saatte {1} program başladı"), logItems.Count, st);
        }

        LogItem LogSel { get { return LogGrid.SelectedItem as LogItem; } }

        void LogGo_Click(object sender, RoutedEventArgs e)
        {
            var l = LogSel;
            if (l != null && !RevealProc(l.Pid)) Say(Loc.T("Bu işlem artık çalışmıyor."), 3);
        }

        void LogOpenLoc_Click(object sender, RoutedEventArgs e) { if (LogSel != null) ShowInFolder(LogSel.Path); }
        void LogCopy_Click(object sender, RoutedEventArgs e) { if (LogSel != null) Copy(LogSel.Path ?? LogSel.Name); }
        void LogWeb_Click(object sender, RoutedEventArgs e) { if (LogSel != null) OpenWeb(LogSel.Name + " process"); }

        // Dosyayı Gezgin'de seçili olarak gösterir
        static void ShowInFolder(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
        }

        static string HistLast(HistAcc h)
        {
            if (h.Running > 0) return Loc.T("Şimdi");
            try
            {
                DateTime t = new DateTime(h.LastSeen, DateTimeKind.Utc).ToLocalTime(), now = DateTime.Now;
                return t.Date == now.Date ? Loc.T("Bugün") + t.ToString(" HH:mm") : t.ToString(t.Year == now.Year ? "dd.MM HH:mm" : "dd.MM.yyyy");
            }
            catch { return ""; }
        }

        DateTime histDay;                       // "Bugün 14:05" yazıları gece yarısından sonra yenilensin

        void SyncHist()
        {
            double cpu = 0, disk = 0, net = 0;
            int run = 0;
            bool all = histDay != DateTime.Today;
            histDay = DateTime.Today;
            foreach (var kv in histAcc)
            {
                var h = kv.Value;
                HistItem hi;
                if (!histMap.TryGetValue(kv.Key, out hi))
                {
                    hi = new HistItem { Name = h.Name ?? kv.Key, Icon = h.Icon ?? Icons.Get(h.Path, kv.Key), Path = h.Path };
                    histMap[kv.Key] = hi;
                    histItems.Add(hi);
                }
                if (all || h.Running > 0 || hi.Running > 0 || hi.SeenAt != h.LastSeen)
                {
                    hi.SeenAt = h.Running > 0 ? long.MaxValue : h.LastSeen;
                    hi.CpuSec = Math.Round(h.CpuSec, 1);
                    hi.ReadMb = Math.Round(h.ReadMb, 1);
                    hi.WriteMb = Math.Round(h.WriteMb, 1);
                    hi.SentMb = Math.Round(h.NetSentMb, 1);
                    hi.RecvMb = Math.Round(h.NetRecvMb, 1);
                    hi.PeakMem = Math.Round(h.PeakMemMb, 0);
                    hi.Running = h.Running;
                    hi.Last = HistLast(h);
                    if (string.IsNullOrEmpty(hi.Path) && !string.IsNullOrEmpty(h.Path)) hi.Path = h.Path;
                }
                cpu += h.CpuSec; disk += h.ReadMb + h.WriteMb; net += h.NetSentMb + h.NetRecvMb;
                if (h.Running > 0) run++;
            }
            HsApps.Text = histAcc.Count.ToString();
            HsRun.Text = run + " " + Loc.T("çalışıyor");
            HsCpu.Text = cpu >= 3600 ? string.Format("{0:0.0} {1}", cpu / 3600, Loc.T("sa")) : cpu >= 60 ? string.Format("{0:0.0} {1}", cpu / 60, Loc.T("dk")) : string.Format("{0:0} {1}", cpu, Loc.T("sn"));
            HsDisk.Text = Fmt.Bytes(disk * 1048576.0);
            HsNet.Text = NetMon.Running ? Fmt.Bytes(net * 1048576.0) : "—";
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
            if (histLog) { if (logView != null) logView.Refresh(); }
            else if (histView != null) histView.Refresh();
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
            if (HistSel != null) ShowInFolder(HistSel.Path);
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
            HistAcc ha;
            if (histAcc.TryGetValue(h.Name, out ha)) ha.Gone = true;
            histAcc.Remove(h.Name);
            histMap.Remove(h.Name);
            histItems.Remove(h);
            SyncHist();
        }

        void HistReset_Click(object sender, RoutedEventArgs e)
        {
            if (histLog) { logItems.Clear(); UpdateLogInfo(); return; }
            if (MsgShow(this, "Tüm uygulama geçmişi silinsin mi?", "Onay", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            foreach (var ha in histAcc.Values) ha.Gone = true;
            histAcc.Clear();
            histMap.Clear();
            histItems.Clear();
            histSince = DateTime.Now;
            try { if (File.Exists(AppSettings.HistPath)) File.Delete(AppSettings.HistPath); } catch { }
            SyncHist();
        }

        void HistExport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog { Filter = "CSV|*.csv", FileName = histLog ? "nabiz-islem-gunlugu.csv" : "nabiz-uygulama-gecmisi.csv" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var sb = new StringBuilder();
                if (histLog)
                {
                    sb.AppendLine(string.Join(";", new[] { "Zaman", "Olay", "Ad", "PID", "Süre", "Üst işlem", "Kullanıcı", "Yol" }.Select(Loc.T).Select(Csv)));
                    foreach (LogItem l in logView)
                        sb.AppendLine(string.Join(";", new[] { l.Time.ToString("yyyy-MM-dd HH:mm:ss"), l.KindText, l.Name, l.Pid.ToString(), l.DurText, l.Parent, l.User, l.Path ?? "" }.Select(Csv)));
                }
                else
                {
                    sb.AppendLine(string.Join(";", new[] { "Uygulama", "Durum", "CPU süresi (sn)", "Disk okuma (MB)", "Disk yazma (MB)", "Ağ gönderilen (MB)", "Ağ alınan (MB)", "En yüksek bellek (MB)", "Son görülme", "Yol" }.Select(Loc.T).Select(Csv)));
                    foreach (HistItem h in histView)
                        sb.AppendLine(string.Join(";", new[]
                        {
                            h.Name, h.State, h.CpuSec.ToString("0.0"), h.ReadMb.ToString("0.0"), h.WriteMb.ToString("0.0"),
                            h.SentMb.ToString("0.0"), h.RecvMb.ToString("0.0"), h.PeakMem.ToString("0"),
                            (h.SeenAt == long.MaxValue ? DateTime.Now : new DateTime(Math.Clamp(h.SeenAt, 0, DateTime.MaxValue.Ticks), DateTimeKind.Utc).ToLocalTime()).ToString("yyyy-MM-dd HH:mm"), h.Path ?? ""
                        }.Select(Csv)));
                }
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
            AppSettings.WriteSafe(AppSettings.HistPath, sb.ToString());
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
                ur.Top = top == null ? "" : top.Name + "  (" + Fmt.Pct1(top.Cpu) + ")";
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
            if (Dlg.Show(this, string.Format(Loc.T("“{0}” kullanıcısının bağlantısı kesilsin mi? Açık programları çalışmaya devam eder, oturum kilit ekranına döner."), u.Name),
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
            if (Dlg.Show(this, msg, Loc.T("Oturumu kapat"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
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
    }
}
