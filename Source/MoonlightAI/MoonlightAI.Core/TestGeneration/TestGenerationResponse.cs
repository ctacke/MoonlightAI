namespace MoonlightAI.Core.TestGeneration;

public class TestGenerationResponse : ITestGenerationResponse
{
    public string Content { get; set; } = string.Empty;
    public bool IsSuccess { get; set; }
    public string? ErrorMessage { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
}
