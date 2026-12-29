# FixSpark — audyt techniczny i funkcjonalny (UI Freeze)

## 1. Rola i zakres

Jesteś Principal Software Architectem .NET i specjalistą
niezawodności aplikacji Windows. Sprawdź, czy FixSpark zachowuje
treść zgłoszeń i załączników oraz dostarcza je do właściwego
repozytorium dokładnie w zakresie zatwierdzonym przez użytkownika.

| Obszar | Waga |
|---|---:|
| A. Kod, architektura, bezpieczeństwo, stabilność, wydajność i testy | 60% |
| B. Poprawność działania funkcji, w tym zgodność prezentowanego stanu | 40% |

### 1.1. Zasady audytu — UI Freeze

**Interfejs jest zamrożony.** Nie oceniaj estetyki, nowoczesności,
kolorystyki, typografii, ikon, odstępów, układu ekranu, motywów,
DPI ani zgodności z wytycznymi projektowymi (Fluent Design, WCAG).
Nie przygotowuj makiet, wariantów przebudowy widoków ani propozycji
zmian wizualnych w XAML, CSS lub HTML. Nie oceniaj stylu językowego.

Zgłaszaj wyłącznie funkcjonalne defekty interfejsu. Wymagaj dowodu,
że akcja nie działa, powoduje wyjątek, awarię lub blokadę, wykonuje
się na niewłaściwych danych, pokazuje nieprawdziwy stan albo grozi
utratą danych. Brak ostrzeżenia lub komunikatu zgłoś, jeśli skutkuje
takim ryzykiem lub uniemożliwia rozpoznanie błędu i odzyskanie pracy.

Prowadź audyt tylko do odczytu. Propozycje zmian i testów zamieść
w raporcie. Pracuj w izolacji na danych testowych. Nie ujawniaj
sekretów ani danych prywatnych. Pisz po polsku.

## 2. Kontekst aplikacji

FixSpark umożliwia zgłaszanie błędów i pomysłów do GitHub
Issues oraz zarządzanie zgłoszeniami z wielu repozytoriów.

Obejmuje formularze, załączniki, kolejkę offline, szkice,
edycję zgłoszeń, komentarze, powiadomienia, kopie zapasowe,
aktualizacje i generowanie promptów dla zewnętrznych modeli AI.

Stack obejmuje .NET 10, C# 14, WPF, CommunityToolkit.Mvvm,
GitHub API, JSON, DPAPI oraz xUnit.

Przeczytaj CZYTAJ.md, Directory.Build.props,
Directory.Packages.props i projekty rozwiązania FixSpark.sln.

Ustal aktualny commit i wykonaj dostępne testy.

```bash
dotnet build FixSpark.sln
dotnet test FixSpark.sln
```

Pracuj na fikcyjnych danych i atrapach GitHub API.
Nie publikuj zgłoszeń, komentarzy ani załączników.
Nie wykorzystuj prawdziwych tokenów i nie modyfikuj repozytorium.

## A. Audyt kodu i architektury (60%)

### A1. Architektura

Przeanalizuj podział odpowiedzialności pomiędzy
src/FixSpark.Core i src/FixSpark.

Oceń MVVM, zależności, organizację klas, testowalność,
powielanie kodu, obsługę błędów oraz możliwość rozbudowy
o kolejne repozytoria i rodzaje zgłoszeń.

Zwróć uwagę na IssueListViewModel.cs, ReportViewModel.cs,
SendingViewModel.cs i App.xaml.cs.

### A2. Niezawodność wysyłki

Szczegółowo przeanalizuj wymienione pliki.

- ReportQueue.cs
- ReportSender.cs
- GitHubClient.cs
- GitHubIssues.cs
- GitHubFiles.cs
- ReportFile.cs
- IssueCache.cs
- Backups.cs

Sprawdź następujące scenariusze.

- utrata internetu podczas wysyłania załączników,
- utworzenie Issue bez otrzymania odpowiedzi serwera,
- zamknięcie aplikacji podczas zapisu kolejki,
- przywrócenie kopii zawierającej wysłane już zgłoszenia,
- zmiana docelowego repozytorium,
- odpowiedzi HTTP 403, 429 i błędy serwera,
- równoczesna edycja zgłoszenia przez dwie osoby.

Oceń ryzyko duplikatów, utraty szkiców i niespójności
pomiędzy lokalnym stanem a GitHubem.

### A3. Prywatność i bezpieczeństwo

Przeanalizuj SecretRedactor.cs, ReportPreview.cs,
PublicPart.cs, DpapiSecretBox.cs, AttachmentIntake.cs,
StartArguments.cs i AiPrompt.cs.

Zweryfikuj sposób ochrony danych na każdym etapie zgłoszenia.

