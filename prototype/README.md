# Prototyp środowiska: stanowisko testowe

Działający program w C# (.NET), na którym projekt sprawdza kontrakt danych ([schemas/](../schemas/README.md) v2)
i umowę dostawców modeli ([adapters.md](../docs/specs/adapters.md) §4), zanim programy w `src/` zaczną z nich
korzystać. Rolę folderu i odstępstwa od stosu technologicznego opisuje proponowana decyzja
[0003](../docs/decisions/0003-prototyp-srodowiska.md).

Model językowy rozwiązuje tu małe zadania algorytmiczne (sortowanie, wieże Hanoi, wyszukiwanie), których danych nie
widzi: sięga do nich tylko przez wywołania narzędzi. Program prowadzi rozmowę według protokołu, zapisuje każdą turę
i każde wywołanie, liczy tokeny i koszt, wstrzykuje błędy i wznawia przerwaną serię. Model skryptowany gra ustalone
algorytmy przez tę samą pętlę, więc cała seria działa bez klucza API i bez internetu.

Przebiegi prototypu **nie są danymi badania** i nie trafiają do `data/`, `experiments/` ani `paper/`. Żaden program
z `src/` nie importuje tego kodu ani nie czyta jego plików.

## Co sprawdza

| Część kontraktu | Jak sprawdza ją stanowisko |
|---|---|
| Schematy v2 | każdy przykład ze `schemas/examples/` przechodzi, każdy z `invalid/` jest odrzucony, a każda zapisana linia i każdy wiersz CSV przechodzą swój schemat |
| Zachowanie pętli ([environment.md](../docs/specs/environment.md)) | tury z przykładowych przebiegów dają te same linie co `run.*.jsonl` (poza czasami i skrótami tekstów); testy T1-T14 |
| Umowa dostawców ([adapters.md](../docs/specs/adapters.md)) | trzy adaptery na nagranym HTTP, Ollama i Gemini także pod prawdziwą pętlą |
| Seria ([runner.md](../docs/specs/runner.md)) | `run_id`, skrót konfiguracji, wznawianie, powtórki, budżet i tabela wyników równa przykładowej bajt w bajt |
| Teksty dla modeli ([prompts.md](../docs/protocol/prompts.md)) | pliki w [prompts/](prompts/README.md) równe blokom dokumentu |

Rozbieżności, które przy tym wyszły, są w sekcjach 10 specyfikacji („Wykryte na stanowisku testowym”)
i w [open-questions.md](../docs/project/open-questions.md). Nową zgłasza się tak samo; schemat zmienia się tylko decyzją
zespołu.

## Budowanie i testy

Polecenia uruchamiasz w folderze `prototype/`: tu są rozwiązanie `AlgoTrace.Prototype.slnx` i `global.json`
z ustawieniem runnera testów (xUnit v3 wymaga Microsoft.Testing.Platform). Polecenia z katalogu głównego repozytorium
nie obejmują tego folderu.

```
cd prototype
dotnet restore --locked-mode
dotnet build --no-restore
dotnet test --no-build
```

- Wymagania: .NET SDK 10.0.401 albo nowszy (build i testy przechodzą na 11.0.101); projekty mają `net10.0`.
- Testy (322: środowisko 126, adaptery 69, seria 127) nie potrzebują klucza API, a po pierwszym restore także sieci.
- Ostrzeżenia są błędami we wszystkich projektach (`Directory.Build.props`).
- Zmiana wersji pakietu: `Directory.Packages.props`, potem `dotnet restore --force-evaluate` i commit plików
  `packages.lock.json`.

## Uruchomienie bez klucza

Zapisy trzymaj poza repozytorium (`--out`). Konfiguracja `offline-sort.json` to 12 przebiegów: dwa modele, dwa
rozmiary sortowania, trzy instancje na rozmiar.

```
dotnet run --project src/AlgoTrace.Prototype.Runner -- validate configs/offline-sort.json
dotnet run --project src/AlgoTrace.Prototype.Runner -- plan configs/offline-sort.json --offline --out ../../algotrace-offline
dotnet run --project src/AlgoTrace.Prototype.Runner -- run configs/offline-sort.json --yes --offline --out ../../algotrace-offline
dotnet run --project src/AlgoTrace.Prototype.Runner -- rows configs/offline-sort.json --offline --out ../../algotrace-offline
```

