using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Agents;
using MoonlightAI.Core.Workloads;

namespace MoonlightAI.Core.Evaluation;

/// <summary>
/// Evaluates results based on sanitization fixes (AI hallucinations).
/// Prioritizes results with fewer corrections needed, indicating higher quality AI output.
/// </summary>
public class SanitizationBasedEvaluator : IResultEvaluator
{
    private readonly ILogger<SanitizationBasedEvaluator> _logger;

    public SanitizationBasedEvaluator(ILogger<SanitizationBasedEvaluator> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Selects the best result based on sanitization quality and build success.
    /// Scoring: Fewer sanitization fixes and build failures = higher score.
    /// </summary>
    public Task<AgentWorkloadResult?> SelectBestResultAsync(
        List<AgentWorkloadResult> results,
        CancellationToken cancellationToken = default)
    {
        if (results == null || !results.Any())
        {
            _logger.LogWarning("No results provided for evaluation");
            return Task.FromResult<AgentWorkloadResult?>(null);
        }

        // Filter to successful results only
        var successfulResults = results
            .Where(r => r.WorkloadResult.State == WorkloadState.Completed)
            .ToList();

        if (!successfulResults.Any())
        {
            _logger.LogWarning("All {Count} junior engineers failed to produce valid results", results.Count);
            return Task.FromResult<AgentWorkloadResult?>(null);
        }

        _logger.LogInformation(
            "Evaluating {SuccessCount} successful results out of {TotalCount} total",
            successfulResults.Count,
            results.Count);

        // Score each result
        var scored = successfulResults.Select(r => new
        {
            Result = r,
            Score = CalculateScore(r)
        }).ToList();

        // Log all scores for transparency
        foreach (var item in scored.OrderByDescending(s => s.Score))
        {
            _logger.LogDebug(
                "Junior '{Name}' scored {Score:F2} (Sanitization: {San}, Build Failures: {Build}, Tokens: {Tokens})",
                item.Result.JuniorEngineerName,
                item.Score,
                item.Result.Metrics.SanitizationFixes,
                item.Result.Metrics.BuildFailures,
                item.Result.Metrics.TotalTokens);
        }

        // Select best score
        var best = scored.OrderByDescending(s => s.Score).First();

        // Populate evaluation metadata
        best.Result.EvaluationScore = best.Score;
        best.Result.EvaluationReason = FormatEvaluationReason(best.Result, successfulResults.Count);

        _logger.LogInformation(
            "Selected '{JuniorName}' with score {Score:F2}: {Reason}",
            best.Result.JuniorEngineerName,
            best.Score,
            best.Result.EvaluationReason);

        return Task.FromResult<AgentWorkloadResult?>(best.Result);
    }

    /// <summary>
    /// Calculates a quality score for a result.
    /// Higher score = better quality.
    /// </summary>
    private double CalculateScore(AgentWorkloadResult result)
    {
        double score = 100.0;

        // Heavily penalize build failures (critical issue)
        score -= result.Metrics.BuildFailures * 20;

        // Penalize sanitization fixes (hallucinations - quality issue)
        score -= result.Metrics.SanitizationFixes * 5;

        // Small bonus for token efficiency (cost optimization)
        // Normalize token count: fewer tokens = small bonus
        score += Math.Max(0, (10000 - result.Metrics.TotalTokens) / 1000.0);

        return Math.Max(0, score);
    }

    /// <summary>
    /// Formats a human-readable evaluation reason.
    /// </summary>
    private string FormatEvaluationReason(AgentWorkloadResult result, int competitorCount)
    {
        var reasons = new List<string>();

        if (result.Metrics.BuildFailures == 0)
        {
            reasons.Add("no build failures");
        }
        else
        {
            reasons.Add($"{result.Metrics.BuildFailures} build failures");
        }

        reasons.Add($"{result.Metrics.SanitizationFixes} sanitization fixes");

        reasons.Add($"{result.Metrics.TotalTokens} tokens");

        return $"Selected from {competitorCount} juniors: {string.Join(", ", reasons)}";
    }
}
