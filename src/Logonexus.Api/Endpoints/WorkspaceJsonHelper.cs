using System.Globalization;
using System.Text.Json;
using Logonexus.Api.Services;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class WorkspaceJsonHelper
{
    public static async Task<(ApplicationUser? User, JsonElement Root, JsonDocument? Doc, IResult? Error)> PrepareMutationAsync(
        HttpContext ctx,
        IAntiforgery antiforgery,
        UserManager<ApplicationUser> userManager,
        bool allowEmptyBody,
        CancellationToken ct)
    {
        if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
            return (null, default, null, csrfErr);

        var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
        if (user is null)
            return (null, default, null, Results.Unauthorized());

        var (root, jsonDoc, bodyErr) = await JobBudgetHelpers.ReadJsonObjectAsync(ctx.Request, allowEmptyBody, ct);
        if (bodyErr is not null)
            return (null, default, null, bodyErr);

        return (user, root, jsonDoc, null);
    }

    public static bool TryReadQueryGuid(HttpContext ctx, string name, out Guid? value, out IResult? error)
    {
        value = null;
        error = null;
        if (!ctx.Request.Query.TryGetValue(name, out var rawValues))
            return true;

        var raw = rawValues.ToString().Trim();
        if (raw.Length == 0)
            return true;

        if (!Guid.TryParse(raw, out var parsed) || parsed == Guid.Empty)
        {
            error = Results.BadRequest(new { error = $"Invalid GUID for query parameter '{name}'." });
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryReadQueryDateTime(HttpContext ctx, string name, out DateTime? value, out IResult? error)
    {
        value = null;
        error = null;
        if (!ctx.Request.Query.TryGetValue(name, out var rawValues))
            return true;

        var raw = rawValues.ToString().Trim();
        if (raw.Length == 0)
            return true;

        if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            error = Results.BadRequest(new { error = $"Invalid ISO-8601 date/time for query parameter '{name}'." });
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryReadQueryBool(HttpContext ctx, string name, out bool? value, out IResult? error)
    {
        value = null;
        error = null;
        if (!ctx.Request.Query.TryGetValue(name, out var rawValues))
            return true;

        var raw = rawValues.ToString().Trim();
        if (raw.Length == 0)
            return true;

        if (!bool.TryParse(raw, out var parsed))
        {
            error = Results.BadRequest(new { error = $"Invalid boolean for query parameter '{name}'." });
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryReadQueryInt(HttpContext ctx, string name, out int? value, out IResult? error)
    {
        value = null;
        error = null;
        if (!ctx.Request.Query.TryGetValue(name, out var rawValues))
            return true;

        var raw = rawValues.ToString().Trim();
        if (raw.Length == 0)
            return true;

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            error = Results.BadRequest(new { error = $"Invalid integer for query parameter '{name}'." });
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryReadOptionalString(
        JsonElement root,
        string name,
        out bool hasProperty,
        out string? value,
        out string? error)
    {
        hasProperty = false;
        value = null;
        error = null;

        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, name, out var prop))
            return true;

        hasProperty = true;
        if (prop.ValueKind == JsonValueKind.Null)
            return true;

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"'{name}' must be a string.";
            return false;
        }

        value = prop.GetString();
        return true;
    }

    public static bool TryReadOptionalGuid(
        JsonElement root,
        string name,
        out bool hasProperty,
        out Guid? value,
        out string? error)
    {
        hasProperty = false;
        value = null;
        error = null;

        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, name, out var prop))
            return true;

        hasProperty = true;
        if (prop.ValueKind == JsonValueKind.Null)
            return true;

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"'{name}' must be a GUID string.";
            return false;
        }

        var raw = prop.GetString()?.Trim();
        if (string.IsNullOrEmpty(raw))
            return true;

        if (!Guid.TryParse(raw, out var parsed) || parsed == Guid.Empty)
        {
            error = $"'{name}' must be a valid non-empty GUID.";
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryReadOptionalBool(
        JsonElement root,
        string name,
        out bool hasProperty,
        out bool? value,
        out string? error)
    {
        hasProperty = false;
        value = null;
        error = null;

        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, name, out var prop))
            return true;

        hasProperty = true;
        if (prop.ValueKind == JsonValueKind.Null)
            return true;

        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            error = $"'{name}' must be a boolean.";
            return false;
        }

        value = prop.GetBoolean();
        return true;
    }

    public static bool TryReadOptionalInt(
        JsonElement root,
        string name,
        out bool hasProperty,
        out int? value,
        out string? error)
    {
        hasProperty = false;
        value = null;
        error = null;

        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, name, out var prop))
            return true;

        hasProperty = true;
        if (prop.ValueKind == JsonValueKind.Null)
            return true;

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var parsed))
        {
            error = $"'{name}' must be an integer.";
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryReadOptionalDateTime(
        JsonElement root,
        string name,
        out bool hasProperty,
        out DateTime? value,
        out string? error)
    {
        hasProperty = false;
        value = null;
        error = null;

        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, name, out var prop))
            return true;

        hasProperty = true;
        if (prop.ValueKind == JsonValueKind.Null)
            return true;

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"'{name}' must be an ISO-8601 date/time string.";
            return false;
        }

        var raw = prop.GetString()?.Trim();
        if (string.IsNullOrEmpty(raw))
            return true;

        if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            error = $"'{name}' must be a valid ISO-8601 date/time.";
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryReadOptionalStringArray(
        JsonElement root,
        string name,
        out bool hasProperty,
        out IReadOnlyList<string>? value,
        out string? error)
    {
        hasProperty = false;
        value = null;
        error = null;

        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, name, out var prop))
            return true;

        hasProperty = true;
        if (prop.ValueKind == JsonValueKind.Null)
        {
            value = Array.Empty<string>();
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            error = $"'{name}' must be an array of strings.";
            return false;
        }

        var list = new List<string>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = $"Each element in '{name}' must be a string.";
                return false;
            }
            list.Add(item.GetString() ?? string.Empty);
        }

        value = list;
        return true;
    }

    public static bool TryReadOptionalGuidArray(
        JsonElement root,
        string name,
        out bool hasProperty,
        out IReadOnlyList<Guid>? value,
        out string? error)
    {
        hasProperty = false;
        value = null;
        error = null;

        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, name, out var prop))
            return true;

        hasProperty = true;
        if (prop.ValueKind == JsonValueKind.Null)
        {
            value = Array.Empty<Guid>();
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            error = $"'{name}' must be an array of GUID strings.";
            return false;
        }

        var list = new List<Guid>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String
                || !Guid.TryParse(item.GetString()?.Trim(), out var parsed)
                || parsed == Guid.Empty)
            {
                error = $"Each element in '{name}' must be a valid non-empty GUID string.";
                return false;
            }
            list.Add(parsed);
        }

        value = list;
        return true;
    }
}
