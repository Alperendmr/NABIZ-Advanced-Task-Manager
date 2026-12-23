using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Nabiz
{
    // ---- Ağ kartları ----
    // 4.1: Eskiden her saniye tüm ağ kartları, adresleri, ağ geçitleri ve donanım bilgileri Windows'tan baştan okunuyordu
    // (ölçümün en pahalı parçasıydı; saniyede yüzlerce KB çöp nesne). Bunlar neredeyse hiç değişmez: artık bir kez okunur,
    // Windows "ağ değişti" dediğinde (kablo takıldı, Wi-Fi / VPN bağlandı, adres değişti) ve 60 sn'de bir yenilenir.
    // Her ölçümde yalnızca kartın bayt sayaçları ve bağlantı hızı okunur.
    static partial class NetAdapters
    {
        public sealed class Nic
        {
            public string Id, Name, Type, Ip4 = "-", Ip6 = "-", Ips = "", Mac = "-", Speed = "-";
            public int Index;
            public bool HasGw, Hw;
            public double RxBps, TxBps;
            internal long rx = -1, tx = -1, link = -1;
            internal NetworkInterface ni;
        }

        static Nic[] nics = new Nic[0];
        static volatile bool stale = true;
        static bool hooked;
        static long readAt;

        // "...-WFP Native MAC Layer LightWeight Filter-0000", "...-Npcap Packet Driver (NPCAP)-0000" gibi süzgeç katmanları
        // ayrı kart değildir (aynı trafiği bir daha sayıyordu)
        [GeneratedRegex(@"-[^-]*(Filter|Scheduler|Npcap|NPCAP|Packet Driver)[^-]*-\d{4}$")]
        private static partial Regex FilterIf();

        public static Nic[] Read(double dt)
        {
            if (!hooked)
            {
                hooked = true;
                try
                {
                    NetworkChange.NetworkAddressChanged += (s, e) => stale = true;
                    NetworkChange.NetworkAvailabilityChanged += (s, e) => stale = true;
                }
                catch { }
            }
            long now = Environment.TickCount64;
            if (stale || now - readAt > 60000)
            {
                stale = false;
                readAt = now;
                try { Refresh(); } catch { }
            }
            foreach (var n in nics)
            {
                long rx, tx, link;
                bool hw, up;
                if (Native.IfStats(n.Index, out rx, out tx, out hw, out link, out up))
                {
                    n.Hw = hw;
                    if (!up) stale = true;                 // kart kapandı: sonraki ölçümde liste yenilenir
                }
                else
                {
                    try
                    {
                        var st = n.ni.GetIPv4Statistics();
                        rx = st.BytesReceived; tx = st.BytesSent; link = n.ni.Speed;
                    }
                    catch { stale = true; rx = n.rx; tx = n.tx; link = n.link; }
                }
                n.RxBps = n.rx >= 0 && rx >= n.rx ? (rx - n.rx) / dt : 0;
                n.TxBps = n.tx >= 0 && tx >= n.tx ? (tx - n.tx) / dt : 0;
                n.rx = rx; n.tx = tx;
                if (link != n.link) { n.link = link; n.Speed = SpeedText(link); }
            }
            return nics;
        }

        static string SpeedText(long bps)
        {
            if (bps <= 0 || bps > 1000000000000L) return "-";
            return bps >= 1000000000 && bps % 100000000 == 0 ? string.Format("{0:0.#} Gbps", bps / 1e9) : string.Format("{0:0} Mbps", bps / 1e6);
        }

        static string TypeText(NetworkInterfaceType t)
        {
            switch (t)
            {
                case NetworkInterfaceType.Wireless80211: return "Wi-Fi";
                case NetworkInterfaceType.Ethernet:
                case NetworkInterfaceType.Ethernet3Megabit:
                case NetworkInterfaceType.FastEthernetT:
                case NetworkInterfaceType.FastEthernetFx:
                case NetworkInterfaceType.GigabitEthernet: return "Ethernet";
                case NetworkInterfaceType.Ppp: return "PPP / VPN";
                case NetworkInterfaceType.Wwanpp:
                case NetworkInterfaceType.Wwanpp2: return "Mobil (4G / 5G)";
                case (NetworkInterfaceType)53: return "Sanal";          // IF_TYPE_PROP_VIRTUAL (WireGuard, OpenVPN Wintun ...)
                default: return t.ToString();
            }
        }

        static void Refresh()
        {
            var old = nics;
            var res = new List<Nic>();
            var local = new HashSet<IPAddress>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback
                        || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel || FilterIf().IsMatch(ni.Name)) continue;
                    var props = ni.GetIPProperties();
                    int idx = 0;
                    try { var p4 = props.GetIPv4Properties(); if (p4 != null) idx = p4.Index; } catch { }
                    if (idx == 0) try { var p6 = props.GetIPv6Properties(); if (p6 != null) idx = p6.Index; } catch { }

                    var n = new Nic
                    {
                        Id = ni.Id, Name = ni.Name, Type = TypeText(ni.NetworkInterfaceType), Index = idx, ni = ni,
                        Hw = ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet || ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                    };
                    foreach (var o in old)
                        if (o.Id == n.Id) { n.rx = o.rx; n.tx = o.tx; n.link = o.link; n.Speed = o.Speed; n.Hw = o.Hw; break; }

                    var all = new List<string>();
                    foreach (var ua in props.UnicastAddresses)
                    {
                        local.Add(ua.Address);
                        string t = ua.Address.ToString();
                        int pc = t.IndexOf('%');
                        if (pc > 0) t = t.Substring(0, pc);
                        all.Add(t);
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) { if (n.Ip4 == "-") n.Ip4 = t; }
                        else if (!ua.Address.IsIPv6LinkLocal && n.Ip6 == "-") n.Ip6 = t;
                    }
                    n.Ips = string.Join(";", all);
                    foreach (var gw in props.GatewayAddresses)
                        if (gw.Address != null && !gw.Address.Equals(IPAddress.Any) && !gw.Address.Equals(IPAddress.IPv6Any)) { n.HasGw = true; break; }
                    var mac = ni.GetPhysicalAddress().GetAddressBytes();
                    if (mac.Length == 6) n.Mac = BitConverter.ToString(mac);
                    res.Add(n);
                }
                catch { }
            }
            NetMon.SetLocalIps(local);
            nics = res.ToArray();
        }

        // Varsayılan ağ geçidi (modem) adresi; yoksa null
        public static string Gateway()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var g in ni.GetIPProperties().GatewayAddresses)
                        if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) return g.Address.ToString();
                }
            }
            catch { }
            return null;
        }
    }
}
