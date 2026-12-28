using Logonexus.Api.Data;
using Logonexus.Core.Models;
using Logonexus.Module.Knowledge.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Knowledge;

internal sealed class KnowledgePersistenceService(KnowledgeMergeGate mergeGate)
{
    public async Task MergeAndSaveAsync(
        LogonexusDbContext db,
        Guid ownerId,
        Guid workspaceId,
        Guid documentCollectionId,
        IReadOnlyList<ExtractedKnowledgeEntityCandidate> entities,
        IReadOnlyList<ExtractedKnowledgeFactCandidate> facts,
        DateTime utcNow,
        CancellationToken ct)
    {
        if (entities.Count == 0 && facts.Count == 0)
        {
            return;
        }

        using var _ = await mergeGate.AcquireAsync(workspaceId, documentCollectionId, ct);

        foreach (var cand in entities)
        {
            var existing = await db.KnowledgeEntities.FirstOrDefaultAsync(
                e => e.DocumentCollectionId == documentCollectionId && e.NormalizedName == cand.NormalizedName, ct);

            if (existing is null)
            {
                db.KnowledgeEntities.Add(new KnowledgeEntity
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = workspaceId,
                    OwnerId = ownerId,
                    DocumentCollectionId = documentCollectionId,
                    CanonicalName = cand.CanonicalName,
                    NormalizedName = cand.NormalizedName,
                    Category = cand.Category,
                    Aliases = cand.Aliases,
                    Summary = cand.Summary,
                    Origin = KnowledgeOrigin.AiExtracted,
                    Status = FactStatus.Provisional,
                    IsLocked = false,
                    EvidenceChunkId = cand.EvidenceChunkId,
                    EvidenceChunkStableId = cand.EvidenceChunkStableId,
                    EvidenceChunkOrder = cand.EvidenceChunkOrder,
                    EvidenceQuote = cand.EvidenceQuote,
                    Version = 1,
                    CreatedAt = utcNow,
                    UpdatedAt = utcNow
                });
            }
            else if (!existing.IsLocked && existing.Origin != KnowledgeOrigin.Manual && existing.Status != FactStatus.Confirmed)
            {
                var summaryConflicted = !string.IsNullOrWhiteSpace(existing.Summary)
                    && !string.IsNullOrWhiteSpace(cand.Summary)
                    && !string.Equals(
                        KnowledgeNormalizer.NormalizeKey(existing.Summary),
                        KnowledgeNormalizer.NormalizeKey(cand.Summary),
                        StringComparison.Ordinal);

                var categoryConflicted = existing.Category != cand.Category;

                if (summaryConflicted || categoryConflicted)
                {
                    existing.Status = FactStatus.Conflicted;
                    existing.ConflictDetails = KnowledgeNormalizer.BuildConflictDetails(
                        "entity",
                        cand.Summary ?? cand.Category.ToString(),
                        existing.Summary ?? existing.Category.ToString(),
                        cand.EvidenceChunkOrder);
                }
                else
                {
                    existing.Category = cand.Category;
                    existing.Summary ??= cand.Summary;
                    if (cand.Aliases.Count > 0)
                    {
                        var mergedAliases = new List<string>(existing.Aliases);
                        var seen = new HashSet<string>(
                            existing.Aliases.Select(KnowledgeNormalizer.NormalizeKey),
                            StringComparer.Ordinal);
                        seen.Add(existing.NormalizedName);
                        foreach (var alias in cand.Aliases)
                        {
                            var normAlias = KnowledgeNormalizer.NormalizeKey(alias);
                            if (seen.Add(normAlias))
                            {
                                mergedAliases.Add(alias);
                            }
                        }
                        existing.Aliases = mergedAliases;
                    }
                }

                existing.UpdatedAt = utcNow;
                existing.Version += 1;
            }
        }

        foreach (var factCand in facts)
        {
            var existingFact = await db.KnowledgeFacts.FirstOrDefaultAsync(
                f => f.DocumentCollectionId == documentCollectionId && f.NormalizedFactKey == factCand.NormalizedFactKey, ct);

            if (existingFact is null)
            {
                db.KnowledgeFacts.Add(new KnowledgeFact
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = workspaceId,
                    OwnerId = ownerId,
                    DocumentCollectionId = documentCollectionId,
                    FactKey = factCand.FactKey,
                    NormalizedFactKey = factCand.NormalizedFactKey,
                    FactType = factCand.FactType,
                    Summary = factCand.Summary,
                    SuggestedDueDate = factCand.SuggestedDueDate,
                    Origin = KnowledgeOrigin.AiExtracted,
                    Status = FactStatus.Provisional,
                    IsLocked = false,
                    EvidenceChunkId = factCand.EvidenceChunkId,
                    EvidenceChunkStableId = factCand.EvidenceChunkStableId,
                    EvidenceChunkOrder = factCand.EvidenceChunkOrder,
                    EvidenceQuote = factCand.EvidenceQuote,
                    Version = 1,
                    CreatedAt = utcNow,
                    UpdatedAt = utcNow
                });
            }
            else if (!existingFact.IsLocked && existingFact.Origin != KnowledgeOrigin.Manual && existingFact.Status != FactStatus.Confirmed)
            {
                var summaryConflicted = !string.Equals(
                    KnowledgeNormalizer.NormalizeKey(existingFact.Summary),
                    KnowledgeNormalizer.NormalizeKey(factCand.Summary),
                    StringComparison.Ordinal);
                var typeConflicted = existingFact.FactType != factCand.FactType;
                var dueConflicted = existingFact.SuggestedDueDate.HasValue
                    && factCand.SuggestedDueDate.HasValue
                    && existingFact.SuggestedDueDate != factCand.SuggestedDueDate;

                if (summaryConflicted || typeConflicted || dueConflicted)
                {
                    existingFact.Status = FactStatus.Conflicted;
                    existingFact.ConflictDetails = KnowledgeNormalizer.BuildConflictDetails(
                        "fact",
                        factCand.Summary,
                        existingFact.Summary,
                        factCand.EvidenceChunkOrder);
                }
                else
                {
                    existingFact.SuggestedDueDate ??= factCand.SuggestedDueDate;
                }

                existingFact.UpdatedAt = utcNow;
                existingFact.Version += 1;
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
