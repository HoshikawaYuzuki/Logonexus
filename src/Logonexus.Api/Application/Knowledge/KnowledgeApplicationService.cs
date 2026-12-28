using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Jobs;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;
using Logonexus.Module.Ai.Providers;
using Logonexus.Module.Documents.Services;
using Logonexus.Module.Knowledge.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Knowledge;

internal sealed record CreateKnowledgeEntityCommand(
    Guid? DocumentCollectionId,
    Guid? WorkspaceId,
    string CanonicalName,
    string? Category,
    IReadOnlyList<string>? Aliases,
    string? Summary,
    string? Status,
    bool? IsLocked,
    Guid? EvidenceChunkId,
    string? EvidenceQuote);

internal sealed record UpdateKnowledgeEntityCommand(
    int? ExpectedVersion,
    bool HasCanonicalName,
    string? CanonicalName,
    bool HasCategory,
    string? Category,
    bool HasAliases,
    IReadOnlyList<string>? Aliases,
    bool HasSummary,
    string? Summary,
    bool HasStatus,
    string? Status,
    bool HasConflictDetails,
    string? ConflictDetails,
    bool HasIsLocked,
    bool? IsLocked,
    bool HasEvidenceChunkId,
    Guid? EvidenceChunkId,
    bool HasEvidenceQuote,
    string? EvidenceQuote);

internal sealed record CreateKnowledgeFactCommand(
    Guid? DocumentCollectionId,
    Guid? WorkspaceId,
    string FactKey,
    string? FactType,
    string Summary,
    DateTime? SuggestedDueDate,
    string? Status,
    bool? IsLocked,
    Guid? EvidenceChunkId,
    string? EvidenceQuote);

internal sealed record UpdateKnowledgeFactCommand(
    int? ExpectedVersion,
    bool HasFactKey,
    string? FactKey,
    bool HasFactType,
    string? FactType,
    bool HasSummary,
    string? Summary,
    bool HasSuggestedDueDate,
    DateTime? SuggestedDueDate,
    bool HasStatus,
    string? Status,
    bool HasConflictDetails,
    string? ConflictDetails,
    bool HasIsLocked,
    bool? IsLocked,
    bool HasEvidenceChunkId,
    Guid? EvidenceChunkId,
    bool HasEvidenceQuote,
    string? EvidenceQuote);

