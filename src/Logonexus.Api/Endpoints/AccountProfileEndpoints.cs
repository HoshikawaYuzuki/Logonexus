using System.ComponentModel.DataAnnotations;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Logonexus.Api.Services;

namespace Logonexus.Api.Endpoints;

internal static class AccountProfileEndpoints
{
    public static IEndpointRouteBuilder MapAccountProfile(this IEndpointRouteBuilder app)
    {
        app.MapPatch("/api/auth/profile", async (ProfileRequest request, HttpContext context,
            IAntiforgery csrf, UserManager<ApplicationUser> users, IConfiguration configuration,
            EmailVerificationService verification, CancellationToken cancellationToken) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(context, csrf) is { } error) return error;
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(context, users);
            if (user is null || user.IsDisabled || await users.IsLockedOutAsync(user)) return Results.Unauthorized();

            var email = request.Email?.Trim();
            var name = request.DisplayName?.Trim();
            if (string.IsNullOrWhiteSpace(email) || request.Email!.Length > 254 ||
                !new EmailAddressAttribute().IsValid(email) || string.IsNullOrWhiteSpace(name) ||
                request.DisplayName!.Length > 100 || request.CurrentPassword?.Length > 128)
                return Results.BadRequest(new { errorCode = "InvalidProfile", error = "Use a valid email and a name of at most 100 characters." });
            var phone = LocalAccountEndpoints.NormalizePhoneNumber(request.PhoneNumber);
            if (phone is null)
                return Results.BadRequest(new { errorCode = "InvalidPhoneNumber", error = "Use a phone number with 8–15 digits and an optional leading +." });

            var emailChanged = !string.Equals(users.NormalizeEmail(email), user.NormalizedEmail, StringComparison.Ordinal);
            if (emailChanged)
            {
                if (string.Equals(email, configuration["Admin:BootstrapGoogleEmail"]?.Trim(), StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { errorCode = "ReservedEmail", error = "This email address is reserved for Google sign-in." });
                if (!await users.HasPasswordAsync(user))
                    return Results.BadRequest(new { errorCode = "PasswordRequired", error = "Add a password in Account security before changing your email." });
                if (string.IsNullOrEmpty(request.CurrentPassword) || !await users.CheckPasswordAsync(user, request.CurrentPassword))
                {
                    await users.AccessFailedAsync(user);
                    return Results.BadRequest(new { errorCode = "IncorrectPassword", error = "Enter your current password to change your email." });
                }

                var emailOwner = await users.FindByEmailAsync(email);
                var nameOwner = await users.FindByNameAsync(email);
                if ((emailOwner is not null && emailOwner.Id != user.Id) || (nameOwner is not null && nameOwner.Id != user.Id))
                    return Results.Conflict(new { errorCode = "EmailUnavailable", error = "This email address is already in use." });
            }

            var authentication = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            user.DisplayName = name;
            // The new contact details have not been verified. A Google login remains
            // attached to its immutable subject and cannot confirm a different email.
            if (!string.Equals(user.PhoneNumber, phone, StringComparison.Ordinal)) user.PhoneNumberConfirmed = false;
            user.PhoneNumber = phone;
            user.Email = email;
            user.UserName = email;
            if (emailChanged) user.EmailConfirmed = false;
            user.SecurityStamp = Guid.NewGuid().ToString("N");

            // One Identity update validates and normalizes both email and username,
            // and persists the profile and security stamp together. Optimistic
            // concurrency prevents overwriting a concurrent account change.
            IdentityResult result;
            try { result = await users.UpdateAsync(user); }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Conflict(new { errorCode = "EmailUnavailable", error = "This email address is already in use." });
            }
            if (!result.Succeeded)
            {
                var duplicate = result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName");
                return Results.Conflict(new
                {
                    errorCode = duplicate ? "EmailUnavailable" : "ProfileConflict",
                    error = duplicate ? "This email address is already in use." : "Profile could not be updated. Refresh and try again."
                });
            }

            if (user.EmailConfirmed)
                await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                    LocalAccountEndpoints.Principal(user), authentication.Properties ?? new AuthenticationProperties());
            else
                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            var delivery = emailChanged ? await verification.SendAsync(user, cancellationToken) : new VerificationDelivery(false, "not-required");
            return Results.Ok(new { message = "Profile updated.", emailChanged, requiresEmailVerification = !user.EmailConfirmed,
                delivery.VerificationEmailSent, delivery.VerificationEmailStatus, delivery.RetryAfterSeconds });
        }).RequireAuthorization().RequireRateLimiting("auth");
        return app;
    }

    internal sealed record ProfileRequest(string? DisplayName, string? PhoneNumber, string? Email, string? CurrentPassword);
}
