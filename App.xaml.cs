using System;
using System.Windows;
using System.Windows.Threading;

namespace Nabiz
{
    public partial class App : Application
    {
        public static int ShowMsg;

        protected override void OnStartup(StartupEventArgs e)
        {
            // Tek kopya ve "her zaman yönetici" kararları artık Program.Main'de, WPF yüklenmeden verilir (3.22)
            ShowMsg = Native.RegisterWindowMessage("Nabiz.ShowWindow.7F3A");
            // 4.1: tablolardaki ondalık sayılar Windows'un bölge ayarına göre yazılır ("8,6"). WPF bağlamaları varsayılan olarak
            // hep İngilizce biçim kullanıyordu: tablolarda "8.6", kartlarda "8,6" görünüyordu.
            try
            {
                var lang = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag);
                FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(lang));
                FrameworkContentElement.LanguageProperty.OverrideMetadata(typeof(System.Windows.Documents.Run), new FrameworkPropertyMetadata(lang));
            }
            catch { }
            ShutdownMode = ShutdownMode.OnMainWindowClose;          // mini pencere açık kalsa da ana pencere kapanınca çık
            ColumnFit.Register();                                     // tüm tablolarda sütunlar taşmaz / kaybolmaz
            SmoothWheel.Register();                                   // fare tekerleğiyle yumuşak kaydırma (ayarlardan kapatılabilir)
            Th.Apply(AppSettings.Theme);
            if (AppSettings.AlwaysAdmin && Program.IsAdmin())
                System.Threading.Tasks.Task.Run(() => AdminTask.Ensure());

            // Beklenmeyen bir hata olursa uygulama kapanmasın, kullanıcıya haber verilsin
            DispatcherUnhandledException += OnUnhandled;
            // Arka plan görevlerindeki yakalanmamış hatalar uygulamayı kapatmasın
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, ev) => { ErrorLog.Write(ev.Exception); ev.SetObserved(); };
            base.OnStartup(e);
        }

        static DateTime lastErr = DateTime.MinValue;

        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            ErrorLog.Write(e.Exception);
            // Aynı hata art arda tekrarlanırsa kullanıcı pencere yağmuruna tutulmasın
            if ((DateTime.UtcNow - lastErr).TotalSeconds < 10) return;
            lastErr = DateTime.UtcNow;
            try
            {
                MessageBox.Show(Loc.T("Beklenmeyen bir hata oluştu:") + "\n\n" + e.Exception.Message,
                    "NABIZ", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { }
        }
    }

    // "Her zaman yönetici olarak başlat": Windows Görev Yöneticisi Microsoft imzasıyla sorusuz yükselir; üçüncü taraf
    // uygulamalar bunu yapamaz. Onun yerine ilk onaylı açılışta Görev Zamanlayıcı'ya "en yüksek ayrıcalıkla çalıştır"
    // görevi kurulur; sonraki açılışlarda bu görev başlatılır ve UAC sorusu çıkmaz.
    static class AdminTask
    {
        const string Name = @"NABIZ\Yonetici olarak baslat";

        static int Schtasks(string args)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(8000)) return -1;
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }

        // Görev bu exe için kurulduysa çalıştırır (yönetici kopyası "--restart" ile açılır).
        // 3.22: önce doğrudan Görev Zamanlayıcı'ya (COM) sorulur; ayrı program (schtasks.exe) açmaktan ~0,2-0,4 sn hızlı.
        public static bool Run()
        {
            string exe = Environment.ProcessPath ?? "";
            if (exe.Length == 0 || !string.Equals(AppSettings.AdminTaskPath, exe, StringComparison.OrdinalIgnoreCase)) return false;
            return RunCom() || Schtasks("/Run /TN \"" + Name + "\"") == 0;
        }

        static bool RunCom()
        {
            object svc = null, folder = null, task = null;
            try
            {
                var t = Type.GetTypeFromProgID("Schedule.Service");
                if (t == null) return false;
                svc = Activator.CreateInstance(t);
                const System.Reflection.BindingFlags call = System.Reflection.BindingFlags.InvokeMethod;
                svc.GetType().InvokeMember("Connect", call, null, svc, new object[0]);
                int slash = Name.LastIndexOf('\\');
                folder = svc.GetType().InvokeMember("GetFolder", call, null, svc, new object[] { "\\" + Name.Substring(0, slash) });
                task = folder.GetType().InvokeMember("GetTask", call, null, folder, new object[] { Name.Substring(slash + 1) });
                object run = task.GetType().InvokeMember("Run", call, null, task, new object[] { null });
                if (run != null && System.Runtime.InteropServices.Marshal.IsComObject(run)) System.Runtime.InteropServices.Marshal.ReleaseComObject(run);
                return run != null;
            }
            catch { return false; }
            finally
            {
                foreach (var o in new[] { task, folder, svc })
                    if (o != null && System.Runtime.InteropServices.Marshal.IsComObject(o))
                        try { System.Runtime.InteropServices.Marshal.ReleaseComObject(o); } catch { }
            }
        }

        // Yönetici kopyasında: görev yoksa ya da exe başka yere taşındıysa kur
        public static void Ensure()
        {
            string exe = Environment.ProcessPath ?? "";
            if (exe.Length == 0 || exe.Length > 240) return;
            if (string.Equals(AppSettings.AdminTaskPath, exe, StringComparison.OrdinalIgnoreCase) && Schtasks("/Query /TN \"" + Name + "\"") == 0) return;
            string tr = "\\\"" + exe + "\\\" --restart";
            int rc = Schtasks("/Create /TN \"" + Name + "\" /TR \"" + tr + "\" /SC ONCE /ST 00:00 /RL HIGHEST /IT /F");
            if (rc != 0) return;
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => { AppSettings.AdminTaskPath = exe; AppSettings.Save(); }));
        }

        public static void Remove()
        {
            Schtasks("/Delete /TN \"" + Name + "\" /F");
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => { AppSettings.AdminTaskPath = ""; AppSettings.Save(); }));
        }
    }
}
