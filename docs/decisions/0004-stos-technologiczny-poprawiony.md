# 0004 Stos technologiczny modułów (wersja poprawiona)

- **Status:** proponowana, czeka na przyjęcie przez zespół. Zastępuje
  [0001](0001-stos-technologiczny.md). Do przyjęcia obowiązuje 0001, a tam, gdzie 0001 przeczy protokołowi,
  obowiązuje [protokół](../protocol/README.md).
- **Powód:** 0001 w kilku miejscach przeczy protokołowi (model lokalny, parametry próbkowania, ponawianie), a część
  powodów odrzucenia i wpisów o wersjach okazała się nieścisła po sprawdzeniu w kodzie i dokumentacji. Języki, główne
  biblioteki i układ repozytorium się nie zmieniają.
- **Po przyjęciu:** 0001 dostaje status „zastąpiona przez 0004”, a odnośniki do 0001 w innych plikach przechodzą na
  0004. [0003](0003-prototyp-srodowiska.md) zostaje w mocy: jego odwołania do 0001 dotyczą odtąd tych samych punktów
  tutaj (pętla bez `UseFunctionInvocation` to nadal punkt 2).
- **Jak ją zmienić:** nowy plik `NNNN-krotki-opis.md`, który w statusie pisze „zastępuje 0004” i podaje powód. Nowszą
  wersję tej samej biblioteki wprowadza plik blokady, bez nowego zapisu; inna biblioteka, inny język albo inny serwer
  modeli lokalnych wymaga nowego zapisu.

## Kontekst

Zapis ustala, w jakim języku powstaje każdy z sześciu modułów z `src/README.md`, jakimi bibliotekami adaptery
rozmawiają z modelami i czym uruchamiamy model lokalny.

- **Środowisko** (generator zadań, piaskownica, pętla tool callingu, zapis przebiegu) ma działający prototyp w C# /
  .NET (`prototype/`, [0003](0003-prototyp-srodowiska.md)). Przepisanie go na inny język kosztowałoby czas zespołu.
- **Pętla tool callingu musi być naszym kodem.** Protokół ustala zachowanie pętli co do znaku: teksty wyników i błędów,
  kolejność walidacji na surowym napisie argumentów, przypomnienie po odpowiedzi bez wywołania, pominięte wywołania po
  końcu w środku tury, błąd wstrzyknięty, brak zapytań poza protokołem. Pętla z biblioteki, która w tych punktach
  decyduje sama, wymagałaby zastąpienia każdej decyzji własnym kodem, a decyzje, których nie widać w punktach
  obserwacji, trzeba by odtwarzać.
- **Analizator i analiza wyników** potrzebują odległości edycyjnej ciągów, modeli statystycznych i wykresów do tekstu
  badania. Te narzędzia są najlepiej opisane i najczęściej używane w Pythonie.
- **Oba języki łączą się tylko plikami z `schemas/`:** JSON Schema 2020-12 z numerem wersji, zapis przebiegu w JSONL,
  wyniki w CSV, duże analizy w Parquet. Dzięki temu można mieszać języki bez wywołań między nimi.
- **Model lokalny:** badanie wymaga co najmniej jednego. Potrzebny jest serwer z tool callingiem, który działa na
  zwykłym laptopie z Windows i przyjmuje w żądaniu ustawienia z protokołu, w tym okno kontekstu.

### Co się zmienia wobec 0001

