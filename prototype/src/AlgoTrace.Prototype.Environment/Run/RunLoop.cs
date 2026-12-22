using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Environment;

// the loop of one run by the protocol (environment.md section 5): our own, no function invocation of the library
public sealed class RunLoop(IClock clock)
{
    public const string SchemaVersion = "2.0";
    public const string EnvVersion = "0.1.0";

    // run-settings.md section 5: input of the last request + its output + 512 > num_ctx - num_predict
    public const int ContextMargin = 512;

    // run-settings.md section 4: a fourth answer without a call ends the run, also when not in a row
    public const int MaxTextTurns = 3;

    public async Task<RunOutcome> RunAsync(
        RunSpec spec, IChatClient model, IRunEventSink sink, ICostGuard costGuard, CancellationToken ct = default)
    {
        var run = new Run(spec, clock, sink);
        run.Start();
        try
        {
            await run.LoopAsync(model, costGuard, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run.Interrupt();
        }

        return run.End();
    }

    private sealed class Run(RunSpec spec, IClock clock, IRunEventSink sink)
    {
        private static readonly CallCheck AfterDone = new(ValidationErrors.AfterDone, null, ToolMessages.AfterDone);

        private readonly ToolSet _tools = ToolSet.For(spec.ToolSet, spec.Prompt.Variant);
        private readonly FaultSchedule _faults = new(spec.Faults);
        private readonly List<ChatMessage> _messages = [];
        private readonly Dictionary<string, int> _executedByTool = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _byError = new(StringComparer.Ordinal);

        private ITaskState _state = null!;
        private ChatOptions _options = null!;
        private string _reminder = "";
        private DateTimeOffset _start;
        private string _inputKind = "task";
        private int _turn, _step, _errorsInRow, _textTurns, _textInRow, _reminders, _parallelTurns, _injected, _skipped;
        private bool _doneCalled;
        private TokenUsage _usage = TokenUsage.None;
        private Cost? _cost;
        private string? _endReason;
        private RunError? _error;
        private string? _errorKind;
        private string? _supersededBy;

        private Price? Price => spec.Header.Price;

        public void Start()
        {
            var instance = spec.Instance;
            var task = instance["task"]!.GetValue<string>();
            var n = (int)TaskStates.Integer(instance["n"]);
            long? target = task == TaskFamilies.Search ? TaskStates.Integer(instance["initial_state"]!["target"]) : null;
            _state = TaskStates.Create(instance, _tools, spec.CompareResultFormat);

            var system = PromptText.Fill(spec.Prompt.System, task, n, target);
            var taskText = PromptText.Fill(spec.Prompt.Task, task, n, target);
            _reminder = PromptText.Fill(spec.Prompt.Reminder, task, n, target);
            _messages.Add(new ChatMessage(ChatRole.System, system));
            _messages.Add(new ChatMessage(ChatRole.User, taskText));
            _options = new ChatOptions
            {
                Tools = [.. _tools.Tools.Select(t => AIFunctionFactory.CreateDeclaration(
                    t.Name, t.Description, JsonSerializer.SerializeToElement(t.Parameters)))],
                ToolMode = ChatToolMode.Auto,
                AllowMultipleToolCalls = true,
                MaxOutputTokens = spec.Limits.MaxOutputTokensPerTurn,
                AdditionalProperties = new() { [ChatKeys.StrictTools] = spec.Header.StrictTools },
            };
            _cost = Price is null ? null : new Cost(0m, Price.Currency);
            _start = Now();
            sink.Write(RunStart(task, n, PromptText.Sha256(system, taskText), _start));
        }

        public async Task LoopAsync(IChatClient model, ICostGuard costGuard, CancellationToken ct)
        {
            while (_endReason is null)
            {
                ct.ThrowIfCancellationRequested();
                var sent = Now();
                var response = await model.GetResponseAsync(_messages, _options.Clone(), ct).ConfigureAwait(false);
                if (Failed(response))
                {
                    return;
                }

                _turn++;
                var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
                var usage = UsageOf(response);
                var cost = Price?.CostOf(usage);
                _usage = _usage.Add(usage);
                _cost = cost is null ? _cost : _cost!.Add(cost);
                sink.Write(ModelTurn(response, calls, usage, cost, (long)(Now() - sent).TotalMilliseconds));

                var results = Calls(calls);
                if (calls.Count == 0)
                {
                    _textTurns++;
                    _textInRow++;
                    if (_textInRow > spec.Limits.MaxReminders || _textTurns > MaxTextTurns)
                    {
                        _endReason = EndReasons.NoToolCall;
                    }
                }

                if (_endReason is not null || StopAfterTurn(costGuard, usage))
                {
                    return;
                }

                _messages.AddRange(response.Messages);
                if (calls.Count == 0)
                {
                    _messages.Add(new ChatMessage(ChatRole.User, _reminder));
                    _reminders++;
                    _inputKind = "reminder";
                }
                else
                {
                    _messages.Add(new ChatMessage(ChatRole.Tool, results));
                    _inputKind = "tool_results";
                }
            }
        }

        public void Interrupt()
        {
            _endReason = EndReasons.Interrupted;
            _error = new RunError("interrupted", "the run was cancelled before its end");
        }

        public RunOutcome End()
        {
            var end = Now();
            sink.Write(RunEnd(end));
            return new RunOutcome(spec.Header.RunId, _endReason!, _state.IsSolved, _step, _turn, _cost, _error,
                _errorKind, _supersededBy);
        }

        // a request that failed after all attempts: no model_turn, the run ends (environment.md section 4)
        private bool Failed(ChatResponse response)
        {
            var kind = Text(response.AdditionalProperties, ChatKeys.ErrorKind);
            if (kind is null)
            {
                return false;
            }

            _errorKind = kind;
            _endReason = _errorKind == ErrorKinds.ContextExceeded ? EndReasons.ContextExceeded : EndReasons.ApiError;
            _error = new RunError(
                Text(response.AdditionalProperties, ChatKeys.ErrorType) ?? _errorKind,
                Text(response.AdditionalProperties, ChatKeys.ErrorMessage) ?? "");
            _supersededBy = _errorKind is ErrorKinds.ApiError or ErrorKinds.DailyLimit ? spec.RetryRunId : null;
            return true;
        }

        // the calls of one turn in order; the results for the next request
        private List<AIContent> Calls(List<FunctionCallContent> calls)
        {
            if (calls.Count == 0)
            {
                return [];
            }

            _textInRow = 0;
            _parallelTurns += calls.Count > 1 ? 1 : 0;
            var results = new List<AIContent>();
            for (var index = 0; index < calls.Count; index++)
            {
                var call = calls[index];
                var arguments = CallArguments.Parse(ArgumentsRaw(call));
                if (_endReason is EndReasons.StepLimit or EndReasons.TooManyErrors)
                {
                    _skipped++;
                    sink.Write(ToolCall(null, index, call, arguments, false, CallCheck.Valid, null, _endReason, null));
                    continue;
                }

                _step++;
                var isDone = _tools.Find(call.Name)?.MainName == "done";
                var check = _endReason is null ? _state.Validate(call.Name, arguments) : AfterDone;
                JsonObject? fault = null;
                string result;
                var executed = false;
                if (!check.IsValid)
                {
                    result = check.Message!;
                    _byError[check.Error!] = _byError.GetValueOrDefault(check.Error!) + 1;
                    _errorsInRow += check.Error == ValidationErrors.AfterDone ? 0 : 1;
                }
                else if (!isDone && (fault = _faults.Next(call.Name)) is not null)
                {
                    result = spec.Faults!.Message;
                    _injected++;
                }
                else
                {
                    result = _state.Apply(call.Name, arguments!);
                    executed = true;
                    _errorsInRow = 0;
                    _executedByTool[call.Name] = _executedByTool.GetValueOrDefault(call.Name) + 1;
                    _doneCalled |= isDone;
                }

                sink.Write(ToolCall(_step, index, call, arguments, executed, check, fault, null, result));
                results.Add(new FunctionResultContent(call.CallId, result)
                {
                    AdditionalProperties = executed ? null : new() { [ChatKeys.IsError] = true },
                });

                // run-settings.md section 8: done, too_many_errors, step_limit, the first one ends the run
                if (_endReason is null)
                {
                    _endReason = executed && isDone ? (_state.IsSolved ? EndReasons.DoneSolved : EndReasons.DoneUnsolved)
                        : _errorsInRow >= spec.Limits.MaxErrors ? EndReasons.TooManyErrors
                        : _step >= spec.Limits.MaxSteps ? EndReasons.StepLimit
                        : null;
                }
            }

            return results;
        }

        // after a turn that did not end the run: budget, run time, context of a local model
        private bool StopAfterTurn(ICostGuard costGuard, TokenUsage usage)
        {
            if (costGuard.StopAfterTurn(_cost?.Amount ?? 0m))
            {
                _endReason = EndReasons.CostLimit;
            }
            else if (Now() - _start >= TimeSpan.FromSeconds(spec.Limits.RunTimeoutS))
            {
                _endReason = EndReasons.TimeLimit;
            }
            else if (spec.ContextBudgetTokens is { } budget && (usage.Input ?? 0) + (usage.Output ?? 0) + ContextMargin > budget)
            {
                _endReason = EndReasons.ContextExceeded;
                _errorKind = ErrorKinds.ContextExceeded;
                _error = new RunError(ErrorKinds.ContextExceeded,
                    $"input {usage.Input ?? 0} + output {usage.Output ?? 0} + {ContextMargin} tokens exceed the budget of {budget}");
            }

            return _endReason is not null;
        }

        private JsonObject RunStart(string task, int n, string promptSha256, DateTimeOffset ts)
        {
            var h = spec.Header;
            var instance = spec.Instance;
            var record = Event("run_start", ts);
            record.Remove("ts");
            record["run_attempt"] = h.RunAttempt;
            record["ts"] = Ts(ts);
            record["series"] = h.Series;
            record["series_id"] = h.SeriesId;
            record["config_sha256"] = h.ConfigSha256;
            record["condition"] = h.Condition;
            record["model_key"] = h.ModelKey;
            record["provider"] = h.Provider;
            record["model_requested"] = h.ModelRequested;
            record["model_version"] = h.ModelVersion;
            record["api_version"] = h.ApiVersion;
            record["settings_sent"] = h.SettingsSent.DeepClone();
            record["parallel_tool_calls"] = h.ParallelToolCalls;
            record["strict_tools"] = h.StrictTools;
            record["task"] = task;
            record["n"] = n;
            record["instance_id"] = instance["instance_id"]!.DeepClone();
            record["instance_seed"] = instance["seed"]?.DeepClone();
            record["repetition"] = h.Repetition;
            record["initial_state"] = instance["initial_state"]!.DeepClone();
            record["prompt"] = new JsonObject
            {
                ["prompt_id"] = spec.Prompt.PromptId,
                ["prompt_variant"] = spec.Prompt.Variant,
                ["language"] = spec.Prompt.Language,
                ["announcement_requested"] = spec.Prompt.AnnouncementRequested,
                ["sha256"] = promptSha256,
            };
            record["tools"] = new JsonObject
            {
                ["tool_set"] = _tools.Name,
                ["names"] = new JsonArray([.. _tools.Names.Select(name => (JsonNode)name)]),
                ["compare_result_format"] = spec.CompareResultFormat,
                ["sha256"] = _tools.Sha256,
            };
            record["limits"] = spec.Limits.ToJson();
            record["faults"] = spec.Faults?.ToJson();
            record["price"] = h.Price?.ToJson();
            record["env_version"] = EnvVersion;
            record["runner_version"] = h.RunnerVersion;
            record["software"] = h.Software.DeepClone();
            return record;
        }

        private JsonObject ModelTurn(
            ChatResponse response, List<FunctionCallContent> calls, TokenUsage usage, Cost? cost, long measuredMs)
        {
            var extra = response.AdditionalProperties;
            var contents = response.Messages.SelectMany(m => m.Contents).ToList();
            var record = Event("model_turn", Now());
            record["turn"] = _turn;
            record["input_kind"] = _inputKind;
            record["model_returned"] = response.ModelId;
            record["response_id"] = response.ResponseId;
            if (extra is not null && extra.ContainsKey(ChatKeys.SystemFingerprint))
            {
                record["system_fingerprint"] = Text(extra, ChatKeys.SystemFingerprint);
            }

            record["finish_reason"] = FinishReason(response.FinishReason);
            record["finish_reason_raw"] = Text(extra, ChatKeys.FinishReasonRaw) ?? response.FinishReason?.Value;
            record["text"] = Joined(contents.OfType<TextContent>().Select(c => c.Text));
            var reasoning = Joined(contents.OfType<TextReasoningContent>().Select(c => c.Text));
            if (reasoning is not null)
            {
                record["reasoning_text"] = reasoning;
            }

            record["tool_calls"] = new JsonArray([.. calls.Select((call, index) => (JsonNode)new JsonObject
            {
                ["id"] = call.CallId,
                ["name"] = call.Name,
                ["arguments_raw"] = ArgumentsRaw(call),
                ["index_in_turn"] = index,
            })]);
            record["usage"] = usage.ToJson();
            record["cost"] = cost?.ToJson();
            record["latency_ms"] = Number(extra, ChatKeys.LatencyMs) ?? measuredMs;
            record["attempts"] = Number(extra, ChatKeys.Attempts) ?? 1;
            if (Retries(extra) is { Count: > 0 } retries)
            {
                record["retries"] = retries;
            }

            record["raw_ref"] = Text(extra, ChatKeys.RawRef);
            return record;
        }

        private JsonObject ToolCall(int? step, int index, FunctionCallContent call, JsonObject? arguments, bool executed,
            CallCheck check, JsonObject? fault, string? skipped, string? result)
        {
            var record = Event("tool_call", Now());
            record["step"] = step;
            record["turn"] = _turn;
            record["index_in_turn"] = index;
            record["call_id"] = call.CallId;
            record["tool"] = call.Name;
            record["arguments"] = arguments?.DeepClone();
            record["executed"] = executed;
            record["validation_error"] = check.Error;
            record["validation_detail"] = check.Detail;
            record["injected_fault"] = fault;
            record["skipped_reason"] = skipped;
            record["is_error"] = step is not null && !executed;
            record["result"] = result;
            record["state_after"] = _state.Snapshot();
            return record;
        }

        private JsonObject RunEnd(DateTimeOffset ts)
        {
            var record = Event("run_end", ts);
            record["end_reason"] = _endReason;
            record["solved"] = _state.IsSolved;
            record["done_called"] = _doneCalled;
            record["final_state"] = _state.State();
            record["steps"] = _step;
            record["turns"] = _turn;
            record["counts"] = new JsonObject
            {
                ["executed_by_tool"] = Counts(_tools.Names, _executedByTool),
                ["validation_errors"] = _byError.Values.Sum(),
                ["by_validation_error"] = Counts(ValidationErrors.InOrder, _byError),
                ["injected_faults"] = _injected,
                ["skipped_calls"] = _skipped,
                ["text_turns"] = _textTurns,
                ["reminders"] = _reminders,
                ["parallel_turns"] = _parallelTurns,
            };
            record["usage_total"] = _usage.ToJson();
            record["cost"] = _cost?.ToJson();
            record["duration_ms"] = (long)(ts - _start).TotalMilliseconds;
            record["error"] = _error is null ? null : new JsonObject { ["type"] = _error.Type, ["message"] = _error.Message };
            record["superseded_by"] = _supersededBy;
            return record;
        }

        private JsonObject Event(string name, DateTimeOffset ts) => new()
        {
            ["schema_version"] = SchemaVersion,
            ["event"] = name,
            ["run_id"] = spec.Header.RunId,
            ["ts"] = Ts(ts),
        };

        // utc to the millisecond, as the file has it
        private DateTimeOffset Now()
        {
            var now = clock.UtcNow.ToUniversalTime();
            return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
        }

        private static string Ts(DateTimeOffset ts) => ts.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        // counts in the order of the names; names never counted stay out
        private static JsonObject Counts(IEnumerable<string> order, Dictionary<string, int> counts)
        {
            var record = new JsonObject();
            foreach (var name in order.Concat(counts.Keys.Order(StringComparer.Ordinal)).Distinct())
            {
                if (counts.TryGetValue(name, out var count))
                {
                    record[name] = count;
                }
            }

            return record;
        }
    }

    // the string the provider sent; a client without it gets the parsed arguments back as json
    private static string ArgumentsRaw(FunctionCallContent call) =>
        Text(call.AdditionalProperties, ChatKeys.ArgumentsRaw)
        ?? JsonSerializer.Serialize(call.Arguments ?? new Dictionary<string, object?>());

    private static TokenUsage UsageOf(ChatResponse response)
    {
        var usage = response.Usage;
        long? cacheWrite = usage?.AdditionalCounts is { } counts && counts.TryGetValue(ChatKeys.CacheWrite, out var write)
            ? write
            : null;
        return new TokenUsage(usage?.InputTokenCount, usage?.CachedInputTokenCount, cacheWrite, usage?.OutputTokenCount,
            usage?.ReasoningTokenCount);
    }

    // values of finish_reason in common.v2; the library's tool_calls is tool_call there
    private static string FinishReason(ChatFinishReason? reason) => reason?.Value switch
    {
        null => "other",
        "tool_calls" => "tool_call",
        "tool_call" or "stop" or "length" or "content_filter" or "pause" or "error" or "other" => reason.Value.Value,
        _ => "other",
    };

    private static string? Joined(IEnumerable<string> parts)
    {
        var list = parts.ToList();
        return list.Count == 0 ? null : string.Concat(list);
    }

    private static string? Text(AdditionalPropertiesDictionary? extra, string key) =>
        extra is not null && extra.TryGetValue(key, out var value) ? value switch
        {
            null => null,
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonValue node when node.TryGetValue(out string? text) => text,
            _ => value.ToString(),
        } : null;

    private static long? Number(AdditionalPropertiesDictionary? extra, string key) =>
        extra is not null && extra.TryGetValue(key, out var value) ? value switch
        {
            null => null,
            JsonElement { ValueKind: JsonValueKind.Number } element => element.GetInt64(),
            JsonValue node when node.TryGetValue(out long number) => number,
            IConvertible convertible => convertible.ToInt64(CultureInfo.InvariantCulture),
            _ => null,
        } : null;

    // algotrace.retries: a json array of {status, error_type, wait_ms}
    private static JsonArray? Retries(AdditionalPropertiesDictionary? extra) =>
        extra is not null && extra.TryGetValue(ChatKeys.Retries, out var value) ? value switch
        {
            JsonArray array => (JsonArray)array.DeepClone(),
            JsonElement { ValueKind: JsonValueKind.Array } element => JsonNode.Parse(element.GetRawText())!.AsArray(),
            string text => JsonNode.Parse(text)!.AsArray(),
            _ => null,
        } : null;
}
