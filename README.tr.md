# NABIZ - Advanced Task Manager & Monitoring Tool

[English](README.md) | **Türkçe**

NABIZ, Windows 10 ve 11 için bir görev yöneticisi ve sistem izleme uygulamasıdır. Windows Görev Yöneticisi'nin yaptıklarını akıcı ve sade bir arayüzde sunar; üzerine daha fazla ayrıntı, ağ araçları ve kişiselleştirme ekler.

<!-- Ekran görüntüleri: resimleri docs/screenshots klasörüne yükleyin, sonra bu satırı ve alttaki kapanış satırını silin.
![İşlemler](docs/screenshots/processes.png)
![Performans](docs/screenshots/performance.png)
-->

## İndirme

1. [Son sürüm](../../releases/latest) sayfasına gidin.
2. **Assets** bölümündeki `.exe` dosyasını indirin.
3. Çalıştırın. Kurulum yapmanız ya da .NET yüklemeniz gerekmez.

> Uygulama dijital olarak imzalı olmadığı için Windows SmartScreen uyarı gösterebilir. Dosyayı bu sayfadan indirdiyseniz ve devam etmek istiyorsanız **Ek bilgi > Yine de çalıştır** seçeneğini kullanın. Dilerseniz kaynak kodundan kendiniz de derleyebilirsiniz.

## Özellikler

**İşlemler**
- İşlemleri uygulamaya göre gruplayan ağaç görünümü
- Yazarak bulma, sıralanabilir sütunlar ve sütun seçici
- Sonlandırma, duraklatma, öncelik değiştirme, çekirdek seçimi, verimlilik modu ve bellek dökümü
- İşlem başına işlemci, bellek, disk, GPU ve ağ kullanımı

**Performans**
- İşlemci, bellek, disk, GPU ve ağ için canlı grafikler; fareyle üzerine gelince geçmiş değerler görünür
- Her mantıksal işlemci için ayrı grafik
- RAM hızı ve türü, önbellek boyutları, disk modeli ve sürücü sürümü gibi donanım bilgileri
- Donanımın bildirdiği GPU, disk ve termal bölge sıcaklıkları
- Her disk için en çok okuma ve yazma yapan işlemler

**Ağ**
- Etkin bağlantılar ve bunları kullanan uygulamalar
- Hazır araçlar: ping, yol izleme, DNS sorgusu, port kontrolü, web sitesi testi, genel IP, Wi-Fi durumu ve diğerleri

**Hizmetler, başlangıç ve diğerleri**
- Hizmetleri başlatma, durdurma, yeniden başlatma ve başlangıç türünü değiştirme
- Simge, yayıncı ve tahmini etki bilgisiyle başlangıç uygulamaları
- Uygulama geçmişi ve kullanıcılar sayfaları

**Kullanım kolaylığı**
- Açık ve koyu tema ya da sistemle aynı tema
- Türkçe ve İngilizce arayüz
- Üstte duran mini pencere ve bildirim alanında canlı işlemci simgesi
- Yüksek işlemci veya bellek kullanımında isteğe bağlı uyarı
- Ayarları dışa ve içe aktarma

## Klavye kısayolları

| Kısayol | İşlev |
|---|---|
| `Ctrl + F` | Bulunulan sayfada arama |
| `Ctrl + N` | Yeni görev çalıştırma |
| `Ctrl + T` | Tema değiştirme |
| `Delete` | Seçili işlemi sonlandırma |
| `F5` | Yenileme |
| `Ctrl + Alt + N` | NABIZ'ı her yerden açma veya gizleme (Ayarlar'dan açılır) |

## Bilmeniz gerekenler

- **Yönetici izni:** NABIZ yönetici izni olmadan da çalışır. Uygulama başına ağ kullanımı ile sistem işlemleri ve hizmetlerindeki bazı eylemler için bu izin gerekir.
- **İşlemci sıcaklığı:** Windows, gerçek çekirdek sıcaklığını ek sürücü olmadan vermez. NABIZ, anakartın bildirdiği termal bölge değerini gösterir; bu değer çekirdek sıcaklığından düşük olabilir. Bazı bilgisayarlar bu bilgiyi hiç vermez.
- **İnternet erişimi:** Genel IP aracı, çalıştırdığınızda `api.ipify.org` adresine bağlanır. Diğer ağ araçları yazdığınız adrese bağlanır.

## Kaynak koddan derleme

Windows ve [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) gerekir. SDK, Visual Studio 2026 ile birlikte gelir.

1. Bu sayfada **Code > Download ZIP** seçeneğiyle kodu indirip klasöre çıkarın.
2. `build.bat` dosyasına çift tıklayın. İlk derlemede paketler indirildiği için internet gerekir.
3. Uygulama `publish\Nabiz.exe` konumunda oluşur.

Başka işlemciler için komut satırından `build.bat arm64` ya da `build.bat x86` çalıştırın.

## Kullanılan teknolojiler

C#, WPF ve .NET 10. Kullanılan paketler: `Microsoft.Diagnostics.Tracing.TraceEvent`, `System.Management` ve `System.ServiceProcess.ServiceController`.

## Geri bildirim

Hata bulduysanız ya da bir öneriniz varsa Türkçe veya İngilizce bir [issue](../../issues) açın. Hata bildirirken Windows sürümünüzü, NABIZ sürümünüzü ve mümkünse bir ekran görüntüsünü ekleyin.

## Lisans

[MIT Lisansı](LICENSE) ile yayımlanmıştır.