| Temat | 0001 | Ten zapis | Dlaczego |
|---|---|---|---|
| Ollama | `/v1/chat/completions`, adapter wspólny z OpenAI | `POST /api/chat`, osobna klasa | `/v1` nie przyjmuje `num_ctx`, którego wymaga [run-settings.md](../protocol/run-settings.md) §1-2 |
| kilka wywołań w turze | adapter wykonuje pierwsze, resztę oznacza | wykonuje je po kolei środowisko | [prompts.md](../protocol/prompts.md) §2; adapter niczego nie wykonuje (punkt 2) |
| parametry próbkowania | zawsze jawnie | niewysyłane; wyjątek: `seed` Ollamy | run-settings.md §1 |
| połączenia w .NET | tylko `IChatClient` | `IChatClient` z kluczami `algotrace.*`; seria woła też publiczne API środowiska i fabrykę adapterów | [environment.md](../specs/environment.md) §4: seria składa przebieg |
| ponawianie | `Http.Resilience` | własna pętla w adapterze, biblioteka opcjonalna | run-settings.md §6: każda próba w zapisie |
| powód zakończenia | nieokreślone | z surowej odpowiedzi dostawcy | klient `Google.GenAI` zamienia błędne wywołania na `ToolCalls` |
| dostawcy | bez Groq i bez wyboru API OpenAI | Groq przez klienta `OpenAI`; OpenAI przez Responses API | zestaw modeli A z protokołu |
| `scikit-learn` | tylko `analyzer/` | także `analysis/` | [analysis.md](../specs/analysis.md) §9 |
| .NET SDK | 10.0.401 | najnowsza łatka .NET 10 z dnia pierwszego kodu | w chwili zapisu 0001 istniała już nowsza łatka |
| CI | `astral-sh/setup-uv@v10` | pełna wersja albo SHA | tag `v10` nie istnieje |
| powody odrzuceń | | poprawione | sekcja „Odrzucone” |

## Decyzja

1. **Dwa języki.** C# / .NET 10 dla `environment`, `adapters` i `runner`; Python dla `references`, `analyzer`
   i `analysis`. Między językami tylko pliki z `schemas/`.
2. **Modele przez `IChatClient`** z `Microsoft.Extensions.AI`, nad oficjalnymi SDK dostawców, **bez
   `UseFunctionInvocation`**: adapter zwraca odpowiedź z żądanymi wywołaniami, a środowisko samo je wykonuje
   i zapisuje. Środowisko i adaptery łączy tylko ten interfejs; czego nie ma we wspólnym modelu, idzie pod kluczami
   `algotrace.*` ([adapters.md](../specs/adapters.md) §4). Seria składa przebieg, więc woła też publiczne API
   środowiska i fabrykę adapterów.
3. **Model lokalny przez Ollamę** i jej własne API `POST /api/chat`, osobną klasą adaptera (`HttpClient`
   i `System.Text.Json`), bo tylko tam ustawia się okno kontekstu i myślenie w żądaniu.

### Moduły

Wersje to najnowsze wydania w rejestrach w chwili zapisu tej decyzji. Przypinają je pliki blokady przy pierwszym kodzie
każdego modułu; wtedy sprawdza się je ponownie.

| Moduł | Język | Główne biblioteki | Budowanie |
|---|---|---|---|
| `environment/` | C#, `net10.0`, biblioteka | `Microsoft.Extensions.AI.Abstractions` 11.1.0 (`IChatClient`), `System.Text.Json` (JSONL), `JsonSchema.Net` 9.7.3 | `dotnet`, .NET SDK 10 |
| `adapters/` | C#, `net10.0`, biblioteka | `Microsoft.Extensions.AI` 11.1.0 z `Microsoft.Extensions.AI.OpenAI`; SDK `OpenAI` 2.15.0, `Anthropic` 13.23.0, `Google.GenAI` 2.7.0; opcjonalnie `Microsoft.Extensions.Http.Resilience` 11.1.0 | `dotnet` |
| `runner/` | C#, `net10.0`, aplikacja konsolowa | `System.Threading.RateLimiting` 11.0.1, `JsonSchema.Net` 9.7.3 (konfiguracja), `System.Text.Json` | `dotnet` |
| `references/` | Python 3.13 | biblioteka standardowa (algorytmy bez bibliotek), `jsonschema` 4.26.0 (`Draft202012Validator`) | uv |
| `analyzer/` | Python 3.13 | `rapidfuzz` 4.0.1 (odległość edycyjna na ciągach operacji), `scikit-learn` 1.10.0 (n-gramy, drugi sposób porównania), `jsonschema` 4.26.0 | uv |
| `analysis/` | Python 3.13 | `pandas` 3.1.2 z `pyarrow` 26.0.1 (Parquet), `statsmodels` 0.15.0, `scipy` 1.18.1, `scikit-learn` 1.10.0 (zgodność etykiet), `matplotlib` 3.11.2 (PDF albo PGF do `paper/figures/`) | uv |
| testy .NET | C# | `xunit.v3` 4.0.4, `FsCheck.Xunit.v3` 3.6.0, `Verify.XunitV3` 33.9.4, `WireMock.Net` 2.37.0, fałszywy `IChatClient` zamiast API | `dotnet test` |
| testy Pythona | Python 3.13 | `pytest` 9.2.0, `hypothesis` 6.177.1, `syrupy` 7.0.4; `networkx` 3.7 tylko do sprawdzania porównań zbędnych | `uv run pytest` |

