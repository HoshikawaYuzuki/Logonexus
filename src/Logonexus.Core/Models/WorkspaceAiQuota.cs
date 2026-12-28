namespace Logonexus.Core.Models;

/// <summary>
/// Per-workspace daily AI usage quota ledger enforced atomically alongside UserAiQuota (ADR-010).
/// Prevents any shared team workspace from exhausting the operator's server-wide AI budget.
/// </summary>
public sealed class WorkspaceAiQuota
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public DateOnly UsageDateUtc { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);
    public int DailyRequestsUsed { get; set; }
    public int DailyTokensUsed { get; set; }
    public int DailyRequestsLimit { get; set; } = 500;
    public int DailyTokensLimit { get; set; } = 500_000;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
