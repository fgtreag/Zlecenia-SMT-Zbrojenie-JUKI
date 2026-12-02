# KONTEKST PROJEKTU – Zlecenia SMT (dla nowego czatu z AI)

> Wklej ten plik (albo jego treść) na początku nowej rozmowy, razem z paczką plików.
> Opisuje, czym jest aplikacja, jak jest zbudowana, gdzie co leży w kodzie i jakie są zasady pracy.
> Stan: wersja **1.13.27** (02.12.2026).

---

## 1. Zasady pracy (od właściciela – OBOWIĄZKOWE)

1. Użytkownik pisze po polsku – **odpowiadaj po polsku**, konkretnie.
2. **Każda zmiana = nowa wersja** (np. 1.13.27 → 1.13.28). Numer wersji podbijasz w **5 miejscach**:
   - `index.html` → `const APP_VERSION = "x.y.z";` + nowy wpis na górze `const CHANGELOG = [` (`{ v:"x.y.z", date:"DD.MM.RRRR", items:[ "...", ... ] },`)
   - `zbrojenie.html` → `const APP_VERSION = "x.y.z";`
   - `ZleceniaSMT.cs` → `VERSION = "x.y.z"` oraz `AssemblyVersion("x.y.z.0")` (szukaj `x.y.z.0`)
   - `CZYTAJ_MNIE.txt` i `README.md` → pierwsze wystąpienie `vx.y.z`
3. **ZMIANY.txt** – historia zmian, uzupełniana **zawsze na górze** (nowa sekcja `vx.y.z (DD.MM.RRRR)` z punktami `  - ...`), nigdy od zera.
4. Przy większych / widocznych zmianach układu – zapytaj przed zrobieniem (drobne poprawki rób od razu).
5. Na końcu każdej odpowiedzi podaj linię do GitHub Desktop:
   **GitHub Desktop – Summary:** `vx.y.z – krótki opis`
6. Dostarczenie: spakuj cały folder `ZleceniaSMT` do `ZleceniaSMT-vx.y.z.zip` (bez .exe) i wyślij. Użytkownik podmienia pliki i uruchamia `ZBUDUJ_EXE.bat`.
7. Jeśli zmienia się makro Excela (VBA_TEMPLATE w index.html) – podbij „Wersja modulu” w tekście VBA i przypomnij, że trzeba ponownie zaimportować **ZleceniaSMT.bas** w Excelu (Ustawienia → Makro Excela).
8. Nie ma kompilatora C# w środowisku AI – zmiany w `.cs` pisz ostrożnie (C# 5 / .NET Framework 4, `csc.exe`), sprawdzaj nawiasy.

---

## 2. Czym jest aplikacja

Jeden program Windows **ZleceniaSMT.exe** (z folderu na dysku NAS, wiele komputerów naraz na wspólnych danych). Trzy części w jednym oknie (przełącznik w lewym górnym rogu):

| Część | Plik | Co robi |
|---|---|---|
| **Zlecenia SMT** (główna) | `index.html` | ewidencja zleceń produkcji SMT, joby (grupy), Joby do przygotowania, statystyki, ustawienia, logi, instrukcja, kopie zapasowe, makro Excela |
| **Zbrojenie JUKI** | `zbrojenie.html` (iframe `#zbFrame`, `?embed=1`) | listy zbrojenia maszyn RX / 2070 / 2080 z pliku JOB (CSV) JUKI, stany magazynowe, uwagi PSMD, powiązania, drukowanie arkuszy i wysyłanie zleceń |
| **Narzędzia** | ta sama ramka co Zbrojenie, tryb `?mode=tools` / `zbMode("tools")` | „Nowe pliki BOM do JUKI” (konwersja CSV_Excel z PM → CSV dla JUKI) |

Host: **ZleceniaSMT.cs** – WinForms + **WebView2** (`#if WEBVIEW2`), lokalny serwer **HttpListener** na `http://localhost:PORT/` (port stały na komputer+użytkownika, zapisany w `%LOCALAPPDATA%\ZleceniaSMT\port-staly.txt` – dzięki temu localStorage nie ginie). Gdy brak WebView2 – okno Edge.

