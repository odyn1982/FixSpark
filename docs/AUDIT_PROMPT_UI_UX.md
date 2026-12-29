# FixSpark — audyt UI/UX i ergonomii obsługi zgłoszeń

## 1. Cel i granice audytu

Przyjmij role Lead Product Designera, architekta informacji oraz specjalisty dostępności aplikacji Windows. Pracujesz dla osoby, która zgłasza błędy i pomysły do wielu projektów na GitHubie. Ustal, czy potrafi od razu wskazać wybrany program, odbiorców treści i następny krok.

| Filar | Waga |
|---|---:|
| I. Architektura informacji, organizacja funkcji i ergonomia (UX & IA) | 55% |
| II. Projekt wizualny, układ i spójność komponentów (UI Design) | 45% |

**Backend / Core Freeze.** Przyjmij, że aplikacja działa poprawnie. Nie audytuj architektury zaplecza, jakości C# poza widokiem, logiki biznesowej, bezpieczeństwa (AppSec, szyfrowania, walidacji sieciowych, archiwów), wydajności API, wielowątkowości, testów jednostkowych lub regresyjnych, kompilacji, CI/CD ani publikowania wydań. Nie proponuj refaktoryzacji logiki, zmian kolejki ani nowych funkcji poza ergonomią. Możesz zmienić grupowanie, kolejność, etykiety, widoczność i wygląd istniejących elementów w WPF/XAML.

Pracuj tylko do odczytu. Podaj analizowany commit. Porównaj `CZYTAJ.md` z aktualnymi oknami w `src/FixSpark/`. Korzystaj z fikcyjnych zgłoszeń, bez prawdziwych tokenów, publikowania, wysyłania plików lub otwierania zewnętrznych czatów. Oglądaj widoki na zrzutach lub w odizolowanym podglądzie. Wnioski wyłącznie z XAML oznacz „z definicji widoku”. Nie przypisuj im wyników obserwacji użytkowników.

## 2. Filar I — gdzie jest zgłoszenie i co mogę z nim zrobić?

### 2.1. Mapa funkcji i zakres akcji

- W `MainWindow.xaml` rozrysuj górny pasek, wybór programu, sortowanie, filtry, pole listy `IssueList`, separator `Splitter`, szczegóły i dolne polecenia. Wskaż, które dotyczą całej listy, zaznaczenia lub jednego zgłoszenia. Powtórz ocenę przy braku zaznaczenia, jednej pozycji i kilku pozycjach z różnych programów.
- Porównaj przyciski i menu kontekstowe `IssueListView` dla edycji, odpowiedzi, statusu i generowania promptu. Dla każdego powtórzenia oceń, czy daje użyteczny skrót. Wskaż jedno widoczne miejsce podstawowe i uzasadnij zachowanie skrótu lub usunięcie duplikatu z paska.
- W `ReportWindow.xaml` odróżnij dodanie pliku, usunięcie załącznika z listy, podgląd, zapis do pliku, anulowanie i wysłanie. Ułóż je według etapu pracy. Wskaż akcję główną, drugorzędne oraz działania, których skutki trudno cofnąć.
- W `SettingsWindow.xaml` rozdziel ustawienia aktywnego programu od wspólnych opcji. Oceń kolejność kart „Programy”, „Modele AI”, „Prompty AI”, „Kopie zapasowe” i „Ogólne”. Wskaż, które pola szczegółowe można odsłaniać dopiero po wyborze np. osobnego repozytorium na pliki.

### 2.2. Przejdź przez pracę autora i osoby porządkującej zgłoszenia

