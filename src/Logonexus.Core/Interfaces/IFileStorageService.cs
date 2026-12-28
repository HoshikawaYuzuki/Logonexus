namespace Logonexus.Core.Interfaces;

/// <summary>
/// Binary file storage abstraction separating uploaded originals from PostgreSQL text storage (ADR-009).
/// </summary>
public interface IFileStorageService
{
    Task<string> SaveAsync(string storageKey, Stream content, CancellationToken ct = default);
    Task<Stream?> OpenReadAsync(string storageKey, CancellationToken ct = default);
    Task DeleteAsync(string storageKey, CancellationToken ct = default);
    Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default);
}
