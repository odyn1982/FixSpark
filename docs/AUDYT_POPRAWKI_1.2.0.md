# FixSpark 1.2.0 • naprawy i powtórzenie audytu

2 stycznia 2027 · [badana wersja 1.1.1](https://github.com/odyn1982/FixSpark/commit/b2eeb9fa8a9d41a6457f420fcfca960449de5acf) · [instrukcja](AUDIT_PROMPT_NO_UI.md) · [pełny raport przed zmianami](audyt-1.1.1/Audyt-FixSpark.md) · [informacje o wydaniu](WYDANIE_1.2.0.md)

## Decyzja

Zakres obejmuje wszystkie 18 pozycji historycznego raportu. Wygląd XAML, HTML i CSS zachowano. Zmieniło się działanie istniejących poleceń, pytań i komunikatów. Wydanie wymaga pełnej zielonej serii w GitHub Actions, weryfikacji programu Windows oraz ponownego zbudowania i przetestowania źródeł z ZIP. Na stanowisku lokalnym brak prawa do tworzenia dowiązań uniemożliwił dokończenie trzech prób.

**Weryfikacja na niezależnym Windows zakończyła się powodzeniem.** [GitHub Actions dla commitu 5d92e00](https://github.com/odyn1982/FixSpark/actions/runs/53236581864/job/164861897767) na SDK 10.0.405 potwierdził 1359 zaliczonych testów z 1359, w tym trzy próby dowiązań. Brak pominięć, błędów i ostrzeżeń kompilacji. Czas testów wyniósł 4 min 12 s. W tym samym zadaniu przeszła kontrola retencji i pojedynczego EXE dla Windows x64. Wniosek po tych kontrolach jest pozytywny dla publikacji po przejściu sprawdzania archiwum.

**Dla osoby aktualizującej program** zalecana jest kopia danych. Po aktualizacji sprawdź odbiorców starszych zgłoszeń. Gdy stan poprzedniej publikacji jest nieznany, aplikacja szuka znacznika. Ręczne „Wyślij mimo to” może utworzyć duplikat. Przy współdzielonej edycji wybierz propozycję w komentarzu, jeżeli nie możesz dopuścić do nadpisania cudzej zmiany.

## Co się zmieniło

| ID | Zmiana | Wynik kontroli |
|---|---|---|
| TECH-001 | Usunięto zbędną bezpośrednią zależność ProtectedData z projektu i centralnej konfiguracji oraz poprawiono listę licencji. Pozostało TreatWarningsAsErrors. | Build Release bez NU1510. Próba DPAPI na syntetycznych danych w kontekście bieżącego procesu wróciła do tej samej wartości, zapis nie zawierał jawnego tekstu. |
| TECH-002 | ReportSender uzgadnia wynik przez GET z rosnącą przerwą w tle. Po niepewnym POST wymaga zgody dla konkretnej próby. Przed ponowieniem ponownie sprawdza ten sam cel. Zapisuje identyfikator komentarza przed POST. Po odtworzeniu kopii bez potwierdzenia też pyta. | 59, 60, 61 i 301 s, restart, opóźniona widoczność Issue i komentarzy, wcześniejsza wersja, odtworzenie i ostatni GET. Bez decyzji najwyżej jedna próba POST po utracie odpowiedzi. |
| TECH-003 | Kontrola tożsamości i widoczności przy każdym PUT, po przygotowaniu gałęzi i przed ponowieniem po konflikcie. Ponowna ocena przed POST po wyszukaniu typu i po 422. Wersja publiczna pomija nazwę komputera. | TURN zatrzymał drugi plik. TYPE nie opublikował treści. Testy 409 i 422 zatrzymały kolejne zapisy po zmianie widoczności. |
| TECH-004 | Redakcja nazw przed ustaleniem unikalności, ścieżek, pól, etykiet, odpowiedzi i kopii na dysku. Formularz odmawia wysłania podejrzanej klasyfikacji. | REDACT nie znalazł kontrolnego tokenu w szkicu, podglądzie, PUT, URL ani etykietach. Po korekcie obszaru wysyłka działa. Pliki użytkownika pozostają niezmienione. |
| TECH-005 | SHA-256 i długość wiążą wysyłane bajty z lokalnym plikiem. Po 422 następuje odczyt surowej treści z właściwej gałęzi z limitem i porównanie bajtów. Wynik Sent przechowuje skrót. | Rozbieżność lokalna i zdalna zatrzymują tworzenie Issue. Zgodny plik po utracie odpowiedzi jest wykorzystany ponownie. |
| TECH-006 | Szkic korzysta ze słabych kluczy źródeł załączników. | Po usunięciu pliku i GC bufor przestał być osiągalny przy nadal żywej kolejce. |
| TECH-007 | Wspólna reguła ostatniej samodzielnej linii dla wpisów, odpowiedzi i powiadomień. Niejednoznaczność w wielu wynikach zatrzymuje uzgadnianie. | Cytat nie zastąpił #1. Dwie zgodne końcówki pozostawiły wpis w kolejce. |
| TECH-008 | Po wejściu do sekcji wysyłki następuje odczyt konkretnego rekordu. Ograniczono pamięć ostatnich wyników i dostępu użytego przy niepewnej próbie. | 100 odmów wymagało 200 odczytów wyboru zamiast 10 100. OFF zakończył się jednym Issue. |
| TECH-009 | Retencja dotyczy tylko starszych wydań próbnych. Wszystkie stabilne są zachowane. Klasa i plan są ponownie weryfikowane przed usunięciem. | Izolowany [test planu](../tests/cleanup_plan.py) dla 0–8 wersji próbnych, stabilnej bez aktywów, szkicu, promocji i historii uruchomień. Nie uruchamiano kasowania. |
| TECH-010 | Dla co najmniej 10 zgłoszeń budowanie promptu działa poza wątkiem okna. Anulowanie chroni edycje ręczne i zamknięcie. Kopiowanie czeka na bieżący wynik. | 200 zgłoszeń, 1 280 288 znaków. W 100/100 prób po trzech zmianach schowek odpowiadał ostatniej. P95 synchronicznej obsługi zmian 0,06 ms. Pomiar modelu pomija renderowanie tekstu w WPF. |
| PROD-001 | Plan zapisuje profil, nazwy, znane ID, gałąź i pliki bez tokenów. Offline ID są wiązane po pierwszym odczycie. Zmiana celu wymaga potwierdzenia, unieważnia zgody i stare powiązania plików. Starsze rekordy bez planu wymagają decyzji. | ROUTE wykazał 0 POST po zmianie odbiorcy. Dodatkowe próby objęły zmianę samych plików, odtworzony profil, zmianę ID po PUT i nieaktualne potwierdzenie. |
| PROD-002 | Plan oznacza kopie automatyczne. Formularz, podgląd i osobne pytanie wskazują pełną treść oraz publiczne repozytorium. Dotychczasowa zgoda na pliki nie wystarcza. | Granice opisu 28 000/28 001, danych 8 000/8 001 i linków 4 000/4 001. Odmowa zatrzymała zapis, dwie zgody pozwoliły opublikować jedną kopię. |
| PROD-003 | Zgoda na edycję dotyczy jednego zapisu. Po konflikcie jest zerowana. | EDIT-public po odmowie 403 dla V1 druga wersja wymagała nowego potwierdzenia. Odmowa nie wysłała V2. |
| PROD-004 | Widoczność jest sprawdzana przed ostatnim odczytem źródła. Pozostaje minimalny PATCH z konfliktami i lokalną kopią podstawy oraz intencji. Można wysłać samą propozycję w komentarzu. | Po zmianie przy odczycie widoczności zachowano V3, third.txt i komentarze. Propozycja V4 nie wysłała PATCH. Ograniczenie bezpośredniego zapisu opisano poniżej. |
| PROD-005 | Tylko sprawdzone rekordy znikają z listy. Po wyczerpaniu limitu pozostałe są przechowywane, kursor kieruje do kolejnych numerów. | Dziesięć usuniętych nie wymazało istniejącego #1. Zachowano próby zbieżności dla faktycznych usunięć. |
| PROD-006 | Porównanie typu i etykiet odpowiedzi z żądaniem. Po 422 możliwy jest wynik częściowy z numerem, linkiem i opisem brakujących oznaczeń. | H422 utworzył jedno Issue i pokazał ostrzeżenie. Kolejka nie wysyła ponownie utworzonego wpisu. Uzupełnienie oznaczeń odbywa się w istniejącym Issue. |
| UI-FUNC-001 | Przy niezapisanych zmianach lub pracy w tle okno wstrzymuje zakończenie sesji i zleca zapis. Niepełna kopia nie zamyka szkicu. Usuwanie przyjętych danych wejściowych następuje po zapisaniu. | 0, 100, 999 ms. Symulacja WPF anulowała zamknięcie i zapisała LAST mimo wstrzymanego timera. Blokada pliku zachowała okno i starszy szkic do ponowienia. |
| UI-FUNC-002 | Brak jednoznacznego programu przy wczytaniu nowych danych zeruje wybór i wymaga decyzji. | Poprzedni odbiorca nie dostał zgłoszenia. Sam komunikat o nieznanym programie bez nowych danych nie zastępuje otwartego zgłoszenia. |

## Kontrole i materiał dowodowy

- Windows x64, SDK 10.0.405, zależności z lokalnego źródła NuGet. Bez wyjątku dla NU1510. Kontrola dostępności nowszych pakietów i internetowego audytu NuGet nie była elementem tej lokalnej próby.
- `dotnet build FixSpark.sln -c Release` dało 0 ostrzeżeń i 0 błędów. `dotnet test FixSpark.sln -c Release --no-build` dało 1356 zaliczonych z 1359, 0 pominiętych. [Wyniki lokalne](audyt-1.2.0/windows-local.tsv) obejmują 34/34 [regresje](../tests/FixSpark.Tests/AuditRegressionTests.cs). Trzy wyjątki systemowe wystąpiły przy tworzeniu dowiązań w StartArgumentsTests. Pozostawiono pełne asercje.
- [Próby Core](audyt-1.2.0/postlab.txt) obejmują 28 przerwań dla wspólnego repozytorium i 30 dla osobnych repozytoriów. We wszystkich 58 przypadkach po wznowieniu uzyskano jedno Issue i trzy pliki. Przy niejednoznacznym przerwaniu przed POST test potwierdza ponowienie dopiero po ustaleniu w atrapie, że serwer nie ma żadnego wpisu. Zestaw xUnit zawiera dodatkowo 200 przebiegów z losowanymi awariami.
- Po 60 cyklach odświeżania ponownie wykorzystano 3000/3000 wierszy. Żaden z 1200 obserwowanych starych obiektów nie pozostał żywy. Pamięć sterty po tej serii wynosiła 34,03 MiB. Przetestowano plik 25 MiB, eksport i odtworzenie szkicu dla błędu i pomysłu, brak sieci, błędy 403/409/422/429/500 oraz współbieżne próby wysłania.
- [WPF](audyt-1.2.0/wpf12.txt) sprawdzono na ukrytych oknach z atrapami GitHub i schowka. Wykonano m.in. wybór, polecenia F2, F5 i Ctrl+N, podgląd, zasobnik i powrót, ustawienia, kopię i symulację SessionEnding. Nie wylogowywano rzeczywistego użytkownika. Nie wysłano testowych Issues, komentarzy ani załączników do GitHuba.
- Lokalna publikacja `win-x64` dała pojedynczy EXE, 62 800 460 bajtów, FileVersion 1.2.0.0. Zweryfikowano MZ, PE32+, AMD64 i podsystem GUI. SHA-256 lokalnej kompilacji wynosi `ffe26d3d9d46167992544cd4e4498560395e631ece8c9e590c59314a48a8ca12`. Wydanie powstaje osobno z zatwierdzonego kodu. Jego archiwum sprawdzaj względem dołączonego SHA256SUMS.txt.

### Powtórzenie

W katalogu głównym na Windows z .NET 10 i prawem tworzenia dowiązań uruchom poniższe polecenia. Ostatnie uruchamia ukryte okna WPF na danych syntetycznych.

```powershell
dotnet build FixSpark.sln -c Release
dotnet test FixSpark.sln -c Release --no-build
python tests/cleanup_plan.py
dotnet publish src/FixSpark -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -o wydanie/exe
dotnet run --project docs/audyt-1.2.0/Lab.csproj -c Release -- Cuts QueueCases Scope Flow ListCases More Bench Prompt
dotnet run --project docs/audyt-1.2.0/Lab.csproj -c Release -- Windows
```

## Granice gwarancji

Odczyt widoczności i zapis to dwa osobne żądania. Serwer może zmienić stan również w tej przerwie. [Ograniczenia warunkowych zapisów GitHub REST](https://docs.github.com/en/rest/using-the-rest-api/best-practices-for-using-the-rest-api#use-conditional-requests) pozostają istotne przy PATCH. W historycznej próbie zmiana była wprowadzana bezpośrednio wewnątrz obsługi PATCH. W ponownej próbie zmiana następuje przy ostatniej kontroli widoczności. Nie stanowi to dowodu atomowości. Bezpieczna wobec nadpisania opcja dodaje wyłącznie komentarz.

Znacznik pomaga w uzgodnieniu, ale może zostać skopiowany albo usunięty. Wpisywanie zgody na ponowienie wymaga wcześniejszego sprawdzenia serwera. Redakcja chroni rozpoznane wzorce. Nie obejmuje analizy zdjęć ani treści dowolnych plików. Wycofanie zgody lub zmiana celu nie usuwa już opublikowanych plików. Szkic odpowiedzi nie jest utrwalany, na dysku pozostaje identyfikator niepewnej próby.
