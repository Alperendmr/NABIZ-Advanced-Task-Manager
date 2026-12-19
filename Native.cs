using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Nabiz
{
    // Windows'un kendi fonksiyonlarını çağırmak için köprüler
    internal static class Native
    {
        // ---- Bellek ----
        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetPhysicallyInstalledSystemMemory(out long totalKb);

        // Önbellek, havuzlar, toplam tutamaç vb.
        [StructLayout(LayoutKind.Sequential)]
        public struct PERFORMANCE_INFORMATION
        {
            public uint cb;
            public UIntPtr CommitTotal;
            public UIntPtr CommitLimit;
            public UIntPtr CommitPeak;
            public UIntPtr PhysicalTotal;
            public UIntPtr PhysicalAvailable;
            public UIntPtr SystemCache;
            public UIntPtr KernelTotal;
            public UIntPtr KernelPaged;
            public UIntPtr KernelNonpaged;
            public UIntPtr PageSize;
            public uint HandleCount;
            public uint ProcessCount;
            public uint ThreadCount;
        }

        [DllImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pi, int size);

        // ---- İşlem bilgileri (hata fırlatmadan, hızlı) ----
        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint PROCESS_SET_INFORMATION = 0x0200;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetProcessTimes(IntPtr h, out long create, out long exit, out long kernel, out long user);

        [DllImport("kernel32.dll")]
        public static extern uint GetPriorityClass(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetPriorityClass(IntPtr h, uint priorityClass);

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS counters);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);

        // ---- Verimlilik modu (EcoQoS) ----
        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        public const int ProcessPowerThrottling = 4;

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetProcessInformation(IntPtr h, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetProcessInformation(IntPtr h, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, uint size);

        // ---- İşlemin sahibi (kullanıcı adı) ----
        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        public static string GetProcessUser(IntPtr hProc)
        {
            IntPtr tok = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(hProc, 0x0008, out tok)) return "";
                using (var id = new WindowsIdentity(tok))
                {
                    string n = id.Name ?? "";
                    int i = n.LastIndexOf('\\');
                    return i >= 0 ? n.Substring(i + 1) : n;
                }
            }
            catch { return ""; }
            finally { if (tok != IntPtr.Zero) CloseHandle(tok); }
        }

        // ---- Toplam CPU ----
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        // ---- Çekirdek başına CPU ----
        [DllImport("ntdll.dll")]
        public static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

        // Her çekirdek için (boşta süresi, toplam süre) döndürür
        public static bool GetPerCoreTimes(int cores, out long[] idle, out long[] total)
        {
            idle = null;
            total = null;
            const int entry = 48; // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION boyutu
            int size = entry * cores;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                int ret;
                if (NtQuerySystemInformation(8, buf, size, out ret) != 0) return false;
                idle = new long[cores];
                total = new long[cores];
                for (int i = 0; i < cores; i++)
                {
                    long id = Marshal.ReadInt64(buf, i * entry);
                    long k = Marshal.ReadInt64(buf, i * entry + 8);
                    long u = Marshal.ReadInt64(buf, i * entry + 16);
                    idle[i] = id;
                    total[i] = k + u; // kernel süresi boşta süresini de içerir
                }
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        // ---- Anlık işlemci hızı (MHz) ----
        [DllImport("powrprof.dll")]
        public static extern uint CallNtPowerInformation(int level, IntPtr input, int inLen, IntPtr output, int outLen);

        public static double GetCpuCurrentMhz(int cores)
        {
            IntPtr buf = Marshal.AllocHGlobal(24 * cores);
            try
            {
                // 11 = ProcessorInformation, her çekirdek için 6 adet uint
                if (CallNtPowerInformation(11, IntPtr.Zero, 0, buf, 24 * cores) != 0) return 0;
                double sum = 0;
                for (int i = 0; i < cores; i++) sum += (uint)Marshal.ReadInt32(buf, i * 24 + 8);
                return sum / cores;
            }
            catch { return 0; }
            finally { Marshal.FreeHGlobal(buf); }
        }

        // ---- Duraklat / devam ettir ----
        [DllImport("ntdll.dll")]
        public static extern int NtSuspendProcess(IntPtr hProcess);

        [DllImport("ntdll.dll")]
        public static extern int NtResumeProcess(IntPtr hProcess);

        // ---- Bellek dökümü ----
        [DllImport("dbghelp.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool MiniDumpWriteDump(IntPtr hProcess, uint pid, SafeHandle hFile, int dumpType,
            IntPtr exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);

        // ---- Pencere başlık çubuğu rengi ----
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        // ---- Pil ----
        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public uint BatteryLifeTime;
            public uint BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        // ---- Tutamaç sayısı ----
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetProcessHandleCount(IntPtr h, out uint count);

        // ---- Üst işlem (ağaç görünümü için) ----
        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_BASIC_INFORMATION
        {
            public IntPtr ExitStatus;
            public IntPtr PebBaseAddress;
            public IntPtr AffinityMask;
            public IntPtr BasePriority;
            public IntPtr UniqueProcessId;
            public IntPtr InheritedFromUniqueProcessId;
        }

        [DllImport("ntdll.dll")]
        public static extern int NtQueryInformationProcess(IntPtr h, int cls, ref PROCESS_BASIC_INFORMATION pbi, int size, out int ret);

        public static int GetParentPid(IntPtr h)
        {
            try
            {
                var pbi = new PROCESS_BASIC_INFORMATION();
                int ret;
                if (NtQueryInformationProcess(h, 0, ref pbi, Marshal.SizeOf(typeof(PROCESS_BASIC_INFORMATION)), out ret) != 0) return 0;
                return (int)pbi.InheritedFromUniqueProcessId.ToInt64();
            }
            catch { return 0; }
        }

        [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")]
        public static extern bool EmptyWorkingSet(IntPtr hProcess);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        // ---- Tüm işlemler tek sistem çağrısıyla (Görev Yöneticisi'nin yöntemi) ----
        // Process.GetProcesses her saniye yüzlerce nesne ve büyük bir yönetilen tampon üretiyordu (bellek şişmesi).
        // Burada tek bir yönetilmeyen tampon yeniden kullanılır; CPU süresi, G/Ç, bellek, tutamaç ve üst işlem doğrudan okunur.
        public sealed class SysProc
        {
            public int Pid, Parent, Threads, Handles, Session, BasePriority;
            public string Name;
            public long Created, CpuTicks;
            public long WorkingSet, PrivateWs, PeakWs, PrivateBytes;
            public ulong Read, Write;
        }

        static IntPtr spBuf = IntPtr.Zero;
        static int spSize;
        static readonly object spLock = new object();
        static readonly System.Collections.Generic.Dictionary<string, string> nameCache = new System.Collections.Generic.Dictionary<string, string>();
        static readonly System.Collections.Generic.Dictionary<(int, long), string> pidName = new System.Collections.Generic.Dictionary<(int, long), string>();

        // Yedek yol (beklenmeyen sistemlerde): .NET'in işlem listesi
        public static System.Collections.Generic.List<SysProc> SysProcsFallback()
        {
            var res = new System.Collections.Generic.List<SysProc>();
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    var sp = new SysProc { Pid = p.Id, Name = p.ProcessName, BasePriority = 8 };
                    try { sp.WorkingSet = p.WorkingSet64; sp.PeakWs = p.PeakWorkingSet64; sp.PrivateBytes = p.PrivateMemorySize64; } catch { }
                    try { sp.Session = p.SessionId; sp.Handles = p.HandleCount; sp.BasePriority = p.BasePriority; } catch { }
                    try { sp.CpuTicks = p.TotalProcessorTime.Ticks; sp.Created = p.StartTime.ToFileTimeUtc(); } catch { }
                    res.Add(sp);
                }
                catch { }
                finally { p.Dispose(); }
            }
            return res;
        }

        public static System.Collections.Generic.List<SysProc> SysProcs()
        {
            if (IntPtr.Size != 8) return new System.Collections.Generic.List<SysProc>();   // alan konumları 64 bit içindir
            var res = new System.Collections.Generic.List<SysProc>(400);
            lock (spLock)
            {
                if (spBuf == IntPtr.Zero) { spSize = 1 << 20; spBuf = Marshal.AllocHGlobal(spSize); }
                int need, st = 0;
                for (int i = 0; i < 6; i++)
                {
                    st = NtQuerySystemInformation(5, spBuf, spSize, out need);       // SystemProcessInformation
                    if (st != unchecked((int)0xC0000004)) break;                     // STATUS_INFO_LENGTH_MISMATCH
                    Marshal.FreeHGlobal(spBuf);
                    spSize = Math.Max(spSize * 2, need + 65536);
                    spBuf = Marshal.AllocHGlobal(spSize);
                }
                if (st != 0) return res;

                // SYSTEM_PROCESS_INFORMATION (64 bit) alan konumları
                long off = 0;
                while (true)
                {
                    IntPtr e = new IntPtr(spBuf.ToInt64() + off);
                    int next = Marshal.ReadInt32(e, 0);
                    var sp = new SysProc
                    {
                        Threads = Marshal.ReadInt32(e, 4),
                        PrivateWs = Marshal.ReadInt64(e, 8),
                        Created = Marshal.ReadInt64(e, 32),
                        CpuTicks = Marshal.ReadInt64(e, 40) + Marshal.ReadInt64(e, 48),
                        BasePriority = Marshal.ReadInt32(e, 72),
                        Pid = (int)Marshal.ReadIntPtr(e, 80).ToInt64(),
                        Parent = (int)Marshal.ReadIntPtr(e, 88).ToInt64(),
                        Handles = Marshal.ReadInt32(e, 96),
                        Session = Marshal.ReadInt32(e, 100),
                        PeakWs = Marshal.ReadIntPtr(e, 136).ToInt64(),
                        WorkingSet = Marshal.ReadIntPtr(e, 144).ToInt64(),
                        PrivateBytes = Marshal.ReadIntPtr(e, 200).ToInt64(),
                        Read = (ulong)Marshal.ReadInt64(e, 232),
                        Write = (ulong)Marshal.ReadInt64(e, 240)
                    };
                    // 4.0: ad, işlem kimliği + başlangıç zamanı başına bir kez okunur (aynı işlemin adı değişmez);
                    // eskiden her saniye her işlem için yeni bir metin oluşturuluyordu
                    string nm;
                    var pk = (sp.Pid, sp.Created);
                    if (!pidName.TryGetValue(pk, out nm))
                    {
                        int len = Marshal.ReadInt16(e, 56) & 0xFFFF;
                        IntPtr nb = Marshal.ReadIntPtr(e, 64);
                        string raw = len > 0 && nb != IntPtr.Zero ? Marshal.PtrToStringUni(nb, len / 2) : (sp.Pid == 4 ? "System" : sp.Pid == 0 ? "Idle" : "");
                        // "chrome.exe" → "chrome" (Process.ProcessName ile aynı); dizeler önbellekten tekrar kullanılır
                        if (!nameCache.TryGetValue(raw, out nm))
                        {
                            nm = raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? raw.Substring(0, raw.Length - 4) : raw;
                            if (nameCache.Count > 4000) nameCache.Clear();
                            nameCache[raw] = nm;
                        }
                        if (pidName.Count > 8000) pidName.Clear();
                        pidName[pk] = nm;
                    }
                    sp.Name = nm;
                    res.Add(sp);
                    if (next == 0) break;
                    off += next;
                }
            }
            return res;
        }

        // ---- Tüm işlemlerin üst işlemi ve iş parçacığı sayısı (tek çağrıda, erişim izni gerekmez) ----
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool Process32First(IntPtr snapshot, ref PROCESSENTRY32W entry);

        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool Process32Next(IntPtr snapshot, ref PROCESSENTRY32W entry);

        // PID -> { iş parçacığı sayısı, üst işlem PID }
        public static System.Collections.Generic.Dictionary<int, int[]> ProcTable()
        {
            var d = new System.Collections.Generic.Dictionary<int, int[]>();
            IntPtr snap = CreateToolhelp32Snapshot(2, 0);       // TH32CS_SNAPPROCESS
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return d;
            try
            {
                var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                if (Process32First(snap, ref e))
                {
                    do { d[(int)e.th32ProcessID] = new[] { (int)e.cntThreads, (int)e.th32ParentProcessID }; }
                    while (Process32Next(snap, ref e));
                }
            }
            catch { }
            finally { CloseHandle(snap); }
            return d;
        }

        // ---- Ağ bağlantı tabloları (netstat çalıştırmadan, dil ayarından bağımsız) ----
        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

        public struct Conn
        {
            public string Proto, Local, Remote, State;
            public int Pid;
        }

        static readonly string[] tcpStates =
        {
            "", "CLOSED", "LISTENING", "SYN_SENT", "SYN_RECEIVED", "ESTABLISHED", "FIN_WAIT_1",
            "FIN_WAIT_2", "CLOSE_WAIT", "CLOSING", "LAST_ACK", "TIME_WAIT", "DELETE_TCB"
        };

        static int Port(int raw) { return ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF); }

        static string V4(int addr, int port)
        {
            uint a = (uint)addr;
            return (a & 0xFF) + "." + ((a >> 8) & 0xFF) + "." + ((a >> 16) & 0xFF) + "." + ((a >> 24) & 0xFF) + ":" + port;
        }

        static string V6(IntPtr p, int scope, int port)
        {
            var b = new byte[16];
            Marshal.Copy(p, b, 0, 16);
            string ip;
            try { ip = new System.Net.IPAddress(b, (uint)scope).ToString(); }
            catch { ip = new System.Net.IPAddress(b).ToString(); }
            return "[" + ip + "]:" + port;
        }

        static IntPtr ReadTable(bool tcp, int af, out int count)
        {
            count = 0;
            int size = 0;
            int cls = tcp ? 5 : 1;                       // TCP_TABLE_OWNER_PID_ALL / UDP_TABLE_OWNER_PID
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (tcp) GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, cls, 0);
                else GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, cls, 0);
                if (size <= 0) return IntPtr.Zero;
                size += 4096;                            // aradaki yeni bağlantılar için pay
                IntPtr buf = Marshal.AllocHGlobal(size);
                uint r = tcp ? GetExtendedTcpTable(buf, ref size, false, af, cls, 0)
                             : GetExtendedUdpTable(buf, ref size, false, af, cls, 0);
                if (r == 0) { count = Marshal.ReadInt32(buf); return buf; }
                Marshal.FreeHGlobal(buf);
                if (r != 122) return IntPtr.Zero;        // 122 = tampon küçük, tekrar dene
            }
            return IntPtr.Zero;
        }

        public static System.Collections.Generic.List<Conn> Connections()
        {
            var res = new System.Collections.Generic.List<Conn>();
            int n;
            IntPtr b;

            // TCP IPv4: MIB_TCPROW_OWNER_PID (6 x 4 bayt)
            b = ReadTable(true, 2, out n);
            if (b != IntPtr.Zero)
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr r = b + 4 + i * 24;
                        int st = Marshal.ReadInt32(r, 0);
                        res.Add(new Conn
                        {
                            Proto = "TCP",
                            State = st >= 0 && st < tcpStates.Length ? tcpStates[st] : st.ToString(),
                            Local = V4(Marshal.ReadInt32(r, 4), Port(Marshal.ReadInt32(r, 8))),
                            Remote = V4(Marshal.ReadInt32(r, 12), st == 2 ? 0 : Port(Marshal.ReadInt32(r, 16))),
                            Pid = Marshal.ReadInt32(r, 20)
                        });
                    }
                }
                finally { Marshal.FreeHGlobal(b); }

            // TCP IPv6: MIB_TCP6ROW_OWNER_PID (56 bayt)
            b = ReadTable(true, 23, out n);
            if (b != IntPtr.Zero)
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr r = b + 4 + i * 56;
                        int st = Marshal.ReadInt32(r, 48);
                        res.Add(new Conn
                        {
                            Proto = "TCPv6",
                            State = st >= 0 && st < tcpStates.Length ? tcpStates[st] : st.ToString(),
                            Local = V6(r, Marshal.ReadInt32(r, 16), Port(Marshal.ReadInt32(r, 20))),
                            Remote = V6(r + 24, Marshal.ReadInt32(r, 40), st == 2 ? 0 : Port(Marshal.ReadInt32(r, 44))),
                            Pid = Marshal.ReadInt32(r, 52)
                        });
                    }
                }
                finally { Marshal.FreeHGlobal(b); }

            // UDP IPv4: MIB_UDPROW_OWNER_PID (3 x 4 bayt)
            b = ReadTable(false, 2, out n);
            if (b != IntPtr.Zero)
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr r = b + 4 + i * 12;
                        res.Add(new Conn
                        {
                            Proto = "UDP",
                            State = "",
                            Local = V4(Marshal.ReadInt32(r, 0), Port(Marshal.ReadInt32(r, 4))),
                            Remote = "*:*",
                            Pid = Marshal.ReadInt32(r, 8)
                        });
                    }
                }
                finally { Marshal.FreeHGlobal(b); }

            // UDP IPv6: MIB_UDP6ROW_OWNER_PID (28 bayt)
            b = ReadTable(false, 23, out n);
            if (b != IntPtr.Zero)
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr r = b + 4 + i * 28;
                        res.Add(new Conn
                        {
                            Proto = "UDPv6",
                            State = "",
                            Local = V6(r, Marshal.ReadInt32(r, 16), Port(Marshal.ReadInt32(r, 20))),
                            Remote = "*:*",
                            Pid = Marshal.ReadInt32(r, 24)
                        });
                    }
                }
                finally { Marshal.FreeHGlobal(b); }

            return res;
        }

        // ---- TCP bağlantısını kesme (yönetici gerekir, yalnızca IPv4) ----
        [StructLayout(LayoutKind.Sequential)]
        public struct MIB_TCPROW
        {
            public uint dwState;
            public uint dwLocalAddr;
            public uint dwLocalPort;
            public uint dwRemoteAddr;
            public uint dwRemotePort;
        }

        [DllImport("iphlpapi.dll")]
        public static extern int SetTcpEntry(ref MIB_TCPROW row);

        // ---- Simgeler ----
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        public const uint SHGFI_ICON = 0x100;
        public const uint SHGFI_USEFILEATTRIBUTES = 0x10;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO fi, uint size, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        // ---- İş parçacığının işlemi (disk olaylarını işleme bağlamak için) ----
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenThread(uint access, bool inherit, int threadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern int GetProcessIdOfThread(IntPtr thread);

        public static int ThreadPid(int tid)
        {
            IntPtr h = OpenThread(0x0800, false, tid);          // THREAD_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return -1;
            try { int pid = GetProcessIdOfThread(h); return pid > 0 || tid == 0 ? pid : -1; }
            finally { CloseHandle(h); }
        }

        // ---- Ekran yenileme hızı (animasyonların kare hızı için) ----
        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern int GetDeviceCaps(IntPtr hdc, int index);

        // Ana ekranın yenileme hızı (Hz); okunamazsa 60
        public static int DisplayHz()
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return 60;
            try { int hz = GetDeviceCaps(dc, 116); return hz > 1 ? hz : 60; }      // 116 = VREFRESH
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }

        // ---- Pencereler (uygulama / arka plan ayrımı, "Geç" komutu) ----
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);

        [DllImport("user32.dll")]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        // Başlatılan yeni sürecin (yönetici kopyası) pencereyi öne getirebilmesi için izin (ASFW_ANY = -1)
        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hWnd, int cmd);

        // Genel kısayol (Ctrl+Alt+N) ve tek pencere mesajı
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")]
        public static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr info);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        public class WinInfo
        {
            public IntPtr Hwnd;
            public string Title;
        }

        // Görünür, sahipsiz, başlıklı üst düzey pencereler: işlem kimliğine göre
        public static System.Collections.Generic.Dictionary<int, WinInfo> VisibleWindows()
        {
            var d = new System.Collections.Generic.Dictionary<int, WinInfo>();
            EnumWindows((h, l) =>
            {
                try
                {
                    if (!IsWindowVisible(h)) return true;
                    if (GetWindow(h, 4) != IntPtr.Zero) return true;          // sahibi olan pencereleri atla
                    if ((GetWindowLong(h, -20) & 0x80) != 0) return true;     // araç pencereleri
                    int len = GetWindowTextLength(h);
                    if (len <= 0) return true;
                    int cloaked;
                    if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                    var sb = new StringBuilder(len + 1);
                    GetWindowText(h, sb, sb.Capacity);
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (!d.ContainsKey((int)pid)) d[(int)pid] = new WinInfo { Hwnd = h, Title = sb.ToString() };
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return d;
        }

        // ---- Diğer ----
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWow64Process(IntPtr hProcess, [MarshalAs(UnmanagedType.Bool)] out bool wow64);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsProcessorFeaturePresent(uint feature);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint count);

        public static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : "";
            }
            finally { CloseHandle(h); }
        }

        // ---- Dosya "Özellikler" penceresi (ShellExecuteEx + INVOKEIDLIST) ----
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpVerb;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpFile;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpParameters;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetVolumeInformation(string root, System.Text.StringBuilder label, int labelLen, out uint serial,
            out uint maxComp, out uint flags, System.Text.StringBuilder fs, int fsLen);

        public static bool ShowFileProperties(string file, IntPtr owner)
        {
            var sei = new SHELLEXECUTEINFO();
            sei.cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO));
            sei.fMask = 0x0000000C | 0x00000100;   // SEE_MASK_INVOKEIDLIST | SEE_MASK_NOASYNC
            sei.hwnd = owner;
            sei.lpVerb = "properties";
            sei.lpFile = file;
            sei.nShow = 5;
            return ShellExecuteEx(ref sei);
        }

        // ---- Monitörler ----
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields;
            public int dmPositionX, dmPositionY;
            public int dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplayDevices(string device, int index, ref DISPLAY_DEVICE dd, int flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);

        // ---- Ağ arabirimi sayaçları (MIB_IF_ROW2, 1352 bayt) ----
        // HardwareInterface bayrağı: gerçek ağ kartı mı, yoksa sanal (Hyper-V, VPN, WSL...) mı?
        // Sanal kartların trafiği zaten fiziksel karttan da geçer; toplamda iki kez sayılmasın diye ayırt edilir.
        [DllImport("iphlpapi.dll")]
        static extern int GetIfEntry2(IntPtr row);
        static IntPtr ifRow;
        static readonly object ifLock = new object();

        public static bool IfStats(int index, out long inOct, out long outOct, out bool hardware)
        {
            inOct = outOct = 0; hardware = false;
            if (index <= 0) return false;
            lock (ifLock)
            {
                try
                {
                    if (ifRow == IntPtr.Zero) ifRow = Marshal.AllocHGlobal(1352);
                    for (int i = 0; i < 1352; i += 8) Marshal.WriteInt64(ifRow, i, 0);
                    Marshal.WriteInt32(ifRow, 8, index);                       // InterfaceIndex
                    if (GetIfEntry2(ifRow) != 0) return false;
                    if (Marshal.ReadInt32(ifRow, 8) != index) return false;     // yerleşim denetimi
                    hardware = (Marshal.ReadByte(ifRow, 1152) & 1) != 0;       // InterfaceAndOperStatusFlags.HardwareInterface
                    inOct = Marshal.ReadInt64(ifRow, 1208);                     // InOctets
                    outOct = Marshal.ReadInt64(ifRow, 1280);                    // OutOctets
                    return inOct >= 0 && outOct >= 0;
                }
                catch { return false; }
            }
        }

        // ---- Komut satırı (WMI'siz, anında): NtQueryInformationProcess(ProcessCommandLineInformation = 60) ----
        // WMI ile her ayrıntı açılışında tüm işlemler taranıyordu (ilk sorguda 1-2 sn sürebiliyordu).
        [DllImport("ntdll.dll", EntryPoint = "NtQueryInformationProcess")]
        static extern int NtQueryInformationProcessBuf(IntPtr h, int cls, IntPtr buf, int size, out int ret);

        // null: okunamadı (erişim yok / eski Windows); boş metin: komut satırı yok
        public static string CommandLine(int pid)
        {
            if (pid <= 4) return null;
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                int need;
                NtQueryInformationProcessBuf(h, 60, IntPtr.Zero, 0, out need);     // gereken boyut
                if (need <= 0 || need > (1 << 20)) need = 8192;
                buf = Marshal.AllocHGlobal(need);
                int ret;
                if (NtQueryInformationProcessBuf(h, 60, buf, need, out ret) != 0) return null;
                // UNICODE_STRING { USHORT Length; USHORT MaximumLength; PWSTR Buffer; } (Buffer: x64'te 8., x86'da 4. bayt)
                int len = Marshal.ReadInt16(buf) & 0xFFFF;
                IntPtr str = Marshal.ReadIntPtr(buf, IntPtr.Size);
                if (len == 0 || str == IntPtr.Zero) return "";
                return Marshal.PtrToStringUni(str, len / 2);
            }
            catch { return null; }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                CloseHandle(h);
            }
        }

        // ---- Hizmetler (WMI'siz): Hizmet Denetimi Yöneticisi'nden doğrudan ----
        // WMI (Win32_Service) ilk sorguda 1-2 sn sürüyor, WmiPrvSE işlemini de yoruyordu.
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW")]
        static extern IntPtr OpenSCManager(string machine, string db, uint access);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "EnumServicesStatusExW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool EnumServicesStatusEx(IntPtr scm, int infoLevel, uint type, uint state, IntPtr buf, int bufSize,
                                                out int needed, out int count, ref int resume, string group);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenServiceW")]
        static extern IntPtr OpenService(IntPtr scm, string name, uint access);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryServiceConfigW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool QueryServiceConfig(IntPtr svc, IntPtr buf, int size, out int needed);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryServiceConfig2W")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool QueryServiceConfig2(IntPtr svc, uint level, IntPtr buf, int size, out int needed);
        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CloseServiceHandle(IntPtr h);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string src, StringBuilder outBuf, int cap, IntPtr reserved);

        [StructLayout(LayoutKind.Sequential)]
        struct ENUM_SERVICE_STATUS_PROCESS
        {
            public IntPtr ServiceName, DisplayName;
            public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode,
                        CheckPoint, WaitHint, ProcessId, ServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct QUERY_SERVICE_CONFIG
        {
            public uint ServiceType, StartType, ErrorControl;
            public IntPtr BinaryPathName, LoadOrderGroup;
            public uint TagId;
            public IntPtr Dependencies, ServiceStartName, DisplayName;
        }

        public sealed class SvcInfo
        {
            public string Name = "", DisplayName = "", Path = "", Desc = "", Account = "";
            public int State, Pid, StartType = -1;
            public uint Type;
            public bool HasConfig;
        }

        // "@dosya.dll,-123" biçimindeki yerelleştirilmiş metni çözer
        static string Indirect(string v)
        {
            if (string.IsNullOrEmpty(v) || v[0] != '@') return v ?? "";
            try
            {
                var sb = new StringBuilder(1024);
                return SHLoadIndirectString(v, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : v;
            }
            catch { return v; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetThreadPreferredUILanguages(uint flags, string langs, out uint count);
        [DllImport("kernel32.dll")]
        static extern ushort SetThreadUILanguage(ushort langId);

        // Hizmetlerin İNGİLİZCE görünen adı ve açıklaması (3.20.2).
        // Windows bu metinleri kendi dilinde verir (Türkçe Windows → Türkçe). Kayıt defterindeki asıl değer
        // "@%SystemRoot%\system32\xxx.dll,-1001" biçiminde bir kaynak başvurusudur; ayrı bir iş parçacığının
        // arayüz dili en-US yapılıp bu başvuru çözülünce Windows'un İngilizce dil kaynağı varsa İngilizcesi gelir.
        // İngilizce kaynak kurulu değilse Windows Türkçesine döner; o zaman bu hizmet için sonuç verilmez (null).
        // Üçüncü taraf hizmetlerin düz metinleri zaten tek dildedir, onlara dokunulmaz.
        public static Dictionary<string, string[]> ServiceTextsEn(List<string> names)
        {
            var res = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            var th = new System.Threading.Thread(() =>
            {
                try { uint n; SetThreadPreferredUILanguages(0x8 /* MUI_LANGUAGE_NAME */, "en-US\0", out n); } catch { }
                try { SetThreadUILanguage(0x0409); } catch { }
                try
                {
                    using (var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                    {
                        if (root == null) return;
                        foreach (var name in names)
                        {
                            try
                            {
                                using (var k = root.OpenSubKey(name))
                                {
                                    if (k == null) continue;
                                    string dn = ResolveRaw(k.GetValue("DisplayName") as string);
                                    string ds = ResolveRaw(k.GetValue("Description") as string);
                                    if (dn != null || ds != null) res[name] = new[] { dn, ds };
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
            th.Join(15000);
            lock (res) return new Dictionary<string, string[]>(res, StringComparer.OrdinalIgnoreCase);
        }

        // Yalnızca "@..." kaynak başvuruları çözülür; düz metin ya da çözülemeyen değer için null
        static string ResolveRaw(string v)
        {
            if (string.IsNullOrEmpty(v) || v[0] != '@') return null;
            try
            {
                var sb = new StringBuilder(2048);
                return SHLoadIndirectString(v, sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0 ? sb.ToString() : null;
            }
            catch { return null; }
        }

        // Tüm Win32 hizmetleri: ad, görünen ad, durum, işlem kimliği. withConfig: başlangıç türü, yol, hesap,
        // açıklama da okunur. Okunamazsa null (çağıran WMI'ye düşer).
        public static List<SvcInfo> Services(bool withConfig)
        {
            const uint SC_MANAGER_CONNECT = 0x1, SC_MANAGER_ENUMERATE_SERVICE = 0x4;
            const uint SERVICE_WIN32 = 0x30, SERVICE_STATE_ALL = 0x3;
            const int ERROR_MORE_DATA = 234;
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE);
            if (scm == IntPtr.Zero) return null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                var list = new List<SvcInfo>();
                int needed, count, resume = 0;
                EnumServicesStatusEx(scm, 0, SERVICE_WIN32, SERVICE_STATE_ALL, IntPtr.Zero, 0, out needed, out count, ref resume, null);
                if (needed <= 0) return null;
                int size = needed + 8192;
                buf = Marshal.AllocHGlobal(size);
                resume = 0;
                int es = Marshal.SizeOf(typeof(ENUM_SERVICE_STATUS_PROCESS));
                for (int guard = 0; guard < 16; guard++)
                {
                    bool ok = EnumServicesStatusEx(scm, 0, SERVICE_WIN32, SERVICE_STATE_ALL, buf, size, out needed, out count, ref resume, null);
                    int err = ok ? 0 : Marshal.GetLastWin32Error();
                    if (!ok && err != ERROR_MORE_DATA) return null;
                    for (int i = 0; i < count; i++)
                    {
                        var e = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESS>(buf + i * es);
                        list.Add(new SvcInfo
                        {
                            Name = Marshal.PtrToStringUni(e.ServiceName) ?? "",
                            DisplayName = Indirect(Marshal.PtrToStringUni(e.DisplayName)),
                            State = (int)e.CurrentState,
                            Pid = (int)e.ProcessId,
                            Type = e.ServiceType
                        });
                    }
                    if (ok) break;
                    if (needed > size)
                    {
                        Marshal.FreeHGlobal(buf);
                        size = needed + 8192;
                        buf = Marshal.AllocHGlobal(size);
                    }
                }
                if (withConfig) foreach (var sv in list) ReadServiceConfig(scm, sv);
                return list;
            }
            catch { return null; }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                CloseServiceHandle(scm);
            }
        }

        static void ReadServiceConfig(IntPtr scm, SvcInfo sv)
        {
            const uint SERVICE_QUERY_CONFIG = 0x1;
            IntPtr h = OpenService(scm, sv.Name, SERVICE_QUERY_CONFIG);
            if (h == IntPtr.Zero) return;
            IntPtr b = IntPtr.Zero;
            try
            {
                int need;
                QueryServiceConfig(h, IntPtr.Zero, 0, out need);
                if (need > 0 && need < (1 << 20))
                {
                    b = Marshal.AllocHGlobal(need);
                    if (QueryServiceConfig(h, b, need, out need))
                    {
                        var c = Marshal.PtrToStructure<QUERY_SERVICE_CONFIG>(b);
                        sv.StartType = (int)c.StartType;
                        sv.Path = c.BinaryPathName == IntPtr.Zero ? "" : Marshal.PtrToStringUni(c.BinaryPathName) ?? "";
                        sv.Account = c.ServiceStartName == IntPtr.Zero ? "" : Marshal.PtrToStringUni(c.ServiceStartName) ?? "";
                        sv.HasConfig = true;
                    }
                    Marshal.FreeHGlobal(b);
                    b = IntPtr.Zero;
                }
                // Açıklama (SERVICE_CONFIG_DESCRIPTION = 1)
                QueryServiceConfig2(h, 1, IntPtr.Zero, 0, out need);
                if (need > 0 && need < (1 << 20))
                {
                    b = Marshal.AllocHGlobal(need);
                    if (QueryServiceConfig2(h, 1, b, need, out need))
                    {
                        IntPtr p = Marshal.ReadIntPtr(b);
                        sv.Desc = p == IntPtr.Zero ? "" : Indirect(Marshal.PtrToStringUni(p));
                    }
                }
            }
            catch { }
            finally
            {
                if (b != IntPtr.Zero) Marshal.FreeHGlobal(b);
                CloseServiceHandle(h);
            }
        }

        // Kullanıcı oturumu: bağlantıyı kes / oturumu kapat (Görev Yöneticisi › Kullanıcılar)
        [DllImport("wtsapi32.dll", SetLastError = true)]
        public static extern bool WTSDisconnectSession(IntPtr server, int sessionId, bool wait);
        [DllImport("wtsapi32.dll", SetLastError = true)]
        public static extern bool WTSLogoffSession(IntPtr server, int sessionId, bool wait);
    }
}
