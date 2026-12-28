namespace Logonexus.Core.Models;

/// <summary>
/// Per-user daily AI usage quota ledger enforced atomically on PostgreSQL (ADR-004).
/// </summary>
public sealed class UserAiQuota
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid UserId { get; init; }
    public DateOnly UsageDateUtc { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);
    public int DailyRequestsUsed { get; set; }
    public int DailyTokensUsed { get; set; }
    public int DailyRequestsLimit { get; set; } = 200;
    public int DailyTokensLimit { get; set; } = 200_000;
    public int MaxActiveJobsPerUser { get; set; } = 2;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
