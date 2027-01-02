# FixSpark

Mały program na Windows. Zgłaszasz w nim błędy i pomysły do wszystkich swoich programów, a zgłoszenia trafiają do Issues na GitHubie. Zgłoszenia możesz potem przeglądać, filtrować i zmieniać ich status.

Działa na Windows 10 (od wersji 1607) i Windows 11. Niczego nie trzeba instalować.

## Uruchomienie

1. Skopiuj `FixSpark.exe` w stałe miejsce, na przykład do `C:\Programy\FixSpark`. Nie uruchamiaj go wprost z archiwum zip.
2. Uruchom go dwoma kliknięciami.
3. Windows może ostrzec, że nie zna tego programu, bo plik nie jest podpisany. Jeśli masz go z pewnego źródła, wybierz „Więcej informacji”, a potem „Uruchom mimo to”.

Przy pierwszym uruchomieniu od razu otwiera się okno „Dodaj z GitHuba…”. Potrzebny jest w nim token.

## Pierwszy token krok po kroku

Token to klucz, którym FixSpark łączy się z Twoim kontem na GitHubie. Tworzysz go raz.

1. W oknie „Dodaj z GitHuba…” naciśnij „Utwórz token…”. W przeglądarce otworzy się strona GitHuba. Zaloguj się, jeśli o to poprosi.
   Gdyby strona się nie otworzyła, na GitHubie wejdź w Settings → Developer settings → Personal access tokens → Fine-grained tokens → Generate new token.
2. **Token name:** dowolna nazwa, na przykład FixSpark.
3. **Resource owner:** Twoje konto albo organizacja, do której należą repozytoria. Jeden token obejmuje jednego właściciela.
4. **Expiration:** jak długo token ma działać. Po tym czasie trzeba utworzyć nowy i wkleić go w Ustawieniach.
5. **Repository access:** wszystkie repozytoria (All repositories) albo tylko potrzebne (Only select repositories).
6. **Permissions → Repository permissions:**
   - Issues – Read and write,
   - Contents – Read and write, gdy zdjęcia i pliki mają iść do tego samego repozytorium.

   To repozytorium musi mieć choć jeden plik. W zupełnie pustym utwórz go na GitHubie, na przykład README.
7. Naciśnij „Generate token” i skopiuj token. GitHub pokazuje go tylko raz.
8. Wklej go w FixSparku. Lista repozytoriów pobierze się sama.

Repozytoria organizacji mogą się pojawić dopiero, gdy jej administrator zatwierdzi token na GitHubie.

**Ważne:** kto ma token z uprawnieniem Contents – Read and write, może zmienić kod w tym repozytorium. Na komputerach innych osób wybierz w Ustawieniach „W osobnym repozytorium”. Token do zgłoszeń ma wtedy tylko Issues, a drugi token tylko Contents i tylko w repozytorium na pliki.

Tokenu nie wysyłaj nikomu i nie wklejaj do zgłoszeń. Gdy ktoś go pozna, usuń go na GitHubie i utwórz nowy.

## Dodawanie programów

1. W oknie „Dodaj z GitHuba…” zaznacz repozytoria albo naciśnij „Zaznacz wszystkie”, a potem „Dodaj (N)”.
2. W Ustawieniach możesz zmienić nazwę programu, poprawić gotowe obszary (lista „Dotyczy”) i wpisać serwisy, plik programu i plik dziennika. To nie jest obowiązkowe.
3. Naciśnij „Zapisz”. Wcześniej nic się nie zapisuje.

Repozytorium, którego nie ma na liście, dodasz przyciskiem „Dodaj ręcznie”. Tak jest na przykład z repozytoriami organizacji, w których jesteś współpracownikiem z zewnątrz.

„Sprawdź połączenie” mówi, czy token widzi repozytorium. Czy może też zapisywać, pokaże dopiero pierwsze zgłoszenie.

## Nowe zgłoszenie

