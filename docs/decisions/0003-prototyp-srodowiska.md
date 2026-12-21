# 0003 Prototyp środowiska w `prototype/` jako stanowisko testowe

- **Status:** proponowana. Czeka na przyjęcie albo odrzucenie przez zespół.
- **Zakres:** uzupełnia [0001](0001-stos-technologiczny.md) (i proponowaną
  [0004](0004-stos-technologiczny-poprawiony.md)) dla folderu `prototype/` i ich nie zastępuje. W `src/` i `tests/`
  stos z 0001 obowiązuje bez zmian.
- **Jak ją zmienić:** nowy plik `NNNN-krotki-opis.md`, który w statusie pisze „zastępuje 0003” i podaje powód.

## Kontekst

W repozytorium jest działający prototyp środowiska w C# (`prototype/`, kod pochodzi z projektu Tool-Calling Sandbox;
pochodzenie opisuje [prototype/README.md](../../prototype/README.md)). Bez klucza API uruchamia zadania z ukrytym
stanem, pętlę tool callingu z pomiarem tokenów i ponawianiem, wstrzykiwanie błędów, model skryptowany, wznawianie
serii i raporty, a jego zachowanie sprawdzają testy.

Kontrakt danych v2 (`schemas/`) i umowa dostawców (`IChatClient` z kluczami `algotrace.*`,
[adapters.md](../specs/adapters.md) §4) istnieją na razie jako schematy, przykłady w `schemas/examples/` i
specyfikacje. Zespół pisze programy w `src/` według nich, więc błąd w kontrakcie albo w umowie wyszedłby dopiero w
kodzie kilku osób naraz. Prototyp może je sprawdzić wcześniej, ale dziś różni się od 0001 i od
[specyfikacji środowiska](../specs/environment.md):

- **Pętla tool callingu.** 0001 (Decyzja, punkt 2; tak samo 0004) chce własnej pętli nad `IChatClient` bez
  `UseFunctionInvocation`. Prototyp używa `FunctionInvokingChatClient` z `Microsoft.Extensions.AI` przez Microsoft
  Agent Framework (`Microsoft.Agents.AI` 1.28.0, pakiet spoza stosu 0001).
- **Formaty.** Zapis przebiegu, plan eksperymentu i tabela wyników prototypu mają własne formaty zamiast
  `run-event.v2`, `experiment-config.v2` i `results-row.v2`.
- **Układ.** Jeden program z klasami statycznymi; dostawca modeli (Gemini albo model skryptowany), zegar, zapis i
  ponawianie nie dają się podmienić za interfejsem.

Własna pętla jest potrzebna także na stanowisku testowym, bo protokół ustala jej zachowanie co do znaku,
a `FunctionInvokingChatClient` w kilku punktach decyduje inaczej:

- po limicie iteracji wysyła jeszcze jedno zapytanie, bez narzędzi; protokół nie zna takiego zapytania;
- kończy się na odpowiedzi bez wywołania; protokół każe wysłać przypomnienie;
- ma własne teksty błędów, a wiązanie argumentów przyjmuje klucz nadmiarowy; protokół ma ustalone komunikaty
  i odrzuca takie argumenty;
- wywołań nieznanych narzędzi i wywołań po zatrzymaniu pętli nie pokazuje w middleware funkcji, więc do zapisu trzeba
  je odtwarzać z odpowiedzi modelu.

## Decyzja

1. **Prototyp jest stanowiskiem testowym projektu.** Na nim sprawdzamy kontrakt danych (`schemas/` v2: instancje,
   zdarzenia przebiegu, konfiguracja eksperymentu, wiersz wyników) i umowę dostawców z
   [adapters.md](../specs/adapters.md) §4, zanim programy w `src/` zaczną z nich korzystać. Rozbieżność znaleziona na
   prototypie trafia do sekcji „Do ustalenia” specyfikacji i do
   [open-questions.md](../project/open-questions.md); schemat zmienia się tylko decyzją zespołu.
2. **Kod prototypu idzie za specyfikacjami.** Interfejsy i nazwy typów biorą się ze specyfikacji środowiska, adapterów
   i serii; logika zależy od abstrakcji (odwrócenie zależności), a kolejny dostawca to nowa klasa za wspólnym
   interfejsem. Projekty odpowiadają modułom `src/` (środowisko, adaptery, seria), a testy sprawdzają kontrakt:
   zapisy przechodzą walidację schematami v2, przykłady z `schemas/examples/` dają się odtworzyć, adaptery działają na
   nagranych odpowiedziach HTTP. Pomiar tokenów zostaje: `usage` każdej tury i koszt przebiegu.
