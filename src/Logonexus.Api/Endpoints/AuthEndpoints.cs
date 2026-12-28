using Logonexus.Api.Data;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Endpoints;

internal static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/antiforgery/token", (IAntiforgery antiforgery, HttpContext ctx) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(ctx);
            return Results.Ok(new
            {
                token = tokens.RequestToken,
                headerName = "X-XSRF-TOKEN"
            });
        });

        app.MapGet("/api/auth/providers", async (IAuthenticationSchemeProvider schemes) =>
            Results.Ok(new { google = await schemes.GetSchemeAsync(GoogleDefaults.AuthenticationScheme) is not null }));

        app.MapGet("/api/auth/login", async (
            HttpContext ctx,
            IConfiguration config,
            IAuthenticationSchemeProvider schemes,
            string? returnUrl) =>
        {
            var frontendBase = (config["FrontendUrl"] ?? "http://localhost:5173").TrimEnd('/');
            if (await schemes.GetSchemeAsync(GoogleDefaults.AuthenticationScheme) is null)
            {
                if (ctx.Request.GetTypedHeaders().Accept?.Any(value =>
                    string.Equals(value.MediaType.Value, "text/html", StringComparison.OrdinalIgnoreCase)) == true)
                    return Results.Redirect($"{frontendBase}/?authError=google-unavailable");
                return Results.Json(
                    new { error = "Google OAuth is not configured on this server." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var redirectUri = ResolveSafeReturnUrl(frontendBase, returnUrl);

            return Results.Challenge(
                new AuthenticationProperties
                {
                    RedirectUri = redirectUri
                },
                [GoogleDefaults.AuthenticationScheme]);
        }).RequireRateLimiting("auth");

        app.MapGet("/api/auth/me", async (HttpContext ctx, UserManager<ApplicationUser> userManager) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            return Results.Ok(new
            {
                id = user.Id,
                accountId = user.AccountId,
                phoneNumber = user.PhoneNumber,
                email = user.Email,
                emailConfirmed = user.EmailConfirmed,
                displayName = user.DisplayName,
                isAdmin = user.IsAdmin,
                isDisabled = user.IsDisabled,
                hasPassword = await userManager.HasPasswordAsync(user),
                googleLinked = (await userManager.GetLoginsAsync(user)).Any(l => l.LoginProvider == "Google"),
                isAiAccessEnabled = user.IsAiAccessEnabled,
                createdAt = user.CreatedAt
            });
        }).RequireAuthorization();

        app.MapPost("/api/auth/logout", async (
            HttpContext ctx,
            IAntiforgery antiforgery,
            UserManager<ApplicationUser> userManager,
            LogonexusDbContext db,
            IJobCancellationRegistry cancellationRegistry,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is not null)
            {
                var activeJobIds = await db.ProcessingJobs
                    .AsNoTracking()
                    .Where(j => j.OwnerId == user.Id && j.Status == JobStatus.Processing)
                    .Select(j => j.Id)
                    .ToListAsync(ct);

                foreach (var jobId in activeJobIds)
                {
                    cancellationRegistry.TryCancelJob(jobId);
                }
            }

            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok(new { message = "Logged out." });
        }).RequireAuthorization();

        return app;
    }

    private static string ResolveSafeReturnUrl(string frontendBase, string? returnUrl)
    {
        var fallbackUrl = $"{frontendBase}/";
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return fallbackUrl;
        }

        if (returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\"))
        {
            return $"{frontendBase}{returnUrl}";
        }

        if (Uri.TryCreate(returnUrl, UriKind.Absolute, out var targetUri)
            && Uri.TryCreate(frontendBase, UriKind.Absolute, out var baseUri)
            && string.Equals(targetUri.GetLeftPart(UriPartial.Authority), baseUri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
        {
            return targetUri.ToString();
        }

        return fallbackUrl;
    }
}
