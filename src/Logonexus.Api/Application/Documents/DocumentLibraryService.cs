using System.Text;
using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Api.Endpoints;
using Logonexus.Core.Interfaces;
using Logonexus.Module.Documents.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Documents;

internal sealed record SourceFileDownloadPayload(Stream Content, string MimeType, string FileName);

/// <summary>
/// Application queries and metadata updates for workspace-scoped document collections and source files.
/// </summary>
internal sealed class DocumentLibraryService(
    LogonexusDbContext db,
    IFileStorageService fileStorage,
    WorkspaceResourceResolver resolver)
{
    public async Task<UseCaseResult<IReadOnlyList<object>>> ListDocumentsAsync(
        Guid ownerId,
        Guid? workspaceId,
        CancellationToken ct)
    {
        IQueryable<Core.Models.DocumentCollection> query = db.DocumentCollections.AsNoTracking();

        if (workspaceId.HasValue)
        {
            var perm = await resolver.EnsureWorkspacePermissionAsync(
                workspaceId.Value, ownerId, requireWrite: false, "Workspace not found.", ct);
            if (!perm.IsSuccess)
            {
                return UseCaseResult<IReadOnlyList<object>>.PropagateError(perm);
            }

            query = query.Where(d => d.WorkspaceId == workspaceId.Value);
        }
        else
        {
            var accessibleWorkspaceIds = db.AccessibleWorkspaceIds(ownerId);
            query = query.Where(d => accessibleWorkspaceIds.Contains(d.WorkspaceId));
        }

        var docs = await query
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => (object)new
            {
                id = d.Id,
                workspaceId = d.WorkspaceId,
                projectId = d.ProjectId,
                title = d.Title,
                chunkCount = d.Chunks.Count,
                createdAt = d.CreatedAt,
                updatedAt = d.UpdatedAt,
                sourceCount = d.SourceCount,
                isSourceLocked = d.IsSourceLocked,
                isSourceMappingComplete = d.IsSourceMappingComplete,
                processingStatus = d.ProcessingStatus.ToString()
            })
            .ToListAsync(ct);

        return UseCaseResult<IReadOnlyList<object>>.Ok(docs);
    }

    public async Task<UseCaseResult<object>> GetDocumentDetailAsync(Guid ownerId, Guid documentCollectionId, CancellationToken ct)
    {
        var doc = await db.DocumentCollections
            .AsNoTracking()
            .Where(d => d.Id == documentCollectionId)
            .Select(d => new
            {
                d.Id,
                d.WorkspaceId,
                d.ProjectId,
                d.Title,
                d.CreatedAt,
                d.UpdatedAt,
                d.SourceCount,
                d.IsSourceLocked,
                d.IsSourceMappingComplete,
                d.ProcessingStatus
            })
            .FirstOrDefaultAsync(ct);

        if (doc is null)
            return UseCaseResult<object>.NotFound("Document collection not found.");

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            doc.WorkspaceId, ownerId, requireWrite: false, "Document collection not found.", ct);
        if (!perm.IsSuccess)
            return UseCaseResult<object>.PropagateError(perm);

        var files = await db.SourceFiles
            .AsNoTracking()
            .Where(f => f.DocumentCollectionId == documentCollectionId)
            .OrderBy(f => f.SortOrder)
            .Select(EndpointBoundaryHelpers.ProjectSourceFileDto)
            .ToListAsync(ct);

        var chunks = await db.DocumentChunks
            .AsNoTracking()
            .Where(c => c.DocumentCollectionId == documentCollectionId)
            .OrderBy(c => c.Order)
            .Select(c => new { c.Id, c.Order, c.StableId, c.Content })
            .ToListAsync(ct);

        var spans = await db.SegmentSourceSpans
            .AsNoTracking()
            .Where(sp => sp.DocumentCollectionId == documentCollectionId)
            .OrderBy(sp => sp.ChunkId)
            .ThenBy(sp => sp.SpanOrder)
            .Select(sp => new
            {
                sp.ChunkId,
                sp.SourceFileId,
                sp.SpanOrder,
                sp.ChunkStartOffset,
                sp.ChunkLength,
                sp.FileStartOffset,
                sp.FileLength
            })
            .ToListAsync(ct);

        var spansByChunk = spans
            .GroupBy(sp => sp.ChunkId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<ChunkSpanDto>)g.OrderBy(x => x.SpanOrder).Select(x => new ChunkSpanDto(
                    SourceFileId: x.SourceFileId,
                    SpanOrder: x.SpanOrder,
                    ChunkStartOffset: x.ChunkStartOffset,
                    ChunkLength: x.ChunkLength,
                    FileStartOffset: x.FileStartOffset,
                    FileLength: x.FileLength)).ToList());

        return UseCaseResult<object>.Ok(new
        {
            id = doc.Id,
            workspaceId = doc.WorkspaceId,
            projectId = doc.ProjectId,
            title = doc.Title,
            createdAt = doc.CreatedAt,
            updatedAt = doc.UpdatedAt,
            sourceCount = doc.SourceCount,
            isSourceLocked = doc.IsSourceLocked,
            isSourceMappingComplete = doc.IsSourceMappingComplete,
            processingStatus = doc.ProcessingStatus.ToString(),
            files,
            chunks = chunks.Select(c => new
            {
                id = c.Id,
                order = c.Order,
                stableId = c.StableId,
                content = c.Content,
                spans = spansByChunk.TryGetValue(c.Id, out var chunkSpans)
                    ? chunkSpans
                    : Array.Empty<ChunkSpanDto>()
            }).ToList()
        });
    }

    public async Task<UseCaseResult<object>> DeleteDocumentAsync(Guid ownerId, Guid documentCollectionId, CancellationToken ct)
    {
        var doc = await db.DocumentCollections
            .FirstOrDefaultAsync(d => d.Id == documentCollectionId, ct);
        if (doc is null)
            return UseCaseResult<object>.NotFound("Document collection not found.");

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            doc.WorkspaceId, ownerId, requireWrite: true, "Document collection not found.", ct);
        if (!perm.IsSuccess)
            return UseCaseResult<object>.PropagateError(perm);

        var storageKeys = await db.SourceFiles
            .AsNoTracking()
            .Where(f => f.DocumentCollectionId == documentCollectionId && f.StorageKey != null)
            .Select(f => f.StorageKey!)
            .ToListAsync(ct);

        db.DocumentCollections.Remove(doc);
        await db.SaveChangesAsync(ct);

        foreach (var key in storageKeys)
        {
            try
            {
                await fileStorage.DeleteAsync(key, CancellationToken.None);
            }
            catch
            {
                // Best-effort storage cleanup after DB cascade removal
            }
        }

        return UseCaseResult<object>.Ok(new { id = documentCollectionId, deleted = true });
    }

    public async Task<UseCaseResult<SourceFileDownloadPayload>> GetSourceFileDownloadAsync(
        Guid ownerId,
        Guid documentCollectionId,
        Guid fileId,
        CancellationToken ct)
    {
        var docWorkspaceId = await db.DocumentCollections
            .AsNoTracking()
            .Where(d => d.Id == documentCollectionId)
            .Select(d => (Guid?)d.WorkspaceId)
            .FirstOrDefaultAsync(ct);

        var file = await db.SourceFiles
            .AsNoTracking()
            .Where(f => f.Id == fileId && f.DocumentCollectionId == documentCollectionId)
            .Select(f => new
            {
                f.DisplayName,
                f.OriginalFileName,
                f.MimeType,
                f.StorageKey,
                f.NormalizedContent
            })
            .FirstOrDefaultAsync(ct);

        if (file is null || !docWorkspaceId.HasValue)
        {
            return UseCaseResult<SourceFileDownloadPayload>.NotFound("Source file not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            docWorkspaceId.Value, ownerId, requireWrite: false, "Source file not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<SourceFileDownloadPayload>.PropagateError(perm);
        }

        var downloadName = ResolveSafeDownloadFileName(file.DisplayName, file.OriginalFileName);
        var mimeType = string.IsNullOrWhiteSpace(file.MimeType) ? "application/octet-stream" : file.MimeType;

        if (!string.IsNullOrWhiteSpace(file.StorageKey))
        {
            var stream = await fileStorage.OpenReadAsync(file.StorageKey, ct);
            if (stream is null)
            {
                return UseCaseResult<SourceFileDownloadPayload>.NotFound("Stored source binary file was not found.");
            }

            return UseCaseResult<SourceFileDownloadPayload>.Ok(new SourceFileDownloadPayload(stream, mimeType, downloadName));
        }

        if (!string.IsNullOrEmpty(file.NormalizedContent))
        {
            var utf8Stream = new MemoryStream(Encoding.UTF8.GetBytes(file.NormalizedContent), writable: false);
            return UseCaseResult<SourceFileDownloadPayload>.Ok(new SourceFileDownloadPayload(utf8Stream, mimeType, downloadName));
        }

        return UseCaseResult<SourceFileDownloadPayload>.NotFound("No downloadable content is available for this source file.");
    }

    private static string ResolveSafeDownloadFileName(string? displayName, string? originalFileName)
    {
        var orig = string.IsNullOrWhiteSpace(originalFileName) ? "document.bin" : Path.GetFileName(originalFileName.Trim());
        var disp = string.IsNullOrWhiteSpace(displayName) ? orig : Path.GetFileName(displayName.Trim());
        if (string.IsNullOrWhiteSpace(disp))
        {
            return orig;
        }

        var origExt = Path.GetExtension(orig);
        if (!string.IsNullOrEmpty(origExt) && string.IsNullOrEmpty(Path.GetExtension(disp)))
        {
            return $"{disp}{origExt}";
        }

        return disp;
    }

    public async Task<UseCaseResult<object>> GetDocumentFilesAsync(Guid ownerId, Guid documentCollectionId, CancellationToken ct)
    {
        var doc = await db.DocumentCollections
            .AsNoTracking()
            .Where(d => d.Id == documentCollectionId)
            .Select(d => new
            {
                d.Id,
                d.WorkspaceId,
                d.SourceCount,
                d.IsSourceLocked,
                d.IsSourceMappingComplete
            })
            .FirstOrDefaultAsync(ct);

        if (doc is null)
            return UseCaseResult<object>.NotFound("Document collection not found.");

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            doc.WorkspaceId, ownerId, requireWrite: false, "Document collection not found.", ct);
        if (!perm.IsSuccess)
            return UseCaseResult<object>.PropagateError(perm);

        var files = await db.SourceFiles
            .AsNoTracking()
            .Where(f => f.DocumentCollectionId == documentCollectionId)
            .OrderBy(f => f.SortOrder)
            .Select(EndpointBoundaryHelpers.ProjectSourceFileDto)
            .ToListAsync(ct);

        return UseCaseResult<object>.Ok(new
        {
            documentCollectionId = doc.Id,
            sourceCount = doc.SourceCount,
            isSourceLocked = doc.IsSourceLocked,
            isSourceMappingComplete = doc.IsSourceMappingComplete,
            files
        });
    }

    public async Task<UseCaseResult<object>> RenameFileAsync(
        Guid ownerId,
        Guid documentCollectionId,
        Guid fileId,
        string displayName,
        CancellationToken ct)
    {
        string validatedName;
        try
        {
            validatedName = MultiFileDocumentAssembler.ValidateDisplayName(displayName);
        }
        catch (ArgumentException ex)
        {
            return UseCaseResult<object>.BadRequest(ex.Message);
        }

        var docWorkspaceId = await db.DocumentCollections
            .AsNoTracking()
            .Where(d => d.Id == documentCollectionId)
            .Select(d => (Guid?)d.WorkspaceId)
            .FirstOrDefaultAsync(ct);

        var file = await db.SourceFiles
            .FirstOrDefaultAsync(f => f.Id == fileId && f.DocumentCollectionId == documentCollectionId, ct);

        if (file is null || !docWorkspaceId.HasValue)
            return UseCaseResult<object>.NotFound("Source file not found.");

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            docWorkspaceId.Value, ownerId, requireWrite: true, "Source file not found.", ct);
        if (!perm.IsSuccess)
            return UseCaseResult<object>.PropagateError(perm);

        file.DisplayName = validatedName;
        file.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return UseCaseResult<object>.Ok(EndpointBoundaryHelpers.ToSourceFileDto(file));
    }

    public async Task<UseCaseResult<object>> BatchRenameFilesAsync(
        Guid ownerId,
        Guid documentCollectionId,
        BatchRenameFilesRequest req,
        CancellationToken ct)
    {
        if (req.Items is null || req.Items.Count == 0)
            return UseCaseResult<object>.BadRequest("At least one file rename item is required.");

        if (req.Items.Count > MultiFileDocumentAssembler.MaxFilesPerUpload)
            return UseCaseResult<object>.BadRequest($"Batch rename supports at most {MultiFileDocumentAssembler.MaxFilesPerUpload} files per request.");

        var validatedMap = new Dictionary<Guid, string>(req.Items.Count);
        foreach (var item in req.Items)
        {
            if (item.FileId == Guid.Empty)
                return UseCaseResult<object>.BadRequest("Each rename item requires a valid fileId.");

            if (validatedMap.ContainsKey(item.FileId))
                return UseCaseResult<object>.BadRequest("Duplicate fileId entries are not allowed in batch rename.");

            try
            {
                validatedMap[item.FileId] = MultiFileDocumentAssembler.ValidateDisplayName(item.DisplayName);
            }
            catch (ArgumentException ex)
            {
                return UseCaseResult<object>.BadRequest(ex.Message);
            }
        }

        var doc = await db.DocumentCollections
            .AsNoTracking()
            .Where(d => d.Id == documentCollectionId)
            .Select(d => new { d.Id, d.WorkspaceId })
            .FirstOrDefaultAsync(ct);
        if (doc is null)
            return UseCaseResult<object>.NotFound("Document collection not found.");

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            doc.WorkspaceId, ownerId, requireWrite: true, "Document collection not found.", ct);
        if (!perm.IsSuccess)
            return UseCaseResult<object>.PropagateError(perm);

        var requestedIds = validatedMap.Keys.ToList();
        var targetFiles = await db.SourceFiles
            .Where(f => f.DocumentCollectionId == documentCollectionId && requestedIds.Contains(f.Id))
            .ToListAsync(ct);

        if (targetFiles.Count != requestedIds.Count)
            return UseCaseResult<object>.NotFound("One or more target source files were not found for this document collection.");

        await using var tx = await DatabaseTransactionHelper.BeginTransactionIfRelationalAsync(db, ct);

        var now = DateTime.UtcNow;
        foreach (var file in targetFiles)
        {
            file.DisplayName = validatedMap[file.Id];
            file.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);
        if (tx != null)
        {
            await tx.CommitAsync(ct);
        }

        var orderedAllFiles = await db.SourceFiles
            .AsNoTracking()
            .Where(f => f.DocumentCollectionId == documentCollectionId)
            .OrderBy(f => f.SortOrder)
            .Select(EndpointBoundaryHelpers.ProjectSourceFileDto)
            .ToListAsync(ct);

        return UseCaseResult<object>.Ok(new { documentCollectionId, files = orderedAllFiles });
    }
}
