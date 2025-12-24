using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Data;
using MoonlightAI.Core.Data.Models;

namespace MoonlightAI.Core.Communication;

/// <summary>
/// Central communication service for routing messages between agents.
/// Provides event-driven messaging and persists communication history to database.
/// </summary>
public class InterAgentCommsService : IInterAgentCommsService
{
    private readonly ILogger<InterAgentCommsService> _logger;
    private readonly IServiceProvider _serviceProvider;

    /// <summary>
    /// Event fired when a message is sent.
    /// </summary>
    public event EventHandler<AgentMessageEventArgs>? MessageSent;

    public InterAgentCommsService(
        ILogger<InterAgentCommsService> logger,
        IServiceProvider serviceProvider)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    /// <summary>
    /// Sends a message from one agent to another.
    /// </summary>
    public async Task SendMessageAsync(AgentMessage message, CancellationToken ct = default)
    {
        if (message == null)
            throw new ArgumentNullException(nameof(message));

        // Set message metadata
        message.Timestamp = DateTime.UtcNow;
        if (message.MessageId == Guid.Empty)
            message.MessageId = Guid.NewGuid();

        _logger.LogDebug(
            "Agent message: {FromAgent} → {ToAgent}: {MessageType}",
            message.FromAgentName,
            message.ToAgentName,
            message.MessageType);

        // Fire event for real-time UI streaming
        MessageSent?.Invoke(this, new AgentMessageEventArgs(message));

        // Persist to database (use scoped service)
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();

            await dataService.AddAgentMessageAsync(new AgentMessageRecord
            {
                MessageId = message.MessageId,
                WorkloadRunId = message.WorkloadRunId,
                FromAgentName = message.FromAgentName,
                ToAgentName = message.ToAgentName,
                MessageType = message.MessageType.ToString(),
                PayloadJson = message.Payload != null
                    ? JsonSerializer.Serialize(message.Payload)
                    : string.Empty,
                Timestamp = message.Timestamp
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to persist agent message to database. Message from {FromAgent} to {ToAgent}",
                message.FromAgentName,
                message.ToAgentName);
        }
    }

    /// <summary>
    /// Broadcasts a message to all agents.
    /// </summary>
    public async Task BroadcastMessageAsync(AgentMessage message, CancellationToken ct = default)
    {
        if (message == null)
            throw new ArgumentNullException(nameof(message));

        message.ToAgentName = "Broadcast";
        await SendMessageAsync(message, ct);
    }

    /// <summary>
    /// Retrieves the communication history for a specific workload run.
    /// </summary>
    public async Task<List<AgentMessage>> GetHistoryAsync(Guid workloadRunId)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();

            var records = await dataService.GetAgentMessagesAsync(workloadRunId);

            return records.Select(r => new AgentMessage
            {
                MessageId = r.MessageId,
                WorkloadRunId = r.WorkloadRunId,
                FromAgentName = r.FromAgentName,
                ToAgentName = r.ToAgentName,
                MessageType = Enum.Parse<AgentMessageType>(r.MessageType),
                Timestamp = r.Timestamp
                // Note: Payload is not deserialized for history retrieval
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to retrieve agent message history for workload run {WorkloadRunId}", workloadRunId);
            return new List<AgentMessage>();
        }
    }
}
