using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Configuration;

namespace MoonlightAI.Core.TestGeneration.Providers;

public class ClaudeTestGenerationModel : ITestGenerationModel
{
    private readonly HttpClient _httpClient;
    private readonly TestGenerationModelConfiguration _config;
    private readonly ILogger<ClaudeTestGenerationModel> _logger;

    public string ProviderName => "claude";

    public ClaudeTestGenerationModel(
        HttpClient httpClient,
        TestGenerationModelConfiguration config,
        ILogger<ClaudeTestGenerationModel> logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _httpClient.BaseAddress = new Uri("https://api.anthropic.com");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("x-api-key", _config.ApiKey);
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        // Prompt caching beta header — system prompt is cached across calls for the same session
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("anthropic-beta", "prompt-caching-2024-07-31");
        _httpClient.Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds);
    }

    public async Task<ITestGenerationResponse> GenerateAsync(
        ITestGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Build request with system prompt caching — the system prompt rarely changes,
            // so marking it ephemeral allows Claude to cache it across subsequent calls.
            var body = new JsonObject
            {
                ["model"] = _config.ModelName,
                ["max_tokens"] = request.MaxTokens,
                ["temperature"] = (double)request.Temperature,
                ["system"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = request.SystemPrompt,
                        ["cache_control"] = new JsonObject { ["type"] = "ephemeral" }
                    }
                },
                ["messages"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = request.UserPrompt
                    }
                }
            };

            var json = body.ToJsonString();
            using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

            _logger.LogDebug("Sending request to Claude API (model={Model})", _config.ModelName);

            var httpResponse = await _httpClient.PostAsync("/v1/messages", content, cancellationToken);
            var responseBody = await httpResponse.Content.ReadAsStringAsync(cancellationToken);

            if (!httpResponse.IsSuccessStatusCode)
            {
                _logger.LogError("Claude API error {StatusCode}: {Body}", httpResponse.StatusCode, responseBody);
                return new TestGenerationResponse
                {
                    IsSuccess = false,
                    ErrorMessage = $"Claude API returned {(int)httpResponse.StatusCode}: {responseBody}"
                };
            }

            var parsed = JsonNode.Parse(responseBody);
            if (parsed == null)
            {
                return new TestGenerationResponse
                {
                    IsSuccess = false,
                    ErrorMessage = "Empty response from Claude API"
                };
            }

            var textContent = ExtractTextContent(parsed);
            var (inputTokens, outputTokens) = ExtractUsage(parsed);

            _logger.LogDebug("Claude response: {InputTokens} input tokens, {OutputTokens} output tokens",
                inputTokens, outputTokens);

            return new TestGenerationResponse
            {
                Content = textContent,
                IsSuccess = !string.IsNullOrWhiteSpace(textContent),
                ErrorMessage = string.IsNullOrWhiteSpace(textContent) ? "No text content in response" : null,
                InputTokens = inputTokens,
                OutputTokens = outputTokens
            };
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Claude API request timed out after {Seconds}s", _config.TimeoutSeconds);
            return new TestGenerationResponse
            {
                IsSuccess = false,
                ErrorMessage = $"Request timed out after {_config.TimeoutSeconds} seconds"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error calling Claude API");
            return new TestGenerationResponse
            {
                IsSuccess = false,
                ErrorMessage = ex.Message
            };
        }
    }

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_config.ApiKey))
        {
            _logger.LogWarning("Claude API key is not configured");
            return false;
        }

        try
        {
            var response = await GenerateAsync(new TestGenerationRequest
            {
                SystemPrompt = "You are a test assistant.",
                UserPrompt = "Respond with only: ok",
                MaxTokens = 5
            }, cancellationToken);

            return response.IsSuccess;
        }
        catch
        {
            return false;
        }
    }

    private static string ExtractTextContent(JsonNode response)
    {
        var contentArray = response["content"]?.AsArray();
        if (contentArray == null) return string.Empty;

        foreach (var item in contentArray)
        {
            if (item?["type"]?.GetValue<string>() == "text")
                return item["text"]?.GetValue<string>() ?? string.Empty;
        }

        return string.Empty;
    }

    private static (int inputTokens, int outputTokens) ExtractUsage(JsonNode response)
    {
        var usage = response["usage"];
        if (usage == null) return (0, 0);

        var input = usage["input_tokens"]?.GetValue<int>() ?? 0;
        var output = usage["output_tokens"]?.GetValue<int>() ?? 0;
        // Cache read tokens are billed differently but still processed as input
        var cacheRead = usage["cache_read_input_tokens"]?.GetValue<int>() ?? 0;
        var cacheCreate = usage["cache_creation_input_tokens"]?.GetValue<int>() ?? 0;

        return (input + cacheRead + cacheCreate, output);
    }
}
