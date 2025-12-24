using MoonlightAI.Core.Workloads;

namespace MoonlightAI.Core.Orchestration;

/// <summary>
/// Result of a batch workload execution.
/// </summary>
public class BatchWorkloadResult
{
    public bool Success { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? PullRequestUrl { get; set; }
    public List<WorkloadResult> WorkloadResults { get; set; } = new();
}
