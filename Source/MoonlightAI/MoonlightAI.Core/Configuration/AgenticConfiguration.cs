namespace MoonlightAI.Core.Configuration;

/// <summary>
/// Configuration for agentic (multi-agent) mode.
/// </summary>
public class AgenticConfiguration
{
    /// <summary>
    /// Configuration section name in appsettings.json.
    /// </summary>
    public const string SectionName = "Agentic";

    /// <summary>
    /// Enable multi-agent agentic mode. When false, uses traditional single-agent execution.
    /// Default is false for backwards compatibility.
    /// </summary>
    public bool EnableAgenticMode { get; set; } = false;

    /// <summary>
    /// Execute junior engineers in parallel (true) or sequentially (false).
    /// Parallel execution is faster but uses more resources.
    /// Default is true.
    /// </summary>
    public bool ParallelExecution { get; set; } = true;

    /// <summary>
    /// Senior engineer agent configuration.
    /// </summary>
    public SeniorEngineerConfiguration SeniorEngineer { get; set; } = new();

    /// <summary>
    /// List of junior engineer configurations.
    /// Each junior uses a different AI model or configuration.
    /// </summary>
    public List<JuniorEngineerConfiguration> JuniorEngineers { get; set; } = new();

    /// <summary>
    /// Result evaluation strategy.
    /// Options: "Sanitization", "BuildSuccess", "TokenEfficiency"
    /// Default is "Sanitization" which prioritizes results with fewer AI hallucinations.
    /// </summary>
    public string EvaluationStrategy { get; set; } = "Sanitization";
}

/// <summary>
/// Configuration for the senior engineer agent.
/// </summary>
public class SeniorEngineerConfiguration
{
    /// <summary>
    /// Display name for the senior engineer agent (e.g., "Senior Architect", "Chief Engineer").
    /// </summary>
    public string Name { get; set; } = "Senior Architect";

    /// <summary>
    /// AI model used by senior for evaluation decisions (if using AI-assisted evaluation).
    /// Currently not used, reserved for future AI-assisted evaluation.
    /// </summary>
    public string ModelName { get; set; } = string.Empty;
}

/// <summary>
/// Configuration for a junior engineer agent.
/// </summary>
public class JuniorEngineerConfiguration
{
    /// <summary>
    /// Display name for this junior engineer (e.g., "CodeLlama Junior", "DeepSeek Junior").
    /// This name appears in logs and UI messages.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// AI server configuration for this junior.
    /// Each junior can use a different model or server configuration.
    /// </summary>
    public AIServerConfiguration AIServer { get; set; } = new();
}
