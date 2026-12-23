using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
namespace Nabiz
{
    // İşlem komutları: sonlandırma, duraklatma, öncelik, CPU sınırı, uygulama kuralları, yeni görev
    public partial class MainWindow
    {
        // ======================= UYGULAMA KURALLARI =======================
        // Bir uygulamanın önceliği, verimlilik modu ve CPU sınırı adına göre kaydedilir; o adla açılan her işleme uygulanır.
        sealed class AppRule { public string Name; public int Prio, Cpu; public bool Eco; }
        readonly Dictionary<string, AppRule> rules = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);

        void LoadRules()
        {
            rules.Clear();
            foreach (var part in (AppSettings.Rules ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var f = part.Split('|');
                if (f.Length < 3 || f[0].Length == 0) continue;
                int pr, cpu = 0;
                int.TryParse(f[1], out pr);
                if (f.Length > 3) int.TryParse(f[3], out cpu);
                rules[f[0]] = new AppRule { Name = f[0], Prio = pr, Eco = f[2] == "1", Cpu = Math.Max(0, Math.Min(100, cpu)) };
            }
            RefreshRulesUi();
        }

        void SaveRules()
        {
            AppSettings.Rules = string.Join(";", rules.Values.Select(r => r.Name + "|" + r.Prio + "|" + (r.Eco ? "1" : "0") + "|" + r.Cpu));
            AppSettings.Save();
            RefreshRulesUi();
        }

        string RuleText(AppRule r)
        {
            var p = new List<string>();
            if (r.Prio != 0 && !r.Eco) p.Add(Loc.T(PrioName((uint)r.Prio)));
            if (r.Eco) p.Add(Loc.T("Verimlilik modu"));
            if (r.Cpu > 0) p.Add("CPU ≤ " + Pct(r.Cpu));
            return p.Count > 0 ? string.Join(" + ", p) : Loc.T("Normal");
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
                Say(Loc.T("Kural kaldırıldı: ") + s.Name, 4);
                return;
            }
            int prio = 0;
            try { using (var p = Process.GetProcessById(s.Pid)) prio = (int)p.PriorityClass; } catch { }
            if (prio == (int)ProcessPriorityClass.RealTime) prio = (int)ProcessPriorityClass.High;   // gerçek zamanlı kendiliğinden uygulanmaz
            CpuJob job;
            var r = new AppRule { Name = s.Name, Prio = prio, Eco = s.Eco, Cpu = cpuLimits.TryGetValue(s.Pid, out job) ? job.Pct : 0 };
            rules[s.Name] = r;
            SaveRules();
            Say(string.Format(Loc.T("Kural kaydedildi: {0} her açıldığında → {1}"), s.Name, RuleText(r)), 4);
        }

        void RuleRemove_Click(object sender, RoutedEventArgs e)
        {
            var name = ((FrameworkElement)sender).Tag as string;
            if (name != null && rules.Remove(name)) SaveRules();
        }

        // Durum satırında birkaç saniye görünen ileti
        void Say(string text, double sec)
        {
            StatusText.Text = text;
            findMsgUntil = DateTime.UtcNow.AddSeconds(sec);
        }