`rapidfuzz` 4 to nowa wersja główna: progi (`score_cutoff` i podobne) muszą być liczbami całkowitymi. `polars` 2.2.0
albo `duckdb` 2.0.1 dochodzą w `analysis/` tylko wtedy, gdy `pandas` nie wystarczy na duże pliki Parquet. Metody
statystyczne wybiera plan analizy w `docs/protocol/`, nie ten zapis.

### Adaptery i zapis odpowiedzi

- Klasy adapterów i ich API opisuje [adapters.md](../specs/adapters.md) §4.3: Anthropic (Messages), OpenAI (Responses,
  `store: false`), Gemini (`generateContent`), Groq, Mistral i inne serwery zgodne z OpenAI (Chat Completions, klient
  `OpenAI` z własnym adresem bazowym; do sprawdzenia przy pierwszym adapterze), Ollama (`/api/chat`).
- Pola dostawcy, których nie ma we wspólnym modelu, przechodzą przez `RawRepresentation` (odpowiedź)
  i `RawRepresentationFactory` (żądanie).
- Powód zakończenia adapter czyta z surowej odpowiedzi dostawcy, nie z `ChatResponse.FinishReason` klienta z SDK:
  klient `Google.GenAI` zamienia `MALFORMED_FUNCTION_CALL` i `UNEXPECTED_TOOL_CALL` na `ToolCalls`, a wartości, których
  nie zna, na `ContentFilter`.
- `ChatResponse` nie niesie nagłówków HTTP, więc surowe żądania i odpowiedzi zapisujemy na poziomie transportu
  (własny `HttpClient` z handlerem; przyjmują go wszystkie trzy SDK).
- Ponawianie w SDK jest wyłączone (`OpenAI` dla .NET domyślnie ponawia do trzech razy). Ponawia własna pętla adaptera
  według [run-settings.md](../protocol/run-settings.md) §6, żeby każda próba trafiła do zapisu. Tempa pilnuje seria
  (`System.Threading.RateLimiting`).

### Model lokalny

- Ollama 0.40.25 (najnowsze wydanie w chwili zapisu), `POST /api/chat` bez strumieniowania. `think`, `num_ctx`,
  `num_predict` i `seed` idą w żądaniu, wartości ustala [run-settings.md](../protocol/run-settings.md) §1-2.
- Okno trzeba wysyłać jawnie: domyślne zależy od pamięci karty graficznej (4096 tokenów, od około 24 GiB 32 768, od
  około 48 GiB 262 144), więc bez niego ten sam przebieg na dwóch komputerach miałby inne warunki.
- Ollama nie ma `tool_choice` ani przełącznika wywołań równoległych. Model może zwrócić kilka wywołań; adapter oddaje
  wszystkie, a środowisko wykonuje je po kolei ([prompts.md](../protocol/prompts.md) §2).
