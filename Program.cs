using System;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Threading;

namespace Nabiz
{
    // ---- Giriş noktası (3.22: açılış hızlandırması) ----
    // Eskiden tek kopya denetimi ve "her zaman yönetici olarak başlat" kararı WPF ile App.xaml'daki tüm stiller / temalar
    // yüklendikten SONRA veriliyordu. Yönetici kopyasına geçecek ilk süreç bu yükü boşuna taşıyor, sonra görevi ayrı bir
    // program (schtasks.exe) açarak başlatıyordu: çift tıklamadan pencereye kadar fazladan ~0,5-1 sn.
    // Artık bu kararlar WPF hiç yüklenmeden verilir; görev doğrudan Görev Zamanlayıcı'dan (COM) başlatılır.
    // Pencere hazırlanırken de hemen bir açılış görseli (splash) gösterilir.
    public static class Program
    {
        internal static Mutex Single;
        internal static bool Restart;

        [STAThread]
        public static int Main(string[] args)
        {
            Restart = Array.IndexOf(args, "--restart") >= 0;
            bool first;
            try { Single = new Mutex(true, @"Local\Nabiz.Single.7F3A", out first); }
            catch { first = false; }                                  // yönetici kopyasına erişilemedi → zaten çalışıyor
            if (!first && Single != null && Restart)
            {
                // Yönetici olarak yeniden başlatma: eski kopyanın kapanmasını bekle
                try { first = Single.WaitOne(6000); }
                catch (AbandonedMutexException) { first = true; }
            }
            if (!first && !Restart)
            {
                // Zaten açık: çalışan NABIZ öne gelir, yeni pencere hiç oluşturulmaz
                try { Native.PostMessage((IntPtr)0xFFFF, Native.RegisterWindowMessage("Nabiz.ShowWindow.7F3A"), IntPtr.Zero, IntPtr.Zero); } catch { }
                return 0;
            }

            AppSettings.Load();

            // "Her zaman yönetici olarak başlat": izin yoksa yönetici kopyası başlatılır, bu kopya kapanır.
            // Visual Studio'dan hata ayıklarken yeniden başlatılmaz.
            if (AppSettings.AlwaysAdmin && !Restart && !IsAdmin() && !System.Diagnostics.Debugger.IsAttached)
            {
                // Çift tıklanan bu kopya öndeki programdır; yönetici kopyasını Görev Zamanlayıcı başlattığı için Windows ona
                // "öne gelme" hakkı vermez: açılış görseli ve pencere diğer programların ARKASINDA kalıyordu.
                // Hak, kapanmadan önce yeni kopyaya devredilir.
                try { Native.AllowSetForegroundWindow(-1); } catch { }
                if (AdminTask.Run() || RunAsAdmin(args))
                {
                    try { Single.ReleaseMutex(); } catch { }
                    return 0;
                }
                // Kullanıcı Windows onayını reddetti: normal izinle devam
            }
            return RunApp(args);
        }

        internal static bool IsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        static bool RunAsAdmin(string[] args)
        {
            try
            {
                var list = new System.Collections.Generic.List<string>(args) { "--restart" };
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath, string.Join(" ", list))
                { UseShellExecute = true, Verb = "runas" });
                return true;
            }
            catch { return false; }
        }

        // WPF yalnızca buradan itibaren yüklenir (ayrı yöntem: Main derlenirken WPF kitaplıkları yüklenmesin)
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RunApp(string[] args)
        {
            bool quiet = Array.IndexOf(args, "--autostart") >= 0 && AppSettings.StartMin;   // simge durumunda başlarken görsel yok
            if (!quiet) ShowSplash();
            // Animasyon kare hızı, stiller ve animasyonlar yüklenmeden ayarlanmalı (App.xaml'den önce)
            Frames.UseDisplayRate();
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ShowSplash()
        {
            try
            {
                // Windows bu görseli WPF yüklenmeden, kendi penceresinde hemen gösterir; ana pencere açılınca söner
                var sp = new System.Windows.SplashScreen(typeof(Program).Assembly, AppSettings.Theme == "light" ? "splash-light.png" : "splash.png");
                sp.Show(true, true);          // en üstte: başka bir program açıkken de görünür (3.22.1)
            }
            catch { }
        }
    }
}