        void ApplyRules(List<ProcessItem> list)
        {
            foreach (var it in list)
            {
                // CPU sınırı olan bir uygulamanın yeni açtığı alt işlem de sınıra girer
                CpuJob pj;
                if (cpuLimits.Count > 0 && cpuLimits.TryGetValue(it.ParentPid, out pj)) try { JoinLimit(pj, it.Pid); } catch { }

                AppRule r;
                if (!rules.TryGetValue(it.Name, out r)) continue;
                if (r.Eco || r.Prio != 0)
                {
                    IntPtr h = Native.OpenProcess(Native.PROCESS_SET_INFORMATION | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, it.Pid);
                    if (h != IntPtr.Zero)
                        try
                        {
                            if (r.Eco) { if (SetEcoQos(h, true)) it.Eco = true; Native.SetPriorityClass(h, 0x40u); }
                            else Native.SetPriorityClass(h, (uint)r.Prio);
                        }
                        catch { }
                        finally { Native.CloseHandle(h); }
                }
                if (r.Cpu > 0 && !cpuLimits.ContainsKey(it.Pid))
                    try
                    {
                        // Aynı uygulamanın tüm işlemleri tek sınırı paylaşır
                        var job = cpuLimits.Values.FirstOrDefault(j => string.Equals(j.Name, it.Name, StringComparison.OrdinalIgnoreCase));
                        if (job != null) JoinLimit(job, it.Pid);
                        else StartLimit(it, r.Cpu);
                    }
                    catch { }
            }
        }

        // ======================= CPU SINIRI =======================
        readonly Dictionary<int, CpuJob> cpuLimits = new Dictionary<int, CpuJob>();

        void CpuLimit_Click(object sender, RoutedEventArgs e)
        {
            var it = Sel;
            if (it == null) return;
            int pct = int.Parse((string)((MenuItem)sender).Tag);
            CpuJob old;
            cpuLimits.TryGetValue(it.Pid, out old);
            if (pct == 0)
            {
                if (old == null) return;
                foreach (var j in LimitGroup(old.Root))
                {
                    foreach (int pid in j.Pids) cpuLimits.Remove(pid);
                    j.Close();
                }
                Say(Loc.T("CPU sınırı kaldırıldı: ") + it.Name, 4);
            }
            else
            {
                if (critical.Contains(it.Name) && !Confirm(it)) return;
                if (old == null && string.Equals(it.Name, "explorer", StringComparison.OrdinalIgnoreCase) &&
                    MsgShow(this, "Dosya Gezgini'ne konan sınır, Başlat menüsünden ve klasörlerden açılan bütün programlara da geçer. Yine de uygulansın mı?", "Uyarı",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                try
                {
                    if (old == null) old = StartLimit(it, pct);
                    else foreach (var j in LimitGroup(old.Root)) j.Set(pct);             // yalnızca yüzde değişir
                    // Grubun açık alt işlemleri de sınırlanır (sonradan açılanlar kendiliğinden girer)
                    bool apart = false;
                    foreach (var k in Family(it)) if (!cpuLimits.ContainsKey(k.Pid)) try { apart |= !JoinLimit(old, k.Pid); } catch { }
                    Say(string.Format(Loc.T(apart ? "{0}: işlemlerin her biri en çok {1} işlemci kullanabilir (NABIZ açık kaldığı sürece)"
                                                  : "{0} en çok {1} işlemci kullanabilir (NABIZ açık kaldığı sürece)"), it.Name, Pct(pct)), 6);
                }
                catch (Exception ex) { ShowErr(ex, "CPU sınırı uygulanamadı"); }
            }
            foreach (var p in items) if (p.S != null) SetStatus(p, p.S.Hung);
        }

        CpuJob StartLimit(ProcessItem it, int pct)
        {
            var job = new CpuJob(it.Name, it.Pid, pct);
            try { job.Add(it.Pid); } catch { job.Close(); throw; }
            return cpuLimits[it.Pid] = job;
        }

        // İşlemi ortak sınıra katar. Kendi iş nesnesinde çalışan işlem (tarayıcı sekmesi gibi) ortak işe alınamaz; ona aynı yüzdeyle
        // ayrı bir sınır verilir ve false döner.
        bool JoinLimit(CpuJob job, int pid)
        {
            try { job.Add(pid); cpuLimits[pid] = job; return true; }
            catch (Win32Exception)
            {
                var own = new CpuJob(job.Name, job.Root, job.Pct);
                try { own.Add(pid); } catch { own.Close(); throw; }
                cpuLimits[pid] = own;
                return false;
            }
        }

        List<CpuJob> LimitGroup(int root) { return cpuLimits.Values.Where(j => j.Root == root).Distinct().ToList(); }

        // Ağaçtaki tüm alt işlemler
        static IEnumerable<ProcessItem> Family(ProcessItem it)
        {
            if (!ProcessItem.TreeMode || it.Kids == null) yield break;
            foreach (var k in it.Kids)
            {
                yield return k;
                foreach (var g in Family(k)) yield return g;
            }
        }

        void ForgetCpuLimit(int pid)
        {
            CpuJob j;
            if (!cpuLimits.TryGetValue(pid, out j)) return;
            cpuLimits.Remove(pid);
            j.Pids.Remove(pid);
            if (j.Pids.Count == 0) j.Close();
        }

        void ReleaseCpuLimits()
        {
            foreach (var j in cpuLimits.Values.Distinct().ToList()) j.Close();
            cpuLimits.Clear();
        }

        // ======================= SONLANDIRMA, DURAKLATMA, ÖNCELİK =======================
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

        // Pencerenin X düğmesine basılmış gibi kapatır: program açık belgeyi kaydetmeyi sorabilir (Sonlandır sormadan kapatır)
        void CloseApp_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null || s.Hwnd == IntPtr.Zero) return;
            if (!Native.PostMessage(s.Hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero))              // WM_CLOSE
            {
                ShowErr(new Win32Exception(Marshal.GetLastWin32Error()), "Pencere kapatılamadı");
                return;
            }
            Say(Loc.T("Kapatma isteği gönderildi: ") + s.Name, 4);
        }