Budowanie: `ZBUDUJ_EXE.bat` (csc, `/resource:index.html`, `/resource:zbrojenie.html`, pobiera DLL WebView2 z NuGet). Pliki obok exe: `app.ico`, `zbrojenie.ico`, `logo.png`, `pdf.mjs`, `pdf.worker.mjs` (podgląd PDF), DLL WebView2.

---

## 3. Pliki danych (folder obok .exe, wspólny dla wszystkich komputerów)

| Klucz `/api/file?name=` | Plik | Zawartość |
|---|---|---|
| `dane` | `zlecenia-dane.json` | `orders[]`, `jobs[]`, `prep[]` (Joby do przygotowania), `przyg[]`, `evNr` (historia po numerze) |
| `konta` | `zlecenia-konta.json` | użytkownicy |
| `ustawienia` | `zlecenia-ustawienia.json` | `U`: statusy, `serviceTypes`, `prepStatuses`, `orderDigits`, `logCats`, folder kopii… |
| `notatki` | `zlecenia-notatki.json` | notatki (zakładka usunięta, notatki otwierane z ikonki przy zleceniu) |
| `zbrojenie` | `zbrojenie-dane.json` | wspólne Zbrojenia: `SH.pnotes` (uwagi PSMD), `SH.links.map` (powiązania), `SH.progs`, `SH.sent`, `SH.cfg` (boldDash, singlePc, lockOther, noFillOther), `SH.kick` / `SH.kickAck` (wymuszone zamknięcie) |
| `zuzycie` | `zbrojenie-zuzycie.json` | `list[]` – wydrukowane joby (items zużycia, `total` = suma TotalComponent, `progs`, `noStat`), `imp[]` – elementy z importu/makra Excela, `months{}` – archiwum |
| `zbrojenie-historia` | `zbrojenie-historia.json` | `{list:[...]}` ostatnie 20 jobów ze wszystkich komputerów |
| `instrukcja` | `zbrojenie-instrukcja.json` | dawna edytowalna instrukcja Zbrojenia („Dodatkowe opisy”) |
| `zbrojenie-stan` | `zbrojenie-stan\<KOMPUTER>.json` | stan Zbrojenia **osobno dla komputera** (S: job, orders, checks, prn – ustawienia druku…) |
| – | `zlecenia-logi.jsonl`, `skrzynka\*.txt`, `kopie\`, `obecnosc*` | logi, skrzynka (zlecenia z Excela/Zbrojenia), kopie zapasowe, licznik komputerów |
| `/api/pcprefs` | `%LOCALAPPDATA%\ZleceniaSMT\ustawienia-komputera.json` | ustawienia tego komputera (motyw, sortowanie…) |

Zapis z kontrolą wersji: `Store.get(name)` → `{obj, rev}`, `Store.put(name, obj, rev)` (409 = konflikt → ponów). W index: `mutate(name, fn)` / `commit("dane", fn)` (commit = mutate + `withClosed` + log/toast błędów; `fn` zwraca `false` = bez zapisu). W zbrojenie: `mutateShared(fn)`, `mutateUsage(fn)`; w index dla zużycia `mutateZuz(fn)`.

---

## 4. Skrzynka (Excel / Zbrojenie → Zlecenia)

Pliki `skrzynka\RRRRMMDD_hhmmss_KOMPUTER_xxxxxx.txt` (UTF-8, zapis .tmp → rename). Linie:
- `UZYTKOWNIK=`, `KOMPUTER=`, `ZRODLO=` (np. `Zbrojenie JUKI`), `UWAGI=`
- `ZLECENIE=PSMD<TAB>data godz, Mnnnnn, ilość szt[, uwaga]` – nowe zlecenie (status „Wydrukowano listy”)
- `JOB=996, 953` – nazwa joba z wydruku Zbrojenia (numery programów)
- `UWAGA_PSMD=PSMD<TAB>Uwagi<TAB>Formatka<TAB>Szablon<TAB>PCB` → `mergeExcelPsmdNotes`
- `POWIAZANIE=SMD<TAB>GM` → `mergeExcelLinks` (nowe dopisz, zmienione popraw, takie same pomiń)
- `UWAGI_HIST=PSMD<TAB>linie Dane (znak 31)<TAB>uwagi` → zwykła uwaga zleceń (`histNoteItems`, `applyHistNotes`, `o.xlNotes`): linia z numerem Mxxxxx tylko do tego zlecenia, bez numeru – do zleceń z Dane; złe przypisania sprzątane
- `PRZYGOTOWANY=PSMD<TAB>plik` → usunięcie z „Joby do przygotowania”
- `ELEMENTY_TAB=data<TAB>plik<TAB>program<TAB>ilość` / `ELEMENTY=suma<TAB>plik<TAB>programy` → statystyka elementów (`u.imp`)

`processInbox()` w index.html (sprawdzane co **1 s** przez `/api/inbox/count`, pełny poll co 4 s). Po przetworzeniu `/api/inbox/done`. C# `/api/inbox/send` przyjmuje treść z `ZLECENIE=` albo `PRZYGOTOWANY=`.

**Joby automatyczne:** każdy plik skrzynki ze zleceniami tworzy job: nazwa = numery programów bez „PSMD” po przecinku (`jobNameNums`), numer grupy = najmniejszy wolny (`freeJobNo`), `auto:true`. `dropClosedJobs(d)` (w `withClosed` i co 30 s) usuwa job, gdy wszystkie zlecenia Zakończone/Wstrzymane albo gdy job nie ma zleceń (`hadOrders`/`auto`).
**Kontynuacja:** to samo zlecenie (nr + PSMD) drugi raz → `o.contAsk` + `o.contAskPc`; okno `contDialog` tylko na komputerze, który wysłał.
**Historia przygotowania:** `prepHistInto(d, o, via)` dopisuje do `o.ev` wpisy z joba do przygotowania.

---

## 5. Makro Excela (VBA)

Tekst modułu w `index.html` → `const VBA_TEMPLATE = "...";` (JSON string; generuje `vbaCode()`, pobierany w Ustawienia → Makro Excela jako `ZleceniaSMT.bas`). Wersja modułu: **1.13.26** (niezmienione sekcje nie są wysyłane ponownie – zmienne `ostUw/ostPw/ostUh/ostEl`).
Edycja: wyciągnij przez node (`JSON.parse` dopasowania `/const VBA_TEMPLATE = (".*?");\n/`), zmień, wstaw z powrotem `JSON.stringify`.
Funkcje: `ZleceniaSMT_Zrzut`, `ZleceniaSMT_WyslijNowe` (wywoływane w makrze Drukuj), `ZbierzLinie` (arkusz „PSMD historia”, kolumny PSMD / Dane), `UwagiPSMD`, `Powiazania` (nagłówki Indeks SMD / Nazwa skrócona, Indeks GM / Nazwa magazynowa), `UwagiHistorii`, `Elementy`, `Wycinek` (szybkie czytanie od A1), `ZapiszDoSkrzynki`, `ZleceniaSMT_Test`.

---

## 6. Zlecenia SMT (`index.html`) – najważniejsze miejsca

- Globalne: `D` (dane), `U` (ustawienia), `me`, `ui`, `prefs` (`loadPrefs/savePrefs` + `/api/pcprefs`), `APP_MODE="orders"`.
- Zakładki: `tabsFor()` → `orders, prep, monthly, yearly, settings` (Notatki i Joby usunięte; widoki istnieją w kodzie). Ustawienia mają podzakładki `SUB_SET`: Ustawienia, Import z Excela, Logi, Instrukcja (`HELP[]`, `renderHelp`, spis `.help-toc` przewijany osobno).
- Lista zleceń: `renderOrders`, wiersz `rowHTML` (klasy `jrow` = kolor grupy `--jc`, `hrow` = Wstrzymane różowe, `partial`). Job przy zleceniu: `jobTag(o)` (`jobColor`, `JOB_COLORS` bez różowego, po 4 numery w linii `jobNameHTML`, długi → pod numerem zlecenia `jobLong`). Klik plakietki / PPM „Edytuj job” → `openJobModal(id)` (nazwa, opis, termin, nr grupy, usługa, lista zleceń z odłączaniem, dodawanie, Usuń job).
- Filtry: statusy (chips), usługi w nagłówku kolumny „Usługa” (`ui.svcSel`, `openSvcFilter`), kafelki KPI ukryte (`#ordKpis` display:none).
- Statusy: `applyStatus(o, sid, doneVal)`, `statusOf`, `closedKind`, `hold` = Wstrzymane (#ec4899), `cont` = Kontynuacja.
- Historia: `hEntry`, `hPush(o, e)`, `H_ORD`, `H_JOB`, okno historii (sort po `t`).
- Joby do przygotowania: `renderPrep`, `openPrepModal`, `openPrepBatch` (grupy, kolejność `seq` ▲▼, `prepSeqCmp`, `prepMove`), `prepAutoClean()` (usuwa po wydruku PSMD – zuzycie + zlecenia ze skrzynki, po `createdAt`). Podpowiedzi „Wcześniej użyte” wyłączone (`sugShow` → `sugClose`).
- Statystyki: `renderMonthly`, `renderYearly`, wykresy „Elementy zmontowane” (`ELM`, `loadElements`, `elEntries`, `renderElMonthly/Yearly`). Ustawienia → **Elementy zmontowane**: `elPanelHTML`, import z Excela `openElImport` / `parseElImport`, „Usuń ze statystyk” (`noStat`).
- Przełącznik części: `appSwitch("zlecenia"|"zbrojenie"|"narzedzia")`, `appSwHTML`, `NT_LOGO`, klasy body `zb-on`, `nt-on`; ostatnia część w `localStorage smt-app`.
- Licznik komputerów: `refreshPresence`, `presence = {me, mePid, list}`.

## 7. Zbrojenie JUKI (`zbrojenie.html`) – najważniejsze miejsca

- `S` (stan komputera), `SH` (wspólne), `USE` (zużycie), `CFG`, `EMBED`, `TOOLS`, `HOSTWIN`, `srv`.
- Zakładki `renderTabs`: Import CSV JOB, Stany magazynowe, Uwagi PSMD, Powiązania, arkusze maszyn `m<no>`, ⚙ Ustawienia (podzakładki: Ustawienia, 📖 Instrukcja → `openManual()` otwiera wspólną instrukcję w Zlecenia, 📝 Dodatkowe opisy). W trybie Narzędzia tylko „Nowe pliki BOM do JUKI” (`renderBom`).
- Arkusze: `sheetHTML(m, print, fo, side)`, `canEditMachine(no)` (opcja `SH.cfg.lockOther`), `checkMissing` / okno „Uzupełnij dane programu” (opcja `noFillOther`).
- Powiązania: `renderLinks` (karta „Zmienione w bieżącym jobie”, pod nią formularz poziomo **Nazwa magazynowa → Nazwa skrócona**, lista), `linkKey`, `saveLink` (nazwa skrócona max **20** znaków – `SMD_MAX`, `lkGuard`), `copyBtn` (kopiowanie nazwy skróconej). Nazwa skrócona = Indeks SMD (s), Nazwa magazynowa = Indeks GM (g).
- Drukowanie: `openPrintDialog` (lista zleceń do wysłania – Wstrzymane w Zlecenia SMT → zaznaczone, `onHold`), `run(send, noPrint)`: wysyłka `sendOrders` (z linią `JOB=`), `recordUsage()` **tylko przy wydruku** (zużycie + `total` TotalComponent + toast), `sendPrepared()`. Druk: `printSheets` → pierwszy raz okno (`needSetup`, `askRememberPrint`), potem cichy `hostPrint` (C# PrintAsync, bez wymuszania rozmiaru papieru), `pageCss`, `marginsFor` (5,5 mm), `buildPages` (dopasuj do strony, min 11 pt).
- Historia jobów: `pushHist`, `addHistSh`, `histAll` (wspólny plik).
- Tryb „tylko 1 komputer”: `singlePcGuard`, przycisk **Wymuś zamknięcie** (czerwony) → `SH.kick`, `kickStart` (pasek postępu, `KICK_MAX` 45 s), tamten: `checkKick` → `SH.kickAck`, przełącza na Zlecenia.
- BOM: `bomMove`, `bomMissingDialog(B, showShort)` (tylko nazwy > 20 znaków bez powiązania, opcjonalnie krótsze → dopisanie do `SH.links`), `BOM_MAX`=20.
- Obecność: `refreshPresence` co 5 s; C# `PresenceAlive` (odporne na różnice zegarów).
- Elementy: `S.job.hist[k].total` (sekcja `[HistgramOfComponent]` pliku JOB, kolumna TotalComponent).

## 8. ZleceniaSMT.cs – najważniejsze

`Main` (najpierw starter NAS: `LauncherTarget()`), mutex jednej instancji, `StartListener()` (stały port), `files[...]`, `Serve` z endpointami `/api/*` (m.in. file, revs, inbox*, presence*, printarea, printers, pdf, pcprefs, shortcut, quit, backup*, history*), `AppForm` (WebView2, zapamiętanie okna `okno.txt`, druk `PrintAsync`), pasek zadań: `ApplyWindowIdentity` (AUMID), `EnsureStartShortcut` (skrót w menu Start z AUMID), na NAS lokalny starter `%LOCALAPPDATA%\ZleceniaSMT\Start\` (`EnsureLauncher`, `RelaunchCommand`).

---

## 9. Testowanie (środowisko AI)

Brak Windows/C#. HTML testowany Playwrightem (Chrome) z serwerem-mockiem Node (`mock.js`: porty 8801 = Zbrojenie samodzielnie, 8802 = Zlecenia 2 w 1; obsługuje `/api/file`, `/api/revs`, `/api/inbox*`, `/api/presence*`, `/api/printarea`, `/api/pcprefs`). Szybka kontrola składni: `node -e` z `new Function(script)` dla każdego `<script>`. Repozytorium git z kopią plików – commit po każdej wersji (autor „Zlecenia SMT”).

## 10. Ostatnie wersje (skrót – szczegóły w ZMIANY.txt)

- 1.12.0 Narzędzia, filtr usług w kolumnie, elementy zmontowane, wymuszenie zamknięcia, wspólna historia jobów, stały port
- 1.13.0 joby automatyczne z druku, jedna instrukcja, import statystyki elementów, motyw w pliku komputera
- 1.13.1–1.13.9 joby z makra Excela, edycja joba, nazwy jobów jako numery, kolory grup, czyszczenie Jobów do przygotowania po wydruku, elementy z makra, szybsza skrzynka, elementy tylko przy wydruku
- 1.13.10 powiązania: limit 20 znaków, kopiowanie nazwy skróconej
- 1.13.11–1.13.12 kolejność w grupach Jobów do przygotowania, szersze uwagi
- 1.13.13–1.13.17 czerwony przycisk i pasek postępu wymuszonego zamknięcia, kolory wierszy grup
- 1.13.18 historia zlecenia: job do przygotowania → wydruk → zlecenie
- 1.13.19 Wstrzymane – własny różowy kolor wiersza (nie kolor joba)
- 1.13.20 ten plik KONTEKST_DLA_AI.md
- 1.13.27 sterownik drukarki: `/api/printdriver` (WMI+rejestr, obszar A4 L/P) zapisany w `S.prn.drv`; cichy druk: marginesy WebView2 = marginesy sprzętowe (`hwMargins`, `PRN_SILENT`, `ml/mt/mr/mb` w `print|`), CSS dopełnia do 5,5 mm; `/api/driverpage`, `/api/installdriver`, `/api/openprinters`
- 1.13.26 szybsze Excel → aplikacja (zlecenia od razu, `quickHash` pomija niezmienione powiązania/uwagi PSMD)
- 1.13.25 płynne przełączanie części (`swNoAnim`, `frameShown`), import elementów: duplikaty wierszy liczone osobno (`#n` w id)
- 1.13.24 Powiązania: źródło „BOM JUKI” / „Excel – makro Drukuj”
- 1.13.23 eksport BOM zablokowany bez powiązań (długie nazwy)
- 1.13.22 okno „Uzupełnij powiązania” – tylko wymagane, nowy wygląd
- 1.13.21 BOM: okno elementów bez powiązania, płynne przełączanie Zbrojenie/Narzędzia, poprawne przypisywanie uwag z PSMD historia po numerze zlecenia, pewniejszy tryb 1 komputera

> Aktualizuj ten plik przy większych zmianach (sekcje 3–8 i 10), żeby kolejny czat od razu miał aktualny obraz.