| Polecenie | Co robi |
|---|---|
| `validate <konfiguracja>` | sprawdza konfigurację, instancje i teksty, wypisuje wszystkie błędy naraz; `--check-keys` także obecność kluczy |
| `plan <konfiguracja>` | przebiegi w kolejności kolejek, każdy ze stanem |
| `run <konfiguracja>` | wykonuje to, co czeka; gdy model ma cenę, pyta o zgodę (`--yes` pomija pytanie) |
| `rows <konfiguracja>` | sprawdza zapisy i pisze tabelę wyników od nowa |
| `generate <plik>` | instancje do prób: `--series pilot\|full`, `--seed`, `--reps`, `--sort 5,8`, `--hanoi 3`, `--search 7`, `--fault-seed`; istniejącego pliku nie nadpisuje |

| Opcja `plan`, `run` i `rows` | Znaczenie |
|---|---|
| `--offline` | model skryptowany zamiast modeli z konfiguracji |
| `--out <folder>` | folder dla `runs_dir` i `results_csv`; bez niej katalog główny repozytorium |
| `--root <folder>` | folder, względem którego są ścieżki w konfiguracji (domyślnie repozytorium) |
| `--max-runs <n>` | koniec po n przebiegach; to samo polecenie dokończy resztę |
| `--order-seed <n>` | ziarno kolejności przebiegów (domyślnie z `series_id`) |

| Kod wyjścia | Znaczenie |
|---|---|
| 0 | gotowe |
| 1 | błąd konfiguracji albo środowiska (także brak klucza: program podaje tylko nazwę zmiennej) |
| 2 | budżet nie pozwala zacząć kolejnego przebiegu |
| 3 | dostawca bez środków, jego kolejka stanęła |
| 130 | przerwane przez Ctrl+C; przerwany przebieg trafia do `interrupted/` i ruszy od nowa |

Seria pisze `<runs_dir>/<run_id>.jsonl` (zdarzenia `run-event.v2`), przy prawdziwym modelu obok
`<run_id>.raw.jsonl` (zapytania i odpowiedzi HTTP bez nagłówków z kluczem), i tabelę `results_csv`.

## Prawdziwy model

Konfiguracja [smoke-gemini.json](configs/smoke-gemini.json) (Gemini, 3 przebiegi, po jednym na zadanie) woła
prawdziwe API: według [AGENTS.md](../AGENTS.md) uruchamia ją **tylko człowiek**. Nie ma w niej ceny ani budżetu, więc
program nie liczy kosztu i nie zapyta o zgodę; przed użyciem płatnego klucza uzupełnij `price`,
`limits.max_cost_per_run` i `budget`.

Klucz jest wyłącznie w zmiennej środowiskowej, którą wpis modelu nazywa w `api_key_env`. PowerShell pyta o klucz
i zapisuje go jako zmienną użytkownika (działa w nowym oknie terminala):

```powershell
[Environment]::SetEnvironmentVariable('GEMINI_API_KEY', (Read-Host 'Gemini API key'), 'User')
```

```
dotnet run --project src/AlgoTrace.Prototype.Runner -- validate configs/smoke-gemini.json --check-keys
dotnet run --project src/AlgoTrace.Prototype.Runner -- run configs/smoke-gemini.json --out ../../algotrace-smoke
```

Klucz nie trafia do zapisu, a w pliku surowym jest zasłonięty także wtedy, gdy powtórzy go dostawca. Program odmawia
mieszania przebiegów modelu skryptowanego i prawdziwego w jednym folderze.

## Układ kodu

| Projekt | Zawartość | Zna |
|---|---|---|
| `src/AlgoTrace.Prototype.Environment` | `Tasks/` stany zadań i walidacja wywołań, `Texts/` teksty, narzędzia i skróty, `Run/` pętla, harmonogram błędów, zapis JSONL | tylko `IChatClient` |
| `src/AlgoTrace.Prototype.Adapters` | `ProviderChatClient` wspólna baza (próby, czas, zapis surowy), `Providers/` klasa na dostawcę, `Http/` reguły ponawiania i zapis HTTP, `Scripted/` model skryptowany, `ProviderRegistry` | nie zna środowiska ani serii |
| `src/AlgoTrace.Prototype.Runner` | `Config/` konfiguracja i schematy, `Plan/` komórki, `run_id`, kolejność i generator, `Series/` przebiegi, powtórki i budżet, `Results/` tabela, `Commands/` polecenia, `Composition.cs` jedyne miejsce składania | oba powyższe |
| `tests/` | projekt testów na moduł i wspólne `TestSupport` | |
| `configs/`, `prompts/` | konfiguracje serii z instancjami, teksty dla modeli | |

