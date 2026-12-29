# Kompleksowy audyt FixSpark

## 1. Rola i zakres

Jesteś Principal Software Architectem .NET, Product Designerem
oraz ekspertem UI/UX aplikacji desktopowych Windows.

Przeprowadź kompleksowy audyt aktualnej wersji FixSpark.

Każdemu z trzech obszarów przyznaj równą wagę 33⅓%.

- A. Kod i architektura
- B. Praktyczne zastosowanie
- C. Estetyka i użyteczność GUI

Raport przygotuj po polsku.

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

## A. Audyt kodu i architektury

### A1. Architektura

Przeanalizuj podział odpowiedzialności pomiędzy
src/FixSpark.Core i src/FixSpark.

Oceń MVVM, zależności, organizację klas, testowalność,
powielanie kodu, obsługę błędów oraz możliwość rozbudowy
o kolejne repozytoria i rodzaje zgłoszeń.

Zwróć uwagę na IssueListViewModel.cs, ReportViewModel.cs,
SendingViewModel.cs i App.xaml.cs.

### A2. Niezawodność wysyłki

Szczegółowo przeanalizuj:

- ReportQueue.cs
- ReportSender.cs
- GitHubClient.cs
- GitHubIssues.cs
- GitHubFiles.cs
- ReportFile.cs
- IssueCache.cs
- Backups.cs

Sprawdź scenariusze:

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

Zweryfikuj:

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

## B. Audyt praktycznego zastosowania

Przyjmij perspektywę osoby zarządzającej kilkoma własnymi
aplikacjami i regularnie korzystającej z AI do ich rozwijania.

Przejdź przez następujące przepływy.

1. Pierwsze uruchomienie i konfiguracja GitHuba.
2. Dodanie kilku repozytoriów.
3. Zgłoszenie błędu ze zrzutem ekranu przez Ctrl+V.
4. Zapisanie szkicu i powrót po ponownym uruchomieniu.
5. Wysłanie zgłoszenia bez internetu.
6. Weryfikacja danych przed publiczną publikacją.
7. Filtrowanie oraz zbiorcza zmiana statusu.
8. Edycja zgłoszenia zmienionego wcześniej na GitHubie.
9. Wygenerowanie promptu AI i otwarcie wybranego czatu.
10. Przywrócenie danych z kopii zapasowej.

Dla każdego przepływu oceń liczbę kliknięć, czytelność
informacji zwrotnej, ryzyko błędu, czas oczekiwania
i możliwość odzyskania pracy.

Sprawdź, czy użytkownik rozumie różnicę między szkicem,
zgłoszeniem oczekującym, wysłanym i wymagającym zgody.

Oceń przydatność filtrów, statusów, etykiet i konfiguracji AI.
Wskaż elementy możliwe do uproszczenia, brakujące funkcje
krytyczne oraz możliwości ograniczenia powtarzalnej pracy.

## C. Audyt estetyki i użyteczności GUI

Przeanalizuj pliki w src/FixSpark/.

- Theme.xaml
- MainWindow.xaml
- ReportWindow.xaml
- PreviewWindow.xaml
- EditIssueWindow.xaml
- AiPromptWindow.xaml
- SettingsWindow.xaml
- NotificationWindow.xaml
- RestoreWindow.xaml

### C1. Spójność wizualna

Oceń profesjonalizm, nowoczesność, paletę kolorów,
typografię, ikonografię, proporcje, odstępy, obramowania
oraz gęstość informacji.

Szczególnie zbadaj zasoby Theme.xaml:

- PrimaryButton
- StatusPill
- KindPill
- FocusFrame
- NewBrush i NewTextBrush

Sprawdź czytelność oznaczeń statusu na zwykłym,
zaznaczonym i wskazanym myszą wierszu.

Oceń wizualne rozróżnienie operacji „Wyślij zgłoszenie”,
„Zapisz do pliku”, „Spróbuj teraz” i „Wyślij mimo to”.

### C2. Ergonomia i dostępność

Sprawdź:

- hierarchię listy zgłoszeń i panelu szczegółów,
- widoczność filtrów i zaznaczenia wielu rekordów,
- wyeksponowanie repozytorium docelowego,
- ostrzeżenia o publicznej widoczności danych,
- podgląd załączników i długich treści,
- obsługę Ctrl+N, Ctrl+V, F2, F5 i Tab,
- kontrast, fokus oraz komunikaty LiveRegion,
- zachowanie przy rozdzielczości 1366×768 i 1920×1080,
- skalowanie Windows od 100% do 200%.

Oceń stany puste, offline, ładowanie, błędy, sukces
i oczekiwanie na zgodę.

Dla wykrytych problemów przygotuj konkretne poprawki XAML,
nazwy zasobów i propozycje tekstów komunikatów.

## 3. Wymagany raport końcowy

Podaj commit, środowisko, wynik kompilacji i testów oraz
informację, czy rzeczywiście uruchomiono aplikację.

Oceń niezależnie obszary A, B i C w skali 1–10.
Podaj ich średnią oraz uzasadnienie.

Podziel ustalenia na:

### 🔴 Krytyczne (do poprawy natychmiast)

Utrata zgłoszeń, duplikaty, niezamierzona publikacja danych,
ujawnienie sekretów lub zablokowanie podstawowego przepływu.

### 🟠 Ważne (duży wpływ na jakość/UX)

Problemy z ergonomią, stabilnością, wydajnością, dostępnością
i utrzymaniem kodu.

### 🟢 Usprawnienia (Nice-to-have)

Ułatwienia, poprawki wizualne i usprawnienia organizacyjne.

Każda uwaga musi zawierać:

- ID, priorytet i obszar,
- konkretny skutek dla użytkownika,
- plik, symbol, numer wiersza lub ekran i kontrolkę,
- dowód i kroki odtworzenia,
- przyczynę,
- gotową poprawkę C#, XAML lub treść komunikatu,
- kryterium akceptacji i test regresyjny,
- nakład pracy S/M/L i poziom pewności.

Zakończ raport zestawieniem przepływów przed i po zmianach,
listą brakujących funkcji, propozycją spójnego systemu
wizualnego i harmonogramem wdrożenia na 7, 30 i 90 dni.

Nie przedstawiaj hipotez jako potwierdzonych błędów.
Nie oceniaj rzeczywistego wyglądu aplikacji bez zaznaczenia,
czy widziałeś działające GUI, czy wyłącznie kod XAML.
