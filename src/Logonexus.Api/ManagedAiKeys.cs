using System.Security.Claims;
using System.Security.Cryptography;
using Logonexus.Api.Endpoints;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Services;
using Logonexus.Module.Ai.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

internal static class ManagedAiKeyExtensions
{
    public static void AddManagedAiKeys(this IServiceCollection services)
    {
        services.AddSingleton<SystemAiCredentialProvider>();
        services.AddSingleton<ManagedAiKeys>();
        services.AddSingleton<ISystemAiCredentialProvider>(sp => sp.GetRequiredService<ManagedAiKeys>());
    }

    public static void MapManagedAiKeys(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/ai-key").RequireAuthorization("SystemAdmin").RequireRateLimiting("auth");
        group.MapGet("", (ManagedAiKeys keys) => Results.Ok(keys.Status()));
        group.MapPut("", async (HttpContext ctx, IAntiforgery csrf, ManagedAiKeys keys, KeyUpdate request) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } error) return error;
            if (!ctx.Request.IsHttps && (ctx.Connection.RemoteIpAddress is not { } remote || !System.Net.IPAddress.IsLoopback(remote)))
                return Results.BadRequest(new { error = "Use HTTPS to manage AI keys." });
            if (keys.ActiveProvider is not ("Gemini" or "OpenAI" or "DeepSeek"))
                return Results.BadRequest(new { error = "No external AI provider is configured." });
            if (request.Action is not ("replace" or "disable" or "restore"))
                return Results.BadRequest(new { error = "Unknown action." });
            if (request.Action == "replace" && (request.ApiKey is null || request.ApiKey.Length is < 16 or > 1024
                || request.ApiKey.Any(c => c < 33 || c > 126)))
                return Results.BadRequest(new { error = "Enter a valid provider key without spaces." });
            try
            {
                keys.Update(request.Action, request.ApiKey, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier));
                return Results.Ok(keys.Status());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                return Results.Json(new { error = "The protected key store is unavailable." }, statusCode: 503);
            }
        }).WithMetadata(new RequestSizeLimitAttribute(4096));
    }

    internal sealed class KeyUpdate
    {
        public string? Action { get; init; }
        public string? ApiKey { get; init; }
    }
}

// A protected override per operator-selected provider. A disabled override survives
// restarts. The original local file/environment is only used in inherited mode.
internal sealed class ManagedAiKeys(
    SystemAiCredentialProvider original, IDataProtectionProvider dataProtection, IConfiguration configuration,
    IHostEnvironment environment, ILogger<ManagedAiKeys> log) : ISystemAiCredentialProvider
{
    private readonly object sync = new();
    private readonly string directory = configuration["Admin:KeyDirectory"] ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Logonexus", environment.EnvironmentName, "ai-keys");

    public string ActiveProvider => original.ActiveProvider;
    public string DefaultModel => original.DefaultModel;
    public bool HasCredentialForActiveProvider => ResolveActiveCredential().Succeeded;
    public bool IsAiServiceEnabled => original.IsAiServiceEnabled && Load().Mode is not ("disabled" or "unavailable");
    public SystemAiServicePublicStatus GetPublicStatus() => new(IsAiServiceEnabled, HasCredentialForActiveProvider);

    public object Status() => new
    {
        provider = ActiveProvider, model = DefaultModel, mode = Load().Mode,
        enabled = IsAiServiceEnabled, configured = HasCredentialForActiveProvider
    };

    private (string Mode, string? Key) Load()
    {
        var provider = ActiveProvider;
        if (provider is not ("Gemini" or "OpenAI" or "DeepSeek")) return ("inherited", null);
        lock (sync)
        {
            try
            {
                var data = File.ReadAllText(Path.Combine(directory, provider + ".protected"));
                var key = dataProtection.CreateProtector("Logonexus.ManagedKey.v1", provider).Unprotect(data);
                return key.Length == 0 ? ("disabled", null) : ("override", key);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return ("inherited", null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or FormatException)
            {
                return ("unavailable", null);
            }
        }
    }

    public SystemAiCredentialResolution ResolveActiveCredential()
    {
        var (mode, key) = Load();
        if (!original.IsAiServiceEnabled || mode == "inherited") return original.ResolveActiveCredential();
        if (key is null)
            return new(false, ActiveProvider, DefaultModel, null, null, "AiServiceDisabled", "AI key unavailable or disabled.");
        return new(true, ActiveProvider, DefaultModel, key, AiProviderDefaults.GetFixedEndpoint(ActiveProvider));
    }

    internal void Update(string action, string? key, string? actor)
    {
        lock (sync)
        {
            var provider = ActiveProvider;
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, provider + ".protected");
            if (action == "restore") File.Delete(target);
            else
            {
                var protectedKey = dataProtection.CreateProtector("Logonexus.ManagedKey.v1", provider)
                    .Protect(action == "disable" ? string.Empty : key!);
                var temp = Path.Combine(directory, Path.GetRandomFileName());
                try
                {
                    File.WriteAllText(temp, protectedKey);
                    File.Move(temp, target, true);
                }
                finally { File.Delete(temp); }
            }
            log.LogInformation("System administrator {Actor} performed {Action} for {Provider} credentials", actor, action, provider);
        }
    }
}