- Wersja modelu w zapisie przebiegu to `digest` z `/api/tags`. Parametrów próbkowania nie wysyłamy poza `seed`;
  wartości z pliku Modelfile czyta się z `/api/show` i zapisuje.
- Inny serwer zgodny z OpenAI obsłuży klasa Chat Completions, ale jego wybór to nowy zapis. Pilotaż modeli lokalnych
  potwierdza Ollamę albo ją zmienia.

### Narzędzia i powtarzalność

- **.NET:** `global.json` z pełną wersją SDK i `rollForward: disable`; Central Package Management
  (`Directory.Packages.props`); `packages.lock.json` (`RestorePackagesWithLockFile`), w CI
  `dotnet restore --locked-mode`. Wersja to najnowsza łatka .NET 10 z dnia, w którym powstaje pierwszy projekt .NET
  (w chwili zapisu 10.0.405).
- **Do rozstrzygnięcia przy przyjęciu: jak ściśle przypiąć SDK.**
  - Propozycja: `disable`, jak wyżej. Dokumentacja .NET zaleca to przy plikach blokady pakietów, bo pakiety dodawane
    niejawnie przez SDK zmieniają się z jego wersją. Cena: każdy instaluje dokładnie tę wersję, a nowsze SDK (na
    przykład samo .NET 11) nie wystarcza.
  - Alternatywa: `latestPatch`. Wystarcza dowolna łatka tego samego pasma nie starsza niż wpis (10.0.4xx), ale pliki
    blokady mogą się różnić między komputerami.
  - `prototype/` ma własny `global.json` z `latestMajor` ([0003](0003-prototyp-srodowiska.md)) i tego wyboru nie
    dotyczy.
- **Python:** uv; `.python-version` z 3.13, `requires-python = ">=3.12"` (wymagają tego `networkx`, `scipy`
  i `scikit-learn`); `uv.lock` w repozytorium, `uv sync --locked` i `uv run --locked`; aktualizacja tylko przez
  `uv lock --upgrade`. uv sam instaluje wersję Pythona z `.python-version`.
- **Sekrety:** klucze API tylko w zmiennych środowiskowych (`.env` poza repozytorium albo `dotnet user-secrets`);
  w konfiguracji eksperymentu tylko nazwa zmiennej.

### Układ repozytorium

- **.NET:** jedno rozwiązanie `AlgoTrace.slnx` w katalogu głównym; projekty
  `src/environment/AlgoTrace.Environment.csproj` (biblioteka), `src/adapters/AlgoTrace.Adapters.csproj` (biblioteka),
  `src/runner/AlgoTrace.Runner.csproj` (aplikacja konsolowa); testy w `tests/dotnet/AlgoTrace.<Moduł>.Tests/`; w
  katalogu głównym `global.json`, `Directory.Build.props` i `Directory.Packages.props`. Projekty środowiska mogą przyjść
  z prototypu ([0003](0003-prototyp-srodowiska.md)) i ten układ dostosowuje się do nich przy przeniesieniu. `prototype/`
  ma osobne rozwiązanie ([0003](0003-prototyp-srodowiska.md)).
- **Python:** jeden workspace uv w katalogu głównym (`pyproject.toml` z `[tool.uv.workspace]`, jeden `uv.lock`,
  `.python-version`); członkowie `src/references`, `src/analyzer` i `src/analysis`, każdy z własnym `pyproject.toml`
  i pakietem `algotrace_<moduł>` (unikalne nazwy importu zamiast ogólnych, jak `analysis`); testy
  w `tests/python/<moduł>/`. Układ plików wewnątrz członka ustala pierwszy kod modułu.
- Dlaczego tak: z katalogu głównego jedno polecenie na język buduje i testuje wszystko (`dotnet build`,
  `dotnet test`, `uv sync --locked --all-packages`, `uv run --locked pytest`), każdy język ma jeden plik blokady,
  a testy zostają w `tests/` obok testów niezależnych od języka.

