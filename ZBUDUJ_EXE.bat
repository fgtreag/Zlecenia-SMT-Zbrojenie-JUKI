@echo off
chcp 65001 >nul
title Zlecenia SMT (z Zbrojeniem JUKI) - budowanie programu
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [BLAD] Nie znaleziono kompilatora C# z .NET Framework 4.x.
  echo Wlacz .NET Framework 4.8 w "Funkcje systemu Windows" i uruchom ponownie.
  pause
  exit /b 1
)

rem ---- Komponent WebView2 (wlasne okno bez paska przegladarki) - pobierany jednorazowo ----
set "WV=1.0.2903.40"
if exist "Microsoft.Web.WebView2.Core.dll" if exist "Microsoft.Web.WebView2.WinForms.dll" if exist "WebView2Loader.dll" goto mamwv
echo [1/2] Pobieranie komponentu WebView2 od Microsoft (jednorazowo, ok. 1 MB)...
powershell -NoProfile -ExecutionPolicy Bypass -Command "try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12; $t = Join-Path $env:TEMP 'zsmt_wv2'; Remove-Item $t -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory $t | Out-Null; Invoke-WebRequest -UseBasicParsing 'https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/%WV%' -OutFile (Join-Path $t 'wv2.zip'); Expand-Archive (Join-Path $t 'wv2.zip') (Join-Path $t 'x') -Force; $lib = Get-ChildItem (Join-Path $t 'x\lib') -Directory | Where-Object { $_.Name -like 'net4*' } | Select-Object -First 1; Copy-Item (Join-Path $lib.FullName 'Microsoft.Web.WebView2.Core.dll') -Destination '.' -Force; Copy-Item (Join-Path $lib.FullName 'Microsoft.Web.WebView2.WinForms.dll') -Destination '.' -Force; Copy-Item (Join-Path $t 'x\runtimes\win-x64\native\WebView2Loader.dll') -Destination '.' -Force; exit 0 } catch { Write-Host $_.Exception.Message; exit 1 }"
if errorlevel 1 (
  echo.
  echo [UWAGA] Nie udalo sie pobrac WebView2 - program uzyje okna Microsoft Edge.
  echo Mozesz recznie skopiowac pliki Microsoft.Web.WebView2.Core.dll, Microsoft.Web.WebView2.WinForms.dll
  echo i WebView2Loader.dll do tego folderu i uruchomic ten plik ponownie.
  echo.
)
:mamwv

set "OPT=/nologo /codepage:65001 /target:winexe /optimize+ /resource:index.html,index.html /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.Management.dll"
if exist "pdf.mjs" if exist "pdf.worker.mjs" set "OPT=%OPT% /resource:pdf.mjs,lib.pdf.mjs /resource:pdf.worker.mjs,lib.pdf.worker.mjs"
if not exist "pdf.mjs" echo  UWAGA: brak pliku pdf.mjs - podglad PDF w notatkach bedzie w trybie przegladarki.
rem Zbrojenie JUKI jest zakladka w Zlecenia SMT (2 w 1) - strona zbrojenie.html wbudowana w ZleceniaSMT.exe
if exist "zbrojenie.html" set "OPT=%OPT% /resource:zbrojenie.html,zbrojenie.html"
if not exist "zbrojenie.html" echo  UWAGA: brak pliku zbrojenie.html - zakladka Zbrojenie JUKI nie bedzie dzialac.
rem Zbrojenie Panasonic i Narzedzia Panasonic - strona panasonic.html wbudowana w ZleceniaSMT.exe
if exist "panasonic.html" set "OPT=%OPT% /resource:panasonic.html,panasonic.html"
if not exist "panasonic.html" echo  UWAGA: brak pliku panasonic.html - zakladka Zbrojenie Panasonic nie bedzie dzialac.
rem Grupa Sita - strona sita.html wbudowana w ZleceniaSMT.exe
if exist "sita.html" set "OPT=%OPT% /resource:sita.html,sita.html"
if not exist "sita.html" echo  UWAGA: brak pliku sita.html - grupa Sita nie bedzie dzialac.
set "WVOPT=/platform:anycpu"
if exist "Microsoft.Web.WebView2.Core.dll" if exist "Microsoft.Web.WebView2.WinForms.dll" if exist "WebView2Loader.dll" set "WVOPT=/platform:x64 /define:WEBVIEW2 /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.WinForms.dll"

echo [2/2] Budowanie ZleceniaSMT.exe ...
if exist BLAD_BUDOWANIA.txt del /q BLAD_BUDOWANIA.txt
"%CSC%" %OPT% %WVOPT% /out:ZleceniaSMT.exe /win32icon:app.ico /resource:app.ico,ZleceniaSMT.app.ico ZleceniaSMT.cs > "%TEMP%\zsmt_build.txt" 2>&1
set "BERR=%ERRORLEVEL%"
type "%TEMP%\zsmt_build.txt"
if not "%BERR%"=="0" (
  copy /y "%TEMP%\zsmt_build.txt" BLAD_BUDOWANIA.txt >nul
  if not "%WVOPT%"=="/platform:anycpu" (
    echo.
    echo [UWAGA] Budowanie z WebView2 nie powiodlo sie - szczegoly zapisano w pliku BLAD_BUDOWANIA.txt
    echo         ^(wyslij ten plik, zeby to naprawic^). Buduje wersje z oknem Microsoft Edge...
    "%CSC%" %OPT% /platform:anycpu /out:ZleceniaSMT.exe /win32icon:app.ico /resource:app.ico,ZleceniaSMT.app.ico ZleceniaSMT.cs
    if errorlevel 1 goto blad
  ) else goto blad
)
if exist ZleceniaSMT-Admin.exe del /q ZleceniaSMT-Admin.exe

rem ---- Zbrojenie JUKI jest teraz zakladka w ZleceniaSMT.exe - osobny ZbrojenieSMT.exe nie jest juz potrzebny ----
if exist ZbrojenieSMT.exe del /q ZbrojenieSMT.exe 2>nul
if exist ZbrojenieSMT.exe echo  UWAGA: nie mozna usunac starego ZbrojenieSMT.exe (jest uruchomiony) - zamknij go i usun recznie.
if exist BLAD_BUDOWANIA_ZBROJENIE.txt del /q BLAD_BUDOWANIA_ZBROJENIE.txt

echo.
echo  GOTOWE:  ZleceniaSMT.exe  (Zlecenia SMT + Zbrojenie JUKI - przelaczanie u gory obok nazwy)
if exist BLAD_BUDOWANIA.txt (echo  Okno: Microsoft Edge - budowanie z WebView2 nie udalo sie, wyslij plik BLAD_BUDOWANIA.txt) else if exist "WebView2Loader.dll" (echo  Okno: wlasne okno aplikacji ^(WebView2^)) else (echo  Okno: Microsoft Edge - brak plikow WebView2)
echo  Dane sa zapisywane obok pliku .exe (zlecenia-*.json, zlecenia-logi.jsonl)
echo.
pause
exit /b 0

:blad
echo.
echo [BLAD] Budowanie nie powiodlo sie - szczegoly powyzej.
echo Jesli Zlecenia SMT lub Zbrojenie JUKI jest uruchomione, zamknij je na wszystkich komputerach i sprobuj ponownie.
pause
exit /b 1