1. Naciśnij „+ Nowe zgłoszenie”.
2. Wybierz program i rodzaj: błąd albo pomysł. Wpisz tytuł i opis.
3. Zdjęcie wkleisz przez Ctrl+V. Pliki możesz też przeciągnąć albo dodać przyciskiem „Dodaj plik…”. Mieści się 10 plików po 25 MB.
4. „Pokaż, co wyślę” pokazuje całe zgłoszenie, zanim wyjdzie.
5. Naciśnij „Wyślij zgłoszenie”.

- Bez internetu zgłoszenie czeka i wychodzi samo po odzyskaniu połączenia, jeśli cel i zakres zgody się zgadzają.
- Przy zmianie odbiorcy, zmianie profilu lub starszym wpisie bez potwierdzonego miejsca sprawdź oba repozytoria przed zatwierdzeniem. Wcześniejsze pliki mogą pozostać w poprzednim miejscu.
- Po utracie odpowiedzi lub przywróceniu kopii FixSpark szuka już wysłanego wpisu. Jeśli go nie znajdzie, sprawdź GitHub przed wybraniem „Wyślij mimo to”. Ponowienie może utworzyć drugi wpis.
- Publikacja pełnego opisu, linków lub danych programu w publicznych plikach wymaga osobnego potwierdzenia.
- „Zapisz do pliku…” robi archiwum zip i niczego nie wysyła.
- FixSpark zapisuje szkic z zamaskowanymi rozpoznanymi sekretami. Sprawdź treść po ponownym otwarciu. Zakończenie sesji Windows może wymagać ponowienia po zapisaniu szkicu.
- Niedokończone zgłoszenie zapisuje się samo i wraca po ponownym otwarciu, także z danymi z innego programu.
- Każde zgłoszenie ma Twoje imię i wersję Windows, a w prywatnym repozytorium także nazwę komputera. Imię zmienisz w Ustawieniach w polu „Twoje imię w zgłoszeniach”. Pod nim możesz wyłączyć „Dodawaj nazwę komputera”.
- Przy publicznym repozytorium zgłoszenie z Twoim imieniem, zdjęcia, dziennik i dane z innego programu, na przykład ceny i koszty, zobaczy każdy w internecie. FixSpark pyta wtedy o zgodę przed każdą wysyłką. Gdy publiczne jest tylko osobne repozytorium na pliki, każdy zobaczy same pliki. Zgoda dotyczy tylko tego, o co było pytanie: gdy przed wysłaniem publiczne okaże się coś jeszcze, FixSpark zapyta jeszcze raz. Zgłoszenie bez zgody czeka i samo nie wyjdzie.
- FixSpark ukrywa w tekście rozpoznane hasła, tokeny i klucze, a w dzienniku i danych z innego programu także adresy e-mail i nazwę konta Windows w ścieżkach. Nie rozpozna jednak wszystkiego. Na zdjęciach nie ukrywa niczego. Sprawdź je przed wysłaniem.

## Lista zgłoszeń

Przy edycji tekstu możesz wybrać propozycję w komentarzu. Pozostawia ona tytuł, opis i pozostałe pola bez zmian. Przy bezpośrednim zapisie ktoś może zmienić tekst po ostatnim sprawdzeniu. Poprzedni tekst i proponowane zmiany po zamaskowaniu rozpoznanych sekretów znajdziesz w `zgloszenia\edycje` w folderze danych. Przechowywana jest ostatnia próba dla danego numeru. Folder `zgloszenia\odpowiedzi` przechowuje identyfikatory niepotwierdzonych komentarzy.

Główne okno pokazuje zgłoszenia ze wszystkich programów, także te dodane wprost na GitHubie.

