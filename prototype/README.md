# Prototyp środowiska: Tool-Calling Sandbox

Ten folder to **prototyp**, nie środowisko badania. Jest kopią projektu zaliczeniowego lidera (Tool-Calling
Sandbox), z którego powstanie środowisko bazowe w `src/environment/`. Służy zespołowi jako działające odniesienie:
pokazuje zadania z ukrytym stanem, walidację wywołań, wstrzykiwanie błędów, pomiar tokenów i raporty, zanim
środowisko zostanie przejęte według [docs/specs/environment.md](../docs/specs/environment.md). Kodu z tego folderu
nie importuje żaden program w `src/`, a jego wyniki nie są danymi badania.

## Skąd jest kod

- Źródło: prywatne repozytorium `tool-calling-sandbox` lidera (projekt zaliczeniowy z przedmiotu WZWI, etap 3).
- Commit źródłowy: `24b10613ab391dad1324250977702865d79d23a3` (18.12.2026), skopiowany 20.12.2026.
- Sposób: pliki śledzone z tego commitu (`git archive`), bez historii gita.
- Zmiany względem źródła (tylko konwencje repozytorium, zachowanie kodu bez zmian):
  - wersje pakietów przeniesione do `Directory.Packages.props` (Central Package Management);
  - `Directory.Build.props` włącza pliki blokady, a `packages.lock.json` każdego projektu są w repozytorium;
  - `global.json` dostał wersję SDK (sekcja „Różnice”);
  - usunięty własny `.gitattributes`, więc obowiązują reguły repozytorium (UTF-8, LF);
  - angielskie README źródła jest opisem technicznym w [docs/technical-overview.md](docs/technical-overview.md);
    ten plik go streszcza i dodaje to, co ważne dla AlgoTraceUR.

## Budowanie i testy

Wszystkie polecenia uruchamiasz w folderze `prototype/`: tu są rozwiązanie `ToolCallingSandbox.slnx` i `global.json`
z ustawieniem runnera testów (xUnit v3 wymaga Microsoft.Testing.Platform). Polecenia z katalogu głównego repozytorium
z `AGENTS.md` nie obejmują tego folderu.

```
cd prototype
dotnet restore --locked-mode
dotnet build
dotnet test
```

- Wymagania: .NET SDK 10.0.401 albo nowszy (sprawdzone na 11.0.101); projekty mają `net10.0`.
- Budowanie i testy nie potrzebują klucza API ani sieci (pakiety z lokalnej pamięci NuGet po pierwszym restore).
- Ostrzeżenia są błędami we wszystkich trzech projektach.
- Testy: 118, wszystkie przez prawdziwą pętlę agenta na modelu skryptowanym (rodziny zadań, budżet wywołań, limit
  rund, walidacja, błędy wiązania argumentów, kilka wywołań w jednej odpowiedzi, wstrzykiwane błędy i przekroczenia
  czasu, ponawianie, limit dzienny, wznawianie, ukrywanie klucza, obserwator przebiegu).

## Plan `offline`

Plan `plans/offline.json` przechodzi cały potok bez klucza: 30 przebiegów dwóch modeli skryptowanych, około minuty.
Folder eksperymentu trzymaj poza repozytorium:

```
dotnet run --project src/ToolCallingSandbox -- generate --plan plans/offline.json --out ../../experiments-prototype/offline
dotnet run --project src/ToolCallingSandbox -- run --experiment ../../experiments-prototype/offline
dotnet run --project src/ToolCallingSandbox -- report --experiment ../../experiments-prototype/offline
```

Wynik: `plan.json`, `instances.json`, `runs/<run-id>.json` (jeden plik na przebieg), `runs.csv` i folder `report/`
(tabele CSV i Markdown, wykresy PNG). Plany `smoke`, `pilot` i `main` wołają prawdziwe API Gemini: według
[AGENTS.md](../AGENTS.md) uruchamia je tylko człowiek, z kluczem w zmiennej środowiskowej `GEMINI_API_KEY`.

Strona pokazowa (projekt `ToolCallingSandbox.Showcase`) pokazuje przebieg na żywo, odtwarza zapisane przebiegi i
wyniki; na modelu skryptowanym działa bez internetu:

```
dotnet run --project src/ToolCallingSandbox.Showcase -- --experiments ../../experiments-prototype
```

