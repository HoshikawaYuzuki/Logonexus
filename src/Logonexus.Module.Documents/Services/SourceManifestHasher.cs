using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Logonexus.Core.Models;

namespace Logonexus.Module.Documents.Services;

/// <summary>
/// Computes byte-exact content hashes and the canonical logonexus-manifest-v1 DocumentCollection.SourceManifestHash
/// excluding mutable presentation metadata (DisplayName / OriginalFileName) per ADR-006.
/// </summary>
public static class SourceManifestHasher
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    public const string ManifestFormatVersion = "logonexus-manifest-v1";
    public const string AssemblerVersion = "multi-file-v1";

    public static string ComputeContentHash(string normalizedContent)
    {
        ArgumentNullException.ThrowIfNull(normalizedContent);
        var hash = SHA256.HashData(Utf8NoBom.GetBytes(normalizedContent));
        return Convert.ToHexStringLower(hash);
    }

    public static string BuildManifestPayload(IEnumerable<(int SortOrder, Guid SourceFileId, string ContentHash)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var ordered = files.OrderBy(f => f.SortOrder).ToList();

        var sb = new StringBuilder();
        sb.Append(ManifestFormatVersion).Append('\n');
        sb.Append("assembler=").Append(AssemblerVersion).Append('\n');
        sb.Append("count=").Append(ordered.Count.ToString(CultureInfo.InvariantCulture));

        foreach (var entry in ordered)
        {
            sb.Append('\n')
              .Append(entry.SortOrder.ToString(CultureInfo.InvariantCulture))
              .Append(':')
              .Append(entry.SourceFileId.ToString("N").ToLowerInvariant())
              .Append(':')
              .Append(entry.ContentHash.ToLowerInvariant());
        }

        return sb.ToString();
    }

    public static string ComputeManifestHash(IEnumerable<(int SortOrder, Guid SourceFileId, string ContentHash)> files)
    {
        var payload = BuildManifestPayload(files);
        var hash = SHA256.HashData(Utf8NoBom.GetBytes(payload));
        return Convert.ToHexStringLower(hash);
    }

    public static string ComputeManifestHash(IEnumerable<SourceFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return ComputeManifestHash(files.Select(f => (f.SortOrder, f.Id, f.ContentHash)));
    }
}
