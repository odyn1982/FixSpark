# Powtórzenie audytu FixSpark

Raport dotyczy `b2eeb9fa8a9d41a6457f420fcfca960449de5acf`. Podczas audytu gałąź main przesunęła się z `d0e2207589b97ecbe82b611bcb1735aeee4b8360`. Zmienił się tylko plik `.github/workflows/weekly-cleanup.yml`. Oba drzewa mają te same identyfikatory katalogów.

| Katalog | Drzewo Git |
|---|---|
| src | 1646e2fce64db41dc1cac05e13ba9705db00033d |
| tests | 34c3b7fd0d855e27a2ab8e8a68bd783b35d18d9e |
| docs | dd011f4e91044e93304f84bbbdd8f58d12fd4ba2 |

Blob instrukcji audytu to `c1637cdcd7cfbcc81667e53b3cb31c1148ea755a`. Wymagane są Windows z WPF, SDK 10.0.405, zależności NuGet z projektu i Python 3 do próby planu. Kopia źródeł i programy pomiarowe powinny być rozdzielone. Repozytorium i pliki binarne nie są częścią pakietu.

## Rozmieszczenie

Rozpakować pakiet i otworzyć PowerShell w katalogu Dowody. W podkatalogu source umieścić osobną kopię źródeł w wymaganej wersji. Programy lab i reg domyślnie odwołują się do ../source względem swoich plików projektów. W środowisku testowym użyto lokalnego źródła pakietów, własnego NUGET_PACKAGES i NuGetAudit=false dla pracy offline. Nie ma potrzeby wyłączania audytu NuGet przy dostępie do sieci. Podczas prób nie przekazywać żadnych rzeczywistych tokenów.

```powershell
git clone --branch main --single-branch https://github.com/odyn1982/FixSpark.git source
git -C source checkout --detach b2eeb9fa8a9d41a6457f420fcfca960449de5acf
Set-Location source
git rev-parse HEAD
dotnet build FixSpark.sln
dotnet test FixSpark.sln
dotnet build FixSpark.sln -p:WarningsNotAsErrors=NU1510
dotnet test FixSpark.sln -p:WarningsNotAsErrors=NU1510
$probe = (Resolve-Path ../probe.targets).Path
dotnet build FixSpark.sln "-p:CustomAfterMicrosoftCommonTargets=$probe"
python ../plan.py
Set-Location ..
dotnet test reg/Regression.csproj
dotnet build lab/Lab.csproj -p:WarningsNotAsErrors=NU1510
$dll = 'lab/bin/Debug/net10.0-windows/FixSpark.Tests.dll'
dotnet $dll Scope Flow ListCases QueueCases Cuts More Memory
dotnet $dll Bench
dotnet $dll Windows
```

`probe.targets` to próba usunięcia referencji tylko w pamięci MSBuild. `plan.py` dotyczy wskazanego SHA i czyta wyłącznie wiersze czystej funkcji planowania. Przy zmianie workflow należy sprawdzić treść i zakres tych wierszy przed powtórzeniem. Nie uruchamia żadnych wywołań GitHub. Próba WPF tworzy niewidoczne okna procesu testowego w osobnym środowisku, korzysta z kontrolowanego schowka oraz przekazuje wyłącznie sztuczną wartość do DPAPI. Używa rzeczywistego dispatchera, bez startu właściwego App. W scenariuszu symulowanego końca sesji wywołuje bieżącą metodę, która nie odczytuje argumentów. Po zmianie implementacji trzeba przekazać prawidłowe argumenty i sprawdzić e.Cancel. Nie powoduje wylogowania.

## Jak odczytać wyniki

- `xUnit.tsv` zawiera wyniki jednostkowe bez parametrów wejściowych i ścieżek lokalnych. Seria repo to pierwszy commit. latest i last to dwa pełne przebiegi nowszego commitu. links to powtórka 3 testów dowiązań na pierwszej kopii. ai1–ai3 dotyczą pojedynczego testu 200 zgłoszeń na nowym HEAD. Kolejność w tabeli jest alfabetyczna. Wiersze tej samej teorii odpowiadają różnym zestawom danych.
- `Regresje.tsv` obejmuje red dla starszej kopii i red2 dla nowszej. To niezależne testy wymagań. Przed poprawkami oczekiwane jest 15 niepowodzeń na 16 przypadków. Wymagają także zachowania testów pozytywnych. Kod testów w reg można włączyć do istniejącego projektu testowego po uzgodnieniu poprawek. Projekty dołączają Desk, FakeGitHub, TestData i UiThread z oryginalnego drzewa i korzystają z nazwy zestawu dopuszczonej przez InternalsVisibleTo. Nie kopiować plików binarnych między projektami.
- `final.txt` to próby Core z nowego commitu. D oznacza manifest szkicu, Q manifesty i pliki kolejki, C pliki cache. Cztery wartości po C oznaczają liczbę Sent, Uncertain, NeedsConsent i IsRestored. HTTP liczy wszystkie żądania, PUT dotyczy Contents, POST dotyczy tworzenia Issue. Prawa strona po ukośniku podaje stan atrapy, w tym wstępnie założone wpisy. W CUT-A i CUT-S znak minus oznacza przed obsługą, plus po wykonaniu przed odbiorem odpowiedzi. Każdy punkt zaczyna od niezależnego zestawu. Wartości `OK=True` odnoszą się do oczekiwanych liczników i identyfikatora, nie zastępują porównania bajtów. Przy innych seriach oceniać wydrukowane wartości, sam kod wyjścia programu pomiarowego nie jest testem regresji.
- `long.txt` i `windows2.txt` to pomiary i próby WPF na identycznym drzewie src pierwszej wersji. W długiej próbie miarą są pary filtrowania. Wiersze REFRESH podają czas pojedynczego odświeżenia wraz z oczekiwaniem na cache. `Mapa-WPF.md` opisuje kontrolki i szczegóły metod. Liczba przycisków z Command w logu WPF nie mierzy jakości wiązań. Część przycisków używa zdarzenia Click, IsCancel lub mechanizmów szablonu.
- `build.txt` zawiera zredagowane wyciągi konsoli z nowego commitu. `serie.txt` zestawia wyniki, a `retencja.txt` zawiera wynik scenariusza czterech wydań w pamięci.

Zarówno testy jak i ręczne próby diagnostyczne stosują dane testowe. Żądania publikacji nie wychodzą poza HttpMessageHandler. Czas, pamięć i liczba niezależnych od wysyłki GET mogą zmienić się z obciążeniem komputera i kolejnością pracy w tle.