        void EndSameName_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            if (critical.Contains(s.Name) && !Confirm(s)) return;
            int count = items.Count(x => string.Equals(x.Name, s.Name, StringComparison.OrdinalIgnoreCase));
            if (Dlg.Show(this, string.Format(Loc.T("“{0}” adlı {1} işlem sonlandırılacak. Devam edilsin mi?"), s.Name, count),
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

        bool IsSuspended(ProcessItem s) { return suspended.Contains(s.Pid) || (s.S != null && s.S.Suspended); }

        void SuspendToggle_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            bool resume = IsSuspended(s);
            if (!resume && !Confirm(s)) return;
            bool ok = false;
            WithProc(p =>
            {
                int r = resume ? Native.NtResumeProcess(p.Handle) : Native.NtSuspendProcess(p.Handle);
                if (r != 0) throw new InvalidOperationException(Loc.T(resume ? "İşlem devam ettirilemedi" : "İşlem duraklatılamadı") + " (0x" + r.ToString("X") + ").");
                ok = true;
            });
            if (!ok) return;
            if (resume) { suspended.Remove(s.Pid); if (s.S != null) s.S.Suspended = false; }
            else suspended.Add(s.Pid);
            SetStatus(s, false);
        }

        static bool SetEcoQos(IntPtr h, bool on)
        {
            var st = new Native.PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = 1, StateMask = on ? 1u : 0u };
            return Native.SetProcessInformation(h, Native.ProcessPowerThrottling, ref st, (uint)ptSize);
        }

