using System.Collections.Concurrent;
using Logonexus.Module.Identity.Models;
using Logonexus.Module.Identity.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.Identity;
using System.Text;

namespace Logonexus.Api.Services;

internal sealed record VerificationDelivery(bool VerificationEmailSent, string VerificationEmailStatus, int RetryAfterSeconds = 0);

internal sealed class VerificationEmailThrottle
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> attempts = new();
    private readonly object gate = new();

    public int Reserve(string key)
    {
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var expired in attempts.Where(p => p.Value <= now).Select(p => p.Key)) attempts.TryRemove(expired, out _);
            if (attempts.TryGetValue(key, out var until)) return Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
            attempts[key] = now.AddMinutes(1);
            return 0;
        }
    }
}

internal sealed class EmailVerificationService(UserManager<ApplicationUser> users, IVerificationEmailSender sender,
    IConfiguration configuration, VerificationEmailThrottle throttle, ILogger<EmailVerificationService> logger)
{
    public async Task<VerificationDelivery> SendAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        if (user.EmailConfirmed) return new(false, "not-required");
        if (!sender.IsConfigured || string.IsNullOrWhiteSpace(user.Email)) return new(false, "unavailable");
        var frontend = configuration["FrontendUrl"]?.TrimEnd('/');
        if (!Uri.TryCreate(frontend, UriKind.Absolute, out var frontendUri) ||
            frontendUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(frontendUri.UserInfo) ||
            !string.IsNullOrEmpty(frontendUri.Fragment) || !string.IsNullOrEmpty(frontendUri.Query))
            return new(false, "unavailable");
        var retryAfter = throttle.Reserve(user.Id + ":" + user.NormalizedEmail);
        if (retryAfter > 0) return new(false, "cooldown", retryAfter);
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        var encodedToken = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        var url = frontend + "/verify-email#userId=" + user.Id + "&token=" + encodedToken;
        try
        {
            await sender.SendAsync(user.Email, user.DisplayName, url, cancellationToken);
            return new(true, "sent");
        }
        catch (VerificationEmailDeliveryException)
        {
            logger.LogWarning("Verification email delivery was unavailable.");
            return new(false, "unavailable");
        }
    }
}
