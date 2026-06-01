namespace MoonlightAI.Core.TestGeneration;

public interface ITestGenerationResponse
{
    string Content { get; }
    bool IsSuccess { get; }
    string? ErrorMessage { get; }
    int InputTokens { get; }
    int OutputTokens { get; }
}
