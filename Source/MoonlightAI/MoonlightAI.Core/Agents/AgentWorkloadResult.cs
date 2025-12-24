using MoonlightAI.Core.Workloads;

namespace MoonlightAI.Core.Agents;

/// <summary>
/// Wraps a workload result with agent-specific metadata and evaluation information.
/// </summary>
public class AgentWorkloadResult
{
    /// <summary>
    /// Name of the junior engineer who produced this result.
    /// </summary>
    public string JuniorEngineerName { get; set; } = string.Empty;

    /// <summary>
    /// AI model name used by the junior engineer.
    /// </summary>
    public string ModelName { get; set; } = string.Empty;

    /// <summary>
    /// The actual workload result produced by the junior engineer.
    /// </summary>
    public required WorkloadResult WorkloadResult { get; set; }

    /// <summary>
    /// Metrics extracted from the workload result for evaluation purposes.
    /// </summary>
    public required AgentMetrics Metrics { get; set; }

    /// <summary>
    /// Evaluation score assigned by the result evaluator.
    /// Higher scores indicate better results.
    /// </summary>
    public double EvaluationScore { get; set; }

    /// <summary>
    /// Reason this result was selected or not selected.
    /// Populated by the result evaluator.
    /// </summary>
    public string EvaluationReason { get; set; } = string.Empty;
}

/// <summary>
/// Metrics extracted from a workload result for comparison and evaluation.
/// </summary>
public class AgentMetrics
{
    /// <summary>
    /// Total tokens used (prompt + response).
    /// </summary>
    public int TotalTokens { get; set; }

    /// <summary>
    /// Number of build failures encountered during execution.
    /// </summary>
    public int BuildFailures { get; set; }

    /// <summary>
    /// Number of sanitization fixes applied (AI hallucination corrections).
    /// </summary>
    public int SanitizationFixes { get; set; }

    /// <summary>
    /// Duration of the workload execution.
    /// </summary>
    public TimeSpan? Duration { get; set; }
}