- Filtry są nad listą. W każdym można wybrać kilka wartości. „Wyczyść filtry” pokazuje znowu wszystko.
- Status, model AI, rodzaj, „Dotyczy”, serwis i etykiety zmieniasz na dole okna albo pod prawym przyciskiem myszy, także dla kilku zaznaczonych zgłoszeń.
- „Edytuj zgłoszenie…” (F2) zmienia tytuł, opis i pozostałe pola naraz. Opis to tylko część napisana przez osobę: zdjęcia, pliki i dane dopisane przez FixSpark zostają. Gdy ktoś w tym czasie zmienił ten sam tekst na GitHubie, FixSpark to pokaże i zapyta.
- „Odpowiedz…” dopisuje komentarz na GitHubie, także ze zdjęciami. Niewysłana odpowiedź nie ma szkicu, więc FixSpark wstrzymuje wtedy zamykanie Windows.
- Lista odświeża się przy uruchomieniu, co 5 minut (w Ustawieniach może być 1, 15 albo 30) i po „Odśwież” (F5). Zgłoszenia usunięte na GitHubie z niej znikają. Bez internetu widać ostatnio pobraną.

## Zasobnik i powiadomienia

Wszystko włączysz albo wyłączysz w Ustawienia → Ogólne.

- FixSpark może się chować do ikony przy zegarze: po zminimalizowaniu albo po ✕. Kliknięcie ikony przywraca okno, a „Zakończ” jest pod prawym przyciskiem myszy.
- O nowym zgłoszeniu innej osoby mówi karta nad zegarem. Czeka podczas pełnego ekranu i prezentacji oraz wtedy, gdy piszesz zgłoszenie albo masz otwarte Ustawienia lub pytanie.

## Prompt AI

Zaznacz zgłoszenie i naciśnij „Generuj prompt AI…”. Wybierz model, stopień myślenia i skille, a potem „Otwórz chat”. FixSpark skopiuje prompt i otworzy stronę wybranego modelu, a Ty wklejasz go tam (Ctrl+V). „Kopiuj” nie otwiera strony.

- Link do chatu wpisujesz przy modelu w Ustawieniach.
- „Zapisz ten model przy zgłoszeniu” ustawia wybrany model na GitHubie. Można to odznaczyć.
- FixSpark sam nie uruchamia modelu.

Listę modeli i treść promptów zmienisz w Ustawieniach.

## Gdzie są dane

W folderze `dane` obok `FixSpark.exe`:

| | |
|---|---|
| `ustawienia.json` | programy, modele i tokeny; tokeny są zaszyfrowane i działają tylko na tym koncie Windows |
| `kolejka` | zgłoszenia, które czekają na wysłanie |
| `szkic` | niedokończone zgłoszenie |
| `zgloszenia` | lista na czas bez internetu |
| `powiadomienia.json` | które zgłoszenia były już na karcie i które wysłał ten FixSpark |
| `kopie` | kopie zapasowe |
| `identyfikator.txt` | znak, po którym FixSpark poznaje swoje kopie zapasowe |
| `aktualizacja` | pobierana nowa wersja; znika sama |

- Wersja 1.0 trzymała dane w `%AppData%\FixSpark`. Pierwsze uruchomienie nowszej przenosi je do `dane`, razem z tokenami i czekającymi zgłoszeniami. Stary folder zostaje jako zapas pod nazwą `FixSpark-przeniesione-…` i nie jest już używany.
- Program przenosisz razem z folderem `dane`. Na innym komputerze albo koncie Windows tokeny trzeba wkleić jeszcze raz.
- W folderze, w którym nie możesz zapisywać plików, np. w Program Files, FixSpark powie o tym i użyje `%AppData%\FixSpark`.
- Każde konto Windows powinno mieć własną kopię FixSparka. Inne konta na komputerze mogą zajrzeć do folderu `dane`, jeśli leży w miejscu dostępnym dla wszystkich. Tokenów i tak nie odczytają.
- Gdy wypakowujesz nową wersję ręcznie, zrób to w miejsce starej, a folder `dane` zostaw. Gdy uruchomisz ją z innego folderu, FixSpark znajdzie poprzednie ustawienia i zapyta, czy je przenieść.
- Nie uruchamiaj FixSparka jako administrator. Taki start nie przenosi danych.

