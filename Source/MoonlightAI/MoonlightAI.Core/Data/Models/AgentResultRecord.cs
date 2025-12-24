namespace MoonlightAI.Core.Data.Models;

/// <summary>
/// Represents the result of a junior engineer's workload execution.
/// Stores metrics for comparison and evaluation tracking.
/// </summary>
public class AgentResultRecord
{
    /// <summary>
    /// Primary key for database.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// ID of the file result this agent result belongs to.
    /// </summary>
    public Guid FileResultId { get; set; }

    /// <summary>
    /// Name of the junior engineer who produced this result (e.g., "CodeLlama Junior", "DeepSeek Junior").
    /// </summary>
    public string JuniorEngineerName { get; set; } = string.Empty;

    /// <summary>
    /// AI model name used by this junior engineer.
    /// </summary>
    public string ModelName { get; set; } = string.Empty;

    /// <summary>
    /// Whether this result was selected as the best by the senior engineer.
    /// </summary>
    public bool WasSelected { get; set; }

    /// <summary>
    /// Evaluation score assigned by the result evaluator.
    /// </summary>
    public double EvaluationScore { get; set; }

    /// <summary>
    /// Reason this result was selected or not selected.
    /// </summary>
    public string EvaluationReason { get; set; } = string.Empty;

    /// <summary>
    /// Total tokens used (prompt + response).
    /// </summary>
    public int TotalTokens { get; set; }

    /// <summary>
    /// Number of build failures encountered.
    /// </summary>
    public int BuildFailures { get; set; }

    /// <summary>
    /// Number of sanitization fixes applied (hallucination corrections).
    /// </summary>
    public int SanitizationFixes { get; set; }

    /// <summary>
    /// Duration of the workload execution.
    /// </summary>
    public TimeSpan Duration { get; set; }

    /// <summary>
    /// Navigation property to parent file result.
    /// </summary>
    public FileResultRecord FileResult { get; set; } = null!;
}
