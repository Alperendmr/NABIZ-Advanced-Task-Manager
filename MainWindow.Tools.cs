using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
namespace Nabiz
{
    // Araçlar: dosyayı kullanan programlar, güvenlik denetimi, yüklü modüller
    public partial class MainWindow
    {
        void Tools_Click(object sender, RoutedEventArgs e)
        {
            if (MenuToggled(sender)) return;
            var target = (UIElement)sender;
            var cm = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
            Action<string, Action> add = (t, act) =>
            {
                var mi = new MenuItem { Header = Loc.L(t) };
                mi.Click += (a, b) => act();
                cm.Items.Add(mi);
            };
            add("Hızlı tanı (bilgisayar neden yavaş?)", OpenDiag);
            add("Dosyayı hangi program kullanıyor?…", () => ShowFileLocks(null));
            add("Mini pencere", ToggleMini);
            cm.Items.Add(new Separator());
            add("Listeyi CSV'ye aktar…", () => ExportCsv_Click(null, null));
            add("Kaynak İzleyicisi'ni aç (resmon)", () => Resmon_Click(null, null));
            TrackMenu(cm, target);
            cm.IsOpen = true;
        }

        // ======================= DOSYAYI KİM KULLANIYOR? =======================
        void ShowFileLocks(string start)
        {
            var w = Dlg.Make(this, Loc.T("Dosyayı hangi program kullanıyor?"), 640, false, 470);
            var root = new DockPanel { Margin = new Thickness(20, 18, 20, 18) };
            var top = new StackPanel();
            DockPanel.SetDock(top, Dock.Top);
            top.Children.Add(Dlg.Text(Loc.T("“Dosya başka bir programda açık” hatası alıyorsan dosyayı ya da klasörü seç; onu açık tutan programlar listelenir.")));
            var line = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var box = new TextBox();
            var result = new StackPanel();
            var info = Dlg.Text("", "TextDim", 12);
            info.Margin = new Thickness(2, 10, 0, 8);
            bool working = false;
            Action find = null;
            find = async () =>
            {
                string path = box.Text.Trim().Trim('"');
                if (path.Length == 0 || working) return;
                result.Children.Clear();
                if (!File.Exists(path) && !Directory.Exists(path)) { info.Text = Loc.T("Dosya ya da klasör bulunamadı."); return; }
                working = true;
                info.Text = Loc.T("Aranıyor…");
                try
                {
                    int files = 0;
                    bool cut = false;
                    var list = await Task.Run(() => FileLocks.Find(path, out files, out cut));
                    info.Text = list.Count == 0 ? Loc.T("Şu an hiçbir program kullanmıyor.") + (isAdmin ? "" : "  " + Loc.T("(Yönetici olarak çalıştırılırsa sistem programları da görünür.)"))
                        : string.Format(Loc.T("{0} program kullanıyor:"), list.Count);
                    if (files > 1) info.Text += "  " + string.Format(Loc.T(cut ? "(ilk {0} dosyaya bakıldı)" : "({0} dosyaya bakıldı)"), files);
                    foreach (var h in list) result.Children.Add(LockRow(h, w, async () => { await Task.Delay(700); find(); }));
                }
                catch (Exception ex) { info.Text = Loc.T("Bakılamadı: ") + ex.Message; }
                finally { working = false; }
            };
            var bFind = Dlg.Btn(Loc.T("Bul"), "AccentBtn", (a, b) => find());
            var bDir = Dlg.Btn(Loc.T("Klasör…"), null, (a, b) =>
            {
                var d = new OpenFolderDialog();
                if (d.ShowDialog(w) == true) { box.Text = d.FolderName; find(); }
            });
            var bFile = Dlg.Btn(Loc.T("Dosya…"), null, (a, b) =>
            {
                var d = new OpenFileDialog { Filter = Loc.T("Tümü") + "|*.*", CheckFileExists = true };
                if (d.ShowDialog(w) == true) { box.Text = d.FileName; find(); }
            });
            foreach (var b in new[] { bFind, bDir, bFile }) { DockPanel.SetDock(b, Dock.Right); line.Children.Add(b); }
            line.Children.Add(Dlg.Hinted(box, Loc.T("Dosya ya da klasör yolu")));
            box.KeyDown += (a, b) => { if (b.Key == Key.Enter) find(); };
            top.Children.Add(line);
            top.Children.Add(info);
            root.Children.Add(top);
            root.Children.Add(new ScrollViewer { Content = result, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            w.Content = root;
            // Dosya pencereye sürüklenip bırakılabilir (NABIZ yönetici olarak çalışırken Windows buna izin vermez)
            w.AllowDrop = true;
            w.Drop += (a, b) =>
            {
                var f = b.Data.GetData(DataFormats.FileDrop) as string[];
                if (f != null && f.Length > 0) { box.Text = f[0]; find(); }
            };
            w.Loaded += (a, b) => { box.Focus(); if (!string.IsNullOrEmpty(start)) { box.Text = start; find(); } };
            w.Show();
        }

        UIElement LockRow(FileLocks.Holder h, Window w, Action refresh)
        {
            ProcessItem it;
            map.TryGetValue(h.Pid, out it);
            var card = new Border { Padding = new Thickness(14, 10, 10, 10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(10) };
            card.SetResourceReference(Border.BackgroundProperty, "CardBg");
            var d = new DockPanel();
            var kill = Dlg.Btn(Loc.T("Sonlandır"), "DangerBtn", (a, b) =>
            {
                if (it == null || Dlg.Show(w, string.Format(Loc.T("“{0}” (PID {1}) sonlandırılsın mı?"), it.Name, it.Pid), Loc.T("Onay"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                RunFor(it, () => WithProc(p => p.Kill()));
                refresh();
            });
            var go = Dlg.Btn(Loc.T("İşleme git"), null, (a, b) => { RevealProc(h.Pid); Activate(); });
            kill.Padding = go.Padding = new Thickness(12, 6, 12, 6);
            kill.IsEnabled = go.IsEnabled = it != null;
            DockPanel.SetDock(kill, Dock.Right);
            DockPanel.SetDock(go, Dock.Right);
            var img = new Image { Width = 20, Height = 20, Margin = new Thickness(0, 0, 12, 0), Source = it != null ? it.Icon : null, VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(Dlg.Text(it != null ? it.Title : h.App, "TextStrong", 13, true));
            sp.Children.Add(Dlg.Text((it != null ? it.Name + "  ·  " : "") + "PID " + h.Pid + (h.Service.Length > 0 ? "  ·  " + Loc.T("Hizmet") + ": " + h.Service : ""), "TextDim", 11.5));
            d.Children.Add(kill);
            d.Children.Add(go);
            d.Children.Add(img);
            d.Children.Add(sp);
            card.Child = d;
            return card;
        }

        // ======================= GÜVENLİK DENETİMİ =======================
        static string TrustText(Trust.Result r)
        {
            if (r.State < 0) return Loc.T("— (denetlenemedi)");
            if (r.State == 0) return Loc.T("İmzasız");
            if (r.State == 3) return Loc.T("Mağaza uygulaması  ·  paketi Windows denetler");
            string t = Loc.T(r.State == 1 ? "Doğrulandı" : "GEÇERSİZ (dosya değiştirilmiş olabilir)");
            return r.Signer.Length > 0 ? t + "  ·  " + r.Signer : t;
        }

        async void Security_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            if (string.IsNullOrEmpty(s.Path) || !File.Exists(s.Path)) { Say(Loc.T("Bu işlemin dosya yolu okunamadı (yönetici gerekebilir)."), 4); return; }
            string path = s.Path;
            var w = Dlg.Make(this, Loc.T("Güvenlik denetimi") + " — " + s.Name, 560);
            var sp = new StackPanel { Margin = new Thickness(22, 20, 22, 20) };
            Func<string, string, TextBlock> add = (k, v) =>
            {
                var lab = Dlg.Text(Loc.T(k), "TextDim", 11.5);
                lab.Margin = new Thickness(0, 10, 0, 2);
                var val = Dlg.Text(v, "Text", 13, true);
                sp.Children.Add(lab);
                sp.Children.Add(val);
                return val;
            };
            sp.Children.Add(Dlg.Text(s.Title, "TextStrong", 16, true));
            add("Dosya", path);
            add("Yayıncı (dosyanın kendi beyanı)", string.IsNullOrEmpty(s.Company) ? "—" : s.Company);
            var sig = add("Dijital imza", Loc.T("Denetleniyor…"));
            var sha = add("SHA-256 özeti", Loc.T("Hesaplanıyor…"));
            sha.FontFamily = new FontFamily("Consolas");
            sha.FontSize = 12;
            var note = Dlg.Text(Loc.T("Geçerli imza, dosyanın imzalayan şirketten geldiğini ve sonradan değiştirilmediğini gösterir. İmzasız olması tek başına zararlı demek değildir. VirusTotal düğmesi dosyayı göndermez; yalnızca özetini (SHA-256) aratıp daha önce taranmış mı diye bakar."), "TextDim", 11.5);
            note.Margin = new Thickness(0, 14, 0, 0);
            sp.Children.Add(note);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            string hash = null;
            var vt = Dlg.Btn(Loc.T("VirusTotal'da ara"), "AccentBtn", (a, b) =>
            {
                try { UserShell.Start("https://www.virustotal.com/gui/file/" + hash); } catch { }
            });
            var cp = Dlg.Btn(Loc.T("Özeti kopyala"), null, (a, b) => Copy(hash));
            vt.IsEnabled = cp.IsEnabled = false;
            row.Children.Add(vt);
            row.Children.Add(cp);
            row.Children.Add(Dlg.Btn(Loc.T("Kapat"), null, (a, b) => w.Close()));
            sp.Children.Add(row);
            w.Content = sp;
            w.Show();
            var r = await Task.Run(() => Trust.Check(path));
            sig.Text = TrustText(r);
            sig.SetResourceReference(TextBlock.ForegroundProperty, r.State == 1 || r.State == 3 ? "hGreen" : r.State == 2 ? "hRed" : "hAmber");
            try
            {
                hash = await Task.Run(() => Trust.Sha256(path));
                sha.Text = hash;
                vt.IsEnabled = cp.IsEnabled = true;
            }
            catch (Exception ex) { sha.Text = ex.Message; }
        }

        // ======================= YÜKLÜ MODÜLLER (DLL) =======================
        sealed class ModRow
        {
            public string Name { get; set; }
            public string Version { get; set; }
            public string Company { get; set; }
            public string Path { get; set; }
        }

        async void Modules_Click(object sender, RoutedEventArgs e)
        {
            var s = Sel;
            if (s == null) return;
            int pid = s.Pid;
            string name = s.Name;
            try
            {
                // Arka planda okunur (yüzlerce DLL'in sürüm bilgisi diskten gelir; eskiden pencere bu sırada donuyordu)
                var list = await Task.Run(() =>
                {
                    var l = new List<ModRow>();
                    using (var p = Process.GetProcessById(pid))
                        foreach (ProcessModule m in p.Modules)
                        {
                            string v = "", c = "";
                            try { v = m.FileVersionInfo.FileVersion ?? ""; c = m.FileVersionInfo.CompanyName ?? ""; } catch { }
                            l.Add(new ModRow { Name = m.ModuleName, Version = v, Company = c, Path = m.FileName });
                        }
                    l.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                    return l;
                });
                var w = Dlg.Make(this, name + " – " + Loc.T("Yüklü modüller") + " (" + list.Count + ")", 960, false, 600);
                var root = new DockPanel { Margin = new Thickness(16) };
                var box = new TextBox { Margin = new Thickness(0, 0, 0, 10) };
                var search = Dlg.Hinted(box, Loc.T("Modül ara…  (ad, yayıncı ya da yol)"));
                DockPanel.SetDock(search, Dock.Top);
                var g = new DataGrid { AutoGenerateColumns = false };
                foreach (var c in new[] { new[] { "Ad", "Name", "200", "CellName" }, new[] { "Sürüm", "Version", "150", "CellDim" }, new[] { "Yayıncı", "Company", "190", "CellSec" }, new[] { "Yol", "Path", "*", "CellFaint" } })
                    g.Columns.Add(new DataGridTextColumn
                    {
                        Header = Loc.L(c[0]), Binding = new Binding(c[1]), ElementStyle = (Style)FindResource(c[3]),
                        Width = c[2] == "*" ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(double.Parse(c[2], Inv))
                    });
                ColumnFit.Attach(g);
                var lv = new ListCollectionView(list);
                g.ItemsSource = lv;
                box.TextChanged += (a, b) =>
                {
                    string q = box.Text.Trim();
                    if (q.Length == 0) { lv.Filter = null; return; }
                    lv.Filter = o =>
                    {
                        var m = (ModRow)o;
                        return m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Path.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Company.Contains(q, StringComparison.OrdinalIgnoreCase);
                    };
                };
                root.Children.Add(search);
                root.Children.Add(g);
                w.Content = root;
                w.Loaded += (a, b) => box.Focus();
                w.Show();
            }
            catch (Exception ex) { ShowErr(ex, "Modüller okunamadı (yönetici gerekebilir)"); }
        }
    }
}
