# Prototyp środowiska: stanowisko testowe

Działający program w C# (.NET), na którym projekt sprawdza kontrakt danych ([schemas/](../schemas/README.md) v2)
i umowę dostawców modeli ([adapters.md](../docs/specs/adapters.md) §4), zanim programy w `src/` zaczną z nich
korzystać. Rolę folderu, kierunek zmian i odstępstwa od stosu technologicznego opisuje proponowana decyzja
[0003](../docs/decisions/0003-prototyp-srodowiska.md).

Model językowy rozwiązuje tu małe zadania algorytmiczne, których danych nie widzi: sięga do nich tylko przez wywołania
narzędzi. Program zapisuje każde zapytanie i każde wywołanie, mierzy tokeny, wstrzykuje błędy i liczy miary. Model
skryptowany gra ustalone algorytmy przez tę samą pętlę, więc cały potok działa bez klucza API i bez internetu.

Przebiegi prototypu **nie są danymi badania** i nie trafiają do `data/`, `experiments/` ani `paper/`. Żaden program
z `src/` nie importuje tego kodu ani nie czyta jego plików.

## Stan dziś i kierunek

| Obszar | Dziś | Kierunek (0003) |
|---|---|---|
| Zadania z ukrytym stanem | sortowanie, wyszukiwanie, wieże Hanoi; walidacja wywołań i kategorie błędów | stany zadań za interfejsem ze [specyfikacji środowiska](../docs/specs/environment.md) §4 |
| Pętla tool callingu | pętla z biblioteki (Microsoft Agent Framework) | własna pętla według protokołu |
| Dostawcy modeli | Gemini i model skryptowany | kolejny dostawca to nowa klasa za wspólnym interfejsem (`IChatClient` z kluczami `algotrace.*`) |
| Pomiar tokenów | każde zapytanie: tokeny wejścia, wyjścia, rozumowania i z cache, czas, próby | zostaje; do tego koszt przebiegu |
| Zapis przebiegu, plan, wyniki | własne formaty JSON i CSV | `run-event.v2`, `experiment-config.v2`, `results-row.v2` sprawdzane w testach |
| Budowa kodu | jeden program, część logiki w klasach statycznych | projekty jak moduły `src/`, zależności od interfejsów |

Dziś prototyp **nie sprawdza jeszcze** schematów v2 ani umowy dostawców: to praca przebudowy. Rozbieżność znaleziona
na prototypie trafia do sekcji „Do ustalenia” specyfikacji i do
[open-questions.md](../docs/project/open-questions.md); schemat zmienia się tylko decyzją zespołu.

## Budowanie i testy

Polecenia uruchamiasz w folderze `prototype/`: tu są rozwiązanie `ToolCallingSandbox.slnx` i `global.json`
z ustawieniem runnera testów (xUnit v3 wymaga Microsoft.Testing.Platform). Polecenia z katalogu głównego repozytorium
nie obejmują tego folderu.

```
cd prototype
dotnet restore --locked-mode
dotnet build --no-restore
dotnet test --no-build
```

- Wymagania: .NET SDK 10.0.401 albo nowszy (build i testy przechodzą na 11.0.101); projekty mają `net10.0`.
- Klucz API nie jest potrzebny, a po pierwszym restore także sieć.
- Ostrzeżenia są błędami w obu projektach.
- Testy idą przez prawdziwą pętlę agenta na modelu skryptowanym: rodziny zadań, budżet wywołań, limit rund, walidacja,
  błędy wiązania argumentów, kilka wywołań w jednej odpowiedzi, wstrzykiwane błędy i przekroczenia czasu, ponawianie,
  limit dzienny, wznawianie, ukrywanie klucza, miary i tabele raportu.
- Zmiana wersji pakietu: `Directory.Packages.props`, potem `dotnet restore --force-evaluate` i commit obu plików
  `packages.lock.json`.

## Uruchomienie

Folder eksperymentu trzymaj poza repozytorium. Plan `offline` przechodzi cały potok bez klucza: 30 przebiegów, około
minuty.

```
dotnet run --project src/ToolCallingSandbox -- generate --plan plans/offline.json --out ../../experiments-prototype/offline
dotnet run --project src/ToolCallingSandbox -- run --experiment ../../experiments-prototype/offline
dotnet run --project src/ToolCallingSandbox -- report --experiment ../../experiments-prototype/offline
```

| Polecenie | Opcje | Co robi |
|---|---|---|
| `generate` | `--plan <plik>` `--out <folder>` | kopiuje plan do `plan.json` i zapisuje instancje zadań w `instances.json`; odmawia, gdy folder ma już przebiegi |
| `run` | `--experiment <folder>` `[--model <klucz>]` `[--max-runs <n>]` | wykonuje przebiegi planu, które nie mają jeszcze pliku; `--model` wybiera jeden model, `--max-runs` kończy po n nowych przebiegach |
| `report` | `--experiment <folder>` | czyta pliki przebiegów i zapisuje `runs.csv` oraz tabele w `report/` |