## Odrzucone

Język:

- **Wszystko w C# / .NET:** brak dojrzałych odpowiedników `statsmodels`, `scipy` i wykresów matplotlib do PDF albo
  PGF, a metody analizy są opisane z narzędziami Pythona.
- **Wszystko w Pythonie:** SDK dostawców są tu najlepiej opisane, a seria mogłaby użyć gotowego szkieletu Inspect AI,
  ale prototyp środowiska w C# trzeba by przepisać. Zostaje zapasem, gdyby zespół znał tylko Pythona.

Pętla i biblioteki do modeli:

- **`UseFunctionInvocation` (`FunctionInvokingChatClient`) i Microsoft Agent Framework 1.29.0**, który go używa (nie ma
  własnej pętli). Kod jest jawny i da się go obserwować przez klienta pod pętlą i middleware funkcji, ale pętla:
  - wysyła dodatkowe zapytanie bez narzędzi po limicie iteracji;
  - kończy się na odpowiedzi bez wywołania, więc nie ma miejsca na przypomnienie;
  - ma własne teksty błędów i wiązanie argumentów, które przyjmuje nadmiarowy klucz;
  - nieznanych wywołań i wywołań po zatrzymaniu nie pokazuje middleware.

  Protokół dałoby się na niej wykonać tylko obejściami, a nieznana funkcja w środku tury, która kończy przebieg
  limitem, nie ma czystego obejścia. Agent Framework dokłada warstwę agenta (instrukcje w opcjach zamiast wiadomości
  systemowej, historia sesji), której środowisko nie potrzebuje. Prototyp ma go tylko do
  przebudowy swojej pętli ([0003](0003-prototyp-srodowiska.md)).
- **Semantic Kernel 1.83.0:** dla `IChatClient` ta sama pętla, w starszych konektorach własna, z innymi tekstami; jego
  następcą jest Agent Framework.
- **LiteLLM, any-llm, aisuite, pydantic-ai:** są w Pythonie, a adaptery w .NET, i dokładają warstwę tłumaczenia między
  API dostawcy a zapisem. LiteLLM, any-llm i aisuite zmieniają przy tym powód zakończenia (`pause_turn` → `length`
  w LiteLLM, → `stop` w any-llm i aisuite); pydantic-ai surowy powód zachowuje.
- **Inspect AI jako szkielet serii:** Python, a środowisko, pętla i analizator i tak byłyby nasze.
- **Vercel AI SDK:** trzeci język w projekcie. Pola dostawców przekazuje.
- **`Mistral.SDK`:** społecznościowy, ostatnie wydanie 10.2025; Mistral przez klienta `OpenAI`.
- **`NJsonSchema` 11.6.2:** nie obsługuje w pełni JSON Schema 2020-12. Zostaje zapasem, gdyby zmieniła się umowa
  binariów `JsonSchema.Net`; drugim zapasem jest walidacja tylko w Pythonie. Dziś kod `JsonSchema.Net` jest na MIT,
  a binaria na umowie OSMF: opłata tylko przy działalności zarobkowej od 10 000 USD przychodu rocznie, więc projekt
  studencki nie płaci. Umowa pozwala te binaria rozpowszechniać; to, że nasze wydania ich nie zawierają (0002), jest
  wyborem projektu, nie wymogiem umowy.

Serwer modeli lokalnych:

- **Ollama przez `/v1/chat/completions`** (wybór z 0001): nie przyjmuje `num_ctx` ani innych `options`, więc okno trzeba
  by ustawiać poza żądaniem, osobno na każdym komputerze.
- **LM Studio:** przy nierozpoznanym szablonie modelu oddaje wynik narzędzia jako wiadomość roli `user`.
  `tool_choice` obsługuje i opisuje, wbrew temu, co pisze 0001.
- **vLLM:** daje najwięcej gwarancji (`tool_choice: required`, `strict`), ale na Windows działa tylko przez WSL. Karta
  graficzna nie jest konieczna (są wersje na procesor).