        // Verimlilik modu (EcoQoS + düşük öncelik) — Windows 11 Görev Yöneticisi'ndeki gibi. Kapatılınca işlem, mod açılmadan
        // önceki önceliğine döner (4.1: eskiden hep "Normal" yapılıyordu).
        readonly Dictionary<int, uint> ecoPrio = new Dictionary<int, uint>();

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
                    if (!SetEcoQos(h, on)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    uint old;
                    if (on) { old = Native.GetPriorityClass(h); if (old != 0) ecoPrio[s.Pid] = old; }
                    else if (!ecoPrio.Remove(s.Pid, out old)) old = 0x20u;
                    Native.SetPriorityClass(h, on ? 0x40u : old);
                }
                finally { Native.CloseHandle(h); }
                s.Eco = on;
                if (s.S != null) { s.S.P.Eco = on; SetStatus(s, s.S.Hung); }
            }
            catch (Exception ex) { ShowErr(ex, "Verimlilik modu ayarlanamadı"); }
        }

        void Priority_Click(object sender, RoutedEventArgs e)
        {
            ProcessPriorityClass pc;
            if (Sel == null || !Enum.TryParse((string)((MenuItem)sender).Tag, out pc)) return;
            if (pc == ProcessPriorityClass.RealTime &&
                MsgShow(this, "Gerçek zamanlı öncelik sistemi kilitleyebilir. Yine de uygulansın mı?", "Uyarı",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            WithProc(p => p.PriorityClass = pc);
        }

        void Affinity_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            Process p = null;
            long mask;
            try
            {
                p = Process.GetProcessById(s.Pid);
                mask = (long)p.ProcessorAffinity;
            }
            catch (Exception ex) { if (p != null) p.Dispose(); ShowErr(ex, "Benzeşim okunamadı"); return; }

            int n = Math.Min(cores, 64);
            var win = Dlg.Make(this, Loc.T("Benzeşim") + " — " + s.Name, 470);
            var root = new StackPanel { Margin = new Thickness(22) };
            var intro = Dlg.Text(Loc.T("Bu işlemin çalışabileceği işlemci çekirdeklerini seç:"));
            intro.Margin = new Thickness(0, 0, 0, 14);
            root.Children.Add(intro);
            var wrap = new WrapPanel();
            var boxes = new List<CheckBox>();
            for (int i = 0; i < n; i++)
            {
                var cb = new CheckBox { Content = Loc.T("Çekirdek") + " " + i, IsChecked = (mask & (1L << i)) != 0, Width = 105, Margin = new Thickness(0, 0, 0, 10) };
                boxes.Add(cb);
                wrap.Children.Add(cb);
            }
            root.Children.Add(new ScrollViewer { Content = wrap, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

            var btns = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var all = Dlg.Btn(Loc.T("Tümünü seç"), null, (a, b) => { foreach (var c in boxes) c.IsChecked = true; });
            all.Margin = new Thickness(0);
            DockPanel.SetDock(all, Dock.Left);
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(Dlg.Btn(Loc.T("Tamam"), "AccentBtn", (a, b) =>
            {
                long m = 0;
                for (int i = 0; i < boxes.Count; i++) if (boxes[i].IsChecked == true) m |= 1L << i;
                if (m == 0)
                {
                    MsgShow(win, "En az bir çekirdek seçmelisin.", "Benzeşim", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                try { p.ProcessorAffinity = (IntPtr)m; win.Close(); }
                catch (Exception ex2) { ShowErr(ex2, "Benzeşim ayarlanamadı"); }
            }));
            right.Children.Add(Dlg.Btn(Loc.T("İptal"), null, (a, b) => win.Close()));
            btns.Children.Add(all);
            btns.Children.Add(right);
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
            if (d.ShowDialog(this) != true) return;
            string file = d.FileName;
            int pid = s.Pid;
            Say(Loc.T("Bellek dökümü oluşturuluyor… (büyük işlemlerde biraz sürebilir)"), 60);
            try
            {
                await Task.Run(() =>
                {
                    bool ok = false;
                    try
                    {
                        using (var p = Process.GetProcessById(pid))
                        using (var fs = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.Write))
                        {
                            if (!Native.MiniDumpWriteDump(p.Handle, (uint)pid, fs.SafeFileHandle, 2, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero))
                                throw new Win32Exception(Marshal.GetLastWin32Error());
                            ok = true;
                        }
                    }
                    finally { if (!ok) try { File.Delete(file); } catch { } }          // yarım kalan dosya bırakılmaz
                });
                findMsgUntil = DateTime.MinValue;
                Dlg.Show(this, Loc.T("Döküm kaydedildi:") + "\n" + file, Loc.T("Bellek dökümü"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                findMsgUntil = DateTime.MinValue;
                ShowErr(ex, "Döküm oluşturulamadı");
            }
        }

        // ======================= YENİ GÖREV =======================
        // "Çalıştır" kutusundaki gibi: program adı, tam yol, klasör, belge ya da web adresi; ardından parametre yazılabilir
        static ProcessStartInfo ParseRun(string text)
        {
            string t = Environment.ExpandEnvironmentVariables((text ?? "").Trim());
            string file = t, args = "";
            if (t.StartsWith("\""))
            {
                int q = t.IndexOf('"', 1);
                if (q > 0) { file = t.Substring(1, q - 1); args = t.Substring(q + 1).Trim(); }
            }
            else if (t.IndexOf(' ') > 0 && !File.Exists(t) && !Directory.Exists(t))
            {
                // Boşluk yolun parçası olabilir ("C:\Program Files\x.exe /a"): var olan en uzun dosya yolu aranır
                int cutAt = t.IndexOf(' ');
                for (int i = t.LastIndexOf(' '); i > 0; i = t.LastIndexOf(' ', i - 1))
                    if (File.Exists(t.Substring(0, i))) { cutAt = i; break; }
                file = t.Substring(0, cutAt);
                args = t.Substring(cutAt + 1).Trim();
            }
            return new ProcessStartInfo(file, args)
            {
                UseShellExecute = true,
                WorkingDirectory = File.Exists(file) ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file)) : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
        }

        void RunNew_Click(object sender, RoutedEventArgs e)
        {
            var w = Dlg.Make(this, Loc.T("Yeni görev çalıştır"), 500);
            var sp = new StackPanel { Margin = new Thickness(22, 20, 22, 20) };
            var intro = Dlg.Text(Loc.T("Açmak istediğin program, klasör ya da belge adını yaz:"));
            intro.Margin = new Thickness(0, 0, 0, 10);
            sp.Children.Add(intro);
            var box = new TextBox { FontSize = 14 };
            sp.Children.Add(box);
            var adm = new CheckBox { Content = Loc.T("Bu görevi yönetici ayrıcalıklarıyla oluştur"), Margin = new Thickness(0, 14, 0, 0) };
            sp.Children.Add(adm);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var ok = Dlg.Btn(Loc.T("Çalıştır"), "AccentBtn", (a, b) =>
            {
                if (box.Text.Trim().Length == 0) return;
                try
                {
                    var psi = ParseRun(box.Text);
                    // 4.1: kutu işaretli değilse NABIZ yönetici olsa bile program normal izinle açılır (Görev Yöneticisi gibi)
                    if (adm.IsChecked != true) UserShell.Start(psi.FileName, psi.Arguments, psi.WorkingDirectory);
                    else
                    {
                        if (!isAdmin) psi.Verb = "runas";
                        Process.Start(psi);
                    }
                    w.Close();
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { }          // izin penceresi iptal edildi
                catch (Exception ex) { Dlg.Show(w, ex.Message, Loc.T("Başlatılamadı"), MessageBoxButton.OK, MessageBoxImage.Warning); }
            });
            ok.IsDefault = true;
            row.Children.Add(ok);
            row.Children.Add(Dlg.Btn(Loc.T("Gözat…"), null, (a, b) =>
            {
                var d = new OpenFileDialog { Filter = Loc.T("Programlar") + "|*.exe;*.bat;*.cmd;*.msc;*.lnk|" + Loc.T("Tümü") + "|*.*" };
                if (d.ShowDialog(w) == true) box.Text = "\"" + d.FileName + "\"";
            }));
            row.Children.Add(Dlg.Btn(Loc.T("İptal"), null, (a, b) => w.Close()));
            sp.Children.Add(row);
            w.Content = sp;
            w.Loaded += (a, b) => box.Focus();
            w.ShowDialog();
        }
    }
}