| Kod wyjścia | Znaczenie |
|---|---|
| 0 | gotowe |
| 1 | nieoczekiwany błąd |
| 2 | złe opcje, niepoprawny plan albo brak klucza API (program podaje tylko nazwę zmiennej) |
| 3 | wyczerpany dzienny limit zapytań modelu; to samo polecenie wznawia serię po odnowieniu limitu (północ czasu pacyficznego) |
| 130 | przerwane przez Ctrl+C; bieżący przebieg nie jest zapisany |

### Prawdziwy model

Plan `plans/smoke.json` (dwa modele Gemini, 8 przebiegów) woła prawdziwe API: według [AGENTS.md](../AGENTS.md)
uruchamia go tylko człowiek. Klucz jest wyłącznie w zmiennej środowiskowej, którą model planu nazywa w
`apiKeyVariable` (w tym planie `GEMINI_API_KEY`). PowerShell pyta o klucz i zapisuje go jako zmienną użytkownika:

```powershell
[Environment]::SetEnvironmentVariable('GEMINI_API_KEY', (Read-Host 'Gemini API key'), 'User')
```

Wartości `GEMINI_API_KEY` i wszystkich zmiennych nazwanych w planie są zamieniane na `***` w plikach przebiegów,
w `stops.log` i w tekstach błędów. Przed dłuższym planem sprawdź limity swojego klucza w Google AI Studio i dopasuj
`minRequestIntervalMs`.

## Plan i folder eksperymentu

Plan to plik JSON: `name`, `seed`, `models`, `experiments`, `limits`. Wzorem są pliki w [plans/](plans/).

- `models`: `key`, `provider` (`gemini` albo `scripted`), `modelId`, `apiKeyVariable`, `minRequestIntervalMs`,
  `attemptTimeoutMs`, `maxAttempts`. Model skryptowany może mieć `scenarios`: `invalid-first`, `binding-error`,
  `unknown-tool`, `multi-call`, `after-final`, `never-finish`, `text-answer`.
- `experiments`: każda rodzina i rozmiar z `sizes` przy każdej wartości `faultRates`, `repetitions` razy, na każdym
  modelu.
- Id przebiegu: `{eksperyment}-{model}-{rodzina}-{rozmiar}-r{powtórzenie}-f{procent błędów}`, np.
  `e3-scripted-hanoi-4-r01-f20`. Id instancji: `{rodzina}-{rozmiar}-r{powtórzenie}`.
- Ziarno instancji to 32-bitowy skrót FNV-1a z `"{ziarno planu}:{id instancji}"`, więc ten sam plan daje te same
  instancje na każdym komputerze.

```
plan.json            kopia planu
instances.json       instancje zadań razem z ukrytym stanem
runs/<run-id>.json   jeden plik na zakończony przebieg
stops.log            jedna linia na zatrzymanie przez limit dzienny, czas w UTC
runs.csv             jeden wiersz na przebieg (report)
report/              podsumowanie, efektywność, powody końca i błędy: CSV i Markdown (report)
```

Plik przebiegu ma opis przebiegu, powodzenie i powód końca, liczniki wywołań i błędów, tokeny i czasy, liczbę wywołań
algorytmu odniesienia oraz dwa dzienniki: `requestLog` (każde zapytanie z próbami) i `callLog` (każde wywołanie, które
zwrócił model, z wynikiem). Powody końca: `finished`, `answered`, `text_answer`, `call_budget`, `round_limit`,
`consecutive_errors`, `run_timeout`, `provider_error` (poza odsetkiem powodzeń, liczony osobno).

## Zadania i zachowanie pętli

| Rodzina | Rozmiar | Narzędzia | Narzędzie końcowe | Budżet wywołań | Wywołania odniesienia |
|---|---|---|---|---|---|
| `sort` | permutacja 1..n | `compare(i, j)`, `swap(i, j)` | `finish()` | 2 x (n(n-1) + 1) | sortowanie przez wstawianie + 1 |
| `search` | n różnych posortowanych wartości, szukana wartość w poleceniu | `read(index)` | `answer(index)` | 2 x (n + 1) | odczyty wyszukiwania binarnego + 1 |
| `hanoi` | d krążków na paliku 0, cel: palik 2 | `move(from, to)` | `finish()` | 2 x 2^d | 2^d |

- Wywołanie łamiące regułę zwraca `error: <kategoria>: <opis>` i niczego nie zmienia. Przebieg jest udany, gdy
  narzędzie końcowe zwróci wynik bez błędu, a ukryty stan jest poprawny.
- **Ponawianie:** SDK dostawcy wysyła jedną próbę, a prototyp ponawia sam: przekroczenie czasu próby, 429 z limitu
  minutowego, 500, 502, 503, 504 i błędy sieci, najwyżej `maxAttempts` razy, z rosnącym odstępem. Innych błędów 4xx nie
  ponawia. Po ostatniej próbie przebieg powtarza się od zera `providerRepeats` razy.
- **Wstrzykiwane błędy:** przy `faultRates` powyżej 0 każde wywołanie zawodzi z tym prawdopodobieństwem, w połowie
  przypadków błędem, w połowie zawieszeniem dłuższym niż `callTimeoutMs`. Losowanie zależy tylko od id przebiegu.