- **llama.cpp `llama-server`:** obsługuje `tool_choice: required`, a szablony narzędzi (`--jinja`) ma włączone
  domyślnie. Zostaje zapasem dla modelu, który w Ollamie gubi wywołania.

## Skutki

- Na każdym komputerze, który uruchamia całość, potrzebne są .NET SDK 10 w wersji z `global.json` i uv; Ollama tylko do
  modelu lokalnego.
- Dwa zestawy testów; w CI dwa zadania (`actions/setup-dotnet@v6` z `global-json-file` i `astral-sh/setup-uv`
  z pełną wersją, np. `v10.4.2`, albo z SHA), na publicznym repozytorium bez opłat. Workflow powstaje osobno.
- Te same przykłady z `schemas/` są walidowane po obu stronach (`JsonSchema.Net` i `jsonschema`), żeby oba języki
  rozumiały format tak samo.
- Limit kroków (liczony z kosztu najwolniejszego wzorca), instancja i ziarno przechodzą między wzorcami (Python)
  a środowiskiem (C#) tylko przez konfigurację eksperymentu i zapis przebiegu. Analizator używa publicznego API pakietu
  `algotrace_references` ([analyzer.md](../specs/analyzer.md)).
- Do przejęcia środowiska adaptery i analizator testuje się na atrapie środowiska i na fałszywym `IChatClient`, bez
  płatnych API.
- `run_start` każdego przebiegu zapisuje wersje SDK i języka oraz skróty plików blokady.
- README każdego modułu w `src/` mówi, w jakim jest języku i jak go zbudować, uruchomić i przetestować; `.gitignore`
  ma wpisy .NET i Pythona, a pliki blokady i wersji są w repozytorium.
- Po przyjęciu znika wiersz 6 z [open-questions.md](../project/open-questions.md) i odpowiednie punkty sekcji 10
  w [adapters.md](../specs/adapters.md) i [environment.md](../specs/environment.md). Przykład konfiguracji Ollamy
  w `schemas/` (wiersz 7) wymaga osobnej poprawki.
- Ryzyko: jeśli zespół zna tylko Pythona, adaptery i seria w C# są progiem wejścia; wtedy nowy zapis (np. wszystko
  w Pythonie).
- Nie sprawdzono na żywo: `/api/chat` z narzędziami i oknem z żądania na wybranym modelu (tylko kod serwera), Groq
  i Mistral przez klienta `OpenAI` w `IChatClient`. Pierwszy adapter każdego z nich zaczyna od tej próby.

Źródła (linki do gałęzi `main` pokazują stan bieżący, nie stan z chwili zapisu): kod Ollamy 0.40.25
([openai.go](https://github.com/ollama/ollama/blob/v0.40.25/openai/openai.go),
[types.go](https://github.com/ollama/ollama/blob/v0.40.25/api/types.go),
[routes.go](https://github.com/ollama/ollama/blob/v0.40.25/server/routes.go)); pętla
[FunctionInvokingChatClient](https://github.com/dotnet/extensions/blob/main/src/Libraries/Microsoft.Extensions.AI/ChatCompletion/FunctionInvokingChatClient.cs)
i [Agent Framework](https://github.com/microsoft/agent-framework);
[klient Google.GenAI](https://github.com/googleapis/dotnet-genai/blob/main/Google.GenAI/GoogleGenAIChatClient.cs);
[global.json](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json) i
[aktualizacja SDK](https://learn.microsoft.com/en-us/dotnet/core/install/upgrade);
[wydania .NET 10](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json);
[LiteLLM 1.114.2](https://github.com/BerriAI/litellm/tree/v1.114.2),
[any-llm 1.59.2](https://github.com/mozilla-ai/any-llm/tree/1.59.2);
[dziennik zmian API LM Studio](https://lmstudio.ai/docs/developer/api-changelog).
