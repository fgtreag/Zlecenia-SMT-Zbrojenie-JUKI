# KONTEKST PROJEKTU – Zlecenia SMT (dla nowego czatu z AI)

> Wklej ten plik (albo jego treść) na początku nowej rozmowy, razem z paczką plików.
> Opisuje, czym jest aplikacja, jak jest zbudowana, gdzie co leży w kodzie i jakie są zasady pracy.
> Stan: wersja **1.15.10** (03.12.2026).

---

## 1. Zasady pracy (od właściciela – OBOWIĄZKOWE)

1. Użytkownik pisze po polsku – **odpowiadaj po polsku**, konkretnie.
2. **Każda zmiana = nowa wersja** (np. 1.15.10 → 1.15.11). Numer wersji podbijasz w **6 miejscach**:
   - `index.html` → `const APP_VERSION = "x.y.z";` + nowy wpis na górze `const CHANGELOG = [` (`{ v:"x.y.z", date:"DD.MM.RRRR", items:[ "...", ... ] },`)
   - `zbrojenie.html` → `const APP_VERSION = "x.y.z";`
   - `panasonic.html` → `const APP_VERSION = "x.y.z";` (od v1.14.0 – Zbrojenie Panasonic)
   - `sita.html` → `const APP_VERSION = "x.y.z";` (od v1.15.0 – grupa Sita)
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

Jeden program Windows **ZleceniaSMT.exe** (z folderu na dysku NAS, wiele komputerów naraz na wspólnych danych). Od v1.14.0 dwie grupy w jednym oknie (przełącznik w lewym górnym rogu, `appSwHTML` / `appSwitch`, `APP_LIST` = zlecenia, zbrojenie, narzedzia, pzlecenia, pzbrojenie, pnarzedzia): **JUKI** (Zlecenia SMT JUKI | Zbrojenie JUKI | Narzędzia) i **PANASONIC** (Zlecenia SMT Panasonic | Zbrojenie Panasonic | Narzędzia – puste):