3. **Własna pętla według 0001 (Decyzja, punkt 2).** Pętla prototypu przechodzi na protokół, a Microsoft Agent
   Framework wychodzi z prototypu razem z nią. Do tego czasu pętla z Agent Framework jest odstępstwem od 0001 tylko w
   tym folderze.
4. **Przebiegi prototypu nie są danymi badania** i nie trafiają do `data/`, `experiments/` ani `paper/`. Żaden
   program z `src/` nie importuje prototypu ani nie czyta jego plików.
5. **Co przechodzi z prototypu do `src/`** (np. zadania z ukrytym stanem, generator instancji, testy umowy dostawców),
   ustala zespół; kod w `src/environment/` prowadzi lider. Przeniesienie to osobny PR z testami akceptacyjnymi
   specyfikacji.
6. **`global.json` prototypu** wskazuje SDK 10.0.401 z `rollForward: latestMajor` zamiast `disable` z 0001, żeby
   prototyp dał się zbudować także na nowszym SDK (build i testy przechodzą na 11.0.101).

Stan prototypu, różnice do protokołu i polecenia: [prototype/README.md](../../prototype/README.md).

## Odrzucone

- **Prototyp jako odłożone odniesienie, bez zmiany zachowania** (wcześniejsza wersja tej propozycji): kontrakt i
  umowa dostawców zostałyby sprawdzone dopiero w kodzie zespołu, gdy każda poprawka dotyka kilku programów naraz.
  Dostosowanie prototypu do kontraktu (kilku dostawców, zapis `run-event.v2`) jest pracą nad tymi samymi interfejsami,
  które potem dostaje zespół, więc wykonuje się raz, przed kodem w `src/`.
- **Usunięcie prototypu:** zespół traciłby działające odniesienie i miejsce, w którym kontrakt da się uruchomić przed
  pierwszym programem.
- **Kopia od razu w `src/environment/`:** folder czeka na kod zgodny ze specyfikacją; kod z inną pętlą i innym zapisem
  wyglądałby na gotowe środowisko.
- **Sam opis w `prototype/README.md`, bez zapisu decyzji:** inna pętla i biblioteka spoza stosu są odstępstwem od
  przyjętej decyzji, więc zespół powinien je przyjąć jawnie.

## Skutki

- **Stan dziś a stan docelowy.** Dziś prototyp ma pętlę z Agent Framework, własne formaty zapisu i dwa źródła modeli
  (Gemini, model skryptowany); strona pokazowa, wykresy PNG i plany eksperymentów prototypu zostały usunięte, bo nie
  służą sprawdzaniu kontraktu ani dostawców. Stan docelowy opisują punkty 2 i 3; przebudowa idzie etapami, każdy z
  zielonym buildem i testami, a README prototypu opisuje bieżący etap.
- **Zależności** dotyczą tylko `prototype/`. `Microsoft.Agents.AI` jest na MIT, a pozostałe pakiety z plików blokady
  na MIT, Apache-2.0 albo BSD-3-Clause (metadane NuGet), czyli zgodnie z [0002](0002-licencje.md). Kod prototypu jest
  na Apache-2.0. Pakiety do testów kontraktu (`JsonSchema.Net`, `WireMock.Net`) są w stosie 0004; pakiet spoza 0001 i
  0004 wymaga wpisu w tej decyzji.
- Polecenia budowania i testów z katalogu głównego nie obejmują `prototype/`; folder ma własne rozwiązanie
  i `global.json`.
- Pliki blokady prototypu powstały na SDK 11.0.101. Jeśli `dotnet restore --locked-mode` na innym SDK zgłosi różnicę,
  pliki trzeba odświeżyć w osobnej zmianie.
- **Granica z `src/adapters/`:** prototyp sprawdza umowę na modelu skryptowanym, Gemini i modelu lokalnym; adaptery
  dostawców do badania powstają w `src/adapters/` i mogą przejąć testy umowy z prototypu. Pomiar tokenów, ponawianie i
  tempo zapytań siedzą dziś w jednej klasie prototypu; przebudowa rozdziela je jak specyfikacje (`usage` i ponawianie w
  adapterze, tempo i koszt w serii).
- Do ustalenia przez zespół: kiedy usunąć `prototype/`. Propozycja: osobnym PR, gdy programy w `src/` przejdą testy
  akceptacyjne ze specyfikacji (sekcja 8), a testy kontraktu z prototypu będą w `tests/`.