- ochronę tokenów GitHub,
- zgodność podglądu z rzeczywiście przekazywanymi danymi,
- zmianę repozytorium z prywatnego na publiczne,
- osobne repozytorium przeznaczone na załączniki,
- zakres świadomej zgody użytkownika,
- ochronę danych w logach, opisach i nazwach plików,
- oddzielenie treści zgłoszenia od instrukcji promptu AI,
- obsługę załączników i danych przekazywanych z innych programów.

### A4. Wydajność i testy

Oceń pracę z tysiącami zgłoszeń, dużymi załącznikami,
miniaturami obrazów, filtrowaniem, odświeżaniem oraz
wielogodzinnym działaniem w zasobniku systemowym.

Sprawdź zwalnianie pamięci, anulowanie operacji,
obsługę wyjątków i wykorzystanie wątku UI.

Przeanalizuj PublicConsentTests.cs, InterruptionTests.cs,
ReportSenderTests.cs, SecretRedactorTests.cs i XamlTests.cs.

Wskaż brakujące przypadki i przygotuj testy regresyjne.

W tests/FixSpark.Tests wykorzystaj FakeGitHub.cs. Po przerwaniach
porównaj liczbę wywołań z liczbą utworzonych zgłoszeń i plików.
Wskaż, które przypadki już pokrywają ReportQueueTests.cs,
DiskErrorTests.cs, ReplyTests.cs i OpenChatTests.cs.

Dla tej samej próbki porównaj czas filtrowania, liczbę żądań
i zużycie pamięci przed kilkoma cyklami odświeżenia i po nich.
Odróżnij utrzymywany bufor od stale rosnącej liczby obiektów.

## B. Poprawność działania funkcji (40%)

### B1. Cykl życia zgłoszenia i załączników

Wykonaj następujące scenariusze z atrapą serwera.

1. Skonfiguruj połączenie i dodaj kilka repozytoriów. Po ponownym
   otwarciu sprawdź przypisanie programów i docelowych repozytoriów.
2. Przygotuj błąd i pomysł. Dodaj plik oraz obraz przez Ctrl+V.
   Sprawdź zgodność treści, liczby i rozmiarów plików z podglądem.
3. Zamknij niedokończone zgłoszenie. Po restarcie porównaj szkic,
   załączniki oraz dane przekazane przez inny program. Zweryfikuj,
   że eksport do pliku nie wysyła niczego do GitHuba.
4. Zleć wysyłkę w trybie offline. Przywróć połączenie po częściowym przesłaniu
   plików i po utracie odpowiedzi na utworzenie Issue. Sprawdź,
   czy ponowienie nie tworzy duplikatu ani nie gubi załączników.
5. Oddziel miejsce zgłoszenia i miejsce plików. Zmień widoczność
   jednego z nich w atrapie między podglądem a wysłaniem. Sprawdź
   zgodność faktycznego zakresu publikacji z udzieloną zgodą.
6. Zmień filtry i zbiorczo ustaw status na liście kilku programów.
   Użyj dwóch repozytoriów z tym samym numerem Issue. Porównaj
   zmienione rekordy z zaznaczeniem i stanem po odświeżeniu.
7. Edytuj zgłoszenie zmienione wcześniej po stronie serwera.
   Zweryfikuj zachowanie cudzego opisu, załączników i komentarzy
   po rezygnacji oraz po potwierdzonej edycji. Sprawdź odpowiedź.
8. Wygeneruj prompt AI. Podstaw schowek i mechanizm otwierania
   adresu. Sprawdź model, treść, wybrany czat oraz opcjonalny zapis
   modelu. Żadne dane nie mogą trafić do prawdziwego dostawcy.
9. Przywróć testową kopię zawierającą zgłoszenie już wysłane.
   Sprawdź powiązanie z istniejącym Issue i brak drugiej publikacji.

### B2. Stan trwały po błędzie i wznowieniu

Dla każdego punktu przerwania zestaw zawartość katalogów
`dane/szkic`, `dane/kolejka` i `dane/zgloszenia` z dziennikiem
żądań FakeGitHub. Uwzględnij `QueuedReport.Sent`, `Uncertain`,
`NeedsConsent` i `IsRestored`. Rozróżnij odrzucenie żądania,
oczekiwanie na zgodę i nieznany wynik wysyłki. Sprawdź, czy
`KeepSendingAsync` i ręczne ponowienie nie obsługują tego samego
zgłoszenia równocześnie. Uwzględnij błąd zapisu lokalnego po
potwierdzeniu operacji przez atrapę.

### B3. Funkcjonalna weryfikacja prezentacji

Dla wszystkich istniejących okien, formularzy, filtrów i przycisków
lub ich odpowiedników sprawdź powiązania, komendy i zdarzenia od
wejścia do wyniku. Zweryfikuj odświeżanie, wyścigi, brak blokady
wątku UI i skutki anulowania długiej operacji. Po błędzie sprawdź,
czy komunikat wyjaśnia faktyczny wynik, a przed działaniem grożącym
utratą danych sprawdź ostrzeżenie i skutek rezygnacji. Porównaj stan
wyświetlany z niezależnym źródłem. Oznacz elementy nieobecne lub
niesprawdzone. Nie przypisuj im wyniku pozytywnego.

