namespace MoonlightAI.Core.TestGeneration;

public interface ITestGenerationRequest
{
    string SystemPrompt { get; }
    string UserPrompt { get; }
    float Temperature { get; }
    int MaxTokens { get; }
}
