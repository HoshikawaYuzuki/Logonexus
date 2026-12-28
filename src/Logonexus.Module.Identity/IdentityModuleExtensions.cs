using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Logonexus.Module.Identity.Services;

namespace Logonexus.Module.Identity;

public static class IdentityModuleExtensions
{
    public static IdentityBuilder AddIdentityModule(this IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Scoped<IPasswordHasher<ApplicationUser>, Argon2idPasswordHasher>());
        return services.AddIdentityCore<ApplicationUser>(options =>
        {
            // Relax password complexity for OAuth-provisioned accounts.
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequiredLength = 12;
            options.User.RequireUniqueEmail = true;
            options.SignIn.RequireConfirmedEmail = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        });
    }
}
