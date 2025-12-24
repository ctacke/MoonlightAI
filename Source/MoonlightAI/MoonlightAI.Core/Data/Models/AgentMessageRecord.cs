namespace MoonlightAI.Core.Data.Models;

/// <summary>
/// Represents a communication message between agents in the system.
/// Used for tracking inter-agent communication history.
/// </summary>
public class AgentMessageRecord
{
    /// <summary>
    /// Primary key for database.
    /// </summary>
    public Guid Id { get; set; }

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
    /// Name of the agent receiving the message (e.g., "All Juniors", "Senior").
    /// </summary>
    public string ToAgentName { get; set; } = string.Empty;

    /// <summary>
    /// Type of message (TaskAssignment, TaskStarted, TaskCompleted, etc.).
    /// </summary>
    public string MessageType { get; set; } = string.Empty;

    /// <summary>
    /// JSON-serialized payload containing message-specific data.
    /// </summary>
    public string PayloadJson { get; set; } = string.Empty;

    /// <summary>
    /// Timestamp when the message was sent.
    /// </summary>
    public DateTime Timestamp { get; set; }

    /// <summary>
    /// Navigation property to parent workload run.
    /// </summary>
    public WorkloadRunRecord WorkloadRun { get; set; } = null!;
}
