using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Nabiz
{
    // ---- CPU sınırı (4.1) ----
    // Windows'un "iş nesnesi" (Job Object) CPU tavanı: sınırlanan uygulama, işlemci boş olsa bile verilen yüzdeyi aşamaz.
    // Öncelik düşürmekten farkı budur (öncelik yalnızca işlemci doluyken etkilidir). Örnek: video dönüştürürken bilgisayarın
    // ısınmaması / kasmaması. Alt işlemler (yeni açılanlar dahil) aynı sınırı paylaşır; kendi iş nesnesinde çalışan alt
    // işlemler (tarayıcı sekmeleri gibi) ortak işe alınamadığı için aynı yüzdeyle ayrı sınır alır. Sınır NABIZ açıkken
    // geçerlidir; kapanırken kaldırılır ki uygulama sınırlı kalmasın.
    sealed class CpuJob
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RATE { public uint Flags, Rate; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObject(IntPtr sec, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr proc);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr job, int cls, ref RATE info, int len);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool IsProcessInJob(IntPtr proc, IntPtr job, out bool result);

        IntPtr h;
        public int Pct { get; private set; }
        public readonly string Name;
        public readonly int Root;               // sınırın verildiği işlem: ona bağlı bütün işler birlikte değişir ve kalkar
        public readonly HashSet<int> Pids = new HashSet<int>();

        public CpuJob(string name, int root, int pct)
        {
            Name = name;
            Root = root;
            h = CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { Set(pct); } catch { Close(); throw; }
        }

        // pct: toplam işlemcinin yüzdesi; 0 = sınır yok
        public void Set(int pct)
        {
            var r = new RATE { Flags = pct > 0 ? 5u : 0u, Rate = pct > 0 ? (uint)(pct * 100) : 0 };     // ENABLE | HARD_CAP
            if (!SetInformationJobObject(h, 15, ref r, 8)) throw new Win32Exception(Marshal.GetLastWin32Error());
            Pct = pct;
        }

        public void Add(int pid)
        {
            if (Pids.Contains(pid)) return;
            IntPtr p = Native.OpenProcess(0x0100 | 0x0001 | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);        // PROCESS_SET_QUOTA | PROCESS_TERMINATE
            if (p == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                bool inside;                    // sınırdan sonra açılan alt işlem işe kendiliğinden girmiştir
                if (!(IsProcessInJob(p, h, out inside) && inside) && !AssignProcessToJobObject(h, p)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { Native.CloseHandle(p); }
            Pids.Add(pid);
        }

        public void Close()
        {
            if (h == IntPtr.Zero) return;
            try { Set(0); } catch { }
            Native.CloseHandle(h);
            h = IntPtr.Zero;
        }
    }

    // ---- Dosyayı kullanan programlar (4.1) ----
    // "Dosya başka bir programda açık olduğundan silinemiyor" iletisinin yanıtı. Windows'un Yeniden Başlatma Yöneticisi
    // (Restart Manager; kurulum programlarının kullandığı yol) hangi işlemlerin dosyayı açık tuttuğunu söyler.
    static class FileLocks
    {
        [StructLayout(LayoutKind.Sequential)]
        struct UNIQUE { public int Pid; public System.Runtime.InteropServices.ComTypes.FILETIME Start; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct INFO
        {
            public UNIQUE Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string App;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
            public int Type;
            public uint Status, Session;
            [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint h, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint h);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint h, uint nFiles, string[] files, uint nApps, IntPtr apps, uint nSvc, IntPtr svcs);
        [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint h, out uint needed, ref uint count, [In, Out] INFO[] info, ref uint reasons);

        public sealed class Holder { public int Pid; public string App, Service; }

        public const int MaxFiles = 4000;

        // Dosya ya da klasör (klasörde içindeki dosyalara bakılır). files: bakılan dosya sayısı, cut: sınır aşıldı mı
        public static List<Holder> Find(string path, out int files, out bool cut)
        {
            var list = new List<string>();
            cut = false;
            if (Directory.Exists(path))
            {
                var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (string f in Directory.EnumerateFiles(path, "*", opt))
                {
                    if (list.Count >= MaxFiles) { cut = true; break; }
                    list.Add(f);
                }
            }
            else list.Add(path);
            files = list.Count;
            var res = new List<Holder>();
            var seen = new HashSet<int>();
            for (int i = 0; i < list.Count; i += 400)
            {
                uint h;
                var key = new StringBuilder(33);
                int e = RmStartSession(out h, 0, key);
                if (e != 0) throw new Win32Exception(e);
                try
                {
                    var part = list.GetRange(i, Math.Min(400, list.Count - i)).ToArray();
                    e = RmRegisterResources(h, (uint)part.Length, part, 0, IntPtr.Zero, 0, IntPtr.Zero);
                    if (e != 0) throw new Win32Exception(e);
                    uint need, n = 32, why = 0;
                    INFO[] info = null;
                    for (int t = 0; t < 5; t++)
                    {
                        info = new INFO[n];
                        e = RmGetList(h, out need, ref n, info, ref why);
                        if (e != 234) break;                    // ERROR_MORE_DATA
                        n = need + 8;
                    }
                    if (e != 0) throw new Win32Exception(e);
                    for (int k = 0; k < n; k++)
                        if (seen.Add(info[k].Process.Pid)) res.Add(new Holder { Pid = info[k].Process.Pid, App = info[k].App ?? "", Service = info[k].Service ?? "" });
                }
                finally { RmEndSession(h); }
            }
            return res;
        }
    }

    // ---- Dijital imza (4.1) ----
    // Programın dosyası imzalı mı, imza geçerli mi (dosya imzalandıktan sonra değiştirilmiş mi), imzalayan kim?
    // Windows'un kendi programlarının çoğu dosyanın içinde değil, Windows'un imza kataloğunda imzalıdır; o da denetlenir.
    static class Trust
    {
        public sealed class Result
        {
            // 1 geçerli, 0 imzasız, 2 geçersiz (dosya değişmiş / imza bozuk), 3 Mağaza paketi, -1 denetlenemedi
            public int State = -1;
            public string Signer = "";
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FILE_INFO { public uint Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr File, Known; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CATALOG_INFO2
        {
            public uint Size, Version;
            [MarshalAs(UnmanagedType.LPWStr)] public string Catalog;
            [MarshalAs(UnmanagedType.LPWStr)] public string Tag;
            [MarshalAs(UnmanagedType.LPWStr)] public string Member;
            public IntPtr File, Hash;
            public uint HashLen;
            public IntPtr Ctx, Admin;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DATA
        {
            public uint Size;
            public IntPtr Policy, Sip;
            public uint Ui, Revocation, Choice;
            public IntPtr Info;
            public uint Action;
            public IntPtr State, Url;
            public uint Flags, Context;
            public IntPtr Settings;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CATALOG_INFO { public uint Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File; }

        [DllImport("wintrust.dll")] static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref DATA data);
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr subsystem, string alg, IntPtr policy, uint flags);
        [DllImport("wintrust.dll", SetLastError = true)] static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, SafeHandle file, ref uint len, byte[] hash, uint flags);
        [DllImport("wintrust.dll", SetLastError = true)] static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, byte[] hash, uint len, uint flags, IntPtr prev);
        [DllImport("wintrust.dll", SetLastError = true)] static extern bool CryptCATCatalogInfoFromContext(IntPtr cat, ref CATALOG_INFO info, uint flags);
        [DllImport("wintrust.dll")] static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr cat, uint flags);
        [DllImport("wintrust.dll")] static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);

        static readonly Dictionary<string, Result> cache = new Dictionary<string, Result>(StringComparer.OrdinalIgnoreCase);

        // Sonuç dosya başına hatırlanır (yol + değişme zamanı)
        public static Result Check(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new Result();
            string key;
            try { key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks; } catch { key = path; }
            Result r;
            lock (cache) if (cache.TryGetValue(key, out r)) return r;
            r = new Result();
            try { Core(path, r); } catch { r.State = -1; }
            lock (cache) { if (cache.Count > 500) cache.Clear(); cache[key] = r; }
            return r;
        }

        static void Core(string path, Result r)
        {
            var fi = new FILE_INFO { Size = (uint)Marshal.SizeOf<FILE_INFO>(), Path = path };
            int e = Verify(1, fi);
            if (e == 0) { r.State = 1; r.Signer = EmbeddedSigner(path); return; }
            const int NoSignature = unchecked((int)0x800B0100);
            if (e != NoSignature && e != unchecked((int)0x800B0003) && e != unchecked((int)0x800B0001)) { r.State = 2; r.Signer = EmbeddedSigner(path); return; }
            foreach (string alg in new[] { "SHA256", "SHA1" })
            {
                string cat;
                int c = Catalog(path, alg, out cat);
                if (cat == null) continue;
                r.State = c == 0 ? 1 : 2;
                r.Signer = CatalogSigner(cat);
                return;
            }
            // Mağaza uygulamalarında dosya değil paket imzalıdır; paketi Windows kurarken ve açarken denetler, klasörü de korur.
            // Bunlara "imzasız" demek boşuna kuşku uyandırır.
            r.State = path.StartsWith(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps") + "\\", StringComparison.OrdinalIgnoreCase) ? 3 : 0;
        }

        static int Verify<T>(uint choice, T info) where T : struct
        {
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf<T>());
            Marshal.StructureToPtr(info, p, false);
            try
            {
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");       // WINTRUST_ACTION_GENERIC_VERIFY_V2
                var d = new DATA
                {
                    Size = (uint)Marshal.SizeOf<DATA>(), Ui = 2, Choice = choice, Info = p, Action = 1,
                    Flags = 0x10 | 0x1000                                            // iptal listesi internetten indirilmez (hızlı, çevrimdışı çalışır)
                };
                int e = WinVerifyTrust(new IntPtr(-1), ref action, ref d);
                d.Action = 2;
                WinVerifyTrust(new IntPtr(-1), ref action, ref d);
                return e;
            }
            finally { Marshal.DestroyStructure<T>(p); Marshal.FreeHGlobal(p); }
        }

        static int Catalog(string path, string alg, out string catFile)
        {
            catFile = null;
            IntPtr admin;
            if (!CryptCATAdminAcquireContext2(out admin, IntPtr.Zero, alg, IntPtr.Zero, 0)) return -1;
            IntPtr cat = IntPtr.Zero;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    uint len = 64;
                    var hash = new byte[64];
                    if (!CryptCATAdminCalcHashFromFileHandle2(admin, fs.SafeFileHandle, ref len, hash, 0)) return -1;
                    cat = CryptCATAdminEnumCatalogFromHash(admin, hash, len, 0, IntPtr.Zero);
                    if (cat == IntPtr.Zero) return -1;
                    var ci = new CATALOG_INFO { Size = (uint)Marshal.SizeOf<CATALOG_INFO>() };
                    if (!CryptCATCatalogInfoFromContext(cat, ref ci, 0)) return -1;
                    catFile = ci.File;
                    IntPtr hp = Marshal.AllocHGlobal((int)len);
                    try
                    {
                        Marshal.Copy(hash, 0, hp, (int)len);
                        return Verify(2, new CATALOG_INFO2
                        {
                            Size = (uint)Marshal.SizeOf<CATALOG_INFO2>(), Catalog = catFile, Tag = Convert.ToHexString(hash, 0, (int)len), Member = path,
                            File = fs.SafeFileHandle.DangerousGetHandle(), Hash = hp, HashLen = len, Admin = admin
                        });
                    }
                    finally { Marshal.FreeHGlobal(hp); }
                }
            }
            finally
            {
                if (cat != IntPtr.Zero) CryptCATAdminReleaseCatalogContext(admin, cat, 0);
                CryptCATAdminReleaseContext(admin, 0);
            }
        }

        static string NameOf(X509Certificate2 c)
        {
            string n = c == null ? "" : c.GetNameInfo(X509NameType.SimpleName, false);
            return n ?? "";
        }

        static string EmbeddedSigner(string path)
        {
            try
            {
#pragma warning disable SYSLIB0057           // imzalı dosyadan sertifika okumanın yeni bir karşılığı henüz yok
                using (var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(path))) return NameOf(c);
#pragma warning restore SYSLIB0057
            }
            catch { return ""; }
        }

        static string CatalogSigner(string cat)
        {
            try
            {
                var cms = new System.Security.Cryptography.Pkcs.SignedCms();
                cms.Decode(File.ReadAllBytes(cat));
                return cms.SignerInfos.Count > 0 ? NameOf(cms.SignerInfos[0].Certificate) : "Microsoft Windows";
            }
            catch { return "Microsoft Windows"; }
        }

        public static string Sha256(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }
    }

    // ---- Normal izinle başlatma (4.1) ----
    // NABIZ yönetici olarak çalışırken Process.Start ile açılan her program da yönetici olur: "İnternette ara" tarayıcıyı,
    // "Yeniden başlat" uygulamayı yönetici izniyle açıyordu. Yönetici tarayıcı hem gereksiz risktir hem de sürükle-bırak gibi
    // şeyler çalışmaz. Windows'un önerdiği yol: başlatma işini normal izinle çalışan Gezgin'e (masaüstüne) yaptırmak.
    static class UserShell
    {
        [ComImport, Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")]
        class ShellWindows { }

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        interface IShellWindows
        {
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object loc, [MarshalAs(UnmanagedType.Struct)] ref object root, int cls, out int hwnd, int options);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IProvider
        {
            [return: MarshalAs(UnmanagedType.Interface)]
            object QueryService(ref Guid service, ref Guid iid);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellBrowser
        {
            void Gap01(); void Gap02(); void Gap03(); void Gap04(); void Gap05(); void Gap06();
            void Gap07(); void Gap08(); void Gap09(); void Gap10(); void Gap11(); void Gap12();
            IShellView QueryActiveShellView();
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellView
        {
            void Gap01(); void Gap02(); void Gap03(); void Gap04(); void Gap05(); void Gap06();
            void Gap07(); void Gap08(); void Gap09(); void Gap10(); void Gap11(); void Gap12();
            [return: MarshalAs(UnmanagedType.Interface)]
            object GetItemObject(uint item, ref Guid iid);
        }

        [ComImport, Guid("E7A1AF80-4D96-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        interface IFolderView
        {
            object Application { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        }

        [ComImport, Guid("A4C6892C-3BA9-11D2-9DEA-00C04FB16162"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        interface IShellDispatch
        {
            void ShellExecute([MarshalAs(UnmanagedType.BStr)] string file, [Optional, In, MarshalAs(UnmanagedType.Struct)] object args,
                [Optional, In, MarshalAs(UnmanagedType.Struct)] object dir, [Optional, In, MarshalAs(UnmanagedType.Struct)] object verb, [Optional, In, MarshalAs(UnmanagedType.Struct)] object show);
        }

        // false: Gezgin'e ulaşılamadı (çağıran kendi izniyle başlatır)
        static bool ViaExplorer(string file, string args, string dir)
        {
            try
            {
                var sw = (IShellWindows)new ShellWindows();
                object loc = 0, none = new object();                         // CSIDL_DESKTOP
                int hwnd;
                var sp = (IProvider)sw.FindWindowSW(ref loc, ref none, 8, out hwnd, 1);
                if (sp == null) return false;
                Guid sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), ib = typeof(IShellBrowser).GUID, id = new Guid("00020400-0000-0000-C000-000000000046");
                var view = ((IShellBrowser)sp.QueryService(ref sid, ref ib)).QueryActiveShellView();
                var app = (IShellDispatch)((IFolderView)view.GetItemObject(0, ref id)).Application;
                app.ShellExecute(file, args ?? "", dir ?? "", "", 1);
                return true;
            }
            catch { return false; }
        }

        // Kullanıcının normal izniyle açar. NABIZ zaten yönetici değilse doğrudan başlatılır.
        public static void Start(string file, string args = "", string dir = "")
        {
            if (MainWindow.Elevated && ViaExplorer(file, args, dir)) return;
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args ?? "") { UseShellExecute = true, WorkingDirectory = dir ?? "" })) { }
        }
    }
}
