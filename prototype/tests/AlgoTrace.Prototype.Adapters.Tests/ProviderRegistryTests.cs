using static AlgoTrace.Prototype.Adapters.Tests.AdapterFixtures;

namespace AlgoTrace.Prototype.Adapters.Tests;

// provider -> adapter class; a provider without a class is refused before any run starts
public sealed class ProviderRegistryTests
{
    [Fact]
    public void Default_registry_creates_the_class_of_the_provider()
    {
        var hooks = new TestHooks().Create();

        using var gemini = ProviderRegistry.Default.Create(Gemini("http://localhost:9"), Retry(), Run(), hooks);
        using var ollama = ProviderRegistry.Default.Create(Ollama("http://localhost:9"), Retry(), Run(), hooks);

        Assert.IsType<GeminiClient>(gemini);
        Assert.IsType<OllamaClient>(ollama);
        Assert.True(ProviderRegistry.Default.Supports("anthropic"));
        Assert.True(ProviderRegistry.Default.Supports("gcp.gen_ai"));
        Assert.True(ProviderRegistry.Default.Supports("ollama"));
    }

    [Fact]
    public void Unknown_provider_is_refused_with_the_known_ones()
    {
        var model = Ollama("http://localhost:9") with { Provider = "mistral_ai", ModelKey = "mistral-small" };

        var error = Assert.Throws<NotSupportedException>(() => ProviderRegistry.Default.Create(model, Retry(), Run()));

        Assert.Contains("mistral_ai", error.Message, StringComparison.Ordinal);
        Assert.Contains("ollama", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void With_adds_a_provider_in_a_new_registry()
    {
        var registry = ProviderRegistry.Default.With("openai_compatible", (model, retry, run, hooks) => new ScriptedChatClient(model, retry, run, hooks));
        var model = Ollama("http://localhost:9") with { Provider = "openai_compatible" };

        using var client = registry.Create(model, Retry(), Run());

        Assert.IsType<ScriptedChatClient>(client);
        Assert.False(ProviderRegistry.Default.Supports("openai_compatible"));
        Assert.Equal(["anthropic", "gcp.gen_ai", "ollama", "openai_compatible"], registry.Providers);
    }
}
