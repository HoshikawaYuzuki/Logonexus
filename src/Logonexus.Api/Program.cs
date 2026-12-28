using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Api.Endpoints;
using Logonexus.Api.Services;
using Logonexus.Core.Interfaces;
using Logonexus.Module.Ai;
using Logonexus.Module.Documents;
using Logonexus.Module.Documents.Services;
using Logonexus.Module.Identity;
using Logonexus.Module.Identity.Models;
using Logonexus.Module.Identity.Services;
using Logonexus.Module.Knowledge;
using Logonexus.Module.Workspace;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

if (args.Contains("--healthcheck", StringComparer.OrdinalIgnoreCase))
{
    var rawPorts = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS");
    var firstPort = rawPorts?
        .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .FirstOrDefault(p => int.TryParse(p, out var portNum) && portNum is > 0 and <= 65535)
        ?? "8080";
    using var hcClient = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        var hcRes = await hcClient.GetAsync($"http://127.0.0.1:{firstPort}/api/health");
        var hcBody = await hcRes.Content.ReadAsStringAsync();
        Environment.ExitCode = Program.IsHealthyHealthcheckResponse(hcRes.StatusCode, hcBody) ? 0 : 1;
    }
    catch
    {
        Environment.ExitCode = 1;
    }
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Register appsettings.Local.json for optional local developer overrides (git-ignored)
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
GoogleOAuthCredentialsConfiguration.Load(builder.Configuration);

// ---------- Database ----------
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<LogonexusDbContext>(options =>
    options.UseNpgsql(connectionString));

// ---------- Health Checks ----------
builder.Services.AddHealthChecks();

// ---------- Upload / Form Size Limits ----------
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = MultiFileDocumentAssembler.MaxRequestBodyBytes;
});

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = MultiFileDocumentAssembler.MaxRequestBodyBytes;
});

// ---------- CORS & Frontend URL ----------
var frontendUrl = (builder.Configuration["FrontendUrl"] ?? "http://localhost:5173").TrimEnd('/');

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(frontendUrl)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

// ---------- Hosting, DataProtection & Reverse Proxy ----------
var requireSecureCookies = builder.Configuration.GetValue<bool?>("Security:RequireSecureCookies")
    ?? !(builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"));
var cookieSecurePolicy = requireSecureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;

var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("Logonexus.Api");
var dpKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dpKeysPath))
{
    Directory.CreateDirectory(dpKeysPath);
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dpKeysPath));
}

if (builder.Configuration.GetValue<bool>("ReverseProxy:EnableForwardedHeaders"))
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
        ReverseProxyConfiguration.Configure(options, builder.Configuration));
}

builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(15);
});