## Kopie zapasowe

FixSpark robi kopię raz dziennie i przed każdą aktualizacją. W Ustawienia → Kopie zapasowe możesz zrobić ją od razu, zmienić folder i liczbę kopii. Lepszy jest folder na innym dysku.

„Przywróć…” pokazuje kopie z datami. Kopię z innego miejsca albo komputera wskażesz przez „Inny plik…”.

- Przed przywróceniem FixSpark robi kopię obecnego stanu.
- Kilka komputerów może mieć wspólny folder kopii. W nazwie pliku jest nazwa komputera i znak folderu danych, więc każdy FixSpark pokazuje i usuwa tylko swoje kopie.
- Gdy w wybranym folderze nie da się zapisać, np. dysk jest odłączony, kopia sprzed przywrócenia albo aktualizacji trafia do `dane\kopie`, a FixSpark o tym mówi.
- Same wracają tylko ustawienia. Czekające zgłoszenia trzeba zaznaczyć, bo mogły już wyjść. Przed wysłaniem FixSpark szuka ich na GitHubie, w obecnym repozytorium programu i w tym, do którego szły wcześniej, żeby nie powstały drugi raz. Nie znajdzie tych, które ktoś usunął albo przeniósł do innego repozytorium.
- Zapisanej listy zgłoszeń nie przywraca, bo i tak pobiera ją z GitHuba.
- Tokeny są zaszyfrowane dla Twojego konta Windows. Na innym komputerze wklej je ponownie.
- W kopii są treści zgłoszeń i załączniki, także z prywatnych repozytoriów. Nie trzymaj jej tam, gdzie zagląda ktoś obcy.

## Nowe wersje

FixSpark sprawdza na GitHubie przy uruchomieniu i raz na dobę, czy jest nowsza wersja. Możesz to wyłączyć w Ustawienia → Ogólne. Gdy jest, nad listą pojawia się pasek. „Aktualizuj” pobiera ją, sprawdza, robi kopię zapasową i uruchamia FixSpark ponownie. Bez kliknięcia nic się nie zmienia.

- Gdy nowa wersja się nie uruchomi, wraca poprzednia. Do następnego uruchomienia leży obok jako `FixSpark.exe.stary`. Gdyby po awarii prądu zabrakło `FixSpark.exe`, usuń z tej nazwy końcówkę `.stary`.
- W folderze, w którym nie możesz zapisywać plików, FixSpark poda tylko link do wydania.

## Usuwanie programu

1. Zamknij FixSpark. Sprawdź wcześniej, czy żadne zgłoszenie nie czeka na wysłanie.
2. Usuń plik `FixSpark.exe` i folder `dane`. Po starszej wersji mogły zostać w `%AppData%` foldery, których nazwa zaczyna się od `FixSpark`.
3. Na GitHubie usuń token: Settings → Developer settings → Personal access tokens → Fine-grained tokens.

W rejestrze Windows zostaje jeden wpis `HKEY_CURRENT_USER\Software\FixSpark`. Możesz go usunąć, ale w niczym nie przeszkadza. Zgłoszenia na GitHubie zostają.

## Otwieranie z innego programu

Ta część jest dla programisty. Inny program może otworzyć FixSpark z gotowymi danymi:

```
FixSpark.exe --program "Mój program" --dane "%TEMP%\zgloszenie.json"
```

- `--program` to nazwa z listy w FixSparku albo nazwa repozytorium. Wielkość liter, spacje, kropki i znaki „-” i „_” nie mają znaczenia, więc „Moj Program” pasuje do „Moj-Program”.
- `--dane` to plik `.json` w folderze tymczasowym Windows, do 1 MB. FixSpark usuwa go, gdy dane są już w oknie. Pliku z innego miejsca nie otworzy.
- Gdy FixSpark już działa, dane trafiają do otwartego okna. Jeśli jest w nim inne zgłoszenie, także z danymi z programu, FixSpark najpierw pyta. Te same dane przekazane drugi raz niczego nie zmieniają.
- FixSpark niczego nie wysyła sam. Osoba widzi dane w „Pokaż, co wyślę” i może je usunąć.

