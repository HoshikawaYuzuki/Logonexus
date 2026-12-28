using System.Linq.Expressions;
using System.Security.Claims;
using Logonexus.Api.Application.Common;
using Logonexus.Api.Contracts;
using Logonexus.Core.Models;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class EndpointBoundaryHelpers
{
    public static readonly Expression<Func<SourceFile, SourceFileDto>> ProjectSourceFileDto = f => new SourceFileDto(
        f.Id,
        f.OriginalFileName,
        f.DisplayName,
        f.MimeType,
        f.Format.ToString(),
        f.SortOrder,
        f.OriginalOrder,
        f.ContentHash,
        f.ByteLength,
        f.CharLength,
        f.ExtractionStatus.ToString(),
        f.CreatedAt,
        f.UpdatedAt);

    public static SourceFileDto ToSourceFileDto(SourceFile f) => new(
        f.Id,
        f.OriginalFileName,
        f.DisplayName,
        f.MimeType,
        f.Format.ToString(),
        f.SortOrder,
        f.OriginalOrder,
        f.ContentHash,
        f.ByteLength,
        f.CharLength,
        f.ExtractionStatus.ToString(),
        f.CreatedAt,
        f.UpdatedAt);

    public static async Task<IResult?> TryValidateAntiforgeryAsync(HttpContext ctx, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(ctx);
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest(new { error = "Invalid antiforgery token." });
        }
    }

    public static async Task<ApplicationUser?> ResolveAuthenticatedUserAsync(
        HttpContext ctx,
        UserManager<ApplicationUser> userManager)
    {
        if (ctx.User.Identity?.IsAuthenticated != true)
            return null;

        var googleId = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (googleId is null)
            return null;

        var localId = ctx.User.FindFirst("logonexus:user-id")?.Value;
        var user = localId is not null ? await userManager.FindByIdAsync(localId) : await userManager.FindByLoginAsync("Google", googleId);
        return user is { IsDisabled: false, EmailConfirmed: true } ? user : null;
    }

    public static IResult ToHttpResult<T>(UseCaseResult<T> result, HttpContext? ctx = null)
    {
        return result.Kind switch
        {
            UseCaseOutcomeKind.Ok => Results.Ok(result.Value),
            UseCaseOutcomeKind.Created => Results.Created(result.Location ?? string.Empty, result.Value),
            UseCaseOutcomeKind.BadRequest when result.ErrorPayload is string rawText => Results.BadRequest(rawText),
            UseCaseOutcomeKind.BadRequest => Results.BadRequest(result.ErrorPayload),
            UseCaseOutcomeKind.Unauthorized => Results.Unauthorized(),
            UseCaseOutcomeKind.Forbidden => Results.Json(result.ErrorPayload, statusCode: StatusCodes.Status403Forbidden),
            UseCaseOutcomeKind.NotFound => Results.NotFound(result.ErrorPayload),
            UseCaseOutcomeKind.Conflict => Results.Conflict(result.ErrorPayload),
            UseCaseOutcomeKind.PayloadTooLarge => Results.Json(result.ErrorPayload, statusCode: StatusCodes.Status413PayloadTooLarge),
            UseCaseOutcomeKind.TooManyRequests => Results.Json(result.ErrorPayload, statusCode: StatusCodes.Status429TooManyRequests),
            UseCaseOutcomeKind.BadGateway => Results.Json(result.ErrorPayload, statusCode: StatusCodes.Status502BadGateway),
            UseCaseOutcomeKind.ServerError => Results.Json(result.ErrorPayload, statusCode: StatusCodes.Status500InternalServerError),
            UseCaseOutcomeKind.ServiceUnavailable => Results.Json(result.ErrorPayload, statusCode: StatusCodes.Status503ServiceUnavailable),
            UseCaseOutcomeKind.Aborted => MapAborted(result, ctx),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
        };
    }

    private static IResult MapAborted<T>(UseCaseResult<T> result, HttpContext? ctx)
    {
        if (!result.SuppressAbortedStatusWrite && ctx is not null && !ctx.Response.HasStarted)
        {
            ctx.Response.StatusCode = 499;
        }
        return Results.Empty;
    }
}
