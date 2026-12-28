using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Documents;
using Logonexus.Api.Contracts;
using Logonexus.Module.Documents.Services;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static partial class DocumentEndpoints
{
    [GeneratedRegex(@"^[a-zA-Z]{2,3}(-[a-zA-Z0-9]{2,8})*$")]
    private static partial Regex LanguageTagRegex();

    private static bool IsSupportedBaselineExtension(string fileName)
        => DocumentFileFormats.IsSupportedExtension(fileName);

    public static IEndpointRouteBuilder MapDocumentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/documents/upload", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            UploadDocumentService uploadService,
            IAntiforgery antiforgery,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var appUser = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (appUser is null) return Results.Unauthorized();

            if (ctx.Request.ContentLength is > MultiFileDocumentAssembler.MaxRequestBodyBytes)
                return Results.Json(new { error = "Request payload exceeds the 30 MB maximum upload limit." }, statusCode: StatusCodes.Status413PayloadTooLarge);

            if (!ctx.Request.HasFormContentType)
                return Results.BadRequest("Request must be multipart/form-data.");

            var uploadLogger = loggerFactory.CreateLogger("DocumentUpload");
            IFormCollection form;
            try
            {
                form = await ctx.Request.ReadFormAsync(ct);
            }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested || ct.IsCancellationRequested)
            {
                uploadLogger.LogInformation(
                    "Document upload aborted cleanly during multipart read (phase=form_read, outcome=client_aborted_pre_commit, userId={UserId}, traceId={TraceId}).",
                    appUser.Id, ctx.TraceIdentifier);
                if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 499;
                return Results.Empty;
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Json(new { error = "Request payload exceeds the 30 MB maximum upload limit." }, statusCode: StatusCodes.Status413PayloadTooLarge);
            }
            catch (InvalidDataException)
            {
                return Results.BadRequest("Uploaded multipart form or file exceeds the maximum allowed size limit.");
            }
            catch (BadHttpRequestException ex)
            {
                return Results.StatusCode(ex.StatusCode);
            }

            var singleFiles = form.Files.GetFiles("file");
            var multiFiles = form.Files.GetFiles("files");

            if (singleFiles.Count > 0 && multiFiles.Count > 0)
                return Results.BadRequest("Provide either 'file' for single-file upload or 'files' for multi-file upload, not both.");

            if (singleFiles.Count > 1)
                return Results.BadRequest("Use 'files' form field when uploading multiple files.");

            if (singleFiles.Count == 0 && multiFiles.Count == 0)
                return Results.BadRequest("Missing or empty file.");

            if (singleFiles.Count == 1)
            {
                var singleFile = singleFiles[0];
                if (singleFile.Length == 0)
                    return Results.BadRequest("Missing or empty file.");
                if (singleFile.Length > TxtParser.MaxFileSizeBytes)
                    return Results.BadRequest($"File size {singleFile.Length} bytes exceeds the 10 MB limit.");
                if (!IsSupportedBaselineExtension(singleFile.FileName))
                    return Results.BadRequest(DocumentFileFormats.SupportedExtensionsMessage);
            }
            else
            {
                if (multiFiles.Count > MultiFileDocumentAssembler.MaxFilesPerUpload)
                    return Results.BadRequest($"File count {multiFiles.Count} exceeds maximum {MultiFileDocumentAssembler.MaxFilesPerUpload} files per upload.");

                long totalBytes = 0;
                foreach (var f in multiFiles)
                {
                    if (f.Length == 0)
                        return Results.BadRequest($"Uploaded file '{f.FileName}' must be non-empty.");
                    if (f.Length > MultiFileDocumentAssembler.MaxFileSizeBytes)
                        return Results.BadRequest($"File size {f.Length} bytes for '{f.FileName}' exceeds the 10 MB limit.");
                    if (!IsSupportedBaselineExtension(f.FileName))
                        return Results.BadRequest(DocumentFileFormats.SupportedExtensionsMessage);

                    totalBytes += f.Length;
                    if (totalBytes > MultiFileDocumentAssembler.MaxTotalUploadBytes)
                        return Results.BadRequest($"Total upload size exceeds the {MultiFileDocumentAssembler.MaxTotalUploadBytes / (1024 * 1024)} MB multi-file limit.");
                }
            }

            var title = form["title"].FirstOrDefault()?.Trim();
            if (string.IsNullOrWhiteSpace(title))
                return Results.BadRequest("Missing required form field: title.");
            if (title.Length > 512)
                return Results.BadRequest("Title must not exceed 512 characters.");

            var languageHint = form["languageHint"].FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(languageHint)
                && (languageHint.Length > 32 || !LanguageTagRegex().IsMatch(languageHint)))
            {
                return Results.BadRequest("Invalid languageHint format. Must be a valid BCP-47 language tag.");
            }

            Guid? workspaceId = null;
            var rawWorkspaceId = form["workspaceId"].FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(rawWorkspaceId))
            {
                if (!Guid.TryParse(rawWorkspaceId, out var parsedWsId) || parsedWsId == Guid.Empty)
                    return Results.BadRequest("Invalid workspaceId.");
                workspaceId = parsedWsId;
            }

            Guid? projectId = null;
            var rawProjectId = form["projectId"].FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(rawProjectId))
            {
                if (!Guid.TryParse(rawProjectId, out var parsedProjId) || parsedProjId == Guid.Empty)
                    return Results.BadRequest("Invalid projectId.");
                projectId = parsedProjId;
            }

            List<UploadFileManifestEntry>? manifestEntries = null;
            if (multiFiles.Count > 0)
            {
                var manifestRaw = form["fileManifestJson"].FirstOrDefault();
                if (!DocumentUploadManifestParser.TryParse(manifestRaw, multiFiles.Count, out manifestEntries, out var manifestError))
                {
                    return Results.BadRequest(manifestError);
                }
            }

            IReadOnlyList<IFormFile> formFilesToRead = singleFiles.Count == 1 ? singleFiles : multiFiles;
            var fileInputs = new List<UploadDocumentFileInput>(formFilesToRead.Count);
            try
            {
                foreach (var ff in formFilesToRead)
                {
                    var bytes = await ReadFormFileBytesAsync(ff, ct);
                    fileInputs.Add(new UploadDocumentFileInput(ff.FileName, bytes));
                }
            }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested || ct.IsCancellationRequested)
            {
                uploadLogger.LogInformation(
                    "Document upload aborted cleanly during stream read (phase=stream_read, outcome=client_aborted_pre_commit, userId={UserId}, traceId={TraceId}).",
                    appUser.Id, ctx.TraceIdentifier);
                if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 499;
                return Results.Empty;
            }

            var command = new UploadDocumentCommand(
                Title: title,
                LanguageHint: languageHint,
                IsSingleFileMode: singleFiles.Count == 1,
                Files: fileInputs,
                ManifestEntries: manifestEntries,
                WorkspaceId: workspaceId,
                ProjectId: projectId);

            var result = await uploadService.UploadAsync(
                appUser.Id,
                command,
                ctx.TraceIdentifier,
                () => ctx.RequestAborted.IsCancellationRequested,
                ct);

            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization().RequireRateLimiting("upload");

        app.MapGet("/api/documents", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            DocumentLibraryService library,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out var qErr))
            {
                return qErr!;
            }

            var result = await library.ListDocumentsAsync(user.Id, workspaceId, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/documents/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            DocumentLibraryService library,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await library.GetDocumentDetailAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapDelete("/api/documents/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            DocumentLibraryService library,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await library.DeleteDocumentAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/documents/{id:guid}/files", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            DocumentLibraryService library,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await library.GetDocumentFilesAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/documents/{id:guid}/files/{fileId:guid}/download", async (
            HttpContext ctx,
            Guid id,
            Guid fileId,
            UserManager<ApplicationUser> userManager,
            DocumentLibraryService library,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await library.GetSourceFileDownloadAsync(user.Id, id, fileId, ct);
            if (!result.IsSuccess || result.Value is null)
            {
                return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
            }

            var payload = result.Value;
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers.ContentDisposition = BuildSafeAttachmentHeader(payload.FileName);

            return Results.Stream(
                payload.Content,
                contentType: payload.MimeType,
                fileDownloadName: null,
                enableRangeProcessing: false);
        }).RequireAuthorization();

        app.MapPatch("/api/documents/{id:guid}/files/{fileId:guid}/name", async (
            HttpContext ctx,
            Guid id,
            Guid fileId,
            RenameFileRequest req,
            UserManager<ApplicationUser> userManager,
            DocumentLibraryService library,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await library.RenameFileAsync(user.Id, id, fileId, req.DisplayName, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPatch("/api/documents/{id:guid}/files/names", async (
            HttpContext ctx,
            Guid id,
            BatchRenameFilesRequest req,
            UserManager<ApplicationUser> userManager,
            DocumentLibraryService library,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await library.BatchRenameFilesAsync(user.Id, id, req, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        return app;
    }

    private static string BuildSafeAttachmentHeader(string fileName)
    {
        var asciiBuilder = new StringBuilder(fileName.Length);
        foreach (var ch in fileName)
        {
            if (ch >= 0x20 && ch < 0x7F && ch is not ('"' or '\\' or ';'))
            {
                asciiBuilder.Append(ch);
            }
            else if (ch >= 0x20)
            {
                asciiBuilder.Append('_');
            }
        }

        var asciiFallback = asciiBuilder.ToString().Trim();
        if (string.IsNullOrWhiteSpace(asciiFallback))
        {
            asciiFallback = "download";
        }

        var header = new ContentDispositionHeaderValue("attachment")
        {
            FileName = $"\"{asciiFallback}\"",
            FileNameStar = fileName
        };
        return header.ToString();
    }

    private static async Task<byte[]> ReadFormFileBytesAsync(IFormFile file, CancellationToken ct)
    {
        using var ms = new MemoryStream((int)file.Length);
        await file.CopyToAsync(ms, ct);
        return ms.ToArray();
    }
}
