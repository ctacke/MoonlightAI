namespace MoonlightAI.Core.Configuration;

public class TestGenerationModelConfiguration
{
    public const string SectionName = "TestGeneration";

    public string Provider { get; set; } = "claude";
    public string ApiKey { get; set; } = string.Empty;
    public string ModelName { get; set; } = "claude-sonnet-4-6";
    public float Temperature { get; set; } = 0.3f;
    public int MaxTokens { get; set; } = 4096;
    public int TimeoutSeconds { get; set; } = 120;
}
