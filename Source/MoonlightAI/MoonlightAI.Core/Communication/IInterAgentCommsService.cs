namespace MoonlightAI.Core.Communication;

/// <summary>
/// Service for managing inter-agent communications.
/// Provides event-driven messaging and history tracking.
/// </summary>
public interface IInterAgentCommsService
{
    /// <summary>
    /// Event fired when a message is sent through the service.
    /// Subscribers can use this for real-time UI updates.
    /// </summary>
    event EventHandler<AgentMessageEventArgs>? MessageSent;

    /// <summary>
    /// Sends a message from one agent to another.
    /// </summary>
    /// <param name="message">The message to send.</param>
    /// <param name="ct">Cancellation token.</param>
    Task SendMessageAsync(AgentMessage message, CancellationToken ct = default);

    /// <summary>
    /// Broadcasts a message to all agents.
    /// </summary>
    /// <param name="message">The message to broadcast.</param>
    /// <param name="ct">Cancellation token.</param>
    Task BroadcastMessageAsync(AgentMessage message, CancellationToken ct = default);

    /// <summary>
    /// Retrieves the communication history for a specific workload run.
    /// </summary>
    /// <param name="workloadRunId">ID of the workload run.</param>
    /// <returns>List of messages in chronological order.</returns>
    Task<List<AgentMessage>> GetHistoryAsync(Guid workloadRunId);
}
