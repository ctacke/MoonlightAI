using MoonlightAI.Core.Agents;

namespace MoonlightAI.Core.Evaluation;

/// <summary>
/// Interface for evaluating and selecting the best result from multiple junior engineer agents.
/// Implementations can use different strategies (sanitization-based, build-success, token-efficiency, etc.).
/// </summary>
public interface IResultEvaluator
{
    /// <summary>
    /// Selects the best result from a list of agent workload results.
    /// </summary>
    /// <param name="results">List of results from different junior engineers.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The best result, or null if all results failed.
    /// The returned result will have EvaluationScore and EvaluationReason populated.
    /// </returns>
    Task<AgentWorkloadResult?> SelectBestResultAsync(
        List<AgentWorkloadResult> results,
        CancellationToken cancellationToken = default);
}