| Zadanie | Widoki i pytanie do rozstrzygnięcia |
|---|---|
| Pierwsze uruchomienie | `AddRepositoriesWindow.xaml` → lista. Czy początkujący widzi, gdzie zacząć, jak zaznaczyć kilka repozytoriów i jak wrócić po anulowaniu? |
| Zgłoszenie błędu | Ctrl+N → wybór programu i rodzaju → opis → Ctrl+V lub „Dodaj plik…” → „Pokaż, co wyślę”. Czy po wklejeniu widać właściwy załącznik i cel? |
| Podgląd publikacji | `PreviewWindow.xaml`. Porównaj wspólne i osobne miejsce na pliki. Czy widać, co przeczytają inni, bez polegania na podpowiedzi po najechaniu? |
| Przerwanie i powrót | Odróżnij szkic, lokalny ZIP, oczekiwanie offline, potrzebę zgody i potwierdzoną wysyłkę. Co oznaczają „Spróbuj teraz” oraz „Wyślij mimo to…” w danym stanie? |
| Porządkowanie listy | Filtr → zaznaczenie wielu wierszy → zmiana statusu → F5 → wyczyszczenie filtrów. Czy użytkownik wie, na ilu pozycjach pracuje i dlaczego wpis zniknął? |
| Edycja i odpowiedź | F2 → `EditIssueWindow.xaml` → komunikat o innej wersji tekstu. Porównaj z „Odpowiedz…”. Czy widać różnicę między zmianą opisu a dodaniem komentarza? |
| Pomoc AI | `AiPromptWindow.xaml`. Które wybory są codzienne? Czy „Kopiuj”, „Otwórz chat” i zapis modelu przy zgłoszeniu mają jednoznaczne skutki? |
| Powiadomienie i powrót | `NotificationWindow.xaml` → lista → szczegóły. Oceń orientację po powrocie z zasobnika oraz odrębność przywracania kopii w `RestoreWindow.xaml`. |

Dla każdej drogi zapisz cel, kroki, kliknięcia lub klawisze, zmiany okna, punkt zawahania i krótszy przebieg. Oddziel obserwację od szacunku. Zachowaj świadome potwierdzenia. Porównaj polskie określenia „program”, „repozytorium”, „zgłoszenie” i „plik” w formularzu, podglądzie, ostrzeżeniach i ustawieniach.

## 3. Filar II — czytelność listy i formularza

### 3.1. Hierarchia i wygląd

1. Oceń, czy po pierwszym spojrzeniu da się wskazać aktywny program, zaznaczone zgłoszenie, jego status i kolejną akcję. Oznacz własny osąd jako ocenę ekspercką.
2. W `MainWindow.xaml` ustal, ile miejsca zabierają filtry, powiadomienia i szczegóły. Zaproponuj kolejność, minimalne szerokości i priorytet ukrywania kolumn. Pokaż, gdzie odczytać pełny długi tytuł bez przewijania całej listy w poziomie.
3. W `Theme.xaml` sprawdź `StatusPill`, `KindPill`, `NewBrush`, `NewTextBrush`, `PrimaryButton` i `FocusFrame`. Oceń „Nowe” na wierszu zwykłym i zaznaczonym. Porównaj stan spoczynku, najechania, naciśnięcia, fokusu i wyłączenia. Czy plakietki wyglądają jak polecenia?
4. Porównaj marginesy, rytm wierszy, stopnie pisma, ikony, obramowania i kolory semantyczne w formularzu, podglądzie oraz ustawieniach. Zbadaj wszystkie dostępne motywy, jasny i ciemny tylko wtedy, gdy są obsługiwane.

### 3.2. Stany i obsługa bez myszy

- Oceń pustą listę, brak wyników po filtrze, odświeżanie, postęp wysyłki, tryb offline, błąd, oczekiwanie na zgodę oraz sukces. Wskaż, gdzie widoczna jest reakcja na polecenie i czy użytkownik wie, co zrobić dalej.
- Przy 1366×768 i 1920×1080 oraz DPI 100%, 125%, 150% i 200% sprawdź stopkę formularza, długie nazwy repozytoriów, miniatury i podział listy ze szczegółami. Uwzględnij zwężanie okien do ich aktualnych minimów.
- Przejdź drogi z sekcji 2.2 przez Tab i Shift+Tab. Oceń Ctrl+N, Ctrl+V, F2, F5, dostęp do menu kontekstowego, powrót fokusu z podglądu, kontrast, nazwy dostępności i komunikaty `LiveRegion`. Zwróć uwagę na informacje widoczne tylko po najechaniu.

