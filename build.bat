@echo off
chcp 65001 >nul
rem Kullanim: build.bat          -> 64 bit (Intel/AMD, neredeyse tum bilgisayarlar)
rem           build.bat arm64    -> ARM islemcili Windows (Surface Pro X, Snapdragon dizustu)
rem           build.bat x86      -> eski 32 bit Windows 10
set RID=win-x64
if /i "%1"=="arm64" set RID=win-arm64
if /i "%1"=="x86" set RID=win-x86
echo Nabiz derleniyor (%RID%), lutfen bekle...
rem Eski derleme artiklari temizlenir (yeni surumu eski klasorun uzerine acinca olusan hatalari onler)
if exist obj rmdir /s /q obj
if exist bin rmdir /s /q bin
dotnet publish Nabiz.csproj -c Release -r %RID% --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=true -p:DebugType=none -o publish
if errorlevel 1 (
  echo.
  echo HATA: Derleme basarisiz oldu.
  echo  - NABIZ aciksa kapat ^(saat yanindaki simgesine de bak^) ve yeniden dene.
  echo  - Yine olmazsa yukaridaki kirmizi hata satirlarini kopyalayip bana gonder.
) else (
  echo.
  echo TAMAM! Uygulaman burada: %cd%\publish\Nabiz.exe
)
pause
