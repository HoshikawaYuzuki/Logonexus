using System.Security.Claims;
using System.ComponentModel.DataAnnotations;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Logonexus.Api.Services;

namespace Logonexus.Api.Endpoints;

internal static class LocalAccountEndpoints
{
    public static ClaimsPrincipal Principal(ApplicationUser user) => new(new ClaimsIdentity(
        new[] {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim("logonexus:user-id", user.Id.ToString()),
            new Claim("logonexus:stamp", user.SecurityStamp ?? ""),
            new Claim(ClaimTypes.Name, user.DisplayName),
            new Claim(ClaimTypes.Email, user.Email ?? ""),
            new Claim(ClaimTypes.Role, user.IsAdmin ? "Admin" : "User")
        }, CookieAuthenticationDefaults.AuthenticationScheme));

    public static IEndpointRouteBuilder MapLocalAccounts(this IEndpointRouteBuilder app)
    {
        app.MapAccountProfile();
        app.MapPost("/api/auth/register", async (RegisterRequest req, HttpContext ctx, IAntiforgery csrf, UserManager<ApplicationUser> users, EmailVerificationService verification, CancellationToken cancellationToken) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } err) return err;
            if (req.Email is null || req.Email.Length > 254 || !new EmailAddressAttribute().IsValid(req.Email) ||
                req.Password is null || req.Password.Length is < 12 or > 128 || string.IsNullOrWhiteSpace(req.DisplayName) || req.DisplayName.Length > 100)
                return Results.BadRequest(new { error = "Use a valid email, name and a password of 12–128 characters." });
            var phoneNumber = NormalizePhoneNumber(req.PhoneNumber);
            if (phoneNumber is null)
                return Results.BadRequest(new { error = "Use a phone number with 8–15 digits and an optional leading +." });
            if (string.Equals(req.Email.Trim(), ctx.RequestServices.GetRequiredService<IConfiguration>()["Admin:BootstrapGoogleEmail"]?.Trim(), StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Please use Google sign-in." });
            var user = new ApplicationUser { UserName = req.Email.Trim(), Email = req.Email.Trim(), DisplayName = req.DisplayName.Trim(), PhoneNumber = phoneNumber, LockoutEnabled = true };
            var result = await users.CreateAsync(user, req.Password);
            if (!result.Succeeded) return Results.BadRequest(new { error = "Account could not be created. Try signing in or use another email." });
            var delivery = await verification.SendAsync(user, cancellationToken);
            return Results.Ok(new { message = "Verify your email before signing in.", requiresEmailVerification = true, delivery.VerificationEmailSent, delivery.VerificationEmailStatus, delivery.RetryAfterSeconds });
        }).RequireRateLimiting("auth");

