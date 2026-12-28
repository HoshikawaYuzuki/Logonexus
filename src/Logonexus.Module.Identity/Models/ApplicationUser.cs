using Microsoft.AspNetCore.Identity;

namespace Logonexus.Module.Identity.Models;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public int AccountId { get; set; }
    public bool IsAdmin { get; set; }
    public bool IsDisabled { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public bool IsAiAccessEnabled { get; set; } = true;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}