internal sealed class KnowledgeApplicationService(
    LogonexusDbContext db,
    IAiProviderFactory providerFactory,
    ISystemAiCredentialProvider credentialProvider,
    IAiUsageQuotaService quotaService,
    IKnowledgeExtractor extractor,
    KnowledgePersistenceService persistenceService,
    WorkspaceResourceResolver resolver)
{
    public Task<UseCaseResult<object>> ListEntitiesAsync(
        Guid ownerId,
        Guid documentCollectionId,
        string? category,
        string? status,
        string? search,
        CancellationToken ct)
        => ListEntitiesAsync(ownerId, documentCollectionId, null, category, status, search, ct);

    public async Task<UseCaseResult<object>> ListEntitiesAsync(
        Guid ownerId,
        Guid? documentCollectionId,
        Guid? workspaceId,
        string? category,
        string? status,
        string? search,
        CancellationToken ct)
    {
        var query = db.KnowledgeEntities
            .AsNoTracking();

        if (documentCollectionId.HasValue)
        {
            var doc = await db.DocumentCollections
                .AsNoTracking()
                .Where(d => d.Id == documentCollectionId.Value)
                .Select(d => new { d.Id, d.WorkspaceId })
                .FirstOrDefaultAsync(ct);
            if (doc is null)
            {
                return UseCaseResult<object>.NotFound("Document collection not found.");
            }

            var perm = await resolver.EnsureWorkspacePermissionAsync(
                doc.WorkspaceId, ownerId, requireWrite: false, "Document collection not found.", ct);
            if (!perm.IsSuccess)
            {
                return UseCaseResult<object>.PropagateError(perm);
            }

            query = query.Where(e => e.DocumentCollectionId == documentCollectionId.Value);
        }
        else if (workspaceId.HasValue)
        {
            var perm = await resolver.EnsureWorkspacePermissionAsync(
                workspaceId.Value, ownerId, requireWrite: false, "Workspace not found.", ct);
            if (!perm.IsSuccess)
            {
                return UseCaseResult<object>.PropagateError(perm);
            }

            query = query.Where(e => e.WorkspaceId == workspaceId.Value);
        }
        else
        {
            var accessibleWorkspaceIds = db.AccessibleWorkspaceIds(ownerId);
            query = query.Where(e => accessibleWorkspaceIds.Contains(e.WorkspaceId));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            if (!KnowledgeNormalizer.TryParseCategory(category, out var parsedCategory))
                return UseCaseResult<object>.BadRequest($"Invalid category '{category}'.");
            query = query.Where(e => e.Category == parsedCategory);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!KnowledgeNormalizer.TryParseFactStatus(status, out var parsedStatus))
                return UseCaseResult<object>.BadRequest($"Invalid status '{status}'.");
            query = query.Where(e => e.Status == parsedStatus);
        }

        var items = await query
            .OrderBy(e => e.Category)
            .ThenBy(e => e.EvidenceChunkOrder ?? int.MaxValue)
            .ThenBy(e => e.CanonicalName)
            .ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = KnowledgeNormalizer.NormalizeKey(search);
            items = items.Where(e =>
                    KnowledgeNormalizer.NormalizeKey(e.CanonicalName).Contains(q, StringComparison.Ordinal)
                    || (e.Summary != null && KnowledgeNormalizer.NormalizeKey(e.Summary).Contains(q, StringComparison.Ordinal))
                    || e.Aliases.Any(a => KnowledgeNormalizer.NormalizeKey(a).Contains(q, StringComparison.Ordinal)))
                .ToList();
        }

        return UseCaseResult<object>.Ok(items.Select(ToEntityDto));
    }

    public Task<UseCaseResult<object>> ListFactsAsync(
        Guid ownerId,
        Guid documentCollectionId,
        string? factType,
        string? status,
        CancellationToken ct)
        => ListFactsAsync(ownerId, documentCollectionId, null, factType, status, ct);

    public async Task<UseCaseResult<object>> ListFactsAsync(
        Guid ownerId,
        Guid? documentCollectionId,
        Guid? workspaceId,
        string? factType,
        string? status,
        CancellationToken ct)
    {
        var query = db.KnowledgeFacts
            .AsNoTracking();

        if (documentCollectionId.HasValue)
        {
            var doc = await db.DocumentCollections
                .AsNoTracking()
                .Where(d => d.Id == documentCollectionId.Value)
                .Select(d => new { d.Id, d.WorkspaceId })
                .FirstOrDefaultAsync(ct);
            if (doc is null)
            {
                return UseCaseResult<object>.NotFound("Document collection not found.");
            }

            var perm = await resolver.EnsureWorkspacePermissionAsync(
                doc.WorkspaceId, ownerId, requireWrite: false, "Document collection not found.", ct);
            if (!perm.IsSuccess)
            {
                return UseCaseResult<object>.PropagateError(perm);
            }

            query = query.Where(f => f.DocumentCollectionId == documentCollectionId.Value);
        }
        else if (workspaceId.HasValue)
        {
            var perm = await resolver.EnsureWorkspacePermissionAsync(
                workspaceId.Value, ownerId, requireWrite: false, "Workspace not found.", ct);
            if (!perm.IsSuccess)
            {
                return UseCaseResult<object>.PropagateError(perm);
            }

            query = query.Where(f => f.WorkspaceId == workspaceId.Value);
        }
        else
        {
            var accessibleWorkspaceIds = db.AccessibleWorkspaceIds(ownerId);
            query = query.Where(f => accessibleWorkspaceIds.Contains(f.WorkspaceId));
        }

        if (!string.IsNullOrWhiteSpace(factType))
        {
            if (!KnowledgeNormalizer.TryParseFactType(factType, out var parsedType))
                return UseCaseResult<object>.BadRequest($"Invalid factType '{factType}'.");
            query = query.Where(f => f.FactType == parsedType);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!KnowledgeNormalizer.TryParseFactStatus(status, out var parsedStatus))
                return UseCaseResult<object>.BadRequest($"Invalid status '{status}'.");
            query = query.Where(f => f.Status == parsedStatus);
        }

        var items = await query
            .OrderBy(f => f.EvidenceChunkOrder ?? int.MaxValue)
            .ThenBy(f => f.FactKey)
            .ToListAsync(ct);

        return UseCaseResult<object>.Ok(items.Select(ToFactDto));
    }

    public async Task<UseCaseResult<object>> ExtractForDocumentAsync(
        Guid ownerId,
        Guid documentCollectionId,
        ExtractKnowledgeWindowRequest? req,
        CancellationToken ct)
    {
        var doc = await db.DocumentCollections
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == documentCollectionId, ct);
        if (doc is null)
        {
            return UseCaseResult<object>.NotFound("Document collection not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            doc.WorkspaceId, ownerId, requireWrite: true, "Document collection not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        var cred = credentialProvider.ResolveActiveCredential();
        if (!cred.Succeeded)
        {
            return UseCaseResult<object>.ServiceUnavailable(
                cred.ErrorMessage ?? "AI service is unavailable.",
                cred.ErrorCode ?? "AiProviderUnavailable");
        }

        var chunkQuery = db.DocumentChunks
            .AsNoTracking()
            .Where(c => c.DocumentCollectionId == documentCollectionId);

        if (req?.StartOrder is { } sOrd)
            chunkQuery = chunkQuery.Where(c => c.Order >= sOrd);
        if (req?.EndOrder is { } eOrd)
            chunkQuery = chunkQuery.Where(c => c.Order <= eOrd);
        if (req?.ChunkIds is { Count: > 0 } chunkIds)
            chunkQuery = chunkQuery.Where(c => chunkIds.Contains(c.Id));

        var chunks = await chunkQuery
            .OrderBy(c => c.Order)
            .Take(KnowledgeExtractor.MaxExtractionChunks)
            .Select(c => new SourceChunkInput(c.Id, c.StableId, c.Order, c.Content))
            .ToListAsync(ct);

        if (chunks.Count == 0 || chunks.All(c => string.IsNullOrWhiteSpace(c.Content)))
        {
            return UseCaseResult<object>.BadRequest("No document chunks matched the extraction window.");
        }

        var totalChars = chunks.Sum(c => c.Content?.Length ?? 0);
        if (totalChars > KnowledgeExtractor.MaxExtractionChars)
        {
            return UseCaseResult<object>.BadRequest(
                $"Extraction input ({totalChars:N0} characters) exceeds maximum character limit ({KnowledgeExtractor.MaxExtractionChars:N0} characters).",
                errorCode: "ExtractionWindowTooLarge");
        }

        var quotaCheck = await quotaService.TryReserveForRequestAsync(
            ownerId,
            checkActiveJobCap: false,
            estimatedTokens: 1000,
            workspaceId: doc.WorkspaceId,
            ct);
        if (!quotaCheck.Allowed)
        {
            return QuotaResultMapper.ToFailureResult(quotaCheck);
        }

        var existingEntities = await db.KnowledgeEntities
            .AsNoTracking()
            .Where(e => e.DocumentCollectionId == documentCollectionId)
            .ToListAsync(ct);

        KnowledgeExtractionResult extraction;
        try
        {
            var provider = providerFactory.GetActiveProvider();
            extraction = await extractor.ExtractAsync(provider, cred.Model, chunks, existingEntities, ct);
            await quotaService.RecordUsageAsync(
                new AiUsageRecordRequest(
                    UserId: ownerId,
                    JobId: null,
                    OperationType: "KnowledgeExtract",
                    Provider: cred.Provider,
                    Model: extraction.ModelUsed,
                    PromptTokens: extraction.PromptTokens,
                    CompletionTokens: extraction.CompletionTokens,
                    TotalTokens: extraction.TotalTokens,
                    Success: true,
                    RequestAlreadyReserved: true,
                    WorkspaceId: doc.WorkspaceId),
                ct);
        }
        catch (AiProviderError ex)
        {
            var errorCode = ex.ErrorCode == AiErrorCode.InvalidApiKey ? "AiProviderUnavailable" : ex.ErrorCode.ToString();
            await quotaService.RecordUsageAsync(
                new AiUsageRecordRequest(
                    UserId: ownerId,
                    JobId: null,
                    OperationType: "KnowledgeExtract",
                    Provider: cred.Provider,
                    Model: string.IsNullOrWhiteSpace(ex.ModelUsed) ? cred.Model : ex.ModelUsed,
                    PromptTokens: ex.PromptTokens,
                    CompletionTokens: ex.CompletionTokens,
                    TotalTokens: ex.TotalTokens,
                    Success: false,
                    ErrorCode: errorCode,
                    RequestAlreadyReserved: true,
                    WorkspaceId: doc.WorkspaceId),
                CancellationToken.None);

            if (ex.ErrorCode == AiErrorCode.InvalidApiKey)
            {
                return UseCaseResult<object>.ServiceUnavailable(
                    "Configured server AI provider credential was rejected or is unavailable.",
                    "AiProviderUnavailable");
            }

            if (ex.ErrorCode == AiErrorCode.RateLimited)
            {
                return UseCaseResult<object>.TooManyRequests(
                    "Upstream AI provider rate-limited the request. Please retry later.",
                    "RateLimited");
            }

            return UseCaseResult<object>.BadGateway(new
            {
                error = JobBatchPolicy.SanitizeErrorMessage(ex.Message) ?? "Upstream AI provider call failed.",
                errorCode
            });
        }
        catch (ArgumentException ex)
        {
            await quotaService.RecordUsageAsync(
                new AiUsageRecordRequest(
                    UserId: ownerId,
                    JobId: null,
                    OperationType: "KnowledgeExtract",
                    Provider: cred.Provider,
                    Model: cred.Model,
                    PromptTokens: 0,
                    CompletionTokens: 0,
                    TotalTokens: 0,
                    Success: false,
                    ErrorCode: "ExtractionWindowInvalid",
                    RequestAlreadyReserved: true,
                    WorkspaceId: doc.WorkspaceId),
                CancellationToken.None);
            return UseCaseResult<object>.BadRequest(ex.Message, errorCode: "ExtractionWindowInvalid");
        }
        catch (KnowledgeExtractionException ex)
        {
            await quotaService.RecordUsageAsync(
                new AiUsageRecordRequest(
                    UserId: ownerId,
                    JobId: null,
                    OperationType: "KnowledgeExtract",
                    Provider: cred.Provider,
                    Model: ex.ModelUsed,
                    PromptTokens: ex.PromptTokens,
                    CompletionTokens: ex.CompletionTokens,
                    TotalTokens: ex.TotalTokens,
                    Success: false,
                    ErrorCode: "ExtractionFailed",
                    RequestAlreadyReserved: true,
                    WorkspaceId: doc.WorkspaceId),
                ct);
            return UseCaseResult<object>.BadGateway(new { error = "Knowledge extraction failed.", errorCode = "KnowledgeExtractionFailed" });
        }

        await persistenceService.MergeAndSaveAsync(
            db,
            ownerId,
            doc.WorkspaceId,
            documentCollectionId,
            extraction.Entities,
            extraction.Facts,
            DateTime.UtcNow,
            ct);

        return UseCaseResult<object>.Ok(new
        {
            documentCollectionId,
            extractedEntitiesCount = extraction.Entities.Count,
            extractedFactsCount = extraction.Facts.Count,
            totalTokens = extraction.TotalTokens,
            modelUsed = extraction.ModelUsed
        });
    }

    public async Task<UseCaseResult<object>> CreateEntityAsync(
        Guid ownerId,
        CreateKnowledgeEntityCommand cmd,
        CancellationToken ct)
    {
        if (!KnowledgeNormalizer.TryValidateTerm(cmd.CanonicalName, "canonicalName", out var canonicalName, out var normalizedName, out var nameErr))
            return UseCaseResult<object>.BadRequest(nameErr!);

        var category = KnowledgeEntityCategory.Concept;
        if (!string.IsNullOrWhiteSpace(cmd.Category) && !KnowledgeNormalizer.TryParseCategory(cmd.Category, out category))
            return UseCaseResult<object>.BadRequest($"Invalid category '{cmd.Category}'.");

        var status = FactStatus.Confirmed;
        if (!string.IsNullOrWhiteSpace(cmd.Status) && !KnowledgeNormalizer.TryParseFactStatus(cmd.Status, out status))
            return UseCaseResult<object>.BadRequest($"Invalid status '{cmd.Status}'.");

        if (!KnowledgeNormalizer.TryValidateAliases(canonicalName, cmd.Aliases, out var aliases, out var aliasErr))
            return UseCaseResult<object>.BadRequest(aliasErr!);

        if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.Summary, "summary", KnowledgeNormalizer.MaxSummaryLength, out var summary, out var sumErr))
            return UseCaseResult<object>.BadRequest(sumErr!);

        if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.EvidenceQuote, "evidenceQuote", KnowledgeNormalizer.MaxEvidenceQuoteLength, out var evidenceQuote, out var quoteErr))
            return UseCaseResult<object>.BadRequest(quoteErr!);

        var (scopeOk, scopeErr, workspaceId, docId) = await ResolveKnowledgeScopeAsync(ownerId, cmd.DocumentCollectionId, cmd.WorkspaceId, ct);
        if (!scopeOk) return scopeErr!;

        if (docId.HasValue)
        {
            var duplicate = await db.KnowledgeEntities
                .AsNoTracking()
                .AnyAsync(e => e.DocumentCollectionId == docId.Value && e.NormalizedName == normalizedName, ct);
            if (duplicate)
            {
                return UseCaseResult<object>.Conflict("An entity with this canonical name already exists in the document collection.", "DuplicateEntity");
            }
        }

        var (chunkOk, chunkErr, chunkStableId, chunkOrder) = await ResolveEvidenceChunkAsync(docId, cmd.EvidenceChunkId, ct);
        if (!chunkOk) return chunkErr!;

        var now = DateTime.UtcNow;
        var entity = new KnowledgeEntity
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            OwnerId = ownerId,
            DocumentCollectionId = docId,
            CanonicalName = canonicalName,
            NormalizedName = normalizedName,
            Category = category,
            Aliases = aliases,
            Summary = summary,
            Origin = KnowledgeOrigin.Manual,
            Status = status,
            IsLocked = cmd.IsLocked ?? false,
            EvidenceChunkId = cmd.EvidenceChunkId,
            EvidenceChunkStableId = chunkStableId,
            EvidenceChunkOrder = chunkOrder,
            EvidenceQuote = evidenceQuote,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.KnowledgeEntities.Add(entity);
        await db.SaveChangesAsync(ct);
        return UseCaseResult<object>.Created($"/api/knowledge/entities/{entity.Id}", ToEntityDto(entity));
    }

    public async Task<UseCaseResult<object>> UpdateEntityAsync(
        Guid ownerId,
        Guid entityId,
        UpdateKnowledgeEntityCommand cmd,
        CancellationToken ct)
    {
        if (cmd.ExpectedVersion is not > 0)
            return UseCaseResult<object>.BadRequest("expectedVersion is required and must be positive.");

        var entity = await db.KnowledgeEntities
            .FirstOrDefaultAsync(e => e.Id == entityId, ct);
        if (entity is null)
            return UseCaseResult<object>.NotFound("Knowledge entity not found.");

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            entity.WorkspaceId, ownerId, requireWrite: true, "Knowledge entity not found.", ct);
        if (!perm.IsSuccess)
            return UseCaseResult<object>.PropagateError(perm);

        if (entity.Version != cmd.ExpectedVersion.Value)
        {
            return UseCaseResult<object>.Conflict(new
            {
                error = "The knowledge entity was modified by another request. Reload and retry.",
                errorCode = "ConcurrencyConflict",
                currentVersion = entity.Version
            });
        }

        if (cmd.HasCanonicalName)
        {
            if (!KnowledgeNormalizer.TryValidateTerm(cmd.CanonicalName, "canonicalName", out var canonicalName, out var normalizedName, out var nameErr))
                return UseCaseResult<object>.BadRequest(nameErr!);

            if (entity.DocumentCollectionId.HasValue
                && !string.Equals(entity.NormalizedName, normalizedName, StringComparison.Ordinal))
            {
                var duplicate = await db.KnowledgeEntities
                    .AsNoTracking()
                    .AnyAsync(e => e.Id != entity.Id
                        && e.DocumentCollectionId == entity.DocumentCollectionId.Value
                        && e.NormalizedName == normalizedName, ct);
                if (duplicate)
                {
                    return UseCaseResult<object>.Conflict("Another entity with this canonical name already exists in the document collection.", "DuplicateEntity");
                }
            }

            entity.CanonicalName = canonicalName;
            entity.NormalizedName = normalizedName;
        }

        if (cmd.HasCategory)
        {
            if (!KnowledgeNormalizer.TryParseCategory(cmd.Category, out var category))
                return UseCaseResult<object>.BadRequest($"Invalid category '{cmd.Category}'.");
            entity.Category = category;
        }

        if (cmd.HasAliases)
        {
            if (!KnowledgeNormalizer.TryValidateAliases(entity.CanonicalName, cmd.Aliases, out var aliases, out var aliasErr))
                return UseCaseResult<object>.BadRequest(aliasErr!);
            entity.Aliases = aliases;
        }

        if (cmd.HasSummary)
        {
            if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.Summary, "summary", KnowledgeNormalizer.MaxSummaryLength, out var summary, out var sumErr))
                return UseCaseResult<object>.BadRequest(sumErr!);
            entity.Summary = summary;
        }

        if (cmd.HasEvidenceQuote)
        {
            if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.EvidenceQuote, "evidenceQuote", KnowledgeNormalizer.MaxEvidenceQuoteLength, out var quote, out var quoteErr))
                return UseCaseResult<object>.BadRequest(quoteErr!);
            entity.EvidenceQuote = quote;
        }

        if (cmd.HasEvidenceChunkId)
        {
            var (chunkOk, chunkErr, chunkStableId, chunkOrder) = await ResolveEvidenceChunkAsync(entity.DocumentCollectionId, cmd.EvidenceChunkId, ct);
            if (!chunkOk) return chunkErr!;
            entity.EvidenceChunkId = cmd.EvidenceChunkId;
            entity.EvidenceChunkStableId = chunkStableId;
            entity.EvidenceChunkOrder = chunkOrder;
        }

        if (cmd.HasStatus)
        {
            if (!KnowledgeNormalizer.TryParseFactStatus(cmd.Status, out var status))
                return UseCaseResult<object>.BadRequest($"Invalid status '{cmd.Status}'.");
            entity.Status = status;
            if (status != FactStatus.Conflicted && !cmd.HasConflictDetails)
            {
                entity.ConflictDetails = null;
            }
        }

        if (cmd.HasConflictDetails)
        {
            if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.ConflictDetails, "conflictDetails", KnowledgeNormalizer.MaxSummaryLength, out var details, out var detErr))
                return UseCaseResult<object>.BadRequest(detErr!);
            entity.ConflictDetails = details;
        }

        if (cmd.HasIsLocked && cmd.IsLocked.HasValue)
        {
            entity.IsLocked = cmd.IsLocked.Value;
        }

        entity.Version++;
        entity.UpdatedAt = DateTime.UtcNow;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return UseCaseResult<object>.Conflict(new
            {
                error = "The knowledge entity was modified concurrently. Reload and retry.",
                errorCode = "ConcurrencyConflict"
            });
        }

        return UseCaseResult<object>.Ok(ToEntityDto(entity));
    }

    public async Task<UseCaseResult<object>> DeleteEntityAsync(
        Guid ownerId,
        Guid entityId,
        CancellationToken ct)
    {
        var entity = await db.KnowledgeEntities
            .FirstOrDefaultAsync(e => e.Id == entityId, ct);
        if (entity is null)
            return UseCaseResult<object>.NotFound("Knowledge entity not found.");

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            entity.WorkspaceId, ownerId, requireWrite: true, "Knowledge entity not found.", ct);
        if (!perm.IsSuccess)
            return UseCaseResult<object>.PropagateError(perm);

        db.KnowledgeEntities.Remove(entity);
        await db.SaveChangesAsync(ct);
        return UseCaseResult<object>.Ok(new { id = entityId, deleted = true });
    }

    public async Task<UseCaseResult<object>> CreateFactAsync(
        Guid ownerId,
        CreateKnowledgeFactCommand cmd,
        CancellationToken ct)
    {
        if (!KnowledgeNormalizer.TryValidateTerm(cmd.FactKey, "factKey", out var factKey, out var normalizedKey, out var keyErr))
            return UseCaseResult<object>.BadRequest(keyErr!);

        var factType = KnowledgeFactType.Other;
        if (!string.IsNullOrWhiteSpace(cmd.FactType) && !KnowledgeNormalizer.TryParseFactType(cmd.FactType, out factType))
            return UseCaseResult<object>.BadRequest($"Invalid factType '{cmd.FactType}'.");

        if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.Summary, "summary", KnowledgeNormalizer.MaxSummaryLength, out var summary, out var sumErr)
            || string.IsNullOrWhiteSpace(summary))
        {
            return UseCaseResult<object>.BadRequest(sumErr ?? "summary is required.");
        }

        var status = FactStatus.Confirmed;
        if (!string.IsNullOrWhiteSpace(cmd.Status) && !KnowledgeNormalizer.TryParseFactStatus(cmd.Status, out status))
            return UseCaseResult<object>.BadRequest($"Invalid status '{cmd.Status}'.");

        if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.EvidenceQuote, "evidenceQuote", KnowledgeNormalizer.MaxEvidenceQuoteLength, out var evidenceQuote, out var quoteErr))
            return UseCaseResult<object>.BadRequest(quoteErr!);

        var (scopeOk, scopeErr, workspaceId, docId) = await ResolveKnowledgeScopeAsync(ownerId, cmd.DocumentCollectionId, cmd.WorkspaceId, ct);
        if (!scopeOk) return scopeErr!;

        if (docId.HasValue)
        {
            var duplicate = await db.KnowledgeFacts
                .AsNoTracking()
                .AnyAsync(f => f.DocumentCollectionId == docId.Value && f.NormalizedFactKey == normalizedKey, ct);
            if (duplicate)
            {
                return UseCaseResult<object>.Conflict("A fact with this key already exists in the document collection.", "DuplicateFact");
            }
        }

        var (chunkOk, chunkErr, chunkStableId, chunkOrder) = await ResolveEvidenceChunkAsync(docId, cmd.EvidenceChunkId, ct);
        if (!chunkOk) return chunkErr!;

        var dueDateUtc = cmd.SuggestedDueDate.HasValue
            ? DateTime.SpecifyKind(cmd.SuggestedDueDate.Value, DateTimeKind.Utc)
            : (DateTime?)null;

        var now = DateTime.UtcNow;
        var fact = new KnowledgeFact
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            OwnerId = ownerId,
            DocumentCollectionId = docId,
            FactKey = factKey,
            NormalizedFactKey = normalizedKey,
            FactType = factType,
            Summary = summary,
            SuggestedDueDate = dueDateUtc,
            Origin = KnowledgeOrigin.Manual,
            Status = status,
            IsLocked = cmd.IsLocked ?? false,
            EvidenceChunkId = cmd.EvidenceChunkId,
            EvidenceChunkStableId = chunkStableId,
            EvidenceChunkOrder = chunkOrder,
            EvidenceQuote = evidenceQuote,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.KnowledgeFacts.Add(fact);
        await db.SaveChangesAsync(ct);
        return UseCaseResult<object>.Created($"/api/knowledge/facts/{fact.Id}", ToFactDto(fact));
    }

    public async Task<UseCaseResult<object>> UpdateFactAsync(
        Guid ownerId,
        Guid factId,
        UpdateKnowledgeFactCommand cmd,
        CancellationToken ct)
    {
        if (cmd.ExpectedVersion is not > 0)
            return UseCaseResult<object>.BadRequest("expectedVersion is required and must be positive.");

        var fact = await db.KnowledgeFacts
            .FirstOrDefaultAsync(f => f.Id == factId, ct);
        if (fact is null)
            return UseCaseResult<object>.NotFound("Knowledge fact not found.");

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            fact.WorkspaceId, ownerId, requireWrite: true, "Knowledge fact not found.", ct);
        if (!perm.IsSuccess)
            return UseCaseResult<object>.PropagateError(perm);

        if (fact.Version != cmd.ExpectedVersion.Value)
        {
            return UseCaseResult<object>.Conflict(new
            {
                error = "The knowledge fact was modified by another request. Reload and retry.",
                errorCode = "ConcurrencyConflict",
                currentVersion = fact.Version
            });
        }

        if (cmd.HasFactKey)
        {
            if (!KnowledgeNormalizer.TryValidateTerm(cmd.FactKey, "factKey", out var factKey, out var normalizedKey, out var keyErr))
                return UseCaseResult<object>.BadRequest(keyErr!);

            if (fact.DocumentCollectionId.HasValue
                && !string.Equals(fact.NormalizedFactKey, normalizedKey, StringComparison.Ordinal))
            {
                var duplicate = await db.KnowledgeFacts
                    .AsNoTracking()
                    .AnyAsync(f => f.Id != fact.Id
                        && f.DocumentCollectionId == fact.DocumentCollectionId.Value
                        && f.NormalizedFactKey == normalizedKey, ct);
                if (duplicate)
                {
                    return UseCaseResult<object>.Conflict("Another fact with this key already exists in the document collection.", "DuplicateFact");
                }
            }

            fact.FactKey = factKey;
            fact.NormalizedFactKey = normalizedKey;
        }

        if (cmd.HasFactType)
        {
            if (!KnowledgeNormalizer.TryParseFactType(cmd.FactType, out var factType))
                return UseCaseResult<object>.BadRequest($"Invalid factType '{cmd.FactType}'.");
            fact.FactType = factType;
        }

        if (cmd.HasSummary)
        {
            if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.Summary, "summary", KnowledgeNormalizer.MaxSummaryLength, out var summary, out var sumErr)
                || string.IsNullOrWhiteSpace(summary))
            {
                return UseCaseResult<object>.BadRequest(sumErr ?? "summary cannot be empty.");
            }
            fact.Summary = summary;
        }

        if (cmd.HasSuggestedDueDate)
        {
            fact.SuggestedDueDate = cmd.SuggestedDueDate.HasValue
                ? DateTime.SpecifyKind(cmd.SuggestedDueDate.Value, DateTimeKind.Utc)
                : null;
        }

        if (cmd.HasEvidenceQuote)
        {
            if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.EvidenceQuote, "evidenceQuote", KnowledgeNormalizer.MaxEvidenceQuoteLength, out var quote, out var quoteErr))
                return UseCaseResult<object>.BadRequest(quoteErr!);
            fact.EvidenceQuote = quote;
        }

        if (cmd.HasEvidenceChunkId)
        {
            var (chunkOk, chunkErr, chunkStableId, chunkOrder) = await ResolveEvidenceChunkAsync(fact.DocumentCollectionId, cmd.EvidenceChunkId, ct);
            if (!chunkOk) return chunkErr!;
            fact.EvidenceChunkId = cmd.EvidenceChunkId;
            fact.EvidenceChunkStableId = chunkStableId;
            fact.EvidenceChunkOrder = chunkOrder;
        }

        if (cmd.HasStatus)
        {
            if (!KnowledgeNormalizer.TryParseFactStatus(cmd.Status, out var status))
                return UseCaseResult<object>.BadRequest($"Invalid status '{cmd.Status}'.");
            fact.Status = status;
            if (status != FactStatus.Conflicted && !cmd.HasConflictDetails)
            {
                fact.ConflictDetails = null;
            }
        }

        if (cmd.HasConflictDetails)
        {
            if (!KnowledgeNormalizer.TryValidateOptionalText(cmd.ConflictDetails, "conflictDetails", KnowledgeNormalizer.MaxSummaryLength, out var details, out var detErr))
                return UseCaseResult<object>.BadRequest(detErr!);
            fact.ConflictDetails = details;
        }

        if (cmd.HasIsLocked && cmd.IsLocked.HasValue)
        {
            fact.IsLocked = cmd.IsLocked.Value;
        }

        fact.Version++;
        fact.UpdatedAt = DateTime.UtcNow;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return UseCaseResult<object>.Conflict(new
            {
                error = "The knowledge fact was modified concurrently. Reload and retry.",
                errorCode = "ConcurrencyConflict"
            });
        }

        return UseCaseResult<object>.Ok(ToFactDto(fact));
    }

    public async Task<UseCaseResult<object>> DeleteFactAsync(
        Guid ownerId,
        Guid factId,
        CancellationToken ct)
    {
        var fact = await db.KnowledgeFacts
            .FirstOrDefaultAsync(f => f.Id == factId, ct);
        if (fact is null)
            return UseCaseResult<object>.NotFound("Knowledge fact not found.");

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            fact.WorkspaceId, ownerId, requireWrite: true, "Knowledge fact not found.", ct);
        if (!perm.IsSuccess)
            return UseCaseResult<object>.PropagateError(perm);

        db.KnowledgeFacts.Remove(fact);
        await db.SaveChangesAsync(ct);
        return UseCaseResult<object>.Ok(new { id = factId, deleted = true });
    }

    private async Task<(bool Ok, UseCaseResult<object>? Error, Guid WorkspaceId, Guid? DocumentCollectionId)> ResolveKnowledgeScopeAsync(
        Guid ownerId,
        Guid? documentCollectionId,
        Guid? workspaceId,
        CancellationToken ct)
    {
        if (documentCollectionId.HasValue)
        {
            var doc = await db.DocumentCollections
                .AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == documentCollectionId.Value, ct);
            if (doc is null)
            {
                return (false, UseCaseResult<object>.NotFound("Document collection not found."), Guid.Empty, null);
            }

            var perm = await resolver.EnsureWorkspacePermissionAsync(
                doc.WorkspaceId, ownerId, requireWrite: true, "Document collection not found.", ct);
            if (!perm.IsSuccess)
            {
                return (false, UseCaseResult<object>.PropagateError(perm), Guid.Empty, null);
            }

            return (true, null, doc.WorkspaceId, doc.Id);
        }

        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, workspaceId, ownerDisplayName: null, requireWrite: true, ct);
        if (!wsResult.IsSuccess)
        {
            return (false, UseCaseResult<object>.PropagateError(wsResult), Guid.Empty, null);
        }

        return (true, null, wsResult.Value.WorkspaceId, null);
    }

    private async Task<(bool Ok, UseCaseResult<object>? Error, string? StableId, int? Order)> ResolveEvidenceChunkAsync(
        Guid? documentCollectionId,
        Guid? evidenceChunkId,
        CancellationToken ct)
    {
        if (!evidenceChunkId.HasValue)
        {
            return (true, null, null, null);
        }

        if (!documentCollectionId.HasValue)
        {
            return (false, UseCaseResult<object>.BadRequest("evidenceChunkId requires a documentCollectionId."), null, null);
        }

        var chunk = await db.DocumentChunks
            .AsNoTracking()
            .Where(c => c.Id == evidenceChunkId.Value && c.DocumentCollectionId == documentCollectionId.Value)
            .Select(c => new { c.StableId, c.Order })
            .FirstOrDefaultAsync(ct);

        if (chunk is null)
        {
            return (false, UseCaseResult<object>.BadRequest("Specified evidenceChunkId does not belong to this document collection."), null, null);
        }

        return (true, null, chunk.StableId, chunk.Order);
    }

    private static object ToEntityDto(KnowledgeEntity e) => new
    {
        id = e.Id,
        workspaceId = e.WorkspaceId,
        documentCollectionId = e.DocumentCollectionId,
        canonicalName = e.CanonicalName,
        category = e.Category.ToString(),
        aliases = e.Aliases,
        summary = e.Summary,
        origin = e.Origin.ToString(),
        status = e.Status.ToString(),
        conflictDetails = e.ConflictDetails,
        isLocked = e.IsLocked,
        evidenceChunkId = e.EvidenceChunkId,
        evidenceChunkStableId = e.EvidenceChunkStableId,
        evidenceChunkOrder = e.EvidenceChunkOrder,
        evidenceQuote = e.EvidenceQuote,
        version = e.Version,
        createdAt = e.CreatedAt,
        updatedAt = e.UpdatedAt
    };

    private static object ToFactDto(KnowledgeFact f) => new
    {
        id = f.Id,
        workspaceId = f.WorkspaceId,
        documentCollectionId = f.DocumentCollectionId,
        factKey = f.FactKey,
        factType = f.FactType.ToString(),
        summary = f.Summary,
        suggestedDueDate = f.SuggestedDueDate,
        convertedTaskItemId = f.ConvertedTaskItemId,
        origin = f.Origin.ToString(),
        status = f.Status.ToString(),
        conflictDetails = f.ConflictDetails,
        isLocked = f.IsLocked,
        evidenceChunkId = f.EvidenceChunkId,
        evidenceChunkStableId = f.EvidenceChunkStableId,
        evidenceChunkOrder = f.EvidenceChunkOrder,
        evidenceQuote = f.EvidenceQuote,
        version = f.Version,
        createdAt = f.CreatedAt,
        updatedAt = f.UpdatedAt
    };
}
