using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Communication;
using MoonlightAI.Core.Evaluation;
using MoonlightAI.Core.Workloads;

namespace MoonlightAI.Core.Agents;

/// <summary>
/// Represents a senior engineer agent that orchestrates multiple junior engineers
/// and evaluates their results to select the best implementation.
/// </summary>
/// <typeparam name="TWorkload">Type of workload this senior orchestrates.</typeparam>
public class SeniorEngineerAgent<TWorkload> where TWorkload : Workload
{
    private readonly ILogger<SeniorEngineerAgent<TWorkload>> _logger;
    private readonly List<JuniorEngineerAgent<TWorkload>> _juniorEngineers;
    private readonly IInterAgentCommsService _comms;
    private readonly IResultEvaluator _evaluator;
    private readonly bool _parallelExecution;

    /// <summary>
    /// Display name for the senior engineer (e.g., "Senior Architect").
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Initializes a new instance of the SeniorEngineerAgent class.
    /// </summary>
    /// <param name="name">Display name for the senior engineer.</param>
    /// <param name="juniorEngineers">List of junior engineers to orchestrate.</param>
    /// <param name="comms">Communication service.</param>
    /// <param name="evaluator">Result evaluator for selecting best result.</param>
    /// <param name="parallelExecution">Whether to execute juniors in parallel.</param>
    /// <param name="logger">Logger instance.</param>
    public SeniorEngineerAgent(
        string name,
        List<JuniorEngineerAgent<TWorkload>> juniorEngineers,
        IInterAgentCommsService comms,
        IResultEvaluator evaluator,
        bool parallelExecution,
        ILogger<SeniorEngineerAgent<TWorkload>> logger)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        _juniorEngineers = juniorEngineers ?? throw new ArgumentNullException(nameof(juniorEngineers));
        _comms = comms ?? throw new ArgumentNullException(nameof(comms));
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
        _parallelExecution = parallelExecution;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (!_juniorEngineers.Any())
        {
            throw new ArgumentException("At least one junior engineer is required", nameof(juniorEngineers));
        }
    }

    /// <summary>
    /// Orchestrates multiple junior engineers to execute a workload and selects the best result.
    /// </summary>
    /// <param name="workload">The workload to execute.</param>
    /// <param name="repositoryPath">Path to the cloned repository.</param>
    /// <param name="workloadRunId">ID of the workload run for message tracking.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The best result selected from all junior engineers.</returns>
    public async Task<AgentWorkloadResult> OrchestrateWorkloadAsync(
        TWorkload workload,
        string repositoryPath,
        Guid workloadRunId,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Senior '{Name}' orchestrating {Count} junior engineers ({Mode} execution)",
            Name,
            _juniorEngineers.Count,
            _parallelExecution ? "parallel" : "sequential");

        // Broadcast task assignment to all juniors
        await _comms.BroadcastMessageAsync(new AgentMessage
        {
            WorkloadRunId = workloadRunId,
            FromAgentName = Name,
            ToAgentName = "All Juniors",
            MessageType = AgentMessageType.TaskAssignment,
            Payload = new
            {
                WorkloadType = workload.WorkloadType,
                WorkloadId = workload.Id,
                JuniorCount = _juniorEngineers.Count,
                ExecutionMode = _parallelExecution ? "Parallel" : "Sequential"
            }
        }, cancellationToken);

        List<AgentWorkloadResult> results;

        if (_parallelExecution)
        {
            // Execute all juniors in parallel
            _logger.LogInformation("Executing {Count} juniors in parallel", _juniorEngineers.Count);
            var tasks = _juniorEngineers.Select(je =>
                je.ExecuteAsync(workload, repositoryPath, workloadRunId, cancellationToken));
            results = (await Task.WhenAll(tasks)).ToList();
        }
        else
        {
            // Execute juniors sequentially
            _logger.LogInformation("Executing {Count} juniors sequentially", _juniorEngineers.Count);
            results = new List<AgentWorkloadResult>();
            foreach (var junior in _juniorEngineers)
            {
                var result = await junior.ExecuteAsync(workload, repositoryPath, workloadRunId, cancellationToken);
                results.Add(result);
            }
        }

        // Notify evaluation started
        await _comms.BroadcastMessageAsync(new AgentMessage
        {
            WorkloadRunId = workloadRunId,
            FromAgentName = Name,
            ToAgentName = "All Juniors",
            MessageType = AgentMessageType.EvaluationStarted,
            Payload = new { ResultCount = results.Count }
        }, cancellationToken);

        // Evaluate results and select best
        var bestResult = await _evaluator.SelectBestResultAsync(results, cancellationToken);

        if (bestResult == null)
        {
            // All juniors failed
            _logger.LogWarning("All {Count} junior engineers failed to produce valid result", _juniorEngineers.Count);

            await _comms.BroadcastMessageAsync(new AgentMessage
            {
                WorkloadRunId = workloadRunId,
                FromAgentName = Name,
                ToAgentName = "All Juniors",
                MessageType = AgentMessageType.AllFailed,
                Payload = "All junior engineers failed to produce valid result"
            }, cancellationToken);

            return new AgentWorkloadResult
            {
                JuniorEngineerName = "None",
                ModelName = "None",
                WorkloadResult = new WorkloadResult
                {
                    Workload = workload,
                    State = WorkloadState.Failed,
                    Summary = "All junior engineers failed to produce valid result",
                    Statistics = new WorkloadStatistics()
                },
                Metrics = new AgentMetrics()
            };
        }

        // Broadcast winner selection
        _logger.LogInformation(
            "Selected '{Winner}' with score {Score:F2}",
            bestResult.JuniorEngineerName,
            bestResult.EvaluationScore);

        await _comms.BroadcastMessageAsync(new AgentMessage
        {
            WorkloadRunId = workloadRunId,
            FromAgentName = Name,
            ToAgentName = "All Juniors",
            MessageType = AgentMessageType.EvaluationComplete,
            Payload = new
            {
                Winner = bestResult.JuniorEngineerName,
                Score = bestResult.EvaluationScore,
                Reason = bestResult.EvaluationReason,
                CompetitorCount = results.Count
            }
        }, cancellationToken);

        return bestResult;
    }
}