        app.MapPost("/api/auth/local-login", async (LoginRequest req, HttpContext ctx, IAntiforgery csrf, UserManager<ApplicationUser> users) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } err) return err;
            if (req.Email is null || req.Email.Length > 254 || req.Password is null || req.Password.Length > 128) return Results.Unauthorized();
            var user = await users.FindByEmailAsync(req.Email.Trim());
            if (user is null) { _ = users.PasswordHasher.HashPassword(new ApplicationUser(), req.Password); return Results.Unauthorized(); }
            if (user.IsDisabled || await users.IsLockedOutAsync(user)) return Results.Unauthorized();
            if (!await users.CheckPasswordAsync(user, req.Password)) { await users.AccessFailedAsync(user); return Results.Unauthorized(); }
            await users.ResetAccessFailedCountAsync(user);
            if (!user.EmailConfirmed)
                return Results.Json(new { errorCode = "EmailVerificationRequired", error = "Verify your email before signing in." }, statusCode: StatusCodes.Status403Forbidden);
            await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(user), new AuthenticationProperties { IsPersistent = false });
            return Results.Ok(new { message = "Signed in." });
        }).RequireRateLimiting("auth");

        app.MapPost("/api/auth/change-password", async (PasswordRequest req, HttpContext ctx, IAntiforgery csrf, UserManager<ApplicationUser> users) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } err) return err;
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            if (req.NewPassword is null || req.NewPassword.Length is < 12 or > 128 || req.CurrentPassword?.Length > 128) return Results.BadRequest();
            var hasPassword = await users.HasPasswordAsync(user);
            var result = hasPassword
                ? await users.ChangePasswordAsync(user, req.CurrentPassword ?? "", req.NewPassword)
                : await users.AddPasswordAsync(user, req.NewPassword);
            if (!result.Succeeded) return Results.BadRequest(new { error = "Password could not be changed." });
            await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(user));
            return Results.Ok(new { message = "Password updated." });
        }).RequireAuthorization().RequireRateLimiting("auth");

        app.MapPost("/api/auth/link-google", async (LinkRequest req, HttpContext ctx, IAntiforgery csrf, UserManager<ApplicationUser> users, IDataProtectionProvider protection) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } err) return err;
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null || user.IsDisabled || await users.IsLockedOutAsync(user)) return Results.Unauthorized();
            if (req.Password is null || req.Password.Length > 128 || !await users.CheckPasswordAsync(user, req.Password))
            { if (user is not null) await users.AccessFailedAsync(user); return Results.Unauthorized(); }
            var proof = protection.CreateProtector("Logonexus.GoogleLink.v1").ToTimeLimitedDataProtector()
                .Protect(user.Id + "|" + user.SecurityStamp, TimeSpan.FromMinutes(5));
            ctx.Response.Cookies.Append("Logonexus.LinkProof", proof, LinkProofCookieOptions(ctx));
            return Results.Ok(new { url = "/api/auth/link-google/continue" });
        }).RequireAuthorization().RequireRateLimiting("auth");
        app.MapGet("/api/auth/link-google/continue", async (HttpContext ctx, UserManager<ApplicationUser> users, IDataProtectionProvider protection) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(ctx.Request.Cookies["Logonexus.LinkProof"])) return Results.Unauthorized();
            try
            {
                var proof = protection.CreateProtector("Logonexus.GoogleLink.v1").ToTimeLimitedDataProtector()
                    .Unprotect(ctx.Request.Cookies["Logonexus.LinkProof"] ?? "");
                if (proof != user.Id + "|" + user.SecurityStamp) return Results.Unauthorized();
            }
            catch (System.Security.Cryptography.CryptographicException) { return Results.Unauthorized(); }
            ctx.Response.Cookies.Delete("Logonexus.LinkProof", LinkProofCookieOptions(ctx));
            var schemes = ctx.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
            if (await schemes.GetSchemeAsync("Google") is null)
            {
                if (ctx.Request.Headers.Accept.Any(value => value?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true))
                    return Results.Redirect((ctx.RequestServices.GetRequiredService<IConfiguration>()["FrontendUrl"] ?? "http://localhost:5173").TrimEnd('/') + "/settings?section=account&authError=google-unavailable");
                return Results.Problem(statusCode: 503, title: "Google sign-in is unavailable.");
            }
            var properties = new AuthenticationProperties { RedirectUri = (ctx.RequestServices.GetRequiredService<IConfiguration>()["FrontendUrl"] ?? "http://localhost:5173").TrimEnd('/') + "/settings?section=account" };
            properties.Items["link-user"] = user.Id.ToString();
            return Results.Challenge(properties, ["Google"]);
        }).RequireAuthorization().RequireRateLimiting("auth");

        app.MapPost("/api/admin/users", async (CreateAccountRequest req, HttpContext ctx, IAntiforgery csrf, UserManager<ApplicationUser> users, EmailVerificationService verification, CancellationToken cancellationToken) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } err) return err;
            if (string.IsNullOrWhiteSpace(req.Email) || req.Email.Length > 254 || !new EmailAddressAttribute().IsValid(req.Email) ||
                string.IsNullOrWhiteSpace(req.DisplayName) || req.DisplayName.Length > 100 || req.Password is null || req.Password.Length is < 12 or > 128 ||
                req.Role is not ("User" or "Admin")) return Results.BadRequest(new { error = "Invalid account details." });
            var phoneNumber = NormalizePhoneNumber(req.PhoneNumber);
            if (phoneNumber is null)
                return Results.BadRequest(new { error = "Use a phone number with 8–15 digits and an optional leading +." });
            var bootstrap = ctx.RequestServices.GetRequiredService<IConfiguration>()["Admin:BootstrapGoogleEmail"];
            if (string.Equals(req.Email.Trim(), bootstrap?.Trim(), StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Use Google sign-in for this address." });
            var user = new ApplicationUser { UserName = req.Email.Trim(), Email = req.Email.Trim(), DisplayName = req.DisplayName.Trim(),
                PhoneNumber = phoneNumber, IsAdmin = req.Role == "Admin", IsAiAccessEnabled = req.IsAiAccessEnabled, EmailConfirmed = false, LockoutEnabled = true };
            var result = await users.CreateAsync(user, req.Password);
            if (!result.Succeeded) return Results.BadRequest(new { error = "Account could not be created. Check the details or use another email." });
            var delivery = await verification.SendAsync(user, cancellationToken);
            return Results.Created($"/api/admin/users/{user.Id}", new { user.Id, user.AccountId, user.Email, user.DisplayName, user.IsAdmin, user.IsDisabled, user.IsAiAccessEnabled, user.CreatedAt, delivery.VerificationEmailSent, delivery.VerificationEmailStatus, delivery.RetryAfterSeconds });
        }).RequireAuthorization("SystemAdmin").RequireRateLimiting("auth");
        app.MapGet("/api/admin/users", async (UserManager<ApplicationUser> users) =>
            Results.Ok(await users.Users.OrderBy(u => u.Email).Select(u => new { u.Id, u.AccountId, u.Email, u.DisplayName, u.IsAdmin, u.IsDisabled, u.IsAiAccessEnabled, u.CreatedAt }).ToListAsync()))
            .RequireAuthorization("SystemAdmin");
        app.MapPatch("/api/admin/users/{id:guid}", async (Guid id, AdminRequest req, HttpContext ctx, IAntiforgery csrf, UserManager<ApplicationUser> users) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } err) return err;
            var current = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            var target = await users.FindByIdAsync(id.ToString());
            if (target is null) return Results.NotFound();
            if (current?.Id == id && (req.IsDisabled == true || req.IsAdmin == false)) return Results.BadRequest(new { error = "You cannot disable or demote your own administrator account." });
            if (req.IsDisabled.HasValue) target.IsDisabled = req.IsDisabled.Value;
            if (req.IsAdmin.HasValue) target.IsAdmin = req.IsAdmin.Value;
            if (req.IsAiAccessEnabled.HasValue) target.IsAiAccessEnabled = req.IsAiAccessEnabled.Value;
            var result = req.IsAdmin.HasValue || req.IsDisabled.HasValue
                ? await users.UpdateSecurityStampAsync(target) : await users.UpdateAsync(target);
            if (!result.Succeeded) return Results.Conflict();
            return Results.Ok(new { target.Id, target.IsAdmin, target.IsDisabled, target.IsAiAccessEnabled });
        }).RequireAuthorization("SystemAdmin").RequireRateLimiting("auth");
        return app;
    }
    private static CookieOptions LinkProofCookieOptions(HttpContext ctx)
    {
        // Use the same configured transport policy as the session cookie, including
        // deployments where TLS terminates before the application receives a request.
        var auth = ctx.RequestServices.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var options = auth.Cookie.Build(ctx);
        options.HttpOnly = true;
        options.SameSite = SameSiteMode.Strict;
        options.Path = "/api/auth";
        options.MaxAge = TimeSpan.FromMinutes(5);
        return options;
    }

    internal static string? NormalizePhoneNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 32) return null;
        var compact = string.Concat(value.Where(c => c is not (' ' or '.' or '-')));
        var digits = compact.StartsWith('+') ? compact.AsSpan(1) : compact.AsSpan();
        if (digits.Length is < 8 or > 15) return null;
        foreach (var digit in digits)
            if (digit is < '0' or > '9') return null;
        return compact;
    }

    public record RegisterRequest(string Email, string Password, string DisplayName, string? PhoneNumber);
    public record LoginRequest(string Email, string Password);
    public record PasswordRequest(string? CurrentPassword, string NewPassword);
    public record LinkRequest(string Password);
    public record CreateAccountRequest(string Email, string Password, string DisplayName, string Role, bool IsAiAccessEnabled, string? PhoneNumber);
    public record AdminRequest(bool? IsAdmin, bool? IsDisabled, bool? IsAiAccessEnabled);
}
