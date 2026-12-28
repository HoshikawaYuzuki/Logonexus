using Logonexus.Core.Models;

namespace Logonexus.Api.Application.Documents;

/// <summary>
/// Shared source manifest integrity check for DocumentCollection-backed ProcessingJobs.
/// </summary>
internal static class JobSourceIntegrityService
{
    public static Task<(bool IsValid, string? ErrorMessage)> VerifyJobSourceIntegrityAsync(
        ProcessingJob job,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!job.DocumentCollectionId.HasValue)
        {
            return Task.FromResult<(bool, string?)>((true, null));
        }

        var doc = job.DocumentCollection;
        if (doc is null)
        {
            return Task.FromResult<(bool, string?)>((false, "Document collection is missing for this processing job."));
        }

        if (!string.IsNullOrWhiteSpace(job.SourceManifestHash))
        {
            if (!doc.IsSourceMappingComplete
                || !doc.IsSourceLocked
                || string.IsNullOrWhiteSpace(doc.SourceManifestHash)
                || !string.Equals(job.SourceManifestHash, doc.SourceManifestHash, StringComparison.Ordinal))
            {
                return Task.FromResult<(bool, string?)>((false, "Document source manifest mismatch or incomplete source mapping. Job stopped safely."));
            }
        }

        return Task.FromResult<(bool, string?)>((true, null));
    }
}