Potem `http://localhost:5080`. Szczegóły poleceń, planów, kodów wyjścia i zapisu przebiegu:
[docs/technical-overview.md](docs/technical-overview.md). Uwaga: przykłady tego opisu piszą do `../experiments/...`,
co z folderu `prototype/` oznacza folder `experiments/` repozytorium (konfiguracje badania); używaj folderu poza
repozytorium, jak wyżej.

## Co AlgoTraceUR bierze z prototypu

Pliki z `Agent/` są tu wzorem zachowania do porównania, nie kodem do przeniesienia (sekcja „Co dalej”).

| Co | Gdzie w prototypie | Dla kogo w AlgoTraceUR |
|---|---|---|
| zadania z ukrytym stanem i ich narzędzia (sortowanie, wyszukiwanie, Hanoi) | `src/ToolCallingSandbox/Tasks/` | `src/environment/` (stany zadań, `ITaskState`) |
| walidacja wywołań i kategorie błędów, wywołania po zakończeniu | `Tasks/*Environment.cs`, `Agent/CallRecorder.cs` | `src/environment/`, porównanie z [prompts.md](../docs/protocol/prompts.md) |
| wstrzykiwanie błędów i przekroczeń czasu zależne tylko od id przebiegu | `Agent/FaultInjectingFunction.cs` | `src/environment/` (plan błędu), eksperyment E3 |
| pomiar tokenów, prób i czasu zapytań, tempo zapytań, ponawianie | `Models/MeteringChatClient.cs`, `Models/RetryPolicy.cs` | `src/adapters/` (tam według 0001 jest ponawianie) |
| algorytmy odniesienia z liczbą wywołań | `Tasks/ReferenceAlgorithms.cs`, `Models/ScriptedAlgorithms.cs` | `src/references/` (porównanie liczb kroków) |
| model skryptowany grający algorytmy przez tę samą pętlę | `Models/ScriptedChatClient.cs` | testy .NET (fałszywy `IChatClient`) |
| plany, wznawianie, zapis atomowy, limit dzienny | `Experiments/` | `src/runner/` |
| miary, przedziały Wilsona, tabele i wykresy | `Reporting/` | `src/analysis/` (jako punkt odniesienia wyników) |

## Różnice do specyfikacji i decyzji 0001

Prototyp jest kopią projektu zaliczeniowego i w wielu miejscach robi to inaczej niż cel z
[docs/specs/environment.md](../docs/specs/environment.md) i decyzji
[0001](../docs/decisions/0001-stos-technologiczny.md). Odstępstwo od 0001 i jego powód zapisuje
decyzja [0003](../docs/decisions/0003-prototyp-srodowiska.md) (proponowana); dostosowanie to praca przy przejęciu
środowiska do `src/environment/`.