Wszystkie pola są nieobowiązkowe:

```json
{
  "program": "Mój program",
  "kind": "Bug",
  "area": "Wyliczenie",
  "service": "Sklep",
  "title": "Zła kwota w zamówieniu 12",
  "context": "Zamówienie: 12\nKwota: 5,00",
  "programVersion": "2.1.0"
}
```

`kind` to `Bug` (błąd) albo `Idea` (pomysł). `context` to dowolny tekst z danymi. Gdy jest i `--program`, i `program`, liczy się `--program`.

FixSpark zapisuje w rejestrze położenie kopii uruchomionej ostatnio, która ma już programy. Plik musi się nazywać `FixSpark.exe`. Przykład w C#:

```csharp
using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

var exe = Registry.GetValue(@"HKEY_CURRENT_USER\Software\FixSpark", "Sciezka", null) as string;
if (exe is null || !File.Exists(exe))
{
    // Poproś osobę o wskazanie pliku FixSpark.exe.
    return;
}

var data = Path.Combine(Path.GetTempPath(), $"zgloszenie-{Guid.NewGuid():N}.json");
File.WriteAllText(data, JsonSerializer.Serialize(new
{
    kind = "Bug",
    title = "Zła kwota w zamówieniu 12",
    context = "Zamówienie: 12\nKwota: 5,00",
    programVersion = "2.1.0",
}));

var start = new ProcessStartInfo(exe) { UseShellExecute = false };
start.ArgumentList.Add("--program");
start.ArgumentList.Add("Mój program");
start.ArgumentList.Add("--dane");
start.ArgumentList.Add(data);
try
{
    Process.Start(start)?.Dispose();
}
catch
{
    File.Delete(data); // FixSpark się nie uruchomił, więc nikt inny tego pliku nie usunie.
    throw;
}
```

## Co sprawdzić przy pierwszym użyciu

Program był sprawdzany bez łączenia się z prawdziwym GitHubem. Wyślij jedno próbne zgłoszenie ze zdjęciem i zobacz na GitHubie:

1. czy zgłoszenie jest w dobrym repozytorium, z tytułem i opisem,
2. czy zdjęcie widać wprost w treści; jeśli nie, powinien być link do niego,
3. czy są etykiety i rodzaj (Bug albo Feature),
4. czy po zmianie statusu w FixSparku zmienia się on także na GitHubie.

Próbne zgłoszenie możesz potem zamknąć.

## Budowanie z kodu

Potrzebny jest [.NET SDK 10](https://dotnet.microsoft.com/download).

```
dotnet test
dotnet publish src/FixSpark -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o wydanie
```

Gotowy plik to `wydanie/FixSpark.exe`. Na Linuksie `./paczka.sh` buduje program, robi archiwum zip, sprawdza je i zapisuje obok `SHA256SUMS.txt`.

## Wydanie nowej wersji

1. Zmień numer w `Directory.Build.props`, zatwierdź zmianę i uruchom `./paczka.sh`.
2. Na GitHubie wejdź w Releases → Draft a new release.
3. Utwórz tag z tym samym numerem, na przykład `v1.2.0`. Tytuł jest dowolny, a opis zobaczą osoby, które nacisną „Co nowego”.
4. Dołącz dwa pliki: `FixSpark-1.2.0.zip` i `SHA256SUMS.txt`. Naciśnij „Publish release”.

FixSpark bierze numer z taga i porównuje go z wersją w pliku EXE. Gdy są różne albo nie zgadza się suma, odmawia. Wydania próbne (pre-release) pomija.

W archiwum jest też `LICENCJE.txt` z licencjami składników, które są w środku programu: .NET, CommunityToolkit.Mvvm i ProtectedData.
