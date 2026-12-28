using Logonexus.Core.Interfaces;
using Microsoft.Extensions.Options;

namespace Logonexus.Module.Documents.Storage;

/// <summary>
/// Persists original uploaded binaries on a configured local filesystem directory / Docker volume (ADR-009).
/// Enforces canonical root-path containment and atomic temp-file writes.
/// </summary>
public sealed class LocalVolumeFileStorageService : IFileStorageService
{
    private readonly IOptionsMonitor<FileStorageOptions> _options;

    public LocalVolumeFileStorageService(IOptionsMonitor<FileStorageOptions> options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<string> SaveAsync(string storageKey, Stream content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ct.ThrowIfCancellationRequested();
        var (fullPath, _) = ResolveContainedPath(storageKey);

        var parentDir = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("Unable to determine parent directory for storage key.");
        Directory.CreateDirectory(parentDir);

        if (content.CanSeek)
        {
            content.Position = 0;
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var fs = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                await content.CopyToAsync(fs, ct);
                await fs.FlushAsync(ct);
            }

            File.Move(tempPath, fullPath, overwrite: true);
            return storageKey;
        }
        catch
        {
            TryDeleteQuietly(tempPath);
            throw;
        }
    }

    public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (fullPath, _) = ResolveContainedPath(storageKey);

        if (!File.Exists(fullPath))
        {
            return Task.FromResult<Stream?>(null);
        }

        Stream stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        return Task.FromResult<Stream?>(stream);
    }

    public Task DeleteAsync(string storageKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (fullPath, rootWithSeparator) = ResolveContainedPath(storageKey);

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
            TryPruneEmptyAncestors(Path.GetDirectoryName(fullPath), rootWithSeparator);
        }

        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (fullPath, _) = ResolveContainedPath(storageKey);
        return Task.FromResult(File.Exists(fullPath));
    }

    private (string FullPath, string RootWithSeparator) ResolveContainedPath(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            throw new ArgumentException("Storage key must be non-empty.", nameof(storageKey));
        }

        var trimmed = storageKey.Trim();
        if (trimmed.Contains('\0') || Path.IsPathRooted(trimmed) || trimmed.StartsWith('/') || trimmed.StartsWith('\\'))
        {
            throw new ArgumentException("Storage key must be a safe relative path.", nameof(storageKey));
        }

        var segments = trimmed.Split(['/', '\\'], StringSplitOptions.None);
        if (segments.Any(s => string.IsNullOrWhiteSpace(s) || s is "." or ".." || s.Contains(':')))
        {
            throw new ArgumentException("Storage key contains invalid or traversal path segments.", nameof(storageKey));
        }

        var configuredRoot = _options.CurrentValue.RootPath;
        if (string.IsNullOrWhiteSpace(configuredRoot))
        {
            configuredRoot = Path.Combine(AppContext.BaseDirectory, "storage");
        }

        var rootFull = Path.GetFullPath(configuredRoot);
        var rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        var combined = Path.GetFullPath(Path.Combine(new[] { rootFull }.Concat(segments).ToArray()));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!combined.StartsWith(rootWithSep, comparison))
        {
            throw new ArgumentException("Resolved storage path escapes the configured storage root.", nameof(storageKey));
        }

        return (combined, rootWithSep);
    }

    private static void TryPruneEmptyAncestors(string? directory, string rootWithSep)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var current = directory;
        while (!string.IsNullOrWhiteSpace(current))
        {
            var normalizedCurrent = current.EndsWith(Path.DirectorySeparatorChar)
                ? current
                : current + Path.DirectorySeparatorChar;

            if (!normalizedCurrent.StartsWith(rootWithSep, comparison)
                || string.Equals(normalizedCurrent, rootWithSep, comparison))
            {
                break;
            }

            try
            {
                if (Directory.Exists(current) && !Directory.EnumerateFileSystemEntries(current).Any())
                {
                    Directory.Delete(current);
                    current = Path.GetDirectoryName(current);
                    continue;
                }
            }
            catch
            {
                // Best-effort empty directory cleanup
            }

            break;
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Swallow cleanup failure on rollback path
        }
    }
}
