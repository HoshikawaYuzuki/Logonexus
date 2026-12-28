using System.Text;
using System.Text.Json;

namespace Logonexus.Module.Documents.Services;

public sealed record UploadFileManifestEntry(int FileIndex, int OriginalOrder, int SortOrder, string? DisplayName = null);

public static class DocumentUploadManifestParser
{
    public static bool TryParse(
        string? manifestRaw,
        int fileCount,
        out List<UploadFileManifestEntry>? entries,
        out string error)
    {
        entries = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(manifestRaw))
        {
            if (fileCount == 1)
            {
                entries =
                [
                    new UploadFileManifestEntry(FileIndex: 0, OriginalOrder: 0, SortOrder: 0, DisplayName: null)
                ];
                return true;
            }

            error = "Missing required form field: fileManifestJson when uploading multiple files.";
            return false;
        }

        if (Encoding.UTF8.GetByteCount(manifestRaw) > MultiFileDocumentAssembler.MaxFileManifestBytes)
        {
            error = $"fileManifestJson exceeds the {MultiFileDocumentAssembler.MaxFileManifestBytes / 1024} KB limit.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(manifestRaw);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() != fileCount)
            {
                error = "fileManifestJson must be a JSON array matching the exact count of uploaded files.";
                return false;
            }

            var parsed = new List<UploadFileManifestEntry>(fileCount);
            var seenFileIndex = new bool[fileCount];
            var seenOriginalOrder = new bool[fileCount];
            var seenSortOrder = new bool[fileCount];

            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.Object)
                {
                    error = "Each fileManifestJson entry must be a JSON object.";
                    return false;
                }

                if (!TryReadRequiredInt(elem, "fileIndex", out var fileIndex) ||
                    !TryReadRequiredInt(elem, "originalOrder", out var originalOrder) ||
                    !TryReadRequiredInt(elem, "sortOrder", out var sortOrder))
                {
                    error = "Each fileManifestJson entry must define integer fields 'fileIndex', 'originalOrder', and 'sortOrder'.";
                    return false;
                }

                if (fileIndex < 0 || fileIndex >= fileCount || seenFileIndex[fileIndex])
                {
                    error = "fileManifestJson 'fileIndex' values must form a complete 0..N-1 permutation.";
                    return false;
                }

                if (originalOrder < 0 || originalOrder >= fileCount || seenOriginalOrder[originalOrder])
                {
                    error = "fileManifestJson 'originalOrder' values must form a complete 0..N-1 permutation.";
                    return false;
                }

                if (sortOrder < 0 || sortOrder >= fileCount || seenSortOrder[sortOrder])
                {
                    error = "fileManifestJson 'sortOrder' values must form a complete 0..N-1 permutation.";
                    return false;
                }

                seenFileIndex[fileIndex] = true;
                seenOriginalOrder[originalOrder] = true;
                seenSortOrder[sortOrder] = true;

                string? displayName = null;
                if (TryGetPropertyIgnoreCase(elem, "displayName", out var dispProp) && dispProp.ValueKind != JsonValueKind.Null)
                {
                    if (dispProp.ValueKind != JsonValueKind.String)
                    {
                        error = "fileManifestJson 'displayName' must be a string or null.";
                        return false;
                    }
                    displayName = dispProp.GetString();
                }

                parsed.Add(new UploadFileManifestEntry(fileIndex, originalOrder, sortOrder, displayName));
            }

            entries = parsed;
            return true;
        }
        catch (JsonException)
        {
            error = "Invalid fileManifestJson format.";
            return false;
        }
    }

    private static bool TryReadRequiredInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return TryGetPropertyIgnoreCase(obj, name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out value);
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
