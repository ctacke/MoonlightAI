namespace MoonlightAI.Core.Workloads;

public class UnitTestWorkload : Workload
{
    public string SolutionPath { get; set; } = string.Empty;

    // Set per-type by the orchestrator before calling the runner
    public string TargetTypeName { get; set; } = string.Empty;
    public string SourceProjectPath { get; set; } = string.Empty;
    public string SourceFilePath { get; set; } = string.Empty;
    public string TargetFramework { get; set; } = "net8.0";

    public override string WorkloadType => "unit-tests";

    public override string GetBranchName()
    {
        if (!string.IsNullOrEmpty(TargetTypeName))
        {
            var safe = TargetTypeName.ToLowerInvariant()
                .Replace('.', '-').Replace('<', '-').Replace('>', '-')
                .Trim('-');
            return $"tests/moonlight-{safe}";
        }

        return $"tests/moonlight-{DateTime.UtcNow:yyyyMMdd-HHmmss}-unit-tests";
    }
}
