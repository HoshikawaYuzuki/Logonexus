using System.Security.Claims;
using System.Security.Cryptography;
using Logonexus.Module.Identity.Models;
using Logonexus.Module.Identity.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Logonexus.Api.Endpoints;

internal sealed class GoogleRegistrationStore : IDisposable
{
    private readonly MemoryCache pending = new(new MemoryCacheOptions { SizeLimit = 10_000 });
    private readonly object gate = new();

    public string Create(ClaimsPrincipal principal)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var identity = new ClaimsIdentity(principal.Claims.Where(c => c.Type == ClaimTypes.NameIdentifier ||
            c.Type == ClaimTypes.Email || c.Type == ClaimTypes.Name || c.Type == "email_verified"), "Google");
        lock (gate)
            pending.Set(token, new ClaimsPrincipal(identity), new MemoryCacheEntryOptions
            { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5), Size = 1 });
        return token;
    }

    public ClaimsPrincipal? Read(string? token, bool consume = false)
    {
        if (token is null || token.Length != 64) return null;
        lock (gate)
        {
            if (!pending.TryGetValue<ClaimsPrincipal>(token, out var principal)) return null;
            if (consume) pending.Remove(token);
            return principal;
        }
    }

    public void Dispose() => pending.Dispose();
}

internal static class GoogleRegistrationEndpoints
{
    internal const string CookieName = "Logonexus.GoogleRegistration";

    internal static async Task<bool> BeginIfRequiredAsync(HttpContext ctx, ClaimsPrincipal? principal,
        UserManager<ApplicationUser> users)
    {
        var googleId = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var email = principal?.FindFirst(ClaimTypes.Email)?.Value;
        if (string.IsNullOrWhiteSpace(googleId) || string.IsNullOrWhiteSpace(email) ||
            !string.Equals(principal?.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase))
            return false;
        if (await users.FindByLoginAsync(OAuthUserProvisioner.GoogleProvider, googleId) is not null ||
            await users.FindByEmailAsync(email) is not null) return false;
        var store = ctx.RequestServices.GetRequiredService<GoogleRegistrationStore>();
        store.Read(ctx.Request.Cookies[CookieName], consume: true);
        ctx.Response.Cookies.Append(CookieName, store.Create(principal!), CookieOptions(ctx));
        return true;
    }

    internal static IEndpointRouteBuilder MapGoogleRegistration(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/auth/google-registration", (HttpContext ctx, GoogleRegistrationStore store) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var principal = store.Read(ctx.Request.Cookies[CookieName]);
            return principal is null ? Results.Unauthorized() : Results.Ok(new
            {
                email = principal.FindFirst(ClaimTypes.Email)?.Value,
                displayName = principal.FindFirst(ClaimTypes.Name)?.Value
            });
        }).RequireRateLimiting("auth");

        app.MapPost("/api/auth/google-register", async (PhoneRequest request, HttpContext ctx,
            IAntiforgery csrf, GoogleRegistrationStore store, UserManager<ApplicationUser> users, IConfiguration config) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } error) return error;
            var phone = LocalAccountEndpoints.NormalizePhoneNumber(request.PhoneNumber);
            if (phone is null) return Results.BadRequest(new { error = "Use a phone number with 8–15 digits and an optional leading +." });
            var principal = store.Read(ctx.Request.Cookies[CookieName], consume: true);
            ctx.Response.Cookies.Delete(CookieName, CookieOptions(ctx));
            if (principal is null) return Results.Unauthorized();
            var email = principal.FindFirst(ClaimTypes.Email)!.Value;
            var googleId = principal.FindFirst(ClaimTypes.NameIdentifier)!.Value;
            // A pending registration cannot be replayed to sign in to an existing account.
            if (await users.FindByLoginAsync(OAuthUserProvisioner.GoogleProvider, googleId) is not null ||
                await users.FindByEmailAsync(email) is not null)
                return Results.Conflict(new { error = "Account already exists. Please sign in again." });
            var result = await OAuthUserProvisioner.ProvisionGoogleUserAsync(principal, users, newUserPhoneNumber: phone);
            if (!result.Succeeded) return Results.BadRequest(new { error = "Account could not be created. Please try Google sign-in again." });
            var user = result.User!;
            if (!await EnsureBootstrapAdminAsync(user, principal, users, config)) return Results.Conflict();
            await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                LocalAccountEndpoints.Principal(user), new AuthenticationProperties { IsPersistent = false });
            return Results.Ok(new { message = "Account created." });
        }).RequireRateLimiting("auth");
        return app;
    }

    internal static async Task<bool> EnsureBootstrapAdminAsync(ApplicationUser user, ClaimsPrincipal? principal,
        UserManager<ApplicationUser> users, IConfiguration config)
    {
        var bootstrap = config["Admin:BootstrapGoogleEmail"]?.Trim();
        if (user.IsAdmin || string.IsNullOrWhiteSpace(bootstrap) ||
            !string.Equals(principal?.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(principal?.FindFirst(ClaimTypes.Email)?.Value, bootstrap, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(user.Email, bootstrap, StringComparison.OrdinalIgnoreCase) ||
            await users.Users.AnyAsync(u => u.IsAdmin)) return true;
        user.IsAdmin = true;
        return (await users.UpdateSecurityStampAsync(user)).Succeeded;
    }

    private static CookieOptions CookieOptions(HttpContext ctx)
    {
        var options = ctx.RequestServices.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme).Cookie.Build(ctx);
        options.HttpOnly = true;
        options.SameSite = SameSiteMode.Strict;
        options.Path = "/api/auth";
        options.MaxAge = TimeSpan.FromMinutes(5);
        return options;
    }

    internal record PhoneRequest(string? PhoneNumber);
}
