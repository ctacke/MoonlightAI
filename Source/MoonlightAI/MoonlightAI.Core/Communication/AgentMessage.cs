namespace MoonlightAI.Core.Communication;

/// <summary>
/// Represents a message exchanged between agents in the system.
/// </summary>
public class AgentMessage
{
    /// <summary>
    /// Unique identifier for this message.
    /// </summary>
    public Guid MessageId { get; set; }

    /// <summary>
    /// ID of the workload run this message belongs to.
    /// </summary>
    public Guid WorkloadRunId { get; set; }

    /// <summary>
    /// Name of the agent sending the message (e.g., "Senior Architect", "CodeLlama Junior").
    /// </summary>
    public string FromAgentName { get; set; } = string.Empty;

    /// <summary>
    /// Name of the agent receiving the message (e.g., "All Juniors", "Senior", "Broadcast").
    /// </summary>
    public string ToAgentName { get; set; } = string.Empty;

    /// <summary>
    /// Type of message being sent.
    /// </summary>
    public AgentMessageType MessageType { get; set; }

    /// <summary>
    /// Optional payload containing message-specific data.
    /// </summary>
    public object? Payload { get; set; }

    /// <summary>
    /// Timestamp when the message was sent.
    /// </summary>
    public DateTime Timestamp { get; set; }
}

/// <summary>
/// Types of messages that can be exchanged between agents.
/// </summary>
public enum AgentMessageType
{
    /// <summary>
    /// Senior engineer assigns a task to junior engineers.
    /// </summary>
    TaskAssignment,

    /// <summary>
    /// Junior engineer indicates it has started working on the task.
    /// </summary>
    TaskStarted,

    /// <summary>
    /// Junior engineer indicates it has completed the task.
    /// </summary>
    TaskCompleted,

    /// <summary>
    /// Senior engineer begins evaluating results.
    /// </summary>
    EvaluationStarted,

    /// <summary>
    /// Senior engineer has selected the best result.
    /// </summary>
    EvaluationComplete,

    /// <summary>
    /// All junior engineers failed to produce a valid result.
    /// </summary>
    AllFailed
}

/// <summary>
/// Event arguments for agent message events.
/// </summary>
public class AgentMessageEventArgs : EventArgs
{
    /// <summary>
    /// The message that was sent.
    /// </summary>
    public AgentMessage Message { get; }

    public AgentMessageEventArgs(AgentMessage message)
    {
        Message = message ?? throw new ArgumentNullException(nameof(message));
    }
}