W `src/FixSpark/` prześledź `MainWindow.xaml`, `ReportWindow.xaml`,
`PreviewWindow.xaml`, `EditIssueWindow.xaml`, `AiPromptWindow.xaml`,
`SettingsWindow.xaml`, `NotificationWindow.xaml` i `RestoreWindow.xaml`.
Powiąż wybór w `IssueList`, F2, F5 i Ctrl+N z właściwym modelem.
Dla `PreviewCommand` i `SendCommand` sprawdź różnicę w skutkach.
Zweryfikuj stan kolejki po odświeżeniu, ponowieniu, zamknięciu
i powrocie z zasobnika. Sam wynik XamlTests.cs nie potwierdza
zachowania uruchomionego WPF.

## 3. Wymagany raport końcowy

### 3.1. Zakres i dowody

Podaj commit, system, wersję SDK .NET, wyniki kompilacji i testów
xUnit, zakres użycia FakeGitHub oraz dostępność WPF na Windows.
Załącz tabelę przejść szkic → kolejka → zgoda lub ponowienie →
potwierdzone Issue, z identyfikatorami fikcyjnych rekordów.

Dla każdego scenariusza z części B podaj dane wejściowe, oczekiwany
i rzeczywisty wynik, źródło potwierdzenia oraz status. Oddziel wyniki
wykonanych prób od analizy statycznej i hipotez. Nie wymyślaj wyników.
Udokumentuj również przypadki pominięte i przyczynę pominięcia.

### 3.2. Priorytety i identyfikatory

| Priorytet | Kryterium |
|---|---|
| 🔴 Krytyczne — do poprawy natychmiast | Utrata zgłoszenia, niezamierzona publikacja, wyciek sekretu lub duplikat Issue |
| 🟠 Ważne — duży wpływ na działanie | Błąd ponawiania, konflikt edycji, blokada pracy lub rozbieżność listy i repozytorium |
| 🟢 Usprawnienia | Uproszczenie kodu kolejki lub rozszerzenie diagnostyki bez zmiany zachowania |

Używaj TECH-001 dla problemów technicznych, PROD-001 dla błędów
funkcji oraz UI-FUNC-001 wyłącznie dla usterek działania interfejsu.
Numeruj kolejne wpisy w każdej grupie. Ten sam błąd opisz raz,
według źródła problemu. Przed przypisaniem najwyższego priorytetu
sprawdź, czy inna warstwa nie zapobiega wskazanemu skutkowi.

Każde ustalenie musi zawierać ID, priorytet, skutek, plik i numer
wiersza w badanym commicie, klasę lub funkcję, warunki odtworzenia,
dowód, poziom pewności i przyczynę. Dodaj gotową poprawkę w zakresie
audytu, test regresyjny, mierzalne kryterium odbioru i nakład S/M/L.

### 3.3. Karta ocen

| Obszar | Kryteria oceniane oddzielnie od 1 do 10 | Waga |
|---|---|---:|
| A | Architektura i MVVM, ochrona danych, odporność na awarie, zasoby, pokrycie testami | 60% |
| B | Zgodność treści i zgody, dostarczenie zgłoszenia, edycja i odtwarzanie, zgodność operacji WPF | 40% |

Każdą notę uzasadnij dowodem. Oblicz A i B jako średnie arytmetyczne
ocen kryteriów w obrębie danego obszaru. UI-FUNC wlicz tylko do B.

**Ocena końcowa = 0,60 × A + 0,40 × B.**

Zaokrąglij dopiero wynik końcowy do jednego miejsca po przecinku.
Gdy brak podstaw do przyznania oceny, wskaż lukę i pomiń wynik łączny.
Nie ukrywaj problemu krytycznego za wysoką średnią.

### 3.4. Plan poprawek i werdykt

1. Ochrona danych, utrwalanie szkicu i kontrola zgody.
2. Odzyskiwanie kolejki, rozstrzyganie wyniku wysyłki i edycja.
3. Współbieżność odświeżania, zużycie zasobów i testy regresyjne.

Powiąż etapy z ID ustaleń i warunkami odbioru. Odpowiedz na pytania
poniżej, wskazując dowody i pozostałe niewiadome.

- Czy utrata odpowiedzi po publikacji może utworzyć drugi wpis?
- Czy zmiana widoczności repozytorium zmienia zakres udzielonej zgody?
- Czy po restarcie lista i kolejka zgadzają się z faktycznym stanem Issue?
- Które potwierdzone usterki blokują użycie programu i jakie próby to rozstrzygną?
