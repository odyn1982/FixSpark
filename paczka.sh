#!/usr/bin/env bash
# Robi archiwum dla właściciela: FixSpark.exe, CZYTAJ.md, LICENCJE.txt i cały kod w folderze „kod”, a obok SHA256SUMS.txt.
# Bierze tylko to, co jest zatwierdzone w gicie, a gotowe archiwum rozpakowuje, buduje i testuje.
# Użycie: ./paczka.sh [folder na archiwum]   (domyślnie „wydanie” obok skryptu)
set -euo pipefail

target=${1:-}
[ -z "$target" ] || [[ $target = /* ]] || target=$PWD/$target # Folder podany względnie liczy się od miejsca, z którego uruchomiono skrypt.
cd "$(dirname "${BASH_SOURCE[0]}")"
root=$PWD
target=${target:-$root/wydanie}
mkdir -p "$target"
target=$(cd "$target" && pwd)

fail() { echo "PRZERWANE: $1" >&2; exit 1; }

for tool in git dotnet zip unzip sha256sum; do
  command -v "$tool" > /dev/null || fail "brakuje programu $tool"
done
[ -z "$(git status --porcelain)" ] || fail "są niezatwierdzone zmiany, więc nie byłoby ich w archiwum"

version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || fail "nie ma wersji w Directory.Build.props"
name=FixSpark-$version
zip=$target/$name.zip
[ ! -e "$zip" ] || fail "$zip już istnieje"
sums=$target/SHA256SUMS.txt
[ ! -e "$sums" ] || fail "$sums już istnieje"

work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1

# Tokeny i klucze. Atrapy w testach zaczynają się od „ghp_test” i „github_pat_test”. Adresów e-mail i nazw firm szuka człowiek.
scan() {
  local found
  found=$(grep -rnIoP 'gh[pousr]_(?!test|TEST)[A-Za-z0-9_]{16,}|github_pat_(?!test|TEST)[A-Za-z0-9_]{16,}|-----BEGIN [A-Z ]*PRIVATE KEY-----\s*$|\bAKIA[0-9A-Z]{16}\b' "$1") || [ $? = 1 ] || fail "nie udało się przeszukać kodu" # 1 = nic nie znaleziono, 2 = błąd.
  [ -z "$found" ] || fail "w kodzie jest coś, co wygląda na token albo klucz:"$'\n'"$(cut -c1-120 <<< "$found")"
  found=$(find "$1" \( -type d \( -name bin -o -name obj -o -name .git -o -name .vs -o -name dane -o -name dane.nowe \) \) -o -name '*.user' -o -name '*.pdb' -o -name 'ustawienia.json' | head)
  [ -z "$found" ] || fail "w archiwum są zbędne pliki:"$'\n'"$found"
}

# Licencje tego, co jest w środku FixSpark.exe, przepisane z pakietów w dokładnie tych wersjach, z których powstał.
licenses() {
  local assets=$1 packages package name version file count
  packages=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: *//')
  echo "Licencje składników programu FixSpark"
  echo
  echo "FixSpark.exe zawiera części innych autorów. Poniżej są ich licencje, przepisane bez zmian z pakietów."
  echo "Ten plik nie jest licencją samego programu FixSpark."
  for name in Microsoft.NETCore.App.Runtime.win-x64 Microsoft.WindowsDesktop.App.Runtime.win-x64 CommunityToolkit.Mvvm System.Security.Cryptography.ProtectedData; do
    version=$(tr -d ' \r\n' < "$assets" | grep -oP "\"name\":\"$name\",\"version\":\"\[\K[0-9.]+|\"$name/\K[0-9.]+(?=\")" | sort -u) || true
    [[ $version =~ ^[0-9.]+$ ]] || fail "nie wiadomo, w jakiej wersji jest $name"
    package=$packages/${name,,}/$version
    grep -q '<license type="expression">MIT</license>' "$package/${name,,}.nuspec" || fail "$name ma inną licencję niż MIT, więc trzeba ją przeczytać"
    printf '\n%s\n%s %s, licencja MIT\n%s\n' "$(printf '=%.0s' {1..80})" "$name" "$version" "$(sed -n 's:.*<copyright>\(.*\)</copyright>.*:\1:p' "$package/${name,,}.nuspec")"
    count=0
    while read -r file; do
      printf '\n--- %s\n\n' "${file##*/}"
      cat "$file"
      count=$((count + 1))
    done < <(find "$package" -maxdepth 1 -type f \( -iname 'license*' -o -iname 'third*party*notices*' \) | LC_ALL=C sort)
    [ "$count" -gt 0 ] || fail "w pakiecie $name nie ma tekstu licencji"
  done
}

echo "== Kod i program"
mkdir -p "$work/paczka/$name/kod" "$work/budowa"
git archive HEAD | tar -x -C "$work/paczka/$name/kod"
git archive HEAD | tar -x -C "$work/budowa"
cp CZYTAJ.md "$work/paczka/$name/"
scan "$work/paczka/$name"

# Bez plików pdb i ze ścieżkami zastąpionymi, żeby w EXE nie było nazw folderów tego komputera.
dotnet publish "$work/budowa/src/FixSpark" -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:DebugType=none -p:PathMap="$work/budowa=/fixspark" -o "$work/exe" -v quiet
[ "$(find "$work/exe" -type f | wc -l)" = 1 ] && [ -s "$work/exe/FixSpark.exe" ] || fail "publikacja nie dała jednego pliku FixSpark.exe"
cp "$work/exe/FixSpark.exe" "$work/paczka/$name/"
licenses "$work/budowa/src/FixSpark/obj/project.assets.json" > "$work/licencje"
sed -e 's/^\xEF\xBB\xBF//' -e 's/\r$//' -e 's/$/\r/' -e '1s/^/\xEF\xBB\xBF/' "$work/licencje" > "$work/paczka/$name/LICENCJE.txt" # Notatnik w starszym Windows 10 potrzebuje CRLF.
(cd "$work/paczka" && zip -q -r -X "$work/$name.zip" "$name")

echo "== Sprawdzenie w pustym folderze"
mkdir "$work/proba"
unzip -q "$work/$name.zip" -d "$work/proba"
[ "$(ls -A "$work/proba/$name" | LC_ALL=C sort | tr '\n' ' ')" = "CZYTAJ.md FixSpark.exe LICENCJE.txt kod " ] || fail "w archiwum jest coś innego niż program, opis, licencje i kod"
diff -r "$work/proba/$name/kod" "$work/paczka/$name/kod"
cmp "$work/proba/$name/FixSpark.exe" "$work/exe/FixSpark.exe"
scan "$work/proba/$name"
(cd "$work/proba/$name/kod" && dotnet build FixSpark.sln -v quiet && dotnet test FixSpark.sln --no-build)

mv "$work/$name.zip" "$zip"
echo "== Gotowe: $zip"
# Bez tego pliku FixSpark sprawdza sumę, którą podaje GitHub; gdy są obie, muszą być takie same.
(cd "$target" && sha256sum "$name.zip" | tee SHA256SUMS.txt)
cd "$root"
