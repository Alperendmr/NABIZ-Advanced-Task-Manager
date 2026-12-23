using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nabiz
{
    // Ağ bağlantıları ve ağ araçları
    public partial class MainWindow
    {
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
            int t4 = 0, u4 = 0, t6 = 0, u6 = 0;
            foreach (var c in netItems)
                switch (c.Proto) { case "TCP": t4++; break; case "UDP": u4++; break; case "TCPv6": t6++; break; case "UDPv6": u6++; break; }
            TgTcp.Content = "TCP  " + t4;
            TgUdp.Content = "UDP  " + u4;
            TgTcp6.Content = "TCPv6  " + t6;
            TgUdp6.Content = "UDPv6  " + u6;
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
                t = NetAdapters.Gateway() ?? "";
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
            else if (tool == "tracert")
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
            bool needHost = tool == "ping" || tool == "tracert" || tool == "nslookup" || tool == "port";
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
                case "nslookup":
                    exe = "nslookup.exe";
                    args = dns.Length > 0 ? new[] { "-type=" + dnsRec, host, dns } : new[] { "-type=" + dnsRec, host };
                    break;
                case "wifiprof": exe = "netsh.exe"; args = new[] { "wlan", "show", "profiles" }; break;
                case "ipconfig": exe = "ipconfig.exe"; args = new[] { "/all" }; break;
                case "ipsum": exe = "ipconfig.exe"; args = new string[0]; break;
                case "flushdns": exe = "ipconfig.exe"; args = new[] { "/flushdns" }; break;
                case "wifi": exe = "netsh.exe"; args = new[] { "wlan", "show", "interfaces" }; break;
            }

            var cts = new System.Threading.CancellationTokenSource();
            toolCts = cts;
            runLines.Clear();
            SetToolSummary(null);
            AppendTool("\n> " + (exe != null ? exe + " " + string.Join(" ", args) : Loc.T("Port testi") + " " + host + ":" + ToolPort.Text) + "\n");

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
            map.TryGetValue(c.Pid, out it);
            // Tek soru yeter: önemli sistem işlemi / "her zaman sor" ayarı kendi sorusunu sorar
            bool asks = it != null && (AppSettings.ConfirmEnd || critical.Contains(it.Name));
            if (asks ? !Confirm(it) : Dlg.Show(this, string.Format(Loc.T("“{0}” (PID {1}) sonlandırılsın mı?"), c.Proc, c.Pid), Loc.T("Onay"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (it != null) { RunFor(it, () => WithProc(p => p.Kill())); return; }
            try { using (var p = Process.GetProcessById(c.Pid)) p.Kill(); }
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
                Dlg.Show(this, r == 5 ? Loc.T("Erişim reddedildi. Programı yönetici olarak çalıştır.") : Loc.T("Bağlantı kesilemedi (hata ") + r + ").",
                    Loc.T("Bağlantı kesilemedi"), MessageBoxButton.OK, MessageBoxImage.Warning);
            else LoadNet();
        }

        void NetOpenLoc_Click(object sender, RoutedEventArgs e)
        {
            var c = SelConn;
            if (c == null) return;
            ProcessItem it;
            if (map.TryGetValue(c.Pid, out it)) ShowInFolder(it.Path);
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