// ---------- Authentication: Cookie + Google OAuth ----------
builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
})
.AddCookie(options =>
{
    options.Cookie.Name = "Logonexus.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.Events.OnValidatePrincipal = async cookie =>
    {
        var users = cookie.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
        var localId = cookie.Principal?.FindFirst("logonexus:user-id")?.Value;
        var googleId = cookie.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var user = localId is not null ? await users.FindByIdAsync(localId)
            : googleId is null ? null : await users.FindByLoginAsync("Google", googleId);
        if (user is null || user.IsDisabled || !user.EmailConfirmed ||
            (localId is not null && cookie.Principal?.IsInRole("Admin") != user.IsAdmin) ||
            (localId is not null && cookie.Principal?.FindFirst("logonexus:stamp")?.Value != user.SecurityStamp))
        {
            cookie.RejectPrincipal();
            await cookie.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    };

    options.Events.OnRedirectToLogin = ctx =>
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = ctx =>
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
})
.AddGoogle(options =>
{
    options.ClientId = builder.Configuration["Google:ClientId"] ?? string.Empty;
    options.ClientSecret = builder.Configuration["Google:ClientSecret"] ?? string.Empty;
    options.CallbackPath = "/api/auth/callback";
    options.SaveTokens = false;
    options.ClaimActions.MapJsonKey("email_verified", "email_verified");
    options.ClaimActions.MapJsonKey("email_verified", "verified_email");

    options.Events.OnRemoteFailure = failure =>
    {
        failure.HandleResponse();
        failure.Response.Redirect(frontendUrl + "/?authError=google");
        return Task.CompletedTask;
    };
    options.Events.OnTicketReceived = async ticketCtx =>
    {
        var userManager = ticketCtx.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
        string? linkUserId = null;
        ticketCtx.Properties?.Items.TryGetValue("link-user", out linkUserId);
        if (linkUserId is not null)
        {
            var authenticated = await ticketCtx.HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (!authenticated.Succeeded || authenticated.Principal?.FindFirst("logonexus:user-id")?.Value != linkUserId)
            { ticketCtx.Fail("Local authentication is required to link Google."); return; }
            var localUser = await userManager.FindByIdAsync(linkUserId);
            if (localUser is null || !string.Equals(localUser.Email, ticketCtx.Principal?.FindFirst(ClaimTypes.Email)?.Value, StringComparison.OrdinalIgnoreCase))
            { ticketCtx.Fail("Google email must match the local account."); return; }
        }
        if (linkUserId is null && await GoogleRegistrationEndpoints.BeginIfRequiredAsync(ticketCtx.HttpContext, ticketCtx.Principal, userManager))
        {
            ticketCtx.HandleResponse();
            ticketCtx.Response.Redirect(frontendUrl + "/?auth=google-phone");
            return;
        }
        var result = await OAuthUserProvisioner.ProvisionGoogleUserAsync(ticketCtx.Principal, userManager, linkUserId);
        if (!result.Succeeded)
        {
            ticketCtx.Fail(result.ErrorMessage!);
            return;
        }
        var user = result.User!;
        if (!await GoogleRegistrationEndpoints.EnsureBootstrapAdminAsync(user, ticketCtx.Principal, userManager, builder.Configuration))
        { ticketCtx.Fail("Permission update failed."); return; }
        ticketCtx.Principal = LocalAccountEndpoints.Principal(user);
    };
});

builder.Services.AddSingleton<IAuthenticationSchemeProvider, ConditionalGoogleSchemeProvider>();
builder.Services.AddSingleton<GoogleRegistrationStore>();

builder.Services.AddAuthorization(options => options.AddPolicy("SystemAdmin", policy => policy.RequireRole("Admin")));

// ---------- Antiforgery ----------
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-XSRF-TOKEN";
    options.Cookie.Name = "Logonexus.Antiforgery";
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
});

// ---------- Swagger ----------
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "Logonexus API", Version = "v0.3.0" });
});

// ---------- Domain Modules ----------
builder.Services.AddIdentityModule()
    .AddEntityFrameworkStores<LogonexusDbContext>()
    .AddDefaultTokenProviders();
