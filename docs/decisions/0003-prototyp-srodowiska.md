# 0003 Prototyp środowiska w `prototype/`

- **Status:** proponowana, 21.12.2026. Czeka na przyjęcie albo odrzucenie przez zespół.
- **Zakres:** uzupełnia [0001](0001-stos-technologiczny.md) dla folderu `prototype/` i jej nie zastępuje. W `src/`
  i `tests/` 0001 obowiązuje bez zmian.
- **Jak ją zmienić:** nowy plik `NNNN-krotki-opis.md`, który w statusie pisze „zastępuje 0003” i podaje powód.

## Kontekst

Środowisko bazowe powstaje jako projekt zaliczeniowy lidera (Tool-Calling Sandbox) i według 0001 trafia do
`src/environment/` po oddaniu. Do tego czasu przydaje się zespołowi działające odniesienie: zadania z ukrytym stanem,
wstrzykiwanie błędów, pomiar tokenów i raporty, które można uruchomić bez klucza API. Kod projektu różni się jednak
od 0001 i od [specyfikacji środowiska](../specs/environment.md):

- **Pętla tool callingu.** 0001 (Decyzja, punkt 2) chce własnej pętli nad `IChatClient` bez `UseFunctionInvocation`.
  Projekt używa `FunctionInvokingChatClient` z `Microsoft.Extensions.AI` przez Microsoft Agent Framework (MAF).
- **Biblioteki.** `Microsoft.Agents.AI` 1.28.0 i `ScottPlot` 5.1.59 nie należą do stosu z 0001.
- **Zakres i układ.** Projekt ma własne rozwiązanie, dostawcę modeli, serię i raporty w jednym programie oraz własny
  format zapisu przebiegu zamiast `run-event.v2`.

Wymóg własnej pętli w środowisku badania pozostaje słuszny, bo protokół ustala jej zachowanie co do znaku,
a `FunctionInvokingChatClient` w kilku punktach decyduje inaczej:

- po limicie iteracji wysyła jeszcze jedno zapytanie, bez narzędzi; protokół nie zna takiego zapytania;
- kończy się na odpowiedzi bez wywołania; protokół każe wysłać przypomnienie;
- ma własne teksty błędów, a wiązanie argumentów przyjmuje klucz nadmiarowy; protokół ma ustalone komunikaty
  i odrzuca takie argumenty;
- wywołań nieznanych narzędzi i wywołań po zatrzymaniu pętli nie pokazuje w middleware funkcji, więc do zapisu trzeba
  je odtwarzać z odpowiedzi modelu.

## Decyzja

1. **Kopia projektu jest w `prototype/`** jako odniesienie dla zespołu. Nie jest żadnym z sześciu programów z `src/`:
   żaden program jej nie importuje i nie czyta jej plików.
2. **Przebiegi prototypu nie są danymi badania** i nie trafiają do `data/` ani do `paper/`.
3. **Prototyp zostaje przy swojej pętli i bibliotekach** (MAF, `ScottPlot`) jako odstępstwo od 0001 tylko w tym
   folderze. Dostaje konwencje repozytorium (Central Package Management, pliki blokady, LF), bez zmiany zachowania.
4. **Środowisko w `src/environment/` dostaje własną pętlę** według 0001 i specyfikacji; pętli prototypu się tam nie
   przenosi.
5. **`global.json` prototypu** wskazuje SDK 10.0.401 z `rollForward: latestMajor` zamiast `disable` z 0001, żeby
   prototyp dał się zbudować także na nowszym SDK (sprawdzone na 11.0.101).

Pełna tabela różnic, źródło kodu i polecenia: [prototype/README.md](../../prototype/README.md).

## Odrzucone

- **Przepisanie pętli prototypu według protokołu:** kilka dni pracy i zmiana testów, a tę samą pętlę i tak trzeba
  napisać w `src/environment/`.
- **Pełne dostosowanie prototypu** (kilku dostawców, zapis `run-event.v2`): to prawie całe docelowe środowisko
  i adaptery, pisane równolegle z pracą zespołu nad `src/adapters/`.
- **Kopia od razu w `src/environment/`:** folder czeka na kod zgodny ze specyfikacją; kod z inną pętlą i innym zapisem
  wyglądałby na gotowe środowisko.
- **Sam opis w `prototype/README.md`, bez zapisu decyzji:** nowe biblioteki i inna pętla są odstępstwem od przyjętej
  decyzji, więc zespół powinien je przyjąć jawnie.

## Skutki

- Nowe zależności dotyczą tylko `prototype/`. `Microsoft.Agents.AI` i `ScottPlot` są na MIT, a pozostałe pakiety
  z plików blokady na MIT, Apache-2.0 albo BSD-3-Clause (metadane NuGet), czyli zgodnie z [0002](0002-licencje.md).
  Kod prototypu jest na Apache-2.0.
- Polecenia budowania i testów z katalogu głównego nie obejmują `prototype/`; folder ma własne rozwiązanie
  i `global.json`.
- Pliki blokady prototypu powstały na SDK 11.0.101. Jeśli `dotnet restore --locked-mode` na innym SDK zgłosi różnicę,
  pliki trzeba odświeżyć w osobnej zmianie.
- Przy przejęciu środowiska z prototypu mogą przejść zadania z ukrytym stanem i generator instancji; pomiar tokenów,
  ponawianie i tempo zapytań należą do `src/adapters/`.
- Do ustalenia przez zespół: kiedy usunąć `prototype/`. Propozycja: osobnym PR, gdy `src/environment/` przejdzie testy
  akceptacyjne ze specyfikacji (sekcja 8).
