using MoonlightAI.Core.Configuration;
using MoonlightAI.Core.Prompts;

namespace MoonlightAI.Core.Servers;

/// <summary>
/// Factory for creating AI server instances based on configuration.
/// </summary>
public interface IAIServerFactory
{
    /// <summary>
    /// Creates an AI server instance based on the provided configuration.
    /// </summary>
    /// <param name="config">The AI server configuration.</param>
    /// <returns>An IAIServer implementation.</returns>
    IAIServer CreateServer(AIServerConfiguration config);
}

/// <summary>
/// Default implementation of the AI server factory.
/// </summary>
public class AIServerFactory : IAIServerFactory
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly PromptService _promptService;

    /// <summary>
    /// Initializes a new instance of the AIServerFactory class.
    /// </summary>
    /// <param name="httpClientFactory">Factory for creating HTTP clients.</param>
    /// <param name="promptService">The prompt service.</param>
    public AIServerFactory(
        IHttpClientFactory httpClientFactory,
        PromptService promptService)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _promptService = promptService ?? throw new ArgumentNullException(nameof(promptService));
    }

    /// <summary>
    /// Creates an AI server instance based on configuration.
    /// Currently only supports Ollama-based servers (CodeLlama, etc.).
    /// Future: Add support for OpenAI, Anthropic, etc. based on ServerType in config.
    /// </summary>
    public IAIServer CreateServer(AIServerConfiguration config)
    {
        if (config == null)
            throw new ArgumentNullException(nameof(config));

        // Create HTTP client with configured timeout
        var httpClient = _httpClientFactory.CreateClient();
        httpClient.Timeout = TimeSpan.FromSeconds(config.TimeoutSeconds);

        // For now, all configurations use CodeLlamaServer (Ollama API)
        // Future enhancement: Add ServerType to AIServerConfiguration and switch based on that
        return new CodeLlamaServer(httpClient, config, _promptService);
    }
}