builder.Services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromHours(24));
builder.Services.Configure<VerificationEmailSmtpOptions>(builder.Configuration.GetSection("EmailVerification:Smtp"));
builder.Services.AddTransient<IVerificationEmailSender, SmtpVerificationEmailSender>();
builder.Services.AddSingleton<VerificationEmailThrottle>();
builder.Services.AddScoped<EmailVerificationService>();
builder.Services.AddAiModule(
    builder.Configuration,
    defaultToMockProvider: builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"));
builder.Services.AddManagedAiKeys();
builder.Services.AddDocumentsModule(builder.Configuration);
builder.Services.AddKnowledgeModule();
builder.Services.AddWorkspaceModule();

// ---------- Application Use Cases, Persistence Stores & Execution ----------
builder.Services.AddLogonexusApplicationAndPersistence(builder.Configuration);

// ---------- Background Queue Worker (ADR-005) ----------
builder.Services.AddHostedService<Logonexus.Api.Workers.BackgroundJobWorker>();

// ---------- Rate Limiting (ADR-004: partitioned by BOTH UserId and ClientIP) ----------
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (rejectedCtx, ct) =>
    {
        var waitSeconds = 60;
        if (rejectedCtx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            waitSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }

        rejectedCtx.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        rejectedCtx.HttpContext.Response.Headers.RetryAfter = waitSeconds.ToString(CultureInfo.InvariantCulture);
        rejectedCtx.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        await rejectedCtx.HttpContext.Response.WriteAsJsonAsync(
            new
            {
                error = "Too many requests. Please retry later.",
                retryAfterSeconds = waitSeconds
            },
            cancellationToken: ct);
    };

    static RateLimitPolicyConfig ReadPolicyFromRequest(HttpContext ctx, string sectionName, int defaultLimit, int defaultWindowSec)
    {
        var cfg = ctx.RequestServices.GetRequiredService<IConfiguration>().GetSection($"RateLimiting:{sectionName}");
        var limit = Math.Max(1, cfg.GetValue<int?>("PermitLimit") ?? defaultLimit);
        var ipLimit = Math.Max(1, cfg.GetValue<int?>("IpPermitLimit") ?? (limit * 3));
        var win = Math.Max(1, cfg.GetValue<int?>("WindowSeconds") ?? defaultWindowSec);
        return new RateLimitPolicyConfig(limit, ipLimit, win);
    }

    static string GetUserOrAnonPartitionKey(HttpContext ctx, string policyName)
    {
        var userId = ctx.User.Identity?.IsAuthenticated == true
            ? (ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ctx.User.Identity?.Name)
            : null;
        if (!string.IsNullOrWhiteSpace(userId))
        {
            return $"{policyName}:user:{userId}";
        }
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return $"{policyName}:anon:{ip}";
    }

    static string GetIpPartitionKey(HttpContext ctx, string policyName)
    {
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return $"{policyName}:ip:{ip}";
    }

    options.AddPolicy("upload", httpContext =>
    {
        var policy = ReadPolicyFromRequest(httpContext, "Upload", 30, 60);
        return RateLimitPartition.GetFixedWindowLimiter(
            GetUserOrAnonPartitionKey(httpContext, "upload"),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = policy.PermitLimit,
                Window = TimeSpan.FromSeconds(policy.WindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("member-search", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            GetUserOrAnonPartitionKey(httpContext, "member-search"),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("ai-ops", httpContext =>
    {
        var policy = ReadPolicyFromRequest(httpContext, "AiOps", 60, 60);
        return RateLimitPartition.GetFixedWindowLimiter(
            GetUserOrAnonPartitionKey(httpContext, "ai-ops"),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = policy.PermitLimit,
                Window = TimeSpan.FromSeconds(policy.WindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("auth", httpContext =>
    {
        var policy = ReadPolicyFromRequest(httpContext, "Auth", 60, 60);
        return RateLimitPartition.GetFixedWindowLimiter(
            GetIpPartitionKey(httpContext, "auth"),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = policy.PermitLimit,
                Window = TimeSpan.FromSeconds(policy.WindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    // Global secondary IP ceiling across all /api routes to block multi-account IP abuse (ADR-004)
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
    {
        if (!httpContext.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            return RateLimitPartition.GetNoLimiter("non-api");
        }

        var path = httpContext.Request.Path.Value ?? string.Empty;
        RateLimitPolicyConfig policy;
        string bucket;
        if (path.StartsWith("/api/documents/upload", StringComparison.OrdinalIgnoreCase))
        {
            policy = ReadPolicyFromRequest(httpContext, "Upload", 30, 60);
            bucket = "global-upload";
        }
        else if (HttpMethods.IsPost(httpContext.Request.Method)
              && (path.StartsWith("/api/jobs", StringComparison.OrdinalIgnoreCase)
                  || path.Contains("/knowledge/extract", StringComparison.OrdinalIgnoreCase)
                  || (path.StartsWith("/api/assistant", StringComparison.OrdinalIgnoreCase)
                      && !path.EndsWith("/apply", StringComparison.OrdinalIgnoreCase))
                  || path.EndsWith("/ai-breakdown", StringComparison.OrdinalIgnoreCase)
                  || path.EndsWith("/ai-summarize", StringComparison.OrdinalIgnoreCase))
              || (HttpMethods.IsPost(httpContext.Request.Method)
                  && path.StartsWith("/api/workspaces/", StringComparison.OrdinalIgnoreCase)
                  && path.EndsWith("/members", StringComparison.OrdinalIgnoreCase))
              || (HttpMethods.IsGet(httpContext.Request.Method)
                  && path.Equals("/api/search", StringComparison.OrdinalIgnoreCase)
                  && string.Equals(httpContext.Request.Query["semantic"].ToString(), "true", StringComparison.OrdinalIgnoreCase)))
        {
            policy = ReadPolicyFromRequest(httpContext, "AiOps", 60, 60);
            bucket = "global-ai";
        }
        else
        {
            return RateLimitPartition.GetNoLimiter("no-ip-cap");
        }

        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(
            $"{bucket}:ip:{ip}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = policy.IpPermitLimit,
                Window = TimeSpan.FromSeconds(policy.WindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

var app = builder.Build();

// ---------- Security Response Headers ----------
app.Use(async (ctx, next) =>
{
    var isDevSwagger = app.Environment.IsDevelopment()
        && ctx.Request.Path.StartsWithSegments("/swagger", StringComparison.OrdinalIgnoreCase);

    if (!isDevSwagger)
    {
        ctx.Response.OnStarting(() =>
        {
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            ctx.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            if (ctx.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
                // API responses include account data, private documents and OAuth redirects.
                // Keep browsers and shared proxies from retaining them across sessions.
                ctx.Response.Headers.CacheControl = "no-store";
                ctx.Response.Headers.Pragma = "no-cache";
            }
            return Task.CompletedTask;
        });
    }

    await next();
});

// ---------- Global Safe Exception Handler ----------
app.Use(async (errCtx, next) =>
{
    try
    {
        await next();
    }
    catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge && !errCtx.Response.HasStarted)
    {
        errCtx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        await errCtx.Response.WriteAsJsonAsync(new { error = "Request body is too large." });
    }
    catch (Exception exception)
    {
        var logger = errCtx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("GlobalExceptionHandler");
        var exInfo = SafeExceptionLogInfo.Inspect(exception);

        if (exception is OperationCanceledException && errCtx.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation(
                "Request aborted by client before completion (path={Path}, exceptionType={ExceptionType}, traceId={TraceId}).",
                errCtx.Request.Path.Value, exInfo.ExceptionType, errCtx.TraceIdentifier);
            if (!errCtx.Response.HasStarted)
            {
                errCtx.Response.StatusCode = 499;
            }
            return;
        }

        logger.LogError(
            "Unhandled server exception of type {ExceptionType} (innerType={InnerExceptionType}, sqlState={SqlState}) at {Path} (traceId={TraceId}).",
            exInfo.ExceptionType,
            exInfo.InnerExceptionType,
            exInfo.SqlState,
            errCtx.Request.Path.Value,
            errCtx.TraceIdentifier);

        if (!errCtx.Response.HasStarted)
        {
            errCtx.Response.StatusCode = StatusCodes.Status500InternalServerError;
            errCtx.Response.ContentType = "application/json; charset=utf-8";
            await errCtx.Response.WriteAsJsonAsync(new
            {
                error = "An unexpected server error occurred.",
                traceId = errCtx.TraceIdentifier
            });
        }
    }
});

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    using var migScope = app.Services.CreateScope();
    var migDb = migScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
    await migDb.Database.MigrateAsync();
}

if (app.Configuration.GetValue<bool>("ReverseProxy:EnableForwardedHeaders"))
{
    app.UseForwardedHeaders();
}

// ---------- Middleware ----------
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
// Credentials and account details are small. Bound reads before JSON binding,
// including chunked requests and servers without a request-size feature.
app.Use(async (ctx, next) =>
{
    const int authBodyLimit = 16 * 1024;
    if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Path.StartsWithSegments("/api/auth"))
    {
        if (ctx.Request.ContentLength > authBodyLimit)
        {
            ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await ctx.Response.WriteAsJsonAsync(new { error = "Request body is too large." });
            return;
        }
        var bodySize = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (bodySize is { IsReadOnly: false }) bodySize.MaxRequestBodySize = authBodyLimit;
        var originalBody = ctx.Request.Body;
        using var boundedBody = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await originalBody.ReadAsync(buffer.AsMemory(0,
            Math.Min(buffer.Length, authBodyLimit + 1 - (int)boundedBody.Length)), ctx.RequestAborted)) > 0)
        {
            await boundedBody.WriteAsync(buffer.AsMemory(0, read), ctx.RequestAborted);
            if (boundedBody.Length > authBodyLimit)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                await ctx.Response.WriteAsJsonAsync(new { error = "Request body is too large." });
                return;
            }
        }
        boundedBody.Position = 0;
        ctx.Request.Body = boundedBody;
        try { await next(); }
        finally { ctx.Request.Body = originalBody; }
        return;
    }
    await next();
});
app.UseAntiforgery();

// ---------- System & Testing Endpoints ----------
app.MapGet("/", () => Results.Redirect($"{frontendUrl}/"));

if (app.Environment.IsEnvironment("Testing"))
{
    app.MapPost("/api/test/signin", async (HttpContext ctx, TestSignInRequest req, UserManager<ApplicationUser> userManager) =>
    {
        var user = await userManager.FindByLoginAsync("Google", req.GoogleId);
        if (user == null) return Results.NotFound("Test user not found");

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, req.GoogleId),
            new Claim(ClaimTypes.Email, user.Email ?? ""),
            new Claim(ClaimTypes.Name, user.DisplayName ?? "")
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return Results.Ok(new { message = "Signed in" });
    });

    app.MapGet("/api/test/throw", (string? detail) =>
    {
        throw new InvalidOperationException(
            $"Simulated crash AIzaSySecretCanaryTest999 {detail}",
            new TimeoutException($"Inner upstream fault AIzaSyInnerCanaryTest888 {detail}"));
    });
}

app.MapGet("/api/health", async (
    LogonexusDbContext db,
    ISystemAiCredentialProvider credentialProvider,
    CancellationToken ct) =>
{
    var dbStatus = "disconnected";
    try
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
        if (await db.Database.CanConnectAsync(timeoutCts.Token))
            dbStatus = "connected";
    }
    catch
    {
        // DB unreachable or timed out — report disconnected safely without hanging
    }

    return Results.Ok(new
    {
        status = "healthy",
        timestamp = DateTime.UtcNow.ToString("o"),
        version = "0.3.0",
        database = dbStatus,
        aiServiceEnabled = credentialProvider.IsAiServiceEnabled
    });
});

// ---------- Route Groups ----------
app.MapAuthEndpoints();
app.MapLocalAccounts();
app.MapEmailVerification();
app.MapGoogleRegistration();
app.MapManagedAiKeys();
app.MapAssistantQuotaEndpoints();
app.MapAssistantEndpoints();
app.MapWorkspaceEndpoints();
app.MapProjectEndpoints();
app.MapTaskEndpoints();
app.MapNoteEndpoints();
app.MapCalendarEndpoints();
app.MapDocumentEndpoints();
app.MapJobEndpoints();
app.MapKnowledgeEndpoints();
app.MapSearchEndpoints();

app.Run();

public partial class Program
{
    internal static bool IsHealthyHealthcheckResponse(System.Net.HttpStatusCode statusCode, string responseBody)
    {
        if ((int)statusCode is < 200 or >= 300 || string.IsNullOrWhiteSpace(responseBody))
        {
            return false;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(responseBody);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return false;
            }

            if (!doc.RootElement.TryGetProperty("database", out var dbProp)
                || dbProp.ValueKind != System.Text.Json.JsonValueKind.String)
            {
                return false;
            }

            return string.Equals(dbProp.GetString(), "connected", StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    internal static bool TryParseFileManifest(
        string? manifestRaw,
        int fileCount,
        out List<UploadFileManifestEntry>? entries,
        out string error)
        => DocumentUploadManifestParser.TryParse(manifestRaw, fileCount, out entries, out error);
}

internal sealed record RateLimitPolicyConfig(int PermitLimit, int IpPermitLimit, int WindowSeconds);

/// <summary>
/// Hides the Google OAuth scheme when Google:ClientId or Google:ClientSecret is empty so
/// AuthenticationMiddleware does not instantiate GoogleHandler and throw ArgumentException on
/// unauthenticated routes such as /api/health before OAuth credentials are configured.
/// </summary>
internal sealed class ConditionalGoogleSchemeProvider : AuthenticationSchemeProvider
{
    private readonly IConfiguration _config;

    public ConditionalGoogleSchemeProvider(
        Microsoft.Extensions.Options.IOptions<AuthenticationOptions> options,
        IConfiguration config)
        : base(options)
    {
        _config = config;
    }

    private const string GoogleScheme = Microsoft.AspNetCore.Authentication.Google.GoogleDefaults.AuthenticationScheme;

    private bool IsGoogleConfigured =>
        !string.IsNullOrWhiteSpace(_config["Google:ClientId"])
        && !string.IsNullOrWhiteSpace(_config["Google:ClientSecret"]);

    public override async Task<AuthenticationScheme?> GetSchemeAsync(string name)
    {
        if (string.Equals(name, GoogleScheme, StringComparison.OrdinalIgnoreCase)
            && !IsGoogleConfigured)
        {
            return null;
        }

        return await base.GetSchemeAsync(name);
    }

    public override async Task<IEnumerable<AuthenticationScheme>> GetRequestHandlerSchemesAsync()
    {
        var schemes = await base.GetRequestHandlerSchemesAsync();
        return IsGoogleConfigured
            ? schemes
            : schemes.Where(s => !string.Equals(s.Name, GoogleScheme, StringComparison.OrdinalIgnoreCase));
    }

    public override async Task<IEnumerable<AuthenticationScheme>> GetAllSchemesAsync()
    {
        var schemes = await base.GetAllSchemesAsync();
        return IsGoogleConfigured
            ? schemes
            : schemes.Where(s => !string.Equals(s.Name, GoogleScheme, StringComparison.OrdinalIgnoreCase));
    }
}