## 4. Obowiązkowe projekty zmian

Dla głównej listy ze szczegółami, formularza zgłoszenia z podglądem i ustawień programu pokaż co najmniej dwa warianty.

- **Wariant zachowawczy** porządkuje istniejące paski, przyciski, szerokości kolumn i komunikaty.
- **Wariant docelowy** grupuje działania według zakresu zaznaczenia i etapu przygotowania zgłoszenia. Zachowuje dostęp do obecnych poleceń.

Dla każdego widoku przygotuj graficzne lub precyzyjne tekstowe makiety **przed → po** dla obu wariantów. Nanieś kolejność przycisków, rozmiary paneli, położenie ostrzeżenia, obszar przewijania i drogę fokusu. Porównaj oba projekty według liczby kroków, widoczności celu, możliwości pomyłki i nakładu. Uzasadnij wybór.

Dołącz mapę „akcja → dzisiejsze miejsce → proponowane miejsce → powód”, tabelę krótszych polskich etykiet i komunikatów „przed → po” oraz gotowe fragmenty XAML dla wskazanych okien i `Theme.xaml`. Zachowaj aktualne polecenia i powiązania, m.in. `PreviewCommand` i `SendCommand`.

## 5. Raport i karta ocen

Pisz po polsku. Zacznij od najważniejszego utrudnienia i rzeczy wartych zachowania. Podaj obejrzane widoki, warunki obserwacji i ograniczenia. Dołącz przebiegi z sekcji 2.2 i projekty z sekcji 4.

| Filar | Oceniane kryteria, każde od 1 do 10 | Waga |
|---|---|---:|
| I | Orientacja w programach i filtrach, zakres zaznaczenia, droga od szkicu do wysłania, nazwy i zgody | 55% |
| II | Hierarchia listy i formularza, styl komponentów, stany, DPI i dostępność klawiaturowa | 45% |

Podaj wynik i dowód dla każdego kryterium. Wynik filaru to średnia jego ocen. **Ocena końcowa = 0,55 × I + 0,45 × II**. Zaokrąglij dopiero wynik końcowy do jednego miejsca. Przy braku podstaw do oceny oznacz lukę i pomiń ocenę łączną.

Podziel uwagi według skutków dla użytkownika.

- **Krytyczne** — interfejs uniemożliwia ukończenie zadania lub sprzyja omyłkowej publikacji w innym miejscu.
- **Ważne** — np. gubienie zaznaczenia, niejasny stan kolejki lub myląca etykieta.
- **Usprawnienia** — lokalne poprawki rytmu, tekstów i spójności.

Nadaj identyfikatory `IA-001`, `UX-001` lub `UI-001`. Każda uwaga zawiera skutek, scenariusz, ekran, plik z numerem wiersza, kontrolkę lub styl, dowód, gotową poprawkę, nakład S/M/L i widoczny warunek odbioru. Oddziel hipotezy od potwierdzonych obserwacji.

## 6. Kolejność wdrożenia i werdykt

1. Ujednolicenie nazw i kolejności działań w formularzu.
2. Lista, szczegóły, zaznaczenie i powrót do szkicu.
3. Podgląd, ustawienia programów, modele i nawigacja między oknami.
4. Motyw, plakietki, DPI, fokus i dostępność.

Przypisz do etapów identyfikatory uwag i oczekiwane korzyści. Czy autor wie, gdzie trafi opis i każdy plik? Czy rozpoznaje zgłoszenie czekające na jego decyzję? Czy przy zbiorczej zmianie widzi zakres działania? Wskaż trzy zmiany, które najbardziej ułatwią codzienną obsługę.
