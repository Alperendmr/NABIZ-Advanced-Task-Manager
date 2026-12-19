using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Nabiz
{
    // ---- Ekran kartı üreticisinin kendi ölçümü (3.22) ----
    // Windows'un "GPU Engine" sayaçları (Görev Yöneticisi'nin ve NABIZ'in kullandığı) bir işin GPU kuyruğunda
    // bulunduğu süreyi ölçer. Özellikle "Donanım hızlandırmalı GPU zamanlaması" açıkken ve oyun yükü birden çok
    // motora (3D, Compute, Copy) dağıldığında kartın gerçek yükünün yarısı kadar çıkabilir. MSI Afterburner, GPU-Z ve
    // nvidia-smi ise değeri doğrudan sürücüden (NVIDIA: NVML / NVAPI) okur: kartın gerçekten meşgul olduğu süre.
    // NVIDIA kartlarda artık bu değer kullanılır (sürücüyle gelen nvml.dll; ek kurulum gerekmez). İşlem başına GPU
    // değerleri de aynı karta göre ölçeklenir; böylece İşlemler sütunu ve grafik Afterburner ile örtüşür.
    // AMD / Intel için Windows sayaçları kalır (Görev Yöneticisi ile aynı).
    static class Nvml
    {
        public sealed class Stat
        {
            public string Luid;          // "luid_0x00000000_0x0000ABCD" (PDH örnek adındaki biçim); eşlenemezse null
            public double Util = -1;     // %
            public double MemUsedGb = -1, MemTotalGb = -1;
            public double TempC = -1;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnVoid();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnCount(out uint n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnHandle(uint i, out IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnUtil(IntPtr h, out Util u);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnMem(IntPtr h, out MemInfo m);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnTemp(IntPtr h, int sensor, out uint t);

        [StructLayout(LayoutKind.Sequential)] struct Util { public uint Gpu; public uint Memory; }
        [StructLayout(LayoutKind.Sequential)] struct MemInfo { public ulong Total; public ulong Free; public ulong Used; }

        static readonly object gate = new object();
        static bool tried, ok;
        static IntPtr lib;
        static FnUtil getUtil;
        static FnMem getMem;
        static FnTemp getTemp;
        static IntPtr[] devs = new IntPtr[0];
        static string[] luids = new string[0];

        public static bool Available { get { Init(); return ok && devs.Length > 0; } }

        static void Init()
        {
            if (tried) return;
            lock (gate)
            {
                if (tried) return;
                tried = true;
                try
                {
                    string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
                    string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                    foreach (var p in new[] { Path.Combine(sys, "nvml.dll"), Path.Combine(pf, @"NVIDIA Corporation\NVSMI\nvml.dll") })
                        if (File.Exists(p) && NativeLibrary.TryLoad(p, out lib)) break;
                    if (lib == IntPtr.Zero) return;
                    var init = Fn<FnVoid>("nvmlInit_v2") ?? Fn<FnVoid>("nvmlInit");
                    var count = Fn<FnCount>("nvmlDeviceGetCount_v2") ?? Fn<FnCount>("nvmlDeviceGetCount");
                    var handle = Fn<FnHandle>("nvmlDeviceGetHandleByIndex_v2") ?? Fn<FnHandle>("nvmlDeviceGetHandleByIndex");
                    getUtil = Fn<FnUtil>("nvmlDeviceGetUtilizationRates");
                    getMem = Fn<FnMem>("nvmlDeviceGetMemoryInfo");
                    getTemp = Fn<FnTemp>("nvmlDeviceGetTemperature");
                    if (init == null || count == null || handle == null || getUtil == null) return;
                    if (init() != 0) return;
                    uint n;
                    if (count(out n) != 0 || n == 0 || n > 16) return;
                    var list = new List<IntPtr>();
                    for (uint i = 0; i < n; i++)
                    {
                        IntPtr h;
                        if (handle(i, out h) == 0 && h != IntPtr.Zero) list.Add(h);
                    }
                    devs = list.ToArray();
                    // NVIDIA kartlarını Windows'taki bağdaştırıcı kimliğiyle (LUID) eşle: sırayla (ikisi de PCI sırasıdır)
                    var nv = Dxgi.AdapterLuids(0x10DE);
                    luids = new string[devs.Length];
                    if (nv.Count == devs.Length)
                        for (int i = 0; i < devs.Length; i++) luids[i] = nv[i];
                    ok = devs.Length > 0;
                }
                catch { ok = false; }
            }
        }

        static T Fn<T>(string name) where T : class
        {
            IntPtr p;
            return NativeLibrary.TryGetExport(lib, name, out p) ? (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T)) : null;
        }

        // Her kartın anlık değerleri (okunamazsa boş liste)
        public static List<Stat> Read()
        {
            var res = new List<Stat>();
            if (!Available) return res;
            for (int i = 0; i < devs.Length; i++)
            {
                var s = new Stat { Luid = luids[i] };
                try
                {
                    Util u;
                    if (getUtil(devs[i], out u) == 0 && u.Gpu <= 100) s.Util = u.Gpu;
                    MemInfo m;
                    if (getMem != null && getMem(devs[i], out m) == 0 && m.Total > 0)
                    {
                        s.MemUsedGb = m.Used / 1073741824.0;
                        s.MemTotalGb = m.Total / 1073741824.0;
                    }
                    uint t;
                    if (getTemp != null && getTemp(devs[i], 0, out t) == 0 && t > 0 && t < 130) s.TempC = t;
                }
                catch { }
                res.Add(s);
            }
            return res;
        }
    }

    // DXGI: ekran kartlarının üretici kimliği ve LUID'i (PDH sayaç adlarındaki "luid_0x..._0x..." ile eşlemek için)
    static class Dxgi
    {
        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIFactory1
        {
            // IDXGIObject (yalnızca sıra için; çağrılmaz)
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            // IDXGIFactory
            void EnumAdapters();
            void MakeWindowAssociation();
            void GetWindowAssociation();
            void CreateSwapChain();
            void CreateSoftwareAdapter();
            // IDXGIFactory1
            [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1 adapter);
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIAdapter1
        {
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            void EnumOutputs();
            void GetDesc();
            void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out DESC1 desc);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
            public uint Flags;
        }

        [DllImport("dxgi.dll")]
        static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

        public sealed class Adapter { public string Luid, Name; public uint LuidLow, Vendor; public int LuidHigh; }

        // Tüm donanım ekran kartları (yazılım / Microsoft Basic Render hariç); sıcaklık okuma için LUID ile
        public static List<Adapter> Adapters()
        {
            var res = new List<Adapter>();
            IDXGIFactory1 f = null;
            try
            {
                var iid = typeof(IDXGIFactory1).GUID;
                if (CreateDXGIFactory1(ref iid, out f) != 0 || f == null) return res;
                for (uint i = 0; i < 32; i++)
                {
                    IDXGIAdapter1 a;
                    if (f.EnumAdapters1(i, out a) != 0 || a == null) break;
                    try
                    {
                        DESC1 d;
                        if (a.GetDesc1(out d) == 0 && (d.Flags & 2) == 0 && d.VendorId != 0x1414)
                        {
                            string l = string.Format("luid_0x{0:X8}_0x{1:X8}", unchecked((uint)d.LuidHigh), d.LuidLow);
                            if (!res.Exists(x => x.Luid == l))
                                res.Add(new Adapter { Luid = l, Name = (d.Description ?? "").Trim(), LuidLow = d.LuidLow, LuidHigh = d.LuidHigh, Vendor = d.VendorId });
                        }
                    }
                    finally { Marshal.ReleaseComObject(a); }
                }
            }
            catch { }
            finally { if (f != null) try { Marshal.ReleaseComObject(f); } catch { } }
            return res;
        }

        // Verilen üreticinin (0x10DE NVIDIA, 0x1002 AMD, 0x8086 Intel) kartları, sırayla, PDH LUID biçiminde
        public static List<string> AdapterLuids(uint vendor)
        {
            var res = new List<string>();
            IDXGIFactory1 f = null;
            try
            {
                var iid = typeof(IDXGIFactory1).GUID;
                if (CreateDXGIFactory1(ref iid, out f) != 0 || f == null) return res;
                for (uint i = 0; i < 32; i++)
                {
                    IDXGIAdapter1 a;
                    if (f.EnumAdapters1(i, out a) != 0 || a == null) break;
                    try
                    {
                        DESC1 d;
                        if (a.GetDesc1(out d) == 0 && d.VendorId == vendor && (d.Flags & 2) == 0)    // 2 = yazılım bağdaştırıcısı
                        {
                            string l = string.Format("luid_0x{0:X8}_0x{1:X8}", unchecked((uint)d.LuidHigh), d.LuidLow);
                            if (!res.Contains(l)) res.Add(l);
                        }
                    }
                    finally { Marshal.ReleaseComObject(a); }
                }
            }
            catch { }
            finally { if (f != null) try { Marshal.ReleaseComObject(f); } catch { } }
            return res;
        }
    }
}