| Część | Plik | Co robi |
|---|---|---|
| **Zlecenia SMT** (główna) | `index.html` | ewidencja zleceń produkcji SMT, joby (grupy), Joby do przygotowania, statystyki, ustawienia, logi, instrukcja, kopie zapasowe, makro Excela |
| **Zbrojenie JUKI** | `zbrojenie.html` (iframe `#zbFrame`, `?embed=1`) | listy zbrojenia maszyn RX / 2070 / 2080 z pliku JOB (CSV) JUKI, stany magazynowe, uwagi PSMD, powiązania, drukowanie arkuszy i wysyłanie zleceń |
| **Narzędzia** | ta sama ramka co Zbrojenie, tryb `?mode=tools` / `zbMode("tools")` | „Nowe pliki BOM do JUKI” (konwersja CSV_Excel z PM → CSV dla JUKI) |
| **Zlecenia SMT Panasonic** | `index.html?line=pana` (iframe `#pzFrame`) | ta sama strona zleceń: `LINE`/`PANA`, `fileOf()` mapuje `dane`→`pana-dane`, `zuzycie`→`pana-zuzycie`, `zbrojenie`→`pana-zbrojenie`; skrzynka `inboxUrl()` → `?line=pana`; konta/ustawienia/notatki/logi wspólne; motyw, przełącznik i Zamknij przez okno główne |
| **Zbrojenie Panasonic** | `panasonic.html?embed=1` (iframe `#pbFrame`, `pbMode("tools")` = Narzędzia Panasonic) | Import CSV Feeder Setup (`parseFeeder`), 4 listy `LISTS` L11/L12/L21/L22 (`computeList`, `sheetHTML`), Stany (`panasonic-stany`), Uwagi_Product (`SH.uwagi`, `parseUwagiPaste`), DRUKUJ (`openPrint`, `sendOrders` → `/api/inbox/send?line=pana`, `printLists`); style wczytuje z zbrojenie.html (`loadCss`) |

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
| `pana-dane`, `pana-zuzycie`, `pana-zbrojenie` | `zlecenia-panasonic-dane.json`, `-zuzycie.json`, `-pomocnicze.json` | dane Zlecenia SMT Panasonic (struktura jak `dane` / `zuzycie` / `zbrojenie`) |
| `panasonic` | `panasonic-dane.json` | Zbrojenie Panasonic: `uwagi{KLUCZ_PRODUKTU: {product, obwod, panel, pcb, sito, x, y, parts, placements, timePwb, uwagi, hist}}`, `sent[]` |
| `panasonic-stany` | `panasonic-stany.json` | `{file, at, pc, map{SYMBOL: ilość}, desc{}, n}` |
| `panasonic-stan` | `zbrojenie-stan\<KOMPUTER>-panasonic.json` | stan Zbrojenia Panasonic komputera (`S.job`, `S.ord`, `S.prn`) |
| `zbrojenie-stan` | `zbrojenie-stan\<KOMPUTER>.json` | stan Zbrojenia **osobno dla komputera** (S: job, orders, checks, prn – ustawienia druku…) |
| – | `zlecenia-logi.jsonl`, `skrzynka\*.txt`, `kopie\`, `obecnosc*` | logi, skrzynka (zlecenia z Excela/Zbrojenia), kopie zapasowe, licznik komputerów |
| `/api/pcprefs[?k=pana]` | `ustawienia-komputerow\<KOMPUTER>[-panasonic].json` w folderze programu (`PcFile()`) | ustawienia tego komputera (motyw, sortowanie…) |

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
- 1.15.10 sita `renderList()` = wrapper zachowujący `#main.scrollTop` i `#siSheet.scrollTop/scrollLeft` wokół `renderList0()`
- 1.15.9 VBA_PANA: moduł `ZleceniaSMT_Pana` (nazwa ≠ makro – błąd „Expected variable or procedure, not module”), `ZleceniaSMT_Panasonic_Instaluj` (VBIDE: procedury z `.PrintOut` + MsgBox „wydrukowano” → wstawia `ZleceniaSMT_Panasonic ws`, usuwa stary moduł), linie `UWAGI_PRODUCT=` (12 pól) → index `mergeUwagiProduct` (tylko PANA, plik `panasonic`, puste pole nie kasuje); `fitHeader()` klasy `hf1..hf6` na `#app header.top`; panasonic `.view>.sheet-tools` sticky
- 1.15.8 `parsePivotEl` (tabela przestawna: rok, miesiące `PIV_M`, kolumna z „SumaPoz” albo ostatnia liczbowa) wołane na początku `parseElImport`; wpisy `imp|piv|YYYY-MM` (at = 15. dzień), podgląd z kolumną „Już w programie z wydruków”
- 1.15.7 ramki zbFrame/pzFrame/pbFrame/siFrame zawsze `display:block`, ukryte = `visibility:hidden;pointer-events:none;z-index:399`, aktywna (`body.zb-on/pz-on/pb-on/si-on`) `visibility:visible;z-index:400` – bez ponownego układania strony przy pokazaniu; zbFrame też w preload
- 1.15.6 C#: wszystkie `req.QueryString[...]` zamienione na `Q(req, ...)` (ręczne dekodowanie RawUrl jako UTF-8 – HttpListener dekodował stroną kodową Windows); Panasonic `buildPrintPages`: zoom tylko do szerokości kartki, `tr{break-inside:avoid}`, `thead{display:table-header-group}` (w `PRINT_CSS` i @media print)
- 1.15.5 PANA bez zakładki prep (`tabsFor`); Panasonic `recordUsage`: total = `projectSum()` (suma SUM), wpis zastępowany dla tego samego dnia + numerów M (`ordKeyOf`, `dayOf`), index `elDedupe`/`elDayKey` w `elEntries`; Notatki w Zbrojeniu Panasonic = ramka `#ntFrame` → `/index.html?line=pana&notes=1` (`NOTES_ONLY`: tylko notatki, bez skrzynki / kontynuacji / prep / jobów, bez logów system/nawigacja); wspólne okno plików `window.fsBrowse` w głównym index (`.fsx-ov`, `prefs.fsb` – ostatnie foldery), ramki: `fsT()`, `fsPick`, `fsReadF`, `fsSaveBlob`, przechwytywanie każdego `<input type=file>` (`data-native` = wyłącz); Sita `fsBrowse` deleguje do top; C# `/api/fs/write` (dir, name, enc=ansi, over=1), `/api/fs/read` bez ograniczenia rozszerzeń
- 1.15.4 bez migania: usunięte animacje wejścia `.view` (index `.view.active`, zbrojenie `.view` – też panasonic/sita), `swNoAnim()` przy zmianie zakładki (`switchView`), skrypt w `<head>` każdej strony kopiuje `data-theme` z okna nadrzędnego, preload `#siFrame`; Sita: przycisk `.cp[data-cp]` + `copyText()`, w menu „Kopiuj nazwę”
- 1.15.3 PANA: zakładka Notatki (`tabsFor` gdy PANA, `LINE_FILES.notatki = "pana-notatki"` = zlecenia-panasonic-notatki.json, C# `files["pana-notatki"]` + PA_KEYS); edytor notatek: `#ntSize` (fontSize 1–7), `__table` → `ntInsertTable()`, `ntTableTools(ed)` (kopia `docTableTools`, pasek `#tbBar` w `#ntTb`, tekst czytelny na tle); Panasonic: `.st-right` (DRUKUJ po prawej), `NEED_F` + product, panel, „Wklej z Excela” w Ustawieniach (`#psPaste`); Sita: `colgroup` z proporcji `D.cols`, `table-layout:fixed`, zawijanie tekstu; sekcja pomocy `pa-notes`
- 1.15.2 `offerSito(h, psmd)` (okno Dodaj sito / Pomiń, `sitaAsked`) po wpisaniu PCB (arkusz JUKI – handler change `data-p=pcb`, okno Uzupełnij) i OBWODU (Panasonic `editUwagi`); auto bez pytania: JUKI `jukiSitaSoon()` z `render()`, Panasonic `paSitaSoon()`; Sita eksport tylko przy zmianie (`dataHash`, `D.exp.hash/dir`), błąd zapisu → stan `pend`, cicha ponowna próba co 15 s, toast po sukcesie; usunięta zakładka Instrukcja w Panasonic (kod edytora został); większy przycisk grupy Sita
- 1.15.1 Sita: tekst z formatowaniem w komórce `r.rt = {a|b|c|d: [{t,b,i,u,s,c}]}` (`htmlToRuns`, `runsHTML`, `cellHTML`; import `siOf` z `<r><rPr>`, eksport rich inlineStr), okno edycji z paskiem `.ce-tb` i polami `.ce[data-ce]`, `colorPop` (PAL_FILL / PAL_FONT), okno plików w stylu programu `fsBrowse({mode,ext,title,start})` + C# `/api/fs/list|read|mkdir`, `pickImport`, `importXlsxBuf`, `D.cfg.impDir/bkDir`; „Do schowania”
- 1.15.0 grupa SITA: nowa strona **sita.html** (zasób w exe, `/sita.html`, ramka `#siFrame`, app `sita`, `SI_LOGO`, grupa `.app-grp.sita`); plik `sita` = sita-dane.json `{rows:[{id,a,b,c,d,s:[4 indeksy stylów],h}], styles, cols, defH, startRow, topH, topS, cfg.exportDir, exp, imp}`; własny odczyt xlsx (`unzip` + DecompressionStream, `readXlsx` – kolory motywu/indexed/tint) i zapis (`buildXlsx`, `zip` + CRC32, inlineStr); `rowMark` y/r/o, `setMark`, menu `ctxMenu`; auto-eksport `exportSoon/doExport` → C# `/api/sita/export` (jeden plik sita_dd.mm.rrrr.xlsx, starsze sita_*.xlsx usuwane); kopie `kopie\SITA` (`CatBackup` przy każdej kopii, `/api/sita/backup|backups|backupfile`, openfolder what=sita); sita poza .zip JUKI/PANA (`AllDataFiles`); szukanie sita `findSito(pcb, psmd)` (wspólny kod w zbrojenie.html i panasonic.html: `loadSita`, `sitaSide`, `sitaPcbs`, `sitaMarked`) → JUKI `jukiSitaAuto` (przed `checkMissing0`), Panasonic `paSitaAuto` (z `render`)
- 1.14.8 Panasonic: zakładka `sheets` (`renderSheets`, `refreshPapers`, `.pa-paper[data-l]`, `visLists`, `S.flt.npm/side/sub`, `S.zoom` + `setZoom/zoomStep/zoomFit`), „Uwagi” jako SVG, `delNote`, `editUwagi(product, focusF)` z `NEED_F` (fillProd usunięte), Uwagi_Product `data-uwe/data-uwd`, `S.paths {csv, stock}` + `pickPa`, `symKey` * = %, zakładka `doc` (edytor skopiowany ze zbrojenie.html + `docTableTools`, plik `pana-instrukcja` = panasonic-instrukcja.json); C# `PcFile` internal (`Program.PcFile` w AppForm), kategorie kopii Statystyki, `/api/backup/cats`, `/api/backup/catfile`, index `BK_CATS`, `openBkCat`
- 1.14.7 żadnych danych w %LOCALAPPDATA%/localStorage w trybie serwera: prefs przez `/api/pcprefs` (`PREFS_URL`, `lsGet/lsSet` → prefs, `prefs.lastApp`, `pSort`, `jSort`), okno `PcFile("-okno.txt")`, panasonic.html bez `pa-state`, `XL_HASH` w pamięci; w AppData tylko WebView2 cache, port, starter
- 1.14.6 Panasonic: braki SITO/OBWÓD/Y na arkuszu → `.pf-miss` (`data-pfill`/`data-pf`) i okno `fillProd()` (`PF`, `prodMissing`), wiersz produktu bez „Product:”
- 1.14.5 Panasonic: OBWÓD w zleceniu (`o.obwod`, `obwodOf()` z `PA_UW` = uwagi pliku `panasonic`, kolumna `.obw-th`/`.obw-cell`, import `it.obwod`, pole `#fObw`); kontynuacja w PANA tylko gdy `contAskPc` = `presence.me`, ukryta ramka → `paContNotify` (toast w oknie głównym); panasonic.html zużycie `pana-zuzycie` (`USE`, `recordUsage` po druku, `S.useSel`, `usedMap`, `stockBase/stockOf`, `projectItems`), zakładka Stany z brakami; „Uwagi:” pionowo + przycisk `.uw-ed`; `refreshPaper` zachowuje zaznaczenie
- 1.14.4 Panasonic: zlecenie wpisywane na arkuszu (`ordInputs` klasy sh/pc, `NR_DIG`=5, `nrDigits`/`nrShow` „M ”), kilka zleceń `o.multi` (`openMultiOrders`), uwagi `editNote`, pasek `toolsHTML` + `S.flt`, podgląd/PDF, tryb 1 PC (`SH.cfg.singlePc`, `obecnosc-panasonic`, kick); kopie rozdzielone per linia (C# `BackupDir/AllDataFiles/BuildZip/CreateBackup/Restore(pa)`, harmonogram `backupTimePa/backupDaysPa`, index `bkUrl`, `BK_T/BK_D`); instrukcja per linia (`helpForLine`, sekcje `pa-*`)
- 1.14.3 Zbrojenie Panasonic: arkusz jak wydruk Excela (`sheetHTML`: `.pz-top`, `.pz-l`, `.pz-r`, `.pz-t`), puste sloty w `parseFeeder` (`job.v=2`, `S.cfg.hideEmpty`), zawsze 4 listy, zakładka Ustawienia (`renderSettings`), cichy druk przez okno główne (`silentPrint`, `#paPrintArea`, `print|id=pa…`)
- 1.14.2 ramki PANASONIC wczytywane w tle (preload w bloku v1.14.0), w ramce `HOSTWIN=false` i bez splash; makro Excela Panasonic `VBA_PANA` / `vbaCodePana()` (panel `#panaMacro`, skrzynka-panasonic); Zbrojenie JUKI: kilka zleceń na program `o.multi` (`openMultiOrders`, `multiOf`, `orderLines` rozbija na osobne zlecenia)
- 1.14.1 poprawka CS0136 (lokalna `inboxDir` zasłaniała pole – w Handle używaj `inDir`)
- 1.14.0 grupa PANASONIC: Zlecenia SMT Panasonic (`?line=pana`), Zbrojenie Panasonic (`panasonic.html`), Narzędzia Panasonic (puste); nazwa Zlecenia SMT JUKI; kopie w podfolderach `kopie\JUKI\…`, `kopie\PANASONIC\…` (C# `CategoryBackups`, `JsonKey`)
- 1.13.32 pola nazwy skróconej bez placeholdera
- 1.13.31 `bomFillDialog` zawsze zapisuje powiązanie (bez checkboxa)
- 1.13.30 `bomFillDialog` w układzie `.bm-row` (SymbolMat → nazwa skrócona w jednym wierszu)
- 1.13.29 BOM: przycisk-filtr `bomLong` (SymbolMat > 20), przycisk „Uzupełnij” (`.qty-miss`, `data-bfill`) → `bomFillDialog` (opcjonalnie zapis powiązania)
- 1.13.28 ręczne zlecenie dostaje `startTime` (godzina dodania); BOM: SymbolMat tylko do odczytu (`it.orig`), pole „Nazwa skrócona” (`it.sym`, puste = orig), filtr `bomNoLink`, `S.bomKeep` (nie czyść po eksporcie)
- 1.13.27 sterownik drukarki: `/api/printdriver` (WMI+rejestr, obszar A4 L/P) zapisany w `S.prn.drv`; cichy druk: marginesy WebView2 = marginesy sprzętowe (`hwMargins`, `PRN_SILENT`, `ml/mt/mr/mb` w `print|`), CSS dopełnia do 5,5 mm; `/api/driverpage`, `/api/installdriver`, `/api/openprinters`
- 1.13.26 szybsze Excel → aplikacja (zlecenia od razu, `quickHash` pomija niezmienione powiązania/uwagi PSMD)
- 1.13.25 płynne przełączanie części (`swNoAnim`, `frameShown`), import elementów: duplikaty wierszy liczone osobno (`#n` w id)
- 1.13.24 Powiązania: źródło „BOM JUKI” / „Excel – makro Drukuj”
- 1.13.23 eksport BOM zablokowany bez powiązań (długie nazwy)
- 1.13.22 okno „Uzupełnij powiązania” – tylko wymagane, nowy wygląd
- 1.13.21 BOM: okno elementów bez powiązania, płynne przełączanie Zbrojenie/Narzędzia, poprawne przypisywanie uwag z PSMD historia po numerze zlecenia, pewniejszy tryb 1 komputera

> Aktualizuj ten plik przy większych zmianach (sekcje 3–8 i 10), żeby kolejny czat od razu miał aktualny obraz.
