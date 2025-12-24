using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Communication;
using MoonlightAI.Core.Workloads;

namespace MoonlightAI.Core.Agents;

/// <summary>
/// Represents a junior engineer agent that executes workloads using a specific AI model.
/// </summary>
/// <typeparam name="TWorkload">Type of workload this agent executes.</typeparam>
public class JuniorEngineerAgent<TWorkload> where TWorkload : Workload
{
    private readonly ILogger<JuniorEngineerAgent<TWorkload>> _logger;
    private readonly IWorkloadRunner<TWorkload> _runner;
    private readonly IInterAgentCommsService _comms;

    /// <summary>
    /// Display name for this junior engineer (e.g., "CodeLlama Junior", "DeepSeek Junior").
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// AI model name used by this junior engineer.
    /// </summary>
    public string ModelName { get; }

    /// <summary>
    /// Initializes a new instance of the JuniorEngineerAgent class.
    /// </summary>
    /// <param name="name">Display name for this junior.</param>
    /// <param name="modelName">AI model name.</param>
    /// <param name="runner">Workload runner configured with this junior's AI server.</param>
    /// <param name="comms">Communication service for agent messaging.</param>
    /// <param name="logger">Logger instance.</param>
    public JuniorEngineerAgent(
        string name,
        string modelName,
        IWorkloadRunner<TWorkload> runner,
        IInterAgentCommsService comms,
        ILogger<JuniorEngineerAgent<TWorkload>> logger)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        ModelName = modelName ?? throw new ArgumentNullException(nameof(modelName));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _comms = comms ?? throw new ArgumentNullException(nameof(comms));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Executes a workload and returns the result wrapped with agent metadata.
    /// </summary>
    /// <param name="workload">The workload to execute.</param>
    /// <param name="repositoryPath">Path to the cloned repository.</param>
    /// <param name="workloadRunId">ID of the workload run for message tracking.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Agent workload result with metrics and metadata.</returns>
    public async Task<AgentWorkloadResult> ExecuteAsync(
        TWorkload workload,
        string repositoryPath,
        Guid workloadRunId,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Junior '{Name}' starting workload execution", Name);

        // Notify senior engineer task started
        await _comms.SendMessageAsync(new AgentMessage
        {
            WorkloadRunId = workloadRunId,
            FromAgentName = Name,
            ToAgentName = "Senior",
            MessageType = AgentMessageType.TaskStarted,
            Payload = new { WorkloadType = workload.WorkloadType, WorkloadId = workload.Id }
        }, cancellationToken);

        var startTime = DateTime.UtcNow;

        // Execute using wrapped runner
        var result = await _runner.ExecuteAsync(workload, repositoryPath, cancellationToken);

        var duration = DateTime.UtcNow - startTime;

        // Wrap result with agent metadata
        var agentResult = new AgentWorkloadResult
        {
            JuniorEngineerName = Name,
            ModelName = ModelName,
            WorkloadResult = result,
            Metrics = new AgentMetrics
            {
                TotalTokens = result.Statistics.TotalTokens,
                BuildFailures = result.Statistics.BuildFailures,
                SanitizationFixes = result.Statistics.TotalSanitizationFixes,
                Duration = duration
            }
        };

        _logger.LogInformation(
            "Junior '{Name}' completed: State={State}, Tokens={Tokens}, BuildFailures={Failures}, SanitizationFixes={Fixes}",
            Name,
            result.State,
            agentResult.Metrics.TotalTokens,
            agentResult.Metrics.BuildFailures,
            agentResult.Metrics.SanitizationFixes);

        // Notify completion
        await _comms.SendMessageAsync(new AgentMessage
        {
            WorkloadRunId = workloadRunId,
            FromAgentName = Name,
            ToAgentName = "Senior",
            MessageType = AgentMessageType.TaskCompleted,
            Payload = new
            {
                State = result.State.ToString(),
                agentResult.Metrics.TotalTokens,
                agentResult.Metrics.BuildFailures,
                agentResult.Metrics.SanitizationFixes
            }
        }, cancellationToken);

        return agentResult;
    }
}
