using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;
using Logonexus.Module.Ai.Services;
using Logonexus.Module.Documents.Search;
using Logonexus.Module.Workspace.Services;
using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;

namespace Logonexus.Api.Application.Assistant;

internal sealed record RagRetrievalResult(
    IReadOnlyList<QaContextSource> ContextSources,
    int EmbeddingTokens,
    bool UsedEmbedding);

/// <summary>
/// Permission-aware Hybrid Search (PostgreSQL 19 tsvector GIN + SQL-prefiltered vector cosine)
/// and grounded RAG context retriever (ADR-009).
/// Every query applies OwnerId and WorkspaceId filtering in SQL BEFORE ranking.
/// </summary>
internal sealed class WorkspaceSearchService(
    LogonexusDbContext db,
    WorkspaceResourceResolver resolver,
    ISystemAiCredentialProvider credentialProvider,
    IEmbeddingProviderFactory embeddingProviderFactory,
    IAiUsageQuotaService quotaService)
{
    public const int MaxSearchQueryLength = 200;
    public const int MaxSearchLimit = 50;
    public const int MaxRagContextCount = 8;
    public const int MaxRagContextChars = 12_000;

    private sealed record NoteCandidate(
        Guid Id,
        Guid WorkspaceId,
        Guid? ProjectId,
        string Title,
        string Content,
        float[]? Embedding,
        double FtsRank,
        DateTime UpdatedAt);

    private sealed record ChunkCandidate(
        Guid Id,
        Guid DocumentCollectionId,
        Guid WorkspaceId,
        Guid? ProjectId,
        string CollectionTitle,
        string? SourceFileName,
        int Order,
        string Content,
        float[]? Embedding,
        double FtsRank,
        DateTime UpdatedAt);

    public async Task<UseCaseResult<SearchResponseDto>> SearchAsync(
        Guid ownerId,
        string? ownerDisplayName,
        Guid? requestedWorkspaceId,
        string? rawQuery,
        string? rawScope,
        bool? semantic,
        int? limit,
        string? clientIp,
        CancellationToken ct)
    {
        var queryCheck = WorkspaceValidation.ValidateRequiredTitle(rawQuery, "Search query", MaxSearchQueryLength);
        if (!queryCheck.Succeeded)
        {
            return UseCaseResult<SearchResponseDto>.BadRequest(queryCheck.ErrorMessage!);
        }

        var scope = NormalizeScope(rawScope);
        if (scope is null)
        {
            return UseCaseResult<SearchResponseDto>.BadRequest("Invalid search scope. Allowed values: all, tasks, notes, documents.");
        }

        var clampedLimit = Math.Clamp(limit ?? 20, 1, MaxSearchLimit);

        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, requestedWorkspaceId, ownerDisplayName, requireWrite: false, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<SearchResponseDto>.PropagateError(wsResult);
        }

        var workspaceId = wsResult.Value.WorkspaceId;
        var cleanQuery = queryCheck.Value!;
        var normQuery = TextNormalizationHelpers.NormalizeKey(cleanQuery);
        var tokens = HybridSearchScorer.TokenizeQuery(cleanQuery);
        if (tokens.Count == 0)
        {
            tokens = [normQuery];
        }

        var includeTasks = scope is "all" or "tasks";
        var includeNotes = scope is "all" or "notes";
        var includeDocuments = scope is "all" or "documents";

        var results = new List<SearchResultItemDto>();

        if (includeTasks)
        {
            var taskCandidates = await db.TaskItems
                .AsNoTracking()
                .Where(t => t.WorkspaceId == workspaceId)
                .Select(t => new
                {
                    t.Id, t.WorkspaceId, t.ProjectId, t.SourceDocumentCollectionId,
                    t.Title, t.Description, t.Tags, t.UpdatedAt
                })
                .ToListAsync(ct);

            foreach (var t in taskCandidates)
            {
                var combinedBody = string.Join(" ", new[] { t.Description ?? string.Empty, string.Join(" ", t.Tags) });
                var lexScore = HybridSearchScorer.ComputeLexicalScore(normQuery, tokens, t.Title, combinedBody);
                if (lexScore <= 0) continue;

                results.Add(new SearchResultItemDto(
                    ItemType: "Task",
                    Id: t.Id,
                    WorkspaceId: t.WorkspaceId,
                    DocumentCollectionId: t.SourceDocumentCollectionId,
                    ProjectId: t.ProjectId,
                    Title: t.Title,
                    Snippet: HybridSearchScorer.ExtractSnippet(string.IsNullOrWhiteSpace(t.Description) ? t.Title : t.Description, tokens),
                    SourceFileName: null,
                    ChunkOrder: null,
                    Score: Math.Round(lexScore, 4),
                    UpdatedAt: t.UpdatedAt));
            }
        }

        var wantSemantic = semantic == true;

        var noteCandidates = includeNotes
            ? await QueryOwnedNoteCandidatesAsync(ownerId, workspaceId, null, cleanQuery, includeVectorCandidates: wantSemantic, ct)
            : Array.Empty<NoteCandidate>();

        var chunkCandidates = includeDocuments
            ? await QueryOwnedChunkCandidatesAsync(ownerId, workspaceId, null, null, cleanQuery, includeVectorCandidates: wantSemantic, ct)
            : Array.Empty<ChunkCandidate>();

        float[]? queryEmbedding = null;
        var usedSemantic = false;
        var anyVectorAvailable = wantSemantic && (noteCandidates.Any(n => n.Embedding is { Length: > 0 })
            || chunkCandidates.Any(c => c.Embedding is { Length: > 0 }));

        if (anyVectorAvailable)
        {
            var (embVec, _, _, failureResult) = await TryComputeQueryEmbeddingForSearchAsync(
                ownerId, workspaceId, cleanQuery, semantic, clientIp, ct);
            if (failureResult is not null)
            {
                return UseCaseResult<SearchResponseDto>.PropagateError(failureResult);
            }

            if (embVec is { Length: > 0 })
            {
                queryEmbedding = embVec;
                usedSemantic = true;
            }
        }

        if (noteCandidates.Count > 0)
        {
            var scoredNotes = noteCandidates.Select(n =>
            {
                var lex = Math.Max(
                    HybridSearchScorer.ComputeLexicalScore(normQuery, tokens, n.Title, n.Content),
                    n.FtsRank > 0 ? Math.Min(1.0, 0.35 + n.FtsRank) : 0.0);
                return (Candidate: n, Lex: lex, n.Embedding);
            }).ToList();

            foreach (var ranked in HybridSearchScorer.RankHybrid(scoredNotes, queryEmbedding, minScoreThreshold: 0.05))
            {
                var n = ranked.Item;
                results.Add(new SearchResultItemDto(
                    ItemType: "Note",
                    Id: n.Id,
                    WorkspaceId: n.WorkspaceId,
                    DocumentCollectionId: null,
                    ProjectId: n.ProjectId,
                    Title: n.Title,
                    Snippet: HybridSearchScorer.ExtractSnippet(n.Content, tokens),
                    SourceFileName: null,
                    ChunkOrder: null,
                    Score: Math.Round(ranked.CombinedScore, 4),
                    UpdatedAt: n.UpdatedAt));
            }
        }

        if (chunkCandidates.Count > 0)
        {
            var scoredChunks = chunkCandidates.Select(c =>
            {
                var lex = Math.Max(
                    HybridSearchScorer.ComputeLexicalScore(normQuery, tokens, $"{c.CollectionTitle} {c.SourceFileName}", c.Content),
                    c.FtsRank > 0 ? Math.Min(1.0, 0.35 + c.FtsRank) : 0.0);
                return (Candidate: c, Lex: lex, c.Embedding);
            }).ToList();

            foreach (var ranked in HybridSearchScorer.RankHybrid(scoredChunks, queryEmbedding, minScoreThreshold: 0.05))
            {
                var c = ranked.Item;
                results.Add(new SearchResultItemDto(
                    ItemType: "DocumentChunk",
                    Id: c.Id,
                    WorkspaceId: c.WorkspaceId,
                    DocumentCollectionId: c.DocumentCollectionId,
                    ProjectId: c.ProjectId,
                    Title: c.CollectionTitle,
                    Snippet: HybridSearchScorer.ExtractSnippet(c.Content, tokens),
                    SourceFileName: c.SourceFileName,
                    ChunkOrder: c.Order,
                    Score: Math.Round(ranked.CombinedScore, 4),
                    UpdatedAt: c.UpdatedAt));
            }
        }

        var ordered = results
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.UpdatedAt)
            .Take(clampedLimit)
            .ToList();

        return UseCaseResult<SearchResponseDto>.Ok(
            new SearchResponseDto(
                Query: cleanQuery,
                Scope: scope,
                WorkspaceId: workspaceId,
                UsedSemanticSearch: usedSemantic,
                Results: ordered));
    }

    public async Task<RagRetrievalResult> RetrieveRagContextAsync(
        Guid ownerId,
        Guid workspaceId,
        Guid? projectId,
        IReadOnlyList<Guid>? documentIds,
        bool includeNotes,
        string cleanQuestion,
        SystemAiCredentialResolution cred,
        CancellationToken ct)
    {
        var chunkCandidates = await QueryOwnedChunkCandidatesAsync(
            ownerId, workspaceId, projectId, documentIds, cleanQuestion, includeVectorCandidates: true, ct);

        var noteCandidates = includeNotes
            ? await QueryOwnedNoteCandidatesAsync(ownerId, workspaceId, projectId, cleanQuestion, includeVectorCandidates: true, ct)
            : Array.Empty<NoteCandidate>();

        if (chunkCandidates.Count == 0 && noteCandidates.Count == 0)
        {
            return new RagRetrievalResult(Array.Empty<QaContextSource>(), 0, false);
        }

        var normQuery = TextNormalizationHelpers.NormalizeKey(cleanQuestion);
        var tokens = HybridSearchScorer.TokenizeQuery(cleanQuestion);
        if (tokens.Count == 0)
        {
            tokens = [normQuery];
        }

        float[]? queryEmbedding = null;
        var embedTokens = 0;
        var usedEmbedding = false;

        var hasAnyVectors = chunkCandidates.Any(c => c.Embedding is { Length: > 0 })
            || noteCandidates.Any(n => n.Embedding is { Length: > 0 });

        if (hasAnyVectors)
        {
            var embProvider = embeddingProviderFactory.GetActiveEmbeddingProvider();
            var embModel = embeddingProviderFactory.ResolveActiveEmbeddingModel(cred.Provider);
            var embRes = await embProvider.EmbedAsync(new EmbeddingRequest(embModel, [cleanQuestion]), ct);
            if (embRes.Embeddings.Count > 0 && embRes.Embeddings[0].Length > 0)
            {
                queryEmbedding = embRes.Embeddings[0];
                embedTokens = embRes.TotalTokens;
                usedEmbedding = true;
            }
        }

        var unified = new List<(QaContextSource Source, double Lex, float[]? Embedding)>(
            chunkCandidates.Count + noteCandidates.Count);

        foreach (var c in chunkCandidates)
        {
            var lex = Math.Max(
                HybridSearchScorer.ComputeLexicalScore(normQuery, tokens, $"{c.CollectionTitle} {c.SourceFileName}", c.Content),
                c.FtsRank > 0 ? Math.Min(1.0, 0.35 + c.FtsRank) : 0.0);

            unified.Add((
                new QaContextSource(
                    SourceType: "DocumentChunk",
                    SourceId: c.Id,
                    DocumentCollectionId: c.DocumentCollectionId,
                    SourceFileName: c.SourceFileName,
                    ChunkOrder: c.Order,
                    Title: c.CollectionTitle,
                    Text: c.Content),
                lex,
                c.Embedding));
        }

        foreach (var n in noteCandidates)
        {
            var lex = Math.Max(
                HybridSearchScorer.ComputeLexicalScore(normQuery, tokens, n.Title, n.Content),
                n.FtsRank > 0 ? Math.Min(1.0, 0.35 + n.FtsRank) : 0.0);

            unified.Add((
                new QaContextSource(
                    SourceType: "Note",
                    SourceId: n.Id,
                    DocumentCollectionId: null,
                    SourceFileName: null,
                    ChunkOrder: null,
                    Title: n.Title,
                    Text: n.Content),
                lex,
                n.Embedding));
        }

        var ranked = HybridSearchScorer.RankHybrid(unified, queryEmbedding, minScoreThreshold: 0.0);
        var selectedSources = new List<QaContextSource>(MaxRagContextCount);
        var totalChars = 0;

        foreach (var item in ranked.Take(MaxRagContextCount))
        {
            if (selectedSources.Count > 0 && totalChars + item.Item.Text.Length > MaxRagContextChars)
            {
                continue;
            }
            selectedSources.Add(item.Item);
            totalChars += item.Item.Text.Length;
        }

        // If query wording had zero lexical/vector intersection, pass top few accessible sources
        // so the LLM sees the scope cleanly and reports grounded=false when truly unanswerable.
        if (selectedSources.Count == 0)
        {
            foreach (var entry in unified.Take(4))
            {
                if (selectedSources.Count > 0 && totalChars + entry.Source.Text.Length > MaxRagContextChars)
                {
                    break;
                }
                selectedSources.Add(entry.Source);
                totalChars += entry.Source.Text.Length;
            }
        }

        return new RagRetrievalResult(selectedSources, embedTokens, usedEmbedding);
    }

    private async Task<IReadOnlyList<NoteCandidate>> QueryOwnedNoteCandidatesAsync(
        Guid ownerId,
        Guid workspaceId,
        Guid? projectId,
        string queryText,
        bool includeVectorCandidates,
        CancellationToken ct)
    {
        var baseQuery = db.Notes
            .AsNoTracking()
            .Where(n => n.WorkspaceId == workspaceId
                && db.AccessibleWorkspaceIds(ownerId).Contains(n.WorkspaceId));

        if (projectId.HasValue)
        {
            baseQuery = baseQuery.Where(n => n.ProjectId == projectId.Value);
        }

        if (db.Database.IsNpgsql())
        {
            // Strict SQL pre-filter by OwnerId/WorkspaceId (+ optional ProjectId).
            // Avoid scanning all embedded rows or projecting float[] payloads on FTS-only searches.
            baseQuery = includeVectorCandidates
                ? baseQuery.Where(n =>
                    EF.Property<NpgsqlTsVector>(n, "SearchVector").Matches(EF.Functions.PlainToTsQuery("simple", queryText))
                    || n.Embedding != null)
                : baseQuery.Where(n =>
                    EF.Property<NpgsqlTsVector>(n, "SearchVector").Matches(EF.Functions.PlainToTsQuery("simple", queryText)));

            return await baseQuery
                .Select(n => new NoteCandidate(
                    n.Id,
                    n.WorkspaceId,
                    n.ProjectId,
                    n.Title,
                    n.Content,
                    includeVectorCandidates ? n.Embedding : null,
                    EF.Property<NpgsqlTsVector>(n, "SearchVector").Matches(EF.Functions.PlainToTsQuery("simple", queryText))
                        ? EF.Property<NpgsqlTsVector>(n, "SearchVector").Rank(EF.Functions.PlainToTsQuery("simple", queryText))
                        : 0.0,
                    n.UpdatedAt))
                .ToListAsync(ct);
        }

        return await baseQuery
            .Select(n => new NoteCandidate(
                n.Id,
                n.WorkspaceId,
                n.ProjectId,
                n.Title,
                n.Content,
                includeVectorCandidates ? n.Embedding : null,
                0.0,
                n.UpdatedAt))
            .ToListAsync(ct);
    }

    private async Task<IReadOnlyList<ChunkCandidate>> QueryOwnedChunkCandidatesAsync(
        Guid ownerId,
        Guid workspaceId,
        Guid? projectId,
        IReadOnlyList<Guid>? documentIds,
        string queryText,
        bool includeVectorCandidates,
        CancellationToken ct)
    {
        var baseQuery = db.DocumentChunks
            .AsNoTracking()
            .Where(c => c.DocumentCollection!.WorkspaceId == workspaceId
                && db.AccessibleWorkspaceIds(ownerId).Contains(c.DocumentCollection.WorkspaceId));

        if (projectId.HasValue)
        {
            baseQuery = baseQuery.Where(c => c.DocumentCollection!.ProjectId == projectId.Value);
        }

        if (documentIds is { Count: > 0 })
        {
            baseQuery = baseQuery.Where(c => documentIds.Contains(c.DocumentCollectionId));
        }

        if (db.Database.IsNpgsql())
        {
            baseQuery = includeVectorCandidates
                ? baseQuery.Where(c =>
                    EF.Property<NpgsqlTsVector>(c, "SearchVector").Matches(EF.Functions.PlainToTsQuery("simple", queryText))
                    || c.Embedding != null)
                : baseQuery.Where(c =>
                    EF.Property<NpgsqlTsVector>(c, "SearchVector").Matches(EF.Functions.PlainToTsQuery("simple", queryText)));

            return await baseQuery
                .Select(c => new ChunkCandidate(
                    c.Id,
                    c.DocumentCollectionId,
                    c.DocumentCollection!.WorkspaceId,
                    c.DocumentCollection.ProjectId,
                    c.DocumentCollection.Title,
                    c.SourceSpans.OrderBy(sp => sp.SpanOrder).Select(sp => sp.SourceFile!.DisplayName).FirstOrDefault(),
                    c.Order,
                    c.Content,
                    includeVectorCandidates ? c.Embedding : null,
                    EF.Property<NpgsqlTsVector>(c, "SearchVector").Matches(EF.Functions.PlainToTsQuery("simple", queryText))
                        ? EF.Property<NpgsqlTsVector>(c, "SearchVector").Rank(EF.Functions.PlainToTsQuery("simple", queryText))
                        : 0.0,
                    c.DocumentCollection.UpdatedAt))
                .ToListAsync(ct);
        }

        return await baseQuery
            .Select(c => new ChunkCandidate(
                c.Id,
                c.DocumentCollectionId,
                c.DocumentCollection!.WorkspaceId,
                c.DocumentCollection.ProjectId,
                c.DocumentCollection.Title,
                c.SourceSpans.OrderBy(sp => sp.SpanOrder).Select(sp => sp.SourceFile!.DisplayName).FirstOrDefault(),
                c.Order,
                c.Content,
                includeVectorCandidates ? c.Embedding : null,
                0.0,
                c.DocumentCollection.UpdatedAt))
            .ToListAsync(ct);
    }

    private async Task<(float[]? Vector, int Tokens, bool ChargedQuota, UseCaseResult<SearchResponseDto>? Failure)>
        TryComputeQueryEmbeddingForSearchAsync(
            Guid ownerId,
            Guid workspaceId,
            string cleanQuery,
            bool? semantic,
            string? clientIp,
            CancellationToken ct)
    {
        if (semantic != true)
        {
            // Keep default GET /api/search zero-cost unless ?semantic=true is explicitly requested.
            return (null, 0, false, null);
        }

        var cred = credentialProvider.ResolveActiveCredential();
        if (!cred.Succeeded)
        {
            return (null, 0, false, UseCaseResult<SearchResponseDto>.ServiceUnavailable(
                cred.ErrorMessage ?? "AI service is unavailable.",
                cred.ErrorCode ?? "AiProviderUnavailable"));
        }

        var reserve = await quotaService.TryReserveForRequestAsync(ownerId, checkActiveJobCap: false, estimatedTokens: 64, workspaceId, ct);
        if (!reserve.Allowed)
        {
            return (null, 0, false, UseCaseResult<SearchResponseDto>.PropagateError(QuotaResultMapper.ToFailureResult(reserve)));
        }

        try
        {
            var embProvider = embeddingProviderFactory.GetActiveEmbeddingProvider();
            var embModel = embeddingProviderFactory.ResolveActiveEmbeddingModel(cred.Provider);
            var embRes = await embProvider.EmbedAsync(new EmbeddingRequest(embModel, [cleanQuery]), ct);

            await quotaService.RecordUsageAsync(
                new AiUsageRecordRequest(
                    UserId: ownerId,
                    JobId: null,
                    OperationType: "SearchEmbed",
                    Provider: cred.Provider,
                    Model: embRes.ModelUsed,
                    PromptTokens: embRes.TotalTokens,
                    CompletionTokens: 0,
                    TotalTokens: embRes.TotalTokens,
                    Success: true,
                    ClientIp: clientIp,
                    RequestAlreadyReserved: true,
                    WorkspaceId: workspaceId),
                ct);

            var vec = embRes.Embeddings.Count > 0 ? embRes.Embeddings[0] : null;
            return (vec, embRes.TotalTokens, true, null);
        }
        catch (AiProviderError ex)
        {
            var errCode = ex.ErrorCode == AiErrorCode.InvalidApiKey ? "AiProviderUnavailable" : ex.ErrorCode.ToString();
            await quotaService.RecordUsageAsync(
                new AiUsageRecordRequest(
                    UserId: ownerId,
                    JobId: null,
                    OperationType: "SearchEmbed",
                    Provider: cred.Provider,
                    Model: ex.ModelUsed ?? embeddingProviderFactory.ResolveActiveEmbeddingModel(cred.Provider),
                    PromptTokens: 0,
                    CompletionTokens: 0,
                    TotalTokens: 0,
                    Success: false,
                    ErrorCode: errCode,
                    ClientIp: clientIp,
                    RequestAlreadyReserved: true,
                    WorkspaceId: workspaceId),
                CancellationToken.None);

            var err = ex.ErrorCode == AiErrorCode.InvalidApiKey
                ? UseCaseResult<SearchResponseDto>.ServiceUnavailable("Configured server AI credential is unavailable.", "AiProviderUnavailable")
                : UseCaseResult<SearchResponseDto>.BadGateway(new { error = "Embedding provider request failed." });
            return (null, 0, true, err);
        }
    }

    private static string? NormalizeScope(string? rawScope)
    {
        if (string.IsNullOrWhiteSpace(rawScope))
        {
            return "all";
        }

        return rawScope.Trim().ToLowerInvariant() switch
        {
            "all" => "all",
            "tasks" or "task" => "tasks",
            "notes" or "note" => "notes",
            "documents" or "document" or "docs" => "documents",
            _ => null
        };
    }
}