Testy grafu projektów pilnują tych zależności. `WireMock` i `JsonSchema.Net` nie mogą być w jednym grafie (konflikt
wersji Humanizer), więc nagrane HTTP jest w `Adapters.Tests`, a sprawdzanie schematem w `Runner.Tests`.

## Jak dodać dostawcę

1. **Klasa** w `src/AlgoTrace.Prototype.Adapters/Providers/`, która dziedziczy po `ProviderChatClient`: buduje
   zapytanie z postaci neutralnej, wysyła jedną próbę i mapuje odpowiedź (surowe argumenty, powód zakończenia, tokeny).
   Ponawianie, czas, klasyfikacja błędów i zapis surowy są w bazie. Ponawianie w SDK wyłącz jawnie.
2. **Linia** w `ProviderRegistry.Default`: nazwa z enumu `provider` w
   [common.v2.schema.json](../schemas/common.v2.schema.json) i konstruktor klasy.
3. **Testy** na nagranym HTTP w `Adapters.Tests`: co najmniej kilka wywołań w turze, odesłanie rozumowania, tokeny,
   błąd ponawiany i nieponawiany, klucz nieobecny w zapisach ([adapters.md](../docs/specs/adapters.md) §8).
4. **Wpis modelu** w konfiguracji serii. Nowy pakiet: `Directory.Packages.props`, pliki blokady i wpis w decyzji
   [0003](../docs/decisions/0003-prototyp-srodowiska.md).

Środowiska i serii nowy dostawca nie zmienia: tak dołączył Anthropic po Gemini i Ollamie. Zmiana poza klasą była jedna,
bo SDK Anthropic wymagało nadpisania nagłówka wersji API w `RecordingHandler`, czyli nadal w module adapterów.

## Co z tego bierze zespół

| Część stanowiska | Program w `src/` |
|---|---|
| `Environment` z testami T1-T14 i `prompts/` | `environment/` |
| baza adaptera, reguły ponawiania, adaptery i testy na nagranym HTTP | `adapters/` |
| `run_id`, kolejność, wznawianie, budżet, tabela wyników | `runner/` |
| model skryptowany i `TestSupport` | testy .NET |

Co przechodzi do `src/`, ustala zespół; przeniesienie to osobny PR z testami akceptacyjnymi specyfikacji
(0003, punkt 5).

## Różnice do specyfikacji

| Obszar | Stanowisko | Specyfikacja |
|---|---|---|
| Dostawcy | Gemini, Anthropic, Ollama, model skryptowany | także OpenAI (Responses) i Chat Completions (Groq, Mistral) |
| Kolejki | jeden przebieg naraz, bez tempa zapytań | równoległe kolejki dostawców, `provider-limits.json` |
| Wejście `run` | jedna konfiguracja | kilka konfiguracji w jednym wywołaniu |
| Generator instancji | prosty, do prób (`algotrace-prototype-fnv1a`) | PCG64 z wektorami testowymi |
| Miary i raporty | tylko tabela wyników i krótkie podsumowanie w konsoli | analiza w Pythonie (`src/analysis/`) |
| Układ .NET i SDK | własne rozwiązanie, `global.json` z `rollForward: latestMajor` | `AlgoTrace.slnx` w katalogu głównym, `rollForward: disable` |

Adaptery działały dotąd tylko na nagranych odpowiedziach. Pierwsza próba z prawdziwym API ma potwierdzić zwłaszcza
liczenie tokenów Gemini i odsyłanie podpisów rozumowania.

## Pochodzenie i licencja

Kod pochodzi z projektu Tool-Calling Sandbox (commit źródłowy `24b10613ab391dad1324250977702865d79d23a3`), którego
autorem jest lider projektu. Od tamtej pory pętla, formaty zapisu, adaptery i seria zostały napisane od nowa według
specyfikacji; z pierwowzoru zostały pomysł zadań z ukrytym stanem, model skryptowany i reguła ziarna instancji.

Licencja: Apache-2.0, jak całe repozytorium ([LICENSE](../LICENSE)). SDK dostawców i `Microsoft.Extensions.AI` są na
Apache-2.0 albo MIT, binaria `JsonSchema.Net` na umowie OSMF EULA, a pakiety samych testów także na BSD i MS-PL;
szczegóły w decyzjach [0002](../docs/decisions/0002-licencje.md)
i [0003](../docs/decisions/0003-prototyp-srodowiska.md).