- **Limity przebiegu:** budżet wywołań, `maxConsecutiveErrors`, czas aktywny (`activeRunMinutes`, bez czekania)
  i ścienny (`wallRunMinutes`).
- **Wznawianie:** plik przebiegu powstaje jako `.tmp` i dopiero gotowy dostaje właściwą nazwę, więc przerwanie serii
  gubi najwyżej bieżący przebieg.

## Układ kodu

```
src/ToolCallingSandbox/
  Tasks/         instancje, środowiska z narzędziami, algorytmy odniesienia, stabilny skrót
  Models/        opis modelu, wybór dostawcy, pomiar, tempo i ponawianie zapytań, model skryptowany, ukrywanie kluczy
  Agent/         przebieg, zapis wywołań, wstrzykiwanie błędów, teksty dla modelu, rekordy przebiegu
  Experiments/   plany, folder eksperymentu, wykonanie i wznawianie serii
  Reporting/     miary, przedziały Wilsona, tabele
tests/ToolCallingSandbox.Tests/
plans/           offline (bez klucza) i smoke (prawdziwe API)
```

Odpowiedniki w programach projektu:

| Część prototypu | Program w `src/` |
|---|---|
| `Tasks/`, `Agent/FaultInjectingFunction.cs` | `environment/` (stany zadań, plan błędu) |
| `Tasks/ReferenceAlgorithms.cs`, `Models/ScriptedAlgorithms.cs` | `references/` (porównanie liczb kroków) |
| `Models/MeteringChatClient.cs`, `Models/RetryPolicy.cs` | `adapters/` (`usage`, ponawianie), `runner/` (tempo, koszt) |
| `Models/ScriptedChatClient.cs` | testy .NET (fałszywy `IChatClient`) |
| `Experiments/` | `runner/` |
| `Reporting/` | `analysis/` (punkt odniesienia dla wyników) |

Co z tego przechodzi do `src/`, ustala zespół; przeniesienie to osobny PR z testami akceptacyjnymi specyfikacji
(0003, punkt 5).

## Różnice do protokołu i specyfikacji

Ta tabela jest listą prac przebudowy.

| Obszar | Prototyp dziś | Protokół, specyfikacja albo stos z [0001](../docs/decisions/0001-stos-technologiczny.md) |
|---|---|---|
| Pętla | `FunctionInvokingChatClient` przez Microsoft Agent Framework, limit iteracji to budżet wywołań + 1; po limicie dodatkowe zapytanie bez narzędzi, własne teksty błędów, klucz nadmiarowy w argumentach przechodzi | własna pętla nad `IChatClient` bez `UseFunctionInvocation` ([environment.md](../docs/specs/environment.md) §4-5) |
| Odpowiedź bez wywołania | kończy przebieg (`text_answer`) | przypomnienie, potem `no_tool_call` ([run-settings.md](../docs/protocol/run-settings.md) §4) |
| Błędy wstrzykiwane | losowane przy każdym wywołaniu, liczone jako błędy z rzędu | harmonogram z planu błędu, poza licznikiem błędów z rzędu ([fault-injection.md](../docs/protocol/fault-injection.md)) |
| Argumenty w zapisie | słownik zapisany ponownie po odczytaniu przez SDK | `arguments_raw`: napis taki, jaki przysłał dostawca |
| Teksty i narzędzia | własne (`Agent/Prompts.cs`, narzędzia z tabeli wyżej) | dosłownie z [prompts.md](../docs/protocol/prompts.md) |
| Dostawcy | Gemini i model skryptowany w środku programu | adaptery w `src/adapters/`; środowisko nie zna dostawców |
| Ponawianie i tempo | jedna klasa w potoku pętli (`MeteringChatClient`) | ponawianie w adapterze, tempo i koszt w serii |
| Zapis przebiegu | jeden plik JSON, własny format | JSONL `run-event.v2` |
| Instancje i konfiguracja | własny generator i plany JSON | `instance.v2`, `experiment-config.v2` |
| Raporty | CSV i Markdown w C# | analiza w Pythonie (`src/analysis/`) |
| Układ .NET i SDK | własne rozwiązanie, `global.json` z `rollForward: latestMajor` | `AlgoTrace.slnx` w katalogu głównym, `rollForward: disable` |

## Pochodzenie i licencja

Kod pochodzi z projektu Tool-Calling Sandbox (commit źródłowy `24b10613ab391dad1324250977702865d79d23a3`), którego
autorem jest lider projektu. Od źródła różni się konwencjami repozytorium (centralne wersje pakietów, pliki blokady,
UTF-8 i LF) oraz tym, że nie ma strony pokazowej, wykresów PNG i planów z pomiarami na Gemini, które nie służą
sprawdzaniu kontraktu ani dostawców.

Licencja: Apache-2.0, jak całe repozytorium ([LICENSE](../LICENSE)). `Microsoft.Agents.AI` jest na MIT, `Google.GenAI`
na Apache-2.0, a pozostałe pakiety z plików blokady na MIT, Apache-2.0 albo BSD-3-Clause, czyli zgodnie z decyzją
[0002](../docs/decisions/0002-licencje.md).
