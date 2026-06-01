namespace MoonlightAI.Core.TestGeneration;

public class TestGenerationRequest : ITestGenerationRequest
{
    public string SystemPrompt { get; set; } = string.Empty;
    public string UserPrompt { get; set; } = string.Empty;
    public float Temperature { get; set; } = 0.3f;
    public int MaxTokens { get; set; } = 4096;
}
