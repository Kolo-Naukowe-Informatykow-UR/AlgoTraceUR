# Tool-Calling Sandbox

An assistant solves small algorithmic tasks whose data it can reach only through tool calls, and the sandbox
measures how reliably large language models do this. Each task hides its state (a list to sort, a sorted list to
search, the pegs of a Tower of Hanoi); the model sees only a short description and a few tools. The sandbox records
every model request and every tool call of a run and reports success, efficiency against a reference algorithm,
invalid calls, recovery after errors and completion when tools fail on purpose.

The agent loop is [Microsoft Agent Framework](https://learn.microsoft.com/agent-framework/) for .NET
(`Microsoft.Agents.AI`); the models are Gemini and Gemma models through the public Gemini API (`Google.GenAI`). A
scripted model plays fixed algorithms through the same loop, so everything except the real model runs offline.

## Requirements

- .NET SDK 10.0.401 or newer.
- For runs on Gemini: a Gemini API key from [Google AI Studio](https://aistudio.google.com/apikey). The Free tier is
  enough; its per-minute and per-day request limits decide how fast a plan runs (see "Limits and errors").
- Offline plans and all tests need no key and no network.

## API key

The sandbox reads the key from an environment variable, by default `GEMINI_API_KEY`. Keep it there and nowhere else.

Windows (PowerShell): the command asks for the key and saves it as a user variable; open a new terminal after it.

```powershell
[Environment]::SetEnvironmentVariable('GEMINI_API_KEY', (Read-Host 'Gemini API key'), 'User')
```

Linux or macOS: the command asks for the key and exports it for the current shell. To keep it, add the same
`export` line with the key to `~/.bashrc` or `~/.zshrc`.

```bash
read -rs -p 'Gemini API key: ' GEMINI_API_KEY && export GEMINI_API_KEY
```

On Windows the sandbox also reads the user variable when the process does not have it yet, so a terminal opened
before the variable was set still works. The key never reaches a file or the console: every error text, run file
and log line is redacted, and the values of `GEMINI_API_KEY`, `GEMINI_API_KEY_2` and `GEMINI_API_KEY_3` are replaced
with `***`. A model of a plan can read another variable through `apiKeyVariable`.

## Build and test

Run both from the repository root; `global.json` there selects the Microsoft.Testing.Platform runner that xUnit v3
needs.

```bash
dotnet build
dotnet test
```

Warnings are errors in all three projects. The tests use the scripted model through the real agent loop: every task
family, the call budget, the round limit, a text answer instead of the final tool, validation, binding and unknown
function errors, several calls in one response, calls after the final tool, injected faults and timeouts, too many
errors in a row, the active time limit, provider errors, retries, daily quota stops, resuming and key redaction.

## Commands

```bash
dotnet run --project src/ToolCallingSandbox -- generate --plan plans/offline.json --out ../experiments/offline
dotnet run --project src/ToolCallingSandbox -- run --experiment ../experiments/offline
dotnet run --project src/ToolCallingSandbox -- report --experiment ../experiments/offline
```

| Command | Options | What it does |
|---|---|---|
| `generate` | `--plan <file>` `--out <folder>` | copies the plan to `plan.json` and writes every task instance to `instances.json`; refuses a folder that already has runs |
| `run` | `--experiment <folder>` `[--model <key>]` `[--max-runs <n>]` | runs every run of the plan that has no file yet, one summary line per run; `--model` keeps one model of the plan, `--max-runs` stops after n new runs |
| `report` | `--experiment <folder>` | reads all run files and writes `runs.csv` and the `report/` folder |

Keep experiment folders outside the repository, for example next to the clone as above. To use the per-model limits
of the Free tier in parallel, run each model in its own terminal:

```bash
dotnet run --project src/ToolCallingSandbox -- run --experiment ../experiments/smoke --model flash-lite
dotnet run --project src/ToolCallingSandbox -- run --experiment ../experiments/smoke --model flash
```

## Showcase

A local web page shows a run as it happens. It is a separate ASP.NET Core project in the same solution and uses the
same agent runner, tools, metering and records as the command line; the page itself is plain HTML, CSS and
JavaScript with no external libraries, so it works without internet access when it runs on the scripted model.

```bash
dotnet run --project src/ToolCallingSandbox.Showcase -- --experiments ../experiments
```

Then open `http://localhost:5080`. `--experiments` is optional: a folder whose subfolders are experiment folders
(`main`, `pilot`, ...); without it the Replay and Results views stay empty. `--urls` sets another address and
`--settings` another file than `showcase.json` next to the program.

| View | What it shows |
|---|---|
| Live run | one run on a chosen model, task, size and fault rate, streamed from the server as server-sent events: the hidden state as the model's tool calls change it (bars of the list to sort, the sorted list with every read and the target, the three pegs), the same instance solved by the reference algorithm call for call, every request and tool call with its outcome, injected faults and invalid calls flashing on the stage, provider retries, counters of requests, calls, errors and tokens, the calls against the reference and the budget, and at the end the check of the environment |
| Replay | every run file of an experiment folder played back on the same stage at 1x, 4x or 16x |
| Results | per model totals, success rate per task with 95 % Wilson intervals, calls against the reference algorithm and completion despite injected faults, computed by the same metrics as `report` |

`showcase.json` has the plan format: its models are the ones offered (the scripted model, the scripted model with
invalid calls, and two Gemini models on `GEMINI_API_KEY`), its sizes and fault rates are the choices, and its limits
apply to every live run. A model whose key variable is not set is shown but cannot be chosen. Only one live run
runs at a time, and all live runs share one pacer, so the Free tier spacing holds across runs. Live runs are not
saved; the experiment folders stay the only results.

## Plans

| Plan | Models | Runs | Use |
|---|---|---|---|
| `plans/offline.json` | `scripted`, `scripted-noisy` | 30 | the whole pipeline without a key, about a minute |
| `plans/smoke.json` | `gemini-3.5-flash-lite`, `gemini-3.6-flash` | 8 | a first check of the key, quotas and run files, about 60 requests |
| `plans/pilot.json` | `gemini-3.5-flash-lite`, `gemma-4-31b-it`, `gemini-3.1-flash-lite` | 27 | one repetition of every cell of experiment E1; picks the second model of the main plan |
| `plans/main.json` | `gemini-3.5-flash-lite`, `gemini-3.1-flash-lite` | 32 | E1 (24 runs: 2 repetitions of sort 5 and 10, search 7 and 127, Hanoi 3 and 4) and E3 (8 runs: 2 repetitions of search 127 and Hanoi 4 at 20 % faults); kept small on purpose: about 200 to 350 requests per model, within one daily Free-tier quota (500 requests); 60 min of active time per run |

A plan is a JSON file:

```json
{
  "name": "main",
  "seed": 20261123,
  "models": [
    { "key": "flash-lite", "provider": "gemini", "modelId": "gemini-3.5-flash-lite", "apiKeyVariable": "GEMINI_API_KEY",
      "minRequestIntervalMs": 6000, "attemptTimeoutMs": 60000, "maxAttempts": 6 }
  ],
  "experiments": [
    { "name": "e1", "repetitions": 2, "faultRates": [0], "sizes": { "sort": [5, 10], "search": [7, 127], "hanoi": [3, 4] } },
    { "name": "e3", "repetitions": 2, "faultRates": [0.2], "sizes": { "search": [127], "hanoi": [4] } }
  ],
  "limits": { "callTimeoutMs": 2000, "faultDelayMs": 3000, "activeRunMinutes": 60, "wallRunMinutes": 240,
              "maxConsecutiveErrors": 5, "providerRepeats": 1 }
}
```

- `provider` is `gemini` or `scripted`. A scripted model can add `scenarios`: `invalid-first`, `binding-error`,
  `unknown-tool`, `multi-call`, `after-final`, `never-finish`, `text-answer`.
- Every experiment runs every family and size it lists at every fault rate, `repetitions` times, on every model.
- The run id is `{experiment}-{model}-{family}-{size}-r{repetition}-f{fault percent}`, for example
  `e3-flash-lite-hanoi-4-r02-f20`. The instance id is `{family}-{size}-r{repetition}`, so experiments of one plan
  share their instances.
- The seed of an instance is the 32-bit FNV-1a hash of `"{plan seed}:{instance id}"`, so the same plan always gives
  the same instances, on any machine.

## Task families

| Family | Size | Tools | Final tool | Call budget | Reference calls |
|---|---|---|---|---|---|
| `sort` | n elements, a permutation of 1..n | `compare(i, j)`, `swap(i, j)` | `finish()` | 2 x (n(n-1) + 1) | insertion sort on neighbours + 1 |
| `search` | n distinct sorted values from 1..10n, target given in the prompt | `read(index)` | `answer(index)` | 2 x (n + 1) | binary search reads + 1 |
| `hanoi` | d disks on peg 0, goal peg 2 | `move(from, to)` | `finish()` | 2 x 2^d | 2^d |

Positions and pegs start at 0. A call that breaks a rule returns `error: <category>: <message>` and changes nothing.
The categories are `index_out_of_range`, `same_index`, `invalid_peg`, `same_peg`, `empty_peg`, `larger_on_smaller`
and `already_finished`. A run succeeds when the final tool returns without an error and the hidden state is right.

## Experiment folder

```
plan.json            copy of the plan
instances.json       every task instance, hidden state included
runs/<run-id>.json   one file per finished run
stops.log            one line per stop at a daily quota
runs.csv             one row per run, written by report
report/              summary, efficiency, end reasons and faults as CSV and Markdown, PNG charts
```

The charts are `success-vs-size-<family>.png` (success rate with 95% Wilson intervals per model),
`efficiency-<family>.png` (calls divided by the reference calls of successful runs) and `faults-<family>.png`
(success rate at each fault rate).

## Run record

Each `runs/<run-id>.json` has:

- the run (`spec`), its start time, the model version the provider reported, `success` and `endReason`;
- counts: calls, validation errors by category, binding errors, unknown functions, injected faults and timeouts,
  calls not executed, error events and the ones recovered (the next call succeeded), comparisons for `sort`;
- requests and their attempts, input, output, reasoning and cached tokens, wall, active and model time, the median
  request latency;
- the reference calls, the lower bound of comparisons for `sort` and the call budget;
- `requestLog`: every logical request with its attempts (outcome `ok`, `429`, `5xx`, `timeout`, `network` or an HTTP
  status, duration, wait before it, redacted error) and `callLog`: every call the model returned, with its round,
  position, arguments, outcome, result and whether it changed the state.

End reasons: `finished` and `answered` (the final tool), `text_answer` (text without the final tool), `call_budget`,
`round_limit` (the loop ran out of rounds), `consecutive_errors` (too many failing calls in a row), `run_timeout`
(active or wall time) and `provider_error` (kept out of the success rates and counted on its own).

## Exit codes

| Code | Meaning |
|---|---|
| 0 | done |
| 1 | unexpected error |
| 2 | bad options, an invalid plan, or a missing API key (only the variable name is printed) |
| 3 | the daily request quota of a model is used up; run the same command again after it resets (midnight Pacific time) |
| 130 | cancelled with Ctrl+C; the current run is not saved |

## Limits and errors

- **Resuming**: `run` skips every run whose file exists. A run file is written to `<run-id>.json.tmp` and then
  renamed, so a killed process never leaves half a file. Stopping and starting again loses at most the current run.
- **Pacing**: request starts of one process are at least `minRequestIntervalMs` apart. The plans use 6 s for
  `gemini-3.5-flash-lite` (10 requests per minute) and 13 s for `gemini-3.6-flash`, whose Free tier allowed only 5
  requests per minute and 20 per day when the plans were written; the pilot uses 6 s for every model. Check the
  current limits of your key in Google AI Studio before a long plan (the API itself does not report them; only the
  body of a 429 response names the quota and its value, which `stops.log` keeps); a model that has fewer requests per
  day than a plan needs takes several days.
- **Retries**: the Gemini client sends one attempt per call and the sandbox retries by itself: timeouts
  (`attemptTimeoutMs`), 429 per-minute quota, 500, 502, 503, 504 and network errors, up to `maxAttempts`, waiting
  `max(retryDelay, min(2^n s + jitter, 60 s))`. A 429 on a per-day quota stops the experiment at once (exit code 3).
  Other 4xx errors are not retried. After the last attempt the run is repeated once from zero
  (`providerRepeats`) and then saved with `provider_error`.
- **Tool calls**: every call has a timeout (`callTimeoutMs`). With a fault rate above 0 each call fails with that
  probability, half of the time with an error and half of the time by hanging longer than the timeout
  (`faultDelayMs`); the faults depend only on the run id, so a run repeats exactly.
- **Run limits**: the call budget of the instance, `maxConsecutiveErrors` failing rounds in a row, `activeRunMinutes`
  of active time (requests and tool calls, without waits) and `wallRunMinutes` of wall time. The smoke and pilot
  plans use 15 and 120 minutes; the main plan uses 60 and 240, because a model on the Free tier may need 30 s or
  more per request and the call budget already stops a run that loops.

## Project layout

```
src/ToolCallingSandbox/
  Tasks/         task instances, environments with their tools, reference algorithms, stable hash
  Models/        model specs, Gemini gateway, request metering with pacing and retries, scripted model, key redaction
  Agent/         agent runner, call recorder middleware, fault injection, prompts, run records
  Experiments/   plans, run store, experiment runner
  Reporting/     metrics, tables and charts
src/ToolCallingSandbox.Showcase/
  wwwroot/       the page: stages of the three task families, reference algorithms, call stream, result charts
  LiveRuns.cs    live runs as server-sent events through the run observer of the agent runner
  ExperimentLibrary.cs  run files and metrics of experiment folders for replays and results
tests/ToolCallingSandbox.Tests/
plans/
```
