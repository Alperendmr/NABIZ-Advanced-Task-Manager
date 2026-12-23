using System;
using System.Globalization;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace Nabiz
{
    // Başlangıç uygulamaları sayfası
    public partial class MainWindow
    {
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
                StartInfo.Text = string.Format(Loc.T("Windows ile birlikte açılan programları yönet   •   {0} program, {1} etkin"), list.Count, list.Count(x => x.Enabled));
                StartNote.Text = Loc.T(startMeasured ? "Başlangıç etkisi, Windows'un son açılışta ölçtüğü değerlerden gelir (işlemci süresi ve disk kullanımı)."
                    : "Başlangıç etkisi tahminidir: çalışan işlemin toplam CPU ve disk kullanımına göre hesaplanır.");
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

            try { AddStore(list); } catch { }

            // Başlangıç etkisi: Windows'un son açılıştaki kendi ölçümü (yönetici gerekir); yoksa çalışan işlemlerden tahmin
            var measured = MeasuredStartup();
            startMeasured = measured != null;
            var running = measured == null ? RunningTotals() : null;
            foreach (var it in list)
            {
                string exe = it.ExePath ?? "";
                bool there = exe.Length > 0 && File.Exists(exe);
                it.Icon = Icons.Get(there ? exe : "", it.Name);
                if (string.IsNullOrEmpty(it.Publisher)) it.Publisher = there ? Publisher(exe) : "";
                double[] u = null;
                if (measured != null) { if (!measured.TryGetValue(exe, out u) && exe.Length > 0) measured.TryGetValue(System.IO.Path.GetFileName(exe), out u); }
                else running.TryGetValue(exe, out u);
                it.Impact = u == null ? "Ölçülmedi" : u[0] > 1.0 || u[1] > 3 * 1048576.0 ? "Yüksek" : u[0] > 0.3 || u[1] > 300 * 1024.0 ? "Orta" : "Düşük";
            }
            return list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        volatile bool startMeasured;

        // Görev Yöneticisi'nin kullandığı ölçüm: ...\WDI\LogFiles\StartupInfo\<kullanıcı>_StartupInfo<n>.xml
        // Dönen: exe yolu (ve dosya adı) → [işlemci saniyesi, disk baytı]; okunamıyorsa null
        static Dictionary<string, double[]> MeasuredStartup()
        {
            try
            {
                string sid;
                using (var id = WindowsIdentity.GetCurrent()) sid = id.User.Value;
                var f = new DirectoryInfo(System.IO.Path.Combine(Environment.SystemDirectory, @"WDI\LogFiles\StartupInfo"))
                    .GetFiles(sid + "_StartupInfo*.xml").OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
                if (f == null) return null;
                var d = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in System.Xml.Linq.XDocument.Load(f.FullName).Descendants("Process"))
                {
                    string name = (string)p.Attribute("Name") ?? "";
                    if (name.Length == 0) continue;
                    double cpu, io;
                    double.TryParse((string)p.Element("CpuUsage") ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out cpu);
                    double.TryParse((string)p.Element("DiskUsage") ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out io);
                    foreach (string k in new[] { name, System.IO.Path.GetFileName(name) }.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        double[] u;
                        if (!d.TryGetValue(k, out u)) d[k] = u = new double[2];
                        u[0] += cpu / 1e6;               // mikrosaniye
                        u[1] += io;
                    }
                }
                return d.Count > 0 ? d : null;
            }
            catch { return null; }
        }

        // Çalışan işlemlerin toplamı: exe yolu → [işlemci saniyesi, disk baytı]
        Dictionary<string, double[]> RunningTotals()
        {
            var d = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var st in states.Values)
            {
                if (string.IsNullOrEmpty(st.Path)) continue;
                double[] u;
                if (!d.TryGetValue(st.Path, out u)) d[st.Path] = u = new double[2];
                u[0] += st.CpuTicks / 1e7;
                u[1] += (double)st.Read + st.Write;
            }
            return d;
        }

        // ---- Mağaza (paketli) uygulamaların başlangıç görevleri (4.1) ----
        // Spotify, Telefon Bağlantısı, Terminal gibi Mağaza uygulamaları kayıt defterinin Run bölümünü kullanmaz; durumları
        // paket ayarlarında tutulur. Eskiden listede hiç görünmüyorlardı.
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string src, StringBuilder dst, int len, IntPtr res);

        static string Indirect(string s)
        {
            if (string.IsNullOrEmpty(s) || s[0] != '@') return s ?? "";
            var sb = new StringBuilder(512);
            return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : "";
        }

        static void AddStore(List<StartupItem> list)
        {
            const string model = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\";
            using (var sys = Registry.CurrentUser.OpenSubKey(model + "SystemAppData"))
            {
                if (sys == null) return;
                Dictionary<string, string> packs = null;          // paket ailesi → paketin tam adı
                foreach (string pfn in sys.GetSubKeyNames())
                    using (var p = sys.OpenSubKey(pfn))
                    {
                        if (p == null) continue;
                        foreach (string task in p.GetSubKeyNames())
                            using (var t = p.OpenSubKey(task))
                            {
                                object st = t == null ? null : t.GetValue("State");
                                if (!(st is int)) continue;
                                if (packs == null)
                                {
                                    packs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                    using (var r = Registry.CurrentUser.OpenSubKey(model + @"Repository\Packages"))
                                        if (r != null)
                                            foreach (string full in r.GetSubKeyNames())
                                            {
                                                var q = full.Split('_');                 // Ad_Sürüm_Mimari_Kaynak_Yayıncı
                                                if (q.Length >= 5) packs[q[0] + "_" + q[q.Length - 1]] = full;
                                            }
                                }
                                string fullName, name = "", root = "", exe = "", pub = "";
                                if (!packs.TryGetValue(pfn, out fullName)) continue;                // kaldırılmış uygulamadan kalan kayıt
                                using (var pk = Registry.CurrentUser.OpenSubKey(model + @"Repository\Packages\" + fullName))
                                    if (pk != null) { name = Indirect(pk.GetValue("DisplayName") as string); root = pk.GetValue("PackageRootFolder") as string ?? ""; }
                                if (!StoreTask(root, task, ref exe, ref pub)) continue;             // başlangıç görevi değil
                                list.Add(new StartupItem
                                {
                                    Key = "store|" + pfn + "|" + task,
                                    Name = name.Length > 0 ? name : pfn.Split('_')[0],
                                    Command = exe.Length > 0 ? exe : fullName,
                                    Source = "Mağaza uygulaması",
                                    StoreKey = model + @"SystemAppData\" + pfn + "\\" + task,
                                    StoreState = (int)st,
                                    Enabled = (int)st == 2 || (int)st == 4,
                                    Publisher = pub,
                                    ExePath = exe
                                });
                            }
                    }
            }
        }

        // Paket tanımında bu başlangıç görevi var mı, hangi programı açıyor, yayıncısı kim?
        static bool StoreTask(string root, string task, ref string exe, ref string pub)
        {
            try
            {
                var doc = System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(root, "AppxManifest.xml"));
                var pn = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "PublisherDisplayName");
                if (pn != null && !pn.Value.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) pub = pn.Value;
                var hit = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "StartupTask" && string.Equals((string)e.Attribute("TaskId"), task, StringComparison.OrdinalIgnoreCase));
                if (hit == null) return false;
                for (var e = hit.Parent; e != null && exe.Length == 0; e = e.Parent)
                {
                    string x = (string)e.Attribute("Executable");
                    if (!string.IsNullOrEmpty(x)) exe = System.IO.Path.Combine(root, x.Replace('/', '\\'));
                }
                return true;
            }
            catch { return false; }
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

        // ---- Kısayolun hedefi (IShellLink) ----
        // 4.1: Windows'un kısayol nesnesi doğrudan kullanılır. Eskiden WScript.Shell "dynamic" ile çağrılıyordu; ilk kullanımda
        // C# çalışma zamanı derleyicisi yükleniyor (~100 ms ve birkaç MB bellek), betik desteği kapalı bilgisayarlarda ise hiç çalışmıyordu.
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int len, IntPtr findData, uint flags);
        }

        static string ResolveLnk(string file)
        {
            if (!file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return file;
            object o = null;
            try
            {
                o = new ShellLink();
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Load(file, 0);
                var sb = new StringBuilder(1024);
                ((IShellLinkW)o).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                return sb.Length == 0 ? file : sb.ToString();
            }
            catch { return file; }
            finally { if (o != null) try { Marshal.ReleaseComObject(o); } catch { } }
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

        void SetStartup(StartupItem s, bool enable)
        {
            try
            {
                if (s.StoreKey != null)
                {
                    if (s.StoreState == 3 || s.StoreState == 4) throw new InvalidOperationException(Loc.T("Bu uygulamanın başlangıç ayarını kuruluş ilkesi yönetiyor."));
                    using (var k = Registry.CurrentUser.OpenSubKey(s.StoreKey, true))
                    {
                        if (k == null) throw new InvalidOperationException(Loc.T("Kayıt bulunamadı; sayfayı yenile."));
                        k.SetValue("State", enable ? 2 : 1, RegistryValueKind.DWord);          // 2 açık, 1 kullanıcı kapattı
                        if (enable) k.SetValue("UserEnabledStartupOnce", 1, RegistryValueKind.DWord);
                    }
                    s.StoreState = enable ? 2 : 1;
                }
                else
                    using (var k = s.Hive.CreateSubKey(ApprovedPath + s.ApprovedName))
                    {
                        // Görev Yöneticisi'nin yazdığı biçim: 2 = açık, 3 = kapalı + kapatılma zamanı
                        var data = new byte[12];
                        data[0] = (byte)(enable ? 2 : 3);
                        if (!enable) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
                        k.SetValue(s.ApprovedValue, data, RegistryValueKind.Binary);
                    }
                s.Enabled = enable;
            }
            catch (InvalidOperationException ex) { ShowErr(ex, "Değiştirilemedi"); }
            catch (Exception ex)
            {
                Dlg.Show(this, ex.Message + "\n\n" + Loc.T("Sistem girişleri için programı yönetici olarak çalıştır."),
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
            ShowInFolder(p);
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
    }
}
