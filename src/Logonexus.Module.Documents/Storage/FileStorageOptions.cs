namespace Logonexus.Module.Documents.Storage;

public sealed class FileStorageOptions
{
    public const string SectionName = "FileStorage";

    /// <summary>
    /// Root directory path where uploaded binary source files are persisted.
    /// Defaults to a writable 'storage' directory under the application base directory.
    /// </summary>
    public string RootPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "storage");
}
