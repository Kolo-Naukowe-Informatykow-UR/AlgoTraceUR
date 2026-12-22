namespace AlgoTrace.Prototype.Adapters;

public delegate ProviderChatClient AdapterFactory(
    ModelEntry model, AdapterRetryOptions retry, AdapterRunContext run, AdapterHooks? hooks);

// provider of the config -> adapter class; a new provider is one class and one line in Default
public sealed class ProviderRegistry
{
    readonly IReadOnlyDictionary<string, AdapterFactory> _factories;

    ProviderRegistry(IReadOnlyDictionary<string, AdapterFactory> factories) => _factories = factories;

    public static ProviderRegistry Empty { get; } = new(new Dictionary<string, AdapterFactory>(StringComparer.Ordinal));

    public static ProviderRegistry Default { get; } = Empty
        .With("anthropic", (model, retry, run, hooks) => new AnthropicClient(model, retry, run, hooks))
        .With("gcp.gen_ai", (model, retry, run, hooks) => new GeminiClient(model, retry, run, hooks))
        .With("ollama", (model, retry, run, hooks) => new OllamaClient(model, retry, run, hooks));

    public IReadOnlyCollection<string> Providers => [.. _factories.Keys.Order(StringComparer.Ordinal)];

    public bool Supports(string provider) => _factories.ContainsKey(provider);

    public ProviderRegistry With(string provider, AdapterFactory factory) =>
        new(new Dictionary<string, AdapterFactory>(_factories, StringComparer.Ordinal) { [provider] = factory });

    public ProviderChatClient Create(ModelEntry model, AdapterRetryOptions retry, AdapterRunContext run, AdapterHooks? hooks = null) =>
        _factories.TryGetValue(model.Provider, out var factory)
            ? factory(model, retry, run, hooks)
            : throw new NotSupportedException(
                $"provider {model.Provider} of model {model.ModelKey} has no adapter; known: {string.Join(", ", Providers)}");
}
