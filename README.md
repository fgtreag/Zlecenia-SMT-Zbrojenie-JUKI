# Zlecenia SMT + Zbrojenie JUKI

Jeden program dla linii SMT – **ZleceniaSMT.exe** (2 w 1). U góry, w miejscu nazwy, przełącza się między dwiema częściami:

| Część | Do czego |
|---|---|
| **Zlecenia SMT** | zlecenia produkcyjne, joby, statystyki miesięczne i roczne, notatki, import z Excela, kopie zapasowe |
| **Zlecenia SMT Panasonic** | to samo co Zlecenia SMT JUKI, osobne dane linii PANASONIC (`index.html?line=pana`) |
| **Zbrojenie Panasonic** | listy zbrojenia NPM-1 / NPM-2 z pliku Feeder Setup, stany, Uwagi_Product, wydruk 4 list i wysyłanie zleceń (`panasonic.html`) |
| **Sita** | lista sit (SPJ) z kolorami jak w Excelu, oznaczenia do chowania / schowane, automatyczny eksport sita_(data).xlsx (`sita.html`) |
| **Zbrojenie JUKI** | listy zbrojenia maszyn JUKI (RX-7R-Single, 2070L, 2080L) z JOB CSV (Job Optimizer) i stanów magazynowych, uwagi PSMD, powiązania Indeks SMD → Indeks GM, NEW BOM JUKI, wydruk list i wysyłanie zleceń do Zleceń SMT |

Program działa z jednego folderu sieciowego na wielu komputerach naraz – dane są w plikach JSON obok `.exe`.

## Budowanie

1. Windows z .NET Framework 4.x (jest w każdym Windows 10/11).
2. Uruchom **`ZBUDUJ_EXE.bat`** – pobierze biblioteki WebView2 i zbuduje `ZleceniaSMT.exe` (z wbudowaną stroną `zbrojenie.html`).
3. Błędy budowania trafiają do `BLAD_BUDOWANIA.txt`.

## Pliki w repozytorium

| Plik | Opis |
|---|---|
| `ZleceniaSMT.cs` | program-okno (C#): lokalny serwer, okno WebView2, zapis plików, druk, kopie zapasowe. Ten sam plik buduje oba programy (`/define:ZBROJENIE` dla Zbrojenia) |
| `index.html` | interfejs Zleceń SMT |
| `zbrojenie.html` | interfejs Zbrojenia JUKI |
| `panasonic.html` | interfejs Zbrojenia Panasonic (i Narzędzi Panasonic) |
| `sita.html` | interfejs grupy Sita (lista sit, import / eksport Excela z kolorami) |
| `pdf.mjs`, `pdf.worker.mjs` | PDF.js (Mozilla, licencja Apache 2.0) – podgląd PDF |
| `app.ico`, `zbrojenie.ico`, `logo.png` | ikony i logo |
| `ZBUDUJ_EXE.bat` | budowanie obu programów |
| `CZYTAJ_MNIE.txt` | instrukcja dla użytkowników |

## Dane (nie są w repozytorium)

Pliki z danymi firmy – `zlecenia-*.json`, `zbrojenie-*.json`, foldery `skrzynka`, `kopie`, `zbrojenie-stan` itd. – są wykluczone w `.gitignore` i **nie trafiają na GitHub**.

## Wersja

v1.15.10

`KONTEKST_DLA_AI.md` – opis całej aplikacji dla nowego czatu z AI.
