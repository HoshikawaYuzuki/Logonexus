namespace Logonexus.Core.Models;

/// <summary>
/// Immutable audit record of every operator-key AI invocation (ADR-004).
/// Never stores API keys or sensitive prompt contents.
/// </summary>
public sealed class AiUsageAuditLog
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid UserId { get; init; }
    public Guid? WorkspaceId { get; init; }
    public Guid? JobId { get; init; }
    public string OperationType { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public int PromptTokens { get; init; }
    public int CompletionTokens { get; init; }
    public int TotalTokens { get; init; }
    public bool Success { get; init; }
    public string? ErrorCode { get; init; }
    public string? ClientIp { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}
