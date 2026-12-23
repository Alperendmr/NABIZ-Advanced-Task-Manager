using System;
using System.Linq;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Nabiz
{
    // İşlem başına ağ kullanımı (gönderilen / alınan bayt).
    // Windows olay izleme (ETW) ile çalışır; Windows bu oturumu yalnızca YÖNETİCİ izniyle açmaya izin verir.
    // Yönetici değilsek Running = false kalır ve ağ sütunları boş görünür (program yine sorunsuz çalışır).
    public static class NetMon
    {
        public static volatile bool Running;
        public static volatile string Error = "";

        static TraceEventSession session;
        static readonly ConcurrentDictionary<int, long[]> totals = new ConcurrentDictionary<int, long[]>();
        // İşlem + bu bilgisayarın yerel IP adresi başına bayt: hangi uygulamanın hangi ağ kartından
        // ne kadar veri geçirdiği buradan bulunur (adaptör sekmeleri)
        static readonly ConcurrentDictionary<(int, IPAddress), long[]> byIp = new ConcurrentDictionary<(int, IPAddress), long[]>();
        // Bu bilgisayarın ağ kartı adresleri (her ölçümde yenilenir; yayımlandıktan sonra değiştirilmez)
        public static volatile HashSet<IPAddress> LocalIps;
        // Adres başına sayım baştan itibaren yapılır. Eskiden yalnızca bir ağ kartının uygulama listesi açıkken
        // sayılıyordu; kart seçilince liste neredeyse boş başlıyor, uygulamalar veri geldikçe tek tek ekleniyordu
        // ("Tümü" ise açılıştan beri trafiği olan tüm uygulamaları gösterdiği için ikisi tutarsızdı).
        public static volatile bool TrackIps = true;

        // Olay adına göre önbellek: türü (1 gönderme, 2 alma, 0 ilgisiz) ve alanların sırası.
        // Her olayda metin araması ve alan adı araması yapılmaz (olaylar yalnızca tek bir iş parçacığında işlenir).
        sealed class EvInfo { public int Kind, Size = -1, Saddr = -1, Daddr = -1; }
        static readonly Dictionary<string, EvInfo> evCache = new Dictionary<string, EvInfo>(StringComparer.Ordinal);

        static EvInfo Info(TraceEvent d, string n)
        {
            EvInfo e;
            if (evCache.TryGetValue(n, out e)) return e;
            e = new EvInfo();
            if (n.IndexOf("TcpIp", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("UdpIp", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (n.IndexOf("Send", StringComparison.OrdinalIgnoreCase) >= 0) e.Kind = 1;
                else if (n.IndexOf("Recv", StringComparison.OrdinalIgnoreCase) >= 0) e.Kind = 2;
            }
            if (e.Kind != 0)
            {
                e.Size = d.PayloadIndex("size");
                e.Saddr = d.PayloadIndex("saddr");
                e.Daddr = d.PayloadIndex("daddr");
                if (e.Size < 0) e.Kind = 0;
            }
            if (evCache.Count < 256) evCache[n] = e;
            return e;
        }

        static object Field(TraceEvent d, int i)
        {
            return i >= 0 && i < d.PayloadNames.Length ? d.PayloadValue(i) : null;
        }

        // Olaydaki adres alanı: kaynağa göre IPAddress, metin, 32 bit sayı (IPv4) ya da 16 baytlık dizi (IPv6) gelir.
        // 3.21.2: Kernel-Network kaynağı IPv4 adresini SAYI olarak verir (ağ bayt sırası, bellekte olduğu gibi).
        // Eskiden bu sayı metne çevrilip ayrıştırılıyordu; baytlar ters okunduğu için 192.168.1.5 → 5.1.168.192 oluyor,
        // hiçbir trafik bilgisayarın kendi adresiyle eşleşmiyordu: Ağ > Wi-Fi kartı seçilince uygulama listesi boştu.
        static IPAddress Ip(object o)
        {
            if (o == null) return null;
            var a = o as IPAddress;
            if (a != null) return a.IsIPv6LinkLocal && a.ScopeId != 0 ? new IPAddress(a.GetAddressBytes()) : a;
            var b = o as byte[];
            if (b != null) return b.Length == 4 || b.Length == 16 ? new IPAddress(b) : null;
            if (o is uint) return new IPAddress(BitConverter.GetBytes((uint)o));
            if (o is int) return new IPAddress(BitConverter.GetBytes((int)o));
            if (o is long && (long)o >= 0 && (long)o <= uint.MaxValue) return new IPAddress(BitConverter.GetBytes((uint)(long)o));
            IPAddress p;
            string t = o.ToString();
            if (t.Length > 0 && t.Length <= 10 && t.All(char.IsDigit))
            {
                uint u;
                return uint.TryParse(t, out u) ? new IPAddress(BitConverter.GetBytes(u)) : null;
            }
            return IPAddress.TryParse(t, out p) ? (p.ScopeId != 0 ? new IPAddress(p.GetAddressBytes()) : p) : null;
        }

        // Yerel adresler sayı olarak: her olayda adres nesnesi oluşturmadan eşleştirme (saniyede binlerce olay)
        static volatile Dictionary<uint, IPAddress> localV4;
        static volatile Dictionary<UInt128, IPAddress> localV6;

        // Bilgisayarın adresleri (kapsam kimliği atılmış: fe80::1%12 ile fe80::1 aynı sayılır)
        public static void SetLocalIps(IEnumerable<IPAddress> ips)
        {
            var norm = new HashSet<IPAddress>();
            var v4 = new Dictionary<uint, IPAddress>();
            var v6 = new Dictionary<UInt128, IPAddress>();
            foreach (var x in ips)
            {
                if (x == null) continue;
                var by = x.GetAddressBytes();
                var n = new IPAddress(by);
                norm.Add(n);
                if (by.Length == 4) v4[BitConverter.ToUInt32(by, 0)] = n;
                else if (by.Length == 16) v6[System.Runtime.InteropServices.MemoryMarshal.Read<UInt128>(by)] = n;
            }
            localV4 = v4;
            localV6 = v6;
            LocalIps = norm;
        }

        static IPAddress LocalOf(object saddr, object daddr, HashSet<IPAddress> ips)
        {
            var v4 = localV4;
            if (v4 != null)
            {
                IPAddress hit;
                if (saddr is uint && v4.TryGetValue((uint)saddr, out hit)) return hit;
                if (daddr is uint && v4.TryGetValue((uint)daddr, out hit)) return hit;
                if (saddr is uint && daddr is uint) return null;          // iki uç da yerel değil
            }
            IPAddress sa = Ip(saddr), da = Ip(daddr);
            return sa != null && ips.Contains(sa) ? sa : da != null && ips.Contains(da) ? da : null;
        }

        // ---- Başlatma (3.20.3) ----
        // Exe olarak yönetici izniyle açıldığında bile ağ sütunları "—" kalıyordu. İki neden:
        //  1) Eski yol Windows'un TEK "NT Kernel Logger" oturumunu kullanıyordu. Bu oturumu başka bir program da
        //     kullanıyorsa (ör. Trend Micro gibi güvenlik yazılımları) ikisi birbirinin oturumunu kapatır; NABIZ'inki
        //     düşünce bir daha açılmıyordu.
        //  2) Çekirdek sağlayıcısını açarken kitaplık yardımcı bir DLL (KernelTraceControl) yükler; tek dosyalık exe'de
        //     bu DLL'in yeri bulunamayabiliyordu (Visual Studio'dan çalıştırınca sorun yoktu).
        // Yeni sıra: (a) NABIZ'e özel adla, Windows'un "Microsoft-Windows-Kernel-Network" sağlayıcısı (yardımcı DLL
        // gerekmez, başka programlarla çakışmaz); olmazsa (b) özel adlı çekirdek oturumu; o da olmazsa (c) eski yol.
        // Oturum sonradan düşerse 5 sn sonra kendiliğinden yeniden kurulur (en çok 20 kez).
        static readonly Guid KernelNetwork = new Guid("7DD42A49-5329-4832-8DFD-43D979153A88");
        const string SessionName = "NABIZ-NetMon";
        static volatile bool stopping;
        public static volatile string Method = "";

        public static void Start()
        {
            if (Running || session != null) return;
            stopping = false;
            // 4.1: olaylar NABIZ açık kaldığı sürece dinlenir; bu iş kendi iş parçacığında yürür. Eskiden ortak havuzdan bir
            // iş parçacığını sürekli işgal ediyordu: 2 çekirdekli bilgisayarda diğer arka plan işleri gecikebiliyordu.
            new System.Threading.Thread(() =>
            {
                for (int attempt = 0; attempt < 20 && !stopping; attempt++)
                {
                    bool ran = false;
                    foreach (int m in new[] { 0, 1, 2 })
                    {
                        if (stopping) break;
                        if (m == 0 && userBroken) continue;
                        if (RunSession(m)) { ran = true; break; }
                    }
                    if (stopping) break;
                    // Hiçbir yol açılamadıysa (yönetici değil vb.) tekrar denemenin anlamı yok
                    if (!ran) break;
                    System.Threading.Thread.Sleep(5000);
                }
            }) { IsBackground = true, Name = "NetMon" }.Start();
        }

        // Oturumu kurar ve olaylar bitene kadar bekler. Kurulamazsa false; kurulup sonra düştüyse true.
        static bool RunSession(int method)
        {
            TraceEventSession s = null;
            try
            {
                s = new TraceEventSession(method == 2 ? KernelTraceEventParser.KernelSessionName : SessionName + (method == 1 ? "-K" : ""));
                s.StopOnDispose = true;
                s.BufferSizeMB = 8;                 // varsayılan 64 MB yerine küçük tampon (ağ olayları için yeterli)
                if (method == 0)
                {
                    // Alan adları (PID, size, saddr, daddr) Windows'un sağlayıcı tanımından okunur
                    var reg = new RegisteredTraceEventParser(s.Source);
                    reg.All += OnUserNetEvent;
                    s.EnableProvider(KernelNetwork, TraceEventLevel.Informational, ulong.MaxValue);
                    userSeen = 0; userHits = 0;
                    var mine = s;
                    // Güvenlik: olaylar geliyor ama hiçbiri okunamıyorsa (alan adları çözülemedi) bu yol bırakılır,
                    // çekirdek oturumuna geçilir
                    Task.Run(async () =>
                    {
                        await Task.Delay(20000);
                        if (ReferenceEquals(session, mine) && userSeen > 30 && userHits == 0)
                        {
                            userBroken = true;
                            try { mine.Dispose(); } catch { }
                        }
                    });
                }
                else
                {
                    s.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
                    s.Source.Kernel.All += OnKernelEvent;
                }
                session = s;
                Method = method == 0 ? "Kernel-Network" : method == 1 ? "Kernel (NABIZ)" : "NT Kernel Logger";
                Running = true;
                Error = "";
                s.Source.Process();    // olaylar gelirken burada bekler
                return true;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                try { if (s != null) s.Dispose(); } catch { }
                return false;
            }
            finally
            {
                Running = false;
                if (ReferenceEquals(session, s)) session = null;
            }
        }

        // Microsoft-Windows-Kernel-Network olayları: kimlik numarasına göre gönderme / alma (TCP ve UDP, IPv4 ve IPv6)
        //   gönderme: 10 (TCP v4), 26 (TCP v6), 42 (UDP v4), 58 (UDP v6)
        //   alma    : 11 (TCP v4), 27 (TCP v6), 43 (UDP v4), 59 (UDP v6)
        sealed class UserIdx { public int Pid = -1, Size = -1, Saddr = -1, Daddr = -1; }
        static readonly Dictionary<int, UserIdx> userIdx = new Dictionary<int, UserIdx>();

        static int Find(string[] names, string n)
        {
            for (int i = 0; i < names.Length; i++)
                if (string.Equals(names[i], n, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        static volatile bool userBroken;
        static long userSeen, userHits;

        // 4.1: olayın verisi doğrudan bellekten okunur (işlem no, boyut, hedef, kaynak). Adıyla okumak her olayda 5-6 nesne
        // ayırıyordu; hızlı indirmede saniyede on binlerce olay gelir ve NABIZ'in işlemci kullanımını bu belirler.
        // Alan sırası Windows sürümleri arasında değişmedi; yine de ilk olaylarda iki yöntemin sonucu karşılaştırılır,
        // tek bir fark çıkarsa ham okuma kapatılır.
        static int raw;                       // 0..7 denetleniyor, 8 güvenli, -1 kapalı

        static unsafe void OnUserNetEvent(TraceEvent d)
        {
            try
            {
                if (d.ProviderGuid != KernelNetwork) return;
                userSeen++;
                int id = (int)d.ID;
                bool send = id == 10 || id == 26 || id == 42 || id == 58;
                bool recv = id == 11 || id == 27 || id == 43 || id == 59;
                if (!send && !recv) return;
                bool v6 = id == 26 || id == 27 || id == 58 || id == 59;
                byte* p = d.EventDataLength >= (v6 ? 40 : 16) ? (byte*)d.DataStart : null;
                if (raw == 8 && p != null)
                {
                    userHits++;
                    AddRaw(*(int*)p, send, *(uint*)(p + 4), v6, p + 8);
                    return;
                }
                UserIdx x;
                if (!userIdx.TryGetValue(id, out x))
                {
                    var names = d.PayloadNames ?? new string[0];
                    x = new UserIdx { Pid = Find(names, "PID"), Size = Find(names, "size"), Saddr = Find(names, "saddr"), Daddr = Find(names, "daddr") };
                    userIdx[id] = x;
                }
                object so = Field(d, x.Size);
                if (so == null) return;
                long size = Convert.ToInt64(so);
                object po = Field(d, x.Pid);
                int pid = po != null ? Convert.ToInt32(po) : d.ProcessID;
                userHits++;
                object sa = Field(d, x.Saddr), da = Field(d, x.Daddr);
                if (raw >= 0 && p != null)
                {
                    IPAddress a1 = Ip(da), a2 = Ip(sa);
                    int w = v6 ? 16 : 4;
                    bool same = po != null && *(int*)p == pid && *(uint*)(p + 4) == size && a1 != null && a2 != null &&
                        new ReadOnlySpan<byte>(p + 8, w).SequenceEqual(a1.GetAddressBytes()) && new ReadOnlySpan<byte>(p + 8 + w, w).SequenceEqual(a2.GetAddressBytes());
                    raw = same ? raw + 1 : -1;
                }
                Add(pid, send, size, sa, da);
            }
            catch { }
        }

        static void OnKernelEvent(TraceEvent d)
        {
            try
            {
                string n = d.EventName;
                if (n == null) return;
                var ev = Info(d, n);
                if (ev.Kind == 0) return;
                object o = Field(d, ev.Size);
                if (o == null) return;
                Add(d.ProcessID, ev.Kind == 1, Convert.ToInt64(o), Field(d, ev.Saddr), Field(d, ev.Daddr));
            }
            catch { }
        }

        static void Count(ConcurrentDictionary<int, long[]> t, int pid, bool send, long size)
        {
            long[] a;
            if (!t.TryGetValue(pid, out a)) a = t.GetOrAdd(pid, _ => new long[2]);
            System.Threading.Interlocked.Add(ref a[send ? 0 : 1], size);
        }

        static void CountIp(int pid, IPAddress loc, bool send, long size)
        {
            long[] b;
            if (!byIp.TryGetValue((pid, loc), out b))
            {
                if (byIp.Count > 20000) byIp.Clear();          // çok uzun çalışmada sınırsız büyümesin
                b = byIp.GetOrAdd((pid, loc), _ => new long[2]);
            }
            System.Threading.Interlocked.Add(ref b[send ? 0 : 1], size);
        }

        // addr: önce hedef, sonra kaynak adres
        static unsafe void AddRaw(int pid, bool send, long size, bool v6, byte* addr)
        {
            if (pid < 0 || size <= 0) return;
            Count(totals, pid, send, size);
            if (!TrackIps) return;
            IPAddress loc = null;
            if (v6)
            {
                var m = localV6;
                if (m == null || m.Count == 0) return;
                if (!m.TryGetValue(System.Runtime.CompilerServices.Unsafe.ReadUnaligned<UInt128>(addr + 16), out loc))
                    m.TryGetValue(System.Runtime.CompilerServices.Unsafe.ReadUnaligned<UInt128>(addr), out loc);
            }
            else
            {
                var m = localV4;
                if (m == null || m.Count == 0) return;
                if (!m.TryGetValue(*(uint*)(addr + 4), out loc)) m.TryGetValue(*(uint*)addr, out loc);
            }
            if (loc != null) CountIp(pid, loc, send, size);
        }

        static void Add(int pid, bool send, long size, object saddr, object daddr)
        {
            if (pid < 0 || size <= 0) return;
            Count(totals, pid, send, size);
            var ips = TrackIps ? LocalIps : null;
            if (ips == null || ips.Count == 0) return;
            IPAddress loc = LocalOf(saddr, daddr, ips);
            if (loc != null) CountIp(pid, loc, send, size);
        }

        public static void Stop()
        {
            stopping = true;
            try
            {
                if (session != null) session.Dispose();
            }
            catch { }
            session = null;
            Running = false;
        }

        // Verilen adreslerden geçen trafik: işlem kimliği → [gönderilen, alınan] bayt
        public static Dictionary<int, long[]> TotalsFor(HashSet<IPAddress> addrs)
        {
            var d = new Dictionary<int, long[]>();
            if (addrs == null || addrs.Count == 0) return d;
            foreach (var kv in byIp)
            {
                if (!addrs.Contains(kv.Key.Item2)) continue;
                long[] a;
                if (!d.TryGetValue(kv.Key.Item1, out a)) { a = new long[2]; d[kv.Key.Item1] = a; }
                a[0] += kv.Value[0]; a[1] += kv.Value[1];
            }
            return d;
        }

        // Kapanan işlemin sayaçları silinir. Eskiden hiç silinmiyordu: uzun çalışmada (günlerce, binlerce kısa ömürlü
        // işlem) her saniye kopyalanan toplam tablosu büyüyordu.
        public static void Forget(int pid)
        {
            Forget(new[] { pid });
        }

        // 4.0: kapanan işlemler tek geçişte silinir (eskiden her işlem için adres tablosu baştan sona dolaşılıyordu)
        public static void Forget(ICollection<int> pids)
        {
            if (pids == null || pids.Count == 0) return;
            long[] x;
            foreach (int pid in pids) totals.TryRemove(pid, out x);
            if (byIp.Count == 0) return;
            var set = pids as HashSet<int> ?? new HashSet<int>(pids);
            foreach (var kv in byIp)
                if (set.Contains(kv.Key.Item1)) byIp.TryRemove(kv.Key, out x);
        }

        // Tek işlemin toplam gönderilen / alınan baytı (her saniye tüm tabloyu kopyalamadan)
        public static bool TryGet(int pid, out long sent, out long recv)
        {
            long[] a;
            if (totals.TryGetValue(pid, out a))
            {
                sent = System.Threading.Interlocked.Read(ref a[0]);
                recv = System.Threading.Interlocked.Read(ref a[1]);
                return true;
            }
            sent = recv = 0;
            return false;
        }
    }
}