| Obszar | Prototyp | Specyfikacja albo decyzja 0001 |
|---|---|---|
| Pętla tool callingu | `FunctionInvokingChatClient` z `Microsoft.Extensions.AI` 10.11.0 przez Microsoft Agent Framework (`Microsoft.Agents.AI` 1.28.0), limit iteracji = budżet wywołań + 1, bez wywołań równoległych | 0001 pkt 2: własna pętla nad `IChatClient` bez `UseFunctionInvocation` (`RunLoop`, spec §4), bo protokół ustala jej zachowanie co do znaku. Pętla z biblioteki po limicie iteracji wysyła dodatkowe zapytanie bez narzędzi, ma własne teksty błędów, przyjmuje klucz nadmiarowy w argumentach i nie pokazuje w middleware wywołań nieznanych narzędzi. Prototyp zostaje przy niej jako odstępstwo (0003), `src/environment/` dostaje własną |
| Odpowiedź bez wywołania | kończy przebieg (`text_answer`) | przypomnienie; koniec z `no_tool_call` po dwóch takich odpowiedziach z rzędu albo czwartej w przebiegu ([run-settings.md](../docs/protocol/run-settings.md) §4) |
| Błędy wstrzykiwane | losowane przy każdym wywołaniu z podanym prawdopodobieństwem (ziarno z id przebiegu); pętla liczy je jako błędy z rzędu | według harmonogramu z planu błędu; nie zwiększają i nie zerują licznika błędów z rzędu ([fault-injection.md](../docs/protocol/fault-injection.md)) |
| Argumenty w zapisie | ponowna serializacja słownika po odczytaniu przez SDK | `arguments_raw`: napis taki, jaki przysłał dostawca (spec §4) |
| Dostawcy modeli | tylko Gemini (`Google.GenAI` 2.2.0) i model skryptowany, w środku prototypu | adaptery OpenAI, Anthropic, Gemini i Ollama w `src/adapters/`; środowisko nie zna dostawców (spec §2) |
| Ponawianie i tempo | `MeteringChatClient` w potoku pętli (jedna próba w SDK, ponawianie i odstępy zapytań w prototypie) | środowisko nie ponawia; ponawiają i pilnują tempa adaptery (0001 „Adaptery i zapis odpowiedzi”, spec §2) |
| Zapis przebiegu | jeden plik JSON na przebieg (`runs/<run-id>.json`), własny format | JSONL `run-event.v2` (`run_start`, `model_turn`, `tool_call`, `run_end`) w `<runs_dir>/<run_id>.jsonl`, walidacja ze schematem w testach |
| Teksty dla modeli | własne teksty w `Agent/Prompts.cs` | dosłownie z [prompts.md](../docs/protocol/prompts.md), pliki wskazuje konfiguracja |
| Narzędzia i błędy | `compare`/`swap`/`finish`, `read`/`answer`, `move`/`finish`; wynik błędu `error: <kategoria>: <opis>` | zestawy narzędzi i komunikaty z protokołu (prompts.md §8, `validation_error` w zapisie) |
| Instancje | generator w prototypie (`InstanceGenerator`, ziarno z FNV-1a), `instances.json` | instancje z pliku `instance.v2`; miejsce generatora do ustalenia (spec §10) |
| Konfiguracja i warunki zatrzymania | plany JSON w `plans/`; budżet wywołań, limit rund, błędy z rzędu, czas aktywny i ścienny | `experiment-config.v2`; limity i przypomnienia z [run-settings.md](../docs/protocol/run-settings.md) |
| Raporty | CSV, Markdown i PNG (ScottPlot 5.1.59) w prototypie | analiza w Pythonie (`src/analysis/`, matplotlib); ScottPlot nie ma w 0001 |
| Strona pokazowa | projekt ASP.NET Core `ToolCallingSandbox.Showcase` | nie ma odpowiednika w specyfikacjach |
| Układ .NET | własne `ToolCallingSandbox.slnx`, projekty `ToolCallingSandbox*`, testy w `prototype/tests/` | `AlgoTrace.slnx` w katalogu głównym, `AlgoTrace.Environment` itd., testy w `tests/dotnet/` |
| Wersja SDK | `global.json`: 10.0.401 z `rollForward: latestMajor` | 0001: 10.0.401 z `rollForward: disable`. Na komputerze, na którym powstała kopia, jest tylko SDK 11.0.101, więc `disable` zatrzymałby budowanie; do ustalenia przy przejęciu |
| Testy | `xunit.v3` 4.0.3 | dodatkowo `FsCheck.Xunit.v3`, `Verify.XunitV3`, `WireMock.Net` |

Zależności spoza decyzji 0001: `Microsoft.Agents.AI` 1.28.0 (MIT), `ScottPlot` 5.1.59 (MIT, z `SkiaSharp` na MIT)
i ASP.NET Core strony pokazowej (część .NET SDK, MIT). `Google.GenAI` 2.2.0 (Apache-2.0) jest w 0001. Licencje
z metadanych pakietów NuGet; pozostałe pakiety z plików blokady są na MIT, Apache-2.0 albo BSD-3-Clause, czyli zgodne
z Apache-2.0 (decyzja [0002](../docs/decisions/0002-licencje.md)).

## Co dalej z tym folderem

- Do przejęcia środowiska (po 23.12.2026, osobne zadanie) `prototype/` jest tylko do odczytu: nie poprawiamy go
  i nie dodajemy w nim funkcji; zmiany idą do `src/`.
- Przy przejęciu kod trafia do `src/environment/` (i części do `src/adapters/`, `src/runner/`) według specyfikacji,
  a różnice z tabeli wyżej są listą prac.
- Pętli prototypu (`AgentRunner`, `CallRecorder`, `FaultInjectingFunction`) się nie przenosi: środowisko dostaje
  własną pętlę według specyfikacji (§5), a pomiar i ponawianie z `MeteringChatClient` należą do adapterów
  (decyzja [0003](../docs/decisions/0003-prototyp-srodowiska.md)).
- Propozycja (do ustalenia): folder zostaje, dopóki `src/environment/` nie przejdzie testów akceptacyjnych
  (spec §8); potem usuwa go osobny PR, a kod zostaje w historii gita.

## Licencja

Apache-2.0, jak całe repozytorium ([LICENSE](../LICENSE)); autorem kodu jest lider projektu.
