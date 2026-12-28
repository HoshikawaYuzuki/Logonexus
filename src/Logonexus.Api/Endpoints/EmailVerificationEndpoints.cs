using System.Text;
using System.ComponentModel.DataAnnotations;
using Logonexus.Api.Services;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace Logonexus.Api.Endpoints;

internal static class EmailVerificationEndpoints
{
    public static IEndpointRouteBuilder MapEmailVerification(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/auth/request-email-verification", async (RequestVerificationRequest request, HttpContext context,
            IAntiforgery csrf, UserManager<ApplicationUser> users, EmailVerificationService verification, CancellationToken cancellationToken) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(context, csrf) is { } error) return error;
            // The response never reveals account existence, confirmation or SMTP status.
            if (request.Email is { Length: <= 254 } email && new EmailAddressAttribute().IsValid(email))
            {
                var user = await users.FindByEmailAsync(email.Trim());
                if (user is { IsDisabled: false, EmailConfirmed: false })
                    await verification.SendAsync(user, cancellationToken);
            }
            return Results.Ok(new { message = "If this address is eligible, a verification email will be sent.", retryAfterSeconds = 60 });
        }).RequireRateLimiting("auth");

        app.MapPost("/api/auth/verify-email", async (VerifyEmailRequest request, HttpContext context,
            IAntiforgery csrf, UserManager<ApplicationUser> users) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(context, csrf) is { } error) return error;
            static IResult Invalid() => Results.BadRequest(new { errorCode = "InvalidVerificationLink", error = "This verification link is invalid or has expired. Request another email from the sign-in page." });
            if (!Guid.TryParse(request.UserId, out var userId) || string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 8192) return Invalid();
            string token;
            try { token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(request.Token)); }
            catch (FormatException) { return Invalid(); }
            var user = await users.FindByIdAsync(userId.ToString());
            if (user is null || user.IsDisabled || string.IsNullOrWhiteSpace(user.Email)) return Invalid();
            // ConfirmEmailAsync validates the Identity token and its security stamp
            // even when the address is already confirmed, so stale links stay invalid.
            var result = await users.ConfirmEmailAsync(user, token);
            return result.Succeeded ? Results.Ok(new { emailConfirmed = true }) : Invalid();
        }).RequireRateLimiting("auth");

        app.MapPost("/api/auth/resend-verification", async (HttpContext context, IAntiforgery csrf,
            UserManager<ApplicationUser> users, EmailVerificationService verification, CancellationToken cancellationToken) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(context, csrf) is { } error) return error;
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(context, users);
            if (user is null || user.IsDisabled) return Results.Unauthorized();
            var delivery = await verification.SendAsync(user, cancellationToken);
            if (delivery.VerificationEmailStatus == "cooldown")
            {
                context.Response.Headers.RetryAfter = delivery.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.Json(new { errorCode = "VerificationRateLimited", error = "Please wait before requesting another verification email.", retryAfterSeconds = delivery.RetryAfterSeconds }, statusCode: StatusCodes.Status429TooManyRequests);
            }
            if (delivery.VerificationEmailStatus == "unavailable")
                return Results.Json(new { errorCode = "EmailDeliveryUnavailable", error = "Verification email could not be sent. Try again later." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            return Results.Ok(new { delivery.VerificationEmailSent, delivery.VerificationEmailStatus, emailConfirmed = user.EmailConfirmed, delivery.RetryAfterSeconds });
        }).RequireAuthorization().RequireRateLimiting("auth");
        return app;
    }

    private sealed record VerifyEmailRequest(string? UserId, string? Token);
    private sealed record RequestVerificationRequest(string? Email);
}
